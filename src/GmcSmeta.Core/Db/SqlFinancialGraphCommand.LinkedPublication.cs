using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // Full (non-addressed) single-root linked sale already verifies its
    // entire native graph AFTER the journal. Only its exact own event can
    // retain that terminal graph; no new writer or linked authority.
    internal SqlFinancialGraphOriginal? AdvanceOwnLinkedSalePublication(string nonce,SqlFinancialGraphOriginal displayed,
        SqlSectionIdentity current,SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteReceipt own,Guid session,
        Func<SqlLinkedFinancialGraph.Snapshot,IReadOnlySet<long>,bool> terminalCurrent)
    {
        var owner=displayed.Identity;
        if(!displayed.EstimateCells || !original.EstimateCells || displayed.Identity!=original.Identity || current!=owner ||
            owner is not {Schema32Fixture:true,Kind:"kp",StageOf:null,Locked:false,CompanyId:null,AgreementId:null,BaseContractId:null} ||
            nonce!=FixtureNonce || displayed.FixtureNonce!=nonce || displayed.SummaryLink is not null || original.SummaryLink is not null ||
            displayed.IndependentCompanyQuantities is not null || displayed.AddressedPurchases is not null ||
            historical is not null || addressedPurchase is not null || addressedLinkedSale is not null ||
            addressedFinancialRoot is not null || linkedSale is not null || group is not null || externalGuard is not null ||
            extraDependencies.Length!=0 || estimateRootQuantity is not null || materialMarkup is not null || PriceDiscountSmrMode is not null ||
            !displayed.Graph.HasOtherContract || displayed.Graph.OwnerId!=owner.ContractId ||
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
        var roots=changes.Where(c=>c.Target is {Entity:SqlWriteEntity.Position,Field:"price"} && PositionOwner(c.Target.Id)==owner.ContractId).ToArray();
        if(roots is not [var root] || V(SqlWriteEntity.Position,root.Target.Id,"parent_id") is not null ||
            V(SqlWriteEntity.Position,root.Target.Id,"stage_src") is not null ||
            !Equals(V(SqlWriteEntity.Position,root.Target.Id,"out_of_kp"),false))return null;
        long rootId=root.Target.Id;
        var positions=new HashSet<long>();
        bool Stage(long id)=>id!=owner.ContractId && Equals(V(SqlWriteEntity.Contract,id,"stage_of"),owner.ContractId);
        foreach(var change in changes)
        {
            var target=change.Target;
            switch(target.Entity)
            {
                case SqlWriteEntity.Position when target.Id==rootId && target.Field is "price" or "formulas":
                case SqlWriteEntity.Position when target.Field=="price" && Equals(V(SqlWriteEntity.Position,target.Id,"stage_src"),rootId) &&
                    PositionOwner(target.Id) is long stage && Stage(stage):
                    positions.Add(target.Id);break;
                case SqlWriteEntity.ActLine when target.Field=="price" && V(SqlWriteEntity.ActLine,target.Id,"act_id") is long act &&
                    Equals(V(SqlWriteEntity.Act,act,"signed"),false):
                    break;
                case SqlWriteEntity.Contract when Stage(target.Id) && target.Field is "smr_amount" or "transport_amount" or "pnr_amount":
                    break;
                case SqlWriteEntity.System when target.Field=="smr_amount" && SystemOwner(target.Id) is long ownerId && Stage(ownerId):
                    break;
                default:return null;
            }
        }
        if(positions.Count is <1 or >64 || !terminalCurrent(expected,positions))return null;
        return displayed with {Graph=expected};
    }

    internal SqlFinancialGraphOriginal? ReadOwnLinkedSalePublication(SqlConnection conn,SqlTransaction tx,string nonce,
        SqlFinancialGraphOriginal displayed,SqlSectionIdentity current,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        SqlWriteReceipt own,Guid session,CancellationToken token) =>
        AdvanceOwnLinkedSalePublication(nonce,displayed,current,floor,page,own,session,
            (graph,ids)=>
                SqlLinkedFinancialGraph.LinkedTerminalCurrent(conn,tx,graph,ids,token));
}
