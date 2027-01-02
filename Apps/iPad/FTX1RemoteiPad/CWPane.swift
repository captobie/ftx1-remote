import CWKit
import FTX1CW
import FTX1Core
import SwiftUI

/// The iPad's CW decoder, in a floating window behind the top row's CW
/// button, on both routes. The shared `CWReceiver` (`FTX1CW`, the Mac's
/// Tools → CW decoder) is fed the route's 8 kHz MAIN/SUB audio
/// (`onReceiveAudio`), and decodes only while the window is showing on a
/// connected route (`cwDecoding`).
///
/// Sending: `CWSendSection` under the tuning row, on the shared
/// `CWSender` (pointed at the route in use), which pauses the decoder
/// while it runs (`CWReceiver.setSenderActive(_:)`). Pi direct since
/// phase 2, the hub route since phase 3.
struct CWPane<SendSection: View>: View {
    @EnvironmentObject private var receiver: CWReceiver
    /// The rig is in single-receive display: no SUB.
    let singleReceive: Bool
    /// Opens the CW KEY window; nil where there's none (Demo Mode).
    var showingKey: Binding<Bool>?
    let sendSection: SendSection

    var body: some View {
        VStack(spacing: 0) {
            header
            Divider()
            CWSignalStatusBar(meters: receiver.meters, isDecodingFile: receiver.isDecodingFile, sourceNote: sourceNote)
            Divider()
            CWDecodedText(text: receiver.decodedText, tentative: receiver.tentativeText)
            Divider()
            CWTuningControls(meters: receiver.meters)
            if SendSection.self != EmptyView.self {
                Divider()
                sendSection
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .background(Color(.secondarySystemBackground), in: RoundedRectangle(cornerRadius: 10))
        .clipShape(RoundedRectangle(cornerRadius: 10))
    }

    private var header: some View {
        HStack(spacing: 12) {
            Picker("common.receiver", selection: $receiver.channel) {
                ForEach(ReceiveAudioChannel.rigReceivers, id: \.self) { channel in
                    Text(channel.title).tag(channel)
                        .selectionDisabled(channel == .sub && subUnavailableReason != nil)
                }
            }
            .pickerStyle(.segmented)
            .fixedSize()

            CWDecoderPicker()

            Spacer()
            // Icons alone when the titles don't fit (longer translations).
            ViewThatFits(in: .horizontal) {
                actionButtons.labelStyle(.titleAndIcon)
                actionButtons.labelStyle(.iconOnly)
            }
        }
        .buttonStyle(.bordered)
        .padding(12)
    }

    private var actionButtons: some View {
        HStack(spacing: 12) {
            if let showingKey {
                Button {
                    showingKey.wrappedValue.toggle()
                } label: {
                    Label("cwKey.button", systemImage: "pianokeys")
                }
                .accessibilityLabel("cwKey.open")
            }

            Button {
                UIPasteboard.general.string = receiver.decodedText
            } label: {
                Label("common.copy", systemImage: "doc.on.doc")
            }
            .disabled(receiver.decodedText.isEmpty)

            Button {
                receiver.clearText()
            } label: {
                Label("common.clear", systemImage: "trash")
            }
            .disabled(receiver.decodedText.isEmpty)
        }
        .lineLimit(1)
    }

    /// Why SUB can't be picked, or nil when it can. On the hub route the
    /// Mac relays SUB audio only from a stereo input.
    private var subUnavailableReason: String? {
        if singleReceive { return String(localized: "common.subIsOffThe") }
        if !receiver.isSubAudioAvailable { return String(localized: "cwPane.noSubAudioYet") }
        return nil
    }

    private var sourceNote: String? {
        if receiver.isPausedForTransmit {
            return String(localized: "common.pausedWhileTransmitting")
        }
        if receiver.channel == .sub, let subUnavailableReason {
            return subUnavailableReason
        }
        if let mode = receiver.sourceModeIfNotCW {
            return String(localized: "common.isInNotCw \(receiver.channel.title) \(mode.displayName)")
        }
        return nil
    }
}

/// The decoded text, newest at the bottom; the neural decoder's tentative
/// text dimmed after it.
private struct CWDecodedText: View {
    let text: String
    let tentative: String

    var body: some View {
        ScrollView {
            Group {
                if text.isEmpty && tentative.isEmpty {
                    Text("common.decodedCwFromThe")
                        .foregroundStyle(.secondary)
                } else {
                    Text("\(text)\(Text(tentative).foregroundStyle(.tertiary))")
                        .textSelection(.enabled)
                }
            }
            .font(.system(size: 20, design: .monospaced))
            .frame(maxWidth: .infinity, alignment: .topLeading)
            .padding()
        }
        .defaultScrollAnchor(.bottom, for: .sizeChanges)
        .frame(maxHeight: .infinity)
        .background(Color(.systemBackground))
    }
}

extension View {
    /// Runs the CW decoder while its window shows on a connected route
    /// (`isActive`), and keeps it told about TX, the CW pitch and the modes
    /// (`rigInfo`).
    func cwDecoding(isActive: Bool, rigInfo: CWRigInfo) -> some View {
        modifier(CWDecodingModifier(isActive: isActive, rigInfo: rigInfo))
    }
}

private struct CWDecodingModifier: ViewModifier {
    @EnvironmentObject private var receiver: CWReceiver
    let isActive: Bool
    let rigInfo: CWRigInfo

    func body(content: Content) -> some View {
        content
            .onChange(of: isActive, initial: true) { _, decoding in
                if decoding { receiver.start() } else { receiver.stop() }
            }
            .onChange(of: rigInfo, initial: true) { _, info in
                receiver.rigInfoChanged(info)
            }
            .onDisappear { receiver.stop() }
    }
}
