using System.Collections.Frozen;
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
    private readonly record struct CellKey(long Id, SqlPositionNumericField? Field, SqlProcurementField? Procurement = null);
    private sealed record Cell(SqlNoteWriteBaseline Identity, SqlScopedNumericCell? Number, SqlProcurementFieldOriginal? Procurement = null)
    {
        internal CellKey Key => new(Identity.PositionId, Number?.Field, Procurement?.Field);
        internal bool SameEvidence(Cell other) => Key == other.Key &&
            SqlPlainPositionRead.SameIdentity(Identity, other.Identity) &&
            (Procurement is not null ? Procurement.SameEvidence(other.Procurement!) :
                Number is null ? Identity.OriginalNote.Equals(other.Identity.OriginalNote) :
                Number.Value.Equals(other.Number!.Value) && Number.FormulaEvidence.Equals(other.Number.FormulaEvidence));
        internal static Cell From(SqlScopedNumericCell number) => new(number.Identity, number);
        internal static Cell From(SqlProcurementFieldOriginal original) => new(original.Identity, null, original);
    }
    private readonly Dictionary<CellKey, Cell> _originals;
    private readonly Dictionary<CellKey, EditTicket> _editors = [];
    private readonly Dictionary<CellKey, PendingWrite> _writes = [];
    // One exact last own acknowledged inverse per displayed cell. This is
    // deliberately not a document-wide undo stack or a fresh SQL rebase.
    private readonly Dictionary<CellKey, SaveOutcome> _history = [];
    // A companion changed by an own ACK is not a fresh displayed original
    // of another editor. Require its exact readback before another submission.
    private readonly HashSet<CellKey> _staleCompanions = [];
    private static readonly SqlProcurementField[] ProcurementFields = Enum.GetValues<SqlProcurementField>();
    private bool _publishing;
    private readonly SqlNoteFeedView _view;
    private readonly CellEditRecoveryLedger _recovery = new();
    private Task<SqlNoteFeedRefreshState?>? _read;
    private CancellationTokenSource? _readCancellation;
    private Task<SqlWriteExecutionResult>? _reconciliation;
    private bool _stopping;
    private bool _requiresBootstrap;
    private readonly FrozenDictionary<long, SqlPositionFeedFields>? _financialSelection;
    private SqlFinancialArticleSnapshot? _financialSnapshot;
    private bool _financialDirty;

    private SqlScopedNoteOwner(string cs, OrderedWriteGate order, SqlNoteFeedView view, SqlWriteFeedCursor cursor,
        string? schema32Nonce, Dictionary<CellKey, Cell> originals, SqlOwnedFinancialCells.Bootstrap? financial = null)
    {
        _connectionString = cs;
        _schema32Nonce = schema32Nonce;
        if (originals.Values.Any(o => o.Identity.Schema32Fixture != (schema32Nonce is not null)))
            throw new InvalidOperationException("Note owner bootstrap schema route mismatch.");
        _order = order;
        _originals = originals;
        _financialSnapshot = financial?.Snapshot;
        _financialSelection = financial?.Selection;
        _view = view;
        _publication = new(view, cursor);
        _queue = new(new SqlWriteQueueMode(_session, cursor.ProtocolEpoch,
            prepared => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString, prepared))));
    }

    /// <summary>Call on the UI dispatcher, with a live synchronization context.
    /// No legacy writer or full estimate snapshot is opened by this owner.</summary>
    public static Task<SqlScopedNoteOwner> OpenOwnedAsync(string connectionString, string nonce,
        long contractId, IEnumerable<long> rows, OrderedWriteGate order, CancellationToken token = default) =>
        OpenCoreAsync(connectionString, nonce, contractId, rows, order, schema32: false, SqlPositionFeedFields.Note, token);

    /// <summary>Explicit synthetic schema32 owner, never ordinary application startup.</summary>
    public static Task<SqlScopedNoteOwner> OpenOwnedSchema32Async(string connectionString, string nonce,
        long contractId, IEnumerable<long> rows, OrderedWriteGate order, CancellationToken token = default) =>
        OpenCoreAsync(connectionString, nonce, contractId, rows, order, schema32: true, SqlPositionFeedFields.Note, token);

    /// <summary>One isolated owner for note and six logical numeric fields.
    /// No new queue or polling loop per column.</summary>
    public static Task<SqlScopedNoteOwner> OpenOwnedSchema32CellsAsync(string connectionString, string nonce,
        long contractId, IEnumerable<long> rows, SqlPositionFeedFields fields, OrderedWriteGate order,
        CancellationToken token = default) =>
        OpenCoreAsync(connectionString, nonce, contractId, rows, order, schema32: true, fields, token);

    private static async Task<SqlScopedNoteOwner> OpenCoreAsync(string connectionString, string nonce,
        long contractId, IEnumerable<long> rows, OrderedWriteGate order, bool schema32, SqlPositionFeedFields fields, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (SynchronizationContext.Current is null)
            throw new InvalidOperationException("A UI synchronization context is required.");
        var thread = Environment.CurrentManagedThreadId;
        var bootstrap = schema32
            ? await SqlPositionFeedBootstrap.CaptureOwnedSchema32Async(connectionString, nonce, contractId, rows, fields, token)
            : await SqlPositionFeedBootstrap.CaptureOwnedNotesAsync(connectionString, nonce, contractId, rows, token);
        // Logical JSON tokens are extracted on a worker; no full formula maps
        // are retained by the UI owner after the initial projection.
        var originals = await Task.Run(() => bootstrap.Notes.Select(o => new Cell(o, null))
            .Concat(SqlScopedNumericCell.FromProjection(bootstrap.NumericOriginals, token).Select(Cell.From))
            .ToDictionary(o => o.Key), token);
        if (Environment.CurrentManagedThreadId != thread)
            throw new InvalidOperationException("Bootstrap must return to the owning UI thread.");
        token.ThrowIfCancellationRequested();
        return new(connectionString, order, bootstrap.View, bootstrap.Cursor, schema32 ? nonce : null, originals);
    }

    /// <summary>Existing procurement rows only; same session, FIFO, read
    /// slot, history and recovery. No new procurement row/directory creation.</summary>
    public static async Task<SqlScopedNoteOwner> OpenOwnedSchema32ProcurementAsync(string connectionString, string nonce,
        long contractId, IEnumerable<long> rows, SqlPositionFeedFields fields, OrderedWriteGate order,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (SynchronizationContext.Current is null)
            throw new InvalidOperationException("A UI synchronization context is required.");
        var thread = Environment.CurrentManagedThreadId;
        // A partial projection must include every companion group used by
        // its edits. Do not silently hide order/stage/source dependencies.
        if (fields == 0 || (fields & ~SqlPositionFeedFields.ProcurementAll) != 0 ||
            Enum.GetValues<SqlProcurementField>().Any(field =>
                (SqlProcurementFeedProjection.ProjectionGroup(field) & fields) != 0 &&
                (SqlProcurementFeedProjection.PendingMask(field) & ~fields) != 0))
            throw new ArgumentException("Procurement selection must include all projected companion groups.", nameof(fields));
        var bootstrap = await SqlProcurementFeedBootstrap.CaptureOwnedSchema32Async(connectionString, nonce, contractId, rows, fields, token);
        var originals = await Task.Run(() => bootstrap.Originals.Select(Cell.From).ToDictionary(o => o.Key), token);
        if (Environment.CurrentManagedThreadId != thread)
            throw new InvalidOperationException("Bootstrap must return to the owning UI thread.");
        token.ThrowIfCancellationRequested();
        return new(connectionString, order, bootstrap.View, bootstrap.Cursor, nonce, originals);
    }

    /// <summary>Isolated financial projection with up to 32 selected plain
    /// roots editable, full canonical amounts and one owner/queue/cursor.
    /// Procurement roots and grouped rows are not editable by this candidate.</summary>
    public static async Task<SqlScopedNoteOwner> OpenOwnedSchema32FinancialAsync(string connectionString, string nonce,
        int contractId, IEnumerable<long> selectedRows, SqlPositionFeedFields fields, OrderedWriteGate order,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (SynchronizationContext.Current is null)
            throw new InvalidOperationException("A UI synchronization context is required.");
        var thread = Environment.CurrentManagedThreadId;
        var bootstrap = await SqlOwnedFinancialCells.CaptureAsync(connectionString, nonce, contractId, selectedRows, fields, token);
        if (Environment.CurrentManagedThreadId != thread)
            throw new InvalidOperationException("Bootstrap must return to the owning UI thread.");
        token.ThrowIfCancellationRequested();
        var originals = bootstrap.Cells.Select(Cell.From).ToDictionary(o => o.Key);
        return new(connectionString, order, bootstrap.Snapshot.View, bootstrap.Snapshot.Cursor, nonce, originals, bootstrap);
    }

    /// <summary>The last coherent financial publication, not a local estimate.
    /// Check FinancialNeedsRefresh before representing it as confirmed current.</summary>
    public SqlFinancialArticleSnapshot DisplayedFinancialSnapshot
    {
        get { RequireOwner(); return _financialSnapshot ?? throw new InvalidOperationException("Not a financial owner."); }
    }

    public bool FinancialNeedsRefresh
    {
        get
        {
            RequireOwner();
            return _financialSnapshot is not null && (_financialDirty || _editors.Count != 0 || _requiresBootstrap || _queue.Blocked || _stopping);
        }
    }

    public sealed class EditTicket
    {
        public SqlNoteWriteBaseline Original { get; }
        public SqlScopedNumericCell? Numeric { get; }
        public SqlProcurementFieldOriginal? Procurement { get; }
        internal Guid? GroupId { get; }
        internal IDisposable Protection { get; }
        internal EditTicket(SqlNoteWriteBaseline original, IDisposable protection, SqlScopedNumericCell? numeric = null,
            SqlProcurementFieldOriginal? procurement = null, Guid? groupId = null)
        { Original = original; Protection = protection; Numeric = numeric; Procurement = procurement; GroupId = groupId; }
    }

    public sealed record SaveOutcome(bool Published, bool UnknownCommit, string? Error,
        SqlWriteIntent Intent, SqlWriteExecutionResult? Result, SqlNoteWriteHistoryCommand? Inverse)
    {
        internal SqlSchema32NoteCommand? Schema32Inverse { get; init; }
        internal SqlPurchasePriceKeyCommand? NumericInverse { get; init; }
        internal SqlProcurementFieldCommand? ProcurementInverse { get; init; }
        internal SqlMixedCellWriteCommand? MixedInverse { get; init; }
        public bool HasExactInverse => Inverse is not null || Schema32Inverse is not null || NumericInverse is not null ||
            ProcurementInverse is not null || MixedInverse is not null;
    }

    public sealed record RecoveryItem(CellEditRecoveryLedger.Attempt Input, SqlWriteIntent Intent, SaveOutcome Outcome);

    private sealed class PendingWrite(EditTicket[] edits, CellEditRecoveryLedger.Attempt input,
        ContractCellSaveQueue.ProtectedPositionSubmission submission, ISqlWriteAdapter adapter)
    {
        internal ISqlWriteAdapter Adapter { get; } = adapter;
        internal EditTicket[] Edits { get; } = edits;
        internal CellEditRecoveryLedger.Attempt Input { get; } = input;
        internal ContractCellSaveQueue.ProtectedPositionSubmission Submission { get; } = submission;
        internal Task<SaveOutcome>? Task { get; set; }
        internal SaveOutcome? Outcome { get; set; }
    }

    public IReadOnlyList<SqlNoteWriteBaseline> DisplayedOriginals()
    {
        RequireOwner();
        return _originals.Values.Where(o => o.Number is null && o.Procurement is null).Select(o => o.Identity).OrderBy(o => o.PositionId).ToArray();
    }

    public IReadOnlyList<SqlScopedNumericCell> DisplayedNumericCells()
    {
        RequireOwner();
        return _originals.Values.Where(o => o.Number is not null).Select(o => o.Number!)
            .OrderBy(o => o.PositionId).ThenBy(o => o.Field).ToArray();
    }

    public IReadOnlyList<SqlProcurementFieldOriginal> DisplayedProcurementCells()
    {
        RequireOwner();
        return _originals.Values.Where(o => o.Procurement is not null).Select(o => o.Procurement!)
            .OrderBy(o => o.PositionId).ThenBy(o => o.Field).ToArray();
    }

    public bool CanEditProcurement(long positionId, SqlProcurementField field) => CanEditCell(new(positionId, null, field));

    public bool CanEdit(long positionId) => CanEditCell(new(positionId, null));
    public bool CanEditNumeric(long positionId, SqlPositionNumericField field) => CanEditCell(new(positionId, field));

    private bool CanEditCell(CellKey key)
    {
        RequireOwner();
        return !_stopping && !_requiresBootstrap && !_queue.Blocked &&
            _originals.ContainsKey(key) && !_editors.ContainsKey(key) && !_writes.ContainsKey(key) &&
            !_staleCompanions.Contains(key) && !HasOverlappingProcurementInput(key);
    }

    private SqlPositionFeedFields ProcurementMask(SqlProcurementField field) =>
        SqlProcurementFeedProjection.PendingMask(field) & _view.Fields;

    private bool HasOverlappingProcurementInput(CellKey key)
    {
        if (key.Procurement is not { } field) return false;
        var mask = ProcurementMask(field);
        // Only seven sibling keys of this exact row; no global walk of the
        // pending queue when controls ask whether a cell may begin editing.
        foreach (var otherField in ProcurementFields)
        {
            if ((mask & ProcurementMask(otherField)) == 0) continue;
            var other = new CellKey(key.Id, null, otherField);
            if (_editors.ContainsKey(other) || _writes.ContainsKey(other)) return true;
        }
        return false;
    }

    public bool HasActiveEditor { get { RequireOwner(); return _editors.Count != 0; } }
    public bool HasUnresolvedInput { get { RequireOwner(); return _writes.Count != 0; } }
    public bool RequiresNewBootstrap { get { RequireOwner(); return _requiresBootstrap || _queue.Blocked; } }

    public EditTicket BeginEdit(long positionId) => BeginCell(new(positionId, null));
    public EditTicket BeginNumericEdit(long positionId, SqlPositionNumericField field) => BeginCell(new(positionId, field));

    public EditTicket BeginProcurementEdit(long positionId, SqlProcurementField field) => BeginCell(new(positionId, null, field));

    private EditTicket BeginCell(CellKey key, Guid? groupId = null)
    {
        RequireOwner();
        RequireNotPublishing();
        if (!CanEditCell(key)) throw new InvalidOperationException("This cell cannot begin editing.");
        var cell = _originals[key];
        var mask = key.Procurement is { } procurement ? ProcurementMask(procurement) :
            key.Field is { } field ? SqlPositionFeedProjection.GroupFor(SqlPositionNumericPolicy.Column(field)) : SqlPositionFeedFields.Note;
        var protection = _financialSnapshot is null
            ? _publication.AcquirePending(key.Id, mask)
            : _publication.AcquireFinancialRowPending(key.Id);
        var edit = new EditTicket(cell.Identity, protection, cell.Number, cell.Procurement, groupId);
        _editors.Add(key, edit);
        return edit;
    }

    public void CancelEdit(EditTicket edit)
    {
        RequireEdit(edit);
        if (edit.GroupId is not null) throw new InvalidOperationException("Cancel the complete group.");
        CancelEditCore(edit);
    }

    private void CancelEditCore(EditTicket edit)
    {
        RequireEdit(edit);
        _editors.Remove(Key(edit));
        edit.Protection.Dispose();
    }

    public void CancelProcurementGroupEdit(IReadOnlyList<EditTicket> edits) => CancelGroupEdit(edits);

    public void CancelGroupEdit(IReadOnlyList<EditTicket> edits)
    {
        var group = RequireGroupTickets(edits, homogeneous: false);
        foreach (var edit in group) CancelEditCore(edit);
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
        if (edit.Numeric is not null || edit.Procurement is not null || edit.GroupId is not null)
            throw new ArgumentException("Use the matching field or group save for this editor.", nameof(edit));
        var original = edit.Original;
        var schema32Command = _schema32Nonce is null ? null :
            SqlSchema32NoteCommand.Create(_schema32Nonce, original, Guid.NewGuid(), _session, rawInput);
        var intent = schema32Command?.Intent ?? original.CreateIntent(Guid.NewGuid(), _session, rawInput);
        var command = SqlWriteExecutor.Prepare(intent, (ISqlWriteAdapter?)schema32Command ?? new SqlNoteWriteAdapter(original));
        return Submit(edit, rawInput, command, cell => publish(cell.Identity));
    }

    public Task<SaveOutcome> SaveNumericAsync(EditTicket edit, string rawInput, Action<SqlScopedNumericCell> publish)
    {
        RequireEdit(edit);
        ArgumentNullException.ThrowIfNull(rawInput);
        ArgumentNullException.ThrowIfNull(publish);
        if (_stopping || _requiresBootstrap || _schema32Nonce is null || edit.GroupId is not null || edit.Numeric is not { } numeric)
            throw new InvalidOperationException("Exact active owned numeric editor required.");
        var adapter = SqlPurchasePriceKeyCommand.CreateOwnedLogical(_schema32Nonce, numeric, Guid.NewGuid(), _session, rawInput);
        return Submit(edit, rawInput, SqlWriteExecutor.Prepare(adapter.Intent, adapter), cell => publish(cell.Number!));
    }

    public Task<SaveOutcome> SaveProcurementAsync(EditTicket edit, string rawInput, DateTime inputDay,
        Action<SqlProcurementFieldOriginal> publish)
    {
        RequireEdit(edit);
        ArgumentNullException.ThrowIfNull(rawInput);
        ArgumentNullException.ThrowIfNull(publish);
        if (_stopping || _requiresBootstrap || _schema32Nonce is null || edit.GroupId is not null ||
            edit.Procurement is not { } original)
            throw new InvalidOperationException("Exact active owned procurement editor required.");
        var adapter = SqlProcurementFieldCommand.CreateOwnedSchema32(_schema32Nonce, original, Guid.NewGuid(), _session, rawInput, inputDay);
        return Submit(edit, rawInput, SqlWriteExecutor.Prepare(adapter.Intent, adapter), cell => publish(cell.Procurement!));
    }

    public Task<SaveOutcome> AssignSupplierAsync(EditTicket edit, SqlSupplierChoice? choice,
        Action<SqlProcurementFieldOriginal> publish)
    {
        RequireEdit(edit);
        ArgumentNullException.ThrowIfNull(publish);
        if (_stopping || _requiresBootstrap || _schema32Nonce is null ||
            edit.GroupId is not null || edit.Procurement is not { Field: SqlProcurementField.Supplier } original)
            throw new InvalidOperationException("Exact active supplier editor required.");
        var adapter = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(_schema32Nonce, [original],
            Guid.NewGuid(), _session, choice, Guid.NewGuid());
        return Submit(edit, choice?.Name ?? "", SqlWriteExecutor.Prepare(adapter.Intent, adapter), cell => publish(cell.Procurement!));
    }

    // A group retains every original from edit start. One queue admission,
    // one receipt, one recovery record and one indivisible local inverse.
    public IReadOnlyList<EditTicket> BeginProcurementGroupEdit(IEnumerable<long> positions, SqlProcurementField field) =>
        BeginSelectedGroup(positions, null, field);

    public IReadOnlyList<EditTicket> BeginNumericGroupEdit(IEnumerable<long> positions, SqlPositionNumericField field) =>
        BeginSelectedGroup(positions, field, null);

    public IReadOnlyList<EditTicket> BeginNoteGroupEdit(IEnumerable<long> positions) =>
        BeginSelectedGroup(positions, null, null);

    /// <summary>One atomic displayed group of different direct fields.
    /// First owner route: distinct existing rows, notes and logical numbers only.</summary>
    public IReadOnlyList<EditTicket> BeginMixedGroupEdit(
        IEnumerable<(long PositionId, SqlPositionNumericField? Field)> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        return BeginMixedGroupCore(cells.Select(cell => new CellKey(cell.PositionId, cell.Field)));
    }

    /// <summary>Atomic group of different existing procurement fields on distinct rows.
    /// Supplier selection uses its dedicated captured-choice command.</summary>
    public IReadOnlyList<EditTicket> BeginMixedProcurementGroupEdit(
        IEnumerable<(long PositionId, SqlProcurementField Field)> cells)
    {
        ArgumentNullException.ThrowIfNull(cells);
        return BeginMixedGroupCore(cells.Select(cell => new CellKey(cell.PositionId, null, cell.Field)));
    }

    private EditTicket[] BeginMixedGroupCore(IEnumerable<CellKey> cells)
    {
        RequireOwner();
        if (_schema32Nonce is null) throw new InvalidOperationException("Explicit owned schema32 group required.");
        var keys = cells.Take(SqlMixedCellWriteCommand.MaxCells + 1).ToArray();
        if (keys.Length is < 2 or > SqlMixedCellWriteCommand.MaxCells ||
            keys.Select(k => k.Id).Distinct().Count() != keys.Length ||
            keys.Select(k => (k.Field, k.Procurement)).Distinct().Count() < 2 ||
            keys.Any(k => k.Procurement == SqlProcurementField.Supplier))
            throw new ArgumentException("Mixed group requires distinct rows and at least two direct field kinds without supplier selection.");
        return BeginGroup(keys);
    }

    public Task<SaveOutcome> SaveMixedGroupAsync(IReadOnlyList<EditTicket> edits,
        IReadOnlyDictionary<long, string> inputs,
        Action<IReadOnlyList<SqlNoteWriteBaseline>, IReadOnlyList<SqlScopedNumericCell>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        return SaveMixedGroupCore(edits, inputs, null, cells => PublishMixed(cells, publish));
    }

    public Task<SaveOutcome> SaveMixedProcurementGroupAsync(IReadOnlyList<EditTicket> edits,
        IReadOnlyDictionary<long, string> inputs, DateTime inputDay,
        Action<IReadOnlyList<SqlProcurementFieldOriginal>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        return SaveMixedGroupCore(edits, inputs, inputDay,
            cells => publish(cells.Select(cell => cell.Procurement!).ToArray()));
    }

    private Task<SaveOutcome> SaveMixedGroupCore(IReadOnlyList<EditTicket> edits,
        IReadOnlyDictionary<long, string> inputs, DateTime? procurementInputDay, Action<IReadOnlyList<Cell>> publish)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(inputs);
        if (_stopping || _requiresBootstrap || _schema32Nonce is null)
            throw new InvalidOperationException("Exact active owned mixed group required.");
        var group = RequireGroupTickets(edits, homogeneous: false);
        if (group.Any(e => (e.Procurement is not null) != procurementInputDay.HasValue ||
                e.Procurement?.Field == SqlProcurementField.Supplier) ||
            group.Select(e => (e.Numeric?.Field, e.Procurement?.Field)).Distinct().Count() < 2)
            throw new ArgumentException("Mixed group does not match the displayed domain.");
        // Freeze both the command and recovery input from the same bounded raw map.
        if (inputs.Count != group.Length || group.Any(edit => !inputs.ContainsKey(edit.Original.PositionId)))
            throw new ArgumentException("Exact input for each displayed cell required.", nameof(inputs));
        var raw = group.ToDictionary(edit => edit.Original.PositionId, edit => inputs[edit.Original.PositionId]);
        var operation = Guid.NewGuid();
        var groupId = group[0].GroupId!.Value;
        var adapter = procurementInputDay is { } day
            ? SqlMixedCellWriteCommand.CreateOwnedSchema32(_schema32Nonce, operation, _session, groupId,
                procurements: group.Select(e => new SqlMixedCellWriteCommand.ProcurementEdit(e.Procurement!, raw[e.Original.PositionId])),
                inputDay: day)
            : SqlMixedCellWriteCommand.CreateOwnedLogical(_schema32Nonce, operation, _session, groupId,
                group.Where(e => e.Numeric is null).Select(e => e.Original).ToArray(),
                group.Where(e => e.Numeric is not null).Select(e => e.Numeric!).ToArray(), raw);
        return SubmitGroup(group, System.Text.Json.JsonSerializer.Serialize(raw),
            SqlWriteExecutor.Prepare(adapter.Intent, adapter), publish);
    }

    private static void PublishMixed(IReadOnlyList<Cell> cells,
        Action<IReadOnlyList<SqlNoteWriteBaseline>, IReadOnlyList<SqlScopedNumericCell>> publish) =>
        publish(cells.Where(c => c.Number is null).Select(c => c.Identity).ToArray(),
            cells.Where(c => c.Number is not null).Select(c => c.Number!).ToArray());

    private EditTicket[] BeginSelectedGroup(IEnumerable<long> positions, SqlPositionNumericField? number,
        SqlProcurementField? procurement)
    {
        RequireOwner();
        if (_schema32Nonce is null) throw new InvalidOperationException("Explicit owned schema32 group required.");
        ArgumentNullException.ThrowIfNull(positions);
        var ids = positions.Take(SqlNoteWriteBatchAdapter.MaxPositions + 1).ToArray();
        if (ids.Length is < 2 or > SqlNoteWriteBatchAdapter.MaxPositions ||
            ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Two to 32 distinct existing positions required.", nameof(positions));
        return BeginGroup(ids.Select(id => new CellKey(id, number, procurement)).ToArray());
    }

    private EditTicket[] BeginGroup(CellKey[] keys)
    {
        if (keys.Any(key => !CanEditCell(key)))
            throw new InvalidOperationException("A selected cell cannot begin editing.");
        var edits = new List<EditTicket>(keys.Length);
        Guid? groupId = keys.Length > 1 ? Guid.NewGuid() : null;
        try
        {
            foreach (var key in keys) edits.Add(BeginCell(key, groupId));
            return edits.ToArray();
        }
        catch
        {
            foreach (var edit in edits) CancelEditCore(edit);
            throw;
        }
    }

    public Task<SaveOutcome> SaveProcurementGroupAsync(IReadOnlyList<EditTicket> edits, string rawInput,
        DateTime inputDay, Action<IReadOnlyList<SqlProcurementFieldOriginal>> publish)
    {
        ArgumentNullException.ThrowIfNull(rawInput);
        ArgumentNullException.ThrowIfNull(publish);
        var group = RequireProcurementGroup(edits);
        var originals = group.Select(e => e.Procurement!).ToArray();
        var adapter = SqlProcurementFieldCommand.CreateOwnedSchema32Group(_schema32Nonce!, originals,
            Guid.NewGuid(), _session, originals.ToDictionary(o => o.PositionId, _ => rawInput), inputDay, group[0].GroupId!.Value);
        return SubmitGroup(group, rawInput, SqlWriteExecutor.Prepare(adapter.Intent, adapter),
            cells => publish(cells.Select(cell => cell.Procurement!).ToArray()));
    }

    public Task<SaveOutcome> AssignProcurementGroupSupplierAsync(IReadOnlyList<EditTicket> edits, SqlSupplierChoice? choice,
        Action<IReadOnlyList<SqlProcurementFieldOriginal>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        var group = RequireProcurementGroup(edits);
        var originals = group.Select(e => e.Procurement!).ToArray();
        var adapter = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(_schema32Nonce!, originals,
            Guid.NewGuid(), _session, choice, group[0].GroupId!.Value);
        return SubmitGroup(group, choice?.Name ?? "", SqlWriteExecutor.Prepare(adapter.Intent, adapter),
            cells => publish(cells.Select(cell => cell.Procurement!).ToArray()));
    }

    public Task<SaveOutcome> SaveNumericGroupAsync(IReadOnlyList<EditTicket> edits, string rawInput,
        Action<IReadOnlyList<SqlScopedNumericCell>> publish)
    {
        ArgumentNullException.ThrowIfNull(rawInput);
        ArgumentNullException.ThrowIfNull(publish);
        var group = RequireOwnedGroup(edits);
        if (group[0].Numeric is null) throw new ArgumentException("Numeric group required.");
        var originals = group.Select(e => e.Numeric!).ToArray();
        var adapter = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(_schema32Nonce!, originals,
            Guid.NewGuid(), _session, originals.ToDictionary(o => o.PositionId, _ => rawInput), group[0].GroupId!.Value);
        return SubmitGroup(group, rawInput, SqlWriteExecutor.Prepare(adapter.Intent, adapter),
            cells => publish(cells.Select(cell => cell.Number!).ToArray()));
    }

    public Task<SaveOutcome> SaveNoteGroupAsync(IReadOnlyList<EditTicket> edits, string rawInput,
        Action<IReadOnlyList<SqlNoteWriteBaseline>> publish)
    {
        ArgumentNullException.ThrowIfNull(rawInput);
        ArgumentNullException.ThrowIfNull(publish);
        var group = RequireOwnedGroup(edits);
        if (group[0].Numeric is not null || group[0].Procurement is not null)
            throw new ArgumentException("Note group required.");
        var originals = group.Select(e => e.Original).ToArray();
        var adapter = SqlSchema32NoteCommand.CreateGroup(_schema32Nonce!, originals,
            Guid.NewGuid(), _session, originals.ToDictionary(o => o.PositionId, _ => rawInput), group[0].GroupId!.Value);
        return SubmitGroup(group, rawInput, SqlWriteExecutor.Prepare(adapter.Intent, adapter),
            cells => publish(cells.Select(cell => cell.Identity).ToArray()));
    }

    private EditTicket[] RequireProcurementGroup(IReadOnlyList<EditTicket> edits)
    {
        var group = RequireOwnedGroup(edits);
        if (group[0].Procurement is null) throw new ArgumentException("Procurement group required.");
        return group;
    }

    private EditTicket[] RequireOwnedGroup(IReadOnlyList<EditTicket> edits)
    {
        RequireOwner();
        if (_stopping || _requiresBootstrap || _schema32Nonce is null)
            throw new InvalidOperationException("Exact active owned group required.");
        return RequireGroupTickets(edits);
    }

    private EditTicket[] RequireGroupTickets(IReadOnlyList<EditTicket> edits, bool homogeneous = true)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(edits);
        if (edits.Count is < 2 or > SqlProcurementFieldCommand.MaxPositions)
            throw new ArgumentException("Exact bounded group required.", nameof(edits));
        var group = edits.ToArray();
        foreach (var edit in group) RequireEdit(edit);
        var groupId = group[0].GroupId;
        if (groupId is null || group.Any(e => e.GroupId != groupId) ||
            group.Select(e => e.Original.PositionId).Distinct().Count() != group.Length ||
            (homogeneous && group.Select(e => (e.Numeric?.Field, e.Procurement?.Field)).Distinct().Count() != 1) ||
            _editors.Values.Count(e => e.GroupId == groupId) != group.Length)
            throw new ArgumentException("The entire original group is required.", nameof(edits));
        return group;
    }

    private static CellKey[] HistoryKeys(SaveOutcome previous) => previous.MixedInverse is { } mixed
        ? mixed.OwnedLogicalKeys().Select(key => new CellKey(key.Id, key.Field, key.Procurement)).ToArray()
        : previous.ProcurementInverse is { } procurement
        ? procurement.PositionIds.Select(id => new CellKey(id, null, procurement.Field)).ToArray()
        : previous.NumericInverse is { } numeric
            ? numeric.PositionIds.Select(id => new CellKey(id, numeric.Field)).ToArray()
            : previous.Intent.Changes.Select(c => new CellKey(c.Target.Id, null)).Distinct().ToArray();

    private void InvalidateHistory(CellKey key)
    {
        if (!_history.Remove(key, out var previous)) return;
        foreach (var member in HistoryKeys(previous))
            if (_history.TryGetValue(member, out var latest) && ReferenceEquals(latest, previous))
                _history.Remove(member);
    }

    public bool CanApplyInverse(SaveOutcome previous)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(previous);
        if (!previous.Published || previous.Intent.ClientSessionId != _session ||
            !previous.HasExactInverse)
            return false;
        if (previous.Result is not { } result || !SqlWriteReceipt.IsConfirmed(_session, previous.Intent, result))
            return false;
        foreach (var key in HistoryKeys(previous))
        {
            if (!CanEditCell(key) || !_history.TryGetValue(key, out var latest) || !ReferenceEquals(latest, previous))
                return false;
            var cell = _originals[key];
            if (cell.Procurement is { } procurement)
            {
                var changes = result.Receipt!.Changes.Where(change => change.Target.Entity == SqlWriteEntity.Procurement &&
                    change.Target.Id == procurement.ProcurementId).ToArray();
                if (changes.Length != (procurement.Companion is null ? 1 : 2) ||
                    changes.Any(change => !change.After.Equals(
                        change.Target.Field == SqlProcurementFieldPolicy.Column(procurement.Field) ? procurement.Value : procurement.Companion)))
                    return false;
            }
            else if (cell.Number is { } numeric)
            {
                var changes = result.Receipt!.Changes.Where(change => change.Target.Entity == SqlWriteEntity.Position &&
                    change.Target.Id == key.Id).ToArray();
                if (changes.Length != (SqlPositionNumericPolicy.HasFormula(numeric.Field) ? 2 : 1) ||
                    changes.Any(change => !change.After.Equals(
                        change.Target.Field == SqlPositionNumericPolicy.Column(numeric.Field) ? numeric.Value : numeric.FormulaEvidence)))
                    return false;
            }
            else
            {
                var changes = result.Receipt!.Changes.Where(change => change.Target.Entity == SqlWriteEntity.Position &&
                    change.Target.Id == key.Id && change.Target.Field == "note").ToArray();
                if (changes.Length != 1 || !cell.Identity.OriginalNote.Equals(changes[0].After)) return false;
            }
        }
        return true;
    }

    /// <summary>Execute the exact last own inverse through the same protected
    /// FIFO; successful inverse returns its opposite (redo). Never rebase.
    /// A peer change not yet displayed still fails the SQL original check.</summary>
    public Task<SaveOutcome> ApplyInverseAsync(SaveOutcome previous, Action<SqlNoteWriteBaseline> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.NumericInverse is not null || previous.ProcurementInverse is not null || HistoryKeys(previous).Length != 1)
            throw new ArgumentException("Use the matching single inverse for this receipt.");
        return ApplyInverseCore(previous, cells => publish(cells.Single().Identity));
    }

    public Task<SaveOutcome> ApplyNumericInverseAsync(SaveOutcome previous, Action<SqlScopedNumericCell> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.NumericInverse is null || HistoryKeys(previous).Length != 1)
            throw new ArgumentException("Exact single numeric inverse required.");
        return ApplyInverseCore(previous, cells => publish(cells.Single().Number!));
    }

    public Task<SaveOutcome> ApplyNumericGroupInverseAsync(SaveOutcome previous, Action<IReadOnlyList<SqlScopedNumericCell>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.NumericInverse is null || HistoryKeys(previous).Length < 2)
            throw new ArgumentException("Exact numeric group inverse required.");
        return ApplyInverseCore(previous, cells => publish(cells.Select(cell => cell.Number!).ToArray()));
    }

    public Task<SaveOutcome> ApplyNoteGroupInverseAsync(SaveOutcome previous, Action<IReadOnlyList<SqlNoteWriteBaseline>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.Schema32Inverse is null || HistoryKeys(previous).Length < 2)
            throw new ArgumentException("Exact note group inverse required.");
        return ApplyInverseCore(previous, cells => publish(cells.Select(cell => cell.Identity).ToArray()));
    }

    public Task<SaveOutcome> ApplyProcurementInverseAsync(SaveOutcome previous, Action<SqlProcurementFieldOriginal> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.ProcurementInverse is null || HistoryKeys(previous).Length != 1)
            throw new ArgumentException("Exact single procurement inverse required.");
        return ApplyInverseCore(previous, cells => publish(cells.Single().Procurement!));
    }

    public Task<SaveOutcome> ApplyProcurementGroupInverseAsync(SaveOutcome previous,
        Action<IReadOnlyList<SqlProcurementFieldOriginal>> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.ProcurementInverse is null || HistoryKeys(previous).Length < 2)
            throw new ArgumentException("Exact procurement group inverse required.");
        return ApplyInverseCore(previous, cells => publish(cells.Select(cell => cell.Procurement!).ToArray()));
    }

    public Task<SaveOutcome> ApplyMixedGroupInverseAsync(SaveOutcome previous,
        Action<IReadOnlyList<SqlNoteWriteBaseline>, IReadOnlyList<SqlScopedNumericCell>> publish)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(publish);
        if (previous.MixedInverse is null || HistoryKeys(previous).Any(key => key.Procurement is not null))
            throw new ArgumentException("Exact mixed note/numeric inverse required.");
        return ApplyInverseCore(previous, cells => PublishMixed(cells, publish));
    }

    public Task<SaveOutcome> ApplyMixedProcurementGroupInverseAsync(SaveOutcome previous,
        Action<IReadOnlyList<SqlProcurementFieldOriginal>> publish)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(publish);
        if (previous.MixedInverse is null || HistoryKeys(previous).Any(key => key.Procurement is null))
            throw new ArgumentException("Exact mixed procurement inverse required.");
        return ApplyInverseCore(previous, cells => publish(cells.Select(cell => cell.Procurement!).ToArray()));
    }

    private Task<SaveOutcome> ApplyInverseCore(SaveOutcome previous, Action<IReadOnlyList<Cell>> publish)
    {
        RequireOwner();
        if (!CanApplyInverse(previous))
            throw new InvalidOperationException("The exact last own cell inverse is not available.");
        ISqlWriteAdapter adapter;
        SqlWriteIntent intent;
        if (_schema32Nonce is not null && previous.MixedInverse is { } mixed && mixed.FixtureNonce == _schema32Nonce)
        {
            adapter = mixed; intent = mixed.Intent;
        }
        else if (_schema32Nonce is not null && previous.ProcurementInverse is { } procurement && procurement.FixtureNonce == _schema32Nonce)
        {
            adapter = procurement; intent = procurement.Intent;
        }
        else if (_schema32Nonce is not null && previous.NumericInverse is { } number && number.FixtureNonce == _schema32Nonce)
        {
            adapter = number; intent = number.Intent;
        }
        else if (_schema32Nonce is not null && previous.Schema32Inverse is { } fixture &&
            fixture.Nonce == _schema32Nonce)
        {
            adapter = fixture; intent = fixture.Intent;
        }
        else if (_schema32Nonce is null && previous.Inverse is { } ordinary)
        {
            adapter = ordinary; intent = ordinary.Intent;
        }
        else throw new InvalidOperationException("Inverse belongs to a different schema route.");
        var command = SqlWriteExecutor.Prepare(intent, adapter);
        var keys = HistoryKeys(previous);
        string Raw(CellKey key)
        {
            if (previous.ProcurementInverse is { } proc) return proc.DesiredInput(key.Id);
            if (previous.MixedInverse is { } mixedProcurement && key.Procurement is { } procurementField)
                return mixedProcurement.DesiredProcurementInput(key.Id, procurementField);
            var changes = intent.Changes.Where(c => c.Target.Entity == SqlWriteEntity.Position && c.Target.Id == key.Id).ToArray();
            return key.Field is { } field
                ? SqlScopedNumericCell.DisplayEvidence(changes.Single(c => c.Target.Field == SqlPositionNumericPolicy.Column(field)).Desired,
                    changes.FirstOrDefault(c => c.Target.Field.StartsWith("formula_", StringComparison.Ordinal))?.Desired)
                : (string?)changes.Single().Desired.Value ?? "";
        }
        var raw = keys.Length == 1 ? Raw(keys[0]) :
            System.Text.Json.JsonSerializer.Serialize(keys.ToDictionary(k => k.Id, Raw));
        var edits = BeginGroup(keys);
        try { return SubmitGroup(edits, raw, command, publish); }
        catch
        {
            foreach (var edit in edits)
                if (_editors.TryGetValue(Key(edit), out var current) && ReferenceEquals(current, edit))
                    CancelEditCore(edit);
            throw;
        }
    }

    private static CellKey Key(EditTicket edit) => new(edit.Original.PositionId, edit.Numeric?.Field, edit.Procurement?.Field);

    private Task<SaveOutcome> Submit(EditTicket edit, string rawInput, SqlWritePreparedCommand command,
        Action<Cell> publish) => SubmitGroup([edit], rawInput, command, cells => publish(cells.Single()));

    private Task<SaveOutcome> SubmitGroup(EditTicket[] edits, string rawInput, SqlWritePreparedCommand command,
        Action<IReadOnlyList<Cell>> publish)
    {
        var keys = edits.Select(Key).ToArray();
        var key = keys[0];
        var input = _recovery.Begin(keys.Select(k => k.Id).ToArray(),
            command.Adapter is SqlMixedCellWriteCommand ? "mixed_existing_cells" :
            key.Procurement is { } pf ? SqlProcurementFieldPolicy.Column(pf) :
            key.Field is { } field ? SqlPositionNumericPolicy.Column(field) : "note", rawInput, "");
        var submission = _queue.EnqueueProtected(command, _order, _publication);
        if (_financialSnapshot is not null) _financialDirty = true;
        var pending = new PendingWrite(edits, input, submission, command.Adapter);
        foreach (var edit in edits)
        {
            var k = Key(edit);
            _writes.Add(k, pending);
            InvalidateHistory(k); // consume the entire previous undo unit, never replay part of it
            _editors.Remove(k);
            edit.Protection.Dispose(); // queued protection was acquired first
        }
        return pending.Task = CompleteAsync(pending, publish);
    }

    private async Task<SaveOutcome> CompleteAsync(PendingWrite pending, Action<IReadOnlyList<Cell>> publish)
    {
        var intent = pending.Submission.Intent;
        var receipt = await pending.Submission.Completion;
        RequireOwner();
        var original = pending.Edits[0].Original;
        var keys = pending.Edits.Select(Key).ToArray();
        var unknown = receipt.RequiresScopedReconciliation(_session, intent);
        if (unknown || !receipt.Saved || receipt.ScopedResult is not { } result)
            return Retain(pending, unknown,
                receipt.Error ?? "SQL receipt was not confirmed.", receipt.ScopedResult);

        try
        {
            // No second SQL read and no publication after detach/close.
            if (_stopping || _requiresBootstrap || pending.Edits.Any(edit =>
                !ReferenceEquals(_originals[Key(edit)].Identity, edit.Original) ||
                !ReferenceEquals(_originals[Key(edit)].Number, edit.Numeric) ||
                !ReferenceEquals(_originals[Key(edit)].Procurement, edit.Procurement)))
                throw new InvalidOperationException("Confirmed receipt requires a new owner bootstrap.");
            Cell[] AdvanceMixed(SqlMixedCellWriteCommand mixed)
            {
                var advanced = mixed.AdvanceOwnedLogical(_session, result);
                return advanced.Notes.Select(note => new Cell(note, null))
                    .Concat(advanced.Numbers.Select(Cell.From)).Concat(advanced.Procurements.Select(Cell.From)).ToArray();
            }
            Cell[] next = pending.Adapter switch
            {
                SqlMixedCellWriteCommand mixed => AdvanceMixed(mixed),
                SqlProcurementFieldCommand procurement => procurement.AdvanceConfirmed(_session, result).Select(Cell.From).ToArray(),
                SqlPurchasePriceKeyCommand numeric => numeric.AdvanceOwnedLogicalCells(_session, result).Select(Cell.From).ToArray(),
                SqlSchema32NoteCommand fixture => fixture.AdvanceConfirmed(result).Select(o => new Cell(o, null)).ToArray(),
                SqlNoteWriteHistoryCommand history => history.AdvanceConfirmed(result).Select(o => new Cell(o, null)).ToArray(),
                _ => [new Cell(original.AdvanceConfirmed(intent, result), null)]
            };
            if (next.Length != keys.Length || !next.Select(cell => cell.Key).ToHashSet().SetEquals(keys))
                throw new InvalidOperationException("Confirmed receipt changed the editor selection.");
            SqlNoteWriteHistoryCommand? inverse = null;
            SqlSchema32NoteCommand? fixtureInverse = null;
            SqlPurchasePriceKeyCommand? numericInverse = null;
            SqlProcurementFieldCommand? procurementInverse = null;
            SqlMixedCellWriteCommand? mixedInverse = null;
            if (result.Receipt!.Changes.Any(c => !c.Before.Equals(c.After)))
            {
                if (pending.Adapter is SqlMixedCellWriteCommand mixed)
                    mixedInverse = mixed.CreateInverse(_session, result, Guid.NewGuid());
                else if (pending.Adapter is SqlProcurementFieldCommand procurement)
                    procurementInverse = procurement.CreateInverse(_session, result, Guid.NewGuid());
                else if (pending.Adapter is SqlPurchasePriceKeyCommand numeric)
                    numericInverse = numeric.CreateInverse(_session, result, Guid.NewGuid());
                else if (pending.Adapter is SqlSchema32NoteCommand schema32)
                    fixtureInverse = schema32.CreateInverse(_session, result, Guid.NewGuid());
                else
                    inverse = SqlNoteWriteHistoryCommand.CreateInverse(_session, [original], intent, result, Guid.NewGuid());
            }
            _publication.Retire();
            foreach (var cell in next)
            {
                if (cell.Procurement is not { } procurement) continue;
                var changed = result.Receipt!.Changes.Where(change => change.Target.Entity == SqlWriteEntity.Procurement &&
                        change.Target.Id == procurement.ProcurementId && !change.Before.Equals(change.After))
                    .Aggregate((SqlPositionFeedFields)0, (mask, change) => mask | SqlProcurementFeedProjection.GroupFor(change.Target.Field));
                foreach (var field in ProcurementFields)
                {
                    var sibling = new CellKey(cell.Key.Id, null, field);
                    if (sibling == cell.Key || !_originals.ContainsKey(sibling) ||
                        (SqlProcurementFeedProjection.ProjectionGroup(field) & changed) == 0) continue;
                    _staleCompanions.Add(sibling);
                    InvalidateHistory(sibling);
                }
            }
            _publishing = true;
            try { publish(next); }
            finally { _publishing = false; }
            if (_stopping || _requiresBootstrap)
                throw new InvalidOperationException("Owner changed while publishing the receipt.");
            foreach (var cell in next) _originals[cell.Key] = cell;
            pending.Submission.ReleaseAfterOwnerResolution();
            var outcome = new SaveOutcome(true, false, null, intent, result, inverse)
                { Schema32Inverse = fixtureInverse, NumericInverse = numericInverse,
                    ProcurementInverse = procurementInverse, MixedInverse = mixedInverse };
            foreach (var key in keys)
            {
                _writes.Remove(key);
                if (outcome.HasExactInverse) _history[key] = outcome;
            }
            return outcome;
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
        // The existing ledger allocates the input/sequence; _writes already
        // retains the recovery evidence (including the exact SQL outcome).
        return pending.Outcome = new(false, unknown, error, pending.Submission.Intent, result, null);
    }

    public IReadOnlyList<RecoveryItem> Recovery()
    {
        RequireOwner();
        return _writes.Values.Distinct().Where(w => w.Outcome is not null)
            .Select(w => new RecoveryItem(w.Input, w.Submission.Intent, w.Outcome!))
            .OrderBy(w => w.Input.Sequence).ToArray();
    }

    // A closed owner cannot publish or accept more writes. It may still
    // reconcile a retained operation, once every in-flight task has settled.
    private bool IsDrained => _queue.PendingCount == 0 &&
        _read is not { IsCompleted: false } && _reconciliation is not { IsCompleted: false } &&
        _writes.Values.All(write => write.Task is { IsCompletedSuccessfully: true } && write.Outcome is not null);

    /// <summary>After detach, acknowledge the exact recovery snapshot only
    /// after its input has been copied/handed off or explicitly discarded.
    /// No reopen, replay or history reconstruction. Unknown COMMIT must first
    /// be reconciled, and the replacement editor must bootstrap from SQL.</summary>
    public void AcknowledgeRecovery(IReadOnlyList<RecoveryItem> observed)
    {
        RequireOwner();
        RequireNotPublishing();
        ArgumentNullException.ThrowIfNull(observed);
        if (!_stopping || !IsDrained || _editors.Count != 0)
            throw new InvalidOperationException("Close and drain the old owner before acknowledging recovery.");
        var pending = _writes.Values.Distinct().OrderBy(w => w.Input.Sequence).ToArray();
        if (observed.Count != pending.Length || pending.Any(w => w.Outcome!.UnknownCommit))
            throw new InvalidOperationException("Exact complete recovery and resolved SQL outcomes required.");
        for (var index = 0; index < pending.Length; index++)
        {
            var item = observed[index];
            var write = pending[index];
            if (item is null || !ReferenceEquals(item.Input, write.Input) ||
                !ReferenceEquals(item.Intent, write.Submission.Intent) ||
                !ReferenceEquals(item.Outcome, write.Outcome))
                throw new InvalidOperationException("Recovery changed since it was presented.");
        }
        foreach (var write in pending) write.Submission.ReleaseAfterOwnerResolution();
        _writes.Clear();
    }

    /// <summary>Resolve only the exact unknown operation after the accepted FIFO
    /// prefix drains, including after a completed detach. Never execute/replay
    /// its adapter. A new bootstrap is still required; reconciliation itself
    /// does not clear raw input or protection.</summary>
    public Task<SqlWriteExecutionResult> ReconcileUnknownAsync(Guid operationId)
    {
        RequireOwner();
        RequireNotPublishing();
        if (_reconciliation is { IsCompleted: false })
            throw new InvalidOperationException("Reconciliation is already in progress.");
        var pending = _writes.Values.Distinct().SingleOrDefault(w => w.Submission.Intent.OperationId == operationId &&
            w.Outcome is { UnknownCommit: true });
        if (pending is null || (_stopping && !IsDrained))
            throw new InvalidOperationException("Unknown operation not retained by a settled owner.");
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
        if (SqlWriteReceipt.IsConfirmed(_session, pending.Submission.Intent, result) ||
            SqlWriteReceipt.IsConfirmedNonApplication(_session, pending.Submission.Intent, result, journalOnly: true))
            pending.Outcome = pending.Outcome! with
            {
                UnknownCommit = false, Result = result,
                Error = result.State == SqlWriteExecutionState.ConfirmedApplied
                    ? "SQL подтвердил запись. Требуется новый снимок."
                    : "SQL подтвердил, что запись не применена. Требуется новый снимок."
            };
        return result;
    }

    /// <summary>One physical read at a time; update only the exact changed notes
    /// after a successful Snapshot and a live owner ticket. No full refresh on UI.</summary>
    public Task<SqlNoteFeedRefreshState?> RefreshAsync(Action<IReadOnlyList<SqlNoteWriteBaseline>> publish,
        CancellationToken token = default)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(publish);
        if (_financialSnapshot is not null || _view.ProcurementPositions is not null || _originals.Keys.Any(k => k.Field is not null))
            throw new InvalidOperationException("Use combined cell refresh for numeric views.");
        return RefreshCellsAsync(publish, _ => { }, token);
    }

    public Task<SqlNoteFeedRefreshState?> RefreshCellsAsync(Action<IReadOnlyList<SqlNoteWriteBaseline>> publishNotes,
        Action<IReadOnlyList<SqlScopedNumericCell>> publishNumbers, CancellationToken token = default)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(publishNotes);
        ArgumentNullException.ThrowIfNull(publishNumbers);
        if (_financialSnapshot is not null || _view.ProcurementPositions is not null)
            throw new InvalidOperationException("Use the matching projection publication.");
        return RefreshCoreAsync(publishNotes, publishNumbers, null, null, token);
    }

    public Task<SqlNoteFeedRefreshState?> RefreshProcurementAsync(Action<IReadOnlyList<SqlProcurementFieldOriginal>> publish,
        CancellationToken token = default)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(publish);
        if (_view.ProcurementPositions is null) throw new InvalidOperationException("Not a procurement owner.");
        return RefreshCoreAsync(null, null, publish, null, token);
    }

    /// <summary>One atomic callback for the canonical derived snapshot and
    /// changed editable cells. No separate amounts cursor or worker.</summary>
    public Task<SqlNoteFeedRefreshState?> RefreshFinancialAsync(
        Action<SqlFinancialArticleSnapshot, IReadOnlyList<SqlScopedNumericCell>> publish,
        CancellationToken token = default)
    {
        RequireOwner();
        ArgumentNullException.ThrowIfNull(publish);
        if (_financialSnapshot is null) throw new InvalidOperationException("Not a financial owner.");
        return RefreshCoreAsync(null, null, null, publish, token);
    }

    private Task<SqlNoteFeedRefreshState?> RefreshCoreAsync(Action<IReadOnlyList<SqlNoteWriteBaseline>>? publishNotes,
        Action<IReadOnlyList<SqlScopedNumericCell>>? publishNumbers,
        Action<IReadOnlyList<SqlProcurementFieldOriginal>>? publishProcurement,
        Action<SqlFinancialArticleSnapshot, IReadOnlyList<SqlScopedNumericCell>>? publishFinancial,
        CancellationToken token)
    {
        RequireNotPublishing();
        if (_stopping || _requiresBootstrap || _read is { IsCompleted: false })
            return Task.FromResult<SqlNoteFeedRefreshState?>(null);
        var ticket = _publication.TryBegin();
        if (ticket is null) return Task.FromResult<SqlNoteFeedRefreshState?>(null);
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _readCancellation = cancellation;
        return _read = ReadAndPublishAsync(ticket, publishNotes, publishNumbers, publishProcurement, publishFinancial, cancellation);
    }

    private async Task<SqlNoteFeedRefreshState?> ReadAndPublishAsync(SqlNoteFeedReadTicket ticket,
        Action<IReadOnlyList<SqlNoteWriteBaseline>>? publishNotes,
        Action<IReadOnlyList<SqlScopedNumericCell>>? publishNumbers,
        Action<IReadOnlyList<SqlProcurementFieldOriginal>>? publishProcurement,
        Action<SqlFinancialArticleSnapshot, IReadOnlyList<SqlScopedNumericCell>>? publishFinancial, CancellationTokenSource cancellation)
    {
        try
        {
            var source = _financialSnapshot;
            SqlOwnedFinancialCells.Refresh? financial = null;
            SqlNoteFeedRefreshResult result;
            if (source is not null)
            {
                financial = await SqlOwnedFinancialCells.ReadNextAsync(_connectionString, _schema32Nonce!, source,
                    _financialSelection!, ticket, cancellation.Token);
                result = financial.Financial.Readback;
            }
            else
                result = _schema32Nonce is null
                    ? await SqlFeedSnapshot.RunAsync(_connectionString, (conn, tx, ct) =>
                        SqlNoteFeedReadback.Read(conn, tx, ticket, token: ct, requireCompleteGuardCoverage: true), cancellation.Token)
                    : await SqlNoteFeedReadback.ReadOwnedSchema32Async(_connectionString, _schema32Nonce, ticket, cancellation.Token);
            RequireOwner();
            // Even a retired/cancelled read can reveal a newer financial
            // window. Until a current ticket is published, keep it marked stale.
            if (source is not null && (result.Page.Notifications.Count != 0 ||
                result.State != SqlNoteFeedRefreshState.Ready)) _financialDirty = true;
            if (_stopping || cancellation.IsCancellationRequested) return null;
            if (result.State != SqlNoteFeedRefreshState.Ready)
            {
                if (_publication.Reject(result) && result.State == SqlNoteFeedRefreshState.RequiresResync)
                    _requiresBootstrap = true;
                return result.State;
            }
            if (!_publication.CanPublish(result)) return null;
            // Cancellation during logical extraction is still cancellation
            // of a read, not a partial UI publication.
            SqlScopedNumericCell[] numbers = financial is not null ? financial.Cells :
                result.NumericOriginals.Count == 0 ? [] :
                await Task.Run(() => SqlScopedNumericCell.FromProjection(result.NumericOriginals, cancellation.Token), cancellation.Token);
            RequireOwner();
            if (_stopping || cancellation.IsCancellationRequested || !_publication.CanPublish(result)) return null;
            try
            {
                var cells = result.Originals.Select(o => new Cell(o, null))
                    .Concat(numbers.Select(Cell.From)).Concat(result.ProcurementOriginals.Select(Cell.From)).ToArray();
                foreach (var cell in cells)
                    if (!_originals.ContainsKey(cell.Key) || cell.Identity.ContractId != ticket.View.ContractId ||
                        cell.Identity.ProtocolEpoch != ticket.Cursor.ProtocolEpoch ||
                        cell.Identity.Schema32Fixture != (_schema32Nonce is not null))
                        throw new InvalidOperationException("Readback outside displayed cell projection.");
                // Retire stale history before controls recompute enabled
                // actions. A callback failure still requires fresh bootstrap.
                foreach (var cell in cells)
                    if (!_originals[cell.Key].SameEvidence(cell))
                        InvalidateHistory(cell.Key);
                // Clear only the exact companion originals actually returned.
                foreach (var cell in cells) _staleCompanions.Remove(cell.Key);
                _publishing = true;
                try
                {
                    if (financial is not null)
                    {
                        if (financial.Financial.Next is not { } next || !ReferenceEquals(_financialSnapshot, source))
                            throw new InvalidOperationException("Financial source changed during publication.");
                        publishFinancial!(next, numbers);
                    }
                    else
                    {
                        if (result.Originals.Count != 0) publishNotes!(result.Originals);
                        if (numbers.Length != 0) publishNumbers!(numbers);
                        if (result.ProcurementOriginals.Count != 0) publishProcurement!(result.ProcurementOriginals);
                    }
                }
                finally { _publishing = false; }
                if (!_publication.ConfirmPublished(result))
                    throw new InvalidOperationException("Owner changed during cell publication.");
                foreach (var cell in cells) _originals[cell.Key] = cell;
                if (financial is not null)
                {
                    _financialSnapshot = financial.Financial.Next!;
                    _financialDirty = _writes.Count != 0;
                }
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
        catch
        {
            if (_financialSnapshot is not null) _financialDirty = true;
            throw;
        }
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
        RequireNotPublishing();
        if (_editors.Count != 0) throw new InvalidOperationException("Finish the active editor before closing.");
        _stopping = true;
        _history.Clear(); // a closed owner cannot execute its inverse
        _publication.Close();
        _readCancellation?.Cancel();
        var read = _read;
        var reconciliation = _reconciliation;
        var writes = _writes.Values.Distinct().Select(w => w.Task).OfType<Task<SaveOutcome>>().ToArray();
        await _queue.SealScopedAndDrainAsync();
        await Task.WhenAll(writes);
        if (reconciliation is not null) await reconciliation;
        if (read is not null) await read;
        RequireOwner();
    }

    private void RequireEdit(EditTicket edit)
    {
        RequireOwner();
        RequireNotPublishing();
        ArgumentNullException.ThrowIfNull(edit);
        if (!_editors.TryGetValue(new(edit.Original.PositionId, edit.Numeric?.Field, edit.Procurement?.Field), out var current) || !ReferenceEquals(current, edit))
            throw new InvalidOperationException("The editor ticket is no longer owned by this view.");
    }

    private void RequireNotPublishing()
    {
        if (_publishing) throw new InvalidOperationException("Complete the current atomic publication before accepting input.");
    }

    private void RequireOwner()
    {
        if (Environment.CurrentManagedThreadId != _ownerThread)
            throw new InvalidOperationException("Scoped note owner must run on its UI thread.");
    }
}
