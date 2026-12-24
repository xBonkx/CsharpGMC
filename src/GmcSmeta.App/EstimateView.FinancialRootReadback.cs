using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One exact native result from the common confirmed FIFO. Its graph can
    // advance the parent and the mounted cost table only at this checkpoint.
    private sealed record OwnFinancialRootRead(ScopedFinancialBasis Financial,
        IReadOnlyDictionary<long,SqlMaterialMarkupOriginal> Operands,
        IReadOnlyDictionary<long,SqlWriteAppliedChange> Values,IReadOnlySet<Guid> Operations,
        (SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)[] Writes);

    private static OwnFinancialRootRead? ReadOwnFinancialRootReadback(SqlConnection conn,SqlTransaction tx,string nonce,int contract,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CellReadback sparse,
        ScopedFinancialBasis? prior,Guid session,CancellationToken token)
    {
        if(prior is null || !ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) ||
            !cursor.IsCompletedContinuationOf(floor) ||
            sparse is not {FinancialRootOriginal:{} first,Journal:null,Expense:null,HeaderOriginal:null,MixedTotals:null,LinkedPriceSeries:null} ||
            sparse.Writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands || sparse.Writes.Any(w=>w.Adapter is not SqlFinancialGraphCommand) ||
            prior.Original is not {EstimateCells:true,SummaryLink:null} displayed ||
            displayed.Identity!=first.Identity || displayed.FixtureNonce!=nonce || first.FixtureNonce!=nonce ||
            displayed.Identity.ContractId!=contract || sparse.Document.ContractId!=contract || sparse.Document.Locked ||
            sparse.Document.MoneyFromStages || sparse.Document.SmrMode is not ("sum" or "pos" or "percent")) return null;
        var writes=sparse.Writes.Select(w=>((SqlFinancialGraphCommand)w.Adapter,w.Receipt)).ToArray();
        if(!ReferenceEquals(writes[0].Item1.Original.Graph,first.Graph))return null;
        var values=new Dictionary<long,SqlWriteAppliedChange>(writes.Length);
        foreach(var (command,receipt) in writes)
        {
            token.ThrowIfCancellationRequested();
            if(command.OwnFinancialRootValue(receipt,session) is not {} delta ||
                delta.Target.Field is not ("price" or "purchase_price") || !values.TryAdd(delta.Target.Id,delta))return null;
        }
        try
        {
            // Complete native plan/fact operands for ALL changed roots, never
            // merely the visible plan text. The core verifier shares one
            // current root range/terms proof with the entire ordered receipt window.
            if(!page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true))return null;
            var operands=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,contract,values.Keys.ToArray(),snapshotRead:true,token:token)
                .ToDictionary(o=>o.PositionId);
            var financial=SqlFinancialGraphCommand.ReadOwnFinancialRootSeries(conn,tx,displayed,writes,operands,
                session,floor,page,cursor,token);
            if(financial is null)return null;
            return new(new(cursor,financial),operands,values,writes.Select(w=>w.Receipt.OperationId).ToHashSet(),writes);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;} // stale evidence: mandatory authoritative full fallback; no write replay
    }

    private static (CompanyScalarSparse Sparse,ScopedCells Cells)? TryProjectOwnFinancialRootRead(
        SqlConnection conn,SqlTransaction tx,string nonce,int contract,SqlWriteFeedCursor floor,SqlWriteFeedCursor cursor,
        CellReadback sparse,SqlEstimateIdentityOriginal? identity,ScopedFinancialBasis prior,
        OwnFinancialRootRead verified,CancellationToken token)
    {
        if(identity is not {EstimateCells:true} || identity.Nonce!=nonce || identity.Owner!=prior.Original.Identity ||
            identity.Owner!=verified.Financial.Original.Identity || verified.Operands.Count!=verified.Values.Count) return null;
        try
        {
            if(!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token) ||
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,token,renameAndOrder:true)!=identity.Owner) return null;
            var metadata=Workspace.ReadDocumentMetadata(conn,contract,token,tx);
            var document=sparse.Document;
            if(metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:>0,BaseContractId:null} ||
                !SqlEstimateIdentityOriginal.MatchesDisplayOwner(document,metadata,identity.Owner,floor) ||
                metadata.Title!=document.Title || metadata.KindTitle!=document.KindTitle || metadata.KpPhase!=document.KpPhase) return null;

            // Both native price kinds retain the exact identity, quantities and
            // raw formula map; only a sale price changes client totals.
            bool MatchesRow(EstimateRow row,SqlEstimateIdentityOriginal.Row native)
            {
                if(identity.HasChildren(native.Id) || native.Manual.Value is not null || SqlEstimateIdentityOriginal.Summary(native) ||
                    !verified.Operands.TryGetValue(native.Id,out var operand) ||
                    operand.Sale.Identity.SystemId!=native.System || operand.Sale.Identity.PositionId!=native.Id ||
                    !operand.Sale.Identity.Name.Equals(native.Name) || !operand.Sale.Identity.Unit.Equals(native.Unit) ||
                    !operand.Sale.Identity.CatalogId.Equals(native.Catalog) || !operand.Sale.Formulas.Equals(native.Formulas) ||
                    row.Name!=(native.Name.Value as string??"") || row.Unit!=(native.Unit.Value as string??"") ||
                    row.Formulas!=(native.Formulas.Value as string??"") ||
                    row.Qty!=(native.Quantity.Value is double quantity?Money.FromDouble(quantity):0m) ||
                    row.Price!=(operand.Sale.Price.Value is double sale?Money.FromDouble(sale):0m))return false;
                return true;
            }

            // Purchase-only is the same existing no-client-sum projection as
            // addressed linked purchase. No totals or whole graph SQL here.
            if(verified.Values.Values.All(v=>v.Target.Field=="purchase_price"))
                return ProjectOwnPurchaseReadback(sparse,identity,prior,metadata,cursor,verified.Financial.Original,
                    verified.Values,verified.Operations,null,MatchesRow,token);

            // Sale prices do affect client sums and system headers. Use the
            // existing canonical sparse row/totals reader once for the WHOLE
            // affected set; do not calculate percentages or rounding here.
            var nativeRows=new Dictionary<long,(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Sale)>(verified.Values.Count);
            var projected=EstimateReader.ReadSparseSqlAsync(conn,contract,document,verified.Values.Keys.ToArray(),token,tx,null,
                identityReady:(row,sale)=>nativeRows.Add(row.Id,(row,sale))).GetAwaiter().GetResult();
            if(projected is null || !EstimateReader.SameFinancialReuseTerms(document,projected) ||
                nativeRows.Count!=verified.Values.Count) return null;
            foreach(var value in verified.Values.Values)
            {
                token.ThrowIfCancellationRequested();
                if(!nativeRows.TryGetValue(value.Target.Id,out var native) ||
                    !identity.Rows.TryGetValue(native.Row.Id,out var old) || old!=native.Row ||
                    !verified.Operands.TryGetValue(native.Row.Id,out var operand) ||
                    !native.Sale.Equals(operand.Sale.Price) ||
                    (value.Target.Field=="price"
                        ? identity.AfterOwnCompanySale(nonce,identity.Owner,native.Row,value,native.Sale)
                        : identity.AfterOwnCompanyPurchase(nonce,identity.Owner,native.Row,value,operand.Plan.Price)) is null)
                    return null;
            }
            // The projected rows are still based on the exact retained layout.
            // Compare the visible postimage to the same native price operands.
            var count=0;
            foreach(var row in projected.PositionsInOrder)
            {
                token.ThrowIfCancellationRequested();
                if(!verified.Values.ContainsKey(row.Id))continue;
                var native=nativeRows[row.Id].Row;
                var operand=verified.Operands[row.Id];
                if(row.IsSub || row.OutOfKp || row.IsAreaSummary || row.ParentPositionId is not null ||
                    row.SystemId!=native.System || !MatchesRow(row,native) ||
                    row.PurchasePrice!=(operand.Plan.Price.Value is double plan?Money.FromDouble(plan):(decimal?)null))
                    return null;
                count++;
            }
            if(count!=verified.Values.Count)return null;
            // Do not retain any stale numeric original if another admitted
            // editing route also reads this native column.
            Dictionary<(long Id,string Field),SqlScopedNumericCell>? numbers=null;
            foreach(var (id,value) in verified.Values)
            {
                if(!sparse.Cells.Numbers.TryGetValue((id,value.Target.Field),out var cell))continue;
                if(cell.ContractId!=contract || cell.PositionId!=id || cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch ||
                    cell.Field!=(value.Target.Field=="price"?SqlPositionNumericField.SalePrice:SqlPositionNumericField.PurchasePrice) ||
                    cell.FormulaEvidence.Value is not null || !cell.Value.Equals(value.Before))return null;
                (numbers??=new(sparse.Cells.Numbers))[(id,value.Target.Field)]=new(cell.Identity,cell.Field,value.After,cell.FormulaEvidence);
            }
            return (new(projected,metadata,identity,verified.Financial,verified.Operations),
                numbers is null?sparse.Cells:sparse.Cells with {Numbers=numbers});
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;}
    }

}
