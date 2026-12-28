namespace GmcSmeta.Core.Db;

/// <summary>
/// One explicitly atomic, bounded group. Does not merge independent FIFO operations or split oversized groups.
/// Both single-note and multi-note writers use this implementation.
/// </summary>
public sealed class SqlNoteWriteBatchAdapter : ISqlWriteAdapter
{
    public const int MaxPositions = 32;
    // Use the existing maximum published estimate projection, rather than
    // imposing an unrelated 2500-row UI limit. The unchanged intent item/
    // byte budgets and exact scope preflight still apply to every operation.
    internal const int MaxEstimateColorPositions = GmcSmeta.Core.Domain.EstimateDragPlan.MaxPositions;
    internal bool IsEstimateColorSelection { get; }
    internal bool RequireUnsignedColor { get; }
    // Explicit ordinary roots use the same staged SQL transport, intent,
    // native scope and durable receipt budgets as the existing full palette.
    internal const int MaxIndependentPalettePositions = MaxEstimateColorPositions;
    // Only the explicit admitted physical-root palette may enter the root
    // FIFO. Large/group/system/legacy palettes keep their original route.
    internal bool IsIndependentEstimatePalette { get; }
    // A standalone explicitly addressed root is not the palette's group selector.
    internal bool IsDirectOrdinaryColor => RequireUnsignedColor && !IsEstimateColorSelection && DisplayGroup is null &&
        originals is [{ Schema32Fixture: true, ComponentNumeric: false,
            ParentId: null, StageSourceId: null, Field: "cost_color" } color] &&
        (!color.EstimateScalarOnly || color.IsIndependentCompanyRootColor);
    public const string CommandKind = "position_notes";
    private readonly SqlNoteWriteBaseline[] originals;
    public string Kind { get; }
    private readonly bool exactHistory;
    private readonly string field;
    internal SqlCostGroupOriginal? DisplayGroup { get; }
    // The adapter and intent are immutable. Reuse only a successfully checked exact
    // instance; a weak reference cannot extend the lifetime of a queued request.
    private WeakReference<SqlWriteIntent>? verifiedIntent;

    public SqlNoteWriteBatchAdapter(IEnumerable<SqlNoteWriteBaseline> originals) : this(originals, CommandKind) { }

    internal SqlNoteWriteBatchAdapter(IEnumerable<SqlNoteWriteBaseline> originals, string kind, bool exactHistory = false,
        SqlCostGroupOriginal? displayGroup = null, bool requireUnsignedColor = false, bool estimateColorSelection = false,
        bool independentEstimatePalette = false)
    {
        ArgumentNullException.ThrowIfNull(originals);
        var limit = estimateColorSelection ? MaxEstimateColorPositions : MaxPositions;
        this.originals = originals.Take(limit + 1).ToArray();
        if (this.originals.Length < 1 || this.originals.Length > limit || this.originals.Any(o => o is null) ||
            this.originals.Select(o => o.PositionId).Distinct().Count() != this.originals.Length ||
            this.originals.Select(o => o.ProtocolEpoch).Distinct().Count() != 1)
            throw new ArgumentException("Exact distinct bounded text originals in one protocol epoch required.", nameof(originals));
        if (this.originals.Any(o => o.Schema32Fixture != (kind == SqlSchema32NoteCommand.CommandKind)))
            throw new ArgumentException("Schema32 fixture originals require the dedicated note kind.", nameof(originals));
        if (this.originals.Any(o => o.ComponentNumeric))
            throw new ArgumentException("Component numeric identity cannot authorize a text write.");
        field = this.originals[0].Field;
        RequireUnsignedColor = requireUnsignedColor || estimateColorSelection ||
            this.originals[0].EstimateScalarOnly && field == "cost_color";
        if (RequireUnsignedColor && (field != "cost_color" || kind != SqlSchema32NoteCommand.CommandKind) ||
            displayGroup?.IsOwnedEstimateColor == true && !RequireUnsignedColor)
            throw new ArgumentException("Unsigned KP color requires its exact owned text route.");
        IsEstimateColorSelection = estimateColorSelection;
        if (estimateColorSelection && (field != "cost_color" ||
            kind != SqlSchema32NoteCommand.CommandKind ||
            this.originals.Select(o => o.ContractId).Distinct().Count() != 1 ||
            displayGroup is not null && !displayGroup.IsOwnedEstimateColor))
            throw new ArgumentException("Only the owned estimate palette may use the extended color selection.");
        var expanded = this.originals[0].EstimateScalarOnly;
        if (this.originals.Any(o => o.EstimateScalarOnly != expanded) ||
            expanded && (displayGroup is not null && !displayGroup.IsOwnedEstimateColor &&
                    !(field == "cost_note" && displayGroup.IsOwnedMaterials) ||
                field is ("note" or "basis") && this.originals.Length != 1 ||
                field is ("cost_color" or "cost_note") && this.originals.Select(o => o.ContractId).Distinct().Count() != 1))
            throw new ArgumentException("Expanded estimate scalar admission requires one exact owner/field route.");
        if(this.originals.Any(o=>o.IsIndependentCompanyRootMaterialNote) && (this.originals.Length!=1 || displayGroup is not null))
            throw new ArgumentException("Company material notes require an exact single row.");
        if (this.originals.Any(o => o.Field != field))
            throw new ArgumentException("A text group requires one exact field.");
        if (independentEstimatePalette && (!estimateColorSelection || displayGroup is not null ||
            this.originals.Length is <2 or >MaxIndependentPalettePositions ||
            this.originals.Any(o=>o is not {Schema32Fixture:true,EstimateScalarOnly:false,ComponentNumeric:false,
                ParentId:null,StageSourceId:null,NoteOwner:null,NumericOwner:null,Field:"cost_color"})))
            throw new SqlWriteDependencyException("Exact bounded ordinary physical palette required.");
        IsIndependentEstimatePalette = independentEstimatePalette;
        if ((field is "name" or "unit") && (this.originals.Length != 1 || displayGroup is not null))
            throw new ArgumentException("Identity text uses the existing single-row editor, not a displayed group write.");
        Array.Sort(this.originals, (a, b) => a.PositionId.CompareTo(b.PositionId));
        Kind = kind;
        this.exactHistory = exactHistory;
        if (displayGroup?.IsOwnedEstimateColor == true) displayGroup.RequireOwnedEstimateColors(this.originals);
        else displayGroup?.RequireOwnedMaterialNotes(this.originals);
        DisplayGroup = displayGroup;
    }

