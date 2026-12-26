using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    internal const int StageForgetChainLimit=SqlStageRestoreCommand.RestoreBatchLimit;

    private static string CurrentForgetFamily(SqlStageRestoreCommand.Original stage)=>
        SqlActSignatureCommand.Digest(new{stage.Group,stage.Money,stage.Parts,stage.ExpectedParts,
            stage.DistributionDigest,stage.ParentSmrAfter,stage.ParentTransportAfter,stage.MaterialTags,
            stage.Money.ParentPnr,stage.Money.ParentPercent});

    // Each native receipt supplies an exact before/after membership edge.
    // Reconstruct only the contiguous deleted suffix of that very same
    // current family, backwards; no missing edge, guessed ID or parent sum.
    // The audit IDs need not be adjacent, but must be in the same order as
    // the durable edges, because the ordinary stage lifecycle serialized
    // those deletes on the parent. Selected stages must all be nonzero.
    internal static void RequireStageForgetChain(IReadOnlyCollection<StageForgetBasis> members)
    {
        if(members.Count is <2 or >StageForgetChainLimit) throw InvalidStageForget();
        var first=members.First();
        var currentFamily=CurrentForgetFamily(first.Stage);
        var owner=first.Stage.Snapshot;
        var live=first.Stage.Group.Members.Select(m=>m.Id).ToHashSet();
        var docs=new HashSet<long>();var trash=new HashSet<long>();var numbers=new HashSet<int>();
        var operations=new HashSet<Guid>();var audits=new HashSet<long>();var systems=new HashSet<long>();var positions=new HashSet<long>();
        var edges=new Dictionary<string,(long OldId,StageForgetBasis Basis)>(StringComparer.Ordinal);
        foreach(var basis in members)
        {
            var shape=RequireStageForgetEnvelope(basis.Envelope);
            var snapshot=basis.Stage.Snapshot;
            if(!shape.HasNonzeroQuantity||snapshot.TrashId<=0||!trash.Add(snapshot.TrashId)||
                snapshot.Number<=0||!numbers.Add(snapshot.Number)||shape.OldId==shape.Parent||!docs.Add(shape.OldId)||
                shape.Parent!=owner.FullId||shape.ObjectId!=owner.ObjectId||shape.CompanyId!=owner.CompanyId||
                basis.Stage.Group.Epoch!=first.Stage.Group.Epoch||basis.DeleteOperation==Guid.Empty||
                basis.DeleteSession==Guid.Empty||!operations.Add(basis.DeleteOperation)||basis.DeleteAuditId is not long auditId||
                auditId<=0||!audits.Add(auditId)||basis.RequestHash.Length!=64||!basis.RequestHash.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F')||string.IsNullOrEmpty(snapshot.Digest)||
                CurrentForgetFamily(basis.Stage)!=currentFamily||
                shape.Systems.Any(id=>!systems.Add(id))||shape.Positions.Any(id=>!positions.Add(id)))
                throw InvalidStageForget();
            _=RequireStageForgetSourceDigest(basis.Envelope,basis.NativeDigest);
            var ids=RequireIndependentStageFamily(shape,basis.Deletion,basis.Stage);
            if(!live.SetEquals(ids)||live.Contains(shape.OldId)||
                !edges.TryAdd(basis.Deletion.AfterMembership,(shape.OldId,basis)))
                throw InvalidIndependentStageForget();
        }
        if((long)docs.Count+systems.Count+positions.Count>SqlWriteGeneratedIds.MaxCount||
            live.Count+docs.Count>StageForgetChainLimit)
            throw InvalidStageForget();
        long? newerAudit=null;
        while(edges.Count!=0)
        {
            var shown=SqlStageDeleteCommand.MembershipIds(live);
            if(!edges.Remove(shown,out var edge)||!live.Add(edge.OldId)||
                edge.Basis.Deletion.BeforeMembership!=SqlStageDeleteCommand.MembershipIds(live)||
                (newerAudit is long newer&&edge.Basis.DeleteAuditId!.Value>=newer))
                throw new SqlWriteDependencyException("Цепочка удалений этапов неполная или изменилась. Все снимки оставлены в корзине.");
            newerAudit=edge.Basis.DeleteAuditId;
        }
    }

    internal static IReadOnlyList<StageForgetBasis> ReadStageForgetChain(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<StageRestoreRecord> records,Guid epoch,bool forWrite,CancellationToken token)
    {
        if(records.Count is <2 or >StageForgetChainLimit) throw InvalidStageForget();
        // Existing batch interpretation proves the complete native snapshots,
        // disjoint retired position/section/contract keys and the shared live
        // group. We never invoke its restoration writer or a money refresh.
        var family=SqlStageRestoreCommand.ReadFamilyForStageForget(conn,tx,records,forWrite,token);
        var result=new List<StageForgetBasis>(records.Count);
        for(var i=0;i<records.Count;i++)
        {
            var record=records[i];var member=family.Members[i];
            var evidence=ReadStageForgetReceiptEvidence(conn,tx,record,epoch,token,verifyColumns:false);
            var original=family.Common with{Snapshot=member.Snapshot,ProtectedTrashTitle=member.Title};
            if(evidence.Shape.OldId!=member.Snapshot.OldId||evidence.Shape.Parent!=member.Snapshot.FullId||
                !evidence.Shape.Systems.SequenceEqual(member.Systems)||!evidence.Shape.Positions.SequenceEqual(member.Positions))
                throw InvalidStageForget();
            result.Add(MakeStageForgetBasis(original,record,evidence));
        }
        if(family.Common.Group.Epoch!=epoch) throw InvalidStageForget();
        RequireStageForgetChain(result);
        var owner=RequireStageForgetEnvelope(result[0].Envelope);
        RequireStageForgetOwner(conn,tx,owner,forWrite,token);
        if(!forWrite) foreach(var item in result) VerifyStageForgetExternal(conn,tx,item);
        return result.AsReadOnly();
    }

    // Same one-entry kernel and exact history proof as ForgetCore. The sole
    // allowed exception to the one-edge membership check is a complete
    // reviewed chain, validated in this same transaction before any DML.
    internal static void ForgetStageChainCore(SqlConnection conn,SqlTransaction tx,
        IReadOnlyList<StageRestoreRecord> records,IReadOnlyList<StageForgetBasis> reviewed,Guid operation)
    {
        RequireStageForgetChain(reviewed);
        if(records.Count!=reviewed.Count||operation==Guid.Empty) throw InvalidStageForget();
        for(var i=0;i<records.Count;i++)
        {
            var record=records[i];var member=reviewed[i];
            RequireStageForgetEnvelopeMatch(record.Entry.Id,record.Entry.Kind,record.Document.RootElement,member);
            if(record.Digest!=member.Stage.Snapshot.Digest||record.PayloadDigest!=member.NativeDigest)
                throw InvalidStageForget();
            _=RequireNoExternalDependencies(conn,tx,record.Document.RootElement);
        }
        foreach(var record in records)
            if(!DeleteForgetRow(conn,tx,record.Entry.Id,ForgetMarker(operation,record.Entry.Id,record.Digest)))
                throw InvalidStageForget();
    }
}
