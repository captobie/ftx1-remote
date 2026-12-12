import Accelerate
import Foundation
import Network
import os

/// What `LocalSDRModel` drives for audio: a KiwiSDR's sound stream or an
/// RTL-SDR session's channel receiver. Events in the Kiwi's shapes.
public protocol SDRSoundStream: AnyObject, Sendable {
    var events: AsyncStream<KiwiSDRClient.Event> { get }
    func start() async
    func stop() async
    func tune(_ tuning: KiwiTuning) async
    func setReceiver(_ settings: KiwiReceiverSettings) async
}

/// What `LocalSDRModel` drives for the waterfall.
public protocol SDRWaterfallStream: AnyObject, Sendable {
    var events: AsyncStream<KiwiWaterfallClient.Event> { get }
    func start() async
    func stop() async
    func setView(zoom: Int, start: Int) async
}

extension KiwiSDRClient: SDRSoundStream {}
extension KiwiWaterfallClient: SDRWaterfallStream {}

/// rtl_tcp's wire format (librtlsdr's `rtl_tcp.c`): the server sends a
/// 12-byte header ("RTL0", tuner type, gain count, big-endian), then
/// unsigned 8-bit interleaved I/Q forever; the client sends 5-byte
/// commands (one command byte, a big-endian UInt32).
public enum RTLTCPProtocol {
    public struct Header: Equatable, Sendable {
        public let tunerType: UInt32
        public let gainCount: UInt32

        public init?(_ bytes: [UInt8]) {
            guard bytes.count >= 12, bytes[0] == 0x52, bytes[1] == 0x54, bytes[2] == 0x4C, bytes[3] == 0x30
            else { return nil }
            func u32(_ at: Int) -> UInt32 {
                UInt32(bytes[at]) << 24 | UInt32(bytes[at + 1]) << 16 | UInt32(bytes[at + 2]) << 8 | UInt32(bytes[at + 3])
            }
            tunerType = u32(4)
            gainCount = u32(8)
        }

        public var tunerName: String {
            switch tunerType {
            case 1: "E4000"
            case 2: "FC0012"
            case 3: "FC0013"
            case 4: "FC2580"
            case 5: "R820T"
            case 6: "R828D"
            default: "unknown"
            }
        }
    }

    public enum Command: UInt8, Sendable {
        case frequency = 0x01
        case sampleRate = 0x02
        /// 0 = automatic tuner gain, 1 = manual.
        case gainMode = 0x03
        /// Tenths of a dB, one of the tuner's steps.
        case gain = 0x04
        case frequencyCorrection = 0x05
        /// The RTL2832's own digital AGC.
        case rtlAGC = 0x08
        case directSampling = 0x09
        case offsetTuning = 0x0A
        case biasTee = 0x0E
    }

    public static func command(_ command: Command, _ value: UInt32) -> Data {
        Data([command.rawValue, UInt8(value >> 24 & 0xFF), UInt8(value >> 16 & 0xFF),
              UInt8(value >> 8 & 0xFF), UInt8(value & 0xFF)])
    }

    public static func command(_ command: Command, signed value: Int32) -> Data {
        self.command(command, UInt32(bitPattern: value))
    }

    /// The R820T/R828D's gain steps, tenths of a dB (librtlsdr's
    /// `r82xx_gains`), which rtl_tcp's header counts (29).
    public static let r820tGains: [Int] = [
        0, 9, 14, 27, 37, 77, 87, 125, 144, 157, 166, 197, 207, 229, 254, 280, 297,
        328, 338, 364, 372, 386, 402, 421, 434, 439, 445, 480, 496,
    ]

    /// "host" or "host:port" (1234 when absent).
    public static func endpoint(hostPort: String) -> (host: String, port: UInt16)? {
        var text = hostPort.trimmingCharacters(in: .whitespacesAndNewlines)
        for prefix in ["rtl_tcp://", "tcp://"] where text.lowercased().hasPrefix(prefix) {
            text.removeFirst(prefix.count)
        }
        while text.hasSuffix("/") { text.removeLast() }
        guard !text.isEmpty, !text.contains(" ") else { return nil }
        if let colon = text.lastIndex(of: ":"), !text.hasPrefix("[") {
            let host = String(text[..<colon])
            guard !host.isEmpty, let port = UInt16(text[text.index(after: colon)...]), port > 0 else { return nil }
            return (host, port)
        }
        return (text, 1234)
    }
}

