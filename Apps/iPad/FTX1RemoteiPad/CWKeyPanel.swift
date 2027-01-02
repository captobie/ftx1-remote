import FTX1Core
import SwiftUI

/// On the window buttons' line while the CW key is armed, so a closed CW KEY
/// window doesn't hide it. Opens that window.
struct CWKeyArmedButton: View {
    @Binding var isShowing: Bool
    @EnvironmentObject private var key: CWKeyController

    var body: some View {
        if key.snapshot.armed {
            Button {
                isShowing.toggle()
            } label: {
                Text("cwKey.armedBadge").fontWeight(.semibold)
            }
            .buttonStyle(.borderedProminent)
            .tint(.red)
        }
    }
}

/// The CW KEY floating window (`CWKeyController`), opened from the CW
/// window's header: the Armed switch and what stops keying first, then the
/// HaliKey and its keyer.
struct CWKeyPanel: View {
    @EnvironmentObject private var key: CWKeyController

    var body: some View {
        Form {
            keying
            interface
            keyer
            rig
        }
        .scrollContentBackground(.hidden)
        .onAppear { key.refreshDevices() }
    }

    private var keying: some View {
        Section {
            Toggle("straightKey.armed", isOn: Binding(get: { key.snapshot.armed }, set: { key.setArmed($0) }))
                .font(.headline)
            HStack(spacing: 24) {
                indicator("straightKey.key", on: key.snapshot.operatorKeyDown, color: .green)
                indicator("straightKey.line", on: key.snapshot.keyed, color: .red)
                Spacer()
            }
            if let error = key.snapshot.keyerError {
                message(error, color: .red)
            }
            if let latch = key.snapshot.latch {
                message(String(localized: "straightKey.holdingTheLineUp \(latch.description)"), color: .red)
            } else if key.snapshot.armed, let cutoff = key.snapshot.cutoff {
                message(String(localized: "straightKey.wontKey \(cutoff.description)"), color: .orange)
            } else if let reason = key.context.blockReason {
                message(String(localized: "straightKey.wontKey \(reason)"), color: .secondary)
            }
            if let warning = key.context.warning {
                message(warning, color: .orange)
            }
        }
    }

    private var interface: some View {
        Section {
            Picker("straightKey.midiDevice", selection: $key.midiDevice) {
                Text("straightKey.midiAutomatic").tag("")
                // Keep a saved device listed while it's unplugged.
                ForEach(key.devices.contains(key.midiDevice) || key.midiDevice.isEmpty
                        ? key.devices : key.devices + [key.midiDevice], id: \.self) { name in
                    Text(verbatim: name).tag(name)
                }
            }
            Button("straightKey.refreshTheMidiList") { key.refreshDevices() }
            LabeledContent("straightKey.link") {
                Text(linkText).foregroundStyle(key.snapshot.link.isConnected ? Color.primary : Color.orange)
            }
            segmented("straightKey.keyType", selection: $key.keyType) {
                Text("straightKey.keyTypePaddle").tag(CWKeyType.paddle)
                Text("straightKey.keyTypeStraight").tag(CWKeyType.straight)
            }
        }
    }

    private var keyer: some View {
        Section("straightKey.paddleKeyer") {
            Toggle("straightKey.followTheRigsKeyer", isOn: $key.followsRig)
            if key.followsRig {
                LabeledContent("straightKey.speed") {
                    if let rig = key.context.rigWPM {
                        Text("straightKey.wpmRig \(key.effectiveWPM) \(rig)")
                    } else {
                        Text("straightKey.waitingForTheRigs")
                    }
                }
            } else {
                Stepper(value: $key.keyerWPM, in: CWKeyController.wpmRange) {
                    LabeledContent("straightKey.speed") { Text(verbatim: "\(key.keyerWPM) WPM") }
                }
            }
            segmented("straightKey.iambicMode", selection: $key.iambicModeB) {
                Text(verbatim: "A").tag(false)
                Text(verbatim: "B").tag(true)
            }
            Toggle("straightKey.reversePaddleDitDah", isOn: $key.paddleReversed)
            Toggle("cwKey.sidetone", isOn: $key.sidetoneOn)
            if key.sidetoneOn {
                LabeledContent("straightKey.sidetoneVolume") {
                    Slider(value: $key.sidetoneLevel, in: 0...1) { Text("straightKey.sidetoneVolume") }
                        .labelsHidden()
                        .frame(maxWidth: 240)
                }
            }
        }
    }

    private var rig: some View {
        Section {
            segmented("straightKey.line", selection: $key.keyingLine) {
                ForEach(CWKeyingLine.allCases, id: \.self) { Text(verbatim: $0.rawValue).tag($0) }
            }
            Stepper(value: $key.playoutDelayMs, in: CWKeyController.delayRange, step: 10) {
                LabeledContent("straightKey.playoutDelay") { Text(verbatim: "\(key.playoutDelayMs) ms") }
            }
        } footer: {
            VStack(alignment: .leading, spacing: 6) {
                Text("cwKey.footer \(key.keyingLine.rawValue)")
                Text("straightKey.radioMonitorLags")
            }
        }
    }

    private var linkText: String {
        switch key.snapshot.link {
        case .closed: String(localized: "straightKey.closed")
        case .opening: String(localized: "straightKey.waitingForTheKey")
        case .connected(let id, _): String(localized: "straightKey.connectedTo \(id)")
        case .failed(let message): message
        }
    }

    private func segmented<Value: Hashable, Options: View>(
        _ title: LocalizedStringKey, selection: Binding<Value>, @ViewBuilder options: () -> Options
    ) -> some View {
        LabeledContent(title) {
            Picker(title, selection: selection, content: options)
                .pickerStyle(.segmented)
                .labelsHidden()
                .fixedSize()
        }
    }

    private func indicator(_ title: LocalizedStringKey, on: Bool, color: Color) -> some View {
        HStack(spacing: 6) {
            Circle()
                .fill(on ? color : Color.secondary.opacity(0.25))
                .frame(width: 14, height: 14)
            Text(title)
        }
    }

    private func message(_ text: String, color: Color) -> some View {
        Text(text)
            .font(.callout)
            .foregroundStyle(color)
            .fixedSize(horizontal: false, vertical: true)
    }
}
