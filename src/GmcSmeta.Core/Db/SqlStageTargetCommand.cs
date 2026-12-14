using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Stage target confirmation and its derived parent money are one
/// operation. The original signed-target policy is retained: assigning a
/// non-null target is a lifecycle barrier, not a reversible cell edit.</summary>
internal sealed class SqlStageTargetCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_stage_target";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;

    internal sealed record StageMoney(long Id, bool Rest, bool Locked, string? Form,
        SqlWriteValue Target, SqlWriteValue Mode, SqlWriteValue Percent, SqlWriteValue Smr, SqlWriteValue Transport);
    internal sealed record NativeMoney(SqlWriteValue Mode, SqlWriteValue Smr, SqlWriteValue Transport,
        IReadOnlyList<StageMoney> Stages);
    internal sealed record Original(SqlStageRenameCommand.Original Identity, NativeMoney Money,
        decimal ParentSmr, decimal ParentTransport, string Digest);
    private readonly Original original;
    private readonly decimal? sum;
    private readonly bool refreshParent;
    private readonly SqlWriteScopePlan scope;

    private SqlStageTargetCommand(string nonce, Original original, decimal? sum, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || sum is < 0m || sum > NumberText.MaxNumber)
            throw new ArgumentException("Недопустимая сумма договора или идентификатор стенда.");
        FixtureNonce = nonce;
        this.original = original;
        this.sum = sum;
        var h = original.Identity;
        var money = original.Money;
        refreshParent = sum is not null || money.Stages.Any(s => !s.Rest && s.Target.Value is not null);
        var changes = new List<SqlWriteChange>
        {
            new(Target(h.StageId, "stage_sum"), money.Stages.Single(s => s.Id == h.StageId).Target,
                SqlWriteValue.From(sum is null ? null : (object)(double)sum.Value))
        };
        if (refreshParent)
        {
            changes.Add(new(Target(h.FullId, "smr_mode"), money.Mode, SqlWriteValue.From("sum")));
            changes.Add(new(Target(h.FullId, "smr_amount"), money.Smr, SqlWriteValue.From((double)original.ParentSmr)));
            changes.Add(new(Target(h.FullId, "transport_amount"), money.Transport, SqlWriteValue.From((double)original.ParentTransport)));
        }
        Intent = new(operation, session, FixtureKind, changes,
            [new(Target(h.FullId, "stage_target_snapshot"), SqlWriteValue.From(original.Digest))],
            protocolEpoch: h.Epoch);
        var requests = SqlStageRenameCommand.IdentityScopes(h).ToList();
        // The parent aggregate genuinely depends on every member, not the
        // rest of the database. All stage writers must share these fences.
        foreach (var id in money.Stages.Select(s => s.Id).Append(h.FullId))
            requests.Add(new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive));
        requests.Add(new(new(SqlWriteEntity.Contract, h.FullId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        requests.Add(new(new(SqlWriteEntity.Contract, h.FullId, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        if (h.AgreementId is long agreement)
            requests.Add(new(new(SqlWriteEntity.Agreement, agreement, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Exclusive));
        scope = new(requests.Concat(Intent.Expectations.Select(e => SqlPlainPositionRead.FieldScope(e.Target, SqlWriteLockMode.Shared)))
            .Concat(Intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Contract, id, field);

    // Keep SQL-native NULL and float values in the receipt and membership
    // proof. Rounded arithmetic is only used by the shared legacy calculator.
    private static NativeMoney ReadNative(SqlConnection conn, SqlTransaction tx,
        SqlStageRenameCommand.Original h, CancellationToken token)
    {
        using var cmd = new SqlCommand("""
            SELECT smr_mode,smr_amount,transport_amount FROM dbo.contracts WHERE id=@full;
            SELECT s.id,s.stage_rest,s.locked,s.form,s.stage_sum,s.smr_mode,s.smr_percent,s.smr_amount,s.transport_amount,
                CASE WHEN s.object_id=f.object_id AND s.kind=N'kp' AND s.base_contract_id IS NULL
                    AND (s.agreement_id=f.agreement_id OR (s.agreement_id IS NULL AND f.agreement_id IS NULL))
                    AND (s.company_id=f.company_id OR (s.company_id IS NULL AND f.company_id IS NULL))
                    AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                        WHERE ml.document_id=s.id AND (f.agreement_id IS NULL OR ml.agreement_id<>f.agreement_id))
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta m
                        WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),s.id) AND m.[value] IS NOT NULL)
                    THEN 1 ELSE 0 END
            FROM dbo.contracts s JOIN dbo.contracts f ON f.id=s.stage_of
            WHERE f.id=@full ORDER BY s.id;
            """, conn, tx);
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = h.FullId;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        SqlWriteValue Text(int col) => SqlWriteValue.From(reader.IsDBNull(col) ? null : reader.GetString(col));
        SqlWriteValue Number(int col) => SqlWriteValue.From(reader.IsDBNull(col) ? null : (object)reader.GetDouble(col));
        if (!reader.Read()) throw new SqlWriteDependencyException("Нет полного КП для расчёта суммы этапа.");
        var mode = Text(0); var smr = Number(1); var transport = Number(2);
        if (reader.Read() || !reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначный состав полного КП.");
        var rows = new List<StageMoney>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (rows.Count >= 200 || reader.IsDBNull(1) || reader.IsDBNull(2) || reader.GetInt32(9) != 1)
                throw new SqlWriteDependencyException("Состав этапов вне проверенной области.");
            rows.Add(new(SqlInteger.ReadInt64(reader, 0), SqlFlag.Read(reader, 1), SqlFlag.Read(reader, 2),
                reader.IsDBNull(3) ? null : reader.GetString(3), Number(4), Text(5), Number(6), Number(7), Number(8)));
        }
        if (reader.NextResult() || rows.Count(s => s.Id == h.StageId) != 1)
            throw new SqlWriteDependencyException("Этап изменил принадлежность.");
        return new(mode, smr, transport, Array.AsReadOnly(rows.ToArray()));
    }

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        CancellationToken token = default)
    {
        var h = SqlStageRenameCommand.Read(conn, tx, fullId, stageId, token);
        var money = ReadNative(conn, tx, h, token);
        var stage = money.Stages.Single(s => s.Id == stageId);
        if (stage.Rest || stage.Locked || stage.Target.Value is not null)
            throw new SqlWriteDependencyException("Сумма подписанного этапа не изменяется.");
        var plan = SqlServerStages.ReadParentMoney(conn, tx, fullId, force: true)
            ?? throw new SqlWriteDependencyException("Нет расчётного состава этапов.");
        token.ThrowIfCancellationRequested();
        return new(h, money, plan.Smr, plan.Transport,
            SqlActSignatureCommand.Digest(new { h, money, plan.Smr, plan.Transport }));
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce, long fullId, long stageId,
        CancellationToken token = default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce,
        (conn, tx, ct) => Read(conn, tx, fullId, stageId, ct), token);

    internal static SqlStageTargetCommand CreateOwnedSchema32(string nonce, Original original, decimal? sum,
        Guid operation, Guid session) => new(nonce, original, sum, operation, session);

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact stage target intent required.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var h = original.Identity;
        var current = Read(conn, tx, h.FullId, h.StageId);
        if (current.Digest != original.Digest || current.Identity != h ||
            !current.Money.Stages.SequenceEqual(original.Money.Stages))
            throw new SqlWriteDependencyException("Состав этапов или суммы изменились после подтверждения.");
        var desired = SqlWriteValue.From(sum is null ? null : (object)(double)sum.Value);
        if (sum is not null) SqlServerStages.WriteStageTarget(conn, tx, h.FullId, h.StageId, sum);
        if (refreshParent)
            SqlServerStages.WriteParentMoney(conn, tx, h.FullId, current.ParentSmr, current.ParentTransport);
        var after = ReadNative(conn, tx, h, default);
        var expectedRows = current.Money.Stages.Select(s => s.Id == h.StageId ? s with { Target = desired } : s);
        if (!after.Stages.SequenceEqual(expectedRows) ||
            !after.Mode.Equals(refreshParent ? SqlWriteValue.From("sum") : current.Money.Mode) ||
            !after.Smr.Equals(refreshParent ? SqlWriteValue.From((double)current.ParentSmr) : current.Money.Smr) ||
            !after.Transport.Equals(refreshParent ? SqlWriteValue.From((double)current.ParentTransport) : current.Money.Transport))
            throw new InvalidDataException("Сумма этапа или пересчёт полного КП не подтверждены.");
        return new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected,
            c.Target.Id == h.StageId ? after.Stages.Single(s => s.Id == h.StageId).Target :
            c.Target.Field switch { "smr_mode" => after.Mode, "smr_amount" => after.Smr,
                "transport_amount" => after.Transport, _ => throw new InvalidDataException("Unexpected stage receipt target.") })));
    }
}
