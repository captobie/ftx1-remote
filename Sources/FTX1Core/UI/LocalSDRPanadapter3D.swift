#if os(macOS)
import AppKit
#else
import UIKit
#endif
import Combine
import Metal
import MetalKit
import SwiftUI

/// How the 3D panadapter is laid out: the newest `depth` waterfall rows as
/// a surface, oldest at the back. The front row spans the full width at the
/// bottom, so it lines up with the frequency scale, the flat waterfall and
/// the passband; each older row sits higher (`rise` of the view's height
/// at the back) and narrower (`backScale` of the width at the back), and a
/// full-scale level stands `height` of the view's height at the front.
/// Shared by the Metal shader (as `Uniforms`) and the SwiftUI overlay and
/// pointer mapping, so both use exactly the same picture.
public struct Panadapter3DProjection: Equatable, Sendable {
    public var depth: Int
    public var rise: Double
    public var height: Double
    public var backScale: Double

    public static let depthRange = 24...200
    public static let riseRange = 0.15...0.7
    public static let heightRange = 0.1...0.8
    public static let backScaleRange = 0.35...1.0
    public static let standard = Panadapter3DProjection(depth: 80, rise: 0.45, height: 0.35, backScale: 0.6)

    /// Points between the front row's base and the bottom edge.
    public static let bottomMargin: CGFloat = 3

    public init(depth: Int, rise: Double, height: Double, backScale: Double) {
        self.depth = min(max(depth, Self.depthRange.lowerBound), Self.depthRange.upperBound)
        self.rise = min(max(rise, Self.riseRange.lowerBound), Self.riseRange.upperBound)
        self.height = min(max(height, Self.heightRange.lowerBound), Self.heightRange.upperBound)
        self.backScale = min(max(backScale, Self.backScaleRange.lowerBound), Self.backScaleRange.upperBound)
    }

    /// Width scale at depth `d` (0 front … 1 back).
    public func scale(atDepth d: Double) -> Double { 1 - d * (1 - backScale) }

    /// The base line's y (y down) of the row at depth `d`.
    public func baseY(atDepth d: Double, size: CGSize) -> CGFloat {
        size.height - Self.bottomMargin - CGFloat(d * rise) * size.height
    }

    /// Where a frequency at `fraction` of the front row (0 left … 1 right)
    /// sits at depth `d` on the base plane.
    public func point(fraction: Double, depth d: Double, size: CGSize) -> CGPoint {
        CGPoint(x: size.width / 2 + CGFloat((fraction - 0.5) * scale(atDepth: d)) * size.width,
                y: baseY(atDepth: d, size: size))
    }

    /// The front-row fraction under `point`, read on the base plane (a
    /// point above the back row counts as the back row, below the front
    /// as the front) — so a click on a trace near the back tunes to it.
    public func fraction(at point: CGPoint, size: CGSize) -> Double {
        guard size.width > 0, size.height > 0 else { return 0.5 }
        let front = baseY(atDepth: 0, size: size)
        let d = rise > 0 ? min(max(Double((front - point.y) / size.height) / rise, 0), 1) : 0
        return 0.5 + Double((point.x - size.width / 2) / size.width) / scale(atDepth: d)
    }

    /// `fraction(at:)` as an x in the front row's frame, the one every
    /// waterfall pointer handler works in.
    public func frontX(at point: CGPoint, size: CGSize) -> CGFloat {
        CGFloat(fraction(at: point, size: size)) * size.width
    }
}

/// The 3D panadapter's settings, stored under `localSDR.panadapter.*`.
public enum Panadapter3DSettings {
    public static let depthKey = "localSDR.panadapter.depth"
    public static let riseKey = "localSDR.panadapter.rise"
    public static let heightKey = "localSDR.panadapter.height"
    public static let backScaleKey = "localSDR.panadapter.backScale"
    /// What the SDR view shows: `LocalSDRDisplayMode`'s raw value.
    public static let displayKey = "localSDR.display"
    /// The 3D part's share of the height when both show.
    public static let fractionKey = "localSDR.panadapter.fraction"
}

/// What the SDR view shows: the flat waterfall, the 3D panadapter or the
/// spectrum scope, or one of the last two above the waterfall.
public enum LocalSDRDisplayMode: String, CaseIterable, Identifiable, Sendable {
    case waterfall, panadapter, both, scope, scopeBoth
    public var id: String { rawValue }

    enum Top { case panadapter, scope }

    /// The upper view, nil for the waterfall alone.
    var top: Top? {
        switch self {
        case .waterfall: nil
        case .panadapter, .both: .panadapter
        case .scope, .scopeBoth: .scope
        }
    }