/// An RTL-SDR on rtl_tcp (the dongle on a Pi, raw IQ over TCP), seen
/// through the same two streams a KiwiSDR gives `LocalSDRModel`: `sound`
/// (audio frames + S-meter, `KiwiSDRClient.Event`) and a waterfall made by
/// `makeWaterfall()` (rows in a `KiwiWaterfallGeometry`, here spanning the
/// tuner's whole range with the zoom limited to one capture). Unlike a
/// Kiwi, the demodulating and the FFT happen here (`RTLChannelReceiver`,
/// `RTLSpectrum`), on this session's serial queue.
///
/// The tuner's centre follows the waterfall view: it moves only when the
/// view (or, with no waterfall, the carrier) leaves the current capture.
/// One connection per session; rtl_tcp serves one client at a time, so a
/// second connection waits without a header — reported as busy.
public final class RTLSDRSession: @unchecked Sendable {
    public static let sampleRate = 1_024_000
    /// 2^11 captures fill the geometry; zoom 11 shows one capture (1.024
    /// MHz), zoom 17 a 64th of it (16 kHz).
    public static let geometry = KiwiWaterfallGeometry(
        bandwidthHz: Double(sampleRate) * 2_048, fftSize: 1024, zoomMax: 17, zoomMin: 11,
        lowHz: 24_000_000, highHz: 1_766_000_000)
    public static let frequencyRange = 24_000_000...1_766_000_000
    /// The audio rate handed out (exact: the dongle's rate / 64).
    public static let audioRate = RTLChannelReceiver.audioRate
    private static let rowSamples = 65_536
    private static let frameSamples = 1_024
    private static let headerTimeout: TimeInterval = 5
    private static let silenceTimeout: TimeInterval = 10

    public let sound: Sound
    private let queue = DispatchQueue(label: "com.ftx1remote.rtlsdr", qos: .userInteractive)
    private let logger: Logger
    private let host: String
    private let port: UInt16
    private var ppm: Int
    private let onAudio: (@Sendable (KiwiAudioChunk) -> Void)?

    // Everything below: on `queue` only.
    private var connection: NWConnection?
    private var finished = false
    private var header: RTLTCPProtocol.Header?
    private var headerBytes: [UInt8] = []
    /// An odd byte left over (I without its Q).
    private var carry: UInt8?
    private var centreHz = 0
    private var gainTenths: Int?
    private var tuning: KiwiTuning
    private let channel = RTLChannelReceiver(inputRate: Double(sampleRate))
    private let spectrum = RTLSpectrum()
    private var waterfall: Waterfall?
    private var view: (zoom: Int, start: Int)?
    private var pendingAudio: [Int16] = []
    private var sequence: UInt32 = 0
    private var overload = false
    private var lastData = Date()
    private var watchdog: DispatchSourceTimer?
    private var startedAt = Date()

    /// `gainTenthsDB`: nil = the tuner's automatic gain. `squelch`: the
    /// FM noise squelch, 0 (open) … 1.
    public init(hostPort: String, tuning: KiwiTuning, gainTenthsDB: Int?, ppm: Int, squelch: Double = 0,
                logSubsystem: String, onAudio: (@Sendable (KiwiAudioChunk) -> Void)? = nil) {
        let endpoint = RTLTCPProtocol.endpoint(hostPort: hostPort)
        host = endpoint?.host ?? ""
        port = endpoint?.port ?? 1234
        self.ppm = ppm
        self.tuning = tuning
        self.gainTenths = gainTenthsDB
        self.onAudio = onAudio
        logger = Logger(subsystem: logSubsystem, category: "rtlsdr")
        sound = Sound()
        sound.session = self
        channel.setTuning(tuning)
        channel.squelch = squelch
    }

    /// A waterfall stream for this session (one per `start`).
    public func makeWaterfall() -> Waterfall {
        let stream = Waterfall()
        stream.session = self
        return stream
    }

    // MARK: - Connection

    fileprivate func start() {
        queue.async { [self] in
            guard connection == nil, !finished else { return }
            guard !host.isEmpty, let nwPort = NWEndpoint.Port(rawValue: port) else {
                finish(.invalidHost)
                return
            }
            let parameters = NWParameters.tcp
            if let tcp = parameters.defaultProtocolStack.transportProtocol as? NWProtocolTCP.Options {
                tcp.noDelay = true
            }
            let connection = NWConnection(host: NWEndpoint.Host(host), port: nwPort, using: parameters)
            self.connection = connection
            logger.notice("connecting to \(self.host, privacy: .public):\(self.port)")
            connection.stateUpdateHandler = { [weak self] state in
                self?.queue.async { self?.handle(state) }
            }
            connection.start(queue: queue)
            startedAt = Date()
            lastData = Date()
            let timer = DispatchSource.makeTimerSource(queue: queue)
            timer.schedule(deadline: .now() + 1, repeating: 1)
            timer.setEventHandler { [weak self] in self?.checkWatchdog() }
            timer.resume()
            watchdog = timer
        }
    }

