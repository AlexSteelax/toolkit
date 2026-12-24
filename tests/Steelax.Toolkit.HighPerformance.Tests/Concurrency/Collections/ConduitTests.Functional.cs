using Steelax.Toolkit.HighPerformance.Concurrency.Collections;

namespace Steelax.Toolkit.HighPerformance.Tests.Concurrency.Collections;

public static partial class ConduitTests
{
    public sealed class Functional
    {
        [Fact]
        public void ReadInOrder_YieldsWrittenItems()
        {
            var conduit = new Conduit<int>(8);

            for (var i = 0; i < 5; i++)
                Assert.True(conduit.TryWrite(i));

            conduit.TryComplete();

            var collected = ReadAll(conduit);

            Assert.Equal(new[] { 0, 1, 2, 3, 4 }, collected);
        }

        [Fact]
        public void FullBuffer_RejectsWrites()
        {
            var conduit = new Conduit<int>(2);

            Assert.True(conduit.TryWrite(1));
            Assert.True(conduit.TryWrite(2));
            Assert.False(conduit.TryWrite(3));
        }

        [Fact]
        public void EmptyRead_ReturnsFalse_WithoutCompletion()
        {
            var conduit = new Conduit<int>(4);

            Assert.False(conduit.TryRead(out _));
            Assert.False(conduit.IsCompleted);
            Assert.Equal(0, conduit.Count);
        }

        [Fact]
        public void Count_TracksBufferedItems()
        {
            var conduit = new Conduit<int>(4);

            Assert.Equal(0, conduit.Count);

            Assert.True(conduit.TryWrite(1));
            Assert.True(conduit.TryWrite(2));
            Assert.Equal(2, conduit.Count);

            Assert.True(conduit.TryRead(out _));
            Assert.Equal(1, conduit.Count);
        }

        [Fact]
        public void Complete_EmptyQueue_IsCompletedImmediately()
        {
            var conduit = new Conduit<int>(4);
            Assert.True(conduit.TryComplete());

            Assert.True(conduit.IsCompleted);
            Assert.False(conduit.TryRead(out _));
        }

        [Fact]
        public void Complete_WithBufferedData_CompletesAfterDrain()
        {
            var conduit = new Conduit<int>(4);
            Assert.True(conduit.TryWrite(1));
            Assert.True(conduit.TryWrite(2));

            // Closed, but not completed while data is still buffered.
            Assert.True(conduit.TryComplete());
            Assert.False(conduit.IsCompleted);

            var collected = ReadAll(conduit);

            Assert.Equal(new[] { 1, 2 }, collected);
            Assert.True(conduit.IsCompleted);
        }

        [Fact]
        public void Complete_WithBufferedData_IsCompletedFlipsWhenTailConsumed()
        {
            var conduit = new Conduit<int>(4);
            Assert.True(conduit.TryWrite(1));
            conduit.TryComplete();

            // Not completed while the tail is still buffered.
            Assert.False(conduit.IsCompleted);

            // Draining the last item latches completion immediately — no extra read attempt required.
            Assert.True(conduit.TryRead(out var value));
            Assert.Equal(1, value);
            Assert.True(conduit.IsCompleted);

            Assert.False(conduit.TryRead(out _));
            Assert.True(conduit.IsCompleted);
        }

        [Fact]
        public void Complete_Twice_IsIdempotent()
        {
            var conduit = new Conduit<int>(4);

            Assert.True(conduit.TryComplete());
            Assert.True(conduit.TryComplete());
        }

        [Fact]
        public void Fault_RethrownOnTryRead()
        {
            var conduit = new Conduit<int>(4);
            var ex = new InvalidOperationException("boom");

            Assert.True(conduit.TryComplete(ex));

            var thrown = Assert.Throws<InvalidOperationException>(() => conduit.TryRead(out _));
            Assert.Same(ex, thrown);
        }

        [Fact]
        public void Fault_WithBufferedData_ThrowsAfterDrain()
        {
            var conduit = new Conduit<int>(4);
            var ex = new InvalidOperationException("boom");

            Assert.True(conduit.TryWrite(1));
            Assert.True(conduit.TryComplete(ex));

            // Buffered data is still readable before the fault surfaces.
            Assert.True(conduit.TryRead(out var value));
            Assert.Equal(1, value);

            var thrown = Assert.Throws<InvalidOperationException>(() => conduit.TryRead(out _));
            Assert.Same(ex, thrown);
        }

        [Fact]
        public void WriteAfterComplete_Throws()
        {
            var conduit = new Conduit<int>(4);
            conduit.TryComplete();

            Assert.Throws<InvalidOperationException>(() => conduit.TryWrite(1));
        }

        [Fact]
        public void WriteAfterCompleteWithFault_ThrowsOriginalException()
        {
            var conduit = new Conduit<int>(4);
            var ex = new InvalidOperationException("boom");
            conduit.TryComplete(ex);

            var thrown = Assert.Throws<InvalidOperationException>(() => conduit.TryWrite(1));
            Assert.Same(ex, thrown);
        }

