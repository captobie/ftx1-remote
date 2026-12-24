#if os(macOS)
import AppKit
#else
import UIKit
#endif
import Combine
import SwiftUI

/// The spectrum scope's vertical scale: whole 5 dB steps around the
/// waterfall's colour range, so the grid only moves when the band's levels
/// really do.
public struct LocalSDRScopeRange: Equatable, Sendable {
    public var bottomDBm: Double
    public var topDBm: Double

    public init(bottomDBm: Double, topDBm: Double) {
        self.bottomDBm = bottomDBm
        self.topDBm = topDBm
    }

    /// Room under the noise and over the colour ceiling.
    public init(floorDBm: Double, ceilingDBm: Double) {
        bottomDBm = ((floorDBm - 5) / 5).rounded(.down) * 5
        topDBm = ((ceilingDBm + 5) / 5).rounded(.up) * 5
    }

    /// Where `dBm` sits from the top (0) to the bottom (1).
    public func depth(dBm: Double) -> Double {
        min(max((topDBm - dBm) / max(topDBm - bottomDBm, 1), 0), 1)
    }
}

/// The newest row as levels, with its own position (it can be ahead of the
/// waterfall, which holds still while the rig transmits).
public struct LocalSDRScopeTrace: Equatable, Sendable {
    public let levelsDBm: [Float]
    public let start: Int
    public let zoom: Int
}

/// What the scope draws, apart from the picture so only the scope's leaf
/// views observe it.
@MainActor
public final class LocalSDRScopeStore {
    @Published public private(set) var trace: LocalSDRScopeTrace?
    public let scale = LocalSDRScopeScale()

    /// How far each row moves the trace (1 = the raw row).
    private static let smoothing: Float = 0.55

    public func add(_ bins: Data, start: Int, zoom: Int, cal: Int) {
        let offset = Float(cal - 255)
        var levels: [Float]
        if let old = trace, old.start == start, old.zoom == zoom, old.levelsDBm.count == bins.count {
            levels = old.levelsDBm
            var i = 0
            for byte in bins {
                levels[i] += (Float(byte) + offset - levels[i]) * Self.smoothing
                i += 1
            }
        } else {
            levels = bins.map { Float($0) + offset }
        }
        trace = LocalSDRScopeTrace(levelsDBm: levels, start: start, zoom: zoom)
    }

    public func reset() {
        trace = nil
        scale.set(nil)
    }
}

/// Changes only when the scale does, so the grid isn't redrawn per row.
@MainActor
public final class LocalSDRScopeScale: ObservableObject {
    @Published public private(set) var range: LocalSDRScopeRange?

    func set(_ value: LocalSDRScopeRange?) {
        if range != value { range = value }
    }
}

/// Horizontal dB lines with their values at the right edge.
struct LocalSDRScopeGrid: View {
    @ObservedObject var scale: LocalSDRScopeScale

    var body: some View {
        Canvas { context, size in
            guard let range = scale.range, size.height > 20 else { return }
            // At least 18 pt between lines.
            let span = range.topDBm - range.bottomDBm
            let step = [10.0, 20, 40].first { $0 / span * size.height >= 18 } ?? 40
            var dBm = (range.topDBm / step).rounded(.down) * step
            while dBm > range.bottomDBm {
                let y = range.depth(dBm: dBm) * size.height
                if y > 6 {
                    var line = Path()
                    line.move(to: CGPoint(x: 0, y: y))
                    line.addLine(to: CGPoint(x: size.width, y: y))
                    context.stroke(line, with: .color(.white.opacity(0.13)), lineWidth: 0.5)
                    context.draw(Text(verbatim: "\(Int(dBm))")
                        .font(.caption2.monospacedDigit())
                        .foregroundColor(.white.opacity(0.6)),
                                 at: CGPoint(x: size.width - 4, y: y), anchor: .trailing)
                }
                dBm -= step
            }
        }
        .allowsHitTesting(false)
    }
}

/// The trace and the fill under it: two layers set straight from the
/// store's publisher (as `LocalSDRWaterfallPicture`), so a row never
/// re-evaluates SwiftUI.
@MainActor
final class LocalSDRScopeLayers {
    private let fill = CAGradientLayer()
    private let fillMask = CAShapeLayer()
    private let line = CAShapeLayer()

