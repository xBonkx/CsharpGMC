using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Original displayed SQL state for the first supported note scope: schema-28 plain unlinked leaf in an unsigned full KP.
/// Read during load/edit-start and publish its OriginalNote. Never refresh this baseline to save stale input.
/// Wider linked/stage/structural cases remain unsupported rather than falling back to a revision-only write.
/// </summary>
public sealed class SqlNoteWriteBaseline
{
    internal const int MaxRefreshPositions = 256;
    public Guid ProtocolEpoch { get; }
    internal bool Schema32Fixture { get; }
    internal bool EstimateScalarOnly { get; }
    // A native component numeric read is not a customer or cost-text capability.
    internal bool ComponentNumeric { get; }
    internal SqlSectionIdentity? NoteOwner { get; }
    // Exact company owner of an independent native numeric root. It is not a
    // text capability, nor the old assumption that company_id is SQL NULL.
    internal SqlSectionIdentity? NumericOwner { get; }
    internal long? StageSourceId { get; }
    public long ContractId { get; }
    public long PositionId { get; }
    public long SystemId { get; }
    public long ObjectId { get; }
    internal long? ParentId { get; }
    public SqlWriteValue OriginalNote { get; }
    internal string Field { get; }
    internal SqlWriteValue Name { get; }
    internal SqlWriteValue Unit { get; }
    internal SqlWriteValue CatalogId { get; }
    internal SqlWriteValue Form { get; }
    internal string ContractName { get; }
    internal string SystemName { get; }

    // Existing owner-aware scalar note route, narrowed to an ordinary company
    // KP root. It is not a quantity/price/cost-note admission.
    internal bool IsIndependentCompanyRootNote => Field=="note" && IsIndependentCompanyRootText;
    internal bool IsIndependentCompanyRootMaterialNote => Field=="cost_note" && IsIndependentCompanyRootText;
    internal bool IsIndependentCompanyRootColor => Field=="cost_color" && IsIndependentCompanyRootText;
    // A direct ordinary Materials note belongs to its physical root ID,
    // not to the current label/catalog used for a displayed group selector.
    internal bool IsPhysicalMaterialRoot => this is { Schema32Fixture: true, Field: "cost_note",
        EstimateScalarOnly: false, ComponentNumeric: false, ParentId: null, StageSourceId: null, NoteOwner: null };
    private bool IsIndependentCompanyRootText => this is { Schema32Fixture: true, EstimateScalarOnly: true,
        Field: "note" or "cost_note" or "cost_color", ParentId: null, StageSourceId: null, ComponentNumeric: false,
        NoteOwner: { Schema32Fixture: true, Kind: "kp", CompanyId: > 0, Locked: false, StageOf: null,
            AgreementId: null, BaseContractId: null, Form: "" or "kp", AnnexNumber: "" } };

    internal static string RequireTextField(string field, bool schema32Fixture) =>
        field == "note" || schema32Fixture && field is ("cost_color" or "cost_note" or "basis" or "name" or "unit")
            ? field : throw new ArgumentException("Unsupported scoped text field.", nameof(field));

    internal static bool IsEstimateScalarField(string field) => field is "note" or "cost_color" or "basis" or "cost_note";

