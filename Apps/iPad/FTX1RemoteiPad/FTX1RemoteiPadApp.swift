import Combine
import FTX1CW
import FTX1Core
import FTX1Digi
import FreeDVKit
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

    /// The RTTY/PSK window's decoder, shared by both routes.
    @StateObject private var digiReceiver: DigiReceiver
    /// Its sender, pointed at the route in use when the window opens.
    @StateObject private var digiSender: DigiSender
    /// The FreeDV window's receiver, shared by both routes.
    @StateObject private var freeDVReceiver: FreeDVReceiver
    /// Its transmitter, pointed at the route in use when the window opens,
    /// and the microphone it runs while transmitting.
    @StateObject private var freeDVSender: FreeDVSender
    private let freeDVMicrophone: FreeDVDeviceMicrophone
    /// FreeDV Reporter, for the FreeDV window.
    @StateObject private var freeDVReporter: FreeDVReporter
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
        let digiReceiver = DigiReceiver(logSubsystem: "com.ftx1remote.ipad", channels: ReceiveAudioChannel.rigReceivers)
        let digiSender = DigiSender(link: nil, receiver: digiReceiver, logSubsystem: "com.ftx1remote.ipad")
        digiSender.onEcho = { digiReceiver.appendTransmitted($0) }
        digiSender.onStateChanged = { digiReceiver.setSenderActive($0 != .idle) }
        _digiReceiver = StateObject(wrappedValue: digiReceiver)
        _digiSender = StateObject(wrappedValue: digiSender)
        let freeDVReceiver = FreeDVReceiver(logSubsystem: "com.ftx1remote.ipad", channels: ReceiveAudioChannel.rigReceivers)
        let microphone = FreeDVDeviceMicrophone(logSubsystem: "com.ftx1remote.ipad")
        let freeDVSender = FreeDVSender(link: nil, microphone: microphone, logSubsystem: "com.ftx1remote.ipad")
        freeDVSender.onStateChanged = { freeDVReceiver.setSenderActive($0 != .idle) }
        microphone.onSamples = { [weak freeDVSender] in freeDVSender?.ingestMicrophone(samples: $0, sampleRate: $1) }
        microphone.onFailure = { [weak freeDVSender] in freeDVSender?.microphoneFailed($0) }
        freeDVMicrophone = microphone
        _freeDVReceiver = StateObject(wrappedValue: freeDVReceiver)
        _freeDVSender = StateObject(wrappedValue: freeDVSender)
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "?"
        let freeDVReporter = FreeDVReporter(version: "FTX1Remote \(version)", logSubsystem: "com.ftx1remote.ipad",
                                            os: "iPadOS")
        freeDVReceiver.onHeard = { [weak freeDVReporter] station in
            freeDVReporter?.reportHeard(callsign: station.callsign, snrDB: station.snrDB)
        }
        _freeDVReporter = StateObject(wrappedValue: freeDVReporter)
        _cwSender = StateObject(wrappedValue: CWSender(link: piViewModel, logSubsystem: "com.ftx1remote.ipad"))
    }

    var body: some Scene {
        WindowGroup {
            ContentView(digital: digital)
                .environmentObject(viewModel)
                .environmentObject(piViewModel)
                .environmentObject(cwReceiver)
                .environmentObject(digiReceiver)
                .environmentObject(digiSender)
                .environmentObject(freeDVReceiver)
                .environmentObject(freeDVSender)
                .environmentObject(freeDVReporter)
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
                    let digi = digiReceiver
                    let freeDV = freeDVReceiver
                    let feed: @MainActor (Data, FilterSide) -> Void = { pcm, side in
                        let channel: ReceiveAudioChannel = side == .main ? .main : .sub
                        receiver.ingest(pcm: pcm, sampleRate: AudioStreamFormat.sampleRate, channel: channel)
                        digital.ingest(pcm: pcm, channel: channel)
                        // Int16 little-endian, the relay's format;
                        // converted only while something decodes it.
                        let samples = digi.isRunning || freeDV.isRunning ? pcm.withUnsafeBytes { raw in
                            raw.bindMemory(to: Int16.self).map { Float($0) / 32768 }
                        } : []
                        // Called either way: they note whether SUB audio arrives.
                        digi.ingest(samples: samples, sampleRate: AudioStreamFormat.sampleRate, channel: channel)
                        freeDV.ingest(samples: samples, sampleRate: AudioStreamFormat.sampleRate, channel: channel)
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