    var showsWaterfall: Bool { self != .panadapter && self != .scope }
}

// MARK: - Metal

/// Draws the surface and its traces. Per row (~19 a second) the CPU copies
/// `depth` rows of bytes into a buffer and asks for one redraw; the heights,
/// colours and perspective are all worked out in the vertex shader, so the
/// main thread's share stays a memcpy (`PannableLevelRows`).
@MainActor
final class Panadapter3DRenderer: NSObject, MTKViewDelegate {
    struct Uniforms {
        var width: UInt32
        var depth: UInt32
        var frontBase: Float
        var rise: Float
        var height: Float
        var backScale: Float
        var offset: Float
        var padding: Float = 0
    }

    let device: MTLDevice
    private let queue: MTLCommandQueue
    private let surfacePipeline: MTLRenderPipelineState
    private let linePipeline: MTLRenderPipelineState
    private let depthState: MTLDepthStencilState
    private let palette: [UInt32] = WaterfallPalette.lut

    private var levelBuffers: [MTLBuffer] = []
    private var bufferIndex = 0
    private let inFlight = DispatchSemaphore(value: 3)
    private var surfaceIndices: MTLBuffer?
    private var lineIndices: MTLBuffer?
    private var indexShape: (width: Int, depth: Int)?

    weak var store: LocalSDRWaterfallStore?
    var projection = Panadapter3DProjection.standard
    /// The picture's offset from the frame being drawn, as a fraction of
    /// the width (a pan in flight), as `LocalSDRWaterfallPicture` does.
    var offset: Double = 0
    var hasPicture = false

    init?(device: MTLDevice) {
        self.device = device
        guard let queue = device.makeCommandQueue(),
              let library = try? device.makeLibrary(source: Self.shaderSource, options: nil),
              let fragment = library.makeFunction(name: "panadapterFragment"),
              let surfaceVertex = library.makeFunction(name: "panadapterSurfaceVertex"),
              let lineVertex = library.makeFunction(name: "panadapterLineVertex")
        else { return nil }
        self.queue = queue
        func pipeline(_ vertex: MTLFunction) -> MTLRenderPipelineState? {
            let descriptor = MTLRenderPipelineDescriptor()
            descriptor.vertexFunction = vertex
            descriptor.fragmentFunction = fragment
            descriptor.colorAttachments[0].pixelFormat = .bgra8Unorm
            descriptor.depthAttachmentPixelFormat = .depth32Float
            return try? device.makeRenderPipelineState(descriptor: descriptor)
        }
        let depthDescriptor = MTLDepthStencilDescriptor()
        depthDescriptor.depthCompareFunction = .lessEqual
        depthDescriptor.isDepthWriteEnabled = true
        guard let surface = pipeline(surfaceVertex), let line = pipeline(lineVertex),
              let depthState = device.makeDepthStencilState(descriptor: depthDescriptor) else { return nil }
        surfacePipeline = surface
        linePipeline = line
        self.depthState = depthState
        super.init()
    }

    func mtkView(_ view: MTKView, drawableSizeWillChange size: CGSize) {
        view.setNeedsDisplayCompat()
    }

    func draw(in view: MTKView) {
        guard let store, let pass = view.currentRenderPassDescriptor, let drawable = view.currentDrawable,
              let command = queue.makeCommandBuffer(),
              let encoder = command.makeRenderCommandEncoder(descriptor: pass) else { return }
        let width = store.geometry.fftSize
        let depth = projection.depth
        if hasPicture, width > 1, prepareIndices(width: width, depth: depth),
           let surfaceIndices, let lineIndices {
            inFlight.wait()
            let buffer = levelBuffer(bytes: width * depth)
            let rows = store.copyLevels(rows: depth, into: buffer.contents())
            if rows == depth {
                let size = view.bounds.size
                var uniforms = Uniforms(
                    width: UInt32(width), depth: UInt32(depth),
                    frontBase: Float(-1 + 2 * Panadapter3DProjection.bottomMargin / max(size.height, 1)),
                    rise: Float(2 * projection.rise), height: Float(2 * projection.height),
                    backScale: Float(projection.backScale), offset: Float(offset))
                var steps = store.paletteSteps
                encoder.setDepthStencilState(depthState)
                for (pipeline, indices, type) in [(surfacePipeline, surfaceIndices, MTLPrimitiveType.triangle),
                                                  (linePipeline, lineIndices, .line)] {
                    encoder.setRenderPipelineState(pipeline)
                    encoder.setVertexBytes(&uniforms, length: MemoryLayout<Uniforms>.stride, index: 0)
                    encoder.setVertexBuffer(buffer, offset: 0, index: 1)
                    encoder.setVertexBytes(&steps, length: steps.count, index: 2)
                    palette.withUnsafeBytes { raw in
                        if let base = raw.baseAddress {
                            encoder.setVertexBytes(base, length: raw.count, index: 3)
                        }
                    }
                    encoder.drawIndexedPrimitives(type: type, indexCount: indices.length / 4,
                                                  indexType: .uint32, indexBuffer: indices, indexBufferOffset: 0)
                }
            }
            let semaphore = inFlight
            command.addCompletedHandler { _ in semaphore.signal() }
        }
        encoder.endEncoding()
        command.present(drawable)
        command.commit()
    }