    // Takes the native row as IDataRecord: the same ordinals arrive from a plain query
    // and from a caller's shared Snapshot batch (SqlMaterialsSnapshotRead).
    internal SqlNoteWriteBaseline(IDataRecord reader, long contractId, long positionId, bool schema32Fixture = false,
        string field = "note", int valueOrdinal = 6, int? parentOrdinal = null, bool estimateScalarOnly = false,
        SqlSectionIdentity? noteOwner = null, long? stageSourceId = null, bool componentNumeric = false,
        SqlWriteValue? verifiedValue = null)
    {
        Field = RequireTextField(field, schema32Fixture);
        Schema32Fixture = schema32Fixture;
        if (estimateScalarOnly != (noteOwner is not null) ||
            estimateScalarOnly && (!schema32Fixture || !IsEstimateScalarField(Field) || parentOrdinal is null) ||
            stageSourceId is not null && noteOwner?.StageOf is null)
            throw new ArgumentException("Expanded estimate admission requires an exact owned note or color field.");
        EstimateScalarOnly = estimateScalarOnly;
        ComponentNumeric = componentNumeric;
        NoteOwner = noteOwner; StageSourceId = stageSourceId;
        ProtocolEpoch = reader.GetGuid(0);
        ContractId = contractId;
        PositionId = positionId;
        SystemId = SqlInteger.ReadInt64(reader, 1);
        ObjectId = SqlInteger.ReadInt64(reader, 2);
        ParentId = parentOrdinal is int ordinal && !reader.IsDBNull(ordinal) ? SqlInteger.ReadInt64(reader, ordinal) : null;
        if (componentNumeric && (!schema32Fixture || estimateScalarOnly || Field != "note" || ParentId is not > 0) ||
            ParentId is not null && !estimateScalarOnly && !componentNumeric &&
                (!schema32Fixture || Field is not ("cost_note" or "cost_color")))
            throw new ArgumentException("Only reviewed owned text routes can target a component.");
        Name = Value(reader, 3);
        Unit = Value(reader, 4);
        CatalogId = SqlWriteValue.From(reader.IsDBNull(5) ? null : SqlInteger.ReadInt64(reader, 5));
        OriginalNote = componentNumeric ? SqlWriteValue.From(null) : verifiedValue ?? Value(reader, valueOrdinal);
        ContractName = reader.IsDBNull(7) ? "" : reader.GetString(7);
        SystemName = reader.IsDBNull(8) ? "" : reader.GetString(8);
        Form = Value(reader, 9);
        if (NoteOwner is { } owner &&
            (!owner.Schema32Fixture || owner.Locked && Field != "cost_note" || owner.ContractId != ContractId ||
             owner.ObjectId != ObjectId || owner.ProtocolEpoch != ProtocolEpoch ||
             !Form.Equals(SqlWriteValue.From(owner.Form)) || StageSourceId == PositionId ||
             Field == "cost_color" && (owner.StageOf is not null || StageSourceId is not null) ||
             Field == "cost_note" && (owner.Kind is not ("main" or "dop") && !IsIndependentCompanyRootMaterialNote || owner.StageOf is not null)))
            throw new SqlWriteDependencyException("Estimate scalar document identity is inconsistent.");
    }

    private SqlNoteWriteBaseline(SqlNoteWriteBaseline original, SqlWriteValue after, string? projectedField = null,
        bool pairedEstimateNote = false, SqlEstimateIdentityOriginal.Row? confirmedRoot = null,SqlSectionIdentity? numericOwner=null)
    {
        Schema32Fixture = original.Schema32Fixture;
        EstimateScalarOnly = original.EstimateScalarOnly;
        ComponentNumeric = original.ComponentNumeric;
        NoteOwner = original.NoteOwner; StageSourceId = original.StageSourceId;
        NumericOwner=numericOwner??original.NumericOwner;
        Field = projectedField is null ? original.Field : RequireTextField(projectedField, Schema32Fixture);
        if(NumericOwner is not null && (projectedField is not null || confirmedRoot is not null || after.Value is not (null or double)))
            throw new ArgumentException("Numeric owner cannot authorize a text original.");
        if (ComponentNumeric && (projectedField is not null || after.Value is not null) ||
            pairedEstimateNote && (!EstimateScalarOnly || original.Field != "cost_color" || Field != "note" ||
            original.NoteOwner is not { StageOf: null } || original.StageSourceId is not null) ||
            EstimateScalarOnly && Field != original.Field && !pairedEstimateNote ||
            original.ParentId is not null && !EstimateScalarOnly && !ComponentNumeric && Field is not ("cost_note" or "cost_color"))
            throw new ArgumentException("An estimate scalar original cannot authorize another field.");
        ProtocolEpoch = original.ProtocolEpoch; ContractId = original.ContractId; PositionId = original.PositionId;
        SystemId = original.SystemId; ObjectId = original.ObjectId; ParentId = original.ParentId;
        Name = confirmedRoot?.Name ?? (projectedField is null && original.Field == "name" ? after : original.Name);
        Unit = confirmedRoot?.Unit ?? (projectedField is null && original.Field == "unit" ? after : original.Unit);
        CatalogId = confirmedRoot?.Catalog ?? original.CatalogId; Form = original.Form; ContractName = original.ContractName; SystemName = original.SystemName; OriginalNote = after;
    }

