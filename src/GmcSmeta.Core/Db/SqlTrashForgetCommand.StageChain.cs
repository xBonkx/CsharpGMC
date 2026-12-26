using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlTrashForgetCommand
{
    private static string StageForgetProofDigest(SqlServerTrash.StageForgetBasis stage)
    {
        var proof=SqlActSignatureCommand.Digest(new{stage.NativeDigest,stage.DeleteOperation,stage.DeleteSession,
            stage.RequestHash,stage.Deletion,stage.FamilyDigest,stage.Stage.Money.ParentPnr,stage.Stage.Money.ParentPercent});
        // Preserve the single-entry format for originals captured before
        // native audit PK support; new captures bind the exact ID as well.
        return stage.DeleteAuditId is long auditId?SqlActSignatureCommand.Digest(new{proof,auditId}):proof;
    }

    private static void RequireStageChainSelection(IReadOnlyCollection<SqlServerTrash.TrashEntry> entries)
    {
        if(entries.Count is <2 or >SqlServerTrash.StageForgetChainLimit ||
            entries.First().StageOf is not long fullId || fullId<=0 ||
            entries.Select(e=>e.Id).Distinct().Count()!=entries.Count ||
            entries.Any(e=>e.Id<=0||e.StageOf!=fullId||e.Kind!="contract"||e.IsPairedEmptyDop||!e.StageForgetCandidate||
                e.Rows<=0||e.Rows>SqlWriteGeneratedIds.MaxCount) ||
            entries.Sum(e=>e.Rows)>SqlWriteGeneratedIds.MaxCount)
            throw new SqlWriteDependencyException("Выберите независимые удалённые этапы одной непрерывной цепочки КП.");
    }

    private static SqlTrashForgetCommand CreateOwnedStageChain(string nonce,IReadOnlyList<Original> originals,Guid operation,Guid session)
    {
        RequireStageChainSelection(originals.Select(o=>o.Entry).ToArray());
        var members=originals.OrderBy(o=>o.Entry.Id).Select(o=>new SqlTrashForgetCommand(nonce,o,operation,session)).ToArray();
        if(members.Any(m=>m.original.Stage is null||m.original.Paired is not null||m.original.Ordinary is not null||
            m.original.Epoch!=members[0].original.Epoch))
            throw new SqlWriteDependencyException("Не подтверждён набор исходных квитанций этапов.");
        SqlServerTrash.RequireStageForgetChain(members.Select(m=>m.original.Stage!).ToArray());
        return new(members,stageChain:true);
    }

    private static Task<IReadOnlyList<Original>> CaptureOwnedStageChainAsync(string cs,string nonce,
        IReadOnlyList<SqlServerTrash.TrashEntry> entries,Guid epoch,CancellationToken token,SqlWriteFeedCursor shown)
    {
        RequireStageChainSelection(entries);
        return SqlFeedSnapshot.RunOwnedSchema32Async<IReadOnlyList<Original>>(cs,nonce,(conn,tx,ct)=>
        {
            if(shown.IsPartial||SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,shown).ProtocolEpoch!=epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            var records=new List<SqlServerTrash.StageRestoreRecord>(entries.Count);
            try
            {
                long rows=0;
                foreach(var entry in entries)
                {
                    var r=SqlServerTrash.ReadStageRestoreRecord(conn,tx,entry.Id,token:ct);
                    records.Add(r);
                    if(!SqlServerTrash.SameTrashMetadata(r.Entry,entry))
                        throw new SqlWriteDependencyException("Запись корзины изменилась. Обновите список.");
                    var root=r.Document.RootElement;
                    rows+=1L+root.GetProperty("systems").GetArrayLength()+root.GetProperty("positions").GetArrayLength();
                    if(rows>SqlWriteGeneratedIds.MaxCount)
                        throw new SqlWriteDependencyException("Объём снимков превышает проверяемый предел.");
                }
                var reviewed=SqlServerTrash.ReadStageForgetChain(conn,tx,records,epoch,false,ct);
                var originals=entries.Zip(reviewed,(entry,stage)=>new Original(entry,stage.Stage.Snapshot.Digest,epoch,Stage:stage)).ToArray();
                _=CreateOwnedStageChain(nonce,originals,Guid.NewGuid(),Guid.NewGuid());
                return Array.AsReadOnly(originals);
            }
            finally { foreach(var r in records) r.Dispose(); }
        },token);
    }

    private static void RequireSameStageChain(IReadOnlyList<SqlTrashForgetCommand> members,IReadOnlyList<SqlServerTrash.StageForgetBasis> current)
    {
        if(current.Count!=members.Count) throw new SqlWriteDependencyException("Изменился состав цепочки этапов.");
        for(var i=0;i<members.Count;i++) SqlServerTrash.RequireSameStageForget(members[i].original.Stage!,current[i]);
    }

    private SqlWriteReceipt ApplyStageChain(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,
        IReadOnlyList<SqlTrashForgetCommand> members)
    {
        var records=new List<SqlServerTrash.StageRestoreRecord>(members.Count);
        try
        {
            foreach(var member in members)
            {
                var expected=member.original;
                var r=SqlServerTrash.ReadStageRestoreRecord(conn,tx,expected.Entry.Id,forWrite:true);
                records.Add(r);
                if(r.Digest!=expected.Digest||!SqlServerTrash.SameTrashMetadata(r.Entry,expected.Entry)||
                    r.PayloadDigest!=expected.Stage!.NativeDigest)
                    throw new SqlWriteDependencyException("Снимок этапа изменился после подтверждения.");
            }
            var current=SqlServerTrash.ReadStageForgetChain(conn,tx,records,original.Epoch,true,default);
            RequireSameStageChain(members,current);
            SqlServerTrash.ForgetStageChainCore(conn,tx,records,current,intent.OperationId);
            // The common executor records precisely this one receipt after
            // all native trash DELETE/audit writes, then terminally checks it.
            return new(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        }
        finally { foreach(var r in records) r.Dispose(); }
    }

    private void VerifyStageChainTerminal(SqlConnection conn,SqlTransaction tx,IReadOnlyList<SqlTrashForgetCommand> members,
        CancellationToken token)
    {
        var records=new List<SqlServerTrash.StageRestoreRecord>(members.Count);
        try
        {
            foreach(var member in members)
            {
                var saved=member.original;
                var stage=saved.Stage!;
                records.Add(new(saved.Entry,JsonDocument.Parse(stage.Envelope.GetRawText()),saved.Digest,stage.NativeDigest));
            }
            var current=SqlServerTrash.ReadStageForgetChain(conn,tx,records,original.Epoch,true,token);
            RequireSameStageChain(members,current);
            foreach(var proof in current) SqlServerTrash.VerifyStageForgetExternal(conn,tx,proof);
        }
        finally { foreach(var record in records) record.Dispose(); }
    }
}
