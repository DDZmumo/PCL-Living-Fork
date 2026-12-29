// SPDX-License-Identifier: MPL-2.0
import Foundation

// One instance per child. Install the callback before spawning so callers can
// drain pipes and wait for exit in either order, without a nested run loop.
final class ChildExit: @unchecked Sendable {
    private let finished = DispatchGroup()
    private let lock = NSLock()
    private var child:Process?
    private var cancelled = false

    func start(_ process:Process) throws {
        lock.lock()
        let skip = cancelled
        lock.unlock()
        if skip {throw CancellationError()}
        finished.enter()
        process.terminationHandler = { [finished] _ in finished.leave() }
        do {try process.run()} catch {
            process.terminationHandler = nil
            finished.leave()
            throw error
        }
        lock.lock()
        child = process
        let stop = cancelled
        lock.unlock()
        if stop && process.isRunning {process.terminate()}
    }
    func cancel() {
        lock.lock()
        let running = cancelled ? nil:child
        cancelled = true
        lock.unlock()
        if let running,running.isRunning {running.terminate()}
    }
    func wait(_ seconds:TimeInterval) -> Bool {
        finished.wait(timeout:.now()+seconds) == .success
    }
}
