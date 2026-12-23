import Foundation

/// Several key sources behind one, for a driver that takes a single source:
/// only the selected one runs and is heard. Switching reports `.closed`
/// first, so the driver releases whatever the old one held.
public final class CWSelectableKeySource: CWKeySource, @unchecked Sendable {
    public let events: AsyncStream<CWKeySourceEvent>
    private let continuation: AsyncStream<CWKeySourceEvent>.Continuation
    private let sources: [CWKeySource]
    private let lock = NSLock()
    // Lock-protected.
    private var selected: Int
    private var running = false
    private var consumers: [Task<Void, Never>] = []

    public init(sources: [CWKeySource], selected: Int = 0) {
        self.sources = sources
        self.selected = selected
        (events, continuation) = AsyncStream.makeStream(of: CWKeySourceEvent.self)
        for (index, source) in sources.enumerated() {
            let stream = source.events
            consumers.append(Task.detached(priority: .high) { [weak self] in
                for await event in stream {
                    self?.forward(event, from: index)
                }
            })
        }
    }

    deinit {
        consumers.forEach { $0.cancel() }
        continuation.finish()
    }

    public func start() {
        lock.withLock {
            running = true
            sources[selected].start()
        }
    }

    public func stop() {
        lock.withLock {
            running = false
            sources[selected].stop()
            continuation.yield(.link(.closed))
        }
    }

    public func select(_ index: Int) {
        lock.withLock {
            guard index != selected, sources.indices.contains(index) else { return }
            sources[selected].stop()
            selected = index
            continuation.yield(.link(.closed))
            if running { sources[index].start() }
        }
    }

    private func forward(_ event: CWKeySourceEvent, from index: Int) {
        lock.withLock {
            guard index == selected, running else { return }
            continuation.yield(event)
        }
    }
}
