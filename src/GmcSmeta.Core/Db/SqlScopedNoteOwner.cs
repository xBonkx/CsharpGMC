using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>
/// First isolated UI-owner integration of the scoped protocol. Only an explicitly
/// owned LocalDB protocol fixture with complete guard coverage is admitted.
/// Never instantiate beside a legacy document writer; no production switch.
/// The caller uses its existing ordered document gate and owns editor/display
/// publication on one synchronization-context thread.
/// </summary>
public sealed class SqlScopedNoteOwner
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly string _connectionString;
    private readonly string? _schema32Nonce;
    private readonly Guid _session = Guid.NewGuid();
    private readonly OrderedWriteGate _order;
    private readonly ContractCellSaveQueue _queue;
    private readonly SqlNoteFeedPublicationGate _publication;
    private readonly Dictionary<long, SqlNoteWriteBaseline> _originals;
    private readonly Dictionary<long, EditTicket> _editors = [];
    private readonly Dictionary<long, PendingWrite> _writes = [];
    private readonly CellEditRecoveryLedger _recovery = new();
    private Task<SqlNoteFeedRefreshState?>? _read;
    private CancellationTokenSource? _readCancellation;
    private Task<SqlWriteExecutionResult>? _reconciliation;
    private bool _stopping;
    private bool _requiresBootstrap;

    private SqlScopedNoteOwner(string cs, OrderedWriteGate order, SqlPositionFeedBootstrap bootstrap,
        string? schema32Nonce)
    {
        _connectionString = cs;
        _schema32Nonce = schema32Nonce;
        if (bootstrap.Notes.Any(o => o.Schema32Fixture != (schema32Nonce is not null)))
            throw new InvalidOperationException("Note owner bootstrap schema route mismatch.");
        _order = order;
        _originals = bootstrap.Notes.ToDictionary(o => o.PositionId);
        _publication = new(bootstrap.View, bootstrap.Cursor);
        _queue = new(new SqlWriteQueueMode(_session, bootstrap.Cursor.ProtocolEpoch,
            prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString, prepared))));
    }

    /// <summary>Call on the UI dispatcher, with a live synchronization context.
    /// No legacy writer or full estimate snapshot is opened by this owner.</summary>
    public static Task<SqlScopedNoteOwner> OpenOwnedAsync(string connectionString, string nonce,
        long contractId, IEnumerable<long> rows, OrderedWriteGate order, CancellationToken token = default) =>
        OpenCoreAsync(connectionString, nonce, contractId, rows, order, schema32: false, token);

    /// <summary>Explicit synthetic schema32 owner, never ordinary application startup.</summary>
    public static Task<SqlScopedNoteOwner> OpenOwnedSchema32Async(string connectionString, string nonce,
        long contractId, IEnumerable<long> rows, OrderedWriteGate order, CancellationToken token = default) =>
        OpenCoreAsync(connectionString, nonce, contractId, rows, order, schema32: true, token);

    private static async Task<SqlScopedNoteOwner> OpenCoreAsync(string connectionString, string nonce,
        long contractId, IEnumerable<long> rows, OrderedWriteGate order, bool schema32, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (SynchronizationContext.Current is null)
            throw new InvalidOperationException("A UI synchronization context is required.");
        var thread = Environment.CurrentManagedThreadId;
        var bootstrap = schema32
            ? await SqlPositionFeedBootstrap.CaptureOwnedSchema32NotesAsync(connectionString, nonce, contractId, rows, token)
            : await SqlPositionFeedBootstrap.CaptureOwnedNotesAsync(connectionString, nonce, contractId, rows, token);
        if (Environment.CurrentManagedThreadId != thread)
            throw new InvalidOperationException("Bootstrap must return to the owning UI thread.");
        token.ThrowIfCancellationRequested();
        return new(connectionString, order, bootstrap, schema32 ? nonce : null);
    }

    public sealed class EditTicket
    {
        public SqlNoteWriteBaseline Original { get; }
        internal IDisposable Protection { get; }
        internal EditTicket(SqlNoteWriteBaseline original, IDisposable protection)
        { Original = original; Protection = protection; }
    }

    public sealed record SaveOutcome(bool Published, bool UnknownCommit, string? Error,
        SqlWriteIntent Intent, SqlWriteExecutionResult? Result, SqlNoteWriteHistoryCommand? Inverse)
    {
        internal SqlSchema32NoteCommand? Schema32Inverse { get; init; }
        public bool HasExactInverse => Inverse is not null || Schema32Inverse is not null;
    }

    public sealed record RecoveryItem(CellEditRecoveryLedger.Attempt Input, SqlWriteIntent Intent, SaveOutcome Outcome);

    private sealed class PendingWrite(EditTicket edit, CellEditRecoveryLedger.Attempt input,
        ContractCellSaveQueue.ProtectedPositionSubmission submission, SqlSchema32NoteCommand? schema32Command)
    {
        internal SqlSchema32NoteCommand? Schema32Command { get; } = schema32Command;
        internal EditTicket Edit { get; } = edit;
        internal CellEditRecoveryLedger.Attempt Input { get; } = input;
        internal ContractCellSaveQueue.ProtectedPositionSubmission Submission { get; } = submission;
        internal Task<SaveOutcome>? Task { get; set; }
        internal SaveOutcome? Outcome { get; set; }
    }

    public IReadOnlyList<SqlNoteWriteBaseline> DisplayedOriginals()
    {
        RequireOwner();
        return _originals.Values.OrderBy(o => o.PositionId).ToArray();
    }

    public bool CanEdit(long positionId)
    {
        RequireOwner();
        return !_stopping && !_requiresBootstrap && !_queue.Blocked &&
            _originals.ContainsKey(positionId) && !_editors.ContainsKey(positionId) && !_writes.ContainsKey(positionId);
    }

    public bool HasActiveEditor { get { RequireOwner(); return _editors.Count != 0; } }
    public bool HasUnresolvedInput { get { RequireOwner(); return _writes.Count != 0; } }
    public bool RequiresNewBootstrap { get { RequireOwner(); return _requiresBootstrap || _queue.Blocked; } }

    public EditTicket BeginEdit(long positionId)
    {
        RequireOwner();
        if (!CanEdit(positionId)) throw new InvalidOperationException("This note cannot begin editing.");
        var edit = new EditTicket(_originals[positionId], _publication.AcquirePending(positionId, SqlPositionFeedFields.Note));
        _editors.Add(positionId, edit);
        return edit;
    }

    public void CancelEdit(EditTicket edit)
    {
        RequireEdit(edit);
        _editors.Remove(edit.Original.PositionId);
        edit.Protection.Dispose();
    }

    public Task<SaveOutcome> SaveAsync(EditTicket edit, string rawInput, Action<SqlNoteWriteBaseline> publish)
    {
        RequireEdit(edit);
        ArgumentNullException.ThrowIfNull(rawInput);
        ArgumentNullException.ThrowIfNull(publish);
        if (_stopping || _requiresBootstrap)
            throw new InvalidOperationException("The view must be reloaded before accepting this input.");
        // Preparation failures leave the original editor protection in place.
        // Capture at edit-start, never reread SQL to rebase the submitted text.
        var original = edit.Original;
        var schema32Command = _schema32Nonce is null ? null :
            SqlSchema32NoteCommand.Create(_schema32Nonce, original, Guid.NewGuid(), _session, rawInput);
        var intent = schema32Command?.Intent ?? original.CreateIntent(Guid.NewGuid(), _session, rawInput);
        var command = SqlWriteExecutor.Prepare(intent, (ISqlWriteAdapter?)schema32Command ?? new SqlNoteWriteAdapter(original));
        var input = _recovery.Begin([original.PositionId], "note", rawInput, "");
        var submission = _queue.EnqueueProtectedPosition(command, _order, _publication);
        var pending = new PendingWrite(edit, input, submission, schema32Command);
        _writes.Add(original.PositionId, pending);
        _editors.Remove(original.PositionId);
        edit.Protection.Dispose(); // queued protection was acquired first
        return pending.Task = CompleteAsync(pending, publish);
    }

    private async Task<SaveOutcome> CompleteAsync(PendingWrite pending, Action<SqlNoteWriteBaseline> publish)
    {
        var intent = pending.Submission.Intent;
        var receipt = await pending.Submission.Completion;
        RequireOwner();
        var original = pending.Edit.Original;
        var id = original.PositionId;
        if (!receipt.Saved || receipt.ScopedResult is not { } result ||
            !SqlWriteReceipt.IsConfirmed(_session, intent, result))
            return Retain(pending, receipt.UnknownCommit || receipt.Saved,
                receipt.Error ?? "SQL receipt was not confirmed.", receipt.ScopedResult);

        try
        {
            // No second SQL read and no publication after detach/close.
            if (_stopping || _requiresBootstrap || !ReferenceEquals(_originals[id], original))
                throw new InvalidOperationException("Confirmed receipt requires a new owner bootstrap.");
            var next = pending.Schema32Command is { } fixture
                ? fixture.AdvanceConfirmed(result).Single()
                : original.AdvanceConfirmed(intent, result);
            SqlNoteWriteHistoryCommand? inverse = null;
            SqlSchema32NoteCommand? fixtureInverse = null;
            if (result.Receipt!.Changes.Any(c => !c.Before.Equals(c.After)))
            {
                if (pending.Schema32Command is { } schema32)
                    fixtureInverse = schema32.CreateInverse(_session, result, Guid.NewGuid());
                else
                    inverse = SqlNoteWriteHistoryCommand.CreateInverse(_session, [original], intent, result, Guid.NewGuid());
            }
            _publication.Retire();
            publish(next);
            if (_stopping || _requiresBootstrap)
                throw new InvalidOperationException("Owner changed while publishing the receipt.");
            _originals[id] = next;
            pending.Submission.ReleaseAfterOwnerResolution();
            _writes.Remove(id);
            return new(true, false, null, intent, result, inverse) { Schema32Inverse = fixtureInverse };
        }
        catch (Exception ex)
        {
            // SQL ACK is known; UI failure must not be reported as a lost COMMIT.
            _requiresBootstrap = true;
            _publication.Retire();
            return Retain(pending, false, ex.Message, result);
        }
    }

    private SaveOutcome Retain(PendingWrite pending, bool unknown, string error, SqlWriteExecutionResult? result)
    {
        _recovery.RecordFailure(pending.Input, unknown, error);
        return pending.Outcome = new(false, unknown, error, pending.Submission.Intent, result, null);
    }

    public IReadOnlyList<RecoveryItem> Recovery()
    {
        RequireOwner();
        return _writes.Values.Where(w => w.Outcome is not null)
            .Select(w => new RecoveryItem(w.Input, w.Submission.Intent, w.Outcome!))
            .OrderBy(w => w.Input.Sequence).ToArray();
    }

    /// <summary>Resolve only the exact unknown operation after the accepted FIFO
    /// prefix drains. Never execute/replay its adapter. A new bootstrap is still
    /// required; this method deliberately does not clear raw input or protection.</summary>
    public Task<SqlWriteExecutionResult> ReconcileUnknownAsync(Guid operationId)
    {
        RequireOwner();
        if (_reconciliation is { IsCompleted: false })
            throw new InvalidOperationException("Reconciliation is already in progress.");
        var pending = _writes.Values.SingleOrDefault(w => w.Submission.Intent.OperationId == operationId &&
            w.Outcome is { UnknownCommit: true });
        if (pending is null || _stopping) throw new InvalidOperationException("Unknown operation not retained by this owner.");
        if (_editors.Count != 0) throw new InvalidOperationException("Resolve the active editor first.");
        _requiresBootstrap = true;
        _publication.Retire();
        return _reconciliation = ReconcileAsync(pending);
    }

    private async Task<SqlWriteExecutionResult> ReconcileAsync(PendingWrite pending)
    {
        await _queue.WhenIdleAsync();
        RequireOwner();
        // An explicitly accepted reconciliation drains even if StopAsync has
        // since closed admissions; StopAsync retains and awaits this task.
        using var reservation = _order.Reserve();
        var result = await Task.Run(async () =>
        {
            await reservation.WaitAsync().ConfigureAwait(false);
            return _schema32Nonce is null
                ? SqlWriteExecutor.Reconcile(_connectionString, pending.Submission.Intent)
                : SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, _schema32Nonce, pending.Submission.Intent);
        });
        RequireOwner();
        _requiresBootstrap = true;
        _publication.Retire();
        if (result.State is SqlWriteExecutionState.ConfirmedApplied or SqlWriteExecutionState.ConfirmedFenced)
            pending.Outcome = pending.Outcome! with { UnknownCommit = false, Result = result };
        return result;
    }

    /// <summary>One physical read at a time; update only the exact changed notes
    /// after a successful Snapshot and a live owner ticket. No full refresh on UI.</summary>
    public Task<SqlNoteFeedRefreshState?> RefreshAsync(Action<IReadOnlyList<SqlNoteWriteBaseline>> publish,
        CancellationToken token = default)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(publish);
        if (_stopping || _requiresBootstrap || _read is { IsCompleted: false })
            return Task.FromResult<SqlNoteFeedRefreshState?>(null);
        var ticket = _publication.TryBegin();
        if (ticket is null) return Task.FromResult<SqlNoteFeedRefreshState?>(null);
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _readCancellation = cancellation;
        return _read = ReadAndPublishAsync(ticket, publish, cancellation);
    }

    private async Task<SqlNoteFeedRefreshState?> ReadAndPublishAsync(SqlNoteFeedReadTicket ticket,
        Action<IReadOnlyList<SqlNoteWriteBaseline>> publish, CancellationTokenSource cancellation)
    {
        try
        {
            var result = _schema32Nonce is null
                ? await SqlFeedSnapshot.RunAsync(_connectionString, (conn, tx, ct) =>
                    SqlNoteFeedReadback.Read(conn, tx, ticket, token: ct, requireCompleteGuardCoverage: true), cancellation.Token)
                : await SqlNoteFeedReadback.ReadOwnedSchema32Async(_connectionString, _schema32Nonce, ticket, cancellation.Token);
            RequireOwner();
            if (_stopping || cancellation.IsCancellationRequested) return null;
            if (result.State != SqlNoteFeedRefreshState.Ready)
            {
                if (_publication.Reject(result) && result.State == SqlNoteFeedRefreshState.RequiresResync)
                    _requiresBootstrap = true;
                return result.State;
            }
            if (!_publication.CanPublish(result)) return null;
            try
            {
                foreach (var note in result.Originals)
                    if (!_originals.ContainsKey(note.PositionId) || note.ContractId != ticket.View.ContractId ||
                        note.ProtocolEpoch != ticket.Cursor.ProtocolEpoch ||
                        note.Schema32Fixture != (_schema32Nonce is not null))
                        throw new InvalidOperationException("Readback outside displayed note projection.");
                if (result.Originals.Count != 0) publish(result.Originals);
                if (!_publication.ConfirmPublished(result))
                    throw new InvalidOperationException("Owner changed during note publication.");
                foreach (var note in result.Originals) _originals[note.PositionId] = note;
                return result.State;
            }
            catch
            {
                _publication.InvalidatePublication(ticket);
                _requiresBootstrap = true;
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
        finally
        {
            _publication.Release(ticket);
            _readCancellation = null;
            cancellation.Dispose();
        }
    }

    /// <summary>Irreversible owner detach. Caller must keep this owner and any
    /// unresolved raw text/receipts until recovery is explicitly resolved.
    /// An active editor must be committed or cancelled by the UI before detach.</summary>
    public async Task StopAsync()
    {
        RequireOwner();
        if (_editors.Count != 0) throw new InvalidOperationException("Finish the active editor before closing.");
        _stopping = true;
        _publication.Close();
        _readCancellation?.Cancel();
        var read = _read;
        var reconciliation = _reconciliation;
        var writes = _writes.Values.Select(w => w.Task).OfType<Task<SaveOutcome>>().ToArray();
        await _queue.SealScopedAndDrainAsync();
        await Task.WhenAll(writes);
        if (reconciliation is not null) await reconciliation;
        if (read is not null) await read;
        RequireOwner();
    }

    private void RequireEdit(EditTicket edit)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(edit);
        if (!_editors.TryGetValue(edit.Original.PositionId, out var current) || !ReferenceEquals(current, edit))
            throw new InvalidOperationException("The editor ticket is no longer owned by this view.");
    }

    private void RequireOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Scoped note owner must run on its UI thread.");
    }
}
