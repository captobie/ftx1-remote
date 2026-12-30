import AppKit
import FTX1Core
import Sparkle
import SwiftUI

/// App settings, presented via the standard macOS `Settings` scene (app
/// menu → Settings…, ⌘,) rather than a sheet from `ContentView`.
///
/// The "rigctld" tab's edits are held in local `@State`, not written back
/// to `RigctldSettings` until "Done" — so "Cancel" can discard them (e.g.
/// an accidental empty binary path) rather than the old `@AppStorage`
/// bindings, which wrote on every keystroke with no way to back out. The
/// "Appearance" tab has no such failure mode (there's no invalid theme),
/// so it applies instantly via `@AppStorage` instead, the same way macOS's
/// own System Settings appearance picker does — Cancel/Done only govern
/// the rigctld tab.
struct SettingsView: View {
    @Environment(\.dismiss) private var dismiss
    @EnvironmentObject private var hub: HubService

    let updater: SPUUpdater

    @State private var connectionMode = RigctldSettings.connectionMode
    @State private var remoteHost = RigctldSettings.remoteHost
    @State private var hubHost = RigctldSettings.hubHost
    @State private var binaryChoice = RigctldBinary.choice
    @State private var modelNumber = RigctldSettings.modelNumber
    @State private var devicePath = RigctldSettings.devicePath
    @State private var baudRate = RigctldSettings.baudRate
    @State private var pttPort = RigctldSettings.pttPort

    @State private var showRestartPrompt = false

    @State private var availableDevices: [String] = []
    @State private var availableBinaryPaths: [String] = []
    @State private var builtInVersion: HamlibVersion?

    /// Common CAT baud rates for hamlib-controlled rigs.
    private static let baudRateOptions = [4800, 9600, 19200, 38400, 57600, 115200]

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            TabView {
                rigctldTab
                    .tabItem { Text("rigctld") }
                AudioSettingsTab()
                    .tabItem { Text("settings.audio") }
                DevicesSettingsTab()
                    .tabItem { Text("settings.devices") }
                APRSSettingsTab()
                    .tabItem { Text("APRS") }
                StationSettingsTab()
                    .tabItem { Text("settings.station") }
                MobileSettingsTab()
                    .tabItem { Text("settings.mobile") }
                LicenseSettingsTab()
                    .tabItem { Text("settings.license") }
                LogbookSettingsTab()
                    .tabItem { Text("settings.logbook") }
                HomeFrequencySettingsTab()
                    .tabItem { Text("settings.homeFreq") }
                PollingSettingsTab()
                    .tabItem { Text("settings.polling") }
                AppearanceSettingsTab()
                    .tabItem { Text("settings.appearance") }
                UpdatesSettingsTab(updater: updater)
                    .tabItem { Text("settings.updates") }
            }

            HStack {
                Spacer()
                Button("common.cancel") { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button("common.done") { save() }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding(24)
        // Flexible so the window can be resized — SwiftUI's `Settings`
        // window is fixed-size otherwise, and the Local rigctld fields
        // didn't fit. The ideal size is what it opens at.
        .frame(minWidth: 420, idealWidth: 560, maxWidth: .infinity,
               minHeight: 320, idealHeight: 520, maxHeight: .infinity)
        .background(ResizableWindow())
        .onAppear {
            refreshAvailableDevices()
            refreshAvailableBinaryPaths()
        }
        .task { builtInVersion = await RigctldBinary.builtInVersion() }
        .alert("settings.restartFTX1Remote", isPresented: $showRestartPrompt) {
            Button("settings.restartNow") { AppDelegate.relaunch() }
                .keyboardShortcut(.defaultAction)
            Button("common.later", role: .cancel) { dismiss() }
        } message: {
            Text("settings.theNewConnectionSettings \(Self.describe(RigctldSettings.activeConnectionMode, host: RigctldSettings.isHubClient ? RigctldSettings.activeHubHost : RigctldSettings.activeRemoteHost))")
        }
    }

    /// Whether the saved connection differs from what this launch is
    /// running with. The remote host only counts in `.remote` mode — in
    /// `.local` it isn't used, so editing it needs no restart.
    private var connectionNeedsRestart: Bool {
        if connectionMode != RigctldSettings.activeConnectionMode { return true }
        switch connectionMode {
        case .local: return false
        case .remote: return remoteHost != RigctldSettings.activeRemoteHost
        case .hub: return hubHost != RigctldSettings.activeHubHost
        }
    }

    private static func describe(_ mode: RigctldSettings.ConnectionMode, host: String) -> String {
        switch mode {
        case .local: String(localized: "settings.theLocalUsbConnection")
        case .remote: host.isEmpty ? String(localized: "settings.theRemotePiConnection") : String(localized: "settings.theRemoteConnectionTo \(host)")
        case .hub: String(localized: "settings.theHubConnectionTo \(host)")
        }
    }

    private var rigctldTab: some View {
        ScrollView {
            Form {
                // Applies immediately via a live binding into `hub`, unlike
                // every other control on this tab (which waits for "Done") —
                // it's a safety cutoff, not a connection parameter, so
                // "Cancel" must never be able to silently leave it un-applied.
                // See `HubService.transmitEnabled`'s doc comment for what it
                // gates and the force-unkey behavior when switched off
                // mid-transmission.
                Toggle("settings.rigctld.enableTransmit", isOn: Binding(
                    get: { hub.transmitEnabled },
                    set: { enabled in
                        // As a hub client this is the hub's own switch.
                        if RigctldSettings.isHubClient { hub.send(.setTransmitEnabled(enabled)) }
                        else { hub.transmitEnabled = enabled }
                    }
                ))
                    .disabled(RigctldSettings.isHubClient && hub.connectionState != .connected)
                Text(RigctldSettings.isHubClient ? "settings.rigctld.hubTransmitNote" : "settings.rigctld.whenOffPttMox")
                    .font(.caption)
                    .foregroundStyle(.secondary)

                Picker("common.connection", selection: $connectionMode) {
                    Text("settings.rigctld.localUsb").tag(RigctldSettings.ConnectionMode.local)
                    Text("settings.rigctld.remotePi").tag(RigctldSettings.ConnectionMode.remote)
                    Text("settings.rigctld.hub").tag(RigctldSettings.ConnectionMode.hub)
                }
                .pickerStyle(.segmented)
                Text("settings.rigctld.changingThisRequiresRestarting")
                    .font(.caption)
                    .foregroundStyle(.secondary)

                switch connectionMode {
                case .local:
                    HStack {
                        Picker("rigctld", selection: $binaryChoice) {
                            Text("settings.rigctld.automaticRecommended").tag(RigctldBinary.Choice.automatic)
                            Text("settings.rigctld.builtIn \(builtInVersion.map { "Hamlib \($0)" } ?? "Hamlib")").tag(RigctldBinary.Choice.builtIn)
                            if !availableBinaryPaths.isEmpty {
                                Divider()
                                ForEach(availableBinaryPaths, id: \.self) { path in
                                    Text(path).tag(RigctldBinary.Choice.path(path))
                                }
                            }
                        }
                        Button("common.choose") { chooseBinaryPath() }
                    }
                    TextField("settings.rigctld.modelNumber", value: $modelNumber, format: .number.grouping(.never))
                    Picker("settings.rigctld.serialDevice", selection: $devicePath) {
                        ForEach(availableDevices, id: \.self) { device in
                            Text((device as NSString).lastPathComponent).tag(device)
                        }
                    }
                    Picker("settings.rigctld.baudRate", selection: $baudRate) {
                        ForEach(baudRateOptionsIncludingCurrent, id: \.self) { rate in
                            Text("\(rate)").tag(rate)
                        }
                    }
                    Picker("settings.rigctld.pttPort", selection: $pttPort) {
                        Text("settings.rigctld.noneUseCatOn").tag("")
                        ForEach(availableDevices, id: \.self) { device in
                            Text((device as NSString).lastPathComponent).tag(device)
                        }
                    }
                case .remote:
                    TextField("settings.rigctld.piHostname", text: $remoteHost, prompt: Text("e.g. raspberrypi.tailnet-name.ts.net"))
                        .frame(maxWidth: 280)
                case .hub:
                    TextField("settings.rigctld.hubHostname", text: $hubHost, prompt: Text(verbatim: "raspberrypi"))
                        .frame(maxWidth: 280)
                    Text("settings.rigctld.hubNote")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: 380, alignment: .leading)
                        .fixedSize(horizontal: false, vertical: true)
                }

                if connectionMode != .hub {
                    RigctldVersionBox(connectionMode: connectionMode, binaryChoice: binaryChoice, modelNumber: modelNumber, remoteHost: remoteHost, inUse: hub.rigctldBinaryInUse)
                }
            }
            .padding(.top, 8)
        }
    }

