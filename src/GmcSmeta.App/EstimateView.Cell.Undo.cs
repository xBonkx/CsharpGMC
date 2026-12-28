using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Optional display-only proof of the actual inverse. The existing Undo
    // admission, SQL command, receipt and authoritative readback do not change.
    private (Action Begin,Action<PendingCellOutcome> Complete)? CaptureEstimateHistoryPreview(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous,SqlWritePreparedCommand prepared)
    {
        try{return PrepareEstimateHistoryPreview(undo,previous,prepared);}
        catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or System.IO.InvalidDataException or OverflowException or FormatException)
        {return null;} // Failed optional paint is not a failed inverse.
    }

    private (Action Begin,Action<PendingCellOutcome> Complete)? PrepareEstimateHistoryPreview(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous,SqlWritePreparedCommand prepared)
    {
        if(!OrdinaryEstimateMoneyOwner || _visibleEstimateMode!="estimate" || !PhysicalRootMoneyView ||
            !EstimateTablePanel.IsVisible || _estimate is not {} document || _scopedCursor is not {IsPartial:false} cursor ||
            _scopedReadNonce is not {} nonce || _scopedFeedCursor?.IsSameCompletedCheckpoint(cursor)!=true ||
            _scopedEstimateIdentity is not {} identity || CurrentMoneyRowIndex is not {} index ||
            _cellMoneyPreviewActive || _clearScopedDiscountDisplay is not null ||
            !MatchesOwnHistoryPreviewInverse(previous,prepared) || previous.Result.Receipt is not {} receipt ||
            prepared.Intent.Changes.Count!=2 || prepared.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position &&
                c.Target.Field is ("qty" or "price" or "purchase_price" or "work_price")).ToArray() is not [var amount] ||
            amount.Target.Id is <=0 or >int.MaxValue || amount.Expected.Equals(amount.Desired) ||
            _scopedFeedKinds?.Contains(previous.Command.Adapter.Kind)!=true ||
            !ScopedQueueIntentCurrent(prepared,_sqlConnectionString,nonce,cursor.ProtocolEpoch))return null;
        int id=(int)amount.Target.Id;string field=amount.Target.Field;
        if(field=="work_price" && document.SmrMode!="pos" ||
            !HasPublishedIndependentLeaf(id,cursor,nonce) ||
            index.MountedPosition(id) is not {IsVirtual:false,IsGroup:false,IsSystem:false,IsSub:false,IsAreaSummary:false,
                OutOfKp:false,UneditedRootMoney:true,Source.ParentPositionId:null} row ||
            !EstimateGrid.Items.Contains(row) || row.Source is not {} source ||
            (uint)source.SortKey>=document.Rows.Count || !ReferenceEquals(document.Rows[source.SortKey],source) ||
            !identity.Rows.TryGetValue(id,out var native) || native is not {Parent:null,StageSource:null,SourceOwner:null,Outside:not true} ||
            native.System!=source.SystemId || (native.Name.Value as string??"")!=source.Name ||
            (native.Unit.Value as string??"")!=source.Unit || (native.Formulas.Value as string??"")!=source.Formulas ||
            !EstimateHistoryAmountMatchesDisplay(source,amount) || source.NativeReadValues?.MatchesSaleBefore("qty",native.Quantity)!=true)return null;

        var cells=_scopedCells;var basis=_scopedEstimateFinancial;var grid=EstimateGrid;var items=grid.ItemsSource;
        var visit=_scopedEstimateVisit;var session=_scopedSession;var connection=_sqlConnectionString;var metadata=_doc;
        var window=Window.GetWindow(this);var steps=undo?_scopedUndo:_scopedRedo;
        bool Owner() => !_detached && IsLoaded && IsVisible && IsEnabled && !_serverConflict && _scopedUnresolved is null &&
            OrdinaryEstimateMoneyOwner && PhysicalRootMoneyView && _visibleEstimateMode=="estimate" && EstimateTablePanel.IsVisible &&
            visit==_scopedEstimateVisit && session==_scopedSession && connection==_sqlConnectionString &&
            ReferenceEquals(document,_estimate) && ReferenceEquals(metadata,_doc) && ReferenceEquals(cursor,_scopedCursor) &&
            nonce==_scopedReadNonce && _scopedFeedCursor?.IsSameCompletedCheckpoint(cursor)==true &&
            _publishedEstimateRevision==_serverRevision && ReferenceEquals(identity,_scopedEstimateIdentity) &&
            ReferenceEquals(index,CurrentMoneyRowIndex) && ReferenceEquals(index.MountedPosition(id),row) &&
            ReferenceEquals(source,row.Source) && items is not null && ReferenceEquals(items,grid.ItemsSource) &&
            ReferenceEquals(grid,EstimateGrid) && window is not null && ReferenceEquals(window,Window.GetWindow(this)) &&
            steps.Count>0 && ReferenceEquals(steps[^1].Command,previous.Command) && ReferenceEquals(steps[^1].Result,previous.Result) &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && ScopedQueueIntentCurrent(prepared,connection,nonce,cursor.ProtocolEpoch);
        bool NativePublished()
        {
            if(previous.Command.Adapter is SqlPurchasePriceKeyCommand forward && prepared.Adapter is SqlPurchasePriceKeyCommand inverse)
                return ReferenceEquals(previous.Command.Intent,forward.Intent) && ReferenceEquals(prepared.Intent,inverse.Intent) &&
                    forward.Field==inverse.Field && SqlPositionNumericPolicy.Column(forward.Field)==field &&
                    forward.IsOrdinaryProtectedNumber && !forward.HasDisplayedGroup && !inverse.HasDisplayedGroup &&
                    forward.PositionIds.SequenceEqual([(long)id]) && inverse.PositionIds.SequenceEqual([(long)id]) &&
                    forward.ComponentPositionIds.Length==0 && ReferenceEquals(cells,_scopedCells) && cells is not null &&
                    cells.Numbers.TryGetValue((id,field),out var current) && current.Value.Equals(amount.Expected) &&
                    current.Identity.SystemId==native.System && current.Identity.Name.Equals(native.Name) &&
                    current.Identity.Unit.Equals(native.Unit) && current.Identity.CatalogId.Equals(native.Catalog) &&
                    current.FormulaEvidence.Equals(SqlFormulaKeyEvidence.Read(native.Formulas,field)) &&
                    forward.MatchesOwnedReadback(receipt,cells.Numbers);
            return previous.Command.Adapter is SqlFinancialGraphCommand before && prepared.Adapter is SqlFinancialGraphCommand reverse &&
                ReferenceEquals(previous.Command.Intent,before.Intent) && ReferenceEquals(prepared.Intent,reverse.Intent) &&
                before.OwnFinancialRootValue(receipt,session)?.Target==amount.Target &&
                ReferenceEquals(basis,_scopedEstimateFinancial) && basis is not null && FinancialRootBasisCurrent(basis,"estimate") &&
                basis.FinancialRoots?.Operands.GetValueOrDefault(id) is {} operand && operand.Quantity is {} qty &&
                operand.Sale.Identity.SystemId==native.System && operand.Sale.Identity.Name.Equals(native.Name) &&
                operand.Sale.Identity.Unit.Equals(native.Unit) && operand.Sale.Identity.CatalogId.Equals(native.Catalog) &&
                operand.Plan.Formulas.Equals(native.Formulas) && source.NativeReadValues?.MatchesSaleBefore("qty",qty)==true &&
                source.NativeReadValues?.MatchesSaleBefore("price",operand.Sale.Price)==true &&
                reverse.MatchesAddressedFinancialRootHistoryPreview(basis.Original,operand);
        }
        if(!Owner() || !NativePublished())return null;

        // The native FLOAT product rule is reused for an exact unrounded
        // ordinary sale, not recomputed from formatted text. A formula/typed
        // history inverse already passed the same raw preimage/receipt checks.
        OrdinarySaleForecast? forecast=null;
        if(field is "qty" or "price" && OrdinarySalePublication<EstimateRow>.OpeningFor(document,cursor,source) is {} opening)
        {
            if(source.NativeSaleValues?.SalePair is not {} raw || !opening.MatchesRaw(document.ContractId,source.SystemId,id,raw.Qty,raw.Price) ||
                amount.Desired.Value is not double desired)return null;
            forecast=OrdinarySalePublication<EstimateRow>.OpeningPublicationFor(document,cursor)?.Forecast(document,cursor,source,prepared) ??
                OrdinarySaleForecast.Create(opening,field=="qty"?desired:raw.Qty,field=="price"?desired:raw.Price,prepared);
            if(forecast is null)return null;
        }

        // A certified ordinary parent already captured by the native opening
        // can update the few affected sections/footer through the existing
        // display lifecycle. No new full document fold for a history gesture.
        (Action Begin,Action<PendingCellOutcome> Complete)? money=null;
        if(prepared.Adapter is SqlPurchasePriceKeyCommand literal && literal.OrdinarySaleLiteral() is {} edit &&
            _ordinaryOpeningRootMoney.TryGetValue(document,out var openingMoney) && ReferenceEquals(openingMoney.Cursor,cursor) &&
            ReferenceEquals(openingMoney.Cells,cells) && ReferenceEquals(openingMoney.Identity,identity) && openingMoney.Nonce==nonce &&
            openingMoney.Projection.Append(new EstimateEditPreview.Edit(id,field,""){PreparedNumber=edit}) is {} projection)
            money=ScopedDocumentMoneyDisplay(document,projection.Document,Owner,section=>
                projection.TrySection(section.Source.SystemId,out var prior,out var next) && ReferenceEquals(prior,section.Source)?next.Amount:null);
        Action<PendingCellOutcome>? settle=null;
        void Begin()
        {
            if(settle is not null || !Owner() || !NativePublished() || !row.UneditedRootMoney || !grid.Items.Contains(row))return;
            settle=BeginScopedPricePreview(row,field,"",nativeChange:amount,ordinarySale:forecast);
            if(settle is not null && Owner())money?.Begin();
        }
        void Complete(PendingCellOutcome outcome)
        {
            // An unknown COMMIT must not display an unverified numerical
            // result; the ordinary journal/fence reconciliation still runs.
            NotifyPendingCellOutcome(settle,outcome==PendingCellOutcome.Uncertain?PendingCellOutcome.Rejected:outcome);
            money?.Complete(outcome);
        }
        return (Begin,Complete);
    }

    private static bool EstimateHistoryAmountMatchesDisplay(EstimateRow row,SqlWriteChange amount)
    {
        static bool Number(SqlWriteValue value)=>value.Value is null || value.Value is double raw &&
            double.IsFinite(raw) && raw>=0d && raw<=(double)NumberText.MaxNumber;
        if(amount.Target.Entity!=SqlWriteEntity.Position || amount.Target.Id!=row.Id ||
            !Number(amount.Expected) || !Number(amount.Desired) || row.NativeReadValues is not {} raw ||
            !raw.MatchesSaleDisplay(row.Qty,row.Price) || !raw.MatchesSaleBefore(amount.Target.Field,amount.Expected))return false;
        decimal? old=amount.Expected.Value is double prior?Money.FromDouble(prior):null;
        return amount.Target.Field switch
        {
            "qty"=>row.Qty==(old??0m),"price"=>row.Price==(old??0m),
            // Exact native plan is proved by the typed adapter/current cells,
            // never inferred from this nullable decimal presentation alone.
            "purchase_price"=>row.PurchasePrice==old,
            "work_price"=>row.WorkPrice==old && row.NativeWorkBits is long work &&
                Totals.NativeClientValues.Bits(amount.Expected.Value,out var bits) && bits==work,
            _=>false
        };
    }
}