        [Fact]
        public void WriteAfterCompleteWithBufferedData_StillThrows()
        {
            // The closed gate must reject writes regardless of whether the buffer is empty:
            // a completed stream accepts no further writes even before its data is drained.
            var conduit = new Conduit<int>(4);
            Assert.True(conduit.TryWrite(1));
            conduit.TryComplete();

            Assert.Throws<InvalidOperationException>(() => conduit.TryWrite(2));
        }

        [Fact]
        public void OnReadReady_RaisedOnlyWhenReaderIsWaiting()
        {
            var readCount = 0;
            var conduit = new Conduit<int>(4);
            conduit.OnReadReady += () => readCount++;

            // A reader that never declared a wait (missed read or parked WaitToReadAsync) gets no
            // notification — waking is demand-driven.
            Assert.True(conduit.TryWrite(1));
            Assert.True(conduit.TryWrite(2));
            Assert.Equal(0, readCount);

            // Drain, then miss on the empty buffer → this arms the readiness.
            Assert.True(conduit.TryRead(out _));
            Assert.True(conduit.TryRead(out _));
            Assert.False(conduit.TryRead(out _));

            // The waiting reader is notified on the next write.
            Assert.True(conduit.TryWrite(3));
            Assert.Equal(1, readCount);

            // No new miss → no further notification.
            Assert.True(conduit.TryWrite(4));
            Assert.Equal(1, readCount);
        }

        [Fact]
        public void OnReadReady_FiresWhenTailConsumed_ThenWrite()
        {
            var readCount = 0;
            var conduit = new Conduit<int>(1);
            conduit.OnReadReady += () => readCount++;

            // The reader consumes the tail without a prior miss, then waits for the next item.
            Assert.True(conduit.TryWrite(1));
            Assert.True(conduit.TryRead(out var first));
            Assert.Equal(1, first);
            Assert.Equal(0, readCount);

            // The next write must wake the waiting reader — no throttle on capacity == 1.
            Assert.True(conduit.TryWrite(2));
            Assert.Equal(1, readCount);
        }

        [Fact]
        public void OnWriteReady_FiresWhenBufferFilled_ThenRead()
        {
            var writeCount = 0;
            var conduit = new Conduit<int>(1);
            conduit.OnWriteReady += () => writeCount++;

            // The writer fills the buffer without a prior reject, then waits for a free slot.
            Assert.True(conduit.TryWrite(1));
            Assert.Equal(0, writeCount);

            // The next read must wake the waiting writer — no throttle on capacity == 1.
            Assert.True(conduit.TryRead(out _));
            Assert.Equal(1, writeCount);
        }

        [Fact]
        public void NotifyReaderReady_RaisesOnReadReady()
        {
            var readReady = false;
            var conduit = new Conduit<int>(4);
            conduit.OnReadReady += () => readReady = true;

            conduit.NotifyReaderReady();
            Assert.True(readReady);
        }

        [Fact]
        public void NotifyReaderReady_AfterCompletion_IsNoOp()
        {
            var readReady = 0;
            var conduit = new Conduit<int>(4);

            conduit.TryComplete();
            conduit.OnReadReady += () => readReady++;

            conduit.NotifyReaderReady();

            Assert.Equal(0, readReady);
        }

        [Fact]
        public void OnWriteReady_RaisedOnlyWhenWriterIsWaiting()
        {
            var writeCount = 0;
            var conduit = new Conduit<int>(1);
            conduit.OnWriteReady += () => writeCount++;

            Assert.True(conduit.TryWrite(1));   // fills the buffer
            Assert.Equal(0, writeCount);

            // A rejected write arms the readiness: the next read notifies the waiting writer.
            Assert.False(conduit.TryWrite(2));
            Assert.True(conduit.TryRead(out _)); // frees the only slot → Writable
            Assert.Equal(1, writeCount);
        }

        [Fact]
        public void OnWriteReady_RaisedOnComplete()
        {
            var writeCount = 0;
            var conduit = new Conduit<int>(1);
            conduit.OnWriteReady += () => writeCount++;

            Assert.True(conduit.TryWrite(1));
            conduit.TryComplete();

            // Completion delivers terminal readiness to the writer side, mirroring OnReadReady —
            // a waiting writer observes the end of the stream and stops retrying.
            Assert.Equal(1, writeCount);
        }

        [Fact]
        public void OnWriteReady_NotRaisedWhenNotFull()
        {
            var writeCount = 0;
            var conduit = new Conduit<int>(4);
            conduit.OnWriteReady += () => writeCount++;

            Assert.True(conduit.TryWrite(1));   // buffer not full before write
            Assert.True(conduit.TryRead(out _)); // freeing a non-full slot is not "full → free"
            Assert.Equal(0, writeCount);
        }

        [Fact]
        public void OnReadReady_AfterComplete_NotifiesReader()
        {
            var readReady = false;
            var conduit = new Conduit<int>(4);
            conduit.OnReadReady += () => readReady = true;

            // Completing wakes the reader to re-check the queue.
            Assert.True(conduit.TryComplete());
            Assert.True(readReady);
        }
    }
}