    public static SqlNoteWriteBaseline ReadOriginal(string connectionString, long contractId, long positionId) =>
        ReadOriginals(connectionString, [(contractId, positionId)])[0];

    /// <summary>One Snapshot and one bounded query batch. Publish these originals before accepting edits.</summary>
    public static IReadOnlyList<SqlNoteWriteBaseline> ReadOriginals(string connectionString,
        IEnumerable<(long ContractId, long PositionId)> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var requested = BoundedTargets(targets);
        SqlWriteClientAdmission.RequireScopedPilot(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        var baselines = ReadCurrentMany(conn, tx, requested);
        tx.Commit();
        return baselines;
    }

    /// <summary>For a caller-owned feed bootstrap: capture its cursor first, then read the shown originals here.</summary>
    public static IReadOnlyList<SqlNoteWriteBaseline> ReadOriginals(SqlConnection connection, SqlTransaction transaction,
        IEnumerable<(long ContractId, long PositionId)> targets)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(targets);
        if (!ReferenceEquals(transaction.Connection, connection) || transaction.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Displayed note originals require the caller's active Snapshot transaction.");
        SqlWriteClientAdmission.RequireScopedPilot(connection);
        var requested = BoundedTargets(targets);
        return ReadCurrentMany(connection, transaction, requested);
    }

    internal static (long ContractId, long PositionId)[] BoundedTargets(IEnumerable<(long ContractId, long PositionId)> targets)
    {
        var requested = targets.Take(SqlNoteWriteBatchAdapter.MaxPositions + 1).ToArray();
        if (requested.Length is < 1 or > SqlNoteWriteBatchAdapter.MaxPositions ||
            requested.Any(t => t.ContractId <= 0 || t.PositionId <= 0) ||
            requested.Select(t => t.PositionId).Distinct().Count() != requested.Length)
            throw new ArgumentException("One to 32 distinct existing note positions required.", nameof(targets));
        return requested;
    }

    internal static IReadOnlyList<SqlNoteWriteBaseline> ReadCurrentMany(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets)
    {
        return SqlPlainPositionRead.Read(conn, tx, targets, SqlPlainPositionField.Note,
            static (reader, contractId, positionId) => new SqlNoteWriteBaseline(reader, contractId, positionId));
    }

    public SqlWriteIntent CreateIntent(Guid operationId, Guid clientSessionId, string input, Guid? atomicGroupId = null)
    {
        if (Schema32Fixture) throw new InvalidOperationException("Schema32 fixture notes require their dedicated adapter.");
        var desired = DesiredFromInput(input);
        return new(operationId, clientSessionId, SqlNoteWriteAdapter.CommandKind,
            [new(new(SqlWriteEntity.Position, PositionId, "note"), OriginalNote, desired)], Dependencies(), atomicGroupId, ProtocolEpoch);
    }

    internal SqlWriteValue DesiredFromInput(string input)
    {
        if(NumericOwner is not null)throw new InvalidOperationException("Numeric owner cannot authorize text input.");
        ArgumentNullException.ThrowIfNull(input);
        if (Field is "cost_color" or "cost_note")
        {
            var value = Field == "cost_note" ? input.Trim() : input;
            SqlServerCostOperations.RequireCostFormatting(Field, value);
            // Legacy clear of an already empty material note is a no-op, including SQL NULL.
            return Field == "cost_note" && value.Length == 0 && OriginalNote.Value is null
                ? OriginalNote : SqlWriteValue.From(value);
        }
        if (Field == "basis")
        {
            var basis = SqlServerDatabase.NormalizeBasis(input);
            return OriginalNote.Value is null && basis.Length == 0 ? OriginalNote : SqlWriteValue.From(basis);
        }
        var problem = SqlServerDatabase.ValidateCellInput(Field is "name" or "unit" ? Field : "note", input, out _, out var trimmed, out _);
        if (problem is not null) throw new ArgumentException(problem, nameof(input));
        // Preserve the existing no-op semantics of an empty edit over a SQL NULL note.
        return Field == "note" && OriginalNote.Value is null && trimmed.Length == 0 ? OriginalNote : SqlWriteValue.From(trimmed);
    }

    /// <summary>
    /// Advances only this client's confirmed note. Does not refresh originals from foreign fields or assert
    /// that SQL is still at the receipt; caller must fence UI publication by its original/generation.
    /// </summary>
    public SqlNoteWriteBaseline AdvanceConfirmed(SqlWriteIntent intent, SqlWriteExecutionResult result)
    {
        RequireIntent(intent);
        var receipt = SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId, intent, result);
        if (receipt.Changes.Count != 1 || receipt.Changes[0].Target != intent.Changes[0].Target ||
            !receipt.Changes[0].Before.Equals(OriginalNote))
            throw new InvalidOperationException("Only the exact confirmed own note receipt can advance this original.");
        return WithConfirmedValue(receipt.Changes[0].After);
    }