    private func save() {
        RigctldSettings.connectionMode = connectionMode
        RigctldSettings.remoteHost = remoteHost
        RigctldSettings.hubHost = hubHost
        RigctldBinary.choice = binaryChoice
        RigctldSettings.modelNumber = modelNumber
        RigctldSettings.devicePath = devicePath
        RigctldSettings.baudRate = baudRate
        RigctldSettings.pttPort = pttPort
        // Saved either way; "Later" just keeps this launch on its current
        // connection until the next quit/reopen.
        if connectionNeedsRestart {
            showRestartPrompt = true
        } else {
            dismiss()
        }
    }

    /// Opens a file browser rooted at the standard Homebrew bin directory,
    /// for a `rigctld` somewhere other than `RigctldBinary.searchPaths`.
    /// The pick is used as is, even if too old (the version box warns).
    private func chooseBinaryPath() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.prompt = String(localized: "settings.rigctld.choose")
        panel.directoryURL = URL(fileURLWithPath: "/opt/homebrew/bin", isDirectory: true)

        guard panel.runModal() == .OK, let url = panel.url else { return }
        binaryChoice = .path(url.path)
        if !availableBinaryPaths.contains(url.path) {
            availableBinaryPaths.append(url.path)
            availableBinaryPaths.sort()
        }
    }

    /// The standard baud rate list, plus the currently configured value if
    /// it's something else (e.g. set by hand before this dropdown existed)
    /// — so opening this sheet never silently discards an existing choice.
    private var baudRateOptionsIncludingCurrent: [Int] {
        Self.baudRateOptions.contains(baudRate)
            ? Self.baudRateOptions
            : (Self.baudRateOptions + [baudRate]).sorted()
    }

    /// Scans `/dev` for serial devices (macOS exposes each serial adapter as
    /// both a "tty." and "cu." entry) so the dropdown reflects whatever's
    /// actually plugged in right now, rather than a hardcoded guess. Feeds
    /// both the "Serial device" and "PTT port" pickers, since they're
    /// drawing from the same universe of devices. Keeps the currently
    /// configured device(s) in the list even if unplugged, so an offline
    /// rig/interface doesn't lose its setting.
    private func refreshAvailableDevices() {
        var devices = (try? FileManager.default.contentsOfDirectory(atPath: "/dev"))?
            .filter { $0.hasPrefix("tty.") || $0.hasPrefix("cu.") }
            .map { "/dev/" + $0 }
            .sorted() ?? []
        for configured in [devicePath, pttPort] where !configured.isEmpty && !devices.contains(configured) {
            devices.append(configured)
        }
        availableDevices = devices.sorted()
    }

    /// The installed copies Automatic would consider (whichever of
    /// `RigctldBinary.searchPaths` exist), offered as explicit choices
    /// too. Keeps a chosen custom path in the list, so a nonstandard
    /// install location isn't silently dropped.
    private func refreshAvailableBinaryPaths() {
        var paths = RigctldBinary.searchPaths.filter { FileManager.default.isExecutableFile(atPath: $0) }
        if case .path(let chosen) = binaryChoice, !paths.contains(chosen) {
            paths.append(chosen)
        }
        availableBinaryPaths = paths.sorted()
    }
}

/// The rigctld tab's version box, following the tab's *edited* values (not
/// the saved ones), so picking another binary or typing a host shows that
/// one's version before Done. Two sources: "Uses" (Local only) resolves the
/// picked choice the way a start would (`RigctldBinary.resolve`: which copy,
/// its version, and why — with a warning when an explicitly chosen copy is
/// too old or lacks the model); "Running" asks whatever rigctld is
/// listening on port 4532 (localhost, or the Pi) over its own short-lived
/// connection (`RigctldClient.readHamlibVersion`) — the only way to see the
/// Pi's version, and in Local mode it can differ from the binary when an
/// already-running rigctld was adopted.
private struct RigctldVersionBox: View {
    let connectionMode: RigctldSettings.ConnectionMode
    let binaryChoice: RigctldBinary.Choice
    let modelNumber: Int
    let remoteHost: String
    /// What this session's last Local start launched (`HubService.
    /// rigctldBinaryInUse`), which can differ from `resolution` after an
    /// edit, an install or an uninstall.
    let inUse: RigctldBinary.Resolution?

    private enum Lookup: Equatable {
        case checking
        case found(String)
        case unavailable(String)
    }

    private struct Inputs: Equatable {
        var connectionMode: RigctldSettings.ConnectionMode
        var binaryChoice: RigctldBinary.Choice
        var modelNumber: Int
        var remoteHost: String
        var refreshCount: Int
    }

    @State private var installed: Lookup = .checking
    @State private var resolution: RigctldBinary.Resolution?
    @State private var running: Lookup = .checking
    @State private var refreshCount = 0

