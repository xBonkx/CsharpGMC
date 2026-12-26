using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using RestoreIdentity=GmcSmeta.Core.Db.SqlStandaloneTrashRestoreCommand.NativeRestoreIdentity;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlStageRestoreCommand
{
    // The existing native StageTarget reader accepts at most 200 members,
    // including the calculated remainder. Reject a larger final family
    // before insertion rather than splitting it into separate operations.
    internal const int RestoreBatchLimit=200;

    internal sealed record BatchMember(Snapshot Snapshot,string Title,long[] Systems,long[] Positions,string NativeDigest);
    internal sealed record BatchOriginal(Original Common,IReadOnlyList<BatchMember> Members);
    private static string BatchDigest(BatchOriginal batch)=>SqlActSignatureCommand.Digest(new
    {batch,batch.Common.Money.ParentPnr,batch.Common.Money.ParentPercent});

    internal static SqlStageRestoreCommand CreateOwnedBatchSchema32(string nonce,BatchOriginal batch,Guid operation,Guid session)
    {
        RequireCompatibleStages(batch.Members);
        var members=batch.Members.OrderBy(m=>m.Snapshot.TrashId).Select(m=>m with
        {Systems=m.Systems.ToArray(),Positions=m.Positions.ToArray()}).ToArray();
        if(batch.Common.Snapshot!=members[0].Snapshot || batch.Common.ProtectedTrashTitle!=members[0].Title ||
            batch.Common.Group.ObjectId!=members[0].Snapshot.ObjectId ||
            batch.Common.Group.FullId!=members[0].Snapshot.FullId ||
            batch.Common.Group.AgreementId!=members[0].Snapshot.AgreementId ||
            batch.Common.Money.HasProtectedDocuments || batch.Common.Group.Members.Count+members.Length>RestoreBatchLimit ||
            batch.Common.Group.Members.Any(m=>members.Any(s=>s.Snapshot.OldId==m.Id||s.Snapshot.Number==m.Number)))
            throw new SqlWriteDependencyException("Изменился исходный состав выбранных этапов.");
        var immutable=batch with{Members=Array.AsReadOnly(members)};
        return new(nonce,immutable.Common,operation,session,immutable);
    }

    private static void RequireCompatibleStages(IReadOnlyCollection<BatchMember> members)
    {
        if(members.Count is <2 or >RestoreBatchLimit)
            throw new SqlWriteDependencyException($"Выберите от 2 до {RestoreBatchLimit} этапов одного КП.");
        var owner=members.First().Snapshot;
        var trash=new HashSet<long>();var docs=new HashSet<long>();var numbers=new HashSet<int>();
        var systems=new HashSet<long>();var positions=new HashSet<long>();
        foreach(var m in members)
        {
            var s=m.Snapshot;
            if(s.TrashId<=0 || !trash.Add(s.TrashId) || s.OldId<=0 || s.OldId==s.FullId || !docs.Add(s.OldId) ||
                s.Number<=0 || !numbers.Add(s.Number) || s.FullId!=owner.FullId || s.ObjectId!=owner.ObjectId ||
                s.AgreementId!=owner.AgreementId || s.CompanyId!=owner.CompanyId ||
                string.IsNullOrEmpty(s.Digest) || string.IsNullOrEmpty(m.NativeDigest) ||
                m.Systems.Any(id=>id<=0 || !systems.Add(id)) || m.Positions.Any(id=>id<=0 || !positions.Add(id)))
                throw new SqlWriteDependencyException("Снимки относятся к разным КП или имеют общие исходные строки/номера.");
        }
        if(owner.FullId<=0 || owner.ObjectId<=0 || (long)docs.Count+systems.Count+positions.Count>SqlWriteGeneratedIds.MaxCount)
            throw new SqlWriteDependencyException("Не подтверждён объём исходных данных этапов.");
    }

    internal static Task<BatchOriginal> CaptureOwnedEntriesAsync(string cs,string nonce,
        IReadOnlyList<SqlServerTrash.TrashEntry> displayed,Guid epoch,CancellationToken token,SqlWriteFeedCursor shown)
    {
        var entries=displayed.OrderBy(e=>e.Id).ToArray();
        if(entries.Length is <2 or >RestoreBatchLimit || entries.Select(e=>e.Id).Distinct().Count()!=entries.Length ||
            entries[0].StageOf is not long fullId || fullId<=0 ||
            entries.Any(e=>e.StageOf!=fullId || e.IsPairedEmptyDop || e.Kind!="contract" || e.Rows<0 || e.Rows>SqlWriteGeneratedIds.MaxCount) ||
            entries.Sum(e=>e.Rows)>SqlWriteGeneratedIds.MaxCount)
            throw new SqlWriteDependencyException("Выберите обычные этапы одного КП.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            if(shown.IsPartial || SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,shown).ProtocolEpoch!=epoch ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,ct))
                throw new SqlWriteDependencyException("Не подтверждён защищённый контекст восстановления этапов.");
            var records=new List<SqlServerTrash.StageRestoreRecord>(entries.Length);
            try
            {
                long nativeRows=0;
                foreach(var entry in entries)
                {
                    var r=SqlServerTrash.ReadStageRestoreRecord(conn,tx,entry.Id,token:ct);
                    records.Add(r);
                    if(!SqlServerTrash.SameTrashMetadata(r.Entry,entry))
                        throw new SqlWriteDependencyException("Запись корзины изменилась. Обновите список.");
                    var root=r.Document.RootElement;
                    nativeRows+=1L+root.GetProperty("systems").GetArrayLength()+root.GetProperty("positions").GetArrayLength();
                    if(nativeRows>SqlWriteGeneratedIds.MaxCount)
                        throw new SqlWriteDependencyException("Не подтверждён объём исходных данных этапов.");
                }
                var captured=ReadBatch(conn,tx,records,false,ct);
                if(captured.Common.Group.Epoch!=epoch || captured.Common.Group.FullId!=fullId)
                    throw new SqlWriteDependencyException("Изменилось поколение протокола или исходное КП.");
                // Validate the entire intent, receipt payload and canonical
                // lock scope budget on the worker, before confirmation.
                _=SqlWriteGeneratedIds.PayloadBytes(captured.Members.Count*2);
                _=CreateOwnedBatchSchema32(nonce,captured,Guid.NewGuid(),Guid.NewGuid());
                return captured;
            }
            finally { foreach(var r in records) r.Dispose(); }
        },token);
    }

    // Trash-only chain reuses exactly the same group owner, aggregate
    // membership and retired physical-key evidence, without any DML.
    internal static BatchOriginal ReadFamilyForStageForget(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<SqlServerTrash.StageRestoreRecord> records,bool forWrite,CancellationToken token)=>
        ReadBatch(conn,tx,records,forWrite,token);

    private static BatchOriginal ReadBatch(SqlConnection conn,SqlTransaction tx,IReadOnlyList<SqlServerTrash.StageRestoreRecord> records,
        bool forWrite,CancellationToken token)
    {
        var members=new List<BatchMember>(records.Count);
        foreach(var record in records)
        {
            var root=record.Document.RootElement;
            var snapshot=ReadSnapshot(record.Entry.Id,record);
            // Historical missing tables are not proof of absent protected
            // rows; all original DumpContracts sections must be present.
            foreach(var section in ("contracts systems positions acts act_lines procurement movements shipment_lines "+
                "smr_costs attachments spec_revisions contract_links price_links").Split(' '))
                if(!root.TryGetProperty(section,out var value)||value.ValueKind!=JsonValueKind.Array)
                    throw new SqlWriteDependencyException("Снимок этапа неполный: "+section);
            long[] Keys(string table)=>root.GetProperty(table).EnumerateArray().Select(row=>row.GetProperty("id").GetInt64()).Order().ToArray();
            var systems=Keys("systems");var positions=Keys("positions");
            if(positions.LongLength!=record.Entry.Rows)
                throw new SqlWriteDependencyException("Количество позиций снимка этапа изменилось.");
            members.Add(new(snapshot,record.Entry.Title,systems,positions,record.PayloadDigest));
        }
        RequireCompatibleStages(members);
        if(!members.Select(m=>m.Snapshot.TrashId).SequenceEqual(members.Select(m=>m.Snapshot.TrashId).Order()))
            throw new SqlWriteDependencyException("Не подтверждён порядок снимков этапов.");
        SqlServerTrash.RequireStageBatchColumns(conn,tx,records);
        SqlServerTrash.RequireOrdinaryRowsRetired(conn,tx,RetiredStageRows(members),forWrite,token);
        var snapshots=members.Zip(records,(m,r)=>(m.Snapshot,r.Document.RootElement)).ToArray();
        var shared=ReadFamily(conn,tx,snapshots,token,protectWholeGroup:true) with{ProtectedTrashTitle=members[0].Title};
        return new(shared,members.AsReadOnly());
    }

    private static SqlServerTrash.RetiredTrashRows RetiredStageRows(IEnumerable<BatchMember> members)
    {
        var list=members.ToArray();
        return new(null,list.Select(m=>m.Snapshot.OldId).Order().ToArray(),
            list.SelectMany(m=>m.Systems).Order().ToArray(),list.SelectMany(m=>m.Positions).Order().ToArray());
    }

    // Existing generated-identity slot, two typed namespaces. Member ordinal
    // is bound by the exact original digest in the intent. Root and audit PKs
    // may share a numeric value across their different SQL tables.
    internal byte[] EncodeBatchIdentity(IReadOnlyList<RestoreIdentity> identities)
    {
        if(batch is not { } expected || identities.Count!=expected.Members.Count ||
            identities.Any(i=>i.ObjectId!=ObjectId || expected.Members.Any(m=>m.Snapshot.OldId==i.RootId)))
            throw new InvalidDataException("Неверная общая карта новых ID этапов.");
        return SqlWriteGeneratedIds.Encode(Intent,FixtureNonce,
            identities.Select(i=>i.RootId).Concat(identities.Select(i=>i.AuditId)).ToArray(),
            firstNamespaceCount:identities.Count);
    }

    internal IReadOnlyList<RestoreIdentity> DecodeBatchIdentity(byte[] payload,byte[]? emitted=null)
    {
        if(batch is not { } expected || emitted is not null && !emitted.AsSpan().SequenceEqual(payload))
            throw new InvalidDataException("Изменены точные ID группы восстановления этапов.");
        var count=expected.Members.Count;
        var ids=SqlWriteGeneratedIds.Decode(payload,new SqlWriteGeneratedIds.RequestIdentity(Intent),FixtureNonce,count*2,count);
        var identities=Array.AsReadOnly(Enumerable.Range(0,count).Select(i=>new RestoreIdentity(ids[i],ObjectId,ids[count+i])).ToArray());
        if(identities.Any(i=>expected.Members.Any(m=>m.Snapshot.OldId==i.RootId)))
            throw new InvalidDataException("Восстановление повторно использовало старый ID этапа.");
        return identities;
    }
    private IReadOnlyList<RestoreIdentity> ReadBatchRestoredIds(SqlConnection conn,SqlTransaction tx,
        BatchOriginal expected,CancellationToken token,byte[]? emitted=null,bool forWrite=false)
    {
        var count=expected.Members.Count;
        var payload=SqlWriteGeneratedIds.ReadPayload(conn,tx,Intent,SqlWriteGeneratedIds.PayloadBytes(count*2),token)??
            throw new SqlWriteDependencyException("Нет защищённой карты ID этапов в журнале.");
        var identities=DecodeBatchIdentity(payload,emitted);
        VerifyNativeRestoreTargets(conn,tx,expected.Members.Zip(identities,(m,id)=>(m.Snapshot,m.Title,id)).ToArray(),token);
        SqlServerTrash.RequireOrdinaryRowsRetired(conn,tx,RetiredStageRows(expected.Members),forWrite,token);
        return identities;
    }

    internal Task<IReadOnlyList<RestoreIdentity>> ReadConfirmedRestoredIdsAsync(string cs,Guid owner,SqlWriteExecutionResult result)
    {
        var family=batch??throw new InvalidOperationException("Не выбрана группа этапов.");
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
        {
            if(SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct).ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола восстановления.");
            return ReadBatchRestoredIds(conn,tx,family,ct,receipt.GeneratedIdentity);
        },default);
    }

    private SqlWriteReceipt ApplyBatchAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,BatchOriginal basis)
    {
        var first=basis.Common.Snapshot;
        SqlServerTrash.RequireActiveStageAgreement(conn,tx,first.ObjectId,first.AgreementId);
        if(!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default))
            throw new SqlWriteDependencyException("Нет защищённого журнала новых ID восстановления этапов.");
        var records=new List<SqlServerTrash.StageRestoreRecord>(basis.Members.Count);
        try
        {
            // Canonical trash order; all logical scopes are held by the
            // common executor before any native work begins.
            foreach(var member in basis.Members)
            {
                var record=SqlServerTrash.ReadStageRestoreRecord(conn,tx,member.Snapshot.TrashId,forWrite:true);
                records.Add(record);
                if(record.Digest!=member.Snapshot.Digest||record.PayloadDigest!=member.NativeDigest)
                    throw new SqlWriteDependencyException("Снимок этапа изменился после подтверждения.");
            }
            var current=ReadBatch(conn,tx,records,true,default);
            if(BatchDigest(current)!=BatchDigest(basis))
                throw new SqlWriteDependencyException("Корзина или исходное распределение изменились после подтверждения.");
            SqlWriteReceipt? recorded=null;
            var emitted=SqlServerTrash.RestoreStageBatchCore(conn,tx,records,first.ObjectId,first.FullId,intent.OperationId,identities=>
            {
                if(recorded is not null) throw new InvalidOperationException("Stage batch receipt already recorded.");
                recorded=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=EncodeBatchIdentity(identities)};
                SqlWriteReceiptStore.Record(conn,tx,intent,recorded);
            });
            if(recorded is null || !ReadBatchRestoredIds(conn,tx,basis,default,recorded.GeneratedIdentity,forWrite:true).SequenceEqual(emitted))
                throw new InvalidDataException("Не подтверждены восстановленные этапы.");
            var after=VerifyFamilyAfterRestore(conn,tx,current.Common,
                basis.Members.Zip(emitted,(member,id)=>(member.Snapshot,id.RootId)).ToArray());
            return new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,
                ReceiptValue(c.Target.Field,after)))){GeneratedIdentity=recorded.GeneratedIdentity};
        }
        finally { foreach(var record in records) record.Dispose(); }
    }
}
