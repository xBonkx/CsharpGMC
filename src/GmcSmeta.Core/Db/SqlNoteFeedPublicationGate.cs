using System.Collections.Frozen;

namespace GmcSmeta.Core.Db;

[Flags]
public enum SqlPositionFeedFields { Note = 1, PurchasePrice = 2 }

/// <summary>
/// Exact plain-position projection membership captured with a completed Snapshot bootstrap.
/// Reuse for polls; replace the entire view on any structural or visibility change.
/// Not a generic document or aggregate notification scope.
/// </summary>
public sealed class SqlNoteFeedView
{
    public long ContractId { get; }
    internal FrozenSet<long> Positions { get; }
    public SqlPositionFeedFields Fields { get; }

    public SqlNoteFeedView(long contractId, IEnumerable<long> positions,
        SqlPositionFeedFields fields = SqlPositionFeedFields.Note)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        ArgumentNullException.ThrowIfNull(positions);
        if (fields == 0 || (fields & ~(SqlPositionFeedFields.Note | SqlPositionFeedFields.PurchasePrice)) != 0)
            throw new ArgumentOutOfRangeException(nameof(fields));
        ContractId = contractId;
        Fields = fields;
        Positions = positions.ToFrozenSet();
        if (Positions.Any(id => id <= 0)) throw new ArgumentException("Existing position identities required.", nameof(positions));
    }
}

/// <summary>Immutable ownership token for one background read; never a write or an ACK.</summary>
public sealed class SqlNoteFeedReadTicket
{
    public SqlNoteFeedView View { get; }
    public SqlWriteFeedCursor Cursor { get; }
    internal FrozenSet<(long Id, SqlPositionFeedFields Field)> Pending { get; }

    internal SqlNoteFeedReadTicket(SqlNoteFeedView view, SqlWriteFeedCursor cursor,
        FrozenSet<(long Id, SqlPositionFeedFields Field)> pending)
    { View = view; Cursor = cursor; Pending = pending; }
}

/// <summary>
/// Single UI-owner publication gate. No SQL, worker, timer or competing write queue.
/// The owner must retire on editor/input, view or confirmed local-baseline changes,
/// and use a new gate on database/contract/visibility changes. Worker only receives tickets.
/// </summary>
public sealed class SqlNoteFeedPublicationGate
{
    private readonly int _ownerThread = Environment.CurrentManagedThreadId;
    private readonly SqlNoteFeedView _view;
    private SqlWriteFeedCursor _cursor;
    private SqlNoteFeedReadTicket? _active;
    private bool _retired;
    private readonly HashSet<(long Id, SqlPositionFeedFields Field)> _pending = [];
    private bool _requiresResync;
    private bool _closed;
    public SqlWriteFeedCursor Cursor { get { RequireOwner(); return _cursor; } }

    public SqlNoteFeedPublicationGate(SqlNoteFeedView view, SqlWriteFeedCursor bootstrap)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(bootstrap);
        _view = view;
        _cursor = bootstrap;
    }

    public SqlNoteFeedReadTicket? TryBegin()
    {
        RequireOwner();
        if (_closed || _requiresResync || _active is not null) return null;
        _retired = false;
        return _active = new(_view, _cursor, _pending.ToFrozenSet());
    }

    // Existing row-wide callers retain conservative protection for every projected field.
    public void SetPending(long positionId, bool pending) => SetPending(positionId, _view.Fields, pending);

    /// <summary>Track only the editor's exact field group; price and formulas are inseparable.</summary>
    public void SetPending(long positionId, SqlPositionFeedFields fields, bool pending)
    {
        RequireOwner();
        if (!_view.Positions.Contains(positionId)) throw new ArgumentOutOfRangeException(nameof(positionId));
        if (fields == 0 || (fields & ~_view.Fields) != 0) throw new ArgumentOutOfRangeException(nameof(fields));
        var changed = false;
        if ((fields & SqlPositionFeedFields.Note) != 0)
            changed |= pending ? _pending.Add((positionId, SqlPositionFeedFields.Note)) :
                _pending.Remove((positionId, SqlPositionFeedFields.Note));
        if ((fields & SqlPositionFeedFields.PurchasePrice) != 0)
            changed |= pending ? _pending.Add((positionId, SqlPositionFeedFields.PurchasePrice)) :
                _pending.Remove((positionId, SqlPositionFeedFields.PurchasePrice));
        if (changed) Retire();
    }

    // Call before local input/baseline changes even if the pending set itself does not change.
    public void Retire()
    {
        RequireOwner();
        // Keep the worker slot occupied until its finally/release. Repeated typing
        // must not launch more physical SQL reads while a retired read is still draining.
        _retired = true;
    }

    // View/connection disposal is terminal for this instance.
    public void Close()
    {
        RequireOwner();
        _closed = true;
        Retire();
    }

    public bool CanPublish(SqlNoteFeedRefreshResult result)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(result);
        return result.State == SqlNoteFeedRefreshState.Ready &&
            ReferenceEquals(_active, result.Ticket) && !_retired && !_closed && !_requiresResync;
    }

    /// <summary>
    /// Call only after all readback rows were successfully published by the current owner.
    /// The caller must fence each UI mutation against CanPublish and preserve pending input;
    /// do not call this if publication failed or reentrant UI events retired the ticket.
    /// </summary>
    public bool ConfirmPublished(SqlNoteFeedRefreshResult result)
    {
        if (!CanPublish(result)) return false;
        _cursor = result.Page.Cursor;
        _active = null;
        return true;
    }

    // Call from the owner's finally after a physical read completes, fails or is cancelled.
    // A failed/stale worker cannot release another ticket or advance the watermark.
    public void Release(SqlNoteFeedReadTicket ticket)
    {
        RequireOwner();
        if (ReferenceEquals(_active, ticket)) _active = null;
    }

    public bool Reject(SqlNoteFeedRefreshResult result)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(result);
        if (!ReferenceEquals(_active, result.Ticket) || _retired || result.State == SqlNoteFeedRefreshState.Ready) return false;
        if (result.State == SqlNoteFeedRefreshState.RequiresResync) _requiresResync = true;
        _active = null;
        return true;
    }

    private void RequireOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Note feed publication must run on its owning thread.");
    }
}