    var body: some View {
        GroupBox("common.version") {
            VStack(alignment: .leading, spacing: 6) {
                if connectionMode == .local {
                    row(String(localized: "settings.rigctld.uses"), installed)
                    if let resolution {
                        Text(resolution.summary)
                            .font(.caption)
                            .foregroundStyle(.secondary)
                            .textSelection(.enabled)
                            .fixedSize(horizontal: false, vertical: true)
                        if let warning = resolution.warning {
                            Label(warning, systemImage: "exclamationmark.triangle.fill")
                                .font(.caption)
                                .foregroundStyle(.orange)
                                .fixedSize(horizontal: false, vertical: true)
                        }
                    }
                }
                row(connectionMode == .local ? String(localized: "settings.rigctld.running") : String(localized: "settings.rigctld.runningOnPi"), running)
                if connectionMode == .local, let inUse, inUse != resolution {
                    Text("settings.rigctld.startedThisSession \(inUse.summary)")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .textSelection(.enabled)
                        .fixedSize(horizontal: false, vertical: true)
                }
                HStack {
                    Spacer()
                    Button("common.refresh") { refreshCount += 1 }
                        .disabled(installed == .checking || running == .checking)
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(4)
        }
        .task(id: Inputs(connectionMode: connectionMode, binaryChoice: binaryChoice, modelNumber: modelNumber, remoteHost: remoteHost, refreshCount: refreshCount)) {
            await lookUp()
        }
    }

    private func row(_ label: String, _ lookup: Lookup) -> some View {
        HStack(alignment: .firstTextBaseline) {
            Text(label)
                .frame(width: 90, alignment: .leading)
            switch lookup {
            case .checking:
                Text("common.checking").foregroundStyle(.secondary)
            case .found(let version):
                Text(version).textSelection(.enabled)
            case .unavailable(let reason):
                Text(reason).foregroundStyle(.secondary)
            }
        }
        .font(.callout)
    }

    private func lookUp() async {
        installed = .checking
        resolution = nil
        running = .checking
        // Typing a host restarts this task per keystroke; wait until it
        // settles before connecting anywhere.
        try? await Task.sleep(for: .milliseconds(400))
        guard !Task.isCancelled else { return }

        switch connectionMode {
        case .local:
            let resolved = await RigctldBinary.resolve(binaryChoice, model: modelNumber)
            let binaryResult: Lookup = if let path = resolved.path {
                await Self.binaryVersion(atPath: path)
            } else {
                .unavailable(String(localized: "settings.rigctld.noUsableRigctld"))
            }
            guard !Task.isCancelled else { return }
            resolution = resolved
            installed = binaryResult
            let liveResult = await Self.runningVersion(host: "127.0.0.1")
            guard !Task.isCancelled else { return }
            running = liveResult
        case .remote:
            let host = remoteHost.trimmingCharacters(in: .whitespaces)
            let result: Lookup = host.isEmpty ? .unavailable(String(localized: "settings.rigctld.noPiHostnameSet")) : await Self.runningVersion(host: host)
            guard !Task.isCancelled else { return }
            running = result
        case .hub:
            break  // The box isn't shown: the hub runs its own rigctld.
        }
    }

    /// `rigctld --version` prints e.g. "rigctld Hamlib 4.7.2 2026-06-21T…
    /// SHA=40f63488f 64-bit"; the leading program name is dropped to match
    /// what `\dump_caps` reports for the running one.
    nonisolated private static func binaryVersion(atPath path: String) async -> Lookup {
        guard FileManager.default.isExecutableFile(atPath: path) else {
            return .unavailable(String(localized: "settings.rigctld.noRigctldAtThis"))
        }
        return await Task.detached {
            let proc = Process()
            proc.executableURL = URL(fileURLWithPath: path)
            proc.arguments = ["--version"]
            let pipe = Pipe()
            proc.standardOutput = pipe
            proc.standardError = pipe
            do {
                try proc.run()
            } catch {
                return .unavailable(String(localized: "settings.rigctld.couldntRunRigctld"))
            }
            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            proc.waitUntilExit()
            let line = (String(data: data, encoding: .utf8) ?? "")
                .split(whereSeparator: \.isNewline).first.map(String.init) ?? ""
            let version = line.hasPrefix("rigctld ") ? String(line.dropFirst("rigctld ".count)) : line
            return version.isEmpty ? .unavailable(String(localized: "settings.rigctld.noVersionReported")) : .found(version)
        }.value
    }

    nonisolated private static func runningVersion(host: String) async -> Lookup {
        let client = RigctldClient(host: host, port: 4532)
        // A refused connection doesn't fail an NWConnection, it waits — so
        // "nothing listening" takes the whole timeout. Localhost answers at
        // once if anything is there; the Pi gets the hub's usual 5 s.
        let isLocal = host == "127.0.0.1"
        do {
            try await client.connect(timeout: .seconds(isLocal ? 1 : 5))
        } catch {
            return .unavailable(isLocal ? String(localized: "common.notRunning") : String(localized: "settings.rigctld.unreachable"))
        }
        do {
            if let version = try await client.readHamlibVersion() {
                return .found(version)
            }
            return .unavailable(String(localized: "settings.rigctld.noVersionReported"))
        } catch {
            await client.disconnect()
            return .unavailable(String(localized: "settings.rigctld.noReplyFromRigctld"))
        }
    }
}

/// Sound card input selection, ahead of features that will need it (e.g. a
/// waterfall/spectrum display). Applies instantly via `@AppStorage`, same
/// as `AppearanceSettingsTab` below — picking from an enumerated device
/// list has no invalid-input failure mode, unlike the rigctld tab's free-
/// text fields.
private struct AudioSettingsTab: View {
    @AppStorage(TransmitHold.cwHangKey) private var txHold = TransmitHold.defaultCWHang
    @EnvironmentObject private var hub: HubService
    @AppStorage(AudioInputSettings.deviceUIDKey) private var inputDeviceUID = ""
    @AppStorage(AudioOutputSettings.deviceUIDKey) private var outputDeviceUID = ""
    @AppStorage(TXAudioOutputSettings.deviceUIDKey) private var txOutputDeviceUID = ""
    @AppStorage(FreeDVMicrophoneSettings.deviceUIDKey) private var freeDVMicrophoneUID = ""
    @State private var availableInputDevices: [AudioInputDevice] = []
    @State private var availableOutputDevices: [AudioOutputDevice] = []

    var body: some View {
        Form {
            Picker("settings.audioSettings.inputDevice", selection: $inputDeviceUID) {
                Text("common.systemDefault").tag("")
                ForEach(availableInputDevices) { device in
                    Text(device.name).tag(device.uid)
                }
            }
            Picker("settings.audioSettings.outputDevice", selection: $outputDeviceUID) {
                Text("common.systemDefault").tag("")
                ForEach(availableOutputDevices) { device in
                    Text(device.name).tag(device.uid)
                }
            }
            Text("settings.audioSettings.changingThisRequiresReconnecting")
                .font(.caption)
                .foregroundStyle(.secondary)
            Picker("settings.audioSettings.transmitAudioOutput", selection: $txOutputDeviceUID) {
                Text("common.none").tag("")
                ForEach(availableOutputDevices) { device in
                    Text(device.name).tag(device.uid)
                }
            }
            Text("settings.audioSettings.localModeWhereAn")
                .font(.caption)
                .foregroundStyle(.secondary)
            Picker("settings.audioSettings.freeDVMicrophone", selection: $freeDVMicrophoneUID) {
                Text("common.systemDefault").tag("")
                ForEach(availableInputDevices) { device in
                    Text(device.name).tag(device.uid)
                }
            }
            Text("settings.audioSettings.freeDVMicrophoneHelp")
                .font(.caption)
                .foregroundStyle(.secondary)
            LabeledContent("settings.audioSettings.squelchHangTime") {
                HStack {
                    Slider(value: $hub.squelchHangTime, in: AudioPlaybackSettings.squelchHangTimeRange, step: 0.1)
                    Text(String(format: "%.1f s", hub.squelchHangTime))
                        .monospacedDigit()
                        .frame(width: 44, alignment: .trailing)
                }
            }
            Text("settings.audioSettings.squelchHangTimeHelp")
                .font(.caption)
                .foregroundStyle(.secondary)
            LabeledContent("localSDR.txHold") {
                HStack {
                    Slider(value: $txHold, in: TransmitHold.cwHangRange, step: 0.1)
                    Text(String(format: "%.1f s", txHold))
                        .monospacedDigit()
                        .frame(width: 44, alignment: .trailing)
                }
            }
            Text("localSDR.txHoldHelp")
                .font(.caption)
                .foregroundStyle(.secondary)
            LabeledContent("settings.audioSettings.outputBoost") {
                HStack {
                    Slider(value: $hub.audioOutputBoostDb, in: AudioPlaybackSettings.outputBoostDbRange, step: 1)
                    Text(hub.audioOutputBoostDb == 0 ? "0 dB" : String(format: "+%.0f dB", hub.audioOutputBoostDb))
                        .monospacedDigit()
                        .frame(width: 52, alignment: .trailing)
                }
            }
            Text("settings.audioSettings.outputBoostHelp")
                .font(.caption)
                .foregroundStyle(.secondary)
        }
        .padding(.top, 8)
        .onAppear {
            refreshAvailableInputDevices()
            refreshAvailableOutputDevices()
        }
    }

    /// Keeps the currently configured device in the list even if it's not
    /// currently plugged in, so an offline sound card doesn't lose its
    /// setting — same reasoning as `SettingsView.refreshAvailableDevices`.
    private func refreshAvailableInputDevices() {
        var devices = AudioInputDeviceLister.availableInputDevices()
        for uid in [inputDeviceUID, freeDVMicrophoneUID] where !uid.isEmpty && !devices.contains(where: { $0.uid == uid }) {
            devices.append(AudioInputDevice(id: 0, uid: uid, name: String(localized: "settings.audioSettings.notConnected \(uid)")))
        }
        availableInputDevices = devices
    }

    /// Same reasoning as `refreshAvailableInputDevices`.
    private func refreshAvailableOutputDevices() {
        var devices = AudioOutputDeviceLister.availableOutputDevices()
        for uid in [outputDeviceUID, txOutputDeviceUID] where !uid.isEmpty && !devices.contains(where: { $0.uid == uid }) {
            devices.append(AudioOutputDevice(id: 0, uid: uid, name: String(localized: "settings.audioSettings.notConnected \(uid)")))
        }
        availableOutputDevices = devices
    }
}

/// Other devices on the network: the WPSD hotspot's callsign lookup (see
/// `WPSDCallsignMonitor`) and admin login (Tools → WPSD Control Panel; the
/// password in the keychain, `WPSDAdminCredentials`, handled like the
/// KiwiSDR's) and the MyKiwiSDR window's KiwiSDR. Applies
/// instantly, same reasoning as `AudioSettingsTab`: a wrong host just fails
/// harmlessly (no callsign shown, or a connect error in the MyKiwiSDR
/// window), not a broken process launch like the rigctld tab's binary path,
/// so there's no accidental-edit risk worth a Cancel/Done escape hatch here.
///
/// The KiwiSDR password goes to the login keychain (`LocalSDRPassword`),
/// read and written off the main actor: macOS may show its keychain prompt,
/// and on the main actor that froze the app. It's written when the field
/// loses focus, on Return, and when the tab goes away; the MyKiwiSDR window
/// reads it at each connect.
private struct DevicesSettingsTab: View {
    @AppStorage(WPSDSettings.enabledKey) private var enabled = false
    @AppStorage(WPSDSettings.hostKey) private var host = ""
    @AppStorage(LocalSDRModel.hostKey) private var kiwiHost = ""
    @AppStorage(DXSpotStore.hostKey) private var dxClusterHost = ""
    @AppStorage(LocalSDRModel.rtlHostKey) private var rtlHost = ""
    @AppStorage(LocalSDRModel.rtlPPMKey) private var rtlPPM = 0
    @State private var kiwiPassword = ""
    /// What the keychain holds, so only a change is written. Nil until read.
    @State private var storedPassword: String?
    @FocusState private var passwordFocused: Bool
    @AppStorage(WPSDAdminCredentials.userKey) private var wpsdAdminUser = ""
    @State private var wpsdPassword = ""
    /// What the keychain holds, so only a change is written. Nil until read.
    @State private var storedWPSDPassword: String?
    @FocusState private var wpsdPasswordFocused: Bool

    var body: some View {
        // Scrolls like the Logbook tab: the hotspot login, KiwiSDR, RTL-SDR
        // and DX cluster sections don't fit the window's height.
        ScrollView {
        Form {
            Section("settings.devices.c4fmHotspot") {
                Toggle("settings.c4fmSettings.showReceivedCallsignVia", isOn: $enabled)
                TextField("settings.c4fmSettings.hotspotAddress", text: $host, prompt: Text("e.g. 192.168.1.50"))
                TextField("settings.devices.wpsdAdminUser", text: $wpsdAdminUser,
                          prompt: Text(verbatim: WPSDAdminCredentials.defaultUser))
                SecureField("settings.devices.wpsdAdminPassword", text: $wpsdPassword)
                    .focused($wpsdPasswordFocused)
                    .disabled(storedWPSDPassword == nil)
                    .onSubmit(saveWPSDPassword)
                Text("settings.devices.wpsdAdminHelp")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: 420, alignment: .leading)
                    .fixedSize(horizontal: false, vertical: true)
            }
            Section {
                TextField("settings.devices.kiwiAddress", text: $kiwiHost, prompt: Text(verbatim: "kiwisdr.local:8073"))
                    .fontDesign(.monospaced)
                SecureField("localSDR.password", text: $kiwiPassword)
                    .focused($passwordFocused)
                    .disabled(storedPassword == nil)
                    .onSubmit(savePassword)
            } header: {
                Text(verbatim: "KiwiSDR")
                    .padding(.top, 12)
            }
            Section {
                TextField("settings.devices.rtlAddress", text: $rtlHost, prompt: Text(verbatim: "raspberrypi:1234"))
                    .fontDesign(.monospaced)
                Stepper(value: $rtlPPM, in: -200...200) {
                    Text("settings.devices.rtlPPM \(rtlPPM)")
                }
                Text("settings.devices.rtlHelp")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: 420, alignment: .leading)
                    .fixedSize(horizontal: false, vertical: true)
            } header: {
                Text(verbatim: "RTL-SDR")
                    .padding(.top, 12)
            }
            Section {
                TextField("settings.devices.dxClusterNode", text: $dxClusterHost,
                          prompt: Text(verbatim: DXSpotStore.defaultHost))
                    .fontDesign(.monospaced)
                Text("settings.devices.dxClusterHelp")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: 420, alignment: .leading)
                    .fixedSize(horizontal: false, vertical: true)
            } header: {
                Text("settings.devices.dxCluster")
                    .padding(.top, 12)
            }
        }
        .padding(.top, 8)
        }
        .task {
            let saved = await Task.detached { LocalSDRPassword.read() }.value
            kiwiPassword = saved
            storedPassword = saved
            let wpsd = await Task.detached { WPSDAdminCredentials.readPassword() }.value
            wpsdPassword = wpsd
            storedWPSDPassword = wpsd
        }
        .onChange(of: passwordFocused) { _, focused in
            if !focused { savePassword() }
        }
        .onChange(of: wpsdPasswordFocused) { _, focused in
            if !focused { saveWPSDPassword() }
        }
        .onDisappear {
            savePassword()
            saveWPSDPassword()
        }
    }

    private func saveWPSDPassword() {
        guard let stored = storedWPSDPassword, wpsdPassword != stored else { return }
        let password = wpsdPassword
        storedWPSDPassword = password
        Task.detached { WPSDAdminCredentials.writePassword(password) }
    }

    private func savePassword() {
        guard let stored = storedPassword, kiwiPassword != stored else { return }
        let password = kiwiPassword
        storedPassword = password
        Task.detached { LocalSDRPassword.write(password) }
    }
}

