using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Owned stage lifecycle deletion. The exact validated trash
/// snapshot, existing row deletion, remainder refresh and receipt commit as
/// one operation. Restoration remains a separate reviewed lifecycle action.</summary>
internal sealed class SqlStageDeleteCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_stage_delete";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;

    internal sealed record Context(SqlStageTargetCommand.Original Financial,
        SqlStageCreationCommand.Original Group, string? RestDigest,
        decimal ParentSmrAfter, decimal ParentTransportAfter);
    internal sealed record Original(Context Context, SqlServerTrash.StageDeletionProof Proof);
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;
    private readonly bool refreshParent;
    private readonly (decimal Smr, decimal Transport) expectedParent;

    private SqlStageDeleteCommand(string nonce, Original original, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _))
            throw new ArgumentException("Exact owned fixture nonce required.");
        FixtureNonce = nonce;
        this.original = original;
        var context = original.Context;
        var h = context.Financial.Identity;
        var money = context.Financial.Money;
        refreshParent = money.Stages.Any(s => !s.Rest && s.Target.Value is not null);
        expectedParent = (context.ParentSmrAfter, context.ParentTransportAfter);
        var changes = new List<SqlWriteChange>
        {
            new(Target(h.StageId, "stage_exists"), SqlWriteValue.From(true), SqlWriteValue.From(false)),
            new(Target(h.StageId, "stage_trash_snapshot"), SqlWriteValue.From(null), SqlWriteValue.From(original.Proof.Digest)),
            new(Target(h.FullId, "stage_membership"), SqlWriteValue.From(Membership(money.Stages)),
                SqlWriteValue.From(Membership(money.Stages.Where(s => s.Id != h.StageId))))
        };
        if (refreshParent)
        {
            changes.Add(new(Target(h.FullId, "smr_mode"), money.Mode, SqlWriteValue.From("sum")));
            changes.Add(new(Target(h.FullId, "smr_amount"), money.Smr, SqlWriteValue.From((double)expectedParent.Smr)));
            changes.Add(new(Target(h.FullId, "transport_amount"), money.Transport, SqlWriteValue.From((double)expectedParent.Transport)));
        }
        Intent = new(operation, session, FixtureKind, changes,
            [new(Target(h.FullId, "stage_delete_snapshot"), SqlWriteValue.From(SqlActSignatureCommand.Digest(original)))],
            protocolEpoch: h.Epoch);
        var requests = SqlStageRenameCommand.IdentityScopes(h).ToList();
        requests.Add(new(new(SqlWriteEntity.Object, h.ObjectId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared));
        requests.Add(new(new(SqlWriteEntity.Object, h.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
        if (h.AgreementId is long agreement)
        {
            requests.Add(new(new(SqlWriteEntity.Agreement, agreement, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive));
            requests.Add(new(new(SqlWriteEntity.Agreement, agreement, SqlWriteScopeRole.Aggregate), SqlWriteLockMode.Shared));
        }
        foreach (var id in money.Stages.Select(s => s.Id).Append(h.FullId))
            requests.Add(new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive));
        foreach (var role in new[] { SqlWriteScopeRole.Membership, SqlWriteScopeRole.Structure, SqlWriteScopeRole.Aggregate })
            requests.Add(new(new(SqlWriteEntity.Contract, h.FullId, role), SqlWriteLockMode.Exclusive));
        foreach (var role in new[] { SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership, SqlWriteScopeRole.Structure })
            requests.Add(new(new(SqlWriteEntity.Contract, h.StageId, role), SqlWriteLockMode.Exclusive));
        scope = new(requests.Concat(Intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Contract, id, field);
    private static string Membership(IEnumerable<SqlStageTargetCommand.StageMoney> stages) =>
        SqlActSignatureCommand.Digest(stages.Select(s => s.Id).OrderBy(id => id).ToArray());

    private static Context ReadContext(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        CancellationToken token = default)
    {
        var finance = SqlStageTargetCommand.Read(conn, tx, fullId, stageId, token);
        var group = SqlStageCreationCommand.Read(conn, tx, fullId, false, token, validateCreation: false);
        if (group.AgreementId != finance.Identity.AgreementId || finance.Money.HasProtectedDocuments)
            throw new SqlWriteDependencyException("Юридическая принадлежность этапа изменилась или существуют защищённые КС/документы.");
        var rest = finance.Money.Stages.SingleOrDefault(s => s.Rest);
        var parts = finance.Parts.Where(p => p.Id != stageId);
        if (rest is not null && finance.Money.Stages.Any(s => !s.Rest && s.Target.Value is not null))
        {
            var projected = SqlServerStages.ProjectLifecycleRestPart(conn, tx, fullId, rest,
                finance.Parts.Single(p => p.Id == rest.Id), stageId, null, token);
            parts = parts.Select(p => p.Id == rest.Id ? projected : p);
        }
        var expected = SqlServerStages.TotalParentMoney(parts);
        var restDigest = rest is null ? null :
            SqlStageCreationCommand.ReadRestDigest(conn, tx, fullId, token, includeExistingRest: true);
        return new(finance, group, restDigest, expected.Smr, expected.Transport);
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce, long fullId, long stageId,
        CancellationToken token = default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            _ = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
            var context = ReadContext(conn, tx, fullId, stageId, ct);
            var proof = SqlServerStages.CaptureScopedStageDeletionProof(conn, tx, fullId, stageId, ct);
            ct.ThrowIfCancellationRequested();
            return new Original(context, proof);
        }, token);

    internal static SqlStageDeleteCommand CreateOwnedSchema32(string nonce, Original original, Guid operation, Guid session) =>
        new(nonce, original, operation, session);

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        var h = original.Context.Financial.Identity;
        // The operation marker identifies the exact committed trash entry,
        // never the latest deletion of a similarly named stage.
        var marker = $" | S1:{Intent.OperationId:N}:trash:";
        long trashId;
        using (var cmd = new SqlCommand("""
            SELECT TOP(2) details FROM dbo.change_log
            WHERE entity=N'contract' AND entity_id=@stage AND action=N'delete'
              AND CHARINDEX(@marker,details)>0
              AND EXISTS(SELECT 1 FROM dbo.contracts f JOIN dbo.objects o ON o.id=f.object_id
                  LEFT JOIN dbo.agreements g ON g.id=f.agreement_id AND g.object_id=f.object_id
                  WHERE f.id=@full AND f.object_id=@object AND o.archived=0
                    AND (f.agreement_id=@agreement OR (f.agreement_id IS NULL AND @agreement IS NULL))
                    AND (f.agreement_id IS NULL OR (g.id IS NOT NULL AND g.archived=0)));
            """, conn, tx))
        {
            cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = h.StageId;
            cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = h.FullId;
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = h.ObjectId;
            cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = (object?)h.AgreementId ?? DBNull.Value;
            cmd.Parameters.Add("@marker", SqlDbType.NVarChar, 64).Value = marker;
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            if (!reader.Read() || reader.IsDBNull(0))
                throw new SqlWriteDependencyException("Не найдена запись удаления этапа.");
            var details = reader.GetString(0);
            var index = details.LastIndexOf(marker, StringComparison.Ordinal);
            if (index < 0 || !long.TryParse(details[(index + marker.Length)..], NumberStyles.None,
                CultureInfo.InvariantCulture, out trashId) || trashId <= 0 || reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Неоднозначная запись корзины этапа.");
        }
        string digest;
        using (var cmd = new SqlCommand("SELECT kind,[rows],data FROM dbo.trash WHERE id=@id", conn, tx))
        {
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = trashId;
            using var cancel = SqlReadCancellation.Register(cmd, token);
            token.ThrowIfCancellationRequested();
            using var reader = token.CanBeCanceled
                ? cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token).GetAwaiter().GetResult()
                : cmd.ExecuteReader(CommandBehavior.SequentialAccess);
            if (!reader.Read() || reader.IsDBNull(0) || reader.GetString(0) != "contract" ||
                reader.IsDBNull(1) || SqlInteger.ReadInt64(reader, 1) != original.Proof.Positions || reader.IsDBNull(2))
                throw new SqlWriteDependencyException("Снимок удалённого этапа в корзине изменился.");
            using (var source = reader.GetTextReader(2))
                digest = SqlServerTrash.DigestPayload(source, token);
            if (digest != original.Proof.Digest || reader.Read() || reader.NextResult())
                throw new SqlWriteDependencyException("Снимок удалённого этапа в корзине изменился.");
            token.ThrowIfCancellationRequested();
        }
        var after = SqlStageTargetCommand.ReadNative(conn, tx, h, token, expectStage: false);
        if (refreshParent)
            SqlStageTargetCommand.RequireCanonicalParentMoney(conn, tx, h.FullId, after, token);
        return Intent.Changes.ToDictionary(c => c.Target, c => c.Target.Field switch
        {
            "stage_exists" => SqlWriteValue.From(after.Stages.Any(s => s.Id == h.StageId)),
            "stage_trash_snapshot" => SqlWriteValue.From(digest),
            "stage_membership" => SqlWriteValue.From(Membership(after.Stages)),
            "smr_mode" => after.Mode, "smr_amount" => after.Smr, "transport_amount" => after.Transport,
            _ => throw new InvalidDataException("Unexpected stage deletion receipt target.")
        });
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact stage deletion intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        var h = original.Context.Financial.Identity;
        SqlServerTrash.RequireActiveStageAgreement(conn, tx, h.ObjectId, h.AgreementId);
        var current = ReadContext(conn, tx, h.FullId, h.StageId);
        if (SqlActSignatureCommand.Digest(current) != SqlActSignatureCommand.Digest(original.Context))
            throw new SqlWriteDependencyException("Состав этапов или остатка изменился после подтверждения.");
        var trash = SqlServerStages.DeleteStageCore(conn, tx, h.FullId, h.StageId, original.Proof, intent.OperationId);
        if (trash <= 0) throw new InvalidDataException("Копия этапа в корзине не подтверждена.");
        var after = SqlStageTargetCommand.ReadNative(conn, tx, h, default, expectStage: false);
        var before = current.Financial.Money;
        var remaining = before.Stages.Where(s => s.Id != h.StageId).ToArray();
        if (after.HasProtectedDocuments || !after.PreservesIndependentParentMoney(before) || !after.Stages.Select(s => s.Id).SequenceEqual(remaining.Select(s => s.Id)) ||
            !after.Mode.Equals(refreshParent ? SqlWriteValue.From("sum") : before.Mode) ||
            !after.Smr.Equals(refreshParent ? SqlWriteValue.From((double)expectedParent.Smr) : before.Smr) ||
            !after.Transport.Equals(refreshParent ? SqlWriteValue.From((double)expectedParent.Transport) : before.Transport))
            throw new InvalidDataException("Удаление этапа или итоги полного КП не подтверждены.");
        for (var i = 0; i < remaining.Length; i++)
        {
            var saved = after.Stages[i];
            var expected = remaining[i];
            // Only the verified derived remainder amounts may change.
            if (expected.Rest && !refreshParent)
                expected = expected with { Smr = saved.Smr, Transport = saved.Transport, Pnr = saved.Pnr };
            if (saved != expected)
                throw new InvalidDataException("Изменены посторонние денежные данные этапа.");
        }
        if (refreshParent)
            SqlStageTargetCommand.RequireCanonicalParentMoney(conn, tx, h.FullId, after, default);
        return new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected,
            c.Target.Field switch
            {
                "stage_exists" => SqlWriteValue.From(after.Stages.Any(s => s.Id == h.StageId)),
                "stage_trash_snapshot" => SqlWriteValue.From(original.Proof.Digest),
                "stage_membership" => SqlWriteValue.From(Membership(after.Stages)),
                "smr_mode" => after.Mode, "smr_amount" => after.Smr, "transport_amount" => after.Transport,
                _ => throw new InvalidDataException("Unexpected stage deletion receipt target.")
            })));
    }
}