    /// Closes the connection (rtl_tcp takes the next client). Holds the
    /// session until that has happened.
    func stop() {
        queue.async { [self] in
            guard !finished else { return }
            logger.notice("stop()")
            finish(nil)
        }
    }

    private func handle(_ state: NWConnection.State) {
        guard !finished else { return }
        switch state {
        case .ready:
            logger.notice("TCP connected, waiting for the rtl_tcp header")
            receive()
        case .waiting(let error):
            // Refused and DNS failures only ever "wait"; fail at once.
            logger.error("connection waiting: \(error.localizedDescription, privacy: .public)")
            finish(.unreachable(error.localizedDescription))
        case .failed(let error):
            logger.error("connection failed: \(error.localizedDescription, privacy: .public)")
            finish(.unreachable(error.localizedDescription))
        default:
            break
        }
    }

    private func checkWatchdog() {
        guard !finished else { return }
        if header == nil, Date().timeIntervalSince(startedAt) > Self.headerTimeout {
            // rtl_tcp accepts a second client but never answers it.
            logger.error("no rtl_tcp header in \(Self.headerTimeout) s — another client has the dongle?")
            finish(.busy)
        } else if header != nil, Date().timeIntervalSince(lastData) > Self.silenceTimeout {
            logger.error("no IQ for \(Self.silenceTimeout) s")
            finish(.noResponse)
        }
    }

