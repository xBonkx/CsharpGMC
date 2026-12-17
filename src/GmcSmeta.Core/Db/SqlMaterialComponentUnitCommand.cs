using System.Buffers.Binary;
using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Changes one ordinary non-summary Materials component's unit and catalog link.
/// Parent area, definitions, and linked documents remain separate.</summary>
internal sealed class SqlMaterialComponentUnitCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_material_component_unit";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    private readonly SqlNoteWriteBaseline original;
    private readonly SqlWriteGeneratedIds.RequestIdentity? previous;
    private static readonly int HeaderBytes = SqlWriteGeneratedIds.PayloadBytes(1);
    private static readonly int ProofBytes = HeaderBytes + 2 * sizeof(long);
    private SqlWriteChange Change => Intent.Changes[0];

    internal sealed record CatalogDelta(long? Before, long? After);

    private SqlMaterialComponentUnitCommand(string nonce, SqlNoteWriteBaseline basis, Guid operation, Guid session,
        SqlWriteValue before, SqlWriteValue after, SqlWriteGeneratedIds.RequestIdentity? previous)
    {
        FixtureNonce = nonce;
        original = basis;
        this.previous = previous;
        var target = Target("unit");
        var expectations = basis.Dependencies(requireInEstimate: true)
            .Where(item => item.Target != target && (previous is null || item.Target != Target("catalog_item_id")));
        if (previous is { } history)
            expectations = expectations.Append(new(Target("material_unit_history_operation"), SqlWriteValue.From(history.OperationId.ToString("N"))))
                .Append(new(Target("material_unit_history_fingerprint"), SqlWriteValue.From(history.RequestFingerprint)));
        Intent = new(operation, session, Kind, [new(target, before, after)], expectations,
            protocolEpoch: basis.ProtocolEpoch);
    }

    private SqlWriteTarget Target(string field) => new(SqlWriteEntity.Position, original.PositionId, field);

    internal static SqlMaterialComponentUnitCommand Create(string nonce, SqlScopedNumericCell displayed,
        Guid operation, Guid session, string input)
    {
        var original = displayed.Identity;
        // Only the existing displayed quantity reader proves the child AND
        // parent are not area summaries; purchase originals do not.
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            displayed.Field != SqlPositionNumericField.Quantity ||
            original is not { Schema32Fixture: true, ComponentNumeric: true, ParentId: > 0, StageSourceId: null } ||
            original.ParentId == original.PositionId ||
            original.Unit.Value is not (null or string) || original.CatalogId.Value is not (null or long))
            throw new SqlWriteDependencyException("Недоступен исходный снимок обычной комплектующей.");
        var error = SqlServerDatabase.ValidateCellInput("unit", input, out _, out var trimmed, out _);
        if (error is not null) throw new ArgumentException(error, nameof(input));
        if (Catalog.Key(original.Name.Value as string ?? "", trimmed).Length > 600)
            throw new ArgumentException("Слишком длинное название для справочника.", nameof(input));
        var after = (original.Unit.Value as string ?? "") == trimmed ? original.Unit : SqlWriteValue.From(trimmed);
        return new(nonce, original, operation, session, original.Unit, after, null);
    }

    internal SqlMaterialComponentUnitCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation)
    {
        SqlWriteReceipt.RequireConfirmed(session, Intent, result);
        if (Change.Expected.Equals(Change.Desired))
            throw new InvalidOperationException("No unit edit to undo.");
        return new(FixtureNonce, original, operation, session, Change.Desired, Change.Expected, new(Intent));
    }

    private void RequireExact(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact component unit intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireExact(intent);
        var parent = original.ParentId!.Value;
        // A unit/catalog change affects membership, unlike a numeric cell.
        // Match the exact contract/position gates, not a document read scan.
        return new(SqlPlainPositionRead.IdentityScopes(original).Concat([
            new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Position, parent, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Position, parent, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
            SqlPlainPositionRead.FieldScope(Target("unit"), SqlWriteLockMode.Exclusive),
            SqlPlainPositionRead.FieldScope(Target("catalog_item_id"), SqlWriteLockMode.Exclusive)]));
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Component unit requires terminal journal proof.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireExact(intent);
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Exact owned transaction required.");
        var prior = previous is { } history ? ReadProof(conn, tx, history, default) : null;
        var before = prior is null ? (long?)original.CatalogId.Value : prior.After;
        if (!MatchesNative(conn, tx, Change.Expected, before, default))
            throw new SqlWriteDependencyException("Комплектующая, её родитель или исходный каталог изменились.");
        var after = before;
        if (!Change.Expected.Equals(Change.Desired))
        {
            if (prior is not null)
                after = prior.Before; // restore link, never delete a dictionary entry
            else
            {
                var name = original.Name.Value as string ?? "";
                var unit = Change.Desired.Value as string ?? "";
                var assignedKey = string.IsNullOrWhiteSpace(name) ? null : Catalog.Key(name, unit);
                after = assignedKey is null ? null : SqlServerDatabase.ResolveCellCatalog(conn, tx, assignedKey, name, unit, owned: true);
            }
            ApplyUnit(conn, tx, before, after);
        }
        var delta = new CatalogDelta(before, after);
        var receipt = new SqlWriteReceipt(intent, [new(Change.Target, Change.Expected, Change.Desired)])
            { GeneratedIdentity = EncodeProof(delta) };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        if (!MatchesNative(conn, tx, Change.Desired, after, default) ||
            ReadProof(conn, tx, new(intent), default) != delta)
            throw new SqlWriteDependencyException("После записи журнала не подтверждены единица или каталог комплектующей.");
        return receipt;
    }

    private void ApplyUnit(SqlConnection conn, SqlTransaction tx, long? before, long? after)
    {
        using var update = new SqlCommand("""
            UPDATE dbo.positions SET unit=@after,catalog_item_id=@catalogAfter
            WHERE id=@position AND parent_id=@parent AND system_id=@system
              AND ((unit IS NULL AND @before IS NULL) OR
                 (DATALENGTH(unit)=DATALENGTH(@before) AND CONVERT(varbinary(max),unit)=CONVERT(varbinary(max),@before)))
              AND ((catalog_item_id IS NULL AND @catalogBefore IS NULL) OR catalog_item_id=@catalogBefore);
            """, conn, tx);
        BindPosition(update);
        update.Parameters.Add("@before", SqlDbType.NVarChar, 32).Value = Change.Expected.Value ?? DBNull.Value;
        update.Parameters.Add("@after", SqlDbType.NVarChar, 32).Value = Change.Desired.Value ?? DBNull.Value;
        update.Parameters.Add("@catalogBefore", SqlDbType.BigInt).Value = (object?)before ?? DBNull.Value;
        update.Parameters.Add("@catalogAfter", SqlDbType.BigInt).Value = (object?)after ?? DBNull.Value;
        if (SqlDmlCount.Execute(update) != 1)
            throw new SqlWriteDependencyException("Нативная строка комплектующей изменилась.");
        using var audit = new SqlCommand("""
            INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id)
            VALUES (@ts,@user,N'position',@position,N'update',@details,@contract,@object);
            """, conn, tx);
        audit.Parameters.Add("@position", SqlDbType.BigInt).Value = original.PositionId;
        audit.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.ContractId;
        audit.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
        audit.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        audit.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        audit.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
            $"{original.ContractName} / {original.SystemName} / {original.Name.Value}: unit: «{Change.Expected.Value}» → «{Change.Desired.Value}»";
        if (SqlDmlCount.Execute(audit) != 1)
            throw new SqlWriteDependencyException("Аудит комплектующей не записан.");
    }

    private bool MatchesNative(SqlConnection conn, SqlTransaction tx, SqlWriteValue unit,
        long? catalog, CancellationToken token)
    {
        var rowLock = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH (HOLDLOCK,FORCESEEK)" : "";
        var targetLock = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH (UPDLOCK,HOLDLOCK,FORCESEEK)" : "";
        using var cmd = new SqlCommand($"""
            SELECT pm.epoch,p.name,p.unit,p.catalog_item_id,c.form,p.extra_json,par.extra_json,ci.[key],ci.name,ci.unit
            FROM dbo.positions p{targetLock}
            JOIN dbo.positions par{rowLock} ON par.id=@parent AND p.parent_id=par.id
            JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id
            JOIN dbo.objects o ON o.id=c.object_id
            LEFT JOIN dbo.catalog_items ci{rowLock} ON ci.id=p.catalog_item_id
            CROSS JOIN dbo.gmc_write_protocol pm
            WHERE p.id=@position AND p.system_id=@system AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
              AND c.id=@contract AND o.id=@object AND o.archived=0 AND c.kind=N'kp'
              AND c.locked=0 AND c.stage_of IS NULL AND c.base_contract_id IS NULL AND c.company_id IS NULL
              AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0 AND ISNULL(c.stage_rest,0)=0
              AND pm.id=1 AND pm.protocol_version=2
              AND (p.catalog_item_id IS NULL OR ci.id IS NOT NULL)
              AND ({SqlWriteProtocolAdmission.Fixture32SchemaPredicate})
              {SqlPlainPositionRead.CostTextReceiptEligibility};
            """, conn, tx);
        BindPosition(cmd);
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        if (!r.Read()) return false;
        var budget = new SqlFeedProjectionBudget();
        budget.Charge(r, 1); budget.Charge(r, 2); budget.Charge(r, 4);
        var witness = new SqlNativeValueWitness(bufferedSqlText: true);
        // An id alone can survive a catalog rename. Never relink on Undo/Redo
        // or publish readback against a renamed (or aliased) dictionary row.
        // Narrowly admit exact canonical catalog rows; a mismatched native
        // label is not an invitation to rewrite shared catalog metadata.
        var catalogMatches = true;
        if (catalog.HasValue)
        {
            budget.Charge(r, 7); budget.Charge(r, 8); budget.Charge(r, 9);
            var expectedUnit = unit.Value as string ?? "";
            catalogMatches = original.Name.Value is string name && !string.IsNullOrWhiteSpace(name) &&
                witness.Matches(r, 7, SqlWriteValue.From(Catalog.Key(name, expectedUnit))) &&
                witness.Matches(r, 8, original.Name) && witness.Matches(r, 9, SqlWriteValue.From(expectedUnit));
        }
        return catalogMatches && r.GetGuid(0) == original.ProtocolEpoch && witness.Matches(r, 1, original.Name) &&
            witness.Matches(r, 2, unit) && (r.IsDBNull(3) ? (long?)null : SqlInteger.ReadInt64(r, 3)) == catalog &&
            witness.Matches(r, 4, original.Form) &&
            SqlPurchasePriceOriginal.IsPlainManualArea(r, 5, budget) &&
            SqlPurchasePriceOriginal.IsPlainManualArea(r, 6, budget) && !r.Read() && !r.NextResult();
    }

    private void BindPosition(SqlCommand cmd)
    {
        cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = original.PositionId;
        cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = original.ParentId!.Value;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = original.SystemId;
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadReceiptValues(SqlConnection conn, SqlTransaction tx,
        long contract, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (original.ContractId != contract) return null;
        var delta = ReadProof(conn, tx, new(Intent), token);
        return MatchesNative(conn, tx, Change.Desired, delta.After, token)
            ? new Dictionary<SqlWriteTarget, SqlWriteValue> { [Change.Target] = Change.Desired } : null;
    }

    private CatalogDelta ReadProof(SqlConnection conn, SqlTransaction tx, SqlWriteGeneratedIds.RequestIdentity identity,
        CancellationToken token)
    {
        using var cmd = new SqlCommand(SqlWriteGeneratedIds.ReadPayloadSql, conn, tx);
        SqlWriteGeneratedIds.BindPayloadRead(cmd, identity, ProofBytes);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var payload = SqlWriteGeneratedIds.DecodePayloadRow(r, ProofBytes);
        if (payload is null || r.NextResult())
            throw new InvalidDataException("Missing protected catalog delta.");
        return DecodeProof(payload, identity);
    }

    internal byte[] EncodeProof(CatalogDelta delta)
    {
        var payload = new byte[ProofBytes];
        SqlWriteGeneratedIds.Encode(Intent, FixtureNonce, [original.PositionId]).CopyTo(payload, 0);
        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(HeaderBytes), EncodeId(delta.Before));
        BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(HeaderBytes + sizeof(long)), EncodeId(delta.After));
        return payload;
    }

    internal CatalogDelta DecodeProof(byte[] payload, SqlWriteGeneratedIds.RequestIdentity identity)
    {
        if (payload.Length != ProofBytes ||
            SqlWriteGeneratedIds.Decode(payload[..HeaderBytes], identity, FixtureNonce, 1).Single() != original.PositionId)
            throw new InvalidDataException("Wrong component catalog delta identity.");
        long? Field(int offset)
        {
            var id = BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(offset));
            return id switch { < 0 => throw new InvalidDataException("Invalid native catalog ID."), 0 => null, _ => id };
        }
        return new(Field(HeaderBytes), Field(HeaderBytes + sizeof(long)));
    }

    private static long EncodeId(long? id) => id switch
        { <= 0 => throw new InvalidDataException("Invalid native catalog ID."), null => 0, _ => id.Value };
}