    internal SqlNoteWriteBaseline WithConfirmedValue(SqlWriteValue after) =>
        after.Equals(OriginalNote) ? this : new(this, after);

    internal static bool IsIndependentNumericOwner(SqlSectionIdentity owner)=>owner is
        {Schema32Fixture:true,Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,
            AgreementId:null,BaseContractId:null,Form:"" or "kp",AnnexNumber:""};

    internal SqlNoteWriteBaseline WithNumericOwner(SqlSectionIdentity owner)
    {
        if(!IsIndependentNumericOwner(owner) || !Schema32Fixture || EstimateScalarOnly || ComponentNumeric ||
            NoteOwner is not null || NumericOwner is not null && NumericOwner!=owner || Field!="note" ||
            ParentId is not null || StageSourceId is not null || owner.ContractId!=ContractId || owner.ObjectId!=ObjectId ||
            owner.ProtocolEpoch!=ProtocolEpoch || !Form.MatchesNative(owner.Form))
            throw new SqlWriteDependencyException("Exact independent company numeric owner required.");
        return new(this,SqlWriteValue.From(null),numericOwner:owner);
    }

    // Rebase only the identity values of a confirmed root text receipt.
    // The caller supplies the exact catalog artifact and the checked native rows.
    // Preserve every other old numeric/owner dependency; this is not a new read.
    internal SqlNoteWriteBaseline WithConfirmedRootIdentity(SqlEstimateIdentityOriginal.Row before,SqlEstimateIdentityOriginal.Row terminal,bool companyFinancialRoot=false)
    {
        if(!Schema32Fixture || companyFinancialRoot && !IsIndependentCompanyRootText || EstimateScalarOnly && !companyFinancialRoot && (Field!="note" || NoteOwner is not {Schema32Fixture:true,Kind:"kp",CompanyId:null,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null,AnnexNumber:""}) ||
            ComponentNumeric || ParentId is not null || StageSourceId is not null ||
            Field is not ("note" or "cost_note") && !(companyFinancialRoot && IsIndependentCompanyRootColor) || !Name.Equals(before.Name) || !Unit.Equals(before.Unit) || !CatalogId.Equals(before.Catalog) ||
            PositionId!=before.Id || SystemId!=before.System || before.Parent is not null || before.StageSource is not null ||
            before.SourceOwner is not null || (before with {Name=terminal.Name,Unit=terminal.Unit,Catalog=terminal.Catalog})!=terminal)
            throw new SqlWriteDependencyException("Exact confirmed root identity required.");
        return new(this,OriginalNote,confirmedRoot:terminal);
    }

    // The same SQL row has already proved identity. Decode only the selected
    // text value, retaining exact NULL, field policy and shared identity values.
    internal SqlNoteWriteBaseline WithProjectedText(IDataRecord reader, string field, int ordinal) =>
        new(this, Value(reader, ordinal), field);

    // Only the paired native Snapshot SELECT may decode the distinct note
    // column alongside a full-document color. No value is inferred from the
    // color or from a display string; the ordinary projection stays closed.
    internal SqlNoteWriteBaseline WithPairedEstimateNote(SqlDataReader reader, int ordinal) =>
        new(this, Value(reader, ordinal), "note", pairedEstimateNote: true);

    // Reuse already decoded native identity values; no duplicate strings or SQL columns.
    internal SqlNoteWriteBaseline WithProjectedIdentityText(string field) => field switch
    {
        "name" => new(this, Name, field),
        "unit" => new(this, Unit, field),
        _ => throw new ArgumentException("Exact identity text field required.",nameof(field))
    };

