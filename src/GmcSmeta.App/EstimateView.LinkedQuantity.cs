using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static ScopedFinancialBasis? WithLinkedQuantities(SqlConnection conn,SqlTransaction tx,ScopedFinancialBasis? basis,
        SqlEstimateIdentityOriginal? identity,EstimateDocument document,CancellationToken token,SqlFeedSnapshot.OwnedProjectionCheckpoint? checkpoint=null)
    {
        if(basis is null || basis.LinkedQuantities is not null || !document.MoneyFromStages || identity is null)return basis;
        SqlEstimateIdentityCommand.LinkedQuantitySeries? proof=null;
        try
        {
            // The very same owner can contain both shapes. Keep globally proven
            // no-copy roots even if the optional copied cohort is absent/refused.
            proof=SqlEstimateIdentityCommand.LinkedQuantitySeries.Capture(conn,tx,identity,basis.Original,document,basis.Cursor,token,checkpoint);
            if(checkpoint is not null&&ReferenceEquals(checkpoint.Cursor,basis.Cursor)&&
                (proof is null||proof.MayHaveCopiedRoot(token))&&
                SqlEstimateIdentityCommand.LinkedRestCopyWitness.CaptureEligible(conn,tx,basis.Original,checkpoint,document,token) is {} copies)
            {
                var copied=SqlEstimateIdentityCommand.LinkedQuantitySeries.CaptureRestCopies(conn,tx,identity,basis.Original,document,checkpoint,copies,token,openingSubset:true);
                if(copied is not null && (proof is null?copied:copied.WithUncopiedOpening(proof)) is {} combined)
                {
                    proof=combined;
                    StartupTrace.Mark("estimate_scoped_linked_rest_copy_series_native");
                }
            }
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or SqlException or System.IO.InvalidDataException or ArgumentException or OverflowException)
        { } // Optional capture failed: never admit its rows on partial evidence.
        return proof is null ? basis : basis with {LinkedQuantities=proof};
    }

    // A settled sorted/filtered/flat view still binds the same physical root.
    // The particular linked series must also prove this exact native Source.
    private bool LinkedPhysicalRootEditor(EditableEstimateRow row) =>
        PhysicalRootMoneyView && EstimateTablePanel.IsVisible &&
        row is {IsSystem:false,IsGroup:false,IsSub:false,IsVirtual:false,OutOfKp:false,IsAreaSummary:false,Source.ParentPositionId:null} &&
        RowViewIndex.ByPositionId.TryGetValue(row.Id,out var shown) && ReferenceEquals(row,shown);

    private bool LinkedQuantityReady(EditableEstimateRow row,out ScopedFinancialBasis? basis,out SqlEstimateIdentityCommand.LinkedQuantitySeries? series)
    {
        using var timing=GridEditInteraction.MeasureInputPhase(EstimateGrid,"linked_qty_editor_ready");
        basis=_scopedEstimateFinancial;series=basis?.LinkedQuantities;
        return basis is not null && series is not null && _estimate is {} document && _scopedCursor is {} floor &&
            _scopedEstimateIdentity is {} identity && FinancialBasisCurrent(basis,floor) && ReferenceEquals(_scopedIdentityCursor,floor) &&
            identity.Nonce==_scopedReadNonce && _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)==true &&
            LinkedPhysicalRootEditor(row) && ScopedInlineNoteReady &&
            NeedsIdentityQuantity(row.Id) && series.CanReserve(identity,basis.Original,document,floor,row.Source) &&
            CompanyRowAvailable(row.Id,"estimate",false,linkedQty:series) &&
            EstimateEditorPolicy.CellAllowed("qty",false,false,false,false,false,document.Locked,document.SmrMode=="pos",
                document.BasisAllowed,_serverConflict,0);
    }

    private bool TrySubmitLinkedQuantity(EditableEstimateRow row,string input,Func<bool>? editorCurrent,out bool accepted)
    {
        accepted=false;
        var source=row.Source;
        if(!LinkedQuantityReady(row,out var basis,out var series) || _scopedEstimateIdentity is not {} identity)
            return _scopedCellBurst?.LinkedQuantities is not null;
        SqlWriteChange? amount;
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"linked_qty_native_literal"))
            if(!series!.TryLiteral(identity,basis!.Original,_estimate!,basis.Cursor,source,input,out amount))
                return _scopedCellBurst?.LinkedQuantities is not null;
        // Pin the checked native literal before any WPF callback. The queue checks the
        // same row/series/checkpoint again; the writer still prepares its own command.
        var literal=new EstimateEditPreview.LinkedPriceMoney(basis.Original,null,source,input,amount){QuantitySeries=series};
        using(GridEditInteraction.MeasureInputPhase(EstimateGrid,"linked_qty_queue_submit"))
            accepted=editorCurrent?.Invoke()!=false &&
                QueueCompanyRow(row,row.Id,source.Name,input,basis,null,linkedInput:literal,financialEditorCurrent:editorCurrent);
        return true;
    }

    private bool TryTrackLinkedQuantityMoney(ScopedFinancialBasis basis,EstimateEditPreview.LinkedPriceMoney literal)
    {
        using var timing=GridEditInteraction.MeasureInputPhase(EstimateGrid,"linked_qty_track_root_money");
        var row=literal.Row;
        if(_estimate is not {MoneyFromStages:true} document || !RootSaleOwner(document) || _scopedCellBurst is not {CompanyRows:{} roots} burst ||
            literal.QuantitySeries is not {} series || !ReferenceEquals(burst.LinkedQuantities,series) || !ReferenceEquals(_scopedEstimateFinancial,basis) ||
            !roots.Contains(row.Id) || roots.Count!=_cellMoneyEdits.Count+1 || _cellMoneyEdits.Count!=0&&!_rootSaleMode ||
            _scopedEstimateIdentity is not {} identity || !series.CanReserve(identity,basis.Original,document,basis.Cursor,row) ||
            !series.HasDisplayOperands(row,literal.Change))return false;
        try { return StartLinkedRootMoney(burst,new(row.Id,"qty",literal.Input){LinkedPrice=literal}); }
        catch(Exception){AbandonRootSaleMoney();return false;}
    }

    private static CompanyScalarSparse? TryReadLinkedQuantities(SqlConnection conn,SqlTransaction tx,string nonce,int contract,
        SqlWriteFeedCursor floor,SqlWriteFeedPage page,SqlWriteFeedCursor cursor,CellReadback sparse,
        SqlEstimateIdentityOriginal before,ScopedFinancialBasis? prior,Guid session,CancellationToken token,
        SqlFeedSnapshot.OwnedProjectionCheckpoint? checkpoint=null)
    {
        if(prior?.LinkedQuantities is not {} series || !ReferenceEquals(prior.Cursor,floor) || !ReferenceEquals(page.Cursor,cursor) ||
            !cursor.IsCompletedContinuationOf(floor) || before.Nonce!=nonce || before.Owner.ContractId!=contract ||
            sparse.Document.ContractId!=contract || sparse.Document.Locked || !sparse.Document.MoneyFromStages ||
            sparse is not {Journal:null,Expense:null,HeaderOriginal:null,MixedTotals:null,FinancialRootOriginal:null,LinkedPriceSeries:null,Structure:null} ||
            sparse.Writes.Length is <1 or >SqlWriteQueueMode.MaxPendingCommands ||
            sparse.Writes.Any(w=>w.Adapter is not SqlEstimateIdentityCommand {IsLinkedIndependentQuantity:true}) ||
            !page.ProvesCellWrites(floor,sparse.Writes.Select(w=>w.Receipt).ToArray(),exactFifo:true) ||
            prior.Original is not {EstimateCells:true,SummaryLink:null,HistoricalSale:null,ClientStageMoney:null})return null;
        try
        {
            var writes=sparse.Writes.Select(w=>((SqlEstimateIdentityCommand)w.Adapter,w.Receipt)).ToArray();
            SqlEstimateIdentityCommand.LinkedQuantitySeries.RestReadback? copied=null;
            IReadOnlyDictionary<long,SqlWriteAppliedChange> deltas;
            SqlLinkedFinancialGraph.Snapshot terminal;
            if(series.HasRestCopies)
            {
                copied=checkpoint is not null?series.ProjectRestCopyReadback(tx,before,prior.Original,sparse.Document,checkpoint,writes,session):null;
                if(copied is null||copied.Changes.Keys.Any(id=>sparse.Cells.Numbers.ContainsKey((id,"qty"))))return null;
                deltas=copied.Changes;terminal=copied.Graph;
            }
            else
            {
                var nativeDeltas=new Dictionary<long,SqlWriteAppliedChange>();
                terminal=prior.Original.Graph;
                foreach(var (cmd,receipt) in writes)
                {
                    if(!series.CanVerifyReceipt(before,prior.Original,sparse.Document,floor,cmd,receipt,session,writes.Length==1,out var effect) ||
                        effect is null || sparse.Cells.Numbers.ContainsKey((effect.Target.Id,"qty")) || !nativeDeltas.TryAdd(effect.Target.Id,effect))return null;
                    terminal=terminal.ProjectCell(new(effect.Target,effect.Before,effect.After));
                }
                deltas=nativeDeltas;
            }
            if(!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,token) ||
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,contract,token,renameAndOrder:true)!=before.Owner ||
                SqlFinancialGraphOriginal.ReadEstimateCellIdentity(conn,tx,contract,token)!=before.Owner)return null;
            var metadata=Workspace.ReadDocumentMetadata(conn,contract,token,tx);
            if(metadata is not {Kind:"kp",Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,CompanyId:>0,BaseContractId:null} ||
                metadata.Id!=contract || metadata.ObjectId!=before.Owner.ObjectId || metadata.CompanyId!=before.Owner.CompanyId ||
                sparse.Document.Form!=before.Owner.Form || floor.IsPartial || floor.ProtocolEpoch!=before.Owner.ProtocolEpoch ||
                metadata.Title!=sparse.Document.Title || metadata.KindTitle!=sparse.Document.KindTitle || metadata.KpPhase!=sparse.Document.KpPhase)return null;
            var ids=deltas.Keys.ToHashSet();
            // The complete linked native terms (including the fixed stage), plus only the touched position graph columns.
            // The copied terminal token already combines those complete
            // terms with the exact touched root/copy and global range query.
            if(copied is null&&!SqlLinkedFinancialGraph.LinkedTerminalCurrent(conn,tx,terminal,ids,token))return null;
            var rows=new Dictionary<long,(SqlEstimateIdentityOriginal.Row Row,SqlWriteValue Sale)>();
            var doc=EstimateReader.ReadSparseSqlAsync(conn,contract,sparse.Document,ids,token,tx,null,
                identityReady:(r,sale)=>rows.Add(r.Id,(r,sale))).GetAwaiter().GetResult();
            if(doc is null || !doc.MoneyFromStages || rows.Count!=ids.Count || ids.Any(id=>!rows.TryGetValue(id,out var r) ||
                !terminal.Cells.TryGetValue(new(SqlWriteEntity.Position,id,"price"),out var price) || !price.Equals(r.Sale)))return null;
            var advanced=before.AfterOwnCompanyQuantities(nonce,before.Owner,ids.Select(id=>(rows[id].Row,deltas[id])).ToArray());
            if(advanced is null)return null;
            SqlFinancialGraphOriginal financial;
            SqlEstimateIdentityCommand.LinkedQuantitySeries? next;
            IReadOnlyList<(SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt,IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> Verified)> confirmations;
            if(copied is not null)
            {
                if(copied.Confirm(conn,tx,advanced,doc,before.Owner,token) is not {} verified)return null;
                financial=verified.Original;next=verified.Series;confirmations=verified.Confirmations;
                StartupTrace.Mark("estimate_scoped_linked_rest_copy_quantity_sparse");
            }
            else
            {
                if(SqlEstimateIdentityCommand.ReadCompanyQuantityReceipts(conn,tx,before,advanced,before.Owner,writes,session,token) is not {} verified)return null;
                confirmations=verified;financial=prior.Original with {Graph=terminal};
                next=series.Retain(advanced,financial,doc,cursor,deltas,token);
                if(next is null)return null;
            }
            StartupTrace.Mark("estimate_scoped_linked_quantity_sparse");
            return new(doc,metadata,advanced,new ScopedFinancialBasis(cursor,financial){LinkedQuantities=next},
                confirmations.Select(w=>w.Receipt.OperationId).ToHashSet(),confirmations.Count==1?confirmations[0].Verified:null);
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or ArgumentException or FormatException or OverflowException)
        {return null;} // Fall back to the full canonical Snapshot; never replay a write.
    }
}
