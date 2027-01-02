import Combine
import FTX1Core
import FTX1Digi
import SwiftUI
import UIKit

/// The iPad's RTTY/PSK send pane: the Mac's (`DigiSender`) live typeahead.
/// TX keys the rig and sends what's in the box as it's typed; RX sends the
/// rest and returns to receive; Stop unkeys at once.
struct DigiSendSection<Controller: RigController>: View {
    let controller: Controller
    @Binding var isTyping: Bool

    @EnvironmentObject private var sender: DigiSender
    @State private var isEditingMacros = false
    @State private var modSourceWarning: String?

    var body: some View {
        VStack(spacing: 8) {
            buttons
            macroRow
            DigiTypeahead(sender: sender, isTyping: $isTyping)
                .frame(height: 84)
                .background(Color(.systemBackground), in: RoundedRectangle(cornerRadius: 8))
            status
        }
        .sheet(isPresented: $isEditingMacros) {
            DigiMacroEditor(macros: $sender.macros)
        }
        .task(id: "\(controller.rigState.transmitMode?.rawValue ?? "-")") {
            modSourceWarning = await readModSourceWarning()
        }
    }

    private var buttons: some View {
        HStack(spacing: 10) {
            transmitState
            Button {
                sender.transmit()
            } label: {
                Text(verbatim: "TX").frame(minWidth: 36)
            }
            .keyboardShortcut("t")
            .disabled(sender.state == .transmitting)
            Button {
                sender.finish()
            } label: {
                Text(verbatim: "RX").frame(minWidth: 36)
            }
            .keyboardShortcut("r")
            .disabled(sender.state != .transmitting)
            Button("common.stop", role: .destructive) { sender.stop() }
                .keyboardShortcut(.cancelAction)
                .disabled(!sender.isTransmitting)
            Spacer(minLength: 0)
            Text("digiSendPane.level")
            Slider(value: $sender.levelDb, in: DigiSender.levelRange, step: 1)
                .frame(maxWidth: 140)
                .disabled(sender.isTransmitting)
            Text(verbatim: "\(Int(sender.levelDb)) dB")
                .font(.system(.callout, design: .monospaced))
        }
        .buttonStyle(.bordered)
        .lineLimit(1)
    }

    /// "TX 0:12 / 3:00" while sending, "RX" otherwise.
    private var transmitState: some View {
        TimelineView(.periodic(from: .now, by: 1)) { _ in
            Group {
                if let start = sender.transmitStartedAt {
                    let elapsed = Int(ProcessInfo.processInfo.systemUptime - start)
                    let limit = Int(DigiSender.transmitLimit)
                    Text(verbatim: String(format: "TX %d:%02d / %d:%02d", elapsed / 60, elapsed % 60, limit / 60, limit % 60))
                        .foregroundStyle(.white)
                        .padding(.horizontal, 6)
                        .background(Color.red, in: RoundedRectangle(cornerRadius: 4))
                } else {
                    Text(verbatim: "RX").foregroundStyle(.secondary)
                }
            }
            .font(.system(.callout, design: .monospaced).bold())
        }
    }

    private var macroRow: some View {
        HStack(spacing: 8) {
            TextField("digiPane.theirCall", text: Binding(
                get: { sender.theirCall },
                set: { sender.theirCall = $0.uppercased() }
            ))
            .textFieldStyle(.roundedBorder)
            .textInputAutocapitalization(.characters)
            .autocorrectionDisabled()
            .frame(width: 130)
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 8) {
                    ForEach(sender.macros) { macro in
                        Button(macro.label) { sender.run(macro) }
                    }
                }
            }
            Button {
                isEditingMacros = true
            } label: {
                Image(systemName: "square.grid.3x2")
            }
            .accessibilityLabel("cwSendPane.macros")
        }
        .buttonStyle(.bordered)
        .lineLimit(1)
    }

    /// Why TX is refused, the last stop's reason or the MOD SOURCE warning.
    private var status: some View {
        HStack(spacing: 8) {
            if let line = sender.message ?? (sender.isTransmitting ? nil : sender.blockReason) ?? modSourceWarning {
                Image(systemName: "exclamationmark.triangle")
                    .foregroundStyle(.orange)
                Text(verbatim: line).lineLimit(2)
            } else if sender.isTransmitting {
                Text("digiSendPane.queued \(sender.unsentCount)")
            } else {
                Text("digiSendPane.ready")
            }
            Spacer(minLength: 0)
        }
        .font(.footnote)
        .foregroundStyle(.secondary)
    }

    /// As on the Mac: the transmitting mode's MOD SOURCE (EX010413 DATA,
    /// EX010113 SSB) when it would send MIC or Bluetooth instead.
    private func readModSourceWarning() async -> String? {
        let group: (p2: Int, name: String)
        switch controller.rigState.transmitMode {
        case .dataUSB: group = (4, "DATA")
        case .usb, .lsb: group = (1, "SSB")
        default: return nil
        }
        guard let value = await controller.readMenuItem(p1: 1, p2: group.p2, p3: 13).flatMap(Int.init) else { return nil }
        let source: String
        switch value {
        case 0: source = "MIC"
        case 2: source = "Bluetooth"
        default: return nil
        }
        return String(localized: "digiLink.modSourceWarning \(group.name) \(source)")
    }
}

