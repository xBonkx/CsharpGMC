using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Bounded schema32 note and exact own history candidate, strictly for the nonce-owned
/// synthetic LocalDB fixture. No normal UI or restored-copy admission.
/// Reuses the existing exact note batch, journal and transaction executor.</summary>
internal sealed class SqlSchema32NoteCommand : ISqlWriteAdapter
{
    internal const string CommandKind = "fixture32_position_note";
    internal string Nonce { get; }
    internal SqlWriteIntent Intent { get; }
    internal bool IsEstimateColorSelection => _implementation.IsEstimateColorSelection;
    internal bool IsIndependentEstimatePalette => _implementation.IsIndependentEstimatePalette;
    internal bool IsDirectEstimateColor => Intent.AtomicGroupId is null && _implementation.IsDirectOrdinaryColor;
    internal bool IsMaterialNote => Intent.Changes[0].Target.Field == "cost_note";
    internal bool IsSingleMaterialNote => IsMaterialNote && Intent.AtomicGroupId is null && Intent.Changes.Count == 1;
    // The mixed-input readers must use exactly this command's own dependency
    // policy; grouped and expanded note writers keep their full label proof.
    internal IEnumerable<SqlWriteExpectation> DirectInputDependencies(SqlNoteWriteBaseline original) =>
        original.Dependencies(requireInEstimate: true,
            includeIdentityText: !_implementation.UsesPhysicalMaterialIdentity(Intent.AtomicGroupId));
    internal bool IsDirectEstimateTextReadback => Intent.AtomicGroupId is null && Intent.Changes.Count == 1 &&
        Intent.Changes[0].Target.Field is ("note" or "basis" or "name" or "unit");
    private readonly SqlNoteWriteBatchAdapter _implementation;
    private readonly SqlWriteScopePlan _scope;
    public string Kind => CommandKind;

    private SqlSchema32NoteCommand(string nonce, SqlNoteWriteBatchAdapter implementation,
        SqlWriteIntent intent)
    {
        Nonce = nonce;
        _implementation = implementation;
        Intent = intent;
        // Exact dependencies, target set and original values must still match.
        _scope = _implementation.PrepareScope(intent);
    }

    internal static IReadOnlyList<SqlNoteWriteBaseline> CaptureOwned(string cs, string nonce,
        IEnumerable<(long ContractId, long PositionId)> targets, string field = "note", bool estimateScalarOnly = false)
    {
        field = SqlNoteWriteBaseline.RequireTextField(field, schema32Fixture: true);
        var requested = SqlNoteWriteBaseline.BoundedTargets(targets);
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        var notes = SqlPlainPositionRead.ReadSchema32Notes(conn, tx, requested, field: field,
            estimateScalarOnly: estimateScalarOnly);
        tx.Commit();
        return notes;
    }

