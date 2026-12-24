using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Steelax.Toolkit.HighPerformance.Concurrency.Primitives;

namespace Steelax.Toolkit.HighPerformance.Concurrency.Collections;

public partial class Conduit<T>
{
    /// <summary>
    /// Attempts to enqueue an item (writer side only).
    /// </summary>
    /// <param name="item">The item to enqueue.</param>
    /// <returns>
    /// <see langword="true"/> if the item was enqueued; <see langword="false"/> when the buffer is full.
    /// </returns>
    /// <remarks>
    /// Only the writer thread may call this method. A rejected write (full buffer) is not an error: the
    /// caller may observe the freed capacity via a readiness mechanism and retry. Writing to a closed
    /// stream is an error and throws. Waking is demand-driven: <see cref="OnReadReady"/> fires only when
    /// the reader declared it is waiting (a missed read or a parked <see cref="WaitToReadAsync"/>), and
    /// a rejected write arms the write-readiness so the reader wakes the writer when a slot is freed.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the stream has already been closed by <see cref="TryComplete"/>.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryWrite(T item)
    {
        if (_closed)
            ThrowClosedException();

        // The cached reader position never runs ahead of the real one (only this thread refreshes it
        // from volatile reads, and ReaderSeq only grows), so a cached count below Capacity proves there
        // is room without touching the reader's cache line. Only at the full boundary is the foreign
        // position re-read for an exact decision.
        var count = WriterSeq - _unsafeReaderSeq;

        if (count >= Capacity)
        {
            _unsafeReaderSeq = Volatile.Read(ref ReaderSeq);
            count = WriterSeq - _unsafeReaderSeq;

            if (count >= Capacity)
            {
                Volatile.Write(ref WriterMiss, WriterMiss + 1);
                return false;
            }
        }

        // Write the item into the ring slot and publish it (release) before signalling: the release
        // write guarantees that a reader, seeing the new WriterSeq via Volatile.Read, also sees the item.
        var index = WriterSeq & _mask;
        _buffer[index] = item;
        Volatile.Write(ref WriterSeq, unchecked(WriterSeq + 1));

        // Wake the reader only if it may be parked (it declared a miss or a wait since our last write).
        var readerMiss = Volatile.Read(ref ReaderMiss);
        if (readerMiss != _lastReaderMiss)
        {
            _lastReaderMiss = readerMiss;
            WakeUpReader();
        }

        // Filling the buffer arms the writer's readiness so the reader wakes us when a slot is freed
        // — a writer that filled the tail without a prior reject has not declared a miss. The cached
        // count is never ahead of reality, so count == Capacity - 1 always fires when the buffer was
        // filled (and may fire spuriously otherwise — harmless, the reader collapses it).
        if (count == Capacity - 1)
            Volatile.Write(ref WriterMiss, WriterMiss + 1);

        return true;
    }
    
    /// <summary>
    /// Marks the stream as closed (writer side only): no further writes are accepted and pending or
    /// subsequent reads observe the end of the stream (or the supplied <paramref name="ex"/>).
    /// </summary>
    /// <param name="ex">The exception to surface to the reader, if the stream is faulted.</param>
    /// <returns>
    /// <see langword="true"/> when the stream can be completed: it completes now, is guaranteed to
    /// complete, or is already completed. Completion cannot be declined, so <see langword="false"/> is
    /// never returned. The method is idempotent and safe to call from multiple threads.
    /// </returns>
    /// <remarks>
    /// Only the writer thread may call this method. If the buffer is empty the terminal state is latched
    /// immediately; otherwise the reader first drains the buffered items and the terminal state is latched
    /// by <see cref="TryRead"/>. Either way <see cref="OnReadReady"/> is raised so
    /// the reader re-checks the queue, and <see cref="OnWriteReady"/> is raised so a waiting writer
    /// observes the end of the stream.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryComplete(Exception? ex = null)
    {
        if (Volatile.Read(ref _closed))
            return true;

        if (ex is not null)
            Volatile.Write(ref _error, ExceptionDispatchInfo.Capture(ex));

        Volatile.Write(ref _closed, true);

        if (WriterSeq - Volatile.Read(ref ReaderSeq) == 0)
        {
            Volatile.Write(ref _completed, true);
            _readerSignal?.Complete();
        }

        _writerSignal?.Complete();
        WakeUpReader();
        WakeUpWriter();

        return true;
    }
    
    /// <summary>
    /// Waits until capacity is available, without blocking the calling thread (writer side only).
    /// </summary>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> that completes with <see langword="true"/> when the queue has
    /// free capacity, or <see langword="false"/> when the stream has ended.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Only the writer thread may call this method. The loop re-checks the queue after clearing a stale
    /// signal (<see cref="CompleteSignal.TryReset"/>), so a signal raised between a failed check and a
    /// reset is never lost.
    /// </para>
    /// <para>
    /// The bare conduit (no <see cref="ConduitBehavior.AwaitableWriter"/>) reports liveness instead of
    /// blocking: it resolves with <see langword="true"/> while the stream is alive. With the awaitable
    /// behavior, an actual write-readiness signal is awaited.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<bool> WaitToWriteAsync()
    {
        if (_writerSignal is null)
            return ValueTask.FromResult(!Volatile.Read(ref _completed));
        
        // The stream is over — no need to wait.
        if (IsCompleted)
            return ValueTask.FromResult(false);

        // Declare intent to park before re-checking: a read landing after this point must wake us.
        Volatile.Write(ref WriterMiss, WriterMiss + 1);

        // Room is already available — no need to wait.
        if (WriterSeq - Volatile.Read(ref ReaderSeq) < Capacity)
            return ValueTask.FromResult(true);

        // No signal raised: register a wait. The signal resolves to true (capacity freed) or false
        // (stream completed); a concurrently raised signal completes WaitAsync synchronously and the
        // loop re-checks the queue.
        return _writerSignal.WaitAsync();
    }
    
    /// <summary>
    /// Manually raises the reader's readiness signal — <see cref="OnReadReady"/> and the awaitable
    /// signal backing <see cref="WaitToReadAsync"/> — waking a parked reader so it re-checks the queue.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Intended for external drivers: for example a timer thread flushing a partially filled batch, or
    /// any party that must prompt the reader without enqueuing an item. Waking with no data is
    /// harmless — the reader re-checks the queue and parks again. Safe to call from any thread.
    /// </para>
    /// <para>
    /// A no-op once the stream is terminally completed (<see cref="IsCompleted"/>): a completed stream
    /// no longer needs waking. Does not affect the writer side.
    /// </para>
    /// </remarks>
    [PublicAPI]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void NotifyReaderReady()
    {
        if (Volatile.Read(ref _completed))
            return;
        
        WakeUpReader();
    }
    
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowClosedException()
    {
        if (Volatile.Read(ref _error) is { } error)
            error.Throw();

        throw new InvalidOperationException("Queue closed");
    }
}