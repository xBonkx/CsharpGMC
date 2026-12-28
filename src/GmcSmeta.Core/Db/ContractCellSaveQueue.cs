using System.Collections.Concurrent;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// A user edit remains unconfirmed until its SQL writer returns success.
/// FIFO, one consumer. A proven isolated cell conflict may drain contiguous
/// independent direct edits already queued; all other failures stop the burst.
/// Scoped dispatch may re-execute a proved rolled-back deadlock once;
/// the queue never re-enqueues a failed edit or an uncertain COMMIT.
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
        // Never turn a contradictory ACK or a different immutable input into
        // a definitive failure. Only the exact queue refusal can skip SQL
        // reconciliation without a terminal execution result.
        internal bool RequiresScopedReconciliation(Guid ownerSession, SqlWriteIntent intent) =>
            ownerSession == Guid.Empty || ownerSession != intent.ClientSessionId ||
            !ReferenceEquals(ScopedIntent, intent) || UnknownCommit ||
            (Saved ? Error is not null || IsolatedConflict || !SqlWriteReceipt.IsConfirmed(ownerSession, intent, ScopedResult) :
                ScopedResult is not null &&
                !SqlWriteReceipt.IsConfirmedNonApplication(ownerSession, intent, ScopedResult, journalOnly: false));
        public static Receipt Success(string revision) => new(true, revision, null);
        public static Receipt Reject(string error, string revision = "", bool unknownCommit = false) =>
            new(false, revision, error, unknownCommit);
    }

    private sealed record Entry(Edit? Edit, TaskCompletionSource<Receipt> Completion,
        OrderedWriteGate.Ticket? Reservation, SqlWritePreparedCommand? Command = null, Func<bool>? VerifiedPredecessor = null,
        long LiveSequence = 0)
    {
        internal int PayloadBytes => Command?.Intent.EncodedPayloadBytes ?? 0;
    }

    private readonly object _sync = new();
    private readonly Queue<Entry> _items = new();
    private readonly Func<Edit, OrderedWriteGate.Ticket?, Task<Receipt>>? _write;
    private readonly SqlWriteQueueMode? _scoped;
    private int _pendingPayloadBytes;
    private object? _reservationGateIdentity;
    private long _lastReservationSequence;
    private readonly TimeSpan _debounce;
    private TaskCompletionSource<bool>? _idle;
    private bool _running;
    private bool _blocked;
    private bool _sealed;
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
    public bool Blocked { get { lock (_sync) return _blocked || _sealed; } }
    public string? LastError { get { lock (_sync) return _firstFailure?.Error; } }
    // Preserve the first failure, except a later hard stop takes precedence
    // over an isolated conflict (especially an unknown COMMIT).
    public Receipt? FirstFailure { get { lock (_sync) return _firstFailure; } }

    public Task<Receipt> Enqueue(Edit edit, OrderedWriteGate.Ticket? reservation = null)
    {
        if (_scoped is not null)
        {
            DiscardUnusedReservation(reservation);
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
            DiscardUnusedReservation(reservation);
            throw new InvalidOperationException("Scoped edits are not admitted to a legacy queue.");
        }
        // A repeated article also depends on the direct receipts of its
        // intervening fields, even when their native SQL scopes are disjoint.
        // Refuse the dependent entry (and its remaining tail) before dispatch,
        // using the same non-waiting FIFO predecessor gate as numeric pairs.
        // The adapter keeps its transaction-local native journal validation.
        return EnqueueCore(null, reservation, command,
            command.Adapter is SqlTotalsArticleCommand { RequiresParentSeriesProof: true } article
                ? () => article.DirectArticleAcknowledgement() is not null : null);
    }

    // Unlike ordinary independent edits, this displayed successor must stop even on
    // an isolated predecessor rollback. Check the original ticket, not a later journal result.
    internal Task<Receipt> EnqueueMaterialNoteAfterSupplier(SqlWritePreparedCommand note, OrderedWriteGate.Ticket reservation,
        SqlWritePreparedCommand prior, Task<Receipt> predecessor) =>
        EnqueueMaterialInputAfterSupplier(note,reservation,prior,predecessor,null);

    internal Task<Receipt> EnqueueMaterialInputAfterSupplier(SqlWritePreparedCommand next, OrderedWriteGate.Ticket reservation,
        SqlWritePreparedCommand prior, Task<Receipt> predecessor, SqlEstimateIdentityOriginal? identityOrigin)
    {
        if (_scoped is null || !_scoped.Owns(prior.Intent) || !_scoped.Owns(next.Intent) ||
            prior.Adapter is not SqlProcurementFieldCommand {IsOwnedSummarySupplier:true} supplier ||
            !ReferenceEquals(prior.Intent,supplier.Intent) || next.FixtureNonce!=prior.FixtureNonce ||
            next.Intent.OperationId==prior.Intent.OperationId || next.Intent.Changes is not [{Target:{Entity:SqlWriteEntity.Position} target}] ||
            prior.Intent.Changes is not [{Target:{Entity:SqlWriteEntity.Procurement,Field:"source"} companion},
                {Target:{Entity:SqlWriteEntity.Procurement,Field:"supplier_id"} value,Expected.Value:long oldId,Desired.Value:long newId}] ||
            companion.Id!=value.Id || oldId<=0 || newId<=0 || oldId==newId || supplier.PositionIds.Contains(target.Id) ||
            !(identityOrigin is null
                ? target.Field=="cost_note" && next.Adapter is SqlSchema32NoteCommand {IsSingleMaterialNote:true} note && ReferenceEquals(next.Intent,note.Intent)
                : next.Adapter is SqlEstimateIdentityCommand {IsCostTabRootText:true} identity &&
                  (target.Field=="unit" || target.Field=="name" && identity.RetainedCatalogId is >0) &&
                  identityOrigin.Owner.ContractId==supplier.ContractId &&
                  SqlEstimateIdentityCommand.IndependentRootInput.Capture(identityOrigin,next,target.Id) is {IsIdentity:true} &&
                  IndependentExceptMembership(identityOrigin.Owner.ContractId)))
        {
            DiscardUnusedReservation(reservation);
            throw new InvalidOperationException("Требуется смена поставщика другой позиции.");
        }
        return EnqueueCore(null,reservation,next,()=>predecessor.IsCompletedSuccessfully &&
            predecessor.Result is {Saved:true} ack && !ack.RequiresScopedReconciliation(prior.Intent.ClientSessionId,prior.Intent));

        // Only this contract membership fence is deliberately shared by two serialized
        // writers. Both physical SQL commands retain their full exclusive membership.
        bool IndependentExceptMembership(long contract)
        {
            var key=new SqlWriteScopeKey(SqlWriteEntity.Contract,contract,SqlWriteScopeRole.Membership);
            return prior.DomainScope.TryGetMode(key,out var a) && a==SqlWriteLockMode.Exclusive &&
                next.DomainScope.TryGetMode(key,out var b) && b==SqlWriteLockMode.Exclusive &&
                next.DomainScope.Requests.All(r=>r.Key==key || !prior.DomainScope.TryGetMode(r.Key,out var mode) ||
                    r.Mode==SqlWriteLockMode.Shared && mode==SqlWriteLockMode.Shared);
        }
    }

    internal Task<Receipt> EnqueueAfterOwnEstimateNumber(SqlWritePreparedCommand command, OrderedWriteGate.Ticket reservation,
        SqlPurchasePriceKeyCommand prior, Task<Receipt> predecessor, SqlScopedNumericCell? otherFieldOriginal = null)
    {
        if (_scoped is null || command.Adapter is not SqlPurchasePriceKeyCommand next)
        {
            DiscardUnusedReservation(reservation);
            throw new InvalidOperationException("Scoped numeric command required.");
        }
        // Never block the sole consumer waiting for a future ticket. In a genuine FIFO
        // the earlier completion has already been published, even if WPF hasn't seen it.
        return EnqueueCore(null, reservation, command, () => predecessor.IsCompletedSuccessfully &&
            next.FollowsConfirmedEstimateNumber(prior, predecessor.Result, otherFieldOriginal));
    }

    internal Task<Receipt> EnqueueAfterOwnCostGroup(SqlWritePreparedCommand command,OrderedWriteGate.Ticket reservation,
        (SqlPurchasePriceKeyCommand Prior,Task<Receipt> Completion)[] dependencies)
    {
        if(_scoped is null || command.Adapter is not SqlPurchasePriceKeyCommand next ||
            !ReferenceEquals(command.Intent,next.Intent) || !_scoped.Owns(next.Intent) || dependencies.Length is <1 or >2 ||
            dependencies.Select(d=>d.Prior.Field).Distinct().Count()!=dependencies.Length ||
            dependencies.Any(d=>!_scoped.Owns(d.Prior.Intent)))
        {
            DiscardUnusedReservation(reservation);
            throw new InvalidOperationException("Exact owned material group predecessors required.");
        }
        // Existing FIFO consumer tests actual earlier completions; it never
        // blocks waiting on another ticket or replays an unknown COMMIT.
        var predecessors=dependencies.ToArray();
        return EnqueueCore(null,reservation,command,()=>predecessors.All(d=>d.Completion.IsCompletedSuccessfully &&
            next.FollowsConfirmedOwnedSummaryGroup(d.Prior,d.Completion.Result)));
    }

    // A wrong-protocol caller may discard only an unused ticket it successfully
    // transfers to itself. In particular it must not release another queue's
    // accepted prefix or a direct writer's already claimed reservation.
    private static void DiscardUnusedReservation(OrderedWriteGate.Ticket? reservation)
    {
        reservation?.DiscardIfUnused();
    }

    // Candidate UI-owner bridge: use the EXISTING FIFO and document gate.
    // The returned handle is retained by the owner alongside the raw editor input.
    // No continuation on a worker thread may release its publication protection.
    internal ProtectedPositionSubmission EnqueueProtectedPosition(SqlWritePreparedCommand command,
        OrderedWriteGate gate, SqlNoteFeedPublicationGate publication)
        => EnqueueProtected(command, gate, publication, plainPositionOnly: true);

    internal ProtectedPositionSubmission EnqueueProtected(SqlWritePreparedCommand command,
        OrderedWriteGate gate, SqlNoteFeedPublicationGate publication)
        => EnqueueProtected(command, gate, publication, plainPositionOnly: false);

    private ProtectedPositionSubmission EnqueueProtected(SqlWritePreparedCommand command,
        OrderedWriteGate gate, SqlNoteFeedPublicationGate publication, bool plainPositionOnly)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentNullException.ThrowIfNull(publication);
        if (_scoped is null || !_scoped.Owns(command.Intent))
            throw new InvalidOperationException("Input must belong to this scoped queue context.");
        // Restrict the generalized bridge to reviewed narrow domain adapters.
        // The compatibility position-only entry retains its original contract.
        if (!plainPositionOnly && command.Adapter is not (SqlNoteWriteAdapter or SqlNoteWriteBatchAdapter or
            SqlNoteWriteHistoryCommand or SqlSchema32NoteCommand or SqlPurchasePriceKeyCommand or
            SqlPurchasePriceWriteCommand or SqlProcurementFieldCommand or SqlTotalsArticleCommand or SqlMixedCellWriteCommand))
            throw new InvalidOperationException("This domain has no protected projection admission.");
        var protection = plainPositionOnly ? publication.AcquirePositionIntentPending(command.Intent) :
            publication.AcquireIntentPending(command.Intent);
        OrderedWriteGate.Ticket? reservation = null;
        try
        {
            reservation = gate.Reserve();
            var completion = EnqueueScoped(command, reservation);
            return new ProtectedPositionSubmission(command.Intent, completion, protection);
        }
        catch (Exception error)
        {
            reservation?.DiscardIfUnused();
            // The caller must receive the recovery handle even if submission
            // threw after transfer. Retain its exact input and protection
            // until the accepted prefix drains and the journal settles it.
            if (reservation?.HasQueueAdmission == true)
                return new ProtectedPositionSubmission(command.Intent,
                    Task.FromResult(Receipt.Reject(error.Message, unknownCommit: true)
                        with { ScopedIntent = command.Intent }), protection);
            protection.Dispose();
            throw;
        }
    }

    internal sealed class ProtectedPositionSubmission
    {
        private readonly IDisposable protection;
        internal SqlWriteIntent Intent { get; }
        internal Task<Receipt> Completion { get; }

        internal ProtectedPositionSubmission(SqlWriteIntent intent, Task<Receipt> completion, IDisposable protection)
        {
            Intent = intent;
            Completion = completion;
            this.protection = protection;
        }

        // Owner must first publish its confirmed receipt or explicitly resolve
        // recovery after authoritative readback/journal reconciliation. Merely
        // receiving a failure, switching documents or finishing a worker is
        // not permission to release. Raw input remains the owner's responsibility.
        internal void ReleaseAfterOwnerResolution()
        {
            if (!Completion.IsCompletedSuccessfully)
                throw new InvalidOperationException("Position submission has not reached a terminal queue receipt.");
            protection.Dispose();
        }
    }

    private Task<Receipt> EnqueueCore(Edit? edit, OrderedWriteGate.Ticket? reservation, SqlWritePreparedCommand? command, Func<bool>? verifiedPredecessor = null)
    {
        lock (_sync)
        {
            if (command is not null)
            {
                var ticket = reservation!;
                // Transfer before any rejection that might dispose the reservation.
                // A repeated submission must not release another in-flight entry.
                if (!ticket.TryAdmitQueue())
                    return Task.FromResult(RefuseScoped(command, "Резерв очереди SQL недоступен или уже передан."));
                if (_blocked || _sealed)
                {
                    ticket.Dispose();
                    return Task.FromResult(Receipt.Reject(
                        _sealed ? "Правка не отправлена: контекст очереди закрывается."
                            : "Правка не отправлена: предыдущая операция не подтверждена SQL Server.",
                        _firstFailure?.Revision ?? "") with { ScopedIntent = command.Intent });
                }
                if (!_scoped!.Owns(command.Intent) || !AcceptReservationOrder(ticket))
                {
                    // A refused action creates a gap in the input sequence.
                    // Keep the accepted prefix; stop new submissions until readback.
                    var refused = RefuseScoped(command, "Изменился контекст или порядок очереди SQL.");
                    ticket.Dispose();
                    return Task.FromResult(refused);
                }
            }
            else
            {
                // Legacy and scoped admissions share the same one-time transfer.
                // Never dispose a duplicate or already-claimed reservation: its
                // original owner can still be writing under the ordered gate.
                if (reservation is not null && !reservation.TryAdmitQueue())
                {
                    _blocked = true;
                    var refused = Receipt.Reject("Правка не отправлена: резерв очереди SQL недоступен.");
                    _firstFailure ??= refused;
                    return Task.FromResult(refused);
                }
                if (_blocked)
                {
                    reservation?.Dispose();
                    return Task.FromResult(Receipt.Reject(
                        "Правка не отправлена: предыдущая операция не подтверждена SQL Server.",
                        _firstFailure?.Revision ?? ""));
                }
                if (reservation is not null && !AcceptReservationOrder(reservation))
                {
                    // The single consumer must never wait for a predecessor queued behind it.
                    // Refuse the new submission, keep the already admitted prefix and unblock its chain.
                    _blocked = true;
                    var refused = Receipt.Reject("Изменился контекст или порядок очереди SQL.");
                    _firstFailure ??= refused;
                    reservation.Dispose();
                    return Task.FromResult(refused);
                }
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
            long live=0;
            if(command is not null && StartupTrace.LiveInputEnabled)
            {
                live=StartupTrace.LiveSequence;
                if(live==0)live=StartupTrace.NewLiveSequence();
            }
            _items.Enqueue(new Entry(edit, completion, reservation, command, verifiedPredecessor,live));
            if(live!=0)StartupTrace.LiveMark("s01_queue_admitted",live);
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

    // Caller holds _sync. A queue represents one ordered document stream.
    private bool AcceptReservationOrder(OrderedWriteGate.Ticket ticket)
    {
        if (_reservationGateIdentity is not null &&
            (!ReferenceEquals(_reservationGateIdentity, ticket.GateIdentity) ||
             ticket.Sequence <= _lastReservationSequence))
            return false;
        _reservationGateIdentity ??= ticket.GateIdentity;
        _lastReservationSequence = ticket.Sequence;
        return true;
    }

    // Caller holds _sync. Preserve the refused immutable input and make the
    // gap visible to the owner; a later unknown COMMIT still takes priority.
    private Receipt RefuseScoped(SqlWritePreparedCommand command, string reason)
    {
        _blocked = true;
        var refused = Receipt.Reject("Правка не отправлена: " + reason) with { ScopedIntent = command.Intent };
        _firstFailure ??= refused;
        return refused;
    }

    /// <summary>Wait for writes already queued; does not cancel a possible SQL COMMIT.</summary>
    public Task WhenIdleAsync()
    {
        lock (_sync)
            return _outstanding == 0 ? Task.CompletedTask : _idle!.Task;
    }

    /// <summary>
    /// Permanently close scoped admissions and wait for the accepted prefix.
    /// Closing a document is not cancellation of a potential SQL COMMIT.
    /// The owner must retain receipts/recovery and reconcile unknown outcomes.
    /// </summary>
    internal Task SealScopedAndDrainAsync()
    {
        lock (_sync)
        {
            if (_scoped is null)
                throw new InvalidOperationException("Only a scoped queue has this lifecycle.");
            _sealed = true;
            return _outstanding == 0 ? Task.CompletedTask : _idle!.Task;
        }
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
            if (_sealed)
                throw new InvalidOperationException("Closed scoped queue cannot be resumed; create a new context.");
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

            using var liveScope=StartupTrace.BindLiveOperation(entry.LiveSequence);
            if(entry.LiveSequence!=0)StartupTrace.LiveMark("s01_queue_dequeued",entry.LiveSequence);
            Receipt receipt;
            try
            {
                if (entry.Command is { } command)
                {
                    receipt = entry.VerifiedPredecessor?.Invoke() == false
                        ? Receipt.Reject("Правка не отправлена: предыдущее значение не подтверждено.") with { ScopedIntent = command.Intent }
                        : await _scoped!.DispatchAsync(scopedBurst!, command, entry.Reservation!).ConfigureAwait(false);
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
                receipt = Receipt.Reject(ex.Message, unknownCommit: true) with
                {
                    ScopedIntent = entry.Command?.Intent,
                    ScopedResult = entry.Command is null ? null :
                        new(SqlWriteExecutionState.Unconfirmed, errorType: ex.GetType().Name)
                };
            }
            previous = entry.Reservation;
            if(entry.LiveSequence!=0)StartupTrace.LiveMark(receipt.UnknownCommit?"s01_queue_receipt_unknown":
                receipt.Saved?"s01_queue_receipt_confirmed":"s01_queue_receipt_refused",entry.LiveSequence);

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
                        if(skipped.LiveSequence!=0)StartupTrace.LiveMark("s01_queue_not_dispatched",skipped.LiveSequence);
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
/// One legacy in-process writer for the same SQL Server/database/contract,
/// including other EstimateView instances. Legacy writers use SQL meta.rev
/// across clients. Scoped writers use their own address-level SQL locks and
/// expected-value checks instead of this contract-wide semaphore.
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
