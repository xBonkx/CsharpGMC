using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using QuantitySeries=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedQuantitySeries;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A copied-root quantity is a different native adapter from a deferred
    // financial graph cell. This reservation only retains an exact literal
    // from the original native series; it does not mint a write or receipt.
    private sealed class DeferredLinkedQuantityReservation(ScopedFinancialBasis opening,SqlEstimateIdentityOriginal identity,
        EstimateRow source,long copy,long anchor,string input,SqlWriteChange change,
        IReadOnlyDictionary<SqlWriteTarget,SqlWriteValue> raw)
    {
        internal EstimateRow Source=>source;
        internal long Copy=>copy;
        internal string Input=>input;
        internal SqlWriteChange Change=>change;
        internal bool Unchanged(ScopedFinancialBasis current,SqlEstimateIdentityOriginal currentIdentity,EstimateDocument document,EstimateRow row)
        {
            bool Refuse(string reason){StartupTrace.Mark("deferred_qty_rebase_refused_"+reason);return false;}
            if(current.Original.Identity!=opening.Original.Identity||current.Original.FixtureNonce!=opening.Original.FixtureNonce||
                currentIdentity.Owner!=identity.Owner||currentIdentity.Nonce!=identity.Nonce||
                !current.Cursor.IsCompletedContinuationOf(opening.Cursor)||!current.Original.EstimateCells||current.Original.SummaryLink is not null)
                return Refuse("native_owner_cursor");
            if(row.Id!=source.Id||row.SystemId!=source.SystemId||row.Name!=source.Name||row.Unit!=source.Unit||
                row.Qty!=source.Qty||row.Price!=source.Price||row.PurchasePrice!=source.PurchasePrice||row.NativeReadValues!=source.NativeReadValues||
                document is not {MoneyFromStages:true,SmrMode:"sum",Locked:false}||document.ContractId!=opening.Original.Identity.ContractId)
                return Refuse("display_operands");
            if(current.Original.Graph.CachedLinkedTopology is not {} topology||topology.Incoming(row.Id) is not [var currentCopy]||currentCopy!=copy||
                !raw.All(p=>current.Original.Graph.Cells.TryGetValue(p.Key,out var value)&&value.Equals(p.Value)))return Refuse("native_pair");
            if(current.LinkedQuantities is not {} series||!series.HasRestCopy(row.Id))return Refuse("fresh_copied_series");
            if(!series.TryLiteral(currentIdentity,current.Original,document,current.Cursor,row,input,out var checkedChange)||checkedChange!=change)
                return Refuse("fresh_native_literal");
            return true;
        }
        internal bool Rebase(ScopedFinancialBasis current,SqlEstimateIdentityOriginal currentIdentity,EstimateDocument document,EstimateRow row,SqlWriteAppliedChange prior)=>
            prior.Target==new SqlWriteTarget(SqlWriteEntity.Position,anchor,"qty")&&
            SqlLinkedFinancialGraph.IsExactCellChange(opening.Original.Graph,current.Original.Graph,new(prior.Target,prior.Before,prior.After))&&
            Unchanged(current,currentIdentity,document,row);
        internal bool MatchesPrepared(ScopedFinancialBasis before,SqlEstimateIdentityOriginal? beforeIdentity,SqlWritePreparedCommand prepared)=>
            beforeIdentity is not null&&before.LinkedQuantities is {} series&&
            prepared.Adapter is SqlEstimateIdentityCommand {IsLinkedRestCopyQuantity:true} writer&&
            ReferenceEquals(prepared.Intent,writer.Intent)&&series.MatchesForwardCommand(writer,beforeIdentity,Source.Id)&&
            writer.Intent.AtomicGroupId is null&&writer.Intent.Changes.Where(c=>!c.Expected.Equals(c.Desired)).SequenceEqual([change])&&
            writer.Intent.Expectations.Any(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.Position,Source.Id,"linked_qty_rest_copy")&&x.Expected.MatchesNative(copy));
        internal bool MatchesReceipt(ScopedFinancialBasis before,SqlEstimateIdentityOriginal? beforeIdentity,SqlWritePreparedCommand prepared,SqlWriteReceipt receipt,Guid session)=>
            MatchesPrepared(before,beforeIdentity,prepared)&&before.LinkedQuantities!.OwnReceipt((SqlEstimateIdentityCommand)prepared.Adapter,receipt,session,beforeIdentity!) is {} own&&
            own.Target==change.Target&&own.Before.Equals(change.Expected)&&own.After.Equals(change.Desired);
        internal bool MatchesReadback(ScopedFinancialBasis before,ScopedFinancialBasis after)=>
            after.Original.Identity==before.Original.Identity&&after.Cursor.IsCompletedContinuationOf(before.Cursor)&&
            SqlLinkedFinancialGraph.IsExactCellChange(before.Original.Graph,after.Original.Graph,change);
    }

    private bool DeferredBorrowedQuantityNavigationCurrent(DeferredLinkedNavigation nav,string? mode)=>
        ReferenceEquals(_deferredLinkedNavigation,nav)&&nav.Mode==mode&&(mode switch
        {
            "summary"=>DeferredSummaryActiveCurrent(nav),
            "materials"=>DeferredMaterialsActiveCurrent(nav),
            _=>false
        });

    private static void TraceBorrowedQuantity(string? mode,string phase)
    {
        if(mode=="summary")StartupTrace.Mark("borrowed_summary_qty_"+phase);
        else if(mode=="materials")StartupTrace.Mark("borrowed_materials_qty_"+phase);
    }

    private bool TryDeferredLinkedQuantity(EditableEstimateRow row,out DeferredFinancialTail? head,out ScopedFinancialBasis? basis,
        out SqlEstimateIdentityOriginal? identity,out long copy,DeferredLinkedNavigation? borrowedNavigation=null,string? borrowedMode=null)
    {
        head=null;basis=null;identity=null;copy=0;
        bool Refuse(string reason){if(borrowedNavigation is not null)TraceBorrowedQuantity(borrowedMode,"parent_refused_"+reason);return false;}
        // Only a named, exact active cost projection of the existing copied
        // anchor and financial tail. No extra native writer or cross-tab lease.
        if((borrowedNavigation is null)!=(borrowedMode is null)||
            (borrowedNavigation is null?_deferredLinkedNavigation is not null:
                !DeferredBorrowedQuantityNavigationCurrent(borrowedNavigation,borrowedMode))||
            _deferredFinancialReadback is not null||_deferredFinancialDrain is not null)return Refuse("navigation_or_drain");
        if(_scopedCellBurst is not {Running:true,CompanyRows:{Count:1} roots,LinkedQuantities:{} series,DeferredFinancial:{} origin,
                CostTabOwner:null,StageSnapshot:null,Arrival:null,GroupLane:null,PurchasePair:null,FinancialRootBasis:null,
                CrossNotesJoined:false,LinkedPriceSeries:null,AddressedPurchaseLane:false,ReadbackFailure:null} burst||
            borrowedNavigation is not null&&!ReferenceEquals(borrowedNavigation.Origin,origin)||
            origin.Reservation is not {Offer.FixedRootOnly:false} money||
            _scopedEstimateFinancial is not {} parent||_estimate is not {} document||_scopedEstimateIdentity is not {} original||
            !ReferenceEquals(parent.LinkedQuantities,series)||!ReferenceEquals(origin.Basis,parent)||
            !ReferenceEquals(burst.Document,document)||!ReferenceEquals(burst.Cursor,parent.Cursor))return Refuse("burst_parent_original");
        if(!ReferenceEquals(origin.Items,EstimateGrid.ItemsSource)||origin.Session!=_scopedSession)return Refuse("items_session");
        // The observed cost navigation advances the parent's hidden visit
        // exactly once. Only its original retained tail may name that old
        // visit. An ordinary KP edit still requires the live parent visit.
        if(borrowedNavigation is null?origin.Visit!=_scopedEstimateVisit:!DeferredOriginVisitCurrent(origin))
            return Refuse("parent_visit");
        if(!ScopedCellBurstCurrent(burst)||!DeferredFinancialViewCurrent(row,"qty",parent,document,linkedCost:borrowedNavigation is not null)||!NeedsIdentityQuantity(row.Id))return Refuse("burst_or_view_or_identity");
        if(!series.HasRestCopy(row.Id)||!series.CanReserve(original,parent.Original,document,parent.Cursor,row.Source)||
            parent.Original.Graph.CachedLinkedTopology is not {} topology||
            roots.Single()!=money.Offer.PriorRoot||!series.HasRestCopy(money.Offer.PriorRoot)||
            topology.Incoming(money.Offer.PriorRoot) is not [var anchorCopy]||topology.Incoming(row.Id) is not [var child]||
            row.Id==child||row.Id==money.Offer.PriorRoot||row.Id==anchorCopy||child==money.Offer.PriorRoot||child==anchorCopy||
            origin.Following.Count+1>=MaxDeferredFinancialLiterals||origin.Ordered().Any(t=>t.FixedRootOnly||
                t.Source.Id==row.Id||t.Source.Id==child||t.Copy==row.Id||t.Copy==child))return Refuse("native_pair_disjoint");
        head=origin;basis=parent;identity=original;copy=child;
        if(borrowedNavigation is not null)TraceBorrowedQuantity(borrowedMode,"parent_exact");
        return true;
    }

    private bool DeferredLinkedQuantityEditorReady(EditableEstimateRow row)=>TryDeferredLinkedQuantity(row,out _,out _,out _,out _);

    private bool ReserveDeferredLinkedQuantity(EditableEstimateRow row,string input,Func<bool>? editorCurrent,Action? editorAccepted,
        DeferredLinkedNavigation? borrowedNavigation=null,string? borrowedMode=null,Func<SqlWriteChange,bool>? borrowedPaint=null)
    {
        bool Refuse(string reason){if(borrowedNavigation is not null)TraceBorrowedQuantity(borrowedMode,"reserve_refused_"+reason);return false;}
        if((borrowedNavigation is null)!=(borrowedPaint is null)||
            !TryDeferredLinkedQuantity(row,out var head,out var basis,out var identity,out var copy,borrowedNavigation,borrowedMode)||editorCurrent?.Invoke()==false)
            return Refuse("owner");
        if(_estimate is not {} document||basis!.LinkedQuantities is not {} series||
            !series.TryLiteral(identity!,basis.Original,document,basis.Cursor,row.Source,input,out var change)||
            !series.HasDisplayOperands(row.Source,change)||basis.Original.Graph.CaptureDeferredPositionPair(row.Id,copy) is not {} raw)
            return Refuse("literal_or_native_pair");
        var burst=head!.Burst;
        var reservation=new DeferredLinkedQuantityReservation(basis,identity!,row.Source,copy,head.Reservation!.Offer.PriorRoot,input,change,raw);
        var tail=new DeferredFinancialTail(burst,basis,null,row,EstimateGrid.ItemsSource,_scopedEstimateVisit,_scopedSession,
            _cellRecovery.Begin([row.Id],"qty",input,row.Source.Name),reservation);
        head.Following.Add(tail);
        bool Current()=>ReferenceEquals(burst,_scopedCellBurst)&&ReferenceEquals(head,burst.DeferredFinancial)&&head.Following.Contains(tail)&&
            burst.Running&&ScopedCellBurstCurrent(burst)&&ReferenceEquals(basis,_scopedEstimateFinancial)&&ReferenceEquals(identity,_scopedEstimateIdentity)&&
            ReferenceEquals(document,_estimate)&&DeferredFinancialViewCurrent(row,"qty",basis,document,linkedCost:borrowedNavigation is not null)&&
            (borrowedNavigation is null||DeferredBorrowedQuantityNavigationCurrent(borrowedNavigation,borrowedMode))&&
            ReferenceEquals(tail.Items,EstimateGrid.ItemsSource)&&tail.Visit==_scopedEstimateVisit&&tail.Session==_scopedSession&&
            ReferenceEquals(reservation.Source,row.Source)&&editorCurrent?.Invoke()!=false;
        try
        {
            if(!Current())throw new SqlWriteDependencyException("Deferred linked quantity owner changed.");
            if(borrowedNavigation is not null)
            {
                // The exact parent is hidden but its retained token still owns
                // recovery/dispatch. The borrowed view has a separate paint.
                if(change.Desired.Value is not double amount)throw new SqlWriteDependencyException("Exact borrowed quantity required.");
                var value=Money.FromDouble(amount);
                tail.Preview=row.BeginNumericPreview("qty",EstimateVisualPolicy.Quantity(value),value,capturePriceEdit:edit=>tail.PriceToken=edit);
            }
            else tail.Preview=BeginScopedPricePreview(row,"qty",input,nativeChange:change,capturePriceEdit:edit=>tail.PriceToken=edit);
            if(tail.Preview is null||tail.PriceToken is not {} token||!row.OwnsPendingNumericEdit("qty",token)||!Current())
                throw new SqlWriteDependencyException("Deferred linked quantity preview changed.");
            if(borrowedNavigation is not null&&(!Current()||borrowedPaint?.Invoke(change)!=true))
            {
                TraceBorrowedQuantity(borrowedMode,"reserve_projection_refused");
                throw new SqlWriteDependencyException("Borrowed native quantity projection changed.");
            }
            if(borrowedNavigation is not null)TraceBorrowedQuantity(borrowedMode,"reserve_exact");
            try{editorAccepted?.Invoke();}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            StartupTrace.Mark("ui_input_deferred_linked_quantity");
            return true;
        }
        catch(Exception ex)
        {
            if(borrowedNavigation is not null)TraceBorrowedQuantity(borrowedMode,"reserve_rollback");
            head.Following.Remove(tail);RejectDeferredFinancial(tail,ex.Message);return false;
        }
    }

    private bool OwnsDeferredQuantityDrain(DeferredLinkedQuantityReservation? reservation)=>
        OwnsReverseNoteQtyDispatch(reservation)||OwnsReverseLabelQtyDispatch(reservation)||reservation is not null&&_deferredFinancialDrain is {} drain&&ReferenceEquals(drain.Active.Quantity,reservation);

    private async Task SubmitDeferredLinkedQuantityAsync(DeferredFinancialTail entry,EditableEstimateRow row,ScopedFinancialBasis basis,
        SqlEstimateIdentityOriginal identity,EstimateDocument document,Func<bool> current,PendingCellDisplay.Edit? token)
    {
        var reservation=entry.Quantity!;
        Action<PendingCellOutcome>? preview=token is {} retained&&row.OwnsPendingNumericEdit("qty",retained)
            ? outcome=>row.CompletePendingNumericEdit("qty",retained,outcome):null;
        try
        {
            if(!current()||!OwnsDeferredQuantityDrain(reservation)||!reservation.Unchanged(basis,identity,document,row.Source))
                throw new SqlWriteDependencyException("Deferred linked quantity lost native owner.");
            var source=row.Source;var series=basis.LinkedQuantities!;var session=entry.Session;
            var prepared=await Task.Run(()=>
            {
                var writer=series.Prepare(identity,basis.Original,document,basis.Cursor,source,reservation.Input,Guid.NewGuid(),session);
                return SqlWriteExecutor.Prepare(writer.Intent,writer);
            });
            if(!current()||!reservation.MatchesPrepared(basis,identity,prepared))
                throw new SqlWriteDependencyException("Deferred linked quantity could not prepare its exact native adapter.");
            preview??=BeginScopedPricePreview(row,"qty",reservation.Input,nativeChange:reservation.Change);
            if(preview is null||!current())throw new SqlWriteDependencyException("Deferred linked quantity lost pending preview.");
            await SubmitScopedCellAsync(prepared,[row.Id],source.Name,"qty",reservation.Input,current,preview,
                preparedRecovery:entry.Recovery,deferredQuantityOwner:reservation);
        }
        catch(Exception ex)
        {
            NotifyPendingCellOutcome(preview,PendingCellOutcome.Rejected);
            RejectDeferredFinancial(entry,ex.Message);
        }
    }
}