    private func levelBuffer(bytes: Int) -> MTLBuffer {
        if levelBuffers.count < 3 || levelBuffers[0].length < bytes {
            levelBuffers = (0..<3).compactMap { _ in device.makeBuffer(length: bytes, options: .storageModeShared) }
        }
        bufferIndex = (bufferIndex + 1) % levelBuffers.count
        return levelBuffers[bufferIndex]
    }

    /// Triangles between neighbouring rows, and one line strip per row (as
    /// segment pairs), rebuilt only when the shape changes.
    private func prepareIndices(width: Int, depth: Int) -> Bool {
        if let indexShape, indexShape == (width, depth) { return surfaceIndices != nil && lineIndices != nil }
        indexShape = (width, depth)
        var surface = [UInt32]()
        surface.reserveCapacity((width - 1) * (depth - 1) * 6)
        for row in 0..<(depth - 1) {
            for column in 0..<(width - 1) {
                let a = UInt32(row * width + column), b = a + 1
                let c = a + UInt32(width), d = c + 1
                surface.append(contentsOf: [a, c, b, b, c, d])
            }
        }
        var lines = [UInt32]()
        lines.reserveCapacity((width - 1) * depth * 2)
        for row in 0..<depth {
            for column in 0..<(width - 1) {
                let a = UInt32(row * width + column)
                lines.append(contentsOf: [a, a + 1])
            }
        }
        surfaceIndices = device.makeBuffer(bytes: surface, length: surface.count * 4, options: .storageModeShared)
        lineIndices = device.makeBuffer(bytes: lines, length: lines.count * 4, options: .storageModeShared)
        return surfaceIndices != nil && lineIndices != nil
    }

    /// Compiled at run time (SwiftPM builds outside Xcode don't compile
    /// `.metal` files). `Uniforms` must match the Swift struct above.
    private static let shaderSource = """
    #include <metal_stdlib>
    using namespace metal;

    struct Uniforms {
        uint width; uint depth;
        float frontBase; float rise; float height; float backScale; float offset; float padding;
    };
    struct VOut { float4 position [[position]]; float4 color; };

    static VOut place(uint vid, constant Uniforms& u, const device uchar* levels,
                      constant uchar* steps, constant uint* palette, bool line) {
        uint column = vid % u.width;
        uint row = vid / u.width;
        float level = float(steps[levels[row * u.width + column]]) / 255.0;
        float d = u.depth > 1 ? float(row) / float(u.depth - 1) : 0.0;
        float s = 1.0 - d * (1.0 - u.backScale);
        float f = float(column) / float(u.width - 1) + u.offset;
        float x = (f * 2.0 - 1.0) * s;
        float y = u.frontBase + d * u.rise + level * u.height * s;
        float z = 0.05 + d * 0.9 - (line ? 0.003 : 0.0);
        uint p = palette[min(uint(level * 255.0 + 0.5), 255u)];
        float3 c = float3(float(p & 0xFF), float((p >> 8) & 0xFF), float((p >> 16) & 0xFF)) / 255.0;
        float fog = mix(1.0, 0.4, d);
        if (line) {
            // The traces: the level's colour lifted toward white, never
            // darker than a dim blue, so the noise floor still reads.
            c = max(mix(c, float3(1.0), 0.3), float3(0.12, 0.2, 0.55));
        } else {
            c = c * 0.8;
        }
        VOut out;
        out.position = float4(x, y, z, 1.0);
        out.color = float4(c * fog, 1.0);
        return out;
    }

    vertex VOut panadapterSurfaceVertex(uint vid [[vertex_id]], constant Uniforms& u [[buffer(0)]],
                                        const device uchar* levels [[buffer(1)]],
                                        constant uchar* steps [[buffer(2)]],
                                        constant uint* palette [[buffer(3)]]) {
        return place(vid, u, levels, steps, palette, false);
    }

    vertex VOut panadapterLineVertex(uint vid [[vertex_id]], constant Uniforms& u [[buffer(0)]],
                                     const device uchar* levels [[buffer(1)]],
                                     constant uchar* steps [[buffer(2)]],
                                     constant uint* palette [[buffer(3)]]) {
        return place(vid, u, levels, steps, palette, true);
    }

    fragment float4 panadapterFragment(VOut in [[stage_in]]) { return in.color; }
    """
}