/// Per-band HOME channel frequencies (see `HomeBand`/`HomeFrequencySettings`)
/// — the FM/C4FM menu page's HOME button jumps to whichever of these matches
/// the current frequency's band group, since the rig itself has no CAT way
/// to read/recall its own HOME channels. Applies instantly via `@AppStorage`,
/// same reasoning as `AudioSettingsTab`/`DevicesSettingsTab` — any value here is
/// a valid frequency, no invalid-input failure mode worth a Cancel/Done
/// escape hatch.
private struct HomeFrequencySettingsTab: View {
    var body: some View {
        Form {
            ForEach(HomeBand.allCases, id: \.self) { band in
                HomeFrequencyField(band: band)
            }
        }
        .padding(.top, 8)
    }
}

/// The operator's own callsign/grid — see `StationSettings`. Used by the
/// FT8 window's PSK Reporter upload, the CW macros and the logbook. Applies instantly via `@AppStorage`,
/// same reasoning as the other non-rigctld tabs: an empty or malformed
/// value just means a blank/garbage reporter field later, not a broken
/// process launch.
private struct StationSettingsTab: View {
    @AppStorage(StationSettings.callsignKey) private var callsign = ""
    @AppStorage(StationSettings.gridSquareKey) private var gridSquare = ""

    var body: some View {
        Form {
            TextField("common.callsign", text: $callsign, prompt: Text("settings.stationSettings.eGW1aw"))
            TextField("settings.stationSettings.gridSquare", text: $gridSquare, prompt: Text("settings.stationSettings.eGFN31pr"))
        }
        .padding(.top, 8)
    }
}

/// External logbook — see `LogbookSettings`/`MacLoggerDX`. Applies
/// instantly via `@AppStorage` like the other non-rigctld tabs. The status
/// lines only report what can be seen from here (MacLoggerDX's process,
/// its preferences, its log file read-only); the UDP link can't be
/// checked without logging something, so there's no test send.
private struct LogbookSettingsTab: View {
    @AppStorage(LogbookSettings.loggerKey) private var loggerRawValue = LogbookSettings.Logger.none.rawValue
    @AppStorage(LogbookSettings.macLoggerDXLogPathKey) private var logPathOverride = ""
    @AppStorage(LogbookSettings.macLoggerDXUDPHostKey) private var udpHost = LogbookSettings.defaultUDPHost
    @AppStorage(LogbookSettings.macLoggerDXUDPPortKey) private var udpPort = LogbookSettings.defaultUDPPort

    @State private var status: Status?

    private struct Status {
        var isRunning: Bool
        var listensForWSJTX: Bool?
        var logPath: String?
        var summary: Result<MacLoggerDX.LogSummary, MacLoggerDX.LogError>?
    }

    private var logger: Binding<LogbookSettings.Logger> {
        Binding(
            get: { LogbookSettings.Logger(rawValue: loggerRawValue) ?? .none },
            set: { loggerRawValue = $0.rawValue }
        )
    }

    var body: some View {
        // Scrolls like the rigctld tab: MacLoggerDX's and Wavelog's
        // sections together don't fit the window's ideal height.
        ScrollView {
            Form {
                Picker("settings.logbookSettings.logger", selection: logger) {
                    ForEach(LogbookSettings.Logger.allCases, id: \.self) { option in
                        Text(option.displayName).tag(option)
                    }
                }

                if logger.wrappedValue == .macLoggerDX {
                    macLoggerDXSection
                }

                WavelogSettingsSection()
            }
            .padding(.top, 8)
        }
        .task(id: TaskKey(logger: loggerRawValue, path: logPathOverride)) { await refresh() }
    }

    private struct TaskKey: Equatable {
        var logger: String
        var path: String
    }

