using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

internal sealed partial class LinkedStageClientMoney
{
    // One opening/distribution handoff, not a database-wide or UI cache.
    // Parent owns its native graph; a child always still reads its own
    // exact identity, document and full graph before accepting sidecar terms.
    internal sealed record ReadSource(SqlFinancialGraphOriginal Original,SqlWriteFeedCursor Cursor,IReadOnlySet<string> Kinds)
    {
        private LinkedStageClientMoney? Model(string nonce,long full,SqlWriteFeedCursor actual)=>
            !Cursor.IsPartial && actual.IsSameCompletedCheckpoint(Cursor) && Original.EstimateCells && Original.SummaryLink is null &&
            Original.FixtureNonce==nonce && Original.Identity is {Kind:"kp",StageOf:null,Locked:false,AgreementId:null,BaseContractId:null} &&
            Original.Identity.ContractId==full && Original.Identity.ProtocolEpoch==Cursor.ProtocolEpoch &&
            Original.Graph.OwnerId==full && Original.Graph.HasOtherContract && Original.ClientStageMoney is {} model && model.Owns(Original.Graph)?model:null;

        internal LinkedStageClientMoney? TryBorrowStage(SqlFinancialGraphOriginal child,EstimateDocument document,
            SqlWriteFeedCursor cursor,IReadOnlySet<string> kinds,CancellationToken token)
        {
            var owner=child.Identity;
            if(owner.StageOf is not long full || Model(child.FixtureNonce,full,cursor) is not {} model || !Kinds.SetEquals(kinds) ||
                !child.EstimateCells || child.SummaryLink is not null || !child.Graph.HasCompleteNativeSnapshot ||
                owner is not {Kind:"kp",Locked:false,AgreementId:null,BaseContractId:null,Schema32Fixture:true} ||
                owner.ObjectId!=Original.Identity.ObjectId || owner.CompanyId!=Original.Identity.CompanyId || owner.ProtocolEpoch!=cursor.ProtocolEpoch ||
                child.Graph.OwnerId!=owner.ContractId || document.ContractId!=owner.ContractId || document.MoneyFromStages || document.Locked)return null;
            return model.MatchStageOwner(child.Graph,document,token);
        }

        internal IReadOnlyList<ContractTotals>? TryStageTotals(string nonce,long full,SqlWriteFeedCursor cursor,
            string name,IReadOnlyList<SqlServerStages.StageInfo> stages,SqlServerStages.StageInfo? rest,
            IReadOnlyList<SqlServerStages.StageTableRow> rows,CancellationToken token)
        {
            if(Model(nonce,full,cursor) is not {} model)return null;
            return model.MatchDistribution(name,stages,rest,rows,token);
        }
    }

    // Pure equality of the freshly decoded child graph to its actual native
    // member subset, including every operand, tag, owner and position byte.
    // Its SQL Snapshot provenance stays the child's, not the parent's.
    internal LinkedStageClientMoney? MatchStageOwner(SqlLinkedFinancialGraph.Snapshot child,EstimateDocument document,CancellationToken token)
    {
        var stage=child.OwnerId;
        if(stage==source.OwnerId || !owners.Contains(stage) || !EligibleOwners(child,out var childOwners) ||
            childOwners.Length!=1 || !V(child,C,stage,"stage_of").MatchesNative(source.OwnerId) ||
            document.ContractId!=stage || document.Locked || document.MoneyFromStages ||
            document.NativePositionOrders is not {} positions)return null;
        try
        {
            var systems=Ids(source,S,"contract_id").Where(s=>V(source,S,s,"contract_id").MatchesNative(stage)).ToHashSet();
            var ids=Ids(source,P,"system_id").Where(p=>V(source,P,p,"system_id").Value is long sy && systems.Contains(sy)).ToHashSet();
            var obj=V(source,C,stage,"object_id").Value as long?;
            var tag=V(source,C,stage,"material_tag_id").Value as long?;
            bool Member(SqlWriteTarget target)=>target.Entity switch
            {
                C=>target.Id==stage,S=>systems.Contains(target.Id),P=>ids.Contains(target.Id),
                SqlWriteEntity.Object=>target.Id==obj,SqlWriteEntity.Tag=>target.Id==tag,_=>false
            };
            int count=0;
            foreach(var pair in source.Cells)
            {
                token.ThrowIfCancellationRequested();
                if(!Member(pair.Key))continue;
                if(!child.Cells.TryGetValue(pair.Key,out var actual) || !actual.Equals(pair.Value))return null;
                count++;
            }
            if(count!=child.Cells.Count || positions.Count!=ids.Count || document.Positions!=ids.Count ||
                document.Systems!=systems.Count || !positions.Keys.Select(id=>(long)id).ToHashSet().SetEquals(ids) ||
                !positions.All(p=>MatchesOrder(p.Key,p.Value.Order) &&
                    V(child,P,p.Key,"system_id").MatchesNative((long)p.Value.SystemId) &&
                    V(child,P,p.Key,"parent_id").MatchesNative(p.Value.ParentId is int parent?(long?)parent:null) &&
                    V(child,P,p.Key,"stage_src").MatchesNative(p.Value.StageSource) &&
                    V(child,P,p.Key,"out_of_kp").MatchesNative(p.Value.Outside)) ||
                !CurrentMoney(token).TryGetValue((int)stage,out var money) || money.Totals!=document.Totals || money.Mode!=document.SmrMode ||
                money.VatTop!=document.VatTop || money.Rules!=document.FormRuleEvidence || !MatchesRules(document) ||
                !money.Vat.Equals(document.NativeVatRate) || !money.Discount.Equals(document.NativeDiscountRate))return null;
            // Same shared calculation and immutable exact owner terms. No
            // second owner terms/order SELECT and no borrowed writer graph.
            return new(child,new(){[stage]=terms[stage]},ids.ToDictionary(id=>id,id=>orders[id]),childOwners,rules)
            {currentMoney=new System.Collections.ObjectModel.ReadOnlyDictionary<int,SqlStageTargetCommand.ClientMoney>(new Dictionary<int,SqlStageTargetCommand.ClientMoney>{{(int)stage,money}})};
        }
        catch(Exception ex) when(ex is KeyNotFoundException or ArgumentException or OverflowException or SqlWriteDependencyException){return null;}
    }

