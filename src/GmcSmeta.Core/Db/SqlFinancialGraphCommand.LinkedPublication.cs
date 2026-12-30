using System.Collections.Frozen;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // A mounted ordinary nonfixed physical stage has its own leaf graph. Its
    // exact current client-money witness already proves one owner, no acts,
    // unfixed/unlocked terms and native order; it grants no write admission.
    private static bool LeafStagePublication(SqlFinancialGraphOriginal basis)
    {
        var owner=basis.Identity;var graph=basis.Graph;
        if(!basis.EstimateCells || basis.SummaryLink is not null ||
            owner is not {Schema32Fixture:true,Kind:"kp",StageOf:>0,ParentKind:"kp",ParentBaseId:null,
                Locked:false,AgreementId:null,BaseContractId:null,AnnexNumber:""} ||
            owner.CompanyId is <=0 || owner.StageOf==owner.ContractId || graph.OwnerId!=owner.ContractId ||
            graph.HasOtherContract || basis.ClientStageMoney?.Owns(graph)!=true)return false;
        bool Is(string field,object? value)=>graph.Cells.TryGetValue(new(SqlWriteEntity.Contract,owner.ContractId,field),out var raw) &&
            raw.MatchesNative(value);
        return Is("stage_of",owner.StageOf) && Is("object_id",owner.ObjectId) && Is("form",owner.Form);
    }

    internal static bool HasLinkedRootPublicationGraph(SqlFinancialGraphOriginal basis)=>
        basis.Identity.StageOf is null ? basis.Graph.HasOtherContract : LeafStagePublication(basis);

    private static (string Field,long[] Positions)? FullLinkedCellSelection(SqlFinancialGraphOriginal basis,string field,IEnumerable<long> ids)
    {
        if(basis.Identity.Kind!="kp" || !HasLinkedRootPublicationGraph(basis))return null;
        var selected=ids.Take(SqlLinkedFinancialGraph.MaxLinkedTerminalPositions+1).ToArray();
        if(basis.Identity.StageOf is not null && (selected.Length!=1 || field is not ("price" or "work_price")))return null;
        return selected.Length is >0 and <=SqlLinkedFinancialGraph.MaxLinkedTerminalPositions?(field,selected):null;
    }

    // Full (non-addressed) linked cell writers already verify their
    // entire native graph AFTER the journal. Only its exact own event can
    // retain that terminal graph; no new writer or linked authority.
    internal SqlFinancialGraphOriginal? AdvanceOwnLinkedRootPublication(string nonce,SqlFinancialGraphOriginal displayed,
        SqlSectionIdentity current,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteReceipt own,Guid session,
        Func<SqlLinkedFinancialGraph.Snapshot,IReadOnlySet<long>,bool> terminalCurrent,Func<bool>? addressedRestTerminal=null)
    {
        var owner=displayed.Identity;
        bool leafStage=owner.StageOf is not null;
        if(!displayed.EstimateCells || displayed.Identity!=original.Identity || current!=owner ||
            owner is not {Schema32Fixture:true,Kind:"kp",Locked:false,AgreementId:null,BaseContractId:null} || owner.CompanyId is <=0 ||
            nonce!=FixtureNonce || displayed.FixtureNonce!=nonce || displayed.SummaryLink is not null || original.SummaryLink is not null ||
            historical is not null || addressedPurchase is not null || addressedLinkedSale is not null ||
            addressedFinancialRoot is not null || restCopyWork is not null || linkedSale is not null || group is not null ||
            (estimateRootQuantity is null ? externalGuard is not null || extraDependencies.Length!=0 :
                directCompanyQuantity || externalGuard is null || extraDependencies.Length!=2) ||
            materialMarkup is not null || PriceDiscountSmrMode is not null || materialsPlannedPurchase is not null ||
            summaryPlanClear is not null || IsSummaryWorkClear || IsSummaryMainSaleClear || independentWorkbookGuard || catalogPurchase ||
            !HasLinkedRootPublicationGraph(displayed) || displayed.Graph.OwnerId!=owner.ContractId ||
            !SqlLinkedFinancialGraph.Same(displayed.Graph,original.Graph) ||
            floor.IsPartial || page.MoreInWindow || page.HasSilentJournalEntries || !page.HasValidContinuationFrom(floor) ||
            owner.ProtocolEpoch!=floor.ProtocolEpoch || Intent.ProtocolEpoch!=floor.ProtocolEpoch ||
            session==Guid.Empty || Intent.ClientSessionId!=session || own.ClientSessionId!=session ||
            own.OperationId!=Intent.OperationId || own.RequestFingerprint!=Intent.RequestFingerprint || own.GeneratedIdentity is not null ||
            !own.Changes.SequenceEqual(Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) ||
            page.Notifications is not [var notification] || !page.ContainsNotificationAfter(floor,notification) ||
            notification.OperationId!=own.OperationId || notification.ClientSessionId!=session ||
            notification.RequestFingerprint!=own.RequestFingerprint) return null;
        var graph=original.Graph;
        object? V(SqlWriteEntity entity,long id,string field)=>graph.Cells.GetValueOrDefault(new(entity,id,field))?.Value;
        long? SystemOwner(long system)=>V(SqlWriteEntity.System,system,"contract_id") as long?;
        long? PositionOwner(long id)=>V(SqlWriteEntity.Position,id,"system_id") is long system?SystemOwner(system):null;
        var changes=own.Changes.Where(c=>!c.Before.Equals(c.After)).ToArray();
        if(changes.Length==0 || !changes.Select(c=>c.Target).SequenceEqual(notification.Targets))return null;
        if(restCopySale is {} addressed)
        {
            // A scoped writer does not certify every unrelated position.
            // Retain only after the actual complete own feed above, the exact
            // addressed receipt and native pair/guard packet in this Snapshot,
            // PLUS the existing full non-position/selected-position terminal
            // reader below. A missing or peer notification falls back to full read.
            if(leafStage || !original.EstimateCells || estimateRootQuantity is not null ||
                fullCellSelection is not null || addressedRestTerminal is null ||
                addressed.Field is not ("price" or "purchase_price") ||
                !addressed.CanApply(original,expected,Intent.Changes,inverse) ||
                !addressedRestTerminal() || !terminalCurrent(expected,new HashSet<long>{addressed.Root,addressed.Copy}))return null;
            return RetainedGraph();
        }
        if(estimateRootQuantity is long quantityRoot)
        {
            // The existing full-KP root quantity writer guards manual-area
            // membership, and has no stage/allocation/act DML. Its exact full
            // postjournal graph (also for own inverse) already proves that.
            // Retain every other native member, but reread this physical row.
            if(!SupportsEstimateRootQuantity(original,quantityRoot) ||
                !extraDependencies.SequenceEqual(new SqlWriteExpectation[]
                {
                    new(new(SqlWriteEntity.Position,quantityRoot,"area_summary"),SqlWriteValue.From(false)),
                    new(new(SqlWriteEntity.Contract,owner.ContractId,"locked"),SqlWriteValue.From(false))
                }) ||
                own.Changes.Count!=2 ||
                !own.Changes.Select(c=>c.Target).ToHashSet().SetEquals(new SqlWriteTarget[]
                {
                    new(SqlWriteEntity.Position,quantityRoot,"qty"),
                    new(SqlWriteEntity.Position,quantityRoot,"formulas")
                }) ||
                !terminalCurrent(expected,new HashSet<long>{quantityRoot})) return null;
            return RetainedGraph();
        }
        // A full-cell command is classified by the actual typed factory, not
        // by guessing the editor from whichever receipt field happened to move.
        if(fullCellSelection is not { } selection || selection.Field is not ("price" or "purchase_price" or "work_price") ||
            selection.Positions.Length is <1 or >SqlLinkedFinancialGraph.MaxLinkedTerminalPositions) return null;
        var field=selection.Field;
        var selected=selection.Positions.ToHashSet();
        if(leafStage)
        {
            // The same native owner reader has just checked the parent and
            // stage-source/system membership in this Snapshot. Admit only the
            // actual inherited physical root's own scalar + raw formula map;
            // other stage/child/legal/act shapes use the complete fallback.
            if(selection.Positions is not [var id] || id<=0 || field is not ("price" or "work_price") ||
                PositionOwner(id)!=owner.ContractId ||
                V(SqlWriteEntity.Position,id,"system_id") is not long sy || sy<=0 ||
                V(SqlWriteEntity.System,sy,"stage_sys_src") is not long sourceSystem || sourceSystem<=0 || sourceSystem==sy ||
                V(SqlWriteEntity.Position,id,"stage_src") is not long source || source<=0 || source==id ||
                !graph.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"parent_id"),out var parent) || parent.Value is not null ||
                !Equals(V(SqlWriteEntity.Position,id,"out_of_kp"),false) ||
                graph.Cells.Any(p=>p.Key is {Entity:SqlWriteEntity.Position,Field:"parent_id"} && p.Value.MatchesNative(id)) ||
                own.Changes.Count!=2 || !own.Changes.Select(c=>c.Target).ToHashSet().SetEquals(new SqlWriteTarget[]
                {
                    new(SqlWriteEntity.Position,id,field),new(SqlWriteEntity.Position,id,"formulas")
                }) ||
                !changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field)))return null;
        }
        else if(selected.Count!=selection.Positions.Length || selected.Any(id=>id<=0 || PositionOwner(id)!=owner.ContractId ||
            V(SqlWriteEntity.Position,id,"stage_src") is not null || !Equals(V(SqlWriteEntity.Position,id,"out_of_kp"),false) ||
            (V(SqlWriteEntity.Position,id,"parent_id") is long parent && (field!="purchase_price" || PositionOwner(parent)!=owner.ContractId)) ||
            !graph.Cells.ContainsKey(new(SqlWriteEntity.Position,id,field)) ||
            !graph.Cells.ContainsKey(new(SqlWriteEntity.Position,id,"formulas")))) return null;
        var positions=new HashSet<long>();
        bool Stage(long id)=>id!=owner.ContractId && Equals(V(SqlWriteEntity.Contract,id,"stage_of"),owner.ContractId);
        bool StageCopy(long id)=>V(SqlWriteEntity.Position,id,"stage_src") is long root && selected.Contains(root) &&
            PositionOwner(id) is long stage && Stage(stage);
        bool UnsignedAct(long id,long contract)=>Equals(V(SqlWriteEntity.Act,id,"signed"),false) &&
            Equals(V(SqlWriteEntity.Act,id,"contract_id"),contract);
        foreach(var change in changes)
        {
            var target=change.Target;
            switch(target.Entity)
            {
                case SqlWriteEntity.Position when selected.Contains(target.Id) && (target.Field==field || target.Field=="formulas"):
                case SqlWriteEntity.Position when field=="price" && target.Field=="price" && StageCopy(target.Id):
                    positions.Add(target.Id);break;
                case SqlWriteEntity.ActLine when field is "price" or "work_price" && target.Field==field &&
                    V(SqlWriteEntity.ActLine,target.Id,"act_id") is long act &&
                    V(SqlWriteEntity.ActLine,target.Id,"position_id") is long position &&
                    PositionOwner(position) is long actOwner && UnsignedAct(act,actOwner) &&
                    (selected.Contains(position) || field=="price" && StageCopy(position)):
                    break;
                case SqlWriteEntity.Act when field=="work_price" && target.Field=="smr_amount" && UnsignedAct(target.Id,owner.ContractId):
                    break;
                case SqlWriteEntity.Contract when field=="price" && Stage(target.Id) && target.Field is "smr_amount" or "transport_amount" or "pnr_amount":
                    break;
                case SqlWriteEntity.System when field=="price" && target.Field=="smr_amount" && SystemOwner(target.Id) is long ownerId && Stage(ownerId):
                    break;
                default:return null;
            }
        }
        if(positions.Count is <1 or >SqlLinkedFinancialGraph.MaxLinkedTerminalPositions || !terminalCurrent(expected,positions))return null;
        return RetainedGraph();

        // Companion capabilities are not graph cells. A company snapshot may
        // contain a separate addressed purchase proof, and the linked client
        // projection has independent VAT/discount/order witnesses. Never
        // attach either old capability to a different graph reference.
        SqlFinancialGraphOriginal RetainedGraph()=>displayed with {Graph=expected,
            IndependentCompanyQuantities=null,AddressedPurchases=null,ClientStageMoney=null};
    }

    // This predicate is used only after the actual terminal reader has
    // matched the complete OwnersSql contract rows in the current Snapshot.
    // The existing independent-company quantity SQL excludes ANY direct
    // stage_of=@owner, so a present native stage proves an EMPTY result.
    // It does not admit a linked quantity or replace any other native role.
    internal static bool VerifiedDirectStageExcludesCompanyQuantities(SqlFinancialGraphOriginal retained,SqlSectionIdentity current) =>
        IsIndependentCompanyQuantityOwner(current) && retained.Identity==current &&
        retained.Graph.OwnerId==current.ContractId && retained.Graph.HasOtherContract &&
        retained.Graph.Cells.Any(p=>p.Key is {Entity:SqlWriteEntity.Contract,Field:"stage_of"} &&
            p.Key.Id!=current.ContractId && p.Value.MatchesNative(current.ContractId));

    internal SqlFinancialGraphOriginal? ReadOwnLinkedRootPublication(SqlConnection conn,SqlTransaction tx,string nonce,
        SqlFinancialGraphOriginal displayed,SqlSectionIdentity current,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        SqlWriteReceipt own,Guid session,CancellationToken token,LinkedStageClientMoney.ParentOrderRead? fullParentOrders=null)
    {
        LinkedStageClientMoney.TerminalRead? terminal=null;
        var retained=AdvanceOwnLinkedRootPublication(nonce,displayed,current,floor,page,own,session,
            (graph,ids)=>(terminal=LinkedStageClientMoney.TerminalRead.Capture(conn,tx,graph,ids,token)) is not null,
            addressedRestTerminal:restCopySale is {} addressed ? ()=>addressed.Advance(expected).MatchesReadSnapshot(conn,tx,token):null);
        if(retained is null)return null;
        if(restCopySale is not null)StartupTrace.Mark("estimate_scoped_addressed_rest_copy_terminal_graph_retained");
        // The freshly verified direct linked stage already proves the exact
        // exclusion in the independent-company quantity reader. Keep its
        // empty (not missing) result; every other owner keeps the old reader.
        bool noCompanyQuantities=VerifiedDirectStageExcludesCompanyQuantities(retained,current);
        retained=retained with {IndependentCompanyQuantities=noCompanyQuantities?FrozenSet<long>.Empty:
            ReadIndependentCompanyQuantities(conn,tx,current,token:token)};
        if(noCompanyQuantities)StartupTrace.Mark("estimate_scoped_full_linked_company_quantity_absence_reused");
        // Fresh addressed purchase and client-money witnesses remain separate.
        retained=retained with {AddressedPurchases=AddressedPurchase.CaptureAll(conn,tx,retained,token)};
        var clientMoney=LinkedStageClientMoney.TryReadOwnTerminal(conn,tx,retained,this,own,session,token,fullParentOrders,terminal);
        if(current.StageOf is not null && clientMoney is null)return null;
        return retained with {ClientStageMoney=clientMoney};
    }
}
