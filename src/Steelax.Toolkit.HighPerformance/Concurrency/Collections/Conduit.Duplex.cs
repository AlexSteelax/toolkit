namespace Steelax.Toolkit.HighPerformance.Concurrency.Collections;

public partial class Conduit<T>
{
    /// <summary>
    /// Gets the number of items currently buffered.
    /// </summary>
    /// <remarks>
    /// A best-effort snapshot of the delta between the published (<c>WriterSeq</c>) and consumed
    /// (<c>ReaderSeq</c>) sequences. It never underflows, is safe to read from either side, and costs no
    /// writes on the hot path — both counters already exist.
    /// </remarks>
    [PublicAPI]
    public int Count => (int)(Volatile.Read(ref WriterSeq) - Volatile.Read(ref ReaderSeq));
    
    /// <summary>
    /// Gets a value indicating whether the stream has ended: <see cref="TryComplete"/> was called and
    /// the buffer is empty (immediately, or after the reader drained the remaining items).
    /// </summary>
    /// <remarks>
    /// Safe to read from either side. The reader can use it to distinguish an ended stream from a
    /// temporarily empty buffer after <see cref="TryRead"/> returns <see langword="false"/>.
    /// </remarks>
    [PublicAPI]
    public bool IsCompleted => Volatile.Read(ref _completed);
}
