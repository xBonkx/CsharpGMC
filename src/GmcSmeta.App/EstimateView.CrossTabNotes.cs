using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record CrossNoteOffer(AcceptedCellTab Tab,ScopedCellInput First,
        SqlEstimateIdentityOriginal Identity,SqlEstimateIdentityCommand.IndependentRootInput Native,Func<bool> Owner,Func<bool> FirstCurrent);
    private sealed record CrossNoteAdmission(CrossNoteOffer Offer,SqlNoteWriteBaseline Target,Func<bool> Current);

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
        if(ArmAcceptedCostVisits(tab,"materials",Stable) is not {} owner)return;
        bool FirstCurrent()=>owner() && paint() && (!first.Completion.IsCompleted ? first.ConfirmedReceipt is null :
            OwnCellReceipt(burst,first) && native.Confirmed(first.Completion.Result.ScopedResult,_scopedSession));
        tab.CrossNote=new(tab,first,identity,native,owner,FirstCurrent);
    }

    private CrossNoteAdmission? CrossTabNoteEditor(ScopedCellBurst burst,object row,long id,string? field,string mode)
    {
        if(burst.CrossNotesJoined || _refreshing || _reloadCancellation is not null || burst.SupersededOwnRead is not null ||
            NavigableCellTab is not {Navigated:true,CrossNote:{} offer} tab || !ReferenceEquals(tab.Burst,burst) ||
            !ReferenceEquals(offer.Tab,tab) || tab.Mode==mode || mode!=_visibleEstimateMode || mode is not ("estimate" or "materials") ||
            field!=(mode=="estimate"?"note":"cost_note") || id==offer.First.Id || !offer.FirstCurrent() ||
            MixedRootNote(mode,id) is not {} target || !SqlEstimateIdentityCommand.MatchesPlainRootNote(offer.Identity,target))return null;
        bool RowCurrent()=> mode=="estimate" ? EstimateTablePanel.IsVisible && row is EditableEstimateRow estimate && estimate.Id==id &&
            !estimate.IsVirtual && !estimate.IsGroup && !estimate.IsSystem && !estimate.IsSub && !estimate.IsAreaSummary && !estimate.OutOfKp &&
            ReferenceEquals(RowViewIndex.MountedPosition(estimate.Id),estimate) && _rows.Contains(estimate) && estimate.Source.Note==((string?)target.OriginalNote.Value??"")
            : MaterialsPanel.IsVisible && row is MaterialsRow material && material.PositionId==id && !material.IsGroup && !material.IsSub &&
              !material.IsSystemHeader && !material.HasChildren && !material.HasFact &&
              material.Source is {ParentId:null,NativeProcurementId:null,Fact:null,Work:false,IsAreaSummary:false} source &&
              _materialsById.TryGetValue(id,out var shown) && ReferenceEquals(source,shown) && MaterialsGrid.Items.Contains(material) &&
              source.CostNote==((string?)target.OriginalNote.Value??"");
        bool Current()=>!_refreshing && _reloadCancellation is null && mode==_visibleEstimateMode && ReferenceEquals(tab,NavigableCellTab) &&
            offer.FirstCurrent() && ReferenceEquals(target,MixedRootNote(mode,id)) && RowCurrent();
        return Current()?new(offer,target,Current):null;
    }
    private bool CanAppendCrossTabNote(CrossNoteAdmission admission,ScopedCellBurst burst,SqlWritePreparedCommand next) =>
        admission.Current() && ReferenceEquals(admission.Offer.Tab.Burst,burst) && next.Adapter is SqlSchema32NoteCommand note &&
        (admission.Target.Field=="note"?note.IsDirectEstimateTextReadback:note.IsSingleMaterialNote) &&
        ScopedQueueIntentCurrent(next,burst.Connection,burst.Nonce,burst.Cursor.ProtocolEpoch) &&
        SqlEstimateIdentityCommand.IndependentRootInput.Capture(admission.Offer.Identity,next,admission.Target.PositionId,note:admission.Target) is {} target &&
        admission.Offer.Native.CanPrecede(target);
}
