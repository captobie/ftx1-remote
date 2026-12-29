import Combine
import Foundation
import FTX1Core
import os

/// The Mac as a client of another hub (Settings → rigctld → Connection:
/// Hub): `ftx1-hub` on a Pi, the Windows app or another Mac. The link is the
/// iPad's `RigClientViewModel`; what it receives goes where the rig's own
/// state and audio would, so the window and the decoders work as usual.
/// Commands go to the hub, which applies its own rules.
///
/// Receive and control only so far: nothing that keys the transmitter is
/// sent (`transmitBlockReason`), and the tools that talk to rigctld
/// themselves (profiles) don't work.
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
        hubClient?.disconnect()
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
        // Unkeys ("off") go through; anything that keys doesn't.
        if Self.isTransmitCapable(command) {
            Self.hubLogger.notice("Not sent to the hub (no transmit yet): \(String(describing: command), privacy: .public)")
            return
        }
        if case .setMemoryScan(let direction, _) = command, direction != .off {
            rememberMemoryScanDirection(direction)
        }
        hubClient?.send(command)
    }
}
