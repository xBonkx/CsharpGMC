using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CrossNoteOffer(AcceptedCellTab Tab,ScopedCellInput First,
        SqlEstimateIdentityOriginal Identity,SqlEstimateIdentityCommand.IndependentRootInput Native,Func<bool> Owner,Func<bool> FirstCurrent);
    private sealed record CrossNoteAdmission(CrossNoteOffer Offer,long Position,string Field,SqlNoteWriteBaseline? Note,
        SqlScopedNumericCell? Number,Func<bool> Current);
    private sealed record CrossNoteSeries(CrossNoteOffer Origin,SqlEstimateIdentityCommand.IndependentRootInput Target);

    // Both notes are independently stored scalars. Unlike identity/money edits,
    // one does not change the other page's physical row or canonical sums.
    // Only the two already published native pages can offer the next editor.
    private void ArmCrossTabNotes(AcceptedCellTab tab)
    {
        var burst=tab.Burst;
        if(tab.CrossNote is not null || tab.BeginOwnMove is not null || burst.CrossNotesJoined ||
            !ReferenceEquals(tab,NavigableCellTab) || tab.Mode is not ("estimate" or "materials") ||
            burst.Accepted is not [var first] || first.Field!=(tab.Mode=="estimate"?"note":"cost_note") ||
            first.Command.Adapter is not SqlSchema32NoteCommand note ||
            !(tab.Mode=="estimate"?note.IsDirectEstimateTextReadback:note.IsSingleMaterialNote) ||
            !OrdinaryEstimateMoneyOwner || _doc.CompanyId is not null || !SharedSaleLayout || !PreparedGroupMoneyReady ||
            _materialsMode!="kp" || _materialsKpContract!=_contractId || _materialsData is not {Locked:false} data ||
            !ReferenceEquals(data,_materialsKpPublished) || _materialsById.Count!=data.Positions.Count ||
            _scopedMaterialsCursor is not {} materialCursor || !materialCursor.IsSameCompletedCheckpoint(burst.Cursor) ||
            !ReferenceEquals(materialCursor,_materialsFeedBasis) || _materialsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)!=true ||
            (_scopedFeedCursor??burst.Cursor).IsSameCompletedCheckpoint(burst.Cursor)!=true ||
            _scopedCells is not {} kp || _scopedMaterialsCells is not {} materials || _scopedEstimateIdentity is not {EstimateCells:true} identity ||
            !ReferenceEquals(_scopedIdentityCursor,burst.Cursor) || identity.Owner.CompanyId is not null ||
            MixedRootNote(tab.Mode,first.Id) is not {} baseline ||
            SqlEstimateIdentityCommand.IndependentRootInput.Capture(identity,first.Command,first.Id,note:baseline) is not {} native ||
            _scopedFeedKinds is not {} kinds || _materialsFeedKinds is not {} costKinds || !costKinds.SetEquals(kinds) ||
            !kinds.Contains(SqlSchema32NoteCommand.CommandKind) || _rowViewIndex is not {} index || !ReferenceEquals(index.Rows,_rows))return;
        var estimateRows=EstimateGrid.ItemsSource;var materialRows=MaterialsGrid.ItemsSource;
        var load=_materialsLoadVersion;var order=_materialsOrderVersion;var session=_scopedSession;
        var materialIndex=_materialsById;
        var desired=(string?)first.Command.Intent.Changes[0].Desired.Value??"";
        Func<bool> origin;Func<bool> paint;
        if(tab.Mode=="estimate")
        {
            if(tab.Row is not EditableEstimateRow row || row.Id!=first.Id || !ReferenceEquals(index.MountedPosition(row.Id),row) ||
                row.IsVirtual || row.IsGroup || row.IsSystem || row.IsSub || row.IsAreaSummary || row.OutOfKp || _materialsSalePreviews.Count!=0)return;
            var source=row.Source;
            origin=()=>ReferenceEquals(index.MountedPosition(row.Id),row) && ReferenceEquals(row.Source,source) && _materialsSalePreviews.Count==0;
            paint=()=>string.Equals(row.Note,desired,StringComparison.Ordinal);
        }
        else
        {
            if(tab.Row is not MaterialsRow row || row.PositionId!=first.Id || row.Source is not {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} source ||
                row.IsGroup || row.IsSub || row.IsSystemHeader || row.HasChildren || row.HasFact ||
                !materialIndex.TryGetValue(first.Id,out var own) || !ReferenceEquals(own,source) || _materialsSalePreviews.Count!=1 ||
                !_materialsSalePreviews.TryGetValue((row,null),out var token) || token.Financial || token.Uncertain || first.PricePreview is null)return;
            origin=()=>ReferenceEquals(row.Source,source) && materialIndex.TryGetValue(first.Id,out var shown) && ReferenceEquals(shown,source) &&
                _materialsSalePreviews.Count==1 && ReferenceEquals(token,_materialsSalePreviews.GetValueOrDefault((row,null))) && !token.Uncertain;
            paint=()=>row.OwnsLiteralNoteToken(token.Token,token.SettledAfter!=long.MaxValue) && string.Equals(row.PendingNoteText,desired,StringComparison.Ordinal);
        }
        bool Stable()=>ReferenceEquals(tab,NavigableCellTab) && burst.Accepted is [var current] && ReferenceEquals(current,first) &&
            PendingOrConfirmedPrice(first) && session==_scopedSession && OrdinaryEstimateMoneyOwner && SharedSaleLayout && PreparedGroupMoneyReady &&
            ReferenceEquals(kp,_scopedCells) && ReferenceEquals(materials,_scopedMaterialsCells) && ReferenceEquals(identity,_scopedEstimateIdentity) &&
            ReferenceEquals(burst.Cursor,_scopedIdentityCursor) && ReferenceEquals(data,_materialsData) && ReferenceEquals(data,_materialsKpPublished) &&
            ReferenceEquals(materialIndex,_materialsById) && ReferenceEquals(index,_rowViewIndex) && ReferenceEquals(index.Rows,_rows) &&
            ReferenceEquals(estimateRows,EstimateGrid.ItemsSource) && ReferenceEquals(materialRows,MaterialsGrid.ItemsSource) &&
            ReferenceEquals(materialCursor,_scopedMaterialsCursor) && ReferenceEquals(materialCursor,_materialsFeedBasis) &&
            _materialsFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true && (_scopedFeedCursor??burst.Cursor).IsSameCompletedCheckpoint(burst.Cursor) &&
            ReferenceEquals(kinds,_scopedFeedKinds) && ReferenceEquals(costKinds,_materialsFeedKinds) && _materialsMode=="kp" &&
            load==_materialsLoadVersion && order==_materialsOrderVersion && !_materialsLoading && !_materialsBusy && !_materialsSearchDirty &&
            !_materialsFilterDeferred && !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
            _materialsRevision==_serverRevision && _publishedEstimateRevision==_serverRevision &&
            ReferenceEquals(baseline,MixedRootNote(tab.Mode,first.Id)) && origin();
        // An optional third ordinary Summary page is a separately verified
        // current warm owner. A missing page cannot lend an editor original.
        var summaryNumbers=_scopedSummaryNumbers;var summaryCursor=_scopedSummaryCursor;var summaryKinds=_summaryFeedKinds;
        var summaryRows=SummaryGrid.ItemsSource;var summaryLoad=_summaryLoadVersion;
        var third=summaryNumbers is not null && summaryCursor?.IsSameCompletedCheckpoint(burst.Cursor)==true &&
            _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true && summaryKinds?.SetEquals(kinds)==true &&
            first.Id is >0 and <=int.MaxValue && index.MountedPosition((int)first.Id) is {} parent
            ? CaptureWarmThirdSummary(burst,parent.Source,kp,summaryNumbers,()=>Stable() &&
                ReferenceEquals(summaryNumbers,_scopedSummaryNumbers) && ReferenceEquals(summaryCursor,_scopedSummaryCursor) &&
                ReferenceEquals(summaryKinds,_summaryFeedKinds) && _summaryFeedObserved?.IsSameCompletedCheckpoint(burst.Cursor)==true &&
                ReferenceEquals(summaryRows,SummaryGrid.ItemsSource) && summaryLoad==_summaryLoadVersion)
            : null;
        if(ArmAcceptedCostVisits(tab,"materials",Stable,third) is not {} owner)return;
        bool FirstCurrent()=>owner() && paint() && (!first.Completion.IsCompleted ? first.ConfirmedReceipt is null :
            OwnCellReceipt(burst,first) && native.Confirmed(first.Completion.Result.ScopedResult,_scopedSession));
        tab.CrossNote=new(tab,first,identity,native,owner,FirstCurrent);
    }

    private CrossNoteAdmission? CrossTabNoteEditor(ScopedCellBurst burst,object row,long id,string? field,string mode)
    {
        if(burst.CrossNotesJoined || _refreshing || _reloadCancellation is not null || burst.SupersededOwnRead is not null ||
            NavigableCellTab is not {Navigated:true,CrossNote:{} offer} tab || !ReferenceEquals(tab.Burst,burst) ||
            !ReferenceEquals(offer.Tab,tab) || tab.Mode==mode || mode!=_visibleEstimateMode || mode is not ("estimate" or "materials" or "summary") ||
            id==offer.First.Id || !offer.FirstCurrent() || field is null || mode=="estimate" && field=="purchase_price")return null;
        var note=field==OrdinaryRootNoteField(mode)?MixedRootNote(mode,id):null;
        var number=field is ("qty" or "price" or "purchase_price")?MixedRootNumber(mode,id,field):null;
        if(note is not null)
        {
            if(!SqlEstimateIdentityCommand.MatchesPlainRootNote(offer.Identity,note))return null;
        }
        else if(number is not {FormulaEvidence.Value:null} || !SqlEstimateIdentityCommand.SupportsIndependentRootNumber(offer.Identity,number) ||
            _scopedCells is not {} kp || id is <=0 or >int.MaxValue || RowViewIndex.MountedPosition((int)id) is not {} parent ||
            !HasPublishedIndependentLeaf(id,burst.Cursor,burst.Nonce) ||
            !CanProjectIndependentLeaf(parent.Source,field=="purchase_price"?"price":field,kp) ||
            field=="purchase_price" && !NativePlanMatches(parent.Source,number) ||
            mode=="estimate" && NeedsFinancialEditorGraph([id],field))return null;
        static bool NativePlanMatches(EstimateRow parent,SqlScopedNumericCell number)=>number.Value.Value switch
        {
            null=>parent.PurchasePrice is null,
            double value when double.IsFinite(value) && value>=0 && value<=(double)GmcSmeta.Core.NumberText.MaxNumber=>
                parent.PurchasePrice==GmcSmeta.Core.Money.FromDouble(value),
            _=>false
        };
        bool RowCurrent()
        {
            if(mode=="estimate")return EstimateTablePanel.IsVisible && row is EditableEstimateRow estimate && estimate.Id==id &&
                !estimate.IsVirtual && !estimate.IsGroup && !estimate.IsSystem && !estimate.IsSub && !estimate.IsAreaSummary && !estimate.OutOfKp &&
                ReferenceEquals(RowViewIndex.MountedPosition(estimate.Id),estimate) && _rows.Contains(estimate) &&
                (note is null || estimate.Source.Note==((string?)note.OriginalNote.Value??""));
            if(mode=="materials")return MaterialsPanel.IsVisible && row is MaterialsRow material && material.PositionId==id &&
                !material.IsGroup && !material.IsSub && !material.IsSystemHeader && !material.HasChildren && !material.HasFact &&
                material.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} source &&
                _materialsById.TryGetValue(id,out var shown) && ReferenceEquals(source,shown) && MaterialsGrid.Items.Contains(material) &&
                (note is not null ? source.CostNote==((string?)note.OriginalNote.Value??"") :
                    RowViewIndex.MountedPosition((int)id) is {} materialPeer && SameWarmMaterialPlanNative(burst,materialPeer.Source,source));
            return number is not null && SummaryPanel.IsVisible && _summaryMode=="kp" && ScopedSummaryUnfiltered &&
                row is SummaryRow {Kind:"pos",IsTransport:false,IsWork:false,IsFact:false,HasKids:false,SupplierGroupKey:null,MemberIds:[var member]} summary &&
                member==id && summary.PositionId==id && SummaryGrid.Items.Contains(summary) &&
                RowViewIndex.MountedPosition((int)id) is {} peer && _scopedCells is {} summaryKp && _scopedSummaryNumbers is {} numbers &&
                SameSummarySalePeer(peer.Source,burst,numbers,summaryKp) && SummarySaleLineMatches(summary,peer.Source) &&
                _costSummaryData is {} data && CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var native) &&
                native is {ProcurementIdentityKnown:true,NativeProcurementId:null,NativeReadValues:not null,NativeCostValues:not null,
                    Work:false,Kids:false,Fact:false,FactPrice:null,Supplier.Length:0} && native.MatchesNativeNumber(field,number.Value) &&
                native.SystemId==summary.SystemId && native.Name==summary.Name && native.Unit==summary.Unit &&
                native.Qty==peer.Source.Qty && native.UPrice==peer.Source.Price && native.Plan==peer.Source.PurchasePrice &&
                summary.CostUnitRaw==SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw;
        }
        bool Current()=>!_refreshing && _reloadCancellation is null && mode==_visibleEstimateMode && ReferenceEquals(tab,NavigableCellTab) &&
            offer.FirstCurrent() && (note is not null?ReferenceEquals(note,MixedRootNote(mode,id)):ReferenceEquals(number,MixedRootNumber(mode,id,field))) && RowCurrent();
        return Current()?new(offer,id,field,note,number,Current):null;
    }

    private SqlEstimateIdentityCommand.IndependentRootInput? CanAppendCrossTabNote(CrossNoteAdmission admission,ScopedCellBurst burst,SqlWritePreparedCommand next)
    {
        if(!admission.Current() || !ReferenceEquals(admission.Offer.Tab.Burst,burst) ||
            !ScopedQueueIntentCurrent(next,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) ||
            (admission.Note is {} original ? next.Adapter is not SqlSchema32NoteCommand note ||
                !(original.Field=="note"?note.IsDirectEstimateTextReadback:note.IsSingleMaterialNote) :
                admission.Number is null || !DirectInput(next) || next.Adapter is not SqlPurchasePriceKeyCommand) ||
            SqlEstimateIdentityCommand.IndependentRootInput.Capture(admission.Offer.Identity,next,admission.Position,admission.Number,admission.Note) is not {} target ||
            !admission.Offer.Native.CanPrecede(target))return null;
        return target;
    }

    // After crossing, the destination mode is not the origin note's native
    // address. Keep the actual accepted tokens, and validate both exact ACKs
    // against their own originals. This only lends a monetary operand, never
    // a writer original or a receipt to another display.
    private SqlWritePreparedCommand? ExactCrossNoteMoneyTail(ScopedCellBurst burst)
    {
        if(!ReferenceEquals(burst,_scopedCellBurst) || _serverConflict || _scopedUnresolved is not null || _saveError is not null ||
            burst.CrossNoteSeries is not {} pair || burst.Accepted is not [var first,var last] ||
            !ReferenceEquals(pair.Origin.Identity,_scopedEstimateIdentity) || !ReferenceEquals(pair.Origin.First,first) ||
            !ReferenceEquals(pair.Target.Command,last.Command) || last.Command.Adapter is not SqlPurchasePriceKeyCommand ||
            !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            !ReferenceEquals(burst.Cursor,_scopedIdentityCursor) || !pair.Origin.Native.CanPrecede(pair.Target))return null;
        bool Current(ScopedCellInput a,SqlEstimateIdentityCommand.IndependentRootInput native)=>
            ScopedQueueIntentCurrent(a.Command,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) && PendingOrConfirmedPrice(a) &&
            (!a.Completion.IsCompleted?a.ConfirmedReceipt is null:OwnCellReceipt(burst,a) && native.Confirmed(a.Completion.Result.ScopedResult,_scopedSession));
        return Current(first,pair.Origin.Native) && Current(last,pair.Target)?last.Command:null;
    }
}
