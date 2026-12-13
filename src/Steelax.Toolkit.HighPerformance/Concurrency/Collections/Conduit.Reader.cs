using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Steelax.Toolkit.HighPerformance.Concurrency.Primitives;

namespace Steelax.Toolkit.HighPerformance.Concurrency.Collections;

public partial class Conduit<T>
{
    /// <summary>
    /// Attempts to read a value without blocking (reader side only).
    /// </summary>
    /// <param name="value">The read value, if available.</param>
    /// <returns>
    /// <see langword="true"/> when a value was read; otherwise <see langword="false"/>. When
    /// <see langword="false"/>, check <see cref="IsCompleted"/> to distinguish an ended stream from a
    /// temporarily empty buffer. If the stream was closed with an exception, it is rethrown instead of
    /// returning.
    /// </returns>
    /// <remarks>
    /// Only the reader thread may call this method. Consuming frees a slot and raises
    /// <see cref="OnWriteReady"/> only when the writer declared it is waiting (a rejected write or a
    /// parked <see cref="WaitToWriteAsync"/>). On an empty buffer of a closed stream the terminal state
    /// is latched so <see cref="IsCompleted"/> becomes observable.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryRead([MaybeNullWhen(false)] out T value)
    {
        // The cached writer position never runs ahead of the real one (only this thread refreshes it
        // from volatile reads, and WriterSeq only grows), so a cached count above zero proves there is
        // data without touching the writer's cache line. Only at the empty boundary is the foreign
        // position re-read for an exact decision.
        var count = _unsafeWriterSeq - ReaderSeq;

        if (count <= 0)
        {
            _unsafeWriterSeq = Volatile.Read(ref WriterSeq);
            count = _unsafeWriterSeq - ReaderSeq;
        }

        if (CompleteOrThrowClosedException(count == 0))
        {
            value = default!;
            Volatile.Write(ref ReaderMiss, ReaderMiss + 1);
            return false;
        }

        var index = ReaderSeq & _mask;

        value = _buffer[index];
        
        if (IsReferenceOrContainsReferences)
            _buffer[index] = default!;
        
        Volatile.Write(ref ReaderSeq, unchecked(ReaderSeq + 1));

        // Wake the writer only if it may be waiting (it declared a miss or a wait since our last read).
        var writerMiss = Volatile.Read(ref WriterMiss);
        if (writerMiss != _lastWriterMiss)
        {
            _lastWriterMiss = writerMiss;
            WakeUpWriter();
        }

        return true;
    }
    
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool CompleteOrThrowClosedException(bool maybeCompleted)
    {
        var completed = Volatile.Read(ref _completed);

        if (!completed && Volatile.Read(ref _closed) && maybeCompleted)
        {
            Volatile.Write(ref _completed, true);
            completed = true;
        }

        if (completed)
        {
            _readerSignal?.Complete();
            
            if (Volatile.Read(ref _error) is { } error)
                error.Throw();

            return true;
        }

        return maybeCompleted;
    }
    
    /// <summary>
    /// Waits until a value is available or the stream ends, without blocking the calling thread
    /// (reader side only).
    /// </summary>
    /// <returns>
    /// A <see cref="ValueTask{TResult}"/> that completes with <see langword="true"/> when the queue is
    /// readable, or <see langword="false"/> when the stream has ended.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Only the reader thread may call this method. The loop re-checks the queue after clearing a stale
    /// signal (<see cref="CompleteSignal.TryReset"/>), so a signal raised between a failed check and a
    /// reset is never lost.
    /// </para>
    /// <para>
    /// The bare conduit (no <see cref="ConduitBehavior.AwaitableReader"/>) reports liveness instead of
    /// blocking: it resolves with <see langword="true"/> while the stream is alive. With the awaitable
    /// behavior, an actual read-readiness signal is awaited.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<bool> WaitToReadAsync()
    {
        if (_readerSignal is null)
            return ValueTask.FromResult(!Volatile.Read(ref _completed));
        
        // The stream is over — no need to wait.
        if (IsCompleted)
            return ValueTask.FromResult(false);

        // Declare intent to park before re-checking: a write landing after this point must wake us.
        Volatile.Write(ref ReaderMiss, ReaderMiss + 1);

        // Data already published — no need to wait.
        if (Volatile.Read(ref WriterSeq) != ReaderSeq)
            return ValueTask.FromResult(true);

        // No signal raised: register a wait. The signal resolves to true (data arrived) or false
        // (stream completed); a concurrently raised signal completes WaitAsync synchronously and the
        // loop re-checks the queue.
        return _readerSignal.WaitAsync();
    }
}