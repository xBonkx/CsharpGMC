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
        decimal ParentSmrAfter, decimal ParentTransportAfter,
        IReadOnlyList<SqlServerStages.ParentMoneyPart> ExpectedParts);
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
        if (original.Proof.EmptyRestSource is { } source && (context.RestDigest != source ||
            !money.Stages.Any(s => s.Id == h.StageId && s.Rest && s.Locked) || refreshParent ||
            original.Proof.Positions != 0 || original.Proof.Systems != 0))
            throw new SqlWriteDependencyException("Не подтверждён снимок пустого остатка.");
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
        requests.AddRange(SqlStageTargetCommand.MaterialTagScopes(original.Context.Financial.Money.MaterialTags));
        scope = new(requests.Concat(Intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Contract, id, field);
    private static string Membership(IEnumerable<SqlStageTargetCommand.StageMoney> stages) =>
        MembershipIds(stages.Select(s=>s.Id));
    internal static string MembershipIds(IEnumerable<long> ids)=>
        SqlActSignatureCommand.Digest(ids.OrderBy(id=>id).ToArray());

    private static Context ReadContext(SqlConnection conn, SqlTransaction tx, long fullId, long stageId,
        CancellationToken token = default)
    {
        var finance = SqlStageTargetCommand.Read(conn, tx, fullId, stageId, token, captureLifecycleTags: true);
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
        var expectedParts = Array.AsReadOnly(parts.ToArray());
        var expected = SqlServerStages.TotalParentMoney(expectedParts);
        var restDigest = rest is null ? null :
            SqlStageCreationCommand.ReadRestDigest(conn, tx, fullId, token, includeExistingRest: true);
        return new(finance, group, restDigest, expected.Smr, expected.Transport, expectedParts);
    }

    private static Context EmptyRestContext(SqlConnection conn, SqlTransaction tx, long fullId, long restId,
        CancellationToken token)
    {
        var proof = SqlServerStages.ReadEmptyRestProof(conn, tx, fullId, restId, present: true, token);
        var h = SqlStageRenameCommand.ReadEmptyRestIdentity(conn, tx, fullId, restId, token);
        if (proof.Family.Epoch != h.Epoch || proof.Family.ObjectId != h.ObjectId || proof.Family.AgreementId != h.AgreementId)
            throw new SqlWriteDependencyException("Изменился владелец остатка.");
        // This lifecycle operation never recalculates parent articles. Native
        // parent/peer money and source allocation are retained in the proof.
        var finance = new SqlStageTargetCommand.Original(h, proof.Money, 0, 0, proof.SourceDigest, [], null, null);
        return new(finance, proof.Family, proof.SourceDigest, 0, 0, []);
    }

    // Distinct entry point: ordinary delete cannot infer rest authority from an ID.
    internal static Task<Original> CaptureOwnedEmptyRestAsync(string cs, string nonce, long fullId, long restId,
        CancellationToken token = default, SqlWriteFeedCursor? shown = null) => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown);
            SqlServerTrash.RequireLifecyclePair(conn, tx, false, FixtureKind, SqlStageRestoreCommand.FixtureKind, ct);
            var context = EmptyRestContext(conn, tx, fullId, restId, ct);
            if (context.Group.Epoch != cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Не подтверждён журнал восстановления остатка.");
            return new Original(context, SqlServerTrash.CaptureEmptyRestDeletionProof(conn, tx, restId, context.RestDigest!));
        }, token);

    internal long ReadOwnEmptyRestTrashId(SqlConnection conn, SqlTransaction tx, Guid owner,
        SqlWriteExecutionResult result, CancellationToken token)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        if (original.Proof.EmptyRestSource is null)
            throw new InvalidOperationException("Не удаление пустого остатка.");
        return ReadEmptyRestTrashId(conn, tx, token, receipt.GeneratedIdentity);
    }

    private long ReadEmptyRestTrashId(SqlConnection conn, SqlTransaction tx, CancellationToken token, byte[]? emitted = null)
    {
        var saved = SqlWriteGeneratedIds.Read(conn, tx, Intent, 1, token);
        if (saved is null || emitted is not null && !saved.AsSpan().SequenceEqual(emitted))
            throw new SqlWriteDependencyException("Изменился исходный ID корзины остатка.");
        return SqlWriteGeneratedIds.Decode(saved, Intent, FixtureNonce, 1).Single();
    }

    internal bool IsEmptyRest => original.Proof.EmptyRestSource is not null;
    internal bool AffectsEmptyRestContract(long id) => IsEmptyRest &&
        (id == original.Context.Financial.Identity.FullId || id == original.Context.Financial.Identity.StageId);

    internal void RequireOwnEmptyRestWitness(Guid owner, SqlWriteExecutionResult result,
        SqlServerTrash.StageDeleteEvidence evidence, string source, long trashId)
    {
        var ack = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        if (evidence.Operation != Intent.OperationId || evidence.Session != owner ||
            evidence.RequestHash != Intent.RequestFingerprint || original.Proof.Digest != evidence.PayloadDigest ||
            source != original.Proof.EmptyRestSource ||
            ack.GeneratedIdentity is { } bytes && SqlWriteGeneratedIds.Decode(bytes,Intent,FixtureNonce,1).Single()!=trashId)
            throw new SqlWriteDependencyException("Квитанция относится к другой записи корзины.");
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
        var source = original.Proof.EmptyRestSource;
        var absent = source is null ? null : SqlServerStages.ReadEmptyRestProof(conn, tx, h.FullId, h.StageId, false, token);
        if (absent is not null)
        {
            if (absent.SourceDigest != source)
                throw new SqlWriteDependencyException("После удаления изменились исходные данные остатка.");
            SqlServerTrash.RequireRetiredRestExternalLinksAbsent(conn, tx, h.StageId);
        }
        var digest = ReadDeletionProof(conn, tx, token, source is null ? null : ReadEmptyRestTrashId(conn, tx, token));
        var after = absent?.Money ?? SqlStageTargetCommand.ReadNative(conn, tx, h, token, expectStage: false);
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

    private string ReadDeletionProof(SqlConnection conn, SqlTransaction tx, CancellationToken token,
        long? expectedTrashId = null)
    {
        var h = original.Context.Financial.Identity;
        // The same proof serves Apply and later publication. SQL finds the
        // trash PK by suffix; managed code still validates that suffix exactly.
        var marker = $" | S1:{Intent.OperationId:N}:trash:";
        using var cmd = new SqlCommand("""
            SELECT TOP(2) l.details,t.id,t.kind,t.[rows],t.data
            FROM dbo.change_log l
            CROSS APPLY (VALUES(CHARINDEX(REVERSE(@marker),REVERSE(l.details)))) m(tail)
            LEFT JOIN dbo.trash t ON t.id=TRY_CONVERT(bigint,RIGHT(l.details,
                CASE WHEN m.tail BETWEEN 2 AND 20 THEN m.tail-1 ELSE 0 END))
            WHERE l.entity=N'contract' AND l.entity_id=@stage AND l.action=N'delete'
              AND l.contract_id=@stage AND l.object_id IS NULL AND m.tail>0
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts removed WHERE removed.id=@stage)
              AND EXISTS(SELECT 1 FROM dbo.contracts f JOIN dbo.objects o ON o.id=f.object_id
                  LEFT JOIN dbo.agreements g ON g.id=f.agreement_id AND g.object_id=f.object_id
                  WHERE f.id=@full AND f.object_id=@object AND o.archived=0
                    AND (f.agreement_id=@agreement OR (f.agreement_id IS NULL AND @agreement IS NULL))
                    AND (f.agreement_id IS NULL OR (g.id IS NOT NULL AND g.archived=0)));
            """, conn, tx);
        cmd.Parameters.Add("@stage", SqlDbType.BigInt).Value = h.StageId;
        cmd.Parameters.Add("@full", SqlDbType.BigInt).Value = h.FullId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = h.ObjectId;
        cmd.Parameters.Add("@agreement", SqlDbType.BigInt).Value = (object?)h.AgreementId ?? DBNull.Value;
        cmd.Parameters.Add("@marker", SqlDbType.NVarChar, 64).Value = marker;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        token.ThrowIfCancellationRequested();
        using var reader = token.CanBeCanceled
            ? cmd.ExecuteReaderAsync(CommandBehavior.SequentialAccess, token).GetAwaiter().GetResult()
            : cmd.ExecuteReader(CommandBehavior.SequentialAccess);
        return ReadDeletionProofRow(reader, marker, expectedTrashId, original.Proof, token);
    }

    internal static string ReadDeletionProofRow(System.Data.Common.DbDataReader reader, string marker,
        long? expectedTrashId, SqlServerTrash.StageDeletionProof proof, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (reader.FieldCount != 5 || !reader.Read() || reader.IsDBNull(0))
            throw new SqlWriteDependencyException("Не подтверждена запись удаления этапа или его физическое отсутствие.");
        var details = reader.GetString(0);
        var index = details.LastIndexOf(marker, StringComparison.Ordinal);
        if (index < 0 || !long.TryParse(details.AsSpan(index + marker.Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out var trashId) || trashId <= 0 ||
            (expectedTrashId.HasValue && expectedTrashId.Value != trashId) ||
            reader.IsDBNull(1) || SqlInteger.ReadInt64(reader, 1) != trashId)
            throw new SqlWriteDependencyException("Неоднозначная запись корзины этапа.");
        if (reader.IsDBNull(2) || reader.GetString(2) != "contract" ||
            reader.IsDBNull(3) || SqlInteger.ReadInt64(reader, 3) != proof.Positions || reader.IsDBNull(4))
            throw new SqlWriteDependencyException("Снимок удалённого этапа в корзине изменился.");
        string digest;
        using (var data = reader.GetTextReader(4))
            digest = SqlServerTrash.DigestPayload(data, token);
        if (digest != proof.Digest || reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Снимок удалённого этапа в корзине изменился.");
        token.ThrowIfCancellationRequested();
        return digest;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact stage deletion intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordTerminal: false);

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        ApplyCore(conn, tx, intent, recordTerminal: true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool recordTerminal)
    {
        RequireIntent(intent);
        var h = original.Context.Financial.Identity;
        SqlServerTrash.RequireActiveStageAgreement(conn, tx, h.ObjectId, h.AgreementId);
        var source = original.Proof.EmptyRestSource;
        if (source is not null && !recordTerminal)
            throw new InvalidOperationException("Удаление остатка требует терминальной квитанции.");
        var current = source is null ? ReadContext(conn, tx, h.FullId, h.StageId) :
            EmptyRestContext(conn, tx, h.FullId, h.StageId, default);
        if (SqlActSignatureCommand.Digest(current) != SqlActSignatureCommand.Digest(original.Context))
            throw new SqlWriteDependencyException("Состав этапов или остатка изменился после подтверждения.");
        // The provisional receipt is valid only if all the final native
        // proofs agree after the journal INSERT inside this transaction.
        SqlWriteReceipt? recorded = null;
        void Record(long? trashId)
        {
            if (recorded is not null) throw new InvalidOperationException("Stage deletion receipt already recorded.");
            recorded = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = trashId is long id ? SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [id]) : null };
            SqlWriteReceiptStore.Record(conn, tx, intent, recorded);
        }
        var trash = SqlServerStages.DeleteStageCore(conn, tx, h.FullId, h.StageId, original.Proof, intent.OperationId,
            afterRefresh: recordTerminal && source is null ? () => Record(null) : null,
            recordEmptyRest: source is not null ? id => Record(id) : null);
        if (recordTerminal && recorded is null)
            throw new InvalidOperationException("Stage deletion receipt was not recorded before terminal proof.");
        if (source is not null && ReadEmptyRestTrashId(conn, tx, default, recorded!.GeneratedIdentity) != trash)
            throw new SqlWriteDependencyException("Не подтверждён ID корзины остатка.");
        if (trash <= 0) throw new InvalidDataException("Копия этапа в корзине не подтверждена.");
        var absent = source is null ? null : SqlServerStages.ReadEmptyRestProof(conn, tx, h.FullId, h.StageId, false, default);
        if (absent is not null)
        {
            if (absent.SourceDigest != source)
                throw new SqlWriteDependencyException("Удаление изменило исходное распределение остатка.");
            SqlServerTrash.RequireRetiredRestExternalLinksAbsent(conn, tx, h.StageId);
        }
        var after = absent?.Money ?? SqlStageTargetCommand.ReadNative(conn, tx, h.FullId, h.StageId, default,
            expectStage: false, expectedOwner: h, captureMaterialTags: true, captureLifecycleTags: true);
        var before = current.Financial.Money;
        var remaining = before.Stages.Where(s => s.Id != h.StageId).ToArray();
        if (!after.MaterialTags.SequenceEqual(before.MaterialTags.Where(t => t.ContractId != h.StageId)) ||
            after.HasProtectedDocuments || !after.PreservesIndependentParentMoney(before) || !after.Stages.Select(s => s.Id).SequenceEqual(remaining.Select(s => s.Id)) ||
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
            SqlStageTargetCommand.RequireCanonicalParentMoney(conn, tx, h.FullId, after, default, current.ExpectedParts);
        if (absent is not null)
        {
            // Do not commit any rest deletion that the normal trash picker
            // cannot prove after restart, including its exact audit metadata.
            using var record = SqlServerTrash.ReadStageRestoreRecord(conn,tx,trash,forWrite:true);
            var durable = SqlServerTrash.RequireEmptyRestDeletion(conn,tx,record,FixtureNonce,h.Epoch,h.StageId,
                h.FullId,absent.Family.Members.Select(m=>m.Id),default);
            if (durable.Operation != intent.OperationId || durable.Session != intent.ClientSessionId ||
                durable.RequestHash != intent.RequestFingerprint || durable.PayloadDigest != original.Proof.Digest)
                throw new SqlWriteDependencyException("Корзина не подтвердила возможность восстановления остатка.");
        }
        var digest = ReadDeletionProof(conn, tx, default, expectedTrashId: trash);
        return new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected,
            c.Target.Field switch
            {
                "stage_exists" => SqlWriteValue.From(after.Stages.Any(s => s.Id == h.StageId)),
                "stage_trash_snapshot" => SqlWriteValue.From(digest),
                "stage_membership" => SqlWriteValue.From(Membership(after.Stages)),
                "smr_mode" => after.Mode, "smr_amount" => after.Smr, "transport_amount" => after.Transport,
                _ => throw new InvalidDataException("Unexpected stage deletion receipt target.")
            }))) { GeneratedIdentity = recorded?.GeneratedIdentity };
    }
}
