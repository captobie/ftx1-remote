import CoreGraphics
import Foundation

/// Keeps a persistent `binCount`×`historyRows` RGBA pixel buffer, newest
/// row at the top, and scrolls it down by one row per frame before writing
/// the new row in. This used to keep the last `historyRows` intensity rows
/// and re-color every pixel from scratch each frame — ~38,400 gradient
/// lookups per frame, ~825k/s at 21 fps — which was fine in a Release build
/// but measured (2026-09-09, `sample`) at ~0.75 of a core in a Debug build,
/// where each lookup's `zip`/`dropFirst` iteration went through unspecialized
/// generic iterators with a malloc/free per pixel. Now each frame is one
/// `memmove` plus `binCount` table lookups (see `WaterfallPalette.lut`).
public final class WaterfallBitmap {
    private let binCount: Int
    private let historyRows: Int
    private let colorSpace = CGColorSpaceCreateDeviceRGB()
    /// Packed RGBA8888, one `UInt32` per pixel, R in the lowest byte — the
    /// same byte order in memory (`r, g, b, a`) as `premultipliedLast`
    /// expects on this little-endian platform. Only ever touched from
    /// `appendRow` — the Mac's
    /// `AutoGainState` for the isolation reasoning.
    nonisolated(unsafe) private var pixels: [UInt32]

    public nonisolated init(binCount: Int, historyRows: Int) {
        self.binCount = binCount
        self.historyRows = historyRows
        pixels = [UInt32](repeating: WaterfallPalette.lut[0], count: binCount * historyRows)
    }

    /// `row` is `binCount` intensity values, 0...1. Prepends as the newest
    /// row (top of the image), dropping the oldest once full. `nonisolated`
    /// to match `process()` — see `AutoGainState`'s doc comment for why.
    public nonisolated func appendRow(_ row: [Float]) -> CGImage? {
        let rowPixels = binCount
        let shiftedPixels = rowPixels * (historyRows - 1)
        pixels.withUnsafeMutableBufferPointer { buffer in
            guard let base = buffer.baseAddress else { return }
            // Overlapping move (row N -> row N+1 for every row) — memmove,
            // not memcpy, semantics are required here.
            memmove(base + rowPixels, base, shiftedPixels * MemoryLayout<UInt32>.size)
            for col in 0..<rowPixels {
                base[col] = WaterfallPalette.lut[WaterfallPalette.index(forIntensity: row[col])]
            }
        }

        return makeImage()
    }

    /// The picture as it stands.
    public nonisolated func makeImage() -> CGImage? {
        // Copied, not wrapped — `pixels` is mutated again next frame, while
        // the CGImage handed out may still be on screen.
        let data = pixels.withUnsafeBufferPointer { Data(buffer: $0) } as CFData
        guard let provider = CGDataProvider(data: data) else { return nil }
        return CGImage(
            width: binCount,
            height: historyRows,
            bitsPerComponent: 8,
            bitsPerPixel: 32,
            bytesPerRow: binCount * 4,
            space: colorSpace,
            bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
            provider: provider,
            decode: nil,
            shouldInterpolate: false,
            intent: .defaultIntent
        )
    }
}
