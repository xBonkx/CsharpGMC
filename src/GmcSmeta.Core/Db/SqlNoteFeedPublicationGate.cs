using System.Collections.Frozen;

namespace GmcSmeta.Core.Db;

[Flags]
public enum SqlPositionFeedFields
{
    Note = 1, PurchasePrice = 2, Quantity = 4, SalePrice = 8, WorkPrice = 16,
    WorkCost = 32, WorkSell = 64,
    FormulaNumeric = PurchasePrice | Quantity | SalePrice | WorkPrice,
    Numeric = FormulaNumeric | WorkCost | WorkSell,
    All = Note | Numeric,
    FactCost = 128, ProcurementNote = 256, OrderRef = 512, InvoiceRef = 1024,
    DueDate = 2048, ProcurementStage = 4096, Supplier = 8192,
    ProcurementAll = FactCost | ProcurementNote | OrderRef | InvoiceRef | DueDate | ProcurementStage | Supplier,
    PnrCost = 16384, TransportCost = 32768, ConsumablesCost = 65536, OtherCost = 131072, ReserveCost = 262144,
    TotalsArticles = PnrCost | TransportCost | ConsumablesCost | OtherCost | ReserveCost,
    PnrAmount = 524288, TransportAmount = 1048576, SmrAmount = 2097152, SmrPercent = 4194304,
    ClientTotalsArticles = PnrAmount | TransportAmount | SmrAmount | SmrPercent,
    ContractTotalsArticles = TotalsArticles | ClientTotalsArticles,
    ProcurementReplacement = 8388608, ProcurementResponsible = 16777216, ProcurementDirectToSite = 33554432,
    ProcurementPaidDate = 67108864,
    ProcurementDetails = ProcurementReplacement | ProcurementResponsible | ProcurementDirectToSite | ProcurementPaidDate,
    ProcurementScreen = ProcurementAll | ProcurementDetails
}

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
    internal bool IsTotalsArticles => (Fields & SqlPositionFeedFields.ContractTotalsArticles) != 0;
    internal FrozenSet<long>? FinancialRows { get; }
    internal bool FinancialClientAmounts { get; }
    internal FrozenDictionary<long, long>? FinancialProcurements { get; }
    internal FrozenDictionary<long, long>? FinancialProcurementsByRow { get; }
    internal const SqlPositionFeedFields FinancialRowFields = SqlPositionFeedFields.PurchasePrice |
        SqlPositionFeedFields.WorkCost | SqlPositionFeedFields.WorkSell;
    internal const SqlPositionFeedFields FinancialClientFields = SqlPositionFeedFields.Quantity |
        SqlPositionFeedFields.SalePrice | SqlPositionFeedFields.WorkPrice;
    internal const SqlPositionFeedFields FinancialProjectionFields = FinancialRowFields |
        SqlPositionFeedFields.FactCost | SqlPositionFeedFields.Supplier;

    // Explicit financial projection mode, not a generic mixed edit view.
    internal static SqlNoteFeedView ForFinancialRows(long contractId, IEnumerable<long> rows,
        IReadOnlyDictionary<long, long>? procurements = null, bool includeClientAmounts = false)
        => new(contractId, rows, financial: true, financialProcurements: procurements, includeClientAmounts: includeClientAmounts);

    private SqlNoteFeedView(long contractId, IEnumerable<long> rows, bool financial,
        IReadOnlyDictionary<long, long>? financialProcurements, bool includeClientAmounts)
        : this(contractId, [contractId], includeClientAmounts ? SqlPositionFeedFields.ContractTotalsArticles : SqlPositionFeedFields.TotalsArticles)
    {
        if (!financial) throw new ArgumentException("Explicit financial view required.", nameof(financial));
        var ids = rows.Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
        if (ids.Length > SqlFeedSnapshot.MaxLargeRows || ids.Any(id => id <= 0) ||
            ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Exact bounded financial roots required.", nameof(rows));
        FinancialRows = ids.ToFrozenSet();
        FinancialClientAmounts = includeClientAmounts;
        if (financialProcurements is not null)
        {
            if (financialProcurements.Count > ids.Length ||
                financialProcurements.Any(p => p.Key <= 0 || !FinancialRows.Contains(p.Value)) ||
                financialProcurements.Values.Distinct().Count() != financialProcurements.Count)
                throw new ArgumentException("Exact financial procurement identity map required.", nameof(financialProcurements));
            FinancialProcurements = financialProcurements.ToFrozenDictionary();
            FinancialProcurementsByRow = financialProcurements.ToFrozenDictionary(p => p.Value, p => p.Key);
        }
    }


    public static SqlNoteFeedView ForTotalsArticles(long contractId,
        SqlPositionFeedFields fields = SqlPositionFeedFields.TotalsArticles)
    {
        if (fields == 0 || (fields & ~SqlPositionFeedFields.ContractTotalsArticles) != 0)
            throw new ArgumentOutOfRangeException(nameof(fields));
        return new(contractId, [contractId], fields);
    }
    internal FrozenDictionary<long, long>? ProcurementPositions { get; } // procurement ID -> position ID

    public SqlNoteFeedView(long contractId, IEnumerable<long> positions,
        SqlPositionFeedFields fields = SqlPositionFeedFields.Note,
        IEnumerable<(long ProcurementId, long PositionId)>? procurements = null)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        ArgumentNullException.ThrowIfNull(positions);
        if (fields == 0 || (fields & ~(SqlPositionFeedFields.All | SqlPositionFeedFields.ProcurementAll | SqlPositionFeedFields.ContractTotalsArticles)) != 0)
            throw new ArgumentOutOfRangeException(nameof(fields));
        ContractId = contractId;
        Fields = fields;
        if (IsTotalsArticles)
        {
            if ((fields & ~SqlPositionFeedFields.ContractTotalsArticles) != 0 || procurements is not null ||
                !positions.Take(2).SequenceEqual(new[] { contractId }))
                throw new ArgumentException("Totals article view has exactly one contract identity, not position membership.");
            Positions = new[] { contractId }.ToFrozenSet();
            return;
        }
        if (procurements is not null)
        {
            var ids = positions.Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
            if (ids.Length > SqlFeedSnapshot.MaxLargeRows ||
                ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length)
                throw new ArgumentException("Exact bounded procurement positions required.", nameof(positions));
            Positions = ids.ToFrozenSet();
            var entries = procurements.Take(SqlFeedSnapshot.MaxLargeRows + 1).ToArray();
            if (entries.Length > SqlFeedSnapshot.MaxLargeRows ||
                entries.Length != Positions.Count ||
                entries.Any(p => p.ProcurementId <= 0 || !Positions.Contains(p.PositionId)) ||
                entries.Select(p => p.ProcurementId).Distinct().Count() != entries.Length ||
                entries.Select(p => p.PositionId).Distinct().Count() != entries.Length)
                throw new ArgumentException("Exact distinct displayed procurement identities required.", nameof(procurements));
            ProcurementPositions = entries.ToFrozenDictionary(p => p.ProcurementId, p => p.PositionId);
        }
        else
        {
            // Use the same exact membership budget as a large bootstrap;
            // do not silently deduplicate or enumerate an unbounded input.
            var ids = SqlFeedSnapshot.ValidateSelection(contractId, positions, fields, SqlPositionFeedFields.All, large: true);
            Positions = ids.ToFrozenSet();
        }
        if (((fields & SqlPositionFeedFields.ProcurementAll) != 0) != (ProcurementPositions is not null))
            throw new ArgumentException("Procurement field projection requires an explicit displayed identity map.");
        // Existing plain position readback deliberately excludes procurement
        // rows. Do not mix it with a procurement projection until that guard
        // has been widened with all dependent financial/UI effects.
        if (ProcurementPositions is not null && (fields & SqlPositionFeedFields.All) != 0)
            throw new ArgumentException("Use a narrow procurement-only projection.");
    }
}