    @ViewBuilder
    private var macLoggerDXSection: some View {
        Section {
            LabeledContent("settings.macLoggerDX.file") {
                Text(status == nil ? String(localized: "common.checking") : status?.logPath ?? String(localized: "common.notFound"))
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .textSelection(.enabled)
                    .help(status?.logPath ?? "")
            }
            LabeledContent("settings.macLoggerDX.contents") {
                logSummaryText
            }
            HStack {
                Button("common.choose", action: chooseLogFile)
                if !logPathOverride.isEmpty {
                    Button("settings.macLoggerDX.useMacLoggerDXsLog") { logPathOverride = "" }
                }
            }
        } header: {
            sectionHeader(String(localized: "settings.macLoggerDX.logFileReadOnly"))
        }

        Section {
            TextField("common.host", text: $udpHost, prompt: Text(LogbookSettings.defaultUDPHost))
                .frame(maxWidth: 240)
            TextField("common.port", value: $udpPort, format: .number.grouping(.never))
                .frame(maxWidth: 120)
            LabeledContent("MacLoggerDX") {
                macLoggerDXStatusText
            }
            Button("settings.macLoggerDX.checkAgain") { Task { await refresh() } }
        } header: {
            sectionHeader(String(localized: "settings.macLoggerDX.loggingWsjtXUdp"))
        }
    }

    private func sectionHeader(_ title: String) -> some View {
        Text(title)
            .font(.headline)
            .padding(.top, 12)
    }

    @ViewBuilder
    private var logSummaryText: some View {
        switch status?.summary {
        case nil:
            Text(status == nil ? "common.checking" : "—").foregroundStyle(.secondary)
        case .success(let summary):
            Text(Self.describe(summary))
        case .failure(let error):
            Text(error.description).foregroundStyle(.red)
        }
    }

    @ViewBuilder
    private var macLoggerDXStatusText: some View {
        if let status {
            if !status.isRunning {
                Text("common.notRunning").foregroundStyle(.orange)
            } else if status.listensForWSJTX == false {
                Text("settings.macLoggerDX.runningButNotListening")
                    .foregroundStyle(.orange)
            } else {
                Text("settings.macLoggerDX.running")
            }
        } else {
            Text("common.checking").foregroundStyle(.secondary)
        }
    }

    private static func describe(_ summary: MacLoggerDX.LogSummary) -> String {
        let qsos = summary.qsoCount, calls = summary.callCount
        guard let last = summary.lastQSO else {
            return String(localized: "settings.macLoggerDX.logSummary \(qsos) \(calls)")
        }
        return String(localized: "settings.macLoggerDX.logSummaryLast \(qsos) \(calls) \(last.formatted(date: .abbreviated, time: .omitted))")
    }

    private func refresh() async {
        guard logger.wrappedValue == .macLoggerDX else {
            status = nil
            return
        }
        let path = LogbookSettings.macLoggerDXLogPath
        // Off the main actor: the read can wait up to a second on
        // MacLoggerDX's lock.
        status = await Task.detached {
            Status(
                isRunning: MacLoggerDX.isRunning,
                listensForWSJTX: MacLoggerDX.listensForWSJTXUDP,
                logPath: path,
                summary: path.map { path in Result { () throws(MacLoggerDX.LogError) in try MacLoggerDX.readSummary(path: path) } }
            )
        }.value
    }

    private func chooseLogFile() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.message = String(localized: "settings.macLoggerDX.chooseAMacLoggerDXLog")
        if let current = LogbookSettings.macLoggerDXLogPath {
            panel.directoryURL = URL(fileURLWithPath: current).deletingLastPathComponent()
        }
        if panel.runModal() == .OK, let url = panel.url {
            logPathOverride = url.path
        }
    }
}

/// Wavelog, logged to as well as the Logger above — see `Wavelog` (API
/// v2), `LogbookSettings.wavelog*`. The API token lives in the keychain
/// (`WavelogToken`), written as it's typed; it needs the `qso:write` and
/// `station:read` scopes, plus `radio:write` for CAT. Station locations
/// are fetched only on Refresh (or the first time the token and URL are
/// both set), and Test is the API's own dry run: token, scope and location
/// checked, nothing written. CAT (`WavelogRadioReporter`) has no dry run;
/// its status line is the last real update's outcome. Tuning from
/// Wavelog (`WavelogTuneListener`) needs no token: Wavelog's page calls
/// this Mac directly.
private struct WavelogSettingsSection: View {
    @EnvironmentObject private var radioReporter: WavelogRadioReporter
    @EnvironmentObject private var tuner: WavelogTuneListener
    @AppStorage(LogbookSettings.wavelogTuneEnabledKey) private var tuneEnabled = false
    @AppStorage(LogbookSettings.wavelogTunePortKey) private var tunePort = Int(LogbookSettings.defaultWavelogTunePort)
    @AppStorage(LogbookSettings.wavelogEnabledKey) private var enabled = false
    @AppStorage(LogbookSettings.wavelogCATEnabledKey) private var catEnabled = false
    @AppStorage(LogbookSettings.wavelogRadioNameKey) private var radioName = ""
    @AppStorage(LogbookSettings.wavelogURLKey) private var url = ""
    @AppStorage(LogbookSettings.wavelogStationIDKey) private var stationID = ""
    @AppStorage(LogbookSettings.wavelogStationNameKey) private var stationName = ""
    @AppStorage(LogbookSettings.wavelogStationCallsignKey) private var stationCallsign = ""
    @AppStorage(StationSettings.callsignKey) private var myCallsign = ""

    @State private var token = WavelogToken.read()
    @State private var stations: [Wavelog.Station]?
    @State private var isBusy = false
    @State private var status: (text: String, ok: Bool)?

    var body: some View {
        Section {
            Toggle("settings.wavelogSettings.alsoLogQSOsTo", isOn: $enabled)
            Toggle("settings.wavelogSettings.sendRigFrequencyAnd", isOn: $catEnabled)
                .help("settings.wavelogSettings.wavelogsQsoFormAnd")
            Toggle("settings.wavelogSettings.tuneTheRigFrom", isOn: $tuneEnabled)
                .help("settings.wavelogSettings.clickingASpotIn")
            if enabled || catEnabled || tuneEnabled {
                TextField("URL", text: $url, prompt: Text("https://log.example.org"))
                    .frame(maxWidth: 360)
                SecureField("settings.wavelogSettings.apiToken", text: $token, prompt: Text("wl2_…"))
                    .frame(maxWidth: 360)
                    .onChange(of: token) { _, new in
                        WavelogToken.write(new.trimmingCharacters(in: .whitespacesAndNewlines))
                    }
                    .help("settings.wavelogSettings.anApiV2Token")
                if isV1Key {
                    Text("settings.wavelogSettings.thisLooksLikeAn")
                        .foregroundStyle(.orange).font(.callout)
                }
            }
            if enabled {
                HStack {
                    Picker("settings.wavelogSettings.stationLocation", selection: stationSelection) {
                        if stationID.isEmpty {
                            Text("common.none").tag("")
                        }
                        ForEach(stationChoices) { station in
                            Text(Self.label(for: station)).tag(station.id)
                        }
                    }
                    .frame(maxWidth: 360)
                    Button("common.refresh", action: refreshStations)
                        .disabled(isBusy || !hasCredentials || isV1Key)
                }
                if let mismatch = callsignMismatch {
                    Text(mismatch).foregroundStyle(.orange).font(.callout)
                }
                HStack {
                    Button("settings.wavelogSettings.test", action: test)
                        .disabled(isBusy || !hasCredentials || isV1Key || stationID.isEmpty)
                    if isBusy {
                        ProgressView().controlSize(.small)
                    } else if let status {
                        Text(status.text)
                            .foregroundStyle(status.ok ? .green : .red)
                            .textSelection(.enabled)
                    }
                }
            }
            if catEnabled {
                TextField("settings.wavelogSettings.radioName", text: $radioName, prompt: Text(LogbookSettings.defaultWavelogRadioName))
                    .frame(maxWidth: 360)
                    .help("settings.wavelogSettings.theRadioWavelogShows")
                catStatus
            }
            if tuneEnabled {
                TextField("settings.wavelogSettings.listenOnPort", value: $tunePort, format: .number.grouping(.never))
                    .frame(maxWidth: 200)
                    .help("settings.wavelogSettings.thePortInWavelogs")
                tuneStatus
            }
        } header: {
            Text("Wavelog")
                .font(.headline)
                .padding(.top, 12)
        }
        .task(id: enabled) {
            if enabled, stations == nil, hasCredentials, !isV1Key { refreshStations() }
        }
        .onChange(of: CATSettingsKey(enabled: catEnabled, url: url, token: trimmedToken, radio: radioName)) {
            radioReporter.resend()
        }
        .onChange(of: TuneSettingsKey(enabled: tuneEnabled, port: tunePort)) {
            tuner.applySettings()
        }
    }