extension MTKView {
    func setNeedsDisplayCompat() {
        #if os(macOS)
        needsDisplay = true
        #else
        setNeedsDisplay()
        #endif
    }
}

/// The Metal view, redrawn on each new row (from the store's publisher, so
/// SwiftUI never re-evaluates per row) and when the projection or the pan
/// offset changes. Hit-testing is off: the pointer layer above handles it.
@MainActor
struct LocalSDRPanadapterSurface {
    let store: LocalSDRWaterfallStore
    let frame: LocalSDRModel.WaterfallView
    let projection: Panadapter3DProjection

    @MainActor
    final class Coordinator {
        var renderer: Panadapter3DRenderer?
        var subscription: AnyCancellable?
        var picture: LocalSDRWaterfallStore.Picture?
        var frame: LocalSDRModel.WaterfallView?
        weak var view: MTKView?

        func attach(_ view: MTKView, store: LocalSDRWaterfallStore) {
            self.view = view
            guard let device = MTLCreateSystemDefaultDevice(), let renderer = Panadapter3DRenderer(device: device)
            else { return }
            renderer.store = store
            self.renderer = renderer
            view.device = device
            view.delegate = renderer
            view.colorPixelFormat = .bgra8Unorm
            view.depthStencilPixelFormat = .depth32Float
            view.clearColor = MTLClearColor(red: 0, green: 0, blue: 0, alpha: 1)
            view.clearDepth = 1
            view.isPaused = true
            view.enableSetNeedsDisplay = true
            subscription = store.$picture.sink { [weak self] picture in
                // `sink` runs before the property is set: use the value.
                self?.picture = picture
                self?.update(store: store)
            }
        }

        func update(store: LocalSDRWaterfallStore) {
            guard let renderer, let view else { return }
            renderer.hasPicture = picture != nil
            if let picture, let frame, picture.zoom == frame.zoom {
                let geometry = store.geometry
                renderer.offset = Double(picture.start - frame.start)
                    / Double(geometry.unitsPerBin(zoom: frame.zoom)) / Double(geometry.fftSize)
            } else {
                renderer.offset = 0
            }
            view.setNeedsDisplayCompat()
        }
    }

    func makeCoordinator() -> Coordinator { Coordinator() }

    @MainActor
    func configure(_ coordinator: Coordinator) {
        coordinator.frame = frame
        coordinator.renderer?.projection = projection
        coordinator.update(store: store)
    }
}

#if os(macOS)
private final class PassthroughMTKView: MTKView {
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
}

extension LocalSDRPanadapterSurface: NSViewRepresentable {
    func makeNSView(context: Context) -> MTKView {
        let view = PassthroughMTKView()
        context.coordinator.attach(view, store: store)
        configure(context.coordinator)
        return view
    }

    func updateNSView(_ view: MTKView, context: Context) { configure(context.coordinator) }
}
#else
extension LocalSDRPanadapterSurface: UIViewRepresentable {
    func makeUIView(context: Context) -> MTKView {
        let view = MTKView()
        view.isUserInteractionEnabled = false
        context.coordinator.attach(view, store: store)
        configure(context.coordinator)
        return view
    }

    func updateUIView(_ view: MTKView, context: Context) { configure(context.coordinator) }
}
#endif

// MARK: - Overlay and settings

/// The passband and dial on the 3D view's base plane: a trapezoid from the
/// front row to the back, drawn with the same projection as the surface.
struct LocalSDRPanadapterPassband: View {
    /// Front-row fractions (0…1) of the passband's edges and the dial.
    let low: Double
    let high: Double
    let dial: Double
    let projection: Panadapter3DProjection

