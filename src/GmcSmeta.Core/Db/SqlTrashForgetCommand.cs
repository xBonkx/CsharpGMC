using System.Data;
using Microsoft.Data.SqlClient;
using PairedDop = GmcSmeta.Core.Db.SqlServerTrash.SqlEmptyDopTrashRestoreCommand;

namespace GmcSmeta.Core.Db;

/// <summary>One reviewed irreversible discard of an independent trash
/// snapshot. No live document is changed; legacy protected-stage, archive
/// and legal-history safeguards remain in the common ForgetCore.</summary>
internal sealed partial class SqlTrashForgetCommand : ISqlWriteAdapter
{
    internal const int OrdinaryBatchLimit = 16;
    internal const string FixtureKind = "fixture32_trash_forget";
    internal static bool IsTrashOnlyTarget(SqlWriteTarget target) =>
        target.Entity == SqlWriteEntity.Trash && target.Field == "snapshot";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;

    internal sealed record Original(SqlServerTrash.TrashEntry Entry, string Digest, Guid Epoch,
        PairedDop.Original? Paired = null, SqlServerTrash.StageForgetBasis? Stage = null, System.Text.Json.JsonElement? Ordinary = null);
    private readonly Original original;
    private readonly SqlWriteScopePlan scope;
    private readonly SqlServerTrash.RetiredTrashRows? ordinaryRows;
    private readonly SqlTrashForgetCommand[]? ordinaryBatch;
    private readonly bool stageChainBatch;