    public SqlWriteIntent CreateIntent(Guid operationId, Guid clientSessionId,
        IReadOnlyDictionary<long, string> inputs, Guid? atomicGroupId = null)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (DisplayGroup is not null && (atomicGroupId is null || atomicGroupId == Guid.Empty))
            throw new ArgumentException("Explicit displayed group identity required.");
        if (inputs.Count != originals.Length || originals.Any(o => !inputs.ContainsKey(o.PositionId)))
            throw new ArgumentException("Exactly one input for each original required.", nameof(inputs));
        var intent = CreateExactIntent(operationId, clientSessionId,
            (o, _) => o.DesiredFromInput(inputs[o.PositionId]), atomicGroupId);
        // This exact immutable instance was constructed from our validated
        // originals and inputs, so PrepareScope need not rebuild/hash it.
        // Foreign instances and history inverses still use RequireIntent.
        Volatile.Write(ref verifiedIntent, new WeakReference<SqlWriteIntent>(intent));
        return intent;
    }

    private SqlWriteIntent CreateExactIntent(Guid operationId, Guid clientSessionId,
        Func<SqlNoteWriteBaseline, int, SqlWriteValue> desired, Guid? atomicGroupId)
    {
        var intent = new SqlWriteIntent(operationId, clientSessionId, Kind,
            originals.Select((o, index) => new SqlWriteChange(new(SqlWriteEntity.Position, o.PositionId, field), o.OriginalNote, desired(o, index))),
            Dependencies(atomicGroupId).Concat(DisplayGroup is { } group ? new[] { group.Evidence } : []),
            atomicGroupId, originals[0].ProtocolEpoch);
        if(IsIndependentEstimatePalette && !IndependentPaletteIntent(intent))
            throw new SqlWriteDependencyException("Exact changed atomic physical palette required.");
        return intent;
    }

    private bool IndependentPaletteIntent(SqlWriteIntent intent) => IsIndependentEstimatePalette &&
        intent.AtomicGroupId is Guid group && group!=Guid.Empty && intent.Changes.Any(c=>!c.Expected.Equals(c.Desired));

    internal bool MatchesIndependentPaletteSource(SqlEstimateIdentityOriginal source,SqlWriteIntent intent,
        IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline> displayed)
    {
        RequireIntent(intent);
        return IndependentPaletteIntent(intent) && originals.All(o=>
            ReferenceEquals(displayed.GetValueOrDefault((o.PositionId,"cost_color")),o) &&
            SqlEstimateIdentityCommand.MatchesPlainRootNote(source,o,allowDirectColor:true));
    }

    internal bool UsesPhysicalMaterialIdentity(Guid? atomicGroupId) =>
        atomicGroupId is null && DisplayGroup is null && originals is [{ IsPhysicalMaterialRoot: true }];

    private bool SameNoteIdentity(SqlWriteIntent intent, SqlNoteWriteBaseline before, SqlNoteWriteBaseline now) =>
        UsesPhysicalMaterialIdentity(intent.AtomicGroupId)
            ? now.IsPhysicalMaterialRoot && SqlPlainPositionRead.SameIdentityOwner(before, now)
            : SqlPlainPositionRead.SameIdentity(before, now);

    private IEnumerable<SqlWriteExpectation> Dependencies(Guid? atomicGroupId)
    {
        if (!IsEstimateColorSelection)
            return originals.SelectMany(o => o.Dependencies(requireInEstimate: o.Schema32Fixture,
                requireUnsignedColor: RequireUnsignedColor, includeIdentityText: !UsesPhysicalMaterialIdentity(atomicGroupId)));

        // Each position keeps every native dependency. Only identical
        // repeated owner and system witnesses are emitted once. DistinctBy
        // uses the COMPLETE inputs to those witness functions: contradictory
        // owner/system originals survive and SqlWriteIntent rejects them.
        // This avoids exhausting the existing supplied-evidence budget just
        // because a full document repeats its owner on every row.
        return originals.SelectMany(o => o.PositionDependencies(requireInEstimate: true))
            .Concat(originals.DistinctBy(o => (o.SystemId, o.ContractId)).Select(o => o.SystemDependency()))
            .Concat(originals.DistinctBy(o => (o.ContractId, o.ObjectId, o.Form, o.Schema32Fixture, o.NoteOwner))
                .SelectMany(o => o.OwnerDependencies(requireUnsignedColor: true)));
    }

    public IReadOnlyList<SqlNoteWriteBaseline> AdvanceConfirmed(SqlWriteIntent intent, SqlWriteExecutionResult result)
    {
        RequireIntent(intent);
        var receipt = SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId, intent, result);
        if (receipt.Changes.Count != originals.Length || IsIndependentEstimatePalette && receipt.GeneratedIdentity is not null)
            throw new InvalidOperationException("Only this exact confirmed group can advance its originals.");
        var advanced = new SqlNoteWriteBaseline[originals.Length];
        for (var index = 0; index < originals.Length; index++)
        {
            var actual = receipt.Changes[index];
            if (actual.Target != intent.Changes[index].Target || !actual.Before.Equals(originals[index].OriginalNote))
                throw new InvalidOperationException("Receipt does not match the group's originals.");
            advanced[index] = originals[index].WithConfirmedValue(actual.After);
        }
        return Array.AsReadOnly(advanced);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (Volatile.Read(ref verifiedIntent) is { } known &&
            known.TryGetTarget(out var checkedIntent) && ReferenceEquals(checkedIntent, intent)) return;
        if (intent.Changes.Count != originals.Length || intent.Changes.Any(c =>
            c.Target.Entity != SqlWriteEntity.Position || c.Target.Field != field || c.Desired.Value is not (null or string)))
            throw new ArgumentException("Exact note group required.", nameof(intent));
        // Both immutable collections are sorted by position ID. A large
        // palette must not rescan all intent targets for every original.
        for (var index = 0; index < originals.Length; index++)
            if (intent.Changes[index].Target.Id != originals[index].PositionId)
                throw new ArgumentException("Exact note target set required.", nameof(intent));
        var canonical = exactHistory
            ? CreateExactIntent(intent.OperationId, intent.ClientSessionId,
                (_, index) => intent.Changes[index].Desired, intent.AtomicGroupId)
            : CreateIntent(intent.OperationId, intent.ClientSessionId,
                intent.Changes.ToDictionary(c => c.Target.Id, c => (string?)c.Desired.Value ?? ""), intent.AtomicGroupId);
        if (canonical.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Submitted group does not match these displayed originals.", nameof(intent));
        Volatile.Write(ref verifiedIntent, new WeakReference<SqlWriteIntent>(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return new(originals.SelectMany(DomainScopes).Concat(intent.Expectations.Select(ReadScope))
            // SqlCostGroupOriginal requires this existing fence for every writer
            // that can move rows into/out of a group. Ordinary note edits retain Shared.
            .Concat(originals.Where(o => (o.Field is "name" or "unit") &&
                intent.Changes.Any(change => change.Target.Id == o.PositionId && !change.Expected.Equals(change.Desired)))
                .Select(o => new SqlWriteScopeRequest(new(SqlWriteEntity.Contract,o.ContractId,SqlWriteScopeRole.Membership),
                    SqlWriteLockMode.Exclusive))), IsEstimateColorSelection);
    }

    private static SqlWriteScopeRequest ReadScope(SqlWriteExpectation e) =>
        SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared);

    // Independent company root note/cost_note has no value-dependent scope.
    // The exclusive field already covers its before-value expectation; use
    // the same native dependencies and normalization without creating an
    // intent, synthetic operation ID or receipt just to open the next editor.
    internal static SqlWriteScopePlan IndependentCompanyNoteScope(SqlNoteWriteBaseline original)
    {
        if(!original.IsIndependentCompanyRootNote && !original.IsIndependentCompanyRootMaterialNote && !original.IsIndependentCompanyRootColor)
            throw new SqlWriteDependencyException("Exact independent company text required.");
        return new(DomainScopes(original).Concat(original.Dependencies(requireInEstimate:true).Select(ReadScope)));
    }

    private static IEnumerable<SqlWriteScopeRequest> DomainScopes(SqlNoteWriteBaseline original)
    {
        foreach (var request in SqlPlainPositionRead.IdentityScopes(original)) yield return request;
        if (original.NoteOwner is { } owner)
            foreach (var request in owner.IdentityScopes(exclusiveContract: false)) yield return request;
        // Narrow component cost text also depends on its parent edge.
        foreach (var related in new[] { original.ParentId, original.StageSourceId }.OfType<long>().Distinct())
            foreach (var role in new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership })
                yield return new(new(SqlWriteEntity.Position, related, role), SqlWriteLockMode.Shared);
        yield return SqlPlainPositionRead.FieldScope(
            new(SqlWriteEntity.Position, original.PositionId, original.Field), SqlWriteLockMode.Exclusive);
    }

    // Classified only while reading the pre-DML original, never during write,
    // terminal proof, journal or COMMIT. 8622 does not by itself prove a missing index.
    internal sealed class NoteSeekPlanUnavailable(Microsoft.Data.SqlClient.SqlException cause)
        : InvalidOperationException(Explanation, cause)
    {
        internal const string Explanation = "SQL Server не смог построить адресную проверку строки. Правка не записана. " +
            "Проверьте индексы входящих связей dbo.positions по parent_id и stage_src.";
    }

    private IReadOnlyList<SqlNoteWriteBaseline> ReadValidationTargets(Microsoft.Data.SqlClient.SqlConnection connection,
        Microsoft.Data.SqlClient.SqlTransaction transaction, (long ContractId, long PositionId)[] targets,
        SqlFeedProjectionBudget budget)
    {
        if (!originals[0].Schema32Fixture)
            return SqlNoteWriteBaseline.ReadCurrentMany(connection, transaction, targets);
        try
        {
            return SqlPlainPositionRead.ReadSchema32Notes(connection, transaction, targets, budget: budget, field: field,
                estimateScalarOnly: originals[0].EstimateScalarOnly, requireUnsignedColor: RequireUnsignedColor);
        }
        catch (Microsoft.Data.SqlClient.SqlException error) when (error.Number == 8622 && !originals[0].EstimateScalarOnly &&
            field is ("note" or "name" or "unit" or "basis"))
        { throw new NoteSeekPlanUnavailable(error); }
    }

    public void Validate(Microsoft.Data.SqlClient.SqlConnection connection, Microsoft.Data.SqlClient.SqlTransaction transaction,
        SqlWriteIntent intent)
    {
        RequireIntent(intent);
        DisplayGroup?.RequireCurrent(connection, transaction);
        // Physical reads are bounded by the existing 256-target projection.
        // All run under the same caller-owned transaction and exact locks,
        // with one text budget. Never execute DML between validation chunks.
        var budget = new SqlFeedProjectionBudget();
        var firstConflict = -1;
        SqlWriteValue? firstCurrent = null;
        var conflictCount = 0;
        var offset = 0;
        foreach (var chunk in originals.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
        {
            var targets = chunk.Select(o => (o.ContractId, o.PositionId)).ToArray();
            var current = ReadValidationTargets(connection, transaction, targets, budget);
            if (current.Count != chunk.Length)
                throw new SqlWriteDependencyException("Incomplete text original validation.");
            for (var index = 0; index < chunk.Length; index++)
            {
                var before = chunk[index];
                var now = current[index];
                if (!SameNoteIdentity(intent, before, now))
                    throw new SqlWriteDependencyException("Note identity, ownership or protocol changed after the displayed original.");
                if (now.OriginalNote.Equals(before.OriginalNote)) continue;
                if (firstConflict < 0)
                {
                    firstConflict = offset + index;
                    firstCurrent = now.OriginalNote;
                }
                conflictCount++;
            }
            offset += chunk.Length;
        }
        // Only classify a field conflict after the entire group's dependency
        // proof, including the last chunk, has succeeded.
        if (firstConflict >= 0)
        {
            var index = firstConflict;
            throw new SqlWriteConflictException(new(intent.Changes[index].Target, originals[index].OriginalNote,
                firstCurrent!, intent.Changes[index].Desired, Isolated: conflictCount == 1));
        }
    }

    // Estimate publishes these write and Undo receipts from its existing
    // authoritative Snapshot. Text equality alone is not row ownership.
    internal bool MatchesEstimateTextReadback(SqlWriteIntent intent, SqlWriteReceipt receipt, SqlNoteWriteBaseline current)
    {
        RequireIntent(intent);
        return intent.AtomicGroupId is null && MatchesSingleTextReadback(intent,receipt,current);
    }

    private bool MatchesSingleTextReadback(SqlWriteIntent intent,SqlWriteReceipt receipt,SqlNoteWriteBaseline current)
    {
        RequireIntent(intent);
        if (originals.Length != 1 || !(field is ("note" or "basis" or "name" or "unit") ||
                field == "cost_color" && IsDirectOrdinaryColor && intent.AtomicGroupId is null) ||
            receipt.OperationId != intent.OperationId || receipt.ClientSessionId != intent.ClientSessionId ||
            receipt.RequestFingerprint != intent.RequestFingerprint || receipt.Changes.Count != 1)
            return false;
        var original = originals[0];
        var change = receipt.Changes[0];
        // SameIdentity preserves exact parent/stage/legal witnesses. It
        // excludes the edited name/unit only; their persisted value is
        // still checked as the native scalar, including SQL NULL.
        return current.Field == field && change.Target == intent.Changes[0].Target &&
            change.Before.Equals(original.OriginalNote) && change.After.Equals(intent.Changes[0].Desired) &&
            SqlPlainPositionRead.SameIdentity(original, current) && change.After.Equals(current.OriginalNote);
    }

    // Material notes may be written on independently admitted procurement rows.
    // The returned text alone cannot prove that the original owner still exists.
    internal bool MatchesMaterialNoteReadback(SqlWriteIntent intent, SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id, string Field), SqlNoteWriteBaseline> current) =>
        field=="cost_note" && MatchesTextBatchReadback(intent,receipt,current);

    internal bool MatchesEstimatePaletteReadback(SqlWriteIntent intent,SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline> current) =>
        IndependentPaletteIntent(intent) && receipt.GeneratedIdentity is null && MatchesTextBatchReadback(intent,receipt,current);

    private bool MatchesTextBatchReadback(SqlWriteIntent intent,SqlWriteReceipt receipt,
        IReadOnlyDictionary<(long Id,string Field),SqlNoteWriteBaseline> current)
    {
        RequireIntent(intent);
        if (receipt.OperationId != intent.OperationId ||
            receipt.ClientSessionId != intent.ClientSessionId || receipt.RequestFingerprint != intent.RequestFingerprint ||
            receipt.Changes.Count != originals.Length) return false;
        for (var index = 0; index < originals.Length; index++)
        {
            var original = originals[index];
            var change = receipt.Changes[index];
            if (change.Target != intent.Changes[index].Target || !change.Before.Equals(original.OriginalNote) ||
                !change.After.Equals(intent.Changes[index].Desired) ||
                !current.TryGetValue((original.PositionId, field), out var after) ||
                after.Field != field || !SameNoteIdentity(intent, original, after) ||
                !change.After.Equals(after.OriginalNote)) return false;
        }
        return true;
    }

    internal void VerifyTerminalEstimateText(Microsoft.Data.SqlClient.SqlConnection connection,
        Microsoft.Data.SqlClient.SqlTransaction transaction, SqlWriteIntent intent, SqlWriteReceipt receipt)
    {
        // Read the same captured row and legal route, now AFTER any journal trigger.
        // No cache refresh or retry: a missing/changed owner must roll back this receipt.
        var original = originals.Single();
        var current = SqlPlainPositionRead.ReadSchema32Notes(connection, transaction,
            [(original.ContractId, original.PositionId)], field: field, estimateScalarOnly: original.EstimateScalarOnly,
            requireUnsignedColor: RequireUnsignedColor);
        if (!MatchesEstimateTextReadback(intent, receipt, current.Single()))
            throw new SqlWriteDependencyException("Изменились строка или текст сметы после записи журнала.");
    }

    internal void VerifyTerminalMixedSummaryText(Microsoft.Data.SqlClient.SqlConnection connection,
        Microsoft.Data.SqlClient.SqlTransaction transaction,SqlWriteIntent intent,SqlWriteReceipt receipt)
    {
        var original=originals.Single();
        if(intent.AtomicGroupId is null || field is not ("name" or "unit") || original.CatalogId.Value is not null ||
            original.EstimateScalarOnly || original.ComponentNumeric || original.ParentId is not null || original.StageSourceId is not null)
            throw new SqlWriteDependencyException("Требуется исходный текст смешанной сводной без номенклатуры.");
        var current=SqlPlainPositionRead.ReadSchema32Notes(connection,transaction,[(original.ContractId,original.PositionId)],
            field:field);
        if(!MatchesSingleTextReadback(intent,receipt,current.Single()))
            throw new SqlWriteDependencyException("Не подтверждён текст смешанной сводной после записи общей квитанции.");
    }

    internal void VerifyTerminalMaterialNote(Microsoft.Data.SqlClient.SqlConnection connection,
        Microsoft.Data.SqlClient.SqlTransaction transaction, SqlWriteIntent intent, SqlWriteReceipt receipt) =>
        VerifyTerminalTextBatch(connection,transaction,intent,receipt,estimatePalette:false);

    internal void VerifyTerminalEstimatePalette(Microsoft.Data.SqlClient.SqlConnection connection,
        Microsoft.Data.SqlClient.SqlTransaction transaction,SqlWriteIntent intent,SqlWriteReceipt receipt) =>
        VerifyTerminalTextBatch(connection,transaction,intent,receipt,estimatePalette:true);

    private void VerifyTerminalTextBatch(Microsoft.Data.SqlClient.SqlConnection connection,
        Microsoft.Data.SqlClient.SqlTransaction transaction,SqlWriteIntent intent,SqlWriteReceipt receipt,bool estimatePalette)
    {
        RequireIntent(intent);
        if (estimatePalette ? !IndependentPaletteIntent(intent) : field!="cost_note")
            throw new InvalidOperationException("Exact material note or independent palette intent required.");
        // Journal INSERT triggers run after the business DML's final SELECT.
        // Reuse the bounded reader and all original domain locks, including
        // every unchanged selected member. No extra legacy palette read.
        // The large explicit palette uses the same real bulk transaction.
        // Bound each native terminal SELECT, not the atomic operation.
        var budget=new SqlFeedProjectionBudget();
        var current=originals.Select(o=>(o.ContractId,o.PositionId)).Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)
            .SelectMany(packet=>SqlPlainPositionRead.ReadSchema32Notes(connection,transaction,packet,budget:budget,
                field:field,estimateScalarOnly:originals[0].EstimateScalarOnly,requireUnsignedColor:RequireUnsignedColor))
            .ToDictionary(o=>(o.PositionId,o.Field));
        if (!(estimatePalette ? MatchesEstimatePaletteReadback(intent,receipt,current) : MatchesMaterialNoteReadback(intent,receipt,current)))
            throw new SqlWriteDependencyException("Изменились исходные строки или пометки после записи журнала.");
        DisplayGroup?.RequireCurrent(connection, transaction);
    }

    public SqlWriteReceipt Apply(Microsoft.Data.SqlClient.SqlConnection connection, Microsoft.Data.SqlClient.SqlTransaction transaction,
        SqlWriteIntent intent)
    {
        RequireIntent(intent);
        return SqlNoteWriteSql.Apply(connection, transaction, intent, originals, IsEstimateColorSelection,
            physicalMaterialRoot: UsesPhysicalMaterialIdentity(intent.AtomicGroupId));
    }
}
