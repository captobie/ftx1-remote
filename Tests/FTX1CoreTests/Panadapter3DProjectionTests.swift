import CoreGraphics
import Foundation
@testable import FTX1Core
import Testing

struct Panadapter3DProjectionTests {
    let size = CGSize(width: 1000, height: 400)
    let projection = Panadapter3DProjection(depth: 80, rise: 0.5, height: 0.3, backScale: 0.5)

    @Test func frontRowSpansTheWidth() {
        #expect(projection.point(fraction: 0, depth: 0, size: size).x == 0)
        #expect(projection.point(fraction: 1, depth: 0, size: size).x == 1000)
        #expect(projection.baseY(atDepth: 0, size: size) == 400 - Panadapter3DProjection.bottomMargin)
    }

    @Test func backRowIsNarrowerAndHigher() {
        let left = projection.point(fraction: 0, depth: 1, size: size)
        let right = projection.point(fraction: 1, depth: 1, size: size)
        #expect(left.x == 250)
        #expect(right.x == 750)
        #expect(left.y == 400 - Panadapter3DProjection.bottomMargin - 200)
    }

    @Test func pointerReadsTheBasePlane() {
        for d in [0.0, 0.3, 0.75, 1.0] {
            for f in [0.1, 0.5, 0.82] {
                let point = projection.point(fraction: f, depth: d, size: size)
                #expect(abs(projection.fraction(at: point, size: size) - f) < 1e-9)
            }
        }
        // Above the back row counts as the back row; below the front as the front.
        #expect(abs(projection.fraction(at: CGPoint(x: 250, y: 0), size: size)) < 1e-9)
        #expect(abs(projection.fraction(at: CGPoint(x: 0, y: 400), size: size)) < 1e-9)
    }

    @Test func settingsAreClamped() {
        let wild = Panadapter3DProjection(depth: 5000, rise: 5, height: -1, backScale: 0)
        #expect(wild.depth == Panadapter3DProjection.depthRange.upperBound)
        #expect(wild.rise == Panadapter3DProjection.riseRange.upperBound)
        #expect(wild.height == Panadapter3DProjection.heightRange.lowerBound)
        #expect(wild.backScale == Panadapter3DProjection.backScaleRange.lowerBound)
    }

    @Test func levelRowsShiftAndCopyNewestFirst() {
        let rows = PannableLevelRows(width: 4, height: 3)
        rows.append(Data([1, 2, 3, 4]))
        rows.append(Data([5, 6, 7, 8]))
        rows.shift(bins: 1)
        var out = [UInt8](repeating: 9, count: 8)
        let copied = out.withUnsafeMutableBytes { rows.copy(rows: 2, into: $0.baseAddress!) }
        #expect(copied == 2)
        #expect(out == [6, 7, 8, 0, 2, 3, 4, 0])
    }
}