    var body: some View {
        Canvas { context, size in
            let left = min(low, high), right = max(low, high)
            let p = projection
            var band = Path()
            band.move(to: p.point(fraction: left, depth: 0, size: size))
            band.addLine(to: p.point(fraction: right, depth: 0, size: size))
            band.addLine(to: p.point(fraction: right, depth: 1, size: size))
            band.addLine(to: p.point(fraction: left, depth: 1, size: size))
            band.closeSubpath()
            context.fill(band, with: .color(.yellow.opacity(0.12)))
            for edge in [left, right] {
                var line = Path()
                line.move(to: p.point(fraction: edge, depth: 0, size: size))
                line.addLine(to: p.point(fraction: edge, depth: 1, size: size))
                context.stroke(line, with: .color(.yellow.opacity(0.45)), lineWidth: 1)
            }
            var dialLine = Path()
            dialLine.move(to: p.point(fraction: dial, depth: 0, size: size))
            dialLine.addLine(to: p.point(fraction: dial, depth: 1, size: size))
            context.stroke(dialLine, with: .color(.yellow.opacity(0.9)), lineWidth: 1.5)
        }
        .allowsHitTesting(false)
    }
}

/// The display picker (a menu) and the 3D view's shape (a popover).
struct LocalSDRDisplayControls: View {
    @AppStorage(Panadapter3DSettings.displayKey) private var display = LocalSDRDisplayMode.both.rawValue
    @AppStorage(Panadapter3DSettings.depthKey) private var depth = Double(Panadapter3DProjection.standard.depth)
    @AppStorage(Panadapter3DSettings.riseKey) private var rise = Panadapter3DProjection.standard.rise
    @AppStorage(Panadapter3DSettings.heightKey) private var height = Panadapter3DProjection.standard.height
    @AppStorage(Panadapter3DSettings.backScaleKey) private var backScale = Panadapter3DProjection.standard.backScale
    @State private var showsSettings = false

    var body: some View {
        HStack(spacing: 6) {
            Picker(selection: $display) {
                Text("localSDR.display.flat", bundle: .module).tag(LocalSDRDisplayMode.waterfall.rawValue)
                Text("localSDR.display.scope", bundle: .module).tag(LocalSDRDisplayMode.scope.rawValue)
                Text("localSDR.display.scopeBoth", bundle: .module).tag(LocalSDRDisplayMode.scopeBoth.rawValue)
                Text(verbatim: "3D").tag(LocalSDRDisplayMode.panadapter.rawValue)
                Text("localSDR.display.both", bundle: .module).tag(LocalSDRDisplayMode.both.rawValue)
            } label: {
                Text("localSDR.display.label", bundle: .module)
            }
            .pickerStyle(.menu)
            .labelsHidden()
            .fixedSize()
            .help(Text("localSDR.display.help", bundle: .module))
            Button { showsSettings.toggle() } label: { Image(systemName: "slider.horizontal.3") }
                .buttonStyle(ThemedButtonStyle())
                .disabled(LocalSDRDisplayMode(rawValue: display)?.top == .scope
                    || display == LocalSDRDisplayMode.waterfall.rawValue)
                .help(Text("localSDR.panadapter.settings", bundle: .module))
                .popover(isPresented: $showsSettings) { settings }
        }
    }

    private var settings: some View {
        VStack(alignment: .leading, spacing: 10) {
            slider(Text("localSDR.panadapter.depth", bundle: .module), value: $depth,
                   range: Double(Panadapter3DProjection.depthRange.lowerBound)...Double(Panadapter3DProjection.depthRange.upperBound),
                   step: 4, readout: "\(Int(depth))")
            slider(Text("localSDR.panadapter.tilt", bundle: .module), value: $rise, range: Panadapter3DProjection.riseRange,
                   step: 0.05, readout: percent(rise))
            slider(Text("localSDR.panadapter.height", bundle: .module), value: $height, range: Panadapter3DProjection.heightRange,
                   step: 0.05, readout: percent(height))
            slider(Text("localSDR.panadapter.perspective", bundle: .module), value: $backScale, range: Panadapter3DProjection.backScaleRange,
                   step: 0.05, readout: percent(1 - backScale))
            Button(String(localized: "localSDR.panadapter.reset", bundle: .module)) {
                let standard = Panadapter3DProjection.standard
                depth = Double(standard.depth)
                rise = standard.rise
                height = standard.height
                backScale = standard.backScale
            }
            .buttonStyle(ThemedButtonStyle())
        }
        .padding()
        .frame(width: 300)
    }

    private func percent(_ value: Double) -> String { "\(Int((value * 100).rounded())) %" }

    private func slider(_ label: Text, value: Binding<Double>, range: ClosedRange<Double>,
                        step: Double, readout: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack {
                label
                Spacer()
                Text(verbatim: readout).monospacedDigit().themedSecondaryForeground()
            }
            .font(.callout)
            Slider(value: value, in: range, step: step)
        }
    }
}
