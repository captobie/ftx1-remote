import Combine
import Foundation
import FTX1CW
import FTX1Core
import os

/// The Mac as a client of another hub (Settings → rigctld → Connection:
/// Hub): `ftx1-hub` on a Pi, the Windows app or another Mac. The link is the
/// iPad's `RigClientViewModel`; what it receives goes where the rig's own
/// state and audio would, so the window and the decoders work as usual.
/// Commands go to the hub, which applies its own rules.
///
/// Transmit goes the same way: keying is a command, and the audio (this
/// Mac's microphone or a sender's) follows as frames from `routeTXAudio`.
/// The hub unkeys if they stop. CW Key has its own connection to the hub
/// (`CWRemoteKeyingDriver`). APRS and the tools that talk to rigctld
/// themselves (profiles) don't work here.
extension HubService {
    private static let hubLogger = Logger(subsystem: "com.ftx1remote.mac", category: "hub-client")

    /// Once, from `start()`.
    func bindHubClient() {
        guard let hubClient, hubClientCancellables.isEmpty else { return }
        hubClient.onReceiveAudio = { [weak self] pcm, side in
            self?.ingestHubAudio(pcm, side: side)
        }
        // `dropFirst`: the initial values are placeholders, not the hub's.
        hubClientCancellables = [
            hubClient.$connectionState.dropFirst().removeDuplicates().sink { [weak self] state in
                MainActor.assumeIsolated { self?.hubLinkChanged(state) }
            },
            hubClient.$rigState.dropFirst().sink { [weak self] state in
                MainActor.assumeIsolated { self?.hubDidSend(state) }
            },
            hubClient.$memoryList.compactMap { $0 }.sink { [weak self] list in
                MainActor.assumeIsolated { self?.memoryList.mirror(list) }
            },
            hubClient.$aprsList.compactMap { $0 }.sink { [weak self] push in
                MainActor.assumeIsolated { self?.aprsStore.mirror(stations: push.stations, messages: push.messages) }
            },
        ]
        memoryList.remoteRefresh = { [weak self] in self?.send(.refreshMemoryList) }
    }

    func connectToHub() {
        guard let hubClient else { return }
        hubReconnectTask?.cancel()
        hubReconnectTask = nil
        Self.hubLogger.notice("connecting to hub \(RigctldSettings.activeHubHost, privacy: .public)")
        hubClient.connect(toHost: RigctldSettings.activeHubHost.trimmingCharacters(in: .whitespaces))
    }

    func disconnectFromHub() {
        hubReconnectTask?.cancel()
        hubReconnectTask = nil
        // Say so before leaving; the hub also unkeys a client that drops,
        // but not its MOX.
        let wasKeyed = hubKeyed || hubMox
        if hubKeyed { send(.setPTT(false)) }
        if hubMox { send(.setMox(false)) }
        endHubTransmit()
        if wasKeyed {
            let client = hubClient
            Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(300))
                if self?.isActive != true { client?.disconnect() }
            }
        } else {
            hubClient?.disconnect()
        }
        hubDidChangeConnection(.disconnected)
        stopAudio()
        endBackgroundActivity()
    }

    private func hubLinkChanged(_ state: RigClientViewModel.ConnectionState) {
        // A late change from a link the operator just closed.
        guard isActive else { return }
        switch state {
        case .disconnected:
            break
        case .connecting:
            // A retry keeps showing why the last attempt failed.
            if case .failed = connectionState {} else { hubDidChangeConnection(.connecting) }
        case .connected:
            Self.hubLogger.notice("connected to hub")
            // Connected to the hub; it doesn't say whether the rig answers it.
            hubDidChangeConnection(.connected)
            startAudio()
            beginBackgroundActivity()
        case .failed(let message):
            Self.hubLogger.error("hub link failed: \(message, privacy: .public)")
            hubDidChangeConnection(.failed(.other(String(localized: "hubService.cantReachHub \(RigctldSettings.activeHubHost)"))))
            stopAudio()
            endBackgroundActivity()
            endHubTransmit()
            // The client doesn't retry by itself.
            hubReconnectTask?.cancel()
            hubReconnectTask = Task { [weak self] in
                try? await Task.sleep(for: PollingSettings.reconnectDelay)
                guard let self, !Task.isCancelled, self.isActive else { return }
                self.connectToHub()
            }
        }
    }

    func sendThroughHub(_ command: RigCommand) {
        // This Mac's gate (with its License choice) first; the hub applies
        // its own. Unkeys always go through.
        if Self.isTransmitCapable(command), let reason = transmitBlockReason {
            Self.hubLogger.notice("Not sent to the hub (\(reason, privacy: .public)): \(String(describing: command), privacy: .public)")
            return
        }
        switch command {
        case .setPTT(let on): hubKeyed = on
        case .setMox(let on): hubMox = on
        default: break
        }
        if case .setMemoryScan(let direction, _) = command, direction != .off {
            rememberMemoryScanDirection(direction)
        }
        hubClient?.sendInOrder(.command(command))
    }

    /// The link is gone or going: nothing is ours to unkey any more.
    private func endHubTransmit() {
        hubVoiceRelease?.cancel()
        hubVoiceRelease = nil
        hubMicrophone.stop()
        isHubVoiceActive = false
        hubKeyed = false
        hubMox = false
        cwSender.stop()
    }

    // MARK: - PTT with the microphone

    /// The PTT button and space bar. On this Mac's own radio that's just
    /// PTT (the rig's microphone); as a hub client the Mac's microphone is
    /// keyed and sent with it.
    func setVoicePTT(_ down: Bool) {
        guard hubClient != nil else {
            send(.setPTT(down))
            return
        }
        if down { startHubVoice() } else { stopHubVoice() }
    }

    private func startHubVoice() {
        // Pressed again within the release delay: still keyed, carry on.
        let stillKeyed = hubVoiceRelease != nil && hubKeyed
        hubVoiceRelease?.cancel()
        hubVoiceRelease = nil
        // Not over a sender's or another client's transmission.
        guard transmitBlockReason == nil, stillKeyed || (!hubKeyed && !rigState.ptt) else { return }
        hubMicrophone.onSamples = { [weak self] samples, rate in
            guard let self, self.hubKeyed else { return }
            let pcm = self.hubMicDownsampler.convert(samples, sourceRate: rate)
            if !pcm.isEmpty { self.routeTXAudio(pcm) }
        }
        do {
            // Before the key, so a microphone that won't start keys nothing.
            // Its samples arrive on the main queue, after this returns.
            try hubMicrophone.start()
        } catch {
            voicePTTProblem = error.localizedDescription
            if stillKeyed { send(.setPTT(false)) }
            return
        }
        isHubVoiceActive = true
        if !stillKeyed { send(.setPTT(true)) }
    }

    private func stopHubVoice() {
        guard isHubVoiceActive else { return }
        isHubVoiceActive = false
        // Keeps the last syllable: the hub plays a little behind.
        hubVoiceRelease = Task { [weak self] in
            try? await Task.sleep(for: MicrophoneDelay.unkey)
            guard let self, !Task.isCancelled else { return }
            self.hubMicrophone.stop()
            self.send(.setPTT(false))
            self.hubVoiceRelease = nil
        }
    }
}

private enum MicrophoneDelay {
    static let unkey: Duration = .milliseconds(300)
}
