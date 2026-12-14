import Foundation
import Testing
@testable import Yuyue

@Suite(.timeLimit(.minutes(1)))
struct SpeechCancellationTests {
    private final class FakeTask: @unchecked Sendable {
        private let lock = NSLock()
        private var stops = 0
        var cancelCount: Int { lock.withLock { stops } }
        func cancel() { lock.withLock { stops += 1 } }
    }

    @Test func cancellationWithoutCallbackStopsOnceAndIgnoresLateResults() async throws {
        let fake = FakeTask()
        typealias Callback = @Sendable (Result<Int, Error>) -> Void
        let (callbacks, started) = AsyncStream<Callback>.makeStream()
        let recognition = Task {
            try await SpeechRecognitionWait<Int>.run { finish in
                started.yield(finish)
                started.finish()
                return { fake.cancel() }
            }
        }
        var iterator = callbacks.makeAsyncIterator()
        let callback = await iterator.next()
        let finish = try #require(callback)
        recognition.cancel()
        recognition.cancel()
        await #expect(throws: CancellationError.self) { try await recognition.value }
        finish(.success(1))
        finish(.failure(CancellationError()))
        #expect(fake.cancelCount == 1)
    }

    @Test func cancellationBeforeStartSkipsRecognition() async {
        let recognition = Task {
            withUnsafeCurrentTask { $0?.cancel() }
            return try await SpeechRecognitionWait<Int>.run { finish in
                Issue.record("Started recognition after cancellation")
                finish(.success(1))
                return {}
            }
        }
        await #expect(throws: CancellationError.self) { try await recognition.value }
    }

    @Test func cancellationDuringStartStopsLateHandleAndAllowsReentrantCallback() async {
        let fake = FakeTask()
        let recognition = Task {
            try await SpeechRecognitionWait<Int>.run { finish in
                withUnsafeCurrentTask { $0?.cancel() }
                return {
                    fake.cancel()
                    finish(.success(1))
                }
            }
        }
        await #expect(throws: CancellationError.self) { try await recognition.value }
        #expect(fake.cancelCount == 1)
    }

    @Test func synchronousCompletionWinsOverDuplicateCallbacks() async throws {
        let fake = FakeTask()
        let result = try await SpeechRecognitionWait<Int>.run { finish in
            finish(.success(42))
            finish(.failure(CancellationError()))
            return { fake.cancel() }
        }
        #expect(result == 42)
        #expect(fake.cancelCount == 0)
    }
}
