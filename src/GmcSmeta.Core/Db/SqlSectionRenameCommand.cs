using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact small structural original for an ordinary unsigned, unlinked
/// schema28 KP. A rename is not permission to move, insert or delete a section.</summary>
public sealed class SqlSectionRenameOriginal
{
    internal SqlSectionIdentity Identity { get; }
    public long ContractId => Identity.ContractId;
    public Guid ProtocolEpoch => Identity.ProtocolEpoch;
    public long SystemId { get; }
    public long? ParentId { get; }
    public int Order { get; }
    public string Name { get; }
    internal long? StageSource { get; }
    internal sealed record NativeCollateral(long? SmrBits, string? Heading, string? SourceNumber);
    internal NativeCollateral? Collateral { get; private init; }

    internal static NativeCollateral ReadCollateral(DbDataReader reader) =>
        new(reader.IsDBNull(4) ? null : BitConverter.DoubleToInt64Bits(reader.GetDouble(4)),
            reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6));

    private SqlSectionRenameOriginal(SqlSectionIdentity identity, long systemId, long? parentId, int order, string name,long? stageSource=null)
    { Identity = identity; SystemId = systemId; ParentId = parentId; Order = order; Name = name; StageSource=stageSource; }

    internal static SqlSectionRenameOriginal FromDisplayed(SqlSectionIdentity identity,
        EstimateDocument document, int systemId)
    {
        if (!identity.Schema32Fixture || identity.ContractId != document.ContractId || document.Locked ||
            identity.Locked || document.NativeSectionOrders is not { } native ||
            !native.TryGetValue(systemId, out var order) || order is null ||
            document.NativeSectionSources is not { } sources || !sources.TryGetValue(systemId,out var stageSource))
            throw new SqlWriteDependencyException("Exact displayed section original is unavailable.");
        var row = document.Rows.SingleOrDefault(r => r.IsSystem && r.SystemId == systemId);
        // The reviewed native column is NOT NULL, but historical empty names are legal.
        // Forward input still requires a nonempty name; an own inverse must restore the exact original.
        if (row is null || row.Name.Length > 255)
            throw new SqlWriteDependencyException("Exact displayed section name is unavailable.");
        return new(identity, systemId, row.ParentSystemId, order.Value, row.Name,stageSource);
    }

    internal static SqlSectionRenameOriginal Read(SqlConnection conn, SqlTransaction tx, long contractId,
        long systemId, CancellationToken token = default, bool schema32Fixture = false,
        bool readCollateral = false, SqlServerWorkspace.WorkspaceAuditEvidence? audit = null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, contractId, token);
        if (systemId <= 0) throw new ArgumentOutOfRangeException(nameof(systemId));
        // Reuse the already audited KP eligibility query. Keep only the exact
        // identity and one structural row; do not capture position/Undo tables.
        var identitySql = schema32Fixture ? SqlSectionOrderOriginal.RenameOrderIdentitySql
            : SqlTotalsArticleOriginal.OriginalSql;
        var collateralColumns = readCollateral ? ",sy.smr_amount,sy.heading,sy.source_num" : "";
        var auditSql = audit is null ? "" : """
            SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
            FROM dbo.change_log WHERE id=@auditId AND ts=@auditTime;
            """;
        using var cmd = new SqlCommand(identitySql + "\n" + $$"""
            SELECT sy.parent_id,sy.[order],sy.name,sy.stage_sys_src{{collateralColumns}} FROM dbo.systems sy
            WHERE sy.id=@system AND sy.contract_id=@id AND (@owned=1 OR sy.stage_sys_src IS NULL)
              AND (sy.parent_id IS NULL OR EXISTS(
                  SELECT 1 FROM dbo.systems root WHERE root.id=sy.parent_id
                    AND root.contract_id=@id AND root.parent_id IS NULL AND (@owned=1 OR root.stage_sys_src IS NULL)))
              AND NOT EXISTS(SELECT 1 FROM dbo.systems child WHERE child.parent_id=sy.id
                    AND (child.contract_id<>@id OR sy.parent_id IS NOT NULL))
              AND (@owned=1 OR (
                  NOT EXISTS(SELECT 1 FROM dbo.systems linked WHERE linked.stage_sys_src=sy.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=@id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.positions p ON p.id=al.position_id
                        WHERE p.system_id=sy.id)
                  AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.positions linked ON linked.stage_src=p.id
                        WHERE p.system_id=sy.id)));
            """ + auditSql, conn, tx);
        if (audit is not null)
        {
            cmd.Parameters.Add("@auditId", SqlDbType.BigInt).Value = audit.AuditId;
            cmd.Parameters.Add("@auditTime", SqlDbType.DateTime2).Value = audit.Timestamp;
        }
        cmd.Parameters.Add("@owned", SqlDbType.Bit).Value = schema32Fixture;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        var identity = schema32Fixture ? SqlSectionIdentity.ReadOwned(reader,contractId,token) :
            SqlSectionIdentity.FromLegacy(SqlTotalsArticleOriginal.ReadCurrentResult(reader,contractId,token));
        if (identity.Locked)
            throw new SqlWriteDependencyException("Signed estimate cannot rename a section.");
        if (!reader.NextResult() || !reader.Read() || reader.IsDBNull(1) || reader.IsDBNull(2))
            throw new SqlWriteDependencyException("Section is missing, linked or outside the narrow rename scope.");
        var parent = reader.IsDBNull(0) ? (long?)null : SqlInteger.ReadInt64(reader, 0);
        var order = SqlInteger.ReadInt32(reader, 1);
        var name = reader.GetString(2);
        var stageSource=reader.IsDBNull(3)?(long?)null:SqlInteger.ReadInt64(reader,3);
        var collateral = readCollateral ? ReadCollateral(reader) : null;
        if (name.Length > 255 || reader.Read())
            throw new SqlWriteDependencyException("Exact reversible section name unavailable.");
        if (audit is not null)
        {
            if (!reader.NextResult())
                throw new DBConcurrencyException("No section rename audit proof.");
            SqlServerWorkspace.RequireExactWorkspaceAudit(reader, audit);
        }
        else if (reader.NextResult())
            throw new SqlWriteDependencyException("Exact reversible section name unavailable.");
        token.ThrowIfCancellationRequested();
        return new(identity, systemId, parent, order, name,stageSource) { Collateral = collateral };
    }

    public static SqlSectionRenameOriginal Capture(SqlConnection conn, SqlTransaction tx, long contractId,
        long systemId, CancellationToken token = default)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        return Read(conn, tx, contractId, systemId, token);
    }

    public static Task<SqlSectionRenameOriginal> CaptureAsync(string connectionString, long contractId,
        long systemId, CancellationToken token = default) =>
        SqlFeedSnapshot.RunAsync(connectionString, (conn, tx, ct) => Capture(conn, tx, contractId, systemId, ct), token);

    internal static Task<SqlSectionRenameOriginal> CaptureOwnedSchema32Async(string cs, string nonce, long contractId,
        long systemId, CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
            (conn, tx, ct) => Read(conn, tx, contractId, systemId, ct, schema32Fixture: true), token);

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach (var e in Identity.Dependencies()) yield return e;
        yield return new(new(SqlWriteEntity.Contract, ContractId, "locked"), SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.System, SystemId, "contract_id"), SqlWriteValue.From(ContractId));
        yield return new(new(SqlWriteEntity.System, SystemId, "parent_id"), SqlWriteValue.From(ParentId));
        yield return new(new(SqlWriteEntity.System, SystemId, "order"), SqlWriteValue.From(Order));
        yield return new(new(SqlWriteEntity.System, SystemId, "stage_sys_src"), SqlWriteValue.From(StageSource));
    }

    internal bool SameScope(SqlSectionRenameOriginal current) =>
        Identity==current.Identity && SystemId == current.SystemId &&
        ParentId == current.ParentId && Order == current.Order && StageSource==current.StageSource;

    internal SqlSectionRenameOriginal WithName(string name) =>
        new(Identity, SystemId, ParentId, Order, name,StageSource);
}