    private struct TuneSettingsKey: Equatable {
        let enabled: Bool, port: Int
    }

    @ViewBuilder private var tuneStatus: some View {
        switch tuner.state {
        case .off:
            EmptyView()
        case .failed(let message):
            Text(message).foregroundStyle(.red).textSelection(.enabled)
        case .listening(let port):
            if let event = tuner.lastEvent {
                Text("\(event.text) (\(event.at.formatted(date: .omitted, time: .standard)))")
                    .foregroundStyle(event.ok ? .green : .orange)
                    .textSelection(.enabled)
            } else if WavelogTuneRequest.origin(ofWavelogURL: url) == nil {
                Text("settings.wavelogSettings.setTheWavelogUrl").foregroundStyle(.orange)
            } else {
                Text("settings.wavelogSettings.listeningOn1270 \(String(port))").foregroundStyle(.secondary)
            }
        }
    }

    private struct CATSettingsKey: Equatable {
        let enabled: Bool, url: String, token: String, radio: String
    }

    @ViewBuilder private var catStatus: some View {
        if let result = radioReporter.lastResult {
            if let error = result.error {
                Text(error).foregroundStyle(.red).textSelection(.enabled)
            } else {
                Text("settings.wavelogSettings.wavelogUpdated \(result.at.formatted(date: .omitted, time: .standard))").foregroundStyle(.green)
            }
        } else {
            Text("settings.wavelogSettings.sentOnceTheRig").foregroundStyle(.secondary)
        }
    }

    private var trimmedToken: String {
        token.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private var hasCredentials: Bool {
        !url.trimmingCharacters(in: .whitespaces).isEmpty && !trimmedToken.isEmpty
    }

    /// v1 keys are "wl" + hex; v2 refuses them with a less helpful message.
    private var isV1Key: Bool {
        !trimmedToken.isEmpty && !trimmedToken.hasPrefix(Wavelog.tokenPrefix)
    }

    /// The fetched list, or the saved pick alone until it's fetched.
    private var stationChoices: [Wavelog.Station] {
        if let stations { return stations }
        guard !stationID.isEmpty else { return [] }
        return [Wavelog.Station(id: stationID, name: stationName, callsign: stationCallsign, gridsquare: "", isActive: false)]
    }

    private var stationSelection: Binding<String> {
        Binding(
            get: { stationID },
            set: { id in
                stationID = id
                let station = stationChoices.first { $0.id == id }
                stationName = station?.name ?? ""
                stationCallsign = station?.callsign ?? ""
                status = nil
            }
        )
    }

    /// API v2 doesn't refuse a record whose station callsign isn't the
    /// location's (v1 did): it files it under the location's callsign.
    private var callsignMismatch: String? {
        let mine = myCallsign.trimmingCharacters(in: .whitespaces)
        guard !mine.isEmpty, !stationCallsign.isEmpty, mine.uppercased() != stationCallsign.uppercased() else { return nil }
        return String(localized: "settings.wavelogSettings.settingsStationsCallsignIsnt \(mine.uppercased()) \(stationCallsign) \(stationCallsign) \(mine.uppercased())")
    }

    private static func label(for station: Wavelog.Station) -> String {
        let name = station.name.isEmpty ? String(localized: "settings.wavelogSettings.location \(station.id)") : station.name
        return station.callsign.isEmpty ? name : "\(name) (\(station.callsign))"
    }

    private func refreshStations() {
        let base = url, token = trimmedToken
        isBusy = true
        status = nil
        Task {
            defer { isBusy = false }
            do throws(Wavelog.APIError) {
                let list = try await Wavelog.stations(base: base, token: token)
                stations = list
                if let current = list.first(where: { $0.id == stationID }) {
                    stationName = current.name
                    stationCallsign = current.callsign
                } else if let pick = list.first(where: \.isActive) ?? list.first {
                    stationSelection.wrappedValue = pick.id
                }
                if list.isEmpty {
                    status = (String(localized: "settings.wavelogSettings.thisWavelogAccountHas"), false)
                }
            } catch {
                status = (error.description, false)
            }
        }
    }

    /// The API's dry run with a made-up QSO: nothing is written.
    private func test() {
        let base = url, token = trimmedToken, station = stationID
        let now = Date.now
        let qso = LoggedQSO(call: "TE5T", start: now, end: now, frequencyHz: 14_025_000, mode: "CW", myCall: myCallsign.uppercased())
        isBusy = true
        status = nil
        Task {
            defer { isBusy = false }
            do throws(Wavelog.APIError) {
                switch try await Wavelog.log(qso, base: base, token: token, stationID: station, dryRun: true) {
                case .created, .duplicate:
                    status = (String(localized: "settings.wavelogSettings.connectedTheTokenCan"), true)
                case .rejected(let reason):
                    status = (reason, false)
                }
            } catch {
                status = (error.description, false)
            }
        }
    }
}

/// APRS decode (S.LIST/M.LIST) — see `APRSSettings`/`APRSDecoder`. Applies
/// instantly via `@AppStorage`, same reasoning as every other tab above
/// except rigctld: an out-of-range frequency/tolerance just means decoding
/// never activates, not a broken process launch worth a Cancel/Done escape
/// hatch.
private struct APRSSettingsTab: View {
    @EnvironmentObject private var hub: HubService
    @AppStorage(APRSSettings.enabledKey) private var enabled = false
    @AppStorage(APRSSettings.frequencyHzKey) private var frequencyHz = APRSSettings.defaultFrequencyHz
    @AppStorage(APRSSettings.toleranceHzKey) private var toleranceHz = APRSSettings.defaultToleranceHz
    @AppStorage(APRSSettings.maxStationsKey) private var maxStations = APRSSettings.defaultMaxStations
    @AppStorage(APRSSettings.maxMessagesKey) private var maxMessages = APRSSettings.defaultMaxMessages
    @State private var showingClearConfirmation = false

    private var megahertz: Binding<Double> {
        Binding(
            get: { Double(frequencyHz) / 1_000_000 },
            set: { frequencyHz = Int(($0 * 1_000_000).rounded()) }
        )
    }

    /// Scrolls in a plain `ScrollView`: a `.grouped` form (which scrolls by
    /// itself) rebuilt its rows on every settings write, dropping the
    /// cursor out of the field being typed in and back to the top.
    var body: some View {
        ScrollView {
        Form {
            Toggle("common.decodeAprs", isOn: $enabled)
            TextField("common.frequencyMHz", value: megahertz, format: FrequencyFormat.mhzField(fractionLength: 0...6))
            TextField("settings.aprsSettings.toleranceHz", value: $toleranceHz, format: .number)
            TextField("settings.aprsSettings.stationsToRetain", value: $maxStations, format: .number.grouping(.never))
            TextField("settings.aprsSettings.messagesToRetain", value: $maxMessages, format: .number.grouping(.never))
            Button("settings.aprsSettings.clearHistory") { showingClearConfirmation = true }
            APRSTransmitSettingsSection()
        }
        .padding()
        }
        .confirmationDialog("settings.aprsSettings.clearAllDecodedAprs", isPresented: $showingClearConfirmation, titleVisibility: .visible) {
            Button("common.clearHistory", role: .destructive) { hub.aprsStore.clearHistory() }
        }
    }
}

/// Settings → APRS → Transmit: what beacons and messages carry and how
/// they go out (`APRSTransmitSettings`). Applies at once.
private struct APRSTransmitSettingsSection: View {
    @AppStorage(APRSTransmitSettings.enabledKey) private var enabled = false
    @AppStorage(APRSTransmitSettings.ssidKey) private var ssid = 0
    @AppStorage(APRSTransmitSettings.ambiguityKey) private var ambiguity = 0
    @AppStorage(APRSTransmitSettings.symbolKey) private var symbol = APRSTransmitSettings.defaultSymbol
    @AppStorage(APRSTransmitSettings.commentKey) private var comment = ""
    @AppStorage(APRSTransmitSettings.pathKey) private var path = APRSTransmitSettings.defaultPath
    @AppStorage(APRSTransmitSettings.beaconMinutesKey) private var beaconMinutes = 0
    @AppStorage(APRSTransmitSettings.autoAckKey) private var autoAck = true
    @AppStorage(APRSTransmitSettings.levelDbKey) private var levelDb = APRSTransmitSettings.defaultLevelDb
    @AppStorage(APRSTransmitSettings.txDelayMsKey) private var txDelayMs = APRSTransmitSettings.defaultTxDelayMs
    @AppStorage(StationSettings.callsignKey) private var callsign = ""
    /// Typed text, saved whenever it parses (a "." or "," decimal point).
    /// Kept as text, set once here: a number field reformats while typing,
    /// and loading in `onAppear` (re-run as the grouped form's rows scroll
    /// back into view) wiped what had been typed.
    @State private var latitudeText = Self.text(APRSTransmitSettings.latitude)
    @State private var longitudeText = Self.text(APRSTransmitSettings.longitude)
    @StateObject private var locator = MacLocation()

