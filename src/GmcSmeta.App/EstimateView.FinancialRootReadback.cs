using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A native full refresh can retain own Undo while a different physical
    // root was also edited. This is acknowledgement only: the caller must
    // publish the COMPLETE authoritative Snapshot, never a partial overlay.
    private static IReadOnlySet<Guid>? ConfirmFinancialRootFullRead(SqlConnection conn,SqlTransaction tx,string nonce,
        ScopedFinancialBasis current,SqlWriteFeedCursor floor,SqlWriteFeedPage page,
        IReadOnlyList<(SqlFinancialGraphCommand Command,SqlWriteReceipt Receipt)> writes,
        Guid session,CancellationToken token,SqlFinancialGraphOriginal? forwardBasis=null)
    {
        if(writes.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || session==Guid.Empty ||
            current.Original.FixtureNonce!=nonce || current.Cursor.IsPartial ||
            !current.Cursor.IsCompletedContinuationOf(floor) ||
            page.Cursor.Version!=current.Cursor.Version || !page.Cursor.IsCompletedContinuationOf(current.Cursor) ||
            !page.HasValidContinuationFrom(floor) || page.MoreInWindow || page.HasSilentJournalEntries ||
            current.Cursor.ProtocolEpoch!=current.Original.Identity.ProtocolEpoch ||
            forwardBasis is not null && (forwardBasis.Identity!=current.Original.Identity ||
                forwardBasis.FixtureNonce!=nonce || !ReferenceEquals(writes[0].Command.Original.Graph,forwardBasis.Graph)))return null;
        var values=new Dictionary<long,SqlWriteAppliedChange>();
        var operations=new HashSet<Guid>();
        var graph=forwardBasis?.Graph;
        foreach(var (command,receipt) in writes)
        {
            token.ThrowIfCancellationRequested();
            if(command.Original.Identity!=current.Original.Identity || command.FixtureNonce!=nonce ||
                command.Intent.ProtocolEpoch!=floor.ProtocolEpoch || !command.IsAddressedFinancialRoot ||
                graph is not null && !ReferenceEquals(command.Original.Graph,graph) ||
                command.OwnFinancialRootValue(receipt,session) is not {} value ||
                !values.TryAdd(value.Target.Id,value) || !operations.Add(receipt.OperationId))return null;
            graph=command.ExpectedGraph;
        }

        // Prefer the existing strict proof. A guarded complete mixed window
        // is allowed only for acknowledgement on the FULL native read. Check
        // actual own receipt order, fingerprints, targets and disjointness.
        var qtyMaps=values.Values.Where(v=>v.Target.Field=="qty")
            .Select(v=>new SqlWriteTarget(SqlWriteEntity.Position,v.Target.Id,"formulas")).ToHashSet();
        if(!page.ProvesCellWrites(floor,writes.Select(w=>w.Receipt).ToArray(),exactFifo:true,ownedQtyMaps:qtyMaps))
        {
            if(page.Notifications.Count<=writes.Count)return null;
            int own=0;long previous=floor.Version;
            var seen=new HashSet<Guid>();
            foreach(var change in page.Notifications)
            {
                token.ThrowIfCancellationRequested();
                if(!page.ContainsNotificationAfter(floor,change) || change.CommitVersion<=previous ||
                    !seen.Add(change.OperationId))return null;
                previous=change.CommitVersion;
                if(change.ClientSessionId==session)
                {
                    if(own>=writes.Count)return null;
                    var receipt=writes[own++].Receipt;
                    if(change.OperationId!=receipt.OperationId || change.RequestFingerprint!=receipt.RequestFingerprint ||
                        !receipt.Changes.Where(c=>!c.Before.Equals(c.After)).Select(c=>c.Target).SequenceEqual(change.Targets))return null;
                }
                else if(operations.Contains(change.OperationId) || change.ClientSessionId==Guid.Empty || change.Targets.Count==0 ||
                    change.Targets.Any(t=>t.Entity!=SqlWriteEntity.Position || values.ContainsKey(t.Id) ||
                        t.Field is not ("price" or "purchase_price" or "qty" or "work_price" or "note")))
                    return null;
            }
            if(own!=writes.Count)return null;
        }

        try
        {
            // The full read's optional root candidate capture carried exact
            // native operands in this same Snapshot. Reuse those operands
            // when complete; otherwise read just the affected roots together.
            var operands=current.FinancialRoots?.Operands;
            if(operands is null || values.Keys.Any(id=>!operands.ContainsKey(id)))
                operands=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,current.Original.Identity.ContractId,values.Keys.ToArray(),
                    snapshotRead:true,token:token,includeQuantity:true).ToDictionary(o=>o.PositionId);
            foreach(var (command,receipt) in writes)
            {
                token.ThrowIfCancellationRequested();
                if(command.OwnFinancialRootValue(receipt,session) is not {} delta ||
                    !operands.TryGetValue(delta.Target.Id,out var operand) ||
                    !command.MatchesAddressedFinancialRootReceipt(conn,tx,current.Original,operand,receipt,session,token))return null;
            }
            return operations;
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;}
    }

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
                delta.Target.Field is not ("price" or "purchase_price" or "qty") || !values.TryAdd(delta.Target.Id,delta))return null;
        }
        try
        {
            // Complete native plan/fact operands for ALL changed roots, never
            // merely the visible plan text. The core verifier shares one
            // current root range/terms proof with the entire ordered receipt window.
            // The shared core proof owns the complete typed window, including
            // the guarded qty raw-formula target (not the older scalar mask).
            var operands=SqlMaterialMarkupOriginal.ReadCurrent(conn,tx,contract,values.Keys.ToArray(),
                snapshotRead:true,token:token,includeQuantity:true).ToDictionary(o=>o.PositionId);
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
                    operand.Quantity is not {} nativeQuantity || !nativeQuantity.Equals(native.Quantity) ||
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

            // Sale prices and quantity affect client sums and system headers. Use the
            // existing canonical sparse row/totals reader once for the WHOLE
            // affected set; do not calculate percentages or rounding here.
            var nativeRows=new Dictionary<long,(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Sale)>(verified.Values.Count);
            var projected=EstimateReader.ReadSparseSqlAsync(conn,contract,document,verified.Values.Keys.ToArray(),token,tx,null,
                identityReady:(row,sale)=>nativeRows.Add(row.Id,(row,sale))).GetAwaiter().GetResult();
            if(projected is null || !EstimateReader.SameFinancialReuseTerms(document,projected) ||
                nativeRows.Count!=verified.Values.Count) return null;
            // The native row reader also decoded the exact quantity and raw
            // formula map. Advance the complete identity original only after
            // all changed roots agree with their typed receipt and the same
            // material operand batch; no inferred JSON or per-row clone.
            var formulaMaps=verified.Writes.SelectMany(w=>w.Receipt.Changes)
                .Where(c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Field=="formulas")
                .ToDictionary(c=>c.Target.Id);
            var quantities=new List<(SqlEstimateIdentityOriginal.Row Native,SqlWriteAppliedChange Quantity,SqlWriteAppliedChange Formulas)>();
            foreach(var value in verified.Values.Values)
            {
                token.ThrowIfCancellationRequested();
                if(!nativeRows.TryGetValue(value.Target.Id,out var native) ||
                    !identity.Rows.TryGetValue(native.Row.Id,out var old) ||
                    !verified.Operands.TryGetValue(native.Row.Id,out var operand) ||
                    operand.Quantity is not {} nativeQuantity || !nativeQuantity.Equals(native.Row.Quantity) ||
                    !native.Sale.Equals(operand.Sale.Price) ||
                    !operand.Plan.Formulas.Equals(native.Row.Formulas))return null;
                if(value.Target.Field=="qty")
                {
                    if(!formulaMaps.TryGetValue(native.Row.Id,out var rawMap))return null;
                    quantities.Add((native.Row,value,rawMap));
                }
                else if(old!=native.Row ||
                    (value.Target.Field=="price"
                        ? identity.AfterOwnCompanySale(nonce,identity.Owner,native.Row,value,native.Sale)
                        : identity.AfterOwnCompanyPurchase(nonce,identity.Owner,native.Row,value,operand.Plan.Price)) is null)
                    return null;
            }
            var advancedIdentity=quantities.Count==0?identity:identity.AfterOwnFinancialRootQuantities(nonce,identity.Owner,quantities);
            if(advancedIdentity is null)return null;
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
                var field=value.Target.Field switch {
                    "price"=>SqlPositionNumericField.SalePrice,"qty"=>SqlPositionNumericField.Quantity,_=>SqlPositionNumericField.PurchasePrice};
                var priorToken=SqlWriteValue.From(null);var nextToken=priorToken;
                if(field==SqlPositionNumericField.Quantity)
                {
                    if(!formulaMaps.TryGetValue(id,out var rawMap))return null;
                    priorToken=SqlFormulaKeyEvidence.Read(rawMap.Before,"qty");
                    nextToken=SqlFormulaKeyEvidence.Read(rawMap.After,"qty");
                    if(nextToken.Value is not null)return null;
                }
                if(cell.ContractId!=contract || cell.PositionId!=id || cell.Identity.ProtocolEpoch!=cursor.ProtocolEpoch ||
                    cell.Field!=field || !cell.FormulaEvidence.Equals(priorToken) || !cell.Value.Equals(value.Before))return null;
                (numbers??=new(sparse.Cells.Numbers))[(id,value.Target.Field)]=new(cell.Identity,cell.Field,value.After,nextToken);
            }
            return (new(projected,metadata,advancedIdentity,verified.Financial,verified.Operations),
                numbers is null?sparse.Cells:sparse.Cells with {Numbers=numbers});
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or FormatException or OverflowException)
        {return null;}
    }

}