/// <summary>Conservative exact section rename. Contract structure/state/membership
/// are serialized for the short proof and mutation, not tied to meta.rev. The
/// receipt contains only the owned name; unrelated cell changes are not originals.</summary>
public sealed class SqlSectionRenameCommand : ISqlWriteAdapter
{
    public const string CommandKind = "section_rename";
    public const string HistoryKind = "section_rename_history";
    internal const string FixtureKind = "fixture32_section_rename";
    internal string? FixtureNonce { get; }
    private readonly SqlSectionRenameOriginal original;
    private readonly SqlWriteScopePlan scope;
    public SqlWriteIntent Intent { get; }
    public string Kind => Intent.Kind;

    private SqlSectionRenameCommand(SqlSectionRenameOriginal original, SqlWriteIntent intent, string? fixtureNonce = null)
    {
        FixtureNonce = fixtureNonce;
        this.original = original;
        Intent = intent;
        scope = new(original.Identity.IdentityScopes()
            .Concat([
                new(new(SqlWriteEntity.System, original.SystemId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.System, original.SystemId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Exclusive)])
            .Concat(intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    public static SqlSectionRenameCommand Create(SqlSectionRenameOriginal original, Guid operationId, Guid session, string name) =>
        CreateCore(original, operationId, session, name, null);

    internal static SqlSectionRenameCommand CreateOwnedSchema32(string nonce, SqlSectionRenameOriginal original,
        Guid operationId, Guid session, string name)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new InvalidOperationException("Exact owned fixture nonce required.");
        return CreateCore(original, operationId, session, name, nonce);
    }

    private static SqlSectionRenameCommand CreateCore(SqlSectionRenameOriginal original, Guid operationId,
        Guid session, string name, string? fixtureNonce)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (original.Identity.Schema32Fixture != (fixtureNonce is not null))
            throw new ArgumentException("Section original belongs to a different schema route.", nameof(original));
        var next = (name ?? "").Trim();
        if (next.Length is < 1 or > 255) throw new ArgumentException("Название раздела должно содержать 1–255 символов.", nameof(name));
        return new(original, new(operationId, session, fixtureNonce is null ? CommandKind : FixtureKind,
            [new(new(SqlWriteEntity.System, original.SystemId, "name"), SqlWriteValue.From(original.Name),
                SqlWriteValue.From(next))], original.Dependencies(), protocolEpoch: original.ProtocolEpoch), fixtureNonce);
    }

    public SqlSectionRenameCommand CreateInverse(Guid ownerSession, SqlWriteExecutionResult result, Guid operationId)
    {
        var inverse = SqlWriteUndoStep.FromConfirmed(ownerSession, Intent, result).CreateInverse(operationId, FixtureNonce is null ? HistoryKind : FixtureKind);
        return new(original.WithName((string)Intent.Changes[0].Desired.Value!), inverse, FixtureNonce);
    }

    // After COMMIT the name alone does not prove that the same structural
    // owner/parent/order still exists. Keep the receipt valid but refuse
    // publication/history if a peer superseded the native dependency scope.
    internal bool MatchesReadbackScope(SqlSectionRenameOriginal current) => original.SameScope(current);

    private void RequireIntent(SqlWriteIntent intent)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (Intent.RequestFingerprint != intent.RequestFingerprint)
            throw new ArgumentException("Exact prepared section rename required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    internal bool RequiresOwnedJournalProof => FixtureNonce is not null;

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        RequiresOwnedJournalProof ? throw new InvalidOperationException("Owned section rename requires terminal proof after the journal.")
            : ApplyCore(conn, tx, intent, recordBeforeTerminalProof: false);

    internal SqlWriteReceipt ApplyAndRecordOwned(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        RequiresOwnedJournalProof ? ApplyCore(conn, tx, intent, recordBeforeTerminalProof: true)
            : throw new InvalidOperationException("Exact owned section rename required.");

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
        bool recordBeforeTerminalProof)
    {
        RequireIntent(intent);
        // Observe collateral after taking the existing system-structure fence.
        // Do not compare it to dialog-time values or include it in Undo.
        var current = SqlSectionRenameOriginal.Read(conn, tx, original.ContractId, original.SystemId,
            schema32Fixture: FixtureNonce is not null, readCollateral: recordBeforeTerminalProof);
        if (!original.SameScope(current))
            throw new SqlWriteDependencyException("Section structure or document changed.");
        var change = intent.Changes.Single();
        var observed = SqlWriteValue.From(current.Name);
        if (!change.Expected.Equals(observed))
            throw new SqlWriteConflictException(new(change.Target, change.Expected, observed, change.Desired, false));
        var changed = !observed.Equals(change.Desired);
        var (before, audit) = changed ? WriteSectionName(conn, tx, intent, change, current) : (observed, null);
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, before, change.Desired)]);
        if (!changed && !recordBeforeTerminalProof) return receipt;
        // OUTPUT inserted precedes both audit and journal AFTER triggers. Use
        // the existing terminal native reader once, after the last write.
        // An owned no-op has no business DML, but its journal still has triggers.
        if (recordBeforeTerminalProof) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        var confirmed = SqlSectionRenameOriginal.Read(conn, tx, original.ContractId, original.SystemId,
            schema32Fixture: FixtureNonce is not null, readCollateral: recordBeforeTerminalProof, audit: audit);
        if (!original.SameScope(confirmed) || !change.Desired.Equals(SqlWriteValue.From(confirmed.Name)) ||
            current.Collateral != confirmed.Collateral)
            throw new SqlWriteDependencyException("Exact section rename readback failed.");
        return receipt;
    }