/// <summary>Immutable ownership token for one background read; never a write or an ACK.</summary>
public sealed class SqlNoteFeedReadTicket
{
    public SqlNoteFeedView View { get; }
    public SqlWriteFeedCursor Cursor { get; }
    internal FrozenSet<(long Id, SqlPositionFeedFields Field)> Pending { get; }
    internal const int DefaultPageSize = 64;
    internal int PageSize { get; }

    internal SqlNoteFeedReadTicket(SqlNoteFeedView view, SqlWriteFeedCursor cursor,
        FrozenSet<(long Id, SqlPositionFeedFields Field)> pending, int pageSize = DefaultPageSize)
    { View = view; Cursor = cursor; Pending = pending; PageSize = pageSize; }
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
    private int _pageSize = SqlNoteFeedReadTicket.DefaultPageSize;
    private SqlNoteFeedReadTicket? _active;
    private bool _retired;
    private readonly HashSet<(long Id, SqlPositionFeedFields Field)> _pending = [];
    private FrozenSet<(long Id, SqlPositionFeedFields Field)>? _pendingSnapshot;
    private readonly Dictionary<(long Id, SqlPositionFeedFields Field), int> _pendingLeases = [];
    private static readonly SqlPositionFeedFields[] PendingGroups = SqlPositionFeedProjection.FieldGroups
        .Concat(SqlProcurementFeedProjection.FieldGroups).Concat(SqlTotalsArticleFeed.FieldGroups).ToArray();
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
        return _active = new(_view, _cursor, _pendingSnapshot ??= _pendingLeases.Count == 0
            ? _pending.ToFrozenSet()
            : _pending.Concat(_pendingLeases.Keys).ToFrozenSet(), _pageSize);
    }

    /// <summary>Protect a whole financial row while its editor/input is pending.
    /// Contract article and position identities may have equal numeric IDs;
    /// their masks are disjoint. No second gate or worker is introduced.</summary>
    public void SetFinancialRowPending(long positionId, bool pending)
    {
        RequireOwner();
        if (_view.FinancialRows?.Contains(positionId) != true)
            throw new ArgumentOutOfRangeException(nameof(positionId));
        SetPendingCore(positionId, SqlNoteFeedView.FinancialProjectionFields |
            (_view.FinancialClientAmounts ? SqlNoteFeedView.FinancialClientFields : 0), pending);
    }

    // Existing row-wide callers retain conservative protection for every projected field.
    public void SetPending(long positionId, bool pending) => SetPending(positionId, _view.Fields, pending);

    /// <summary>Track only the editor's exact field group; price and formulas are inseparable.</summary>
    public void SetPending(long positionId, SqlPositionFeedFields fields, bool pending)
    {
        RequireOwner();
        if (!_view.Positions.Contains(positionId)) throw new ArgumentOutOfRangeException(nameof(positionId));
        if (fields == 0 || (fields & ~_view.Fields) != 0) throw new ArgumentOutOfRangeException(nameof(fields));
        SetPendingCore(positionId, fields, pending);
    }

    /// <summary>Acquire an independent editor or queued-write protection. Dispose on the owner
    /// thread only after this input is resolved or explicitly discarded. A second input for
    /// the same cell cannot be unprotected by completion of the first input.</summary>
    public IDisposable AcquirePending(long positionId, SqlPositionFeedFields fields)
    {
        RequireOwner();
        if (!_view.Positions.Contains(positionId)) throw new ArgumentOutOfRangeException(nameof(positionId));
        if (fields == 0 || (fields & ~_view.Fields) != 0) throw new ArgumentOutOfRangeException(nameof(fields));
        return AcquirePendingCore(positionId, fields);
    }

    public IDisposable AcquireFinancialRowPending(long positionId)
    {
        RequireOwner();
        if (_view.FinancialRows?.Contains(positionId) != true) throw new ArgumentOutOfRangeException(nameof(positionId));
        return AcquirePendingCore(positionId, SqlNoteFeedView.FinancialProjectionFields |
            (_view.FinancialClientAmounts ? SqlNoteFeedView.FinancialClientFields : 0));
    }

    // Derive protected masks from immutable command evidence, never from a
    // second caller-provided list. This is projection protection, not SQL admission.
    internal IDisposable AcquirePositionIntentPending(SqlWriteIntent intent)
    {
        RequireOwner();
        if (_view.IsTotalsArticles || _view.ProcurementPositions is not null)
            throw new InvalidOperationException("Plain position projection required.");
        return AcquireIntentPending(intent);
    }

    internal IDisposable AcquireIntentPending(SqlWriteIntent intent)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(intent);
        if (_closed || _requiresResync || intent.ProtocolEpoch != _cursor.ProtocolEpoch)
            throw new InvalidOperationException("The command does not belong to an active feed context.");
        var owners = new Dictionary<long, long>();
        var systems = new HashSet<long>();
        var procurementRows = new Dictionary<long, long>();
        var rowProcurements = new Dictionary<long, long>();
        foreach (var original in intent.Expectations)
        {
            var target = original.Target;
            if (original.Expected.Value is not long id || id <= 0) continue;
            if (target.Entity == SqlWriteEntity.Position && target.Field == "system_id")
                owners.Add(target.Id, id);
            else if (target.Entity == SqlWriteEntity.System && target.Field == "contract_id" && id == _view.ContractId)
                systems.Add(target.Id);
            else if (target.Entity == SqlWriteEntity.Procurement && target.Field == "position_id")
                procurementRows.Add(target.Id, id);
            else if (target.Entity == SqlWriteEntity.Position && target.Field == "procurement_id")
                rowProcurements.Add(target.Id, id);
        }

        bool OwnsRow(long id) => owners.TryGetValue(id, out var system) && systems.Contains(system);
        var masks = new Dictionary<long, SqlPositionFeedFields>();
        var financial = _view.FinancialRows is not null;
        var financialMask = SqlNoteFeedView.FinancialProjectionFields |
            (_view.FinancialClientAmounts ? SqlNoteFeedView.FinancialClientFields : 0);

        var protectedRows = 0;
        void Add(long id, SqlPositionFeedFields fields)
        {
            var prior = masks.GetValueOrDefault(id);
            if ((fields & ~SqlPositionFeedFields.ContractTotalsArticles) != 0 &&
                (prior & ~SqlPositionFeedFields.ContractTotalsArticles) == 0 &&
                ++protectedRows > SqlNoteWriteBatchAdapter.MaxPositions)
                throw new InvalidOperationException("Pending group exceeds the admitted batch size.");
            masks[id] = prior | fields;
        }

        bool TryProtect(SqlWriteTarget target, bool written)
        {
            if (target.Entity == SqlWriteEntity.Contract)
            {
                var fields = SqlTotalsArticleFeed.GroupFor(target.Field);
                if (fields == 0) return !written; // structural originals are not editable fields
                if (!_view.IsTotalsArticles || target.Id != _view.ContractId || (fields & ~_view.Fields) != 0)
                    return false;
                Add(target.Id, fields);
                return true;
            }
            if (target.Entity == SqlWriteEntity.Position)
            {
                var fields = SqlPositionFeedProjection.GroupFor(target.Field);
                if (fields == 0) return !written;
                if (!OwnsRow(target.Id)) return false;
                if (financial)
                {
                    if (!_view.FinancialRows!.Contains(target.Id) || (fields & ~financialMask) != 0) return false;
                    Add(target.Id, financialMask);
                    return true;
                }
                if (_view.IsTotalsArticles || _view.ProcurementPositions is not null ||
                    !_view.Positions.Contains(target.Id) || (fields & ~_view.Fields) != 0) return false;
                Add(target.Id, fields);
                return true;
            }
            if (target.Entity == SqlWriteEntity.Procurement)
            {
                var fields = SqlProcurementFeedProjection.GroupFor(target.Field);
                if (fields == 0) return !written;
                var map = financial ? _view.FinancialProcurements : _view.ProcurementPositions;
                if (map is null || !map.TryGetValue(target.Id, out var row) || !OwnsRow(row) ||
                    !procurementRows.TryGetValue(target.Id, out var expectedRow) || expectedRow != row ||
                    !rowProcurements.TryGetValue(row, out var expectedProcurement) || expectedProcurement != target.Id)
                    return false;
                if (financial)
                {
                    // The financial feed only integrates cost and supplier/source.
                    // A source companion is grouped with Supplier, not a separate stage edit.
                    if (target.Field is not ("cost_price" or "supplier_id" or "source")) return false;
                    Add(row, financialMask);
                }
                else
                {
                    if ((fields & ~_view.Fields) != 0) return false;
                    Add(row, fields);
                }
                return true;
            }
            return !written; // directory and identity dependencies stay SQL guards
        }

        foreach (var change in intent.Changes)
            if (!TryProtect(change.Target, written: true))
                throw new InvalidOperationException("Exact displayed membership and field coverage required.");
        // Include projected read dependencies such as markup work_cost, not
        // just written cells. Unknown structural originals remain SQL guards.
        foreach (var expectation in intent.Expectations)
            if (!TryProtect(expectation.Target, written: false))
                throw new InvalidOperationException("Exact displayed dependency coverage required.");

        // Validate every member first. Never leave a partial protection group.
        var leases = new List<IDisposable>(masks.Count);
        try
        {
            foreach (var pair in masks)
                leases.Add(AcquirePendingCore(pair.Key, pair.Value));
            return new PendingGroup(this, leases);
        }
        catch
        {
            foreach (var lease in leases) lease.Dispose();
            throw;
        }
    }

    private sealed class PendingGroup(SqlNoteFeedPublicationGate owner, List<IDisposable> leases) : IDisposable
    {
        public void Dispose()
        {
            owner.RequireOwner();
            foreach (var lease in leases) lease.Dispose();
            leases.Clear();
        }
    }

    private IDisposable AcquirePendingCore(long id, SqlPositionFeedFields fields)
    {
        if (_closed) throw new InvalidOperationException("Closed feed owner cannot accept new pending input.");
        foreach (var field in PendingGroups)
            if ((fields & field) != 0 && _pendingLeases.GetValueOrDefault((id, field)) == int.MaxValue)
                throw new InvalidOperationException("Pending input protection limit exceeded.");
        foreach (var field in PendingGroups)
            if ((fields & field) != 0)
            {
                var key = (id, field);
                _pendingLeases[key] = _pendingLeases.GetValueOrDefault(key) + 1;
            }
        _pendingSnapshot = null;
        Retire();
        return new PendingLease(this, id, fields);
    }

    private sealed class PendingLease(SqlNoteFeedPublicationGate owner, long id, SqlPositionFeedFields fields) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            owner.RequireOwner();
            if (_disposed) return;
            _disposed = true;
            foreach (var field in PendingGroups)
                if ((fields & field) != 0)
                {
                    var key = (id, field);
                    var count = owner._pendingLeases[key];
                    if (count == 1) owner._pendingLeases.Remove(key);
                    else owner._pendingLeases[key] = count - 1;
                }
            owner._pendingSnapshot = null;
            owner.Retire();
        }
    }

    private void SetPendingCore(long positionId, SqlPositionFeedFields fields, bool pending)
    {
        var changed = false;
        foreach (var field in PendingGroups)
            if ((fields & field) != 0)
                changed |= pending ? _pending.Add((positionId, field)) : _pending.Remove((positionId, field));
        if (changed)
        {
            _pendingSnapshot = null;
            Retire();
        }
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
            ReferenceEquals(_active, result.Ticket) && !_retired && !_closed && !_requiresResync &&
            result.Page.HasValidContinuationFrom(_cursor);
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
        // Keep the smaller page until the accepted window has been consumed.
        // Reset only after authoritative publication, not on retirement or error.
        if (!_cursor.IsPartial) _pageSize = SqlNoteFeedReadTicket.DefaultPageSize;
        _active = null;
        return true;
    }

    /// <summary>
    /// Call if UI publication was attempted but could not be completed atomically.
    /// Even a retired current ticket may have changed part of the display.
    /// Never advance its cursor or start a new poll over an uncertain baseline;
    /// the owner must replace the view from an authoritative bootstrap.
    /// </summary>
    public bool InvalidatePublication(SqlNoteFeedReadTicket ticket)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(ticket);
        if (!ReferenceEquals(_active, ticket)) return false;
        _requiresResync = true;
        Retire();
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
        else if (result.State == SqlNoteFeedRefreshState.ReducePageSize)
            _pageSize = Math.Max(1, _pageSize / 2);
        // Rejecting an oversized page never advances its original cursor.
        _active = null;
        return true;
    }

    private void RequireOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Note feed publication must run on its owning thread.");
    }
}