    private SqlTrashForgetCommand(string nonce, Original original, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) ||
            original.Entry.Id <= 0 || original.Entry.Kind is not ("object" or "contract") ||
            string.IsNullOrWhiteSpace(original.Digest) || original.Epoch == Guid.Empty)
            throw new ArgumentException("Exact owned trash original required.");
        FixtureNonce = nonce;
        var target = new SqlWriteTarget(SqlWriteEntity.Trash, original.Entry.Id, "snapshot");
        SqlWriteExpectation[] dependencies = [];
        IEnumerable<SqlWriteScopeRequest> requests =
            [new(new(SqlWriteEntity.Trash, original.Entry.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive)];
        if (original.Stage is { } stage)
        {
            if (original.Paired is not null || original.Entry.IsPairedEmptyDop || original.Entry.Rows != stage.Envelope.GetProperty("positions").GetArrayLength() ||
                original.Entry.StageOf != stage.Stage.Snapshot.FullId || original.Entry.Id != stage.Stage.Snapshot.TrashId ||
                original.Digest != stage.Stage.Snapshot.Digest || original.Epoch != stage.Stage.Group.Epoch ||
                stage.DeleteOperation == operation) throw new ArgumentException("Exact neutral stage trash original required.");
            var proof = new SqlWriteExpectation(new(SqlWriteEntity.Trash, original.Entry.Id, "stage_forget_basis"),
                SqlWriteValue.From(StageForgetProofDigest(stage)));
            dependencies = [proof];
            requests = SqlStageRestoreCommand.LifecycleScopes(stage.Stage, restoring:false)
                .Append(SqlPlainPositionRead.FieldScope(proof.Target, SqlWriteLockMode.Shared));
            if(stage.CompanyId is long company)
                requests=requests.Append(new(new(SqlWriteEntity.Company,company,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared));
            original = original with { Stage = stage with { Envelope = stage.Envelope.Clone() } };
        }
        else if (original.Paired is { } paired)
        {
            PairedDop.RequireOriginal(nonce, paired, operation);
            if (!SqlServerTrash.SameTrashMetadata(original.Entry, paired.Entry) ||
                paired.Digest != original.Digest || paired.Cursor.ProtocolEpoch != original.Epoch)
                throw new ArgumentException("Exact paired trash original required.");
            var proof = PairedDop.LifecycleProof(paired);
            dependencies = [proof];
            requests = PairedDop.LifecycleScopes(paired, proof.Target);
            original = original with { Paired = paired with { Envelope = paired.Envelope.Clone() } };
        }
        else if (original.Entry.IsPairedEmptyDop || original.Entry.StageOf is not null)
            throw new ArgumentException("Exact paired trash original required.");
        if(original.Ordinary is { } envelope)
        {
            if(original.Stage is not null || original.Paired is not null) throw new ArgumentException("Ambiguous trash snapshot.");
            ordinaryRows=SqlServerTrash.ReadOrdinaryForgetRows(envelope,original.Entry.Kind,original.Entry.Rows);
            original=original with{Ordinary=envelope.Clone()};
        }
        this.original = original;
        Intent = new(operation, session, FixtureKind,
            [new(target, SqlWriteValue.From(original.Digest), SqlWriteValue.From(null))],
            dependencies, protocolEpoch: original.Epoch);
        scope = new(requests.Append(SqlPlainPositionRead.FieldScope(target, SqlWriteLockMode.Exclusive)));
    }

    internal static SqlTrashForgetCommand CreateOwnedSchema32(string nonce, Original original,
        Guid operation, Guid session) => new(nonce, original, operation, session);

    // One existing operation, one session and journal. The private single
    // entry adapters below are only the exact existing validation/DML/proof;
    // they are never submitted separately to the executor.
    private SqlTrashForgetCommand(SqlTrashForgetCommand[] members,bool stageChain=false)
    {
        ordinaryBatch=members;
        stageChainBatch=stageChain;
        FixtureNonce=members[0].FixtureNonce;
        original=members[0].original;
        var first=members[0].Intent;
        Intent=new(first.OperationId,first.ClientSessionId,FixtureKind,
            members.SelectMany(m=>m.Intent.Changes),members.SelectMany(m=>m.Intent.Expectations),
            atomicGroupId:first.OperationId,protocolEpoch:original.Epoch);
        scope=new(members.SelectMany(m=>m.scope.Requests));
    }

    internal static SqlTrashForgetCommand CreateOwnedBatchSchema32(string nonce,IReadOnlyList<Original> originals,
        Guid operation,Guid session)
    {
        if(originals.Count>=2&&originals.All(o=>o.Stage is not null))
            return CreateOwnedStageChain(nonce,originals,operation,session);
        RequireOrdinaryBatchSelection(originals.Select(o=>o.Entry).ToArray());
        var members=originals.OrderBy(o=>o.Entry.Id).Select(o=>new SqlTrashForgetCommand(nonce,o,operation,session)).ToArray();
        if(members.Any(m=>m.ordinaryRows is null || m.original.Ordinary is null ||
            m.original.Stage is not null || m.original.Paired is not null || m.original.Epoch!=members[0].original.Epoch))
            throw new SqlWriteDependencyException("Записи корзины не относятся к одной проверенной версии.");
        var owners=new HashSet<long>();var docs=new HashSet<long>();var systems=new HashSet<long>();var positions=new HashSet<long>();
        foreach(var member in members)
        {
            var rows=member.ordinaryRows!;
            var root=member.original.Ordinary!.Value;
            if(rows.Object is long obj && !owners.Add(obj) ||
                rows.Documents.Any(id=>!docs.Add(id)) || rows.Systems.Any(id=>!systems.Add(id)) || rows.Positions.Any(id=>!positions.Add(id)) ||
                root.TryGetProperty("kp_source_links",out var links) && links.GetArrayLength()!=0)
                throw new SqlWriteDependencyException("Снимки имеют общие строки или внешние связи. Удалите их отдельно после проверки.");
        }
        // A whole retired object and a separate retired contract from that
        // object do not form independent snapshots, even with disjoint PKs.
        if(members.Any(m=>m.original.Entry.Kind=="contract" && owners.Contains(
            m.original.Ordinary!.Value.GetProperty("contracts")[0].GetProperty("object_id").GetInt64())) ||
            (long)docs.Count+systems.Count+positions.Count>SqlWriteGeneratedIds.MaxCount)
            throw new SqlWriteDependencyException("Снимки не независимы или превышают проверяемый объём.");
        return new(members);
    }

    private static void RequireOrdinaryBatchSelection(IReadOnlyCollection<SqlServerTrash.TrashEntry> entries)
    {
        if(entries.Count is <2 or >OrdinaryBatchLimit || entries.Select(e=>e.Id).Distinct().Count()!=entries.Count ||
            entries.Any(e=>e.Id<=0 || e.Kind is not ("object" or "contract") || e.StageOf is not null || e.IsPairedEmptyDop))
            throw new SqlWriteDependencyException("Выберите от 2 до 16 независимых записей. Связанные этапы и ДС проверяются отдельно.");
    }

    internal static Task<IReadOnlyList<Original>> CaptureOwnedEntriesAsync(string cs,string nonce,
        IReadOnlyList<SqlServerTrash.TrashEntry> displayed,Guid epoch,CancellationToken token,SqlWriteFeedCursor shown)
    {
        var entries=displayed.OrderBy(e=>e.Id).ToArray();
        if(entries.Length>=2&&entries.All(e=>e.StageOf is not null))
            return CaptureOwnedStageChainAsync(cs,nonce,entries,epoch,token,shown);
        RequireOrdinaryBatchSelection(entries);
        return SqlFeedSnapshot.RunOwnedSchema32Async<IReadOnlyList<Original>>(cs,nonce,(conn,tx,ct)=>
        {
            if(shown.IsPartial || SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,shown).ProtocolEpoch!=epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            var originals=new List<Original>(entries.Length);
            foreach(var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                originals.Add(ReadOrdinary(conn,tx,entry,epoch,ct));
            }
            // Validate independence before displaying the irreversible prompt.
            _=CreateOwnedBatchSchema32(nonce,originals,Guid.NewGuid(),Guid.NewGuid());
            return originals.AsReadOnly();
        },token);
    }

    private static Original ReadOrdinary(SqlConnection conn,SqlTransaction tx,SqlServerTrash.TrashEntry displayed,
        Guid epoch,CancellationToken token)
    {
        using var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,displayed.Id,token:token,allowObject:true);
        if(!SqlServerTrash.SameTrashMetadata(record.Entry,displayed))
            throw new SqlWriteDependencyException("Запись корзины изменилась. Обновите список.");
        return ReadOrdinary(conn,tx,record,epoch,token);
    }

    private static Original ReadOrdinary(SqlConnection conn,SqlTransaction tx,SqlServerTrash.StageRestoreRecord record,
        Guid epoch,CancellationToken token)
    {
        var rows=SqlServerTrash.ReadOrdinaryForgetRows(record.Document.RootElement,record.Entry.Kind,record.Entry.Rows);
        SqlServerTrash.RequireOrdinaryForgetColumns(conn,tx,record.Document.RootElement);
        SqlServerTrash.RequireOrdinaryRowsRetired(conn,tx,rows,false,token);
        return new Original(record.Entry,record.Digest,epoch,Ordinary:record.Document.RootElement.Clone());
    }

    internal static async Task<Original> CaptureOwnedEntryAsync(string cs, string nonce,
        SqlServerTrash.TrashEntry displayed, Guid epoch, CancellationToken token = default, SqlWriteFeedCursor? shown = null)
    {
        if (displayed.IsPairedEmptyDop)
        {
            if (shown is not { IsPartial: false } || shown.ProtocolEpoch != epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            var paired = await PairedDop.CaptureOwnedEntryAsync(cs, nonce, displayed, shown, token, forForget: true)
                .ConfigureAwait(false);
            return new(paired.Entry, paired.Digest, epoch, paired);
        }
        return await SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            if (SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown).ProtocolEpoch != epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, displayed.Id, token: ct, allowObject: true);
            if (!SqlServerTrash.SameTrashMetadata(record.Entry, displayed))
                throw new SqlWriteDependencyException("Запись корзины изменилась. Обновите список.");
            if (displayed.StageOf is long parent)
            {
                var stage=SqlServerTrash.ReadStageForget(conn,tx,record,epoch,false,ct);
                if(stage.Stage.Snapshot.FullId!=parent) throw new SqlWriteDependencyException("Изменился исходный этап корзины.");
                return new Original(displayed,record.Digest,epoch,Stage:stage);
            }
            return ReadOrdinary(conn,tx,record,epoch,ct);
        }, token).ConfigureAwait(false);
    }

    private string Marker=>SqlServerTrash.ForgetMarker(Intent.OperationId,original.Entry.Id,original.Digest);

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
    {
        VerifyTerminalForget(conn, tx, token);
        return Intent.Changes.ToDictionary(c=>c.Target,_=>SqlWriteValue.From(null));
    }

    internal void VerifyTerminalForget(SqlConnection conn, SqlTransaction tx, CancellationToken token, bool forWrite = false)
    {
        if(ordinaryBatch is { } batch)
        {
            foreach(var member in batch) member.VerifyTerminalForget(conn,tx,token,forWrite&&!stageChainBatch);
            if(forWrite&&stageChainBatch) VerifyStageChainTerminal(conn,tx,batch,token);
            return;
        }
        // Absence alone is not proof: a different employee may have restored
        // or discarded the entry. Require our exact immutable journal marker.
        using var cmd = new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.change_log
            WHERE entity=N'trash' AND entity_id=@id AND action=N'forget'
              AND DATALENGTH(details)=DATALENGTH(@marker)
              AND CONVERT(varbinary(max),details)=CONVERT(varbinary(max),@marker)
              AND NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id=@id);
            """, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = original.Entry.Id;
        cmd.Parameters.Add("@marker", SqlDbType.NVarChar, 200).Value = Marker;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(cmd, token)) != 1)
            throw new SqlWriteDependencyException("Не подтверждено окончательное удаление этой записи корзины.");
        // Only the guarded transaction checks that our DML/journal touched no
        // live family. Later reconciliation must not mistake a legitimate
        // subsequent peer edit for a failure of this trash-only operation.
        if(forWrite && original.Paired is null && original.Stage is null)
        {
            SqlServerTrash.VerifyOrdinaryForgetExternal(conn,tx,original.Ordinary!.Value);
            SqlServerTrash.RequireOrdinaryRowsRetired(conn,tx,ordinaryRows ??
                throw new SqlWriteDependencyException("Не подтверждён состав удалённого снимка."),true,token);
        }
        if (forWrite && original.Paired is { } paired)
            PairedDop.VerifyForgottenFamily(conn, tx, paired, FixtureNonce, token);
        if(forWrite && original.Stage is { } stage)
        {
            using var saved=new SqlServerTrash.StageRestoreRecord(original.Entry,
                System.Text.Json.JsonDocument.Parse(stage.Envelope.GetRawText()),original.Digest,stage.NativeDigest);
            SqlServerTrash.RequireSameStageForget(stage,SqlServerTrash.ReadStageForget(conn,tx,saved,original.Epoch,true,token));
            SqlServerTrash.VerifyStageForgetExternal(conn,tx,stage);
        }
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact trash deletion intent required.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if(ordinaryBatch is { } batch)
        {
            if(stageChainBatch) return ApplyStageChain(conn,tx,intent,batch);
            // The common executor records only this combined receipt after
            // every member succeeded, then runs the complete terminal proof.
            var changes=batch.SelectMany(member=>member.Apply(conn,tx,member.Intent).Changes).ToArray();
            return new(intent,changes);
        }
        using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, original.Entry.Id,
            forWrite: true, allowObject: true);
        if (record.Digest != original.Digest || !SqlServerTrash.SameTrashMetadata(record.Entry, original.Entry))
            throw new SqlWriteDependencyException("Снимок корзины изменился после подтверждения.");
        if (original.Paired is { } paired)
        {
            SqlServerTrash.SqlEmptyDopTrashCommand.RequirePairAvailable(conn, tx, locked: true, default);
            var current = PairedDop.ReadBefore(conn, tx, record, paired.Cursor, FixtureNonce,
                forWrite: true, default, forForget: true);
            if (current.Digest != paired.Digest || current.PayloadDigest != paired.PayloadDigest ||
                current.Evidence != paired.Evidence || current.Family != paired.Family)
                throw new SqlWriteDependencyException("Корзина или исходное основание ДС изменились после подтверждения.");
        }
        if(original.Stage is { } stage)
            SqlServerTrash.RequireSameStageForget(stage,SqlServerTrash.ReadStageForget(conn,tx,record,original.Epoch,true,default));
        if(original.Paired is null && original.Stage is null)
        {
            // The original already binds the native digest, but also check the
            // exact tree used for the post-journal retirement and archive proof.
            if(ordinaryRows is null || original.Ordinary is not { } envelope ||
                !System.Text.Json.JsonElement.DeepEquals(envelope,record.Document.RootElement))
                throw new SqlWriteDependencyException("Не подтверждён исходный состав корзины.");
            SqlServerTrash.RequireOrdinaryRowsRetired(conn,tx,ordinaryRows,true,default);
        }
        if (!SqlServerTrash.ForgetCore(conn, tx, original.Entry.Id, record.Entry.Kind,
            record.Document.RootElement, Marker, original.Paired?.Evidence, original.Stage))
            throw new SqlWriteDependencyException("Запись корзины уже отсутствует.");
        // This receipt remains provisional until exact absence and our audit
        // marker are proved after recording it, in the same transaction.
        var change = intent.Changes[0];
        return new(intent, [new(change.Target, change.Expected, SqlWriteValue.From(null))]);
    }
}