    private (SqlWriteValue Before, SqlServerWorkspace.WorkspaceAuditEvidence? Audit) WriteSectionName(
        SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, SqlWriteChange change, SqlSectionRenameOriginal current)
    {
        // Binary CAS avoids collation-dependent equality (case, trailing blanks).
        var captureAudit = RequiresOwnedJournalProof;
        var auditDeclaration = captureAudit ? "DECLARE @audit TABLE(id bigint NOT NULL, ts datetime2 NOT NULL);" : "";
        var auditOutput = captureAudit ? "OUTPUT INSERTED.id,INSERTED.ts INTO @audit" : "";
        var result = captureAudit ? "SELECT before_name,after_name,id,ts FROM @actual CROSS JOIN @audit;"
            : "SELECT before_name,after_name FROM @actual;";
        using var cmd = new SqlCommand($$"""
            SET NOCOUNT ON;
            DECLARE @actual TABLE(before_name nvarchar(255),after_name nvarchar(255));
            {{auditDeclaration}}
            UPDATE dbo.systems SET name=@next
                OUTPUT deleted.name,inserted.name INTO @actual
                WHERE id=@system AND contract_id=@contract
                  AND DATALENGTH(name)=DATALENGTH(@old)
                  AND CONVERT(varbinary(max),name)=CONVERT(varbinary(max),@old)
                  AND ([order]=@order) AND (parent_id=@parent OR (parent_id IS NULL AND @parent IS NULL))
                  AND (stage_sys_src=@source OR (stage_sys_src IS NULL AND @source IS NULL));
            IF @@ROWCOUNT<>1 THROW 51007,'Section rename original changed',1;
            INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id)
                {{auditOutput}} VALUES(@time,@user,N'system',@system,N'rename',@details,@contract,@object);
            IF @@ROWCOUNT<>1 THROW 51007,'Section rename audit incomplete',1;
            {{result}}
            """, conn, tx);
        cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = original.SystemId;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = original.ContractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.Identity.ObjectId;
        cmd.Parameters.Add("@old", SqlDbType.NVarChar, 255).Value = current.Name;
        cmd.Parameters.Add("@next", SqlDbType.NVarChar, 255).Value = change.Desired.Value!;
        cmd.Parameters.Add("@order", SqlDbType.Int).Value = original.Order;
        cmd.Parameters.Add("@parent", SqlDbType.BigInt).Value = (object?)original.ParentId ?? DBNull.Value;
        cmd.Parameters.Add("@source", SqlDbType.BigInt).Value = (object?)original.StageSource ?? DBNull.Value;
        cmd.Parameters.Add("@time", SqlDbType.DateTime2).Value = DateTime.Now;
        var user = Environment.UserName;
        if (captureAudit) user = user[..Math.Min(user.Length, 64)];
        var details = $"«{current.Name}» → «{change.Desired.Value}»; op={intent.OperationId:N}";
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = user;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        using var reader = cmd.ExecuteReader();
        if (reader.FieldCount != (captureAudit ? 4 : 2) || !reader.Read())
            throw new InvalidDataException("Missing section rename receipt.");
        var before = SqlWriteValue.From(reader.GetString(0));
        if (!change.Expected.Equals(before) || !change.Desired.Equals(SqlWriteValue.From(reader.GetString(1))))
            throw new InvalidDataException("Unexpected section rename receipt values.");
        SqlServerWorkspace.WorkspaceAuditEvidence? audit = null;
        if (captureAudit)
        {
            var id = reader.GetInt64(2);
            if (id <= 0) throw new InvalidDataException("Missing section rename audit ID.");
            audit = new(id, reader.GetDateTime(3), user, "system", original.SystemId,
                "rename", details, original.ContractId, original.Identity.ObjectId);
        }
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous section rename receipt.");
        return (before, audit);
    }
}