    private weak var store: LocalSDRWaterfallStore?
    private var subscription: AnyCancellable?
    private var trace: LocalSDRScopeTrace?
    var bounds = CGRect.zero {
        didSet { if bounds != oldValue { draw() } }
    }
    var frame: LocalSDRModel.WaterfallView? {
        didSet { if frame != oldValue { draw() } }
    }

    func attach(to layer: CALayer, store: LocalSDRWaterfallStore) {
        self.store = store
        let cyan = CGColor(srgbRed: 0.1, green: 0.8, blue: 0.95, alpha: 1)
        fill.colors = [cyan.copy(alpha: 0.55) as Any, cyan.copy(alpha: 0.04) as Any]
        fill.startPoint = CGPoint(x: 0.5, y: 0)
        fill.endPoint = CGPoint(x: 0.5, y: 1)
        fill.mask = fillMask
        line.fillColor = nil
        line.strokeColor = cyan
        line.lineWidth = 1
        line.lineJoin = .round
        layer.masksToBounds = true
        layer.addSublayer(fill)
        layer.addSublayer(line)
        subscription = store.scope.$trace.sink { [weak self] trace in
            // `sink` runs before the property is set: use the value.
            self?.trace = trace
            self?.draw()
        }
    }

    private func draw() {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        defer { CATransaction.commit() }
        fill.frame = bounds
        fillMask.frame = bounds
        line.frame = bounds
        guard let store, let trace, let frame, let range = store.scope.scale.range,
              trace.levelsDBm.count > 1, bounds.width > 0 else {
            line.path = nil
            fillMask.path = nil
            return
        }
        // Each bin's x in the frame being drawn: linear, by frequency.
        let geometry = store.geometry
        func x(bin: Int) -> CGFloat {
            let hz = geometry.hz(column: Double(bin) + 0.5, start: trace.start, zoom: trace.zoom)
            return CGFloat(geometry.column(hz: hz, start: frame.start, zoom: frame.zoom)
                / Double(geometry.fftSize)) * bounds.width
        }
        let first = x(bin: 0)
        let step = x(bin: 1) - first
        let height = Double(bounds.height)
        let path = CGMutablePath()
        for (bin, level) in trace.levelsDBm.enumerated() {
            let point = CGPoint(x: first + CGFloat(bin) * step, y: CGFloat(range.depth(dBm: Double(level)) * height))
            if bin == 0 { path.move(to: point) } else { path.addLine(to: point) }
        }
        line.path = path
        let area = path.mutableCopy() ?? CGMutablePath()
        area.addLine(to: CGPoint(x: first + CGFloat(trace.levelsDBm.count - 1) * step, y: bounds.height))
        area.addLine(to: CGPoint(x: first, y: bounds.height))
        area.closeSubpath()
        fillMask.path = area
    }
}

#if os(macOS)
struct LocalSDRScopePicture: NSViewRepresentable {
    let store: LocalSDRWaterfallStore
    let frame: LocalSDRModel.WaterfallView

    func makeNSView(context: Context) -> ScopeView {
        let view = ScopeView()
        view.wantsLayer = true
        if let layer = view.layer { view.layers.attach(to: layer, store: store) }
        view.layers.frame = frame
        return view
    }

    func updateNSView(_ view: ScopeView, context: Context) { view.layers.frame = frame }

    final class ScopeView: NSView {
        let layers = LocalSDRScopeLayers()
        override var isFlipped: Bool { true }
        override func hitTest(_ point: NSPoint) -> NSView? { nil }
        override func layout() {
            super.layout()
            layers.bounds = bounds
        }
    }
}
#else
struct LocalSDRScopePicture: UIViewRepresentable {
    let store: LocalSDRWaterfallStore
    let frame: LocalSDRModel.WaterfallView

    func makeUIView(context: Context) -> ScopeView {
        let view = ScopeView()
        view.isUserInteractionEnabled = false
        view.layers.attach(to: view.layer, store: store)
        view.layers.frame = frame
        return view
    }

    func updateUIView(_ view: ScopeView, context: Context) { view.layers.frame = frame }

    final class ScopeView: UIView {
        let layers = LocalSDRScopeLayers()
        override func layoutSubviews() {
            super.layoutSubviews()
            layers.bounds = bounds
        }
    }
}
#endif
