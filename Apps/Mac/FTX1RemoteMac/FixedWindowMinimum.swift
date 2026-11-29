import SwiftUI

extension View {
    /// A window root whose minimum size is `width` × `height`, without
    /// SwiftUI measuring the content for it.
    ///
    /// A window that takes its size limits from its content (every
    /// `WindowGroup`/`Window` here) has its hosting view recompute the
    /// content's minimum after every SwiftUI update — a full `sizeThatFits`
    /// pass over the whole view tree, before the ordinary layout. In the
    /// main window that pass was ~10× the layout itself, and with the
    /// meters, digits and polled values updating several times a second it
    /// kept the main thread busy (measured 2026-11-29 in a Debug build:
    /// 1,383 of 4,305 main-thread samples in that pass). A `GeometryReader`
    /// reports its proposal without asking its children, so the pass stops
    /// at the root; the fixed frame then gives the window its minimum.
    ///
    /// Only for roots whose real minimum is the fixed one already (checked
    /// for the main window: 560 × 392 with the title bar either way). The
    /// content is placed as before: centred, overflowing evenly when the
    /// window is shorter than it.
    func fixedWindowMinimum(width: CGFloat, height: CGFloat) -> some View {
        GeometryReader { proxy in
            // Exactly the window's size: content smaller is centred, and
            // content taller than the window overflows evenly at top and
            // bottom, as the old flexible frame did.
            self.frame(width: proxy.size.width, height: proxy.size.height)
        }
        .frame(minWidth: width, minHeight: height)
    }
}
