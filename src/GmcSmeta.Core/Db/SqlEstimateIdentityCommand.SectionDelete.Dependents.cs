using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlEstimateIdentityCommand
{
    // An ordinary source deletion can coexist with independent retained DS
    // and physical stages. The proof never grants a write to these owners.
    private sealed record SectionDeletionRetained(string BeforeGraph,string AfterGraph,string Peers)
    {
        internal string Digest=>SqlActSignatureCommand.Digest(new {BeforeGraph,AfterGraph,Peers});
    }

    private static SqlWriteDependencyException DependentDeletionChanged()=>
        new("Не подтверждён неизменный состав, условия или подписи связанных документов удаления раздела.");

    // Reuse the canonical financial graph. Remove exactly the addressed
    // native source systems/rows and no other key; refuse any retained
    // incoming allocation, family or act reference to that closure.
    internal static SqlLinkedFinancialGraph.Snapshot? ProjectSectionDeletionGraph(SqlLinkedFinancialGraph.Snapshot graph,
        long owner,IReadOnlySet<long> systems,IReadOnlySet<long> positions)
    {
        if(graph.OwnerId!=owner || owner<=0 || systems.Count==0)return null;
        var cells=graph.Cells;
        var systemOwners=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.System,Field:"contract_id"})
            .ToDictionary(p=>p.Key.Id,p=>SqlInteger.RequireInt64(p.Value.Value));
        if(systems.Any(id=>systemOwners.GetValueOrDefault(id)!=owner))return null;
        var positionSystems=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"system_id"})
            .ToDictionary(p=>p.Key.Id,p=>SqlInteger.RequireInt64(p.Value.Value));
        if(!positions.SetEquals(positionSystems.Where(p=>systems.Contains(p.Value)).Select(p=>p.Key)))return null;
        // Calculated remainder shares must not become stale merely because
        // the selected forest has no incoming physical copy yet. The safe
        // old path removes no allocation quantities or active system money.
        if(cells.Any(p=>p.Key is {Entity:SqlWriteEntity.Contract,Field:"stage_rest"} && p.Key.Id!=owner && p.Value.MatchesNative(true)))
        {
            SqlWriteValue? Field(SqlWriteEntity entity,long id,string field)=>cells.GetValueOrDefault(new(entity,id,field));
            bool Zero(SqlWriteValue? value)=>value is not null && (value.Value is null || value.MatchesNative(0d) ||
                value.Value is double amount && amount==0d);
            var mode=Field(SqlWriteEntity.Contract,owner,"smr_mode")?.Value;
            if(mode is not ("sum" or "pos" or "percent" or "systems") ||
                positions.Any(id=>Field(SqlWriteEntity.Position,id,"parent_id") is not {} parent || parent.Value is null &&
                    (Field(SqlWriteEntity.Position,id,"out_of_kp") is not {} outside || !outside.MatchesNative(true) &&
                        !Zero(Field(SqlWriteEntity.Position,id,"qty")))) ||
                mode is "systems" && systems.Any(id=>!Zero(Field(SqlWriteEntity.System,id,"smr_amount"))))return null;
        }
        foreach(var p in cells)
        {
            if(p.Value.Value is null)continue;
            if(p.Key is {Entity:SqlWriteEntity.System,Field:"stage_sys_src"} &&
                systems.Contains(SqlInteger.RequireInt64(p.Value.Value)) ||
                p.Key is {Entity:SqlWriteEntity.Position,Field:"stage_src"} &&
                positions.Contains(SqlInteger.RequireInt64(p.Value.Value)) ||
                p.Key is {Entity:SqlWriteEntity.Position,Field:"parent_id"} &&
                positions.Contains(SqlInteger.RequireInt64(p.Value.Value)) && !positions.Contains(p.Key.Id) ||
                p.Key is {Entity:SqlWriteEntity.ActLine,Field:"position_id"} &&
                positions.Contains(SqlInteger.RequireInt64(p.Value.Value)))return null;
        }
        return new(graph.OwnerId,cells.Where(p=>!(p.Key.Entity==SqlWriteEntity.System && systems.Contains(p.Key.Id) ||
            p.Key.Entity==SqlWriteEntity.Position && positions.Contains(p.Key.Id))).ToDictionary(p=>p.Key,p=>p.Value));
    }

    private static bool MatchesSectionDeletionSource(SqlLinkedFinancialGraph.Snapshot graph,SqlEstimateIdentityOriginal original,
        SqlSectionCreateCommand.Original basis)
    {
        var owner=original.Owner.ContractId;
        if(!graph.HasCompleteNativeSnapshot || graph.OwnerId!=owner)return false;
        var expectedOwners=basis.DeletionDependents.Where(d=>d.Stage && d.StageParentId is null).Select(d=>d.Id).Append(owner).ToHashSet();
        if(!expectedOwners.SetEquals(graph.Cells.Keys.Where(k=>k is {Entity:SqlWriteEntity.Contract,Field:"object_id"}).Select(k=>k.Id)))
            return false;
        var systems=graph.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.System,Field:"contract_id"} &&
            SqlInteger.RequireInt64(p.Value.Value)==owner).Select(p=>p.Key.Id).ToHashSet();
        if(!systems.SetEquals(basis.Sections.Select(s=>s.Id)))return false;
        var positions=graph.Cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"system_id"} &&
            systems.Contains(SqlInteger.RequireInt64(p.Value.Value))).Select(p=>p.Key.Id).ToHashSet();
        if(!positions.SetEquals(original.Rows.Keys))return false;
        foreach(var row in original.Rows.Values)
        {
            SqlWriteValue? Cell(string field)=>graph.Cells.GetValueOrDefault(new(SqlWriteEntity.Position,row.Id,field));
            bool Id(string field,long? expected)=>Cell(field) is {} cell &&
                (cell.Value is null?(long?)null:SqlInteger.RequireInt64(cell.Value))==expected;
            if(!Id("system_id",row.System) || !Id("parent_id",row.Parent) || !Id("stage_src",row.StageSource) ||
                Cell("out_of_kp") is not {} outside ||
                (outside.Value is null?(bool?)null:SqlFlag.Require(outside.Value))!=row.Outside ||
                !row.Name.Equals(Cell("name")) || !row.Unit.Equals(Cell("unit")) ||
                !row.Quantity.Equals(Cell("qty")) || !row.Formulas.Equals(Cell("formulas")))return false;
        }
        return true;
    }

    // The existing native graph of each retained DS includes its direct
    // physical stages. Prove the exact owner set and internal source/act
    // edges before retaining that graph; no stage/foreign row is deleted.
    internal static bool MatchesRetainedDopGraph(SqlLinkedFinancialGraph.Snapshot graph,SqlSectionIdentity main,
        SqlSectionCreateCommand.DeletionDependent dop,IReadOnlyList<SqlSectionCreateCommand.DeletionDependent> stages)
    {
        var cells=graph.Cells;var owners=stages.Select(s=>s.Id).Append(dop.Id).ToHashSet();
        if(graph.OwnerId!=dop.Id || dop.Stage || stages.Any(s=>!s.Stage || s.StageParentId!=dop.Id) ||
            owners.Count!=stages.Count+1 || !owners.SetEquals(cells.Keys.Where(k=>k is {Entity:SqlWriteEntity.Contract,Field:"object_id"}).Select(k=>k.Id)))return false;
        SqlWriteValue? Field(SqlWriteEntity entity,long id,string field)=>cells.GetValueOrDefault(new(entity,id,field));
        bool Is(SqlWriteEntity entity,long id,string field,object? value)=>Field(entity,id,field)?.MatchesNative(value)==true;
        bool Header(long id,bool stage,bool locked,bool rest)=>Is(SqlWriteEntity.Contract,id,"object_id",main.ObjectId) &&
            Is(SqlWriteEntity.Contract,id,"kind",stage?"kp":"dop") && Is(SqlWriteEntity.Contract,id,"stage_of",stage?(long?)dop.Id:null) &&
            Is(SqlWriteEntity.Contract,id,"stage_rest",rest) && Is(SqlWriteEntity.Contract,id,"locked",locked);
        if(!Header(dop.Id,false,dop.Locked,false) || stages.Any(s=>!Header(s.Id,true,s.Locked,s.ComputedRest)))return false;
        var systems=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.System,Field:"contract_id"})
            .ToDictionary(p=>p.Key.Id,p=>SqlInteger.RequireInt64(p.Value.Value));
        var positions=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"system_id"})
            .ToDictionary(p=>p.Key.Id,p=>SqlInteger.RequireInt64(p.Value.Value));
        var systemSources=new HashSet<(long Owner,long Source)>();
        foreach(var (id,owner) in systems)
        {
            if(!owners.Contains(owner) || Field(SqlWriteEntity.System,id,"stage_sys_src") is not {} link)return false;
            if(link.Value is null)continue;
            var source=SqlInteger.RequireInt64(link.Value);
            if(owner==dop.Id || systems.GetValueOrDefault(source)!=dop.Id || !Is(SqlWriteEntity.System,source,"stage_sys_src",null) ||
                !systemSources.Add((owner,source)))return false;
        }
        var positionSources=new HashSet<(long Owner,long Source)>();
        foreach(var (id,system) in positions)
        {
            if(!systems.TryGetValue(system,out var owner) || Field(SqlWriteEntity.Position,id,"parent_id") is not {} parent ||
                parent.Value is long parentId && positions.GetValueOrDefault(parentId)!=system ||
                Field(SqlWriteEntity.Position,id,"stage_src") is not {} link)return false;
            if(link.Value is null)continue;
            var source=SqlInteger.RequireInt64(link.Value);
            if(owner==dop.Id || !positions.TryGetValue(source,out var sourceSystem) || systems.GetValueOrDefault(sourceSystem)!=dop.Id ||
                !Is(SqlWriteEntity.System,system,"stage_sys_src",sourceSystem) || !Is(SqlWriteEntity.Position,source,"stage_src",null) ||
                !positionSources.Add((owner,source)))return false;
        }
        var acts=cells.Where(p=>p.Key is {Entity:SqlWriteEntity.Act,Field:"contract_id"})
            .ToDictionary(p=>p.Key.Id,p=>SqlInteger.RequireInt64(p.Value.Value));
        if(acts.Values.Any(id=>!owners.Contains(id) || stages.Any(s=>s.Id==id && s.ComputedRest)))return false;
        foreach(var line in cells.Where(p=>p.Key is {Entity:SqlWriteEntity.ActLine,Field:"act_id"}))
            if(line.Value.Value is not long act || !acts.TryGetValue(act,out var owner) ||
                Field(SqlWriteEntity.ActLine,line.Key.Id,"position_id")?.Value is not long position ||
                !positions.TryGetValue(position,out var system) || systems.GetValueOrDefault(system)!=owner)return false;
        return true;
    }

    private static string ReadSectionDeletionPeers(SqlConnection conn,SqlTransaction tx,SqlSectionCreateCommand.Original basis,
        CancellationToken token)=>SqlWriteFingerprint.ComputeEvidence(writer=>
    {
        var owner=basis.Identity;
        // The existing scalar legal witness retains the native VAT, forms,
        // tags, articles, legal storage and all act headers/lines. Its own
        // transport mask is separately covered by the exact source graph.
        SqlWriteBinaryCodec.Text(writer,SqlStageTargetCommand.ReadArticleFinancialWitness(conn,tx,owner.ContractId,owner,[],
            token,preserveDirectTransportPeers:true,retainDirectDopStages:basis.DeletionDependents.Any(d=>d.StageParentId is not null)));
        writer.Write(basis.DeletionDependents.Count);
        foreach(var peer in basis.DeletionDependents)
        {
            token.ThrowIfCancellationRequested();
            writer.Write(peer.Id);writer.Write(peer.Stage);writer.Write(peer.Locked);writer.Write(peer.ComputedRest);
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(peer.StageParentId));
            if(peer.Stage)
                SqlWriteBinaryCodec.Text(writer,SqlServerWorkspace.SqlContractLockCommand.ReadRetainedStageContent(conn,tx,
                    peer.Id,owner,peer.Locked,token,computedRest:peer.ComputedRest,nestedDopParent:peer.StageParentId));
            else
            {
                if(owner.Kind!="main" || owner.AgreementId is <=0 || owner.CompanyId is <=0)
                    throw DependentDeletionChanged();
                var stages=basis.DeletionDependents.Where(d=>d.StageParentId==peer.Id).ToArray();
                SqlWriteBinaryCodec.Text(writer,SqlServerWorkspace.SqlContractLockCommand.ReadRetainedDopContent(conn,tx,
                    peer.Id,owner.ObjectId,owner.AgreementId,owner.CompanyId,owner.ContractId,owner.ProtocolEpoch,peer.Locked,token,
                    sectionDeletionLegacy:true,sectionDeletionNestedStages:stages.Length!=0));
                var graph=SqlLinkedFinancialGraph.Read(conn,tx,peer.Id);
                if(stages.Length==0?graph.HasOtherContract:!MatchesRetainedDopGraph(graph,owner,peer,stages))throw DependentDeletionChanged();
                SqlWriteBinaryCodec.Text(writer,SqlLinkedFinancialGraph.Digest(graph));
            }
        }
    });

    private static SectionDeletionRetained? CaptureSectionDeletionPeers(SqlConnection conn,SqlTransaction tx,
        SqlEstimateIdentityOriginal original,SqlSectionCreateCommand.Original basis,long[] systems,long[] positions,CancellationToken token)
    {
        if(basis.DeletionDependents.Count==0)return null;
        var graph=SqlLinkedFinancialGraph.Read(conn,tx,original.Owner.ContractId);
        if(!MatchesSectionDeletionSource(graph,original,basis) ||
            ProjectSectionDeletionGraph(graph,original.Owner.ContractId,systems.ToHashSet(),positions.ToHashSet()) is not {} after)
            throw DependentDeletionChanged();
        return new(SqlLinkedFinancialGraph.Digest(graph),SqlLinkedFinancialGraph.Digest(after),
            ReadSectionDeletionPeers(conn,tx,basis,token));
    }

    private static void RequireSectionDeletionPeers(SqlConnection conn,SqlTransaction tx,SectionDeletion plan,
        bool after,CancellationToken token)
    {
        if(plan.Retained is not {} proof)
        {
            if(plan.Basis.DeletionDependents.Count!=0)throw DependentDeletionChanged();
            return;
        }
        // Pin retained native content/act ranges before the graph check;
        // postjournal and later exact readback reuse this same verification.
        if(ReadSectionDeletionPeers(conn,tx,plan.Basis,token)!=proof.Peers ||
            SqlLinkedFinancialGraph.Digest(SqlLinkedFinancialGraph.Read(conn,tx,plan.Basis.Identity.ContractId))!=
                (after?proof.AfterGraph:proof.BeforeGraph))
            throw DependentDeletionChanged();
    }

    private static IEnumerable<SqlWriteScopeRequest> SectionDeletionPeerScopes(SectionDeletion plan)
    {
        if(plan.Retained is null)yield break;
        var owner=plan.Basis.Identity;
        yield return new(new(SqlWriteEntity.Contract,owner.ContractId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive);
        if(owner.AgreementId is long agreement)
            yield return new(new(SqlWriteEntity.Agreement,agreement,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive);
        foreach(var peer in plan.Basis.DeletionDependents)
            foreach(var role in new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,
                SqlWriteScopeRole.Identity,SqlWriteScopeRole.Aggregate})
                yield return new(new(SqlWriteEntity.Contract,peer.Id,role),SqlWriteLockMode.Shared);
    }
}
