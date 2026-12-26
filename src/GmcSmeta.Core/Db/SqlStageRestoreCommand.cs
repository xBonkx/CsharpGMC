using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using RestoreIdentity=GmcSmeta.Core.Db.SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity;

namespace GmcSmeta.Core.Db;

/// <summary>Restore a reviewed ordinary stage using the existing trash
/// remapping and transactional receipt. A restore is a lifecycle operation,
/// not an inverse that resurrects the old IDs.</summary>
internal sealed partial class SqlStageRestoreCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_stage_restore";
    internal string FixtureNonce { get; }
    internal long ObjectId => original.Snapshot.ObjectId;
    internal bool AffectsLiveContract(long id) => id == original.Snapshot.FullId ||
        original.RestDeletion is not null && id == original.Snapshot.OldId ||
        original.Money.Stages.Any(stage => stage.Id == id && stage.Rest);
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;

    internal sealed record Snapshot(long TrashId, long OldId, long FullId, long ObjectId, int Number,
        string Name, string Mode, decimal Smr, decimal Transport, string Digest, long? AgreementId)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public long? CompanyId { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? EmptyRestSource { get; init; }
    }
    internal sealed record Original(Snapshot Snapshot, SqlStageCreationCommand.Original Group,
        SqlStageTargetCommand.NativeMoney Money, IReadOnlyList<SqlServerStages.ParentMoneyPart> Parts,
        string DistributionDigest, decimal ParentSmrAfter, decimal ParentTransportAfter,
        IReadOnlyList<SqlServerStages.ParentMoneyPart> ExpectedParts,
        IReadOnlyList<SqlStageTargetCommand.TagWitness> MaterialTags,
        [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        string? ProtectedTrashTitle=null)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public SqlServerTrash.StageDeleteEvidence? RestDeletion { get; init; }
    }
    private readonly Original original;
    private readonly BatchOriginal? batch;
    private readonly SqlWriteScopePlan scope;
    private readonly bool refreshParent;
    private readonly (decimal Smr, decimal Transport) expectedParent;

    private SqlStageRestoreCommand(string nonce, Original original, Guid operation, Guid session, BatchOriginal? batch=null, OwnEmptyRest? ownEmptyRest=null)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || original.ProtectedTrashTitle is null)
            throw new ArgumentException("Exact owned fixture nonce required.");
        FixtureNonce = nonce;
        this.original = original;
        this.batch=batch;
        this.ownEmptyRest=ownEmptyRest;
        if ((original.Snapshot.EmptyRestSource is null) != (original.RestDeletion is null) ||
            original.RestDeletion is { } evidence && (evidence.Operation == operation || batch is not null) ||
            ownEmptyRest is not null && (ownEmptyRest.Owner != session || original.RestDeletion is null))
            throw new SqlWriteDependencyException("Остаток требует отдельной квитанции своего удаления.");
        var s = original.Snapshot;
        var money = original.Money;
        refreshParent = money.Stages.Any(stage => !stage.Rest && stage.Target.Value is not null);
        expectedParent = (original.ParentSmrAfter, original.ParentTransportAfter);
        var snapshots=batch?.Members.Select(m=>m.Snapshot)??new[]{s};
        var changes=snapshots.Select(snapshot=>new SqlWriteChange(Target(snapshot.OldId,"stage_restore_snapshot"),
            SqlWriteValue.From(snapshot.Digest),SqlWriteValue.From(null))).ToList();
        // One lifecycle marker on the parent, regardless of restored count.
        changes.Add(new(Target(s.FullId,"stage_restored"),SqlWriteValue.From(null),SqlWriteValue.From(operation.ToString("N"))));
        if (refreshParent)
        {
            changes.Add(new(Target(s.FullId, "smr_mode"), money.Mode, SqlWriteValue.From("sum")));
            changes.Add(new(Target(s.FullId, "smr_amount"), money.Smr, SqlWriteValue.From((double)expectedParent.Smr)));
            changes.Add(new(Target(s.FullId, "transport_amount"), money.Transport, SqlWriteValue.From((double)expectedParent.Transport)));
        }
        Intent = new(operation, session, FixtureKind, changes,
            [new(Target(s.FullId,"stage_restore_original"),SqlWriteValue.From(batch is null?
                (ownEmptyRest is null ? SqlActSignatureCommand.Digest(original) : SqlActSignatureCommand.Digest(new
                { original, ownEmptyRest.Delete.Intent.OperationId, ownEmptyRest.Delete.Intent.RequestFingerprint })) : BatchDigest(batch)))],
            atomicGroupId:batch is null?null:operation,protocolEpoch:original.Group.Epoch);
        var requests=batch is null?LifecycleScopes(original,restoring:true):
            snapshots.SelectMany(snapshot=>LifecycleScopes(original with{Snapshot=snapshot},restoring:true));
        scope=new(requests.Concat(Intent.Changes.Select(c=>SqlPlainPositionRead.FieldScope(c.Target,SqlWriteLockMode.Exclusive))));
    }

    // Explicit restore is authorized by the selected immutable journal/trash
    // pair. Ctrl+Z additionally needs this very editor's confirmed deletion.
    private sealed record OwnEmptyRest(SqlStageDeleteCommand Delete, SqlWriteExecutionResult Result, Guid Owner);
    private readonly OwnEmptyRest? ownEmptyRest;
    internal bool IsEmptyRestRestore => original.RestDeletion is not null;
    internal bool IsOwnEmptyRestUndo => ownEmptyRest is not null;

    internal static Task<SqlStageRestoreCommand> CaptureOwnEmptyRestAsync(string cs, SqlStageDeleteCommand deletion,
        SqlWriteExecutionResult result, Guid owner, Guid operation, CancellationToken token = default)
    {
        _ = SqlWriteReceipt.RequireConfirmed(owner, deletion.Intent, result);
        var authority = new OwnEmptyRest(deletion, result, owner);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, deletion.FixtureNonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct);
            if (cursor.ProtocolEpoch != deletion.Intent.ProtocolEpoch || !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct))
                throw new SqlWriteDependencyException("Изменилось поколение или журнал восстановления этапа.");
            var trashId = deletion.ReadOwnEmptyRestTrashId(conn, tx, owner, result, ct);
            using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, trashId, token: ct);
            var original = ReadEmptyRest(conn, tx, record, deletion.FixtureNonce, cursor.ProtocolEpoch, authority, ct);
            return new SqlStageRestoreCommand(deletion.FixtureNonce, original, operation, owner, ownEmptyRest: authority);
        }, token);
    }

    private static Original ReadEmptyRest(SqlConnection conn, SqlTransaction tx, SqlServerTrash.StageRestoreRecord record,
        string nonce, Guid epoch, OwnEmptyRest? own, CancellationToken token)
    {
        if (!record.Document.RootElement.TryGetProperty(TrashRestoreSafety.EmptyRestMarker, out var marker) ||
            marker.ValueKind != JsonValueKind.String || marker.GetString() is not { } source)
            throw new SqlWriteDependencyException("Нет исходного снимка пустого остатка.");
        var snapshot = ReadSnapshot(record.Entry.Id, record, source);
        var proof = SqlServerStages.ReadEmptyRestProof(conn, tx, snapshot.FullId, snapshot.OldId, false, token);
        if (record.Entry.Rows != 0 || proof.Family.Epoch != epoch ||
            proof.SourceDigest != source || proof.Family.ObjectId != snapshot.ObjectId ||
            proof.Family.AgreementId != snapshot.AgreementId || proof.Family.Members.Any(m => m.Number == snapshot.Number))
            throw new SqlWriteDependencyException("После удаления изменились состав этапов или исходное распределение.");
        var evidence=SqlServerTrash.RequireEmptyRestDeletion(conn,tx,record,nonce,epoch,snapshot.OldId,
            snapshot.FullId,proof.Family.Members.Select(m=>m.Id),token);
        if (own is not null)
            own.Delete.RequireOwnEmptyRestWitness(own.Owner,own.Result,evidence,source,record.Entry.Id);
        SqlServerTrash.RequireRetiredRestExternalLinksAbsent(conn,tx,snapshot.OldId);
        return new Original(snapshot, proof.Family, proof.Money, [], source, 0, 0, [], proof.Money.MaterialTags, record.Entry.Title)
            { RestDeletion=evidence };
    }

    // The same reviewed owner/group fence serves a trash-only discard, with
    // shared live scopes because that command never writes the group.
    internal static IReadOnlyList<SqlWriteScopeRequest> LifecycleScopes(Original original, bool restoring)
    {
        var s = original.Snapshot;
        var money = original.Money;
        var liveMode = restoring ? SqlWriteLockMode.Exclusive : SqlWriteLockMode.Shared;
        var requests = new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Object, s.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, s.ObjectId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
            new(new(SqlWriteEntity.Object, s.ObjectId, SqlWriteScopeRole.Membership), liveMode),
            new(new(SqlWriteEntity.Trash, s.TrashId, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive)
        };
        if (s.AgreementId is long agreement)
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership,
                SqlWriteScopeRole.Aggregate })
                requests.Add(new(new(SqlWriteEntity.Agreement, agreement, role),
                    role == SqlWriteScopeRole.Membership ? liveMode : SqlWriteLockMode.Shared));
        foreach (var id in money.Stages.Select(stage => stage.Id).Append(s.FullId).Append(s.OldId))
            requests.Add(new(new(SqlWriteEntity.Contract, id, SqlWriteScopeRole.State), id == s.OldId ? SqlWriteLockMode.Exclusive : liveMode));
        foreach (var id in new[] { s.FullId, s.OldId })
            foreach (var role in new[] { SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership,
                SqlWriteScopeRole.Structure, SqlWriteScopeRole.Aggregate })
                requests.Add(new(new(SqlWriteEntity.Contract, id, role), id == s.OldId ? SqlWriteLockMode.Exclusive : liveMode));
        requests.AddRange(SqlStageTargetCommand.MaterialTagScopes(original.MaterialTags));
        return requests;
    }

    private static SqlWriteTarget Target(long id, string field) => new(SqlWriteEntity.Contract, id, field);

    internal static Original Read(SqlConnection conn, SqlTransaction tx, long trashId,
        SqlServerTrash.StageRestoreRecord record, CancellationToken token = default, bool protectWholeGroup = true)
    {
        var snapshot=ReadSnapshot(trashId,record);
        return ReadFamily(conn,tx,[(snapshot,record.Document.RootElement)],token,protectWholeGroup);
    }

    private static Snapshot ReadSnapshot(long trashId,SqlServerTrash.StageRestoreRecord record, string? emptyRestSource = null)
    {
        var root = record.Document.RootElement;
        if (emptyRestSource is null)
            TrashRestoreSafety.ValidateSnapshot(root, record.Entry.Kind, allowStage: true, allowStageAgreement: true);
        else TrashRestoreSafety.ValidateEmptyRestSnapshot(root, emptyRestSource);
        var stage = root.GetProperty("contracts")[0];
        if (!stage.TryGetProperty("stage_of", out var parent) || parent.ValueKind != JsonValueKind.Number ||
            !stage.TryGetProperty("stage_sum", out var target) || target.ValueKind != JsonValueKind.Null)
            throw new SqlWriteDependencyException("Подписанный этап или отдельный документ требуют другой операции.");
        return new Snapshot(trashId, stage.GetProperty("id").GetInt64(), parent.GetInt64(),
            stage.GetProperty("object_id").GetInt64(), stage.GetProperty("stage_no").GetInt32(),
            stage.GetProperty("name").GetString() ?? "", stage.GetProperty("smr_mode").GetString() ?? "",
            Amount("smr_amount"), Amount("transport_amount"), record.Digest,
            stage.TryGetProperty("agreement_id", out var agreement) && agreement.ValueKind != JsonValueKind.Null
                ? agreement.GetInt64() : null)
        {
            // Complete scoped restore already requires this native column;
            // the late locator must prove the original company, not just
            // that parent and child happen to agree after a foreign edit.
            EmptyRestSource = emptyRestSource,
            CompanyId = stage.GetProperty("company_id") is { ValueKind: JsonValueKind.Null }
                ? null : stage.GetProperty("company_id").GetInt64()
        };
        decimal Amount(string field) => stage.GetProperty(field).ValueKind == JsonValueKind.Null
            ? 0m : Money.FromDouble(stage.GetProperty(field).GetDouble());
    }

    // One authoritative family/money read and one snapshot contribution
    // forecast even when several ordinary, related stages are restored.
    private static Original ReadFamily(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<(Snapshot Snapshot,JsonElement Root)> snapshots,CancellationToken token,bool protectWholeGroup)
    {
        var snapshot=snapshots[0].Snapshot;
        var group = SqlStageCreationCommand.Read(conn, tx, snapshot.FullId, false, token, validateCreation: false);
        RequireNoStageLedger(conn,tx,group,snapshots.Select(s=>s.Snapshot.OldId),token);
        if(snapshots.Count>1&&group.Members.Count+snapshots.Count>RestoreBatchLimit)
            throw new SqlWriteDependencyException("Восстановление превысит допустимый размер семьи этапов.");
        if (snapshots.Any(x=>x.Snapshot.OldId<=0 || x.Snapshot.Number<=0 || x.Snapshot.ObjectId!=group.ObjectId ||
            group.AgreementId!=x.Snapshot.AgreementId || group.Members.Any(m=>m.Number==x.Snapshot.Number)))
            throw new SqlWriteDependencyException("Исходное КП или номер восстанавливаемого этапа изменились.");
        if(snapshots.Count==1)
        using (var old = new SqlCommand("SELECT id FROM dbo.contracts WHERE id=@old", conn, tx))
        {
            old.Parameters.Add("@old", SqlDbType.BigInt).Value = snapshot.OldId;
            if (SqlReadCancellation.Scalar(old, token) is not null)
                throw new SqlWriteDependencyException("Старый ID этапа уже занят.");
        }
        var money = SqlStageTargetCommand.ReadNative(conn, tx, snapshot.FullId, snapshot.OldId, token, expectStage: false,
            captureMaterialTags: true, captureLifecycleTags: true, lifecycleHasRestDigest: true, protectWholeGroup: protectWholeGroup);
        if (money.HasProtectedDocuments)
            throw new SqlWriteDependencyException("Связанные КС или документы требуют отдельной проверки.");
        var parts = SqlServerStages.ReadParentMoneyParts(conn, tx, snapshot.FullId, force: true)
            ?? Array.Empty<SqlServerStages.ParentMoneyPart>();
        IEnumerable<SqlServerStages.ParentMoneyPart> expectedParts = parts;
        var tags = money.MaterialTags.ToList();
        if (money.Stages.Any(s => !s.Rest && s.Target.Value is not null))
        {
            var rest = money.Stages.SingleOrDefault(s => s.Rest);
            if (rest is not null && rest.Mode.Value is ("percent" or "pos"))
            {
                var allocations = MergeStageAllocations(snapshots.Select(s=>s.Root));
                var projected = SqlServerStages.ProjectLifecycleRestPart(conn, tx, snapshot.FullId, rest,
                    parts.Single(p => p.Id == rest.Id), null, allocations, token);
                expectedParts = expectedParts.Select(p => p.Id == rest.Id ? projected : p);
            }
            var knownTags=new Dictionary<string,SqlStageTargetCommand.TagWitness>(StringComparer.Ordinal);
            foreach(var item in snapshots)
            {
                var stage=item.Root.GetProperty("contracts")[0];
                SqlStageTargetCommand.TagWitness? snapshotTag=null;
                if(item.Snapshot.Mode=="percent")
                {
                    var form=stage.GetProperty("form").GetString();
                    if(form is not null && knownTags.TryGetValue(form,out var prepared))
                        snapshotTag=prepared with{ContractId=item.Snapshot.OldId};
                    else
                    {
                        snapshotTag=SqlStageTargetCommand.ReadSnapshotMaterialTag(conn,tx,item.Snapshot.OldId,form,token);
                        if(form is not null) knownTags.Add(form,snapshotTag);
                    }
                    _=SqlStageTargetCommand.MaterialTagScopes([snapshotTag]).Count();
                    tags.Add(snapshotTag);
                }
                var restoredSmr=ReadSnapshotSmr(item.Root,stage,item.Snapshot,snapshotTag?.Rules);
                expectedParts=expectedParts.Append(new(item.Snapshot.OldId,restoredSmr,item.Snapshot.Transport));
            }
        }
        var projectedParts = Array.AsReadOnly(expectedParts.ToArray());
        var expected = SqlServerStages.TotalParentMoney(projectedParts);
        var distribution = SqlStageCreationCommand.ReadRestDigest(conn, tx, snapshot.FullId, token, includeExistingRest: true);
        return new(snapshot, group, money, parts, distribution, expected.Smr, expected.Transport, projectedParts, tags.AsReadOnly());

    }

    internal static Dictionary<long,decimal> MergeStageAllocations(IEnumerable<JsonElement> roots)
    {
        var result=new Dictionary<long,decimal>();
        foreach(var root in roots)
        {
            // Duplicate source rows inside one stage are invalid; the same
            // source in two different stages contributes to the same Rest.
            var one=root.GetProperty("positions").EnumerateArray()
                .Where(p=>IsIncludedRoot(p)&&p.GetProperty("stage_src").ValueKind!=JsonValueKind.Null)
                .ToDictionary(p=>p.GetProperty("stage_src").GetInt64(),p=>JsonAmount(p,"qty"));
            foreach(var (id,quantity) in one)
                result[id]=result.GetValueOrDefault(id)+quantity;
        }
        return result;
    }

    // A legal card can still contain explicit KS-3 membership even if its old
    // stage/act ids no longer join live rows. Do not silently restore into it.
    // The logical agreement scopes and this native key/range protect the
    // read until commit; snapshot preparation needs no native write lock.
    internal static void RequireIndependentStageLedger(string? native, IReadOnlySet<long> affected)
    {
        if (SqlServerKsExplicitGroups.ParseLedger(native).ValidatedMembership().Members.Values.Any(m=>affected.Contains(m.ContractId)))
            throw new SqlWriteDependencyException("КС-3 ссылается на один из этапов или полное КП. Этап не восстановлен.");
    }

    internal static void RequireNoStageLedger(SqlConnection conn,SqlTransaction tx,SqlStageCreationCommand.Original group,long oldId,CancellationToken token)=>
        RequireNoStageLedger(conn,tx,group,[oldId],token);

    private static void RequireNoStageLedger(SqlConnection conn, SqlTransaction tx, SqlStageCreationCommand.Original group,
        IEnumerable<long> oldIds, CancellationToken token)
    {
        if (group.AgreementId is not long id) return;
        var hold = tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH(HOLDLOCK,FORCESEEK)" : "";
        using var cmd = new SqlCommand("SELECT [value] FROM dbo.meta" + hold + " WHERE [key]=@key;", conn, tx);
        cmd.Parameters.Add("@key", SqlDbType.NVarChar, 512).Value = SqlServerKsExplicitGroups.Key(id);
        var raw = SqlReadCancellation.Scalar(cmd, token);
        if (raw is DBNull) throw new SqlWriteDependencyException("Повреждена запись КС-3 юридической карточки.");
        RequireIndependentStageLedger((string?)raw,group.Members.Select(m=>m.Id).Append(group.FullId).Concat(oldIds).ToHashSet());
    }

    // Match the native parent-money WHERE parent_id IS NULL AND out_of_kp=0.
    // Schema32 bit dumps are booleans; older reviewed JSON may use 0/1.
    private static bool IsIncludedRoot(JsonElement row)
    {
        if (row.GetProperty("parent_id").ValueKind != JsonValueKind.Null) return false;
        var outside = row.GetProperty("out_of_kp");
        return outside.ValueKind == JsonValueKind.False ||
            outside.ValueKind == JsonValueKind.Number && outside.TryGetInt64(out var value) && value == 0;
    }

    private static double JsonNumber(JsonElement row, string field) =>
        row.GetProperty(field).ValueKind == JsonValueKind.Null ? 0d : row.GetProperty(field).GetDouble();

    private static decimal JsonAmount(JsonElement row, string field) => Money.FromDouble(JsonNumber(row, field));

    private static decimal ReadSnapshotSmr(JsonElement root, JsonElement stage, Snapshot snapshot, string? rules)
    {
        if (snapshot.Mode is "systems")
            return StageMoneyAllocation.RoundParent(Money.FromDouble(root.GetProperty("systems").EnumerateArray()
                .Sum(s => JsonNumber(s, "smr_amount"))));
        if (snapshot.Mode is not ("percent" or "pos")) return snapshot.Smr;
        var roots = root.GetProperty("positions").EnumerateArray().Where(IsIncludedRoot);
        if (snapshot.Mode is "pos")
            return StageMoneyAllocation.RoundParent(Money.FromDouble(
                roots.Sum(p => JsonNumber(p, "qty") * JsonNumber(p, "work_price"))));
        var roundRows = KsFinancialPolicy.HasRule(rules, "round_rows");
        var materials = Money.Round2(roots.Sum(p =>
            StageMoneyAllocation.MaterialLine(JsonAmount(p, "qty"), JsonAmount(p, "price"), roundRows)));
        return StageMoneyAllocation.ParentPercent(materials, JsonAmount(stage, "smr_percent"));
    }

    internal static Task<Original> CaptureOwnedSchema32Async(string cs, string nonce, long trashId,
        CancellationToken token = default) => CaptureAsync(cs, nonce, trashId, null, null, null, token);

    internal static Task<Original> CaptureOwnedEntryAsync(string cs, string nonce,
        SqlServerTrash.TrashEntry entry, long fullId, Guid epoch, CancellationToken token = default, SqlWriteFeedCursor? shown = null) =>
        CaptureAsync(cs, nonce, entry.Id, entry, fullId, epoch, token, shown);

    private static Task<Original> CaptureAsync(string cs, string nonce, long trashId,
        SqlServerTrash.TrashEntry? displayed, long? fullId, Guid? epoch, CancellationToken token, SqlWriteFeedCursor? shown = null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown);
            if (epoch is Guid expectedEpoch && cursor.ProtocolEpoch != expectedEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, trashId, token: ct);
            if (displayed is not null && !SqlServerTrash.SameTrashMetadata(record.Entry, displayed))
                throw new SqlWriteDependencyException("Запись корзины изменилась. Обновите список.");
            if(!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,ct))
                throw new SqlWriteDependencyException("Нет защищённого журнала новых ID восстановления этапа.");
            // Only an explicit single-row selection can request rest recovery.
            // A marker isn't proof: ReadEmptyRest requires the authoritative
            // original receipt, generated trash PK and unchanged source graph.
            var markedRest = record.Document.RootElement.TryGetProperty(TrashRestoreSafety.EmptyRestMarker,out _);
            if (displayed is not null && markedRest != displayed.IsEmptyRestSnapshot)
                throw new SqlWriteDependencyException("Вид записи корзины изменился. Обновите список.");
            var original = displayed is not null && markedRest
                ? ReadEmptyRest(conn,tx,record,nonce,cursor.ProtocolEpoch,null,ct)
                : Read(conn, tx, trashId, record, ct) with{ProtectedTrashTitle=record.Entry.Title};
            if (fullId is long expectedFull && original.Snapshot.FullId != expectedFull ||
                original.Group.Epoch != cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Запись корзины не относится к открытому КП.");
            return original;
        }, token);

    internal static SqlStageRestoreCommand CreateOwnedSchema32(string nonce, Original original, Guid operation, Guid session) =>
        new(nonce, original, operation, session);

    // The receipt's generated root and audit IDs are the locator. Do not
    // search for a convenient matching stage or a reusable audit suffix.
    internal RestoreIdentity RequireRestoredIdentity(byte[] payload,byte[]? emitted=null)
    {
        if(emitted is not null && !emitted.AsSpan().SequenceEqual(payload))
            throw new InvalidDataException("Изменены точные ID восстановления этапа.");
        var actual=RestoreIdentity.Decode(payload,Intent,FixtureNonce);
        if(actual.ObjectId!=original.Snapshot.ObjectId || actual.RootId==original.Snapshot.OldId)
            throw new InvalidDataException("Квитанция относится к другому этапу или объекту.");
        return actual;
    }

    private long ReadRestoredId(SqlConnection conn, SqlTransaction tx, CancellationToken token=default,byte[]? emitted=null)
    {
        if(batch is { } family) return ReadBatchRestoredIds(conn,tx,family,token,emitted)[0].RootId;
        var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,Intent,RestoreIdentity.PayloadBytes,token)??
            throw new SqlWriteDependencyException("Нет защищённых ID этапа в журнале.");
        var actual=RequireRestoredIdentity(payload,emitted);
        VerifyNativeRestoreTargets(conn,tx,[(original.Snapshot,original.ProtectedTrashTitle!,actual)],token);
        if (original.RestDeletion is { } deleted)
        {
            var s = original.Snapshot;
            var restored = SqlServerStages.ReadEmptyRestProof(conn, tx, s.FullId, actual.RootId, true, token);
            RequireNoStageLedger(conn, tx, restored.Family, s.OldId, token);
            SqlServerStages.RequireRetiredRestKey(conn, tx, s.FullId, s.OldId, actual.RootId, token);
            SqlServerTrash.RequireRetiredRestExternalLinksAbsent(conn, tx, s.OldId);
            if (restored.SourceDigest != s.EmptyRestSource)
                throw new SqlWriteDependencyException("Изменилось исходное распределение восстановленного остатка.");
            SqlServerTrash.RequireRestoredEmptyRestHeader(conn, tx, actual.RootId, s.OldId,
                new SqlServerTrash.StageDeletionProof(deleted.PayloadDigest, 0, 0) { EmptyRestSource = s.EmptyRestSource });
        }
        return actual.RootId;
    }

    // One exact native locator for both old single receipts and the grouped
    // generated map. It proves all requested root/audit pairs and the same
    // original owners/retired keys, never a later MAX(id) or text marker search.
    private void VerifyNativeRestoreTargets(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<(Snapshot Snapshot,string Title,RestoreIdentity Identity)> targets,CancellationToken token)
    {
        var proof=targets.Select(t=>new
        {
            root=t.Identity.RootId,audit=t.Identity.AuditId,old=t.Snapshot.OldId,trash=t.Snapshot.TrashId,
            full=t.Snapshot.FullId,owner=t.Snapshot.ObjectId,number=t.Snapshot.Number,
            agreement=t.Snapshot.AgreementId,company=t.Snapshot.CompanyId,rest=t.Snapshot.EmptyRestSource is not null,
            details=SqlStandaloneTrashRestoreCommand.AuditPrefix(t.Title,Intent.OperationId,t.Snapshot.TrashId)+
                FormattableString.Invariant($":root:{t.Identity.RootId}:owner:{t.Identity.ObjectId}")
        });
        using var cmd=new SqlCommand("""
            SELECT i.[root] FROM OPENJSON(@proof) WITH([root] bigint,[audit] bigint,[old] bigint,[trash] bigint,
                [full] bigint,[owner] bigint,[number] int,[agreement] bigint,[company] bigint,[rest] bit,[details] nvarchar(max)) i
            JOIN dbo.change_log l ON l.id=i.[audit]
            JOIN dbo.contracts c ON c.id=l.entity_id AND c.id=i.[root]
            WHERE l.entity=N'contract' AND l.action=N'restore'
              AND l.contract_id=c.id AND l.object_id=i.[owner] AND c.stage_of=i.[full] AND c.object_id=i.[owner]
              AND c.stage_no=i.[number] AND c.kind=N'kp' AND c.stage_rest=i.[rest] AND c.locked=i.[rest]
              AND c.base_contract_id IS NULL AND c.stage_sum IS NULL
              AND (c.agreement_id=i.[agreement] OR (c.agreement_id IS NULL AND i.[agreement] IS NULL))
              AND (c.company_id=i.[company] OR (c.company_id IS NULL AND i.[company] IS NULL))
              AND EXISTS(SELECT 1 FROM dbo.contracts f JOIN dbo.objects o ON o.id=f.object_id
                  LEFT JOIN dbo.agreements g ON g.id=f.agreement_id AND g.object_id=f.object_id
                  WHERE f.id=c.stage_of AND f.object_id=c.object_id AND o.archived=0
                    AND f.kind=N'kp' AND f.stage_of IS NULL AND f.stage_rest=0
                    AND f.base_contract_id IS NULL AND f.locked=0
                    AND (f.agreement_id=c.agreement_id OR (f.agreement_id IS NULL AND c.agreement_id IS NULL))
                    AND (f.company_id=c.company_id OR (f.company_id IS NULL AND c.company_id IS NULL))
                    AND (f.agreement_id IS NULL OR (g.id IS NOT NULL AND g.archived=0))
                    AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                        WHERE ml.document_id IN (f.id,c.id) AND (f.agreement_id IS NULL OR ml.agreement_id<>f.agreement_id))
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta m
                        WHERE m.[key] IN (N'gmc_kp_archived:'+CONVERT(nvarchar(32),f.id),
                                         N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id)) AND m.[value] IS NOT NULL))
              AND DATALENGTH(l.details)=DATALENGTH(i.[details]) AND CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),i.[details])
              AND NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id=i.[trash])
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=i.[old])
            ORDER BY i.[root];
            """,conn,tx);
        cmd.Parameters.Add("@proof",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(proof);
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        foreach(var root in targets.Select(t=>t.Identity.RootId).Order())
            if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=root)
                throw new SqlWriteDependencyException("Не подтверждён восстановленный этап.");
        if(reader.Read()||reader.NextResult())
            throw new SqlWriteDependencyException("Неоднозначный состав восстановленных этапов.");
    }

    internal Task<long> ReadConfirmedRestoredIdAsync(string cs, Guid owner, SqlWriteExecutionResult result)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, FixtureNonce, (conn, tx, ct) =>
        {
            if (SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct).ProtocolEpoch != Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола восстановления.");
            return ReadRestoredId(conn, tx, ct,receipt.GeneratedIdentity);
        }, default);
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        return ReadReceiptValues(conn, tx, token, out _);
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token, out long restoredId,byte[]? expectedGenerated=null)
    {
        restoredId = ReadRestoredId(conn, tx, token,expectedGenerated);
        var after = refreshParent
            ? SqlStageTargetCommand.ReadNative(conn, tx, original.Snapshot.FullId, restoredId, token)
            : null;
        if (refreshParent)
            SqlStageTargetCommand.RequireCanonicalParentMoney(conn, tx, original.Snapshot.FullId, after!, token);
        return Intent.Changes.ToDictionary(c => c.Target, c => ReceiptValue(c.Target.Field, after));
    }

    private SqlWriteValue ReceiptValue(string field, SqlStageTargetCommand.NativeMoney? after) => field switch
    {
        "stage_restore_snapshot" => SqlWriteValue.From(null),
        "stage_restored" => SqlWriteValue.From(Intent.OperationId.ToString("N")),
        "smr_mode" when after is not null => after.Mode,
        "smr_amount" when after is not null => after.Smr,
        "transport_amount" when after is not null => after.Transport,
        _ => throw new InvalidDataException("Unexpected stage restore receipt target.")
    };

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact stage restore intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Восстановление этапа требует защищённой терминальной квитанции.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(batch is { } family) return ApplyBatchAndRecord(conn,tx,intent,family);
        var s = original.Snapshot;
        SqlServerTrash.RequireActiveStageAgreement(conn, tx, s.ObjectId, s.AgreementId);
        using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, s.TrashId, forWrite: true);
        if(!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default))
            throw new SqlWriteDependencyException("Нет защищённого журнала новых ID восстановления этапа.");
        var current = original.RestDeletion is not null
            ? ReadEmptyRest(conn, tx, record, FixtureNonce, original.Group.Epoch, ownEmptyRest, default) :
            Read(conn, tx, s.TrashId, record) with{ProtectedTrashTitle=record.Entry.Title};
        if (SqlActSignatureCommand.Digest(current) != SqlActSignatureCommand.Digest(original))
            throw new SqlWriteDependencyException("Корзина или исходное распределение изменились после подтверждения.");
        // Position/section remaps and derived remainder are still read back
        // natively; the journal enters the transaction at the last DML seam.
        SqlWriteReceipt? recorded=null;
        Action<long,long,long> recordReceipt=(root,owner,audit)=>
        {
            if(recorded is not null)throw new InvalidOperationException("Stage restore receipt already recorded.");
            var identity=new RestoreIdentity(root,owner,audit);
            recorded=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=identity.Encode(intent,FixtureNonce)};
            SqlWriteReceiptStore.Record(conn, tx, intent, recorded);
        };
        var restored=SqlServerTrash.RestoreCore(conn, tx, record, s.ObjectId, intent.OperationId, recordStage: recordReceipt, emptyRestSource: s.EmptyRestSource);
        if(recorded is null || restored.Kind!="contract" ||
            restored.Id != ReadRestoredId(conn, tx, emitted: recorded.GeneratedIdentity))
            throw new InvalidDataException("Не подтверждён восстановленный этап.");
        // ReadRestoredId has already verified the full native rest header,
        // automatic lock, source family/quantities and exact receipt-generated ID.
        var after=original.RestDeletion is null ? VerifyFamilyAfterRestore(conn,tx,current,[(s,restored.Id)]) : null;
        // The native locator proved absence of this exact trash entry in
        // the same transaction. Use one receipt mapping for Apply and UI readback.
        return new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected,
            ReceiptValue(c.Target.Field, after)))) {GeneratedIdentity=recorded.GeneratedIdentity};
    }

    private SqlStageTargetCommand.NativeMoney VerifyFamilyAfterRestore(SqlConnection conn,SqlTransaction tx,
        Original current,IReadOnlyList<(Snapshot Snapshot,long NewId)> restored)
    {
        var fullId=current.Snapshot.FullId;
        var map=restored.ToDictionary(m=>m.Snapshot.OldId,m=>m.NewId);
        var createdIds=map.Values.ToHashSet();
        if(createdIds.Count!=restored.Count)
            throw new SqlWriteDependencyException("Не подтверждены уникальные новые ID этапов.");
        var group=SqlStageCreationCommand.Read(conn,tx,fullId,false,validateCreation:false);
        RequireNoStageLedger(conn,tx,group,map.Keys,default);
        foreach(var item in restored)
        {
            var created=group.Members.Single(m=>m.Id==item.NewId);
            var expected=item.Snapshot;
            if(created.Number!=expected.Number||created.Name!=expected.Name||created.Rest||created.Locked||created.HasTarget)
                throw new InvalidDataException("Изменены данные восстановленного этапа.");
        }
        if(!group.Members.Where(m=>!createdIds.Contains(m.Id)).SequenceEqual(current.Group.Members))
            throw new InvalidDataException("Восстановление изменило чужие этапы.");
        var after=SqlStageTargetCommand.ReadNative(conn,tx,fullId,restored[0].NewId,default,
            captureMaterialTags:true,captureLifecycleTags:true,lifecycleHasRestDigest:true,protectWholeGroup:true);
        // A newly restored percent form is consumed only in the signed group.
        if(!after.MaterialTags.Where(t=>!createdIds.Contains(t.ContractId)||refreshParent)
            .OrderBy(t=>t.ContractId).SequenceEqual(current.MaterialTags
                .Select(t=>map.TryGetValue(t.ContractId,out var id)?t with{ContractId=id}:t).OrderBy(t=>t.ContractId)))
            throw new InvalidDataException("Изменены теги денежного расчёта при восстановлении.");
        var before=current.Money;
        var remaining=after.Stages.Where(m=>!createdIds.Contains(m.Id)).ToArray();
        if(after.HasProtectedDocuments||!after.PreservesIndependentParentMoney(before)||remaining.Length!=before.Stages.Count||
            !after.Mode.Equals(refreshParent?SqlWriteValue.From("sum"):before.Mode)||
            !after.Smr.Equals(refreshParent?SqlWriteValue.From((double)expectedParent.Smr):before.Smr)||
            !after.Transport.Equals(refreshParent?SqlWriteValue.From((double)expectedParent.Transport):before.Transport))
            throw new InvalidDataException("Не подтверждены итоги после восстановления.");
        for(var i=0;i<remaining.Length;i++)
        {
            var expected=before.Stages[i];
            var saved=remaining[i];
            if(expected.Rest&&!refreshParent)
                expected=expected with{Smr=saved.Smr,Transport=saved.Transport,Pnr=saved.Pnr};
            if(saved!=expected)
                throw new InvalidDataException("Изменены посторонние денежные данные при восстановлении.");
        }
        if(refreshParent)
            SqlStageTargetCommand.RequireCanonicalParentMoney(conn,tx,fullId,after,default,
                current.ExpectedParts.Select(p=>map.TryGetValue(p.Id,out var id)?p with{Id=id}:p).OrderBy(p=>p.Id));
        return after;
    }
}