    internal static SqlSchema32NoteCommand Create(string nonce, SqlNoteWriteBaseline original,
        Guid operation, Guid session, string input, bool requireUnsignedColor = false)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (!Guid.TryParseExact(nonce, "N", out _) || !original.Schema32Fixture)
            throw new InvalidOperationException("Exact schema32 fixture original required.");
        var adapter = new SqlNoteWriteBatchAdapter([original], CommandKind, requireUnsignedColor: requireUnsignedColor);
        return new(nonce, adapter, adapter.CreateIntent(operation, session,
            new Dictionary<long, string> { [original.PositionId] = input }));
    }

    // One explicit atomic group. Never merge separately queued inputs or
    // silently split a group. The shared note adapter enforces its target budget.
    internal static SqlSchema32NoteCommand CreateGroup(string nonce,
        IEnumerable<SqlNoteWriteBaseline> originals, Guid operation, Guid session,
        IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId, SqlCostGroupOriginal? displayGroup = null,
        bool requireUnsignedColor = false)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || atomicGroupId == Guid.Empty)
            throw new InvalidOperationException("Exact fixture nonce and atomic group required.");
        ArgumentNullException.ThrowIfNull(originals);
        var bounded = originals.Take(SqlNoteWriteBatchAdapter.MaxPositions + 1).ToArray();
        if (bounded.Length is < 1 or > SqlNoteWriteBatchAdapter.MaxPositions ||
            bounded.Length == 1 && displayGroup?.IsOwnedEstimateColor != true)
            throw new ArgumentException("Two to 32 exact fixture note originals required (one for a KP color selector).", nameof(originals));
        var adapter = new SqlNoteWriteBatchAdapter(bounded, CommandKind, displayGroup: displayGroup,
            requireUnsignedColor: requireUnsignedColor);
        return new(nonce, adapter, adapter.CreateIntent(operation, session, inputs, atomicGroupId));
    }

    // Only the explicit KP palette may exceed the old 32-row text budget.
    // The same adapter, exact group proof, journal and transaction are used
    // even for one selected row with a whole-system selector.
    internal static SqlSchema32NoteCommand CreateEstimateColor(string nonce,
        IReadOnlyList<SqlNoteWriteBaseline> originals, Guid operation, Guid session, string color,
        Guid atomicGroupId, IEnumerable<string> groupKeys, IEnumerable<long> systemIds,bool independentEstimatePalette=false)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || atomicGroupId == Guid.Empty)
            throw new InvalidOperationException("Exact owned estimate color identity required.");
        if (originals.Count is < 1 or > SqlNoteWriteBatchAdapter.MaxEstimateColorPositions ||
            originals.Any(row => row is null || row.Field != "cost_color"))
            throw new ArgumentException("Exact bounded estimate color originals required.");
        var keys = groupKeys.Take(SqlNoteWriteBatchAdapter.MaxEstimateColorPositions + 1).ToArray();
        var systems = systemIds.Take(SqlNoteWriteBatchAdapter.MaxEstimateColorPositions + 1).ToArray();
        if (keys.Length + systems.Length > SqlNoteWriteBatchAdapter.MaxEstimateColorPositions)
            throw new ArgumentException("Estimate color selector budget exceeded.");
        var display = keys.Length + systems.Length == 0 ? null :
            SqlCostGroupOriginal.FromOwnedEstimateColorSelection(originals, keys, systems);
        var adapter = new SqlNoteWriteBatchAdapter(originals, CommandKind,
            displayGroup: display, estimateColorSelection: true,independentEstimatePalette:independentEstimatePalette);
        return new(nonce, adapter, adapter.CreateIntent(operation, session,
            originals.ToDictionary(row => row.PositionId, _ => color), atomicGroupId));
    }

    // A single note may be a constituent of a larger explicitly atomic
    // mixed paste. Keep the public homogeneous group minimum unchanged.
    internal static SqlSchema32NoteCommand CreateMixedPart(string nonce,
        IEnumerable<SqlNoteWriteBaseline> originals, Guid operation, Guid session,
        IReadOnlyDictionary<long, string> inputs, Guid atomicGroupId)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || atomicGroupId == Guid.Empty)
            throw new InvalidOperationException("Exact fixture nonce and atomic group required.");
        var bounded = originals.Take(SqlNoteWriteBatchAdapter.MaxPositions + 1).ToArray();
        if (bounded.Any(o => o is null || o.Field != "note"))
            throw new ArgumentException("Mixed note parts require actual note originals.");
        var adapter = new SqlNoteWriteBatchAdapter(bounded, CommandKind);
        return new(nonce, adapter, adapter.CreateIntent(operation, session, inputs, atomicGroupId));
    }

    // A named profile in the mixed workbook adapter; no catalog creation or
    // kind conversion. Do not broaden CreateMixedPart for ordinary clipboard input.
    internal static SqlSchema32NoteCommand CreateMixedSummaryText(string nonce,SqlNoteWriteBaseline original,
        Guid operation,Guid session,string input,Guid atomicGroupId)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || atomicGroupId==Guid.Empty ||
            original is not {Schema32Fixture:true,EstimateScalarOnly:false,ComponentNumeric:false,ParentId:null,StageSourceId:null,NoteOwner:null,
                Field:"name" or "unit"} || original.CatalogId.Value is not null || original.Form.Value is not ("" or "kp") ||
            original.Field=="name" && (GmcSmeta.Core.Domain.EstimateStatistics.IsWorkName(original.Name.Value as string??"") ||
                GmcSmeta.Core.Domain.EstimateStatistics.IsWorkName(input.Trim())))
            throw new SqlWriteDependencyException("Не подтверждён текст независимой строки без номенклатуры.");
        var adapter=new SqlNoteWriteBatchAdapter([original],CommandKind);
        return new(nonce,adapter,adapter.CreateIntent(operation,session,new Dictionary<long,string>{{original.PositionId,input}},atomicGroupId));
    }

    internal void VerifyTerminalMixedSummaryText(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt)=>
        _implementation.VerifyTerminalMixedSummaryText(conn,tx,Intent,receipt);

    // Same dedicated fixture kind and admission, but exact before/after values
    // (including SQL NULL, empty text and whitespace) instead of input trimming.
    // The source command and own confirmed receipt, not a fresh SQL read,
    // supply every original and dependency. Reversing an inverse is Redo.
    internal SqlSchema32NoteCommand CreateInverse(Guid ownerSession,
        SqlWriteExecutionResult confirmed, Guid operation, bool allowUnchanged = false)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, confirmed, allowUnchanged);
        var ownAfter = _implementation.AdvanceConfirmed(Intent, confirmed);
        var adapter = new SqlNoteWriteBatchAdapter(ownAfter, CommandKind, exactHistory: true,
            displayGroup: _implementation.DisplayGroup, requireUnsignedColor: _implementation.RequireUnsignedColor,
            estimateColorSelection: _implementation.IsEstimateColorSelection,independentEstimatePalette:_implementation.IsIndependentEstimatePalette);
        return new(Nonce, adapter, step.CreateInverse(operation, CommandKind));
    }

    internal IReadOnlyList<SqlNoteWriteBaseline> AdvanceConfirmed(SqlWriteExecutionResult result) =>
        _implementation.AdvanceConfirmed(Intent, result);

    internal bool MatchesEstimateTextReadback(SqlWriteReceipt receipt, SqlNoteWriteBaseline current) =>
        (IsDirectEstimateTextReadback || IsDirectEstimateColor) &&
            _implementation.MatchesEstimateTextReadback(Intent, receipt, current);

    internal bool MatchesIndependentPaletteSource(SqlEstimateIdentityOriginal source,
        IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline> displayed) =>
        source.Nonce==Nonce && _implementation.MatchesIndependentPaletteSource(source,Intent,displayed);

    internal bool MatchesEstimatePaletteReadback(SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline> current) =>
        _implementation.MatchesEstimatePaletteReadback(Intent,receipt,current);

    // A single, non-atomic note has no displayed group membership to reread.
    internal bool MatchesSingleMaterialNoteReadback(SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id, string Field), SqlNoteWriteBaseline> current) =>
        IsSingleMaterialNote && _implementation.MatchesMaterialNoteReadback(Intent, receipt, current);

    internal bool MatchesMaterialNoteReadback(SqlConnection conn, SqlTransaction tx, SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id, string Field), SqlNoteWriteBaseline> current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_implementation.MatchesMaterialNoteReadback(Intent, receipt, current)) return false;
        _implementation.DisplayGroup?.RequireCurrent(conn, tx);
        token.ThrowIfCancellationRequested();
        return true;
    }

    internal void VerifyTerminalEstimateText(SqlConnection conn, SqlTransaction tx, SqlWriteReceipt receipt) =>
        _implementation.VerifyTerminalEstimateText(conn, tx, Intent, receipt);

    internal void VerifyTerminalEstimatePalette(SqlConnection conn,SqlTransaction tx,SqlWriteReceipt receipt) =>
        _implementation.VerifyTerminalEstimatePalette(conn,tx,Intent,receipt);

    internal void VerifyTerminalMaterialNote(SqlConnection conn, SqlTransaction tx, SqlWriteReceipt receipt) =>
        _implementation.VerifyTerminalMaterialNote(conn, tx, Intent, receipt);

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("The submitted note is not this exact fixture command.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        return _scope;
    }

    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireExact(intent);
        _implementation.Validate(connection, transaction, intent);
    }

    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequireExact(intent);
        return _implementation.Apply(connection, transaction, intent);
    }
}
