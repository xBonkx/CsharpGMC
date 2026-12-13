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
    public long ContractId { get; }
    public long PositionId { get; }
    public long SystemId { get; }
    public long ObjectId { get; }
    public SqlWriteValue OriginalNote { get; }
    internal SqlWriteValue Name { get; }
    internal SqlWriteValue Unit { get; }
    internal SqlWriteValue CatalogId { get; }
    internal SqlWriteValue Form { get; }
    internal string ContractName { get; }
    internal string SystemName { get; }

    // No meta HOLDLOCK/range lock: v2 state/membership scopes protect absence/eligibility.
    // Unconverted business writers are rejected by the admitted database's DML guards.
    private const string CandidateSql = """
        SELECT pm.epoch,p.system_id,c.object_id,p.name,p.unit,p.catalog_item_id,p.note,c.name,sy.name,c.form,requested.ordinal
        FROM (VALUES {{targets}}) requested(contract_id,position_id,ordinal)
        JOIN dbo.positions p ON p.id=requested.position_id JOIN dbo.systems sy ON sy.id=p.system_id
        JOIN dbo.contracts c ON c.id=sy.contract_id JOIN dbo.objects o ON o.id=c.object_id
        CROSS JOIN dbo.gmc_write_protocol pm
        WHERE c.id=requested.contract_id AND pm.id=1 AND pm.protocol_version=2
          AND EXISTS(SELECT 1 FROM dbo.meta sv WHERE sv.[key]=N'schema_version' AND sv.[value]=N'28')
          AND c.kind=N'kp' AND c.stage_of IS NULL AND c.base_contract_id IS NULL
          AND c.company_id IS NULL AND c.form IN (N'',N'kp')
          AND c.locked=0 AND ISNULL(c.stage_rest,0)=0 AND o.archived=0
          AND p.parent_id IS NULL AND p.stage_src IS NULL
          AND NOT EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)
          AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)
        ORDER BY requested.ordinal;
        """;

    private SqlNoteWriteBaseline(SqlDataReader reader, long contractId, long positionId)
    {
        ProtocolEpoch = reader.GetGuid(0);
        ContractId = contractId;
        PositionId = positionId;
        SystemId = SqlInteger.ReadInt64(reader, 1);
        ObjectId = SqlInteger.ReadInt64(reader, 2);
        Name = Value(reader, 3);
        Unit = Value(reader, 4);
        CatalogId = SqlWriteValue.From(reader.IsDBNull(5) ? null : SqlInteger.ReadInt64(reader, 5));
        OriginalNote = Value(reader, 6);
        ContractName = reader.IsDBNull(7) ? "" : reader.GetString(7);
        SystemName = reader.IsDBNull(8) ? "" : reader.GetString(8);
        Form = Value(reader, 9);
    }

    private SqlNoteWriteBaseline(SqlNoteWriteBaseline original, SqlWriteValue after)
    {
        ProtocolEpoch = original.ProtocolEpoch; ContractId = original.ContractId; PositionId = original.PositionId;
        SystemId = original.SystemId; ObjectId = original.ObjectId; Name = original.Name; Unit = original.Unit;
        CatalogId = original.CatalogId; Form = original.Form; ContractName = original.ContractName; SystemName = original.SystemName; OriginalNote = after;
    }

    public static SqlNoteWriteBaseline ReadOriginal(string connectionString, long contractId, long positionId) =>
        ReadOriginals(connectionString, [(contractId, positionId)])[0];

    /// <summary>One Snapshot and one bounded query batch. Publish these originals before accepting edits.</summary>
    public static IReadOnlyList<SqlNoteWriteBaseline> ReadOriginals(string connectionString,
        IEnumerable<(long ContractId, long PositionId)> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var requested = BoundedTargets(targets);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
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
        SqlServerWorkspace.RequirePilotDatabase(connection.ConnectionString);
        var requested = BoundedTargets(targets);
        return ReadCurrentMany(connection, transaction, requested);
    }

    private static (long ContractId, long PositionId)[] BoundedTargets(IEnumerable<(long ContractId, long PositionId)> targets)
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
        if (targets.Count is < 1 or > MaxRefreshPositions)
            throw new ArgumentOutOfRangeException(nameof(targets));
        using var command = new SqlCommand { Connection = conn, Transaction = tx };
        var values = new string[targets.Count];
        for (var index = 0; index < targets.Count; index++)
        {
            var suffix = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            values[index] = "(@contract" + suffix + ",@position" + suffix + "," + suffix + ")";
            command.Parameters.Add("@position" + suffix, SqlDbType.BigInt).Value = targets[index].PositionId;
            command.Parameters.Add("@contract" + suffix, SqlDbType.BigInt).Value = targets[index].ContractId;
        }
        command.CommandText = CandidateSql.Replace("{{targets}}", string.Join(",", values));
        using var reader = command.ExecuteReader();
        var result = new SqlNoteWriteBaseline[targets.Count];
        for (var index = 0; index < targets.Count; index++)
        {
            if (!reader.Read() || reader.GetInt32(10) != index)
                throw new SqlWriteDependencyException("Note target is missing, protected, linked or outside the supported original scope.");
            result[index] = new(reader, targets[index].ContractId, targets[index].PositionId);
        }
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous or unexpected note original result.");
        return Array.AsReadOnly(result);
    }

    public SqlWriteIntent CreateIntent(Guid operationId, Guid clientSessionId, string input, Guid? atomicGroupId = null)
    {
        var desired = DesiredFromInput(input);
        return new(operationId, clientSessionId, SqlNoteWriteAdapter.CommandKind,
            [new(new(SqlWriteEntity.Position, PositionId, "note"), OriginalNote, desired)], Dependencies(), atomicGroupId, ProtocolEpoch);
    }

    internal SqlWriteValue DesiredFromInput(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var trimmed = input.Trim();
        // Preserve the existing no-op semantics of an empty edit over a SQL NULL note.
        return OriginalNote.Value is null && trimmed.Length == 0 ? OriginalNote : SqlWriteValue.From(trimmed);
    }

    /// <summary>
    /// Advances only this client's confirmed note. Does not refresh originals from foreign fields or assert
    /// that SQL is still at the receipt; caller must fence UI publication by its original/generation.
    /// </summary>
    public SqlNoteWriteBaseline AdvanceConfirmed(SqlWriteIntent intent, SqlWriteExecutionResult result)
    {
        RequireIntent(intent);
        if (result.State != SqlWriteExecutionState.ConfirmedApplied || result.Receipt is not { } receipt ||
            receipt.OperationId != intent.OperationId || receipt.ClientSessionId != intent.ClientSessionId ||
            receipt.RequestFingerprint != intent.RequestFingerprint || receipt.Changes.Count != 1 ||
            receipt.Changes[0].Target != intent.Changes[0].Target || !receipt.Changes[0].Before.Equals(OriginalNote))
            throw new InvalidOperationException("Only the exact confirmed own note receipt can advance this original.");
        return WithConfirmedValue(receipt.Changes[0].After);
    }

    internal SqlNoteWriteBaseline WithConfirmedValue(SqlWriteValue after) =>
        after.Equals(OriginalNote) ? this : new(this, after);

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        SqlWriteExpectation Expected(SqlWriteEntity entity, long id, string field, object? value) => new(new(entity, id, field), SqlWriteValue.From(value));
        yield return Expected(SqlWriteEntity.Position, PositionId, "system_id", SystemId);
        yield return new(new(SqlWriteEntity.Position, PositionId, "name"), Name);
        yield return new(new(SqlWriteEntity.Position, PositionId, "unit"), Unit);
        yield return new(new(SqlWriteEntity.Position, PositionId, "catalog_item_id"), CatalogId);
        yield return Expected(SqlWriteEntity.Position, PositionId, "parent_id", null);
        yield return Expected(SqlWriteEntity.Position, PositionId, "stage_src", null);
        yield return Expected(SqlWriteEntity.System, SystemId, "contract_id", ContractId);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "object_id", ObjectId);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "kind", "kp");
        yield return new(new(SqlWriteEntity.Contract, ContractId, "form"), Form);
        yield return Expected(SqlWriteEntity.Contract, ContractId, "company_id", null);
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

    private static SqlWriteValue Value(SqlDataReader reader, int ordinal) =>
        SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal));
}