    /// Common primary-table symbols; anything else can be typed.
    private static let symbols: [(code: String, name: LocalizedStringKey)] = [
        ("/-", "aprsSymbol.house"), ("/y", "aprsSymbol.yagi"), ("/>", "aprsSymbol.car"), ("/k", "aprsSymbol.truck"),
        ("/R", "aprsSymbol.rv"), ("/[", "aprsSymbol.person"), ("/b", "aprsSymbol.bicycle"), ("/s", "aprsSymbol.boat"),
        ("/'", "aprsSymbol.aircraft"), ("/;", "aprsSymbol.portable"),
    ]

    var body: some View {
        Section("settings.aprsTransmit.title") {
            Toggle("settings.aprsTransmit.enable", isOn: $enabled)
            LabeledContent("settings.aprsTransmit.sentAs") {
                if let call = sourceCall {
                    Text(call).fontDesign(.monospaced)
                } else {
                    Text("settings.aprsTransmit.needCallsign").foregroundStyle(.red)
                }
            }
            Picker("settings.aprsTransmit.ssid", selection: $ssid) {
                ForEach(0...15, id: \.self) { value in
                    Text(value == 0 ? String(localized: "settings.aprsTransmit.ssidNone") : "-\(value)").tag(value)
                }
            }
            TextField("settings.aprsTransmit.latitude", text: $latitudeText)
                .onChange(of: latitudeText) { _, new in store(new, APRSTransmitSettings.latitudeKey, limit: 90) }
            TextField("settings.aprsTransmit.longitude", text: $longitudeText)
                .onChange(of: longitudeText) { _, new in store(new, APRSTransmitSettings.longitudeKey, limit: 180) }
            if Self.parse(latitudeText, limit: 90) == nil && !latitudeText.isEmpty
                || Self.parse(longitudeText, limit: 180) == nil && !longitudeText.isEmpty {
                Text("settings.aprsTransmit.badCoordinate").font(.caption).foregroundStyle(.red)
            }
            LabeledContent {
                HStack {
                    if locator.isLocating { ProgressView().controlSize(.small) }
                    if let problem = locator.problem {
                        Text(problem).foregroundStyle(.red).lineLimit(2)
                    }
                    Button("settings.aprsTransmit.useMacLocation", systemImage: "location") {
                        Task {
                            guard let coordinate = await locator.locate() else { return }
                            latitudeText = Self.text(coordinate.latitude)
                            longitudeText = Self.text(coordinate.longitude)
                        }
                    }
                    .disabled(locator.isLocating)
                }
            } label: {
                EmptyView()
            }
            Picker("settings.aprsTransmit.ambiguity", selection: $ambiguity) {
                Text("settings.aprsTransmit.ambiguityExact").tag(0)
                Text("settings.aprsTransmit.ambiguity1").tag(1)
                Text("settings.aprsTransmit.ambiguity2").tag(2)
                Text("settings.aprsTransmit.ambiguity3").tag(3)
                Text("settings.aprsTransmit.ambiguity4").tag(4)
            }
            LabeledContent("settings.aprsTransmit.symbol") {
                HStack {
                    TextField("settings.aprsTransmit.symbol", text: $symbol)
                        .labelsHidden()
                        .fontDesign(.monospaced)
                        .onChange(of: symbol) { _, new in
                            let limited = String(new.prefix(2))
                            if limited != new { symbol = limited }
                        }
                    Menu("settings.aprsTransmit.symbolPresets") {
                        ForEach(Self.symbols, id: \.code) { entry in
                            Button { symbol = entry.code } label: { Text(entry.name) + Text(verbatim: "  \(entry.code)") }
                        }
                    }
                    .fixedSize()
                }
            }
            TextField("settings.aprsTransmit.comment", text: $comment)
                .onChange(of: comment) { _, new in
                    let limited = String(new.prefix(APRSOutgoing.maxCommentLength))
                    if limited != new { comment = limited }
                }
            LabeledContent("settings.aprsTransmit.path") {
                TextField("settings.aprsTransmit.path", text: $path, prompt: Text(verbatim: APRSTransmitSettings.defaultPath))
                    .labelsHidden()
                    .fontDesign(.monospaced)
            }
            if AX25Encoder.path(path) == nil {
                Text("aprsTransmit.badPath").font(.caption).foregroundStyle(.red)
            }
            Picker("settings.aprsTransmit.beaconEvery", selection: $beaconMinutes) {
                ForEach(APRSTransmitSettings.beaconChoices, id: \.self) { minutes in
                    Text(minutes == 0 ? String(localized: "settings.aprsTransmit.beaconOff")
                         : String(localized: "settings.aprsTransmit.minutes \(minutes)")).tag(minutes)
                }
            }
            Toggle("settings.aprsTransmit.autoAck", isOn: $autoAck)
            LabeledContent("settings.aprsTransmit.level") {
                HStack {
                    Slider(value: $levelDb, in: APRSTransmitSettings.levelRange, step: 1)
                    Text(verbatim: "\(Int(levelDb)) dBFS").monospacedDigit().frame(width: 70, alignment: .trailing)
                }
            }
            Stepper(value: $txDelayMs, in: APRSTransmitSettings.txDelayRange, step: 50) {
                Text("settings.aprsTransmit.txDelay \(txDelayMs)")
            }
        }
    }

    private var sourceCall: String? {
        _ = (callsign, ssid)
        return APRSTransmitSettings.sourceCall
    }

    /// Saves a valid entry; empty clears it; anything else (half typed)
    /// leaves the saved value alone.
    private func store(_ text: String, _ key: String, limit: Double) {
        if text.trimmingCharacters(in: .whitespaces).isEmpty {
            SettingsStore.defaults.removeObject(forKey: key)
        } else if let value = Self.parse(text, limit: limit) {
            SettingsStore.defaults.set(value, forKey: key)
        }
    }

    static func parse(_ text: String, limit: Double) -> Double? {
        let cleaned = text.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")
        guard let value = Double(cleaned), value.isFinite, abs(value) <= limit else { return nil }
        return value
    }

    /// Decimal degrees with a "." whatever the locale, at most 6 places.
    static func text(_ value: Double?) -> String {
        guard let value else { return "" }
        var text = String(format: "%.6f", value)
        while text.hasSuffix("0") { text.removeLast() }
        if text.hasSuffix(".") { text.removeLast() }
        return text
    }
}

/// One band's HOME frequency field, shown/edited in MHz rather than raw Hz
/// for readability — `@AppStorage`'s key is per-instance (one per band), so
/// it's assigned in `init` via the underscore-prefixed backing-storage
/// pattern rather than a static key literal like every other `@AppStorage`
/// use in this file.
private struct HomeFrequencyField: View {
    let band: HomeBand
    @AppStorage private var frequencyHz: Int

    init(band: HomeBand) {
        self.band = band
        _frequencyHz = AppStorage(wrappedValue: band.defaultFrequencyHz, HomeFrequencySettings.key(for: band))
    }

    private var megahertz: Binding<Double> {
        Binding(
            get: { Double(frequencyHz) / 1_000_000 },
            set: { frequencyHz = Int(($0 * 1_000_000).rounded()) }
        )
    }

    var body: some View {
        TextField("\(band.displayName) (MHz)", value: megahertz, format: FrequencyFormat.mhzField(fractionLength: 0...6))
    }
}

/// Polling rates — see `PollingSettings`. Applies instantly via
/// `@AppStorage` (each consumer re-reads its rate every loop iteration),
/// same reasoning as the other non-rigctld tabs: the steppers and
/// `PollingSettings`' own clamping keep every value in a safe range, so
/// there's no invalid input worth a Cancel/Done escape hatch. "Restore
/// Defaults" is the way back if a tuned value makes things worse.
private struct PollingSettingsTab: View {
    @AppStorage(PollingSettings.fastPollMilliseconds.key) private var fastPollMs = PollingSettings.fastPollMilliseconds.defaultValue
    @AppStorage(PollingSettings.slowReadsPerTick.key) private var slowReadsPerTick = PollingSettings.slowReadsPerTick.defaultValue
    @AppStorage(PollingSettings.reconnectDelaySeconds.key) private var reconnectSeconds = PollingSettings.reconnectDelaySeconds.defaultValue
    @AppStorage(PollingSettings.wpsdCallerSeconds.key) private var wpsdCallerSeconds = PollingSettings.wpsdCallerSeconds.defaultValue
    @AppStorage(PollingSettings.wpsdReflectorSeconds.key) private var wpsdReflectorSeconds = PollingSettings.wpsdReflectorSeconds.defaultValue
    @State private var showingRestoreConfirmation = false