/// The typeahead box: a `UITextView`, since it has to grey out the sent
/// part and refuse edits to it.
private struct DigiTypeahead: UIViewRepresentable {
    @ObservedObject var sender: DigiSender
    @Binding var isTyping: Bool

    func makeCoordinator() -> Coordinator { Coordinator(sender: sender, isTyping: $isTyping) }

    func makeUIView(context: Context) -> UITextView {
        let textView = UITextView()
        textView.delegate = context.coordinator
        textView.backgroundColor = .clear
        textView.font = Coordinator.font
        textView.textColor = .label
        textView.autocorrectionType = .no
        textView.autocapitalizationType = .none
        textView.spellCheckingType = .no
        textView.smartQuotesType = .no
        textView.smartDashesType = .no
        textView.smartInsertDeleteType = .no
        textView.textContainerInset = UIEdgeInsets(top: 8, left: 6, bottom: 8, right: 6)
        textView.accessibilityLabel = String(localized: "digiSendPane.typeHere")
        context.coordinator.apply(to: textView)
        return textView
    }

    func updateUIView(_ textView: UITextView, context: Context) {
        context.coordinator.apply(to: textView)
    }

    @MainActor
    final class Coordinator: NSObject, UITextViewDelegate {
        static let font = UIFont.monospacedSystemFont(ofSize: 16, weight: .regular)
        let sender: DigiSender
        let isTyping: Binding<Bool>
        private var appliedSent = -1

        init(sender: DigiSender, isTyping: Binding<Bool>) {
            self.sender = sender
            self.isTyping = isTyping
        }

        func textView(_ textView: UITextView, shouldChangeTextIn range: NSRange, replacementText text: String) -> Bool {
            // UTF-16 length of the sent part.
            range.location >= String(sender.text.prefix(sender.sentCount)).utf16.count
        }

        func textViewDidChange(_ textView: UITextView) {
            if sender.edit(to: textView.text) != textView.text { apply(to: textView) }
        }

        func textViewDidBeginEditing(_ textView: UITextView) { isTyping.wrappedValue = true }
        func textViewDidEndEditing(_ textView: UITextView) { isTyping.wrappedValue = false }

        func apply(to textView: UITextView) {
            let text = sender.text
            let sentCount = sender.sentCount
            if textView.text != text {
                textView.text = text
                textView.selectedRange = NSRange(location: (text as NSString).length, length: 0)
                appliedSent = -1
            }
            guard sentCount != appliedSent else { return }
            appliedSent = sentCount
            let sent = (String(text.prefix(sentCount)) as NSString).length
            let storage = textView.textStorage
            let full = NSRange(location: 0, length: storage.length)
            storage.beginEditing()
            storage.addAttributes([.font: Self.font, .foregroundColor: UIColor.label], range: full)
            if sent > 0 {
                storage.addAttribute(.foregroundColor, value: UIColor.tertiaryLabel,
                                     range: NSRange(location: 0, length: min(sent, storage.length)))
            }
            storage.endEditing()
            textView.typingAttributes = [.font: Self.font, .foregroundColor: UIColor.label]
        }
    }
}

/// The macro buttons, and the call and grid `{MYCALL}`/`{MYGRID}` stand for
/// (`StationSettings`, shared with the CW macros and FT8).
private struct DigiMacroEditor: View {
    @Binding var macros: [DigiMacro]
    @AppStorage(StationSettings.callsignKey) private var myCall = ""
    @AppStorage(StationSettings.gridSquareKey) private var myGrid = ""
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form {
                Section("cwSendSection.station") {
                    TextField("cwSendSection.myCallsign", text: $myCall)
                        .textInputAutocapitalization(.characters)
                    TextField("cwSendSection.myGridSquare", text: $myGrid)
                }
                Section {
                    ForEach($macros) { $macro in
                        HStack(alignment: .top) {
                            TextField("common.label", text: $macro.label)
                                .frame(width: 90)
                            TextField("common.text", text: $macro.text, axis: .vertical)
                                .lineLimit(1...5)
                                .font(.system(.body, design: .monospaced))
                        }
                    }
                    .onDelete { macros.remove(atOffsets: $0) }
                    .onMove { macros.move(fromOffsets: $0, toOffset: $1) }
                    Button("common.addMacro") {
                        macros.append(DigiMacro(label: "New", text: "{TX}\n\n{RX}"))
                    }
                    Button("common.restoreDefaults") { macros = DigiMacro.defaults }
                } header: {
                    Text("common.macros")
                } footer: {
                    Text("digiPane.macrosHelp")
                }
            }
            .autocorrectionDisabled()
            .navigationTitle("digiSendPane.macrosTitle")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .topBarLeading) { EditButton() }
                ToolbarItem(placement: .confirmationAction) {
                    Button("common.done") { dismiss() }
                }
            }
        }
    }
}