    private IReadOnlyList<ContractTotals>? MatchDistribution(string name,IReadOnlyList<SqlServerStages.StageInfo> stages,
        SqlServerStages.StageInfo? rest,IReadOnlyList<SqlServerStages.StageTableRow> rows,CancellationToken token)
    {
        try
        {
            var all=rest is null?stages.ToArray():stages.Append(rest).ToArray();
            var full=source.OwnerId;
            string Text(SqlWriteEntity e,long id,string f)=>V(source,e,id,f).Value as string??"";
            if(name!=Text(C,full,"name") || !owners.Where(o=>o!=full).ToHashSet().SetEquals(all.Select(s=>s.Id)) ||
                all.Select(s=>s.Id).Distinct().Count()!=all.Length || all.Any(s=>s.Locked || s.StageSum is not null ||
                    !V(source,C,s.Id,"stage_rest").MatchesNative(s.Rest) || s.Name!=Text(C,s.Id,"name")))return null;
            // Compare actual distribution with the exact native root and
            // allocation set through the existing StageDistributionProjection.
            var index=stages.Select((stage,i)=>(stage.Id,i)).ToDictionary(p=>p.Id,p=>p.i);
            var allocations=stages.Select(_=>new Dictionary<long,decimal>()).ToArray();
            var formulas=stages.ToDictionary(s=>s.Id,_=>new Dictionary<long,string>());
            var roots=new HashSet<long>();
            foreach(var p in orders.Keys)
            {
                token.ThrowIfCancellationRequested();
                if(V(source,P,p,"parent_id").Value is not null || !V(source,P,p,"out_of_kp").MatchesNative(false))continue;
                var sy=SqlInteger.RequireInt64(V(source,P,p,"system_id").Value);
                var contract=SqlInteger.RequireInt64(V(source,S,sy,"contract_id").Value);
                if(contract==full){roots.Add(p);continue;}
                if(!index.TryGetValue(contract,out var i) || V(source,P,p,"stage_src").Value is not long src)continue;
                if(!allocations[i].TryAdd(src,Amount(V(source,P,p,"qty"))))return null;
                var formula=EstimateCellFormula.Read(Text(P,p,"formulas"),"qty");
                if(formula.Length>0)formulas[contract].Add(src,formula);
            }
            if(roots.Count!=rows.Count || allocations.Any(a=>a.Keys.Any(id=>!roots.Contains(id))))return null;
            var projection=new StageDistributionProjection(stages,allocations,formulas);
            foreach(var row in rows)
            {
                token.ThrowIfCancellationRequested();
                if(!roots.Remove(row.SrcId))return null;
                var p=row.SrcId;var sy=SqlInteger.RequireInt64(V(source,P,p,"system_id").Value);
                var expected=projection.Project(sy,Text(S,sy,"name"),p,Text(P,p,"name"),Text(P,p,"unit"),Amount(V(source,P,p,"qty")),Amount(V(source,P,p,"price")));
                if(row.SystemId!=expected.SystemId || row.SystemName!=expected.SystemName || row.Name!=expected.Name || row.Unit!=expected.Unit ||
                    row.Qty!=expected.Qty || row.Price!=expected.Price || row.Rest!=expected.Rest || !row.PerStage.SequenceEqual(expected.PerStage) ||
                    !row.StageFormulas.SequenceEqual(expected.StageFormulas))return null;
            }
            var money=CurrentMoney(token);
            return all.Select(s=>money[checked((int)s.Id)].Totals).ToArray();
        }
        catch(Exception ex) when(ex is KeyNotFoundException or ArgumentException or OverflowException or SqlWriteDependencyException or System.IO.InvalidDataException){return null;}
    }
}
