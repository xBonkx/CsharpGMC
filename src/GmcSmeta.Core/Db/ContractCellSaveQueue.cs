using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// A user edit remains unconfirmed until its SQL writer returns success.
/// FIFO, one consumer. A proven isolated cell conflict may drain contiguous
/// independent direct edits already queued; all other failures stop the burst.
/// It NEVER retries an edit automatically.
/// The queue is an ordering layer, NOT an atomic multi-cell SQL transaction.
/// </summary>
public sealed class ContractCellSaveQueue
{
    public readonly record struct Edit(long PositionId, string Field, string Input)
    {
        public bool AfterIsolatedConflict { get; internal init; }
        // A candidate only; the SQL writer must establish independence under
        // its lock, especially for quantity and selling/work prices.
        internal bool IsIndependentDirect => CellWriteBaseline.SupportsQueueContinuation(Field);
    }

    public readonly record struct Receipt(bool Saved, string Revision, string? Error, bool UnknownCommit = false)
    {
        public bool IsolatedConflict { get; init; }
        // Candidate protocol keeps identity and recovery input, even for an unsent operation.
        internal SqlWriteIntent? ScopedIntent { get; init; }
        internal SqlWriteExecutionResult? ScopedResult { get; init; }
        public static Receipt Success(string revision) => new(true, revision, null);
        public static Receipt Reject(string error, string revision = "", bool unknownCommit = false) =>
            new(false, revision, error, unknownCommit);
    }

    private sealed record Entry(Edit? Edit, TaskCompletionSource<Receipt> Completion,
        OrderedWriteGate.Ticket? Reservation, SqlWritePreparedCommand? Command = null)
    {
        internal int PayloadBytes => Command?.Intent.EncodedPayloadBytes ?? 0;
    }

    private readonly object _sync = new();
    private readonly Queue<Entry> _items = new();
    private readonly Func<Edit, OrderedWriteGate.Ticket?, Task<Receipt>>? _write;
    private readonly SqlWriteQueueMode? _scoped;
    private int _pendingPayloadBytes;
    private readonly TimeSpan _debounce;
    private TaskCompletionSource<bool>? _idle;
    private bool _running;
    private bool _blocked;
    private int _outstanding;
    private Receipt? _firstFailure;

    public ContractCellSaveQueue(Func<Edit, Task<Receipt>> write, TimeSpan? debounce = null)
        : this((edit, _) => write(edit), debounce)
    {
        ArgumentNullException.ThrowIfNull(write);
    }

    public ContractCellSaveQueue(Func<Edit, OrderedWriteGate.Ticket?, Task<Receipt>> write,
        TimeSpan? debounce = null)
    {
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _debounce = debounce ?? TimeSpan.Zero;
        if (_debounce < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(debounce));
    }

    // Candidate constructor: exactly the same queue, drain and idle lifecycle.
    // Mixing old and new protocol writers within one queue is forbidden.
    internal ContractCellSaveQueue(SqlWriteQueueMode scoped)
    {
        _scoped = scoped ?? throw new ArgumentNullException(nameof(scoped));
        _debounce = TimeSpan.Zero;
    }

    public int PendingCount { get { lock (_sync) return _outstanding; } }
    public bool Blocked { get { lock (_sync) return _blocked; } }
    public string? LastError { get { lock (_sync) return _firstFailure?.Error; } }
    // Preserve the first failure, except a later hard stop takes precedence
    // over an isolated conflict (especially an unknown COMMIT).
    public Receipt? FirstFailure { get { lock (_sync) return _firstFailure; } }

    public Task<Receipt> Enqueue(Edit edit, OrderedWriteGate.Ticket? reservation = null)
    {
        if (_scoped is not null)
        {
            reservation?.Dispose();
            throw new InvalidOperationException("Legacy edits are not admitted to a scoped queue.");
        }
        return EnqueueCore(edit with { AfterIsolatedConflict = false }, reservation, null);
    }

