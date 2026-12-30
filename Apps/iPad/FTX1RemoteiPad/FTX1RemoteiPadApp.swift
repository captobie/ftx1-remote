import Combine
import FTX1CW
import FTX1Core
import SwiftUI

@main
struct FTX1RemoteiPadApp: App {
    @StateObject private var viewModel: RigClientViewModel
    @StateObject private var piViewModel: PiDirectViewModel
    /// The CW pane's decoder, shared by both routes (fed their audio below).
    @StateObject private var cwReceiver = CWReceiver(logSubsystem: "com.ftx1remote.ipad", channels: ReceiveAudioChannel.rigReceivers)
    /// The CW pane's send section, on whichever route is in use:
    /// `ContentView` points it at `viewModel` (Mac hub) or `piViewModel`
    /// (Pi direct) with `CWSender.use(_:)`.
    @StateObject private var cwSender: CWSender
    /// The send section's Monitor sidetone, fed by `cwSender`.
    @StateObject private var cwMonitor = CWMonitor(logSubsystem: "com.ftx1remote.ipad")
    /// The CW KEY window's HaliKey, on whichever route is in use.
    @StateObject private var cwKey = CWKeyController()
    /// Demo Mode on the Pi-direct tab (`DemoSession`).
    @StateObject private var demoSession = DemoSession()
    /// Each route's MyKiwiSDR (`SDRPane`).
    @StateObject private var sdrModels: SDRModels

    /// The FT8 and FT4 windows' decoders, shared by both routes.
    private let digital: DigitalSessions

    init() {
        let piViewModel = PiDirectViewModel(
            logSubsystem: "com.ftx1remote.ipad",
            playsSubAudio: true,
            readsSMeter: true,
            readsVFODetails: true,
            readsMenuSettings: true,
            readsFilters: true,
            decodesAPRS: true
        )
        let viewModel = RigClientViewModel()
        _viewModel = StateObject(wrappedValue: viewModel)
        _piViewModel = StateObject(wrappedValue: piViewModel)
        _sdrModels = StateObject(wrappedValue: SDRModels(hub: viewModel, piDirect: piViewModel))
        digital = DigitalSessions(ptt: viewModel.$rigState.map(\.ptt)
            .combineLatest(piViewModel.$rigState.map(\.ptt))
            .map { $0 || $1 }
            .eraseToAnyPublisher())
        _cwSender = StateObject(wrappedValue: CWSender(link: piViewModel, logSubsystem: "com.ftx1remote.ipad"))
    }

    var body: some Scene {
        WindowGroup {
            ContentView(digital: digital)
                .environmentObject(viewModel)
                .environmentObject(piViewModel)
                .environmentObject(cwReceiver)
                .environmentObject(cwSender)
                .environmentObject(cwMonitor)
                .environmentObject(cwKey)
                .environmentObject(demoSession)
                .environmentObject(sdrModels)
                // Both routes' 8 kHz receive audio to the CW decoder, which
                // keeps only the selected receiver and only while its pane
                // is open.
                .onAppear {
                    // The receiver lives as long as the app.
                    let receiver = cwReceiver
                    let digital = digital
                    let feed: @MainActor (Data, FilterSide) -> Void = { pcm, side in
                        let channel: ReceiveAudioChannel = side == .main ? .main : .sub
                        receiver.ingest(pcm: pcm, sampleRate: AudioStreamFormat.sampleRate, channel: channel)
                        digital.ingest(pcm: pcm, channel: channel)
                    }
                    viewModel.onReceiveAudio = feed
                    piViewModel.onReceiveAudio = feed
                    // No decoding the operator's own sidetone while sending.
                    cwSender.onActiveChanged = { receiver.setSenderActive($0) }
                    let monitor = cwMonitor
                    cwSender.onKeying = { monitor.handle($0) }
                }
                // As on the Mac: locking transmit, or the link going away,
                // stops the sender and drops what's queued — only for the
                // route it's using. On Pi direct the model sends "KY00"
                // itself on a lock or a disconnect; on the hub route the
                // Mac does when this client drops, and `stop()` sends it
                // while the link is still up.
                .onChange(of: piViewModel.transmitEnabled) { _, enabled in
                    if !enabled, cwSender.isUsing(piViewModel) { cwSender.stop() }
                }
                .onChange(of: piViewModel.connectionState) { _, state in
                    if state != .connected, cwSender.isUsing(piViewModel) { cwSender.stop() }
                }
                .onChange(of: viewModel.rigState.transmitEnabled) { _, enabled in
                    if !enabled, cwSender.isUsing(viewModel) { cwSender.stop() }
                }
                .onChange(of: viewModel.connectionState) { _, state in
                    if state != .connected, cwSender.isUsing(viewModel) { cwSender.stop() }
                }
                .preferredColorScheme(.dark)
        }
    }
}
