using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Called only for this lane. Freeze actual submission order, not dictionary order;
    // a refused, unresolved or displaced ticket can neither replace its read nor prove it.
    private bool ExactAddressedPurchasePrefix(ScopedCellBurst burst)
    {
        if (!burst.AddressedPurchaseLane || burst.CostTabOwner is not null || burst.Arrival is not null ||
            !burst.Preparation.IsCompletedSuccessfully || burst.CompanyRows is not {} ids || burst.Pending.Count!=0 ||
            ids.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || ids.Count!=burst.Accepted.Count ||
            ids.Count!=_scopedCellReadbacks.Count || burst.Next!=ids.Count || _scopedCellReadbackEpoch!=burst.Cursor.ProtocolEpoch ||
            !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            _scopedEstimateFinancial is not {} basis || !ReferenceEquals(basis.Cursor,burst.Cursor) ||
            basis.Original.FixtureNonce!=burst.Nonce || basis.Original.Identity.ContractId!=_contractId ||
            basis.Original.Identity.ObjectId!=_objectId) return false;
        var seen=new HashSet<long>();
        return burst.Accepted.All(a=>a.Field=="purchase_price" && ids.Contains(a.Id) && seen.Add(a.Id) &&
            a.Command.Adapter is SqlFinancialGraphCommand graph && a.ConfirmedReceipt is {} own &&
            OwnCellReceipt(burst,a) && graph.OwnAddressedPurchase(basis.Original,own,_scopedSession)?.Target.Id==a.Id);
    }

    // BeginningEdit still needs the mounted row's exact native candidate (AddressedPurchaseEditorReady).
    // Only the lease of *our pending read*, before publication, can be consumed by that editor.
    private bool CanBeginAddressedPurchaseReadback(ScopedCellBurst burst,long id) =>
        burst.AddressedPurchaseLane && burst.CompanyRows is {} ids && !ids.Contains(id) &&
        _inputReadback is {Mode:"estimate"} lease && ReferenceEquals(lease.Burst,burst) &&
        lease.Count==ids.Count && InputVisitCurrent(lease) && _scopedEstimateFinancial?.Original.AddressedPurchases?.ContainsKey(id)==true &&
        CanContinueInputReadback(lease.Request,lease.Read,burst);

    // A canceled own read still owns its frozen FIFO. Only another exact disjoint native
    // purchase reserved on that basis may extend it; never loosen the generic input gate.
    private bool CanFollowAddressedPurchaseReadback(ScopedCellBurst burst,SqlWritePreparedCommand next) =>
        burst is {AddressedPurchaseLane:true,CostTabOwner:null,Arrival:null,CompanyRows:{} ids,SupersededOwnRead:{} lease} &&
        InputVisitCurrent(lease) && lease.Count>0 && burst.Accepted.Count>=lease.Count &&
        _scopedEstimateFinancial is {} basis && ReferenceEquals(basis.Cursor,burst.Cursor) &&
        next.Adapter is SqlFinancialGraphCommand graph && graph.AddressedPurchaseTarget(basis.Original) is long id &&
        ids.Contains(id) && burst.Accepted.All(a=>a.Id!=id && a.Field=="purchase_price" &&
            a.Command.FixtureNonce==burst.Nonce && ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
            a.Command.Adapter is SqlFinancialGraphCommand prior && prior.AddressedPurchaseTarget(basis.Original)==a.Id &&
            !a.Command.DomainScope.ConflictsWith(next.DomainScope)) &&
        burst.Accepted.Take(lease.Count).All(a=>a.ConfirmedReceipt is {} own && OwnCellReceipt(burst,a) &&
            ((SqlFinancialGraphCommand)a.Command.Adapter).OwnAddressedPurchase(basis.Original,own,_scopedSession)?.Target.Id==a.Id);

    private static (CompanyScalarSparse Sparse,ScopedCells Cells)? TryReadOwnAddressedPurchaseSparse(
        SqlConnection conn,SqlTransaction tx,string nonce,int contract,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        SqlWriteFeedCursor cursor,CellReadback sparse,SqlEstimateIdentityOriginal? identity,ScopedFinancialBasis? prior,
        Guid session,CancellationToken token)
    {
        if (sparse.Writes is not [(SqlFinancialGraphCommand {IsAddressedPurchase:true},_),..] ||
            prior is null || !ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) ||
            !cursor.IsCompletedContinuationOf(floor) || prior.Original.FixtureNonce!=nonce ||
            prior.Original.Identity.ContractId!=contract || identity is not {EstimateCells:true} ||
            identity.Nonce!=nonce || identity.Owner!=prior.Original.Identity ||
            sparse is not {Journal:null,Expense:null,HeaderOriginal:null,MixedTotals:null,Structure:null} ||
            sparse.Document.ContractId!=contract || sparse.Document.Locked || sparse.Document.Form!=identity.Owner.Form) return null;
        try
        {
            if (SqlFinancialGraphCommand.ReadOwnAddressedPurchaseSeries(conn,tx,prior.Original,floor,page,sparse.Writes,session,token) is not {} verified ||
                !SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token) ||
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,token,renameAndOrder:true)!=identity.Owner) return null;
            var metadata=Workspace.ReadDocumentMetadata(conn,contract,token,tx);
            var document=sparse.Document;
            if (metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:>0,BaseContractId:null} ||
                metadata.Id!=contract || metadata.ObjectId!=identity.Owner.ObjectId || metadata.CompanyId!=identity.Owner.CompanyId ||
                metadata.Title!=document.Title || metadata.KindTitle!=document.KindTitle || metadata.KpPhase!=document.KpPhase) return null;
            // Only literal internal purchase changed. Client sums, component topology and
            // stage projection did not: preserve them rather than running their calculations.
            var rows=document.Rows.ToArray();
            var positions=document.PositionsInOrder.ToArray();
            int p=0,applied=0;
            Dictionary<(long Id,string Field),SqlScopedNumericCell>? numbers=null;
            for(int i=0;i<rows.Length;i++)
            {
                var old=rows[i];
                if(old.IsSystem) continue;
                if(p>=positions.Length || !ReferenceEquals(positions[p],old)) return null;
                if(verified.Values.TryGetValue(old.Id,out var value))
                {
                    token.ThrowIfCancellationRequested();
                    if(old.IsSub || old.OutOfKp || old.IsAreaSummary || old.ParentPositionId is not null ||
                        !identity.Rows.TryGetValue(old.Id,out var native) || native is not {Parent:null,StageSource:null,Outside:false} ||
                        native.System!=old.SystemId || native.Purchase.Value is not null ||
                        verified.Original.AddressedPurchases?.TryGetValue(old.Id,out var proof)!=true ||
                        !proof.MatchesDisplay(verified.Original,old.Id,old.SystemId,old.Name,old.Unit) ||
                        old.PurchasePrice!=(value.Before.Value is double prev ? Money.FromDouble(prev) : (decimal?)null) ||
                        value.After.Value is not (null or double)) return null;
                    rows[i]=positions[p]=old with {PurchasePrice=value.After.Value is double next ? Money.FromDouble(next) : null};
                    applied++;
                    if(sparse.Cells.Numbers.TryGetValue((old.Id,"purchase_price"),out var cell))
                    {
                        if(cell.Field!=SqlPositionNumericField.PurchasePrice || cell.ContractId!=contract ||
                            cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch || cell.PositionId!=old.Id ||
                            cell.FormulaEvidence.Value is not null || !cell.Value.Equals(value.Before)) return null;
                        (numbers??=new(sparse.Cells.Numbers))[(old.Id,"purchase_price")]=
                            new(cell.Identity,cell.Field,value.After,cell.FormulaEvidence);
                    }
                }
                p++;
            }
            if(applied!=verified.Values.Count || p!=positions.Length) return null;
            return (new(document with {Rows=rows,PositionsInOrder=positions},metadata,identity,new(cursor,verified.Original),verified.Operations),
                numbers is null ? sparse.Cells : sparse.Cells with { Numbers=numbers });
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;} // stale evidence: use the canonical complete reader, never retry COMMIT
    }
}