    internal Task<Receipt> EnqueueScoped(SqlWritePreparedCommand command, OrderedWriteGate.Ticket reservation)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reservation);
        if (_scoped is null)
        {
            reservation.Dispose();
            throw new InvalidOperationException("Scoped edits are not admitted to a legacy queue.");
        }
        return EnqueueCore(null, reservation, command);
    }

    private Task<Receipt> EnqueueCore(Edit? edit, OrderedWriteGate.Ticket? reservation, SqlWritePreparedCommand? command)
    {
        lock (_sync)
        {
            if (_blocked || command is not null && !_scoped!.Owns(command.Intent))
            {
                reservation?.Dispose();
                return Task.FromResult(Receipt.Reject(
                    _blocked ? "Правка не отправлена: предыдущая операция не подтверждена SQL Server."
                        : "Правка не отправлена: изменился контекст SQL.",
                    _firstFailure?.Revision ?? "") with { ScopedIntent = command?.Intent });
            }
            var bytes = command?.Intent.EncodedPayloadBytes ?? 0;
            if (command is not null && (_outstanding >= SqlWriteQueueMode.MaxPendingCommands ||
                bytes > SqlWriteBinaryCodec.MaxPayloadBytes - _pendingPayloadBytes))
            {
                // A refused action is a FIFO gap: do not admit later input ahead
                // of it just because the outstanding byte/count budget drops.
                // Already accepted entries still drain normally.
                _blocked = true;
                var refused = Receipt.Reject("Правка не отправлена: достигнут предел очереди SQL.") with
                    { ScopedIntent = command.Intent };
                _firstFailure ??= refused;
                reservation?.Dispose();
                return Task.FromResult(refused);
            }
            var completion = new TaskCompletionSource<Receipt>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _items.Enqueue(new Entry(edit, completion, reservation, command));
            _outstanding++;
            _pendingPayloadBytes += bytes;
            _idle ??= new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_running)
            {
                _running = true;
                _ = Task.Run(DrainAsync);
            }
            return completion.Task;
        }
    }

    /// <summary>Wait for writes already queued; does not cancel a possible SQL COMMIT.</summary>
    public Task WhenIdleAsync()
    {
        lock (_sync)
            return _outstanding == 0 ? Task.CompletedTask : _idle!.Task;
    }

    /// <summary>
    /// Call ONLY after an authoritative SQL reload has replaced optimistic
    /// rows. Discarded edits are never replayed by this method.
    /// </summary>
    public void ResumeAfterReadback()
    {
        lock (_sync)
        {
            if (_outstanding != 0 || _running)
                throw new InvalidOperationException("Нельзя возобновлять очередь до завершения записи.");
            if (_scoped is not null && _firstFailure is { UnknownCommit: true })
                throw new InvalidOperationException("Scoped unknown COMMIT requires exact journal reconciliation and a new queue context.");
            _blocked = false;
            _firstFailure = null;
        }
    }

    private async Task DrainAsync()
    {
        // Default: start immediately on the background consumer. A caller
        // may explicitly request a delay (e.g. deterministic test fixtures).
        // Each cell is still a separate transaction, not a SQL batch.
        if (_debounce > TimeSpan.Zero)
            await Task.Delay(_debounce).ConfigureAwait(false);
        var scopedBurst = _scoped?.CreateBurst();
        var conflictedRows = new HashSet<long>();
        OrderedWriteGate.Ticket? previous = null;
        while (true)
        {
            Entry entry;
            lock (_sync)
            {
                if (_items.Count == 0)
                {
                    _running = false;
                    SignalIdleIfNeeded();
                    return;
                }
                entry = _items.Dequeue();
            }

            Receipt receipt;
            try
            {
                if (entry.Command is { } command)
                {
                    receipt = await _scoped!.DispatchAsync(scopedBurst!, command, entry.Reservation!).ConfigureAwait(false);
                }
                else
                {
                    var edit = entry.Edit!.Value;
                    var isolating = conflictedRows.Count != 0;
                    // Do not cross a reserved non-cell operation, even if it later
                    // gets rejected. The original FIFO proof would be lost.
                    var contiguous = previous is null ? entry.Reservation is null :
                        entry.Reservation?.ImmediatelyFollows(previous) == true;
                    if (isolating && (!contiguous || !edit.IsIndependentDirect))
                        receipt = Receipt.Reject("Правка не отправлена: после конфликта требуется сверка зависимых операций.");
                    else if (isolating && conflictedRows.Contains(edit.PositionId))
                        receipt = Receipt.Reject("Правка не отправлена: эта строка уже имеет конфликт.") with
                            { IsolatedConflict = true };
                    else
                        receipt = await _write!(edit with { AfterIsolatedConflict = isolating },
                            entry.Reservation).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                // A network fault can occur after the server committed.
                // Conservatively require readback and never blind-retry.
                receipt = Receipt.Reject(ex.Message, unknownCommit: true) with { ScopedIntent = entry.Command?.Intent };
            }
            previous = entry.Reservation;

            lock (_sync)
            {
                // Only a positively classified direct conflict can continue.
                // Unknown COMMIT always wins, even if a writer mislabels it.
                var isolated = !receipt.Saved && !receipt.UnknownCommit &&
                    receipt.IsolatedConflict && (entry.Command is not null
                        ? scopedBurst!.CanDrainAfterConflict
                        : entry.Edit!.Value.IsIndependentDirect);
                if (!receipt.Saved)
                {
                    _blocked = true; // reject new submissions until full readback
                    if (isolated && entry.Edit is { } legacy) conflictedRows.Add(legacy.PositionId);
                    if (_firstFailure is null ||
                        (receipt.UnknownCommit && !_firstFailure.Value.UnknownCommit) ||
                        (_firstFailure.Value.IsolatedConflict && !isolated))
                        _firstFailure = receipt with
                        {
                            Error = receipt.Error ?? "SQL Server отклонил запись."
                        };
                }
                // Close admissions before releasing the next reservation or waking UI.
                // This also prevents a new submission in the failure/disposal gap.
                entry.Reservation?.Dispose();
                entry.Completion.TrySetResult(receipt);
                _outstanding--;
                _pendingPayloadBytes -= entry.PayloadBytes;
                if (!receipt.Saved && !isolated)
                {
                    while (_items.TryDequeue(out var skipped))
                    {
                        _outstanding--;
                        _pendingPayloadBytes -= skipped.PayloadBytes;
                        skipped.Reservation?.Dispose();
                        skipped.Completion.TrySetResult(Receipt.Reject(
                            "Правка не отправлена: предыдущая операция не подтверждена SQL Server.",
                            receipt.Revision) with { ScopedIntent = skipped.Command?.Intent }); // never reached SQL
                    }
                    _running = false;
                }
                // The idle notification and worker lifecycle must change in
                // the same critical section. A readback or a new burst must
                // not observe zero outstanding edits while _running is true.
                if (_outstanding == 0)
                {
                    _running = false;
                    SignalIdleIfNeeded();
                    return;
                }
            }
        }
    }

    private void SignalIdleIfNeeded()
    {
        // Must be invoked under _sync.
        if (_outstanding != 0) return;
        _idle?.TrySetResult(true);
        _idle = null;
    }
}

/// <summary>
/// One in-process writer for the same SQL Server/database/contract, including
/// other EstimateView instances. Other clients are guarded by SQL meta.rev.
/// </summary>
public static class ContractSqlWriteLock
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks =
        new(StringComparer.OrdinalIgnoreCase);

    public static SemaphoreSlim For(string connectionString, long contractId)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.InitialCatalog))
            throw new InvalidOperationException("Не указана база SQL Server.");
        var key = $"{builder.DataSource.Trim()}|{builder.InitialCatalog.Trim()}|{contractId}";
        return Locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
    }
}