    internal IEnumerable<SqlWriteExpectation> Dependencies(bool requireUnsigned = true, bool requireInEstimate = false,
        bool requireUnsignedColor = false, bool includeIdentityText = true) =>
        PositionDependencies(requireInEstimate, includeIdentityText).Append(SystemDependency())
            .Concat(OwnerDependencies(requireUnsigned, requireUnsignedColor));

    private static SqlWriteExpectation Expected(SqlWriteEntity entity, long id, string field, object? value) =>
        new(new(entity, id, field), SqlWriteValue.From(value));

    // Separate repeated owner/system evidence from per-position originals.
    // The ordinary path emits the identical sequence; large palettes can
    // retain shared evidence once without changing canonical fingerprints.
    internal IEnumerable<SqlWriteExpectation> PositionDependencies(bool requireInEstimate, bool includeIdentityText = true)
    {
        if (!includeIdentityText && !IsPhysicalMaterialRoot)
            throw new ArgumentException("Only a direct physical material note may omit label dependencies.");
        yield return Expected(SqlWriteEntity.Position, PositionId, "system_id", SystemId);
        if (includeIdentityText)
        {
            yield return new(new(SqlWriteEntity.Position, PositionId, "name"), Name);
            yield return new(new(SqlWriteEntity.Position, PositionId, "unit"), Unit);
            yield return new(new(SqlWriteEntity.Position, PositionId, "catalog_item_id"), CatalogId);
        }
        yield return Expected(SqlWriteEntity.Position, PositionId, "parent_id", ParentId);
        yield return Expected(SqlWriteEntity.Position, PositionId, "stage_src", StageSourceId);
        if (requireInEstimate || Field is ("cost_note" or "cost_color")) yield return Expected(SqlWriteEntity.Position, PositionId, "out_of_kp", false);
    }

    internal SqlWriteExpectation SystemDependency() =>
        Expected(SqlWriteEntity.System, SystemId, "contract_id", ContractId);

    internal IEnumerable<SqlWriteExpectation> OwnerDependencies(bool requireUnsigned = true, bool requireUnsignedColor = false)
    {
        if(NumericOwner is {} numeric)
        {
            foreach(var dependency in numeric.Dependencies())yield return dependency;
            yield return Expected(SqlWriteEntity.Contract,ContractId,"locked",false);
            yield break;
        }
        if (NoteOwner is { } owner)
        {
            foreach (var dependency in owner.Dependencies()) yield return dependency;
            yield return Expected(SqlWriteEntity.Contract, ContractId, "locked", Field == "cost_note" && owner.Locked);
            yield break;
        }
        yield return Expected(SqlWriteEntity.Contract, ContractId, "object_id", ObjectId);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "kind", "kp");
        yield return new(new(SqlWriteEntity.Contract, ContractId, "form"), Form);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "company_id", null);
        if (Schema32Fixture)
        {
            yield return Expected(SqlWriteEntity.Contract, ContractId, "agreement_id", null);
            yield return Expected(SqlWriteEntity.Contract, ContractId, "annex_number", "");
            yield return Expected(SqlWriteEntity.Contract, ContractId, "agreement_mapping_present", false);
        }
        if (requireUnsignedColor && Field == "cost_color" ||
            requireUnsigned && Field is not ("cost_note" or "cost_color"))
            yield return Expected(SqlWriteEntity.Contract, ContractId, "locked", false);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "stage_rest", false);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "stage_of", null);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "base_contract_id", null);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "kp_archived", false);
        yield return Expected(SqlWriteEntity.Object, ObjectId, "archived", false);
    }

    internal void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.Changes.Count != 1 || intent.Changes[0].Desired.Value is not (null or string))
            throw new ArgumentException("Exact note intent required.", nameof(intent));
        var canonical = CreateIntent(intent.OperationId, intent.ClientSessionId,
            (string?)intent.Changes[0].Desired.Value ?? "", intent.AtomicGroupId);
        if (intent.RequestFingerprint != canonical.RequestFingerprint)
            throw new ArgumentException("The submitted intent does not belong to this original note baseline.", nameof(intent));
    }

    private static SqlWriteValue Value(IDataRecord reader, int ordinal) =>
        SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal));
}