    private func receive() {
        connection?.receive(minimumIncompleteLength: 1, maximumLength: 1 << 16) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            // Already on `queue`.
            guard !self.finished else { return }
            if let data, !data.isEmpty {
                self.lastData = Date()
                self.consume(data)
            }
            if let error {
                self.logger.error("receive failed: \(error.localizedDescription, privacy: .public)")
                self.finish(.unreachable(error.localizedDescription))
                return
            }
            if isComplete {
                self.logger.notice("rtl_tcp closed the connection")
                self.finish(.unreachable(String(localized: "rtlSDR.error.closed", bundle: .module)))
                return
            }
            self.receive()
        }
    }

    private func send(_ data: Data) {
        connection?.send(content: data, completion: .contentProcessed { [weak self] error in
            if let error { self?.logger.error("send failed: \(error.localizedDescription, privacy: .public)") }
        })
    }

    private func finish(_ error: KiwiSDRError?) {
        guard !finished else { return }
        finished = true
        watchdog?.cancel()
        watchdog = nil
        connection?.cancel()
        connection = nil
        waterfall?.finish(nil)
        waterfall = nil
        sound.continuation.yield(.closed(error))
        sound.continuation.finish()
    }

    // MARK: - Setup

    private func headerArrived(_ header: RTLTCPProtocol.Header) {
        self.header = header
        logger.notice("rtl_tcp: tuner \(header.tunerName, privacy: .public), \(header.gainCount) gain steps")
        send(RTLTCPProtocol.command(.sampleRate, UInt32(Self.sampleRate)))
        send(RTLTCPProtocol.command(.frequencyCorrection, signed: Int32(ppm)))
        send(RTLTCPProtocol.command(.rtlAGC, 0))
        applyGain()
        retune(to: clampedCentre(tuning.carrierHz), force: true)
        sound.continuation.yield(.ready(sampleRate: Self.audioRate))
        if let waterfall { waterfall.announce() }
    }

    private func applyGain() {
        if let gainTenths {
            send(RTLTCPProtocol.command(.gainMode, 1))
            send(RTLTCPProtocol.command(.gain, UInt32(max(gainTenths, 0))))
        } else {
            send(RTLTCPProtocol.command(.gainMode, 0))
        }
    }

    private func clampedCentre(_ hz: Int) -> Int {
        min(max(hz, Self.frequencyRange.lowerBound), Self.frequencyRange.upperBound)
    }

    private func retune(to hz: Int, force: Bool = false) {
        guard force || hz != centreHz else { return }
        centreHz = hz
        channel.centreHz = hz
        channel.resetForRetune()
        // Samples still on their way are from the old centre.
        spectrum.restart(settleSamples: Self.sampleRate / 25)
        send(RTLTCPProtocol.command(.frequency, UInt32(hz)))
        logger.debug("tuner centre \(hz) Hz")
    }

    // MARK: - Tuning and view

    fileprivate func setTuning(_ new: KiwiTuning) {
        queue.async { [self] in
            tuning = new
            channel.setTuning(new)
            guard header != nil else { return }
            // Keep the carrier inside the capture; with a waterfall the
            // view's pan normally moves the centre first.
            let margin = Self.sampleRate / 2 - 20_000
            if abs(new.carrierHz - centreHz) > margin {
                retune(to: clampedCentre(new.carrierHz))
                placeViewIfNeeded()
            }
        }
    }

    /// The dongle's frequency correction, ppm; applied at once (librtlsdr
    /// retunes with it).
    public func setPPM(_ value: Int) {
        queue.async { [self] in
            guard value != ppm else { return }
            ppm = value
            guard header != nil else { return }
            send(RTLTCPProtocol.command(.frequencyCorrection, signed: Int32(value)))
            // The capture moves a little: restart the spectrum average.
            spectrum.restart(settleSamples: Self.sampleRate / 25)
        }
    }

    /// The FM noise squelch, 0 (always open) … 1.
    public func setSquelch(_ level: Double) {
        queue.async { [self] in channel.squelch = min(max(level, 0), 1) }
    }

    /// nil = the tuner's automatic gain.
    public func setGain(tenthsDB tenths: Int?) {
        queue.async { [self] in
            gainTenths = tenths
            if header != nil { applyGain() }
        }
    }

    fileprivate func attach(_ stream: Waterfall) {
        queue.async { [self] in
            waterfall?.finish(nil)
            waterfall = stream
            if header != nil { stream.announce() }
        }
    }

    fileprivate func detach(_ stream: Waterfall) {
        queue.async { [self] in
            if waterfall === stream { waterfall = nil }
            stream.finish(nil)
        }
    }

    fileprivate func setView(zoom: Int, start: Int) {
        queue.async { [self] in
            view = (Self.geometry.clampZoom(zoom), start)
            spectrum.configure(fftSize: Self.geometry.fftSize << (Self.geometry.clampZoom(zoom) - Self.geometry.zoomMin))
            placeViewIfNeeded()
        }
    }

    /// The view's first bin in the shifted spectrum, nil if it isn't
    /// inside the current capture.
    private func firstBin(for view: (zoom: Int, start: Int)) -> Int? {
        let geometry = Self.geometry
        let size = spectrum.fftSize
        guard size > 0 else { return nil }
        let lowHz = geometry.hz(xBin: Double(view.start))
        let binHz = Double(Self.sampleRate) / Double(size)
        let captureLow = Double(centreHz) - Double(Self.sampleRate) / 2
        let first = Int(((lowHz - captureLow) / binHz).rounded())
        guard first >= 0, first + geometry.fftSize <= size else { return nil }
        return first
    }

    /// Moves the tuner to the view's centre if the view left the capture.
    private func placeViewIfNeeded() {
        guard let view, header != nil, firstBin(for: view) == nil else { return }
        let geometry = Self.geometry
        let centre = geometry.hz(column: Double(geometry.fftSize) / 2, start: view.start, zoom: view.zoom)
        retune(to: clampedCentre(Int(centre.rounded())))
    }

    // MARK: - Samples

    private func consume(_ data: Data) {
        var bytes = [UInt8](data)
        if header == nil {
            let need = 12 - headerBytes.count
            headerBytes.append(contentsOf: bytes.prefix(need))
            bytes.removeFirst(min(need, bytes.count))
            guard headerBytes.count == 12 else { return }
            guard let parsed = RTLTCPProtocol.Header(headerBytes) else {
                logger.error("not an rtl_tcp server (bad header)")
                finish(.unreachable(String(localized: "rtlSDR.error.notRTLTCP", bundle: .module)))
                return
            }
            headerArrived(parsed)
        }
        if let carry {
            bytes.insert(carry, at: 0)
            self.carry = nil
        }
        if bytes.count % 2 == 1 { carry = bytes.removeLast() }
        guard !bytes.isEmpty else { return }
        processIQ(bytes)
    }

    private func processIQ(_ bytes: [UInt8]) {
        let pairs = bytes.count / 2
        var i = [Float](repeating: 0, count: pairs)
        var q = [Float](repeating: 0, count: pairs)
        var minimum: UInt8 = 255, maximum: UInt8 = 0
        bytes.withUnsafeBufferPointer { raw in
            let base = raw.baseAddress!
            var floats = [Float](repeating: 0, count: bytes.count)
            vDSP_vfltu8(base, 1, &floats, 1, vDSP_Length(bytes.count))
            var offset: Float = -127.4
            var scale: Float = 1 / 128
            vDSP_vsadd(floats, 1, &offset, &floats, 1, vDSP_Length(bytes.count))
            vDSP_vsmul(floats, 1, &scale, &floats, 1, vDSP_Length(bytes.count))
            floats.withUnsafeBufferPointer { f in
                cblas_scopy(Int32(pairs), f.baseAddress!, 2, &i, 1)
                cblas_scopy(Int32(pairs), f.baseAddress! + 1, 2, &q, 1)
            }
            for k in stride(from: 0, to: bytes.count, by: 64) {
                let value = base[k]
                if value < minimum { minimum = value }
                if value > maximum { maximum = value }
            }
        }
        if minimum == 0 || maximum == 255 { overload = true }

        if let waterfall, let view, let row = spectrum.process(i: i, q: q, rowSamples: Self.rowSamples),
           let first = firstBin(for: view) {
            let bins = RTLSpectrum.bytes(from: row, firstBin: first, columns: Self.geometry.fftSize)
            sequence &+= 1
            waterfall.continuation.yield(.row(KiwiWaterfallFrame(xBin: view.start, zoom: view.zoom, bins: bins,
                                                                  sequence: sequence)))
        }

        let audio = channel.process(i: i, q: q)
        guard !audio.isEmpty else { return }
        pendingAudio.reserveCapacity(pendingAudio.count + audio.count)
        for sample in audio {
            pendingAudio.append(Int16(max(min(sample, 1), -1) * 32_000))
        }
        while pendingAudio.count >= Self.frameSamples {
            let frame = Array(pendingAudio.prefix(Self.frameSamples))
            pendingAudio.removeFirst(Self.frameSamples)
            emit(frame)
        }
    }

    private func emit(_ samples: [Int16]) {
        // Uncalibrated: dBFS in the passband, placed so a quiet band at
        // moderate gain reads around S1–S3 (an RTL-SDR has no reference).
        let dBFS = channel.takePowerDBFS() ?? -140
        let gainDB = Double(gainTenths ?? 300) / 10
        let dBm = dBFS - gainDB - 35
        var flags: KiwiSoundFrame.Flags = []
        if overload { flags.insert(.adcOverflow) }
        overload = false
        sequence &+= 1
        let chunk = KiwiAudioChunk(samples: samples, sampleRate: Self.audioRate, smeterDBm: dBm,
                                   flags: flags, sequence: sequence)
        if let onAudio { onAudio(chunk) } else { sound.continuation.yield(.audio(chunk)) }
    }

    // MARK: - The two streams

    /// The audio side, for `LocalSDRModel` as an `SDRSoundStream`.
    public final class Sound: SDRSoundStream, @unchecked Sendable {
        public let events: AsyncStream<KiwiSDRClient.Event>
        fileprivate let continuation: AsyncStream<KiwiSDRClient.Event>.Continuation
        /// Weak: the model holds the session itself.
        fileprivate weak var session: RTLSDRSession?

        fileprivate init() {
            (events, continuation) = AsyncStream.makeStream(bufferingPolicy: .bufferingNewest(256))
        }

        public func start() async { session?.start() }

        /// Closes the connection (rtl_tcp takes the next client).
        public func stop() async {
            session?.stop()
        }

        public func tune(_ tuning: KiwiTuning) async { session?.setTuning(tuning) }

        /// The Kiwi's receiver controls don't apply to an RTL-SDR.
        public func setReceiver(_ settings: KiwiReceiverSettings) async {}

    }

    /// The waterfall side, for `LocalSDRModel` as an `SDRWaterfallStream`.
    public final class Waterfall: SDRWaterfallStream, @unchecked Sendable {
        public let events: AsyncStream<KiwiWaterfallClient.Event>
        fileprivate let continuation: AsyncStream<KiwiWaterfallClient.Event>.Continuation
        fileprivate weak var session: RTLSDRSession?
        private var announced = false
        private let lock = NSLock()

        fileprivate init() {
            (events, continuation) = AsyncStream.makeStream(bufferingPolicy: .bufferingNewest(64))
        }

        public func start() async { session?.attach(self) }
        public func stop() async {
            if let session { session.detach(self) } else { finish(nil) }
        }
        public func setView(zoom: Int, start: Int) async { session?.setView(zoom: zoom, start: start) }

        fileprivate func announce() {
            lock.lock()
            defer { lock.unlock() }
            guard !announced else { return }
            announced = true
            continuation.yield(.ready(geometry: RTLSDRSession.geometry, cal: 0))
        }

        fileprivate func finish(_ error: KiwiSDRError?) {
            continuation.yield(.closed(error))
            continuation.finish()
        }
    }
}