    var body: some View {
        Form {
            Section("settings.pollingSettings.radioRigctld") {
                Stepper(value: $fastPollMs, in: PollingSettings.fastPollMilliseconds.range, step: 50) {
                    Text("settings.pollingSettings.vfoMetersIntervalMs \(fastPollMs)")
                }
                Stepper(value: $slowReadsPerTick, in: PollingSettings.slowReadsPerTick.range) {
                    Text("settings.pollingSettings.menuReadsPerPoll \(slowReadsPerTick)")
                }
                Stepper(value: $reconnectSeconds, in: PollingSettings.reconnectDelaySeconds.range) {
                    Text("settings.pollingSettings.reconnectDelayS \(reconnectSeconds)")
                }
                Text("settings.pollingSettings.lowerIntervalFewerMenu")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
            Section("settings.pollingSettings.wpsdHotspot") {
                Stepper(value: $wpsdCallerSeconds, in: PollingSettings.wpsdCallerSeconds.range) {
                    Text("settings.pollingSettings.callerLookupEveryS \(wpsdCallerSeconds)")
                }
                Stepper(value: $wpsdReflectorSeconds, in: PollingSettings.wpsdReflectorSeconds.range, step: 5) {
                    Text("settings.pollingSettings.reflectorLookupEveryS \(wpsdReflectorSeconds)")
                }
            }
            HStack {
                Text("settings.pollingSettings.changesApplyImmediately")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer()
                Button("settings.pollingSettings.restoreDefaults") { showingRestoreConfirmation = true }
                    .disabled(isAtDefaults)
            }
        }
        .padding(.top, 8)
        .confirmationDialog("settings.pollingSettings.restoreDefaultPollingRates", isPresented: $showingRestoreConfirmation, titleVisibility: .visible) {
            Button("common.restoreDefaults") { restoreDefaults() }
        }
    }

    private var isAtDefaults: Bool {
        fastPollMs == PollingSettings.fastPollMilliseconds.defaultValue
            && slowReadsPerTick == PollingSettings.slowReadsPerTick.defaultValue
            && reconnectSeconds == PollingSettings.reconnectDelaySeconds.defaultValue
            && wpsdCallerSeconds == PollingSettings.wpsdCallerSeconds.defaultValue
            && wpsdReflectorSeconds == PollingSettings.wpsdReflectorSeconds.defaultValue
    }

    /// Assigns through the `@AppStorage` bindings rather than only calling
    /// `PollingSettings.restoreDefaults()`, so the steppers visibly snap
    /// back too.
    private func restoreDefaults() {
        PollingSettings.restoreDefaults()
        fastPollMs = PollingSettings.fastPollMilliseconds.defaultValue
        slowReadsPerTick = PollingSettings.slowReadsPerTick.defaultValue
        reconnectSeconds = PollingSettings.reconnectDelaySeconds.defaultValue
        wpsdCallerSeconds = PollingSettings.wpsdCallerSeconds.defaultValue
        wpsdReflectorSeconds = PollingSettings.wpsdReflectorSeconds.defaultValue
    }
}

/// App appearance controls: the theme (`ThemePresets`, applied to every
/// window by `.appTheme()`), the VFO digits' font and colour overrides, the
/// S-meter style (`SMeterStyle`) and the MENU grid's button value color. All apply at once.
private struct AppearanceSettingsTab: View {
    @AppStorage(AppearanceSettings.themeNameKey) private var themeName: String?
    @AppStorage(AppearanceSettings.themeKey) private var legacyTheme = AppTheme.system.rawValue
    @AppStorage(AppearanceSettings.vfoDigitFontKey) private var vfoDigitFont = ""
    @AppStorage(AppearanceSettings.vfoDigitColorKey) private var vfoDigitColor = ""
    @AppStorage(AppearanceSettings.sMeterStyleKey) private var sMeterStyle: SMeterStyle = .lighted
    @AppStorage(AppearanceSettings.buttonValueColorKey) private var buttonValueColorRawValue = ButtonValueColor.orange.rawValue

    /// Before the first pick, the old Light/Dark/Auto setting's theme.
    private var theme: Binding<String> {
        Binding(
            get: {
                let name = themeName ?? ThemePresets.fromLegacy(AppTheme(rawValue: legacyTheme) ?? .system)
                return ThemePresets.names.contains(name) ? name : ThemePresets.auto
            },
            set: { themeName = $0 }
        )
    }

    private var buttonValueColor: Binding<ButtonValueColor> {
        Binding(
            get: { ButtonValueColor(rawValue: buttonValueColorRawValue) ?? .orange },
            set: { buttonValueColorRawValue = $0.rawValue }
        )
    }

    var body: some View {
        Form {
            Picker("settings.appearanceSettings.theme", selection: theme) {
                ForEach(ThemePresets.names, id: \.self) { name in
                    Text(ThemePresets.displayName(name)).tag(name)
                }
            }

            Picker("settings.appearanceSettings.vfoDigits", selection: $vfoDigitFont) {
                Text("settings.appearanceSettings.themeDefault").tag("")
                ForEach(VFODigitFont.allCases, id: \.self) { font in
                    Text(font.displayName).tag(font.rawValue)
                }
            }

            Picker("settings.appearanceSettings.vfoDigitColor", selection: $vfoDigitColor) {
                Text("settings.appearanceSettings.themeDefault").tag("")
                ForEach(ButtonValueColor.allCases, id: \.self) { option in
                    Text(option.displayName).tag(option.rawValue)
                }
            }

            Picker("settings.appearanceSettings.sMeter", selection: $sMeterStyle) {
                ForEach(SMeterStyle.allCases, id: \.self) { style in
                    Text(style.displayName).tag(style)
                }
            }

            Picker("settings.appearanceSettings.buttonValueColor", selection: buttonValueColor) {
                ForEach(ButtonValueColor.allCases, id: \.self) { option in
                    Text(option.displayName).tag(option)
                }
            }
        }
        .padding(.top, 8)
    }
}

/// Sparkle's automatic-update preferences — see `UpdaterSettingsViewModel`.
/// Applies instantly like the other non-rigctld tabs; Sparkle stores the
/// values itself.
private struct UpdatesSettingsTab: View {
    @StateObject private var viewModel: UpdaterSettingsViewModel
    private let updater: SPUUpdater

    init(updater: SPUUpdater) {
        self.updater = updater
        _viewModel = StateObject(wrappedValue: UpdaterSettingsViewModel(updater: updater))
    }

    var body: some View {
        Form {
            Toggle("settings.updatesSettings.automaticallyCheckForUpdates", isOn: Binding(
                get: { viewModel.automaticallyChecksForUpdates },
                set: { viewModel.setAutomaticallyChecksForUpdates($0) }
            ))
            Toggle("settings.updatesSettings.automaticallyDownloadAndInstall", isOn: Binding(
                get: { viewModel.automaticallyDownloadsUpdates },
                set: { viewModel.setAutomaticallyDownloadsUpdates($0) }
            ))
            .disabled(!viewModel.allowsAutomaticUpdates)

            CheckForUpdatesView(updater: updater)
        }
        .padding(.top, 8)
    }
}

#Preview {
    SettingsView(updater: SPUStandardUpdaterController(
        startingUpdater: false, updaterDelegate: nil, userDriverDelegate: nil
    ).updater)
        .environmentObject(HubService())
}

/// Adds `.resizable` to the window hosting it. SwiftUI's `Settings` scene
/// creates its window without that style bit, and `windowResizability`
/// alone doesn't add it.
private struct ResizableWindow: NSViewRepresentable {
    func makeNSView(context: Context) -> NSView { NSView() }

    func updateNSView(_ nsView: NSView, context: Context) {
        DispatchQueue.main.async {
            nsView.window?.styleMask.insert(.resizable)
        }
    }
}
