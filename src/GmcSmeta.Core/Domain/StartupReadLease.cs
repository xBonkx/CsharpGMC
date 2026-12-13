namespace GmcSmeta.Core.Domain;

/// <summary>One owner for a read started before its consumer is ready.
/// Claim transfers the task/result; abandonment releases only an unclaimed successful result.</summary>
public sealed class StartupReadLease<T>
{
    private readonly Task<T> _read;
    private int _disposition; // 0 pending, 1 claimed, 2 abandoned
    public Task Completion { get; }

    public StartupReadLease(Task<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        _read = read;
        Completion = ObserveAsync(read);
    }

    public Task<T> Claim()
    {
        if (Interlocked.CompareExchange(ref _disposition, 1, 0) != 0)
            throw new InvalidOperationException("Startup read already claimed or abandoned.");
        return _read;
    }

    public async Task AbandonAsync(Action<T> release)
    {
        ArgumentNullException.ThrowIfNull(release);
        if (Interlocked.CompareExchange(ref _disposition, 2, 0) != 0) return;
        T value;
        try { value = await _read.ConfigureAwait(false); }
        catch (Exception) { return; } // Failed reads retain their existing resource cleanup.
        release(value); // Cleanup failures remain observable by the abandoning owner.
    }

    private static async Task ObserveAsync(Task<T> read)
    {
        try { await read.ConfigureAwait(false); }
        catch (Exception) { /* Observed here; Claim still receives the original exception. */ }
    }
}
