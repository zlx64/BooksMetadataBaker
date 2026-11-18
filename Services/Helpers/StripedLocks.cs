namespace BooksMetadataBaker.Services.Helpers;

/// <summary>
/// A fixed-size pool of semaphores selected by a hash of the key ("striped
/// locks"). Replaces per-path lock dictionaries, which grow without bound in
/// a long-running process (one semaphore per unique path ever seen). Two
/// distinct keys may share a stripe — that only over-serializes briefly and
/// can never under-lock.
/// </summary>
internal sealed class StripedLock(int stripes = 256)
{
    private readonly SemaphoreSlim[] locks =
        [.. Enumerable.Range(0, stripes).Select(_ => new SemaphoreSlim(1, 1))];

    public SemaphoreSlim For(string key) =>
        locks[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(key) % locks.Length];
}
