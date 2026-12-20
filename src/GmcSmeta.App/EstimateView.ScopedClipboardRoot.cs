using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CanStartScopedClipboardRoot(EditableEstimateRow? anchor) =>
        anchor is { IsVirtual:false, IsSystem:false, IsSub:false, IsAreaSummary:false } && !anchor.Source.OutOfKp &&
        ClipboardRows.Count==1 && ClipboardRows[0].Children is not { Count:>0 } &&
        ReferenceEquals(EstimateGrid.CurrentItem,anchor) && CanStartScopedPositionInsert(anchor) &&
        _scopedPositionInsertOriginals?.TryGetValue(anchor.Source.SystemId,out var section)==true && section.RequiresProtectedIdentity;

    private async Task PasteScopedClipboardRootAsync(EditableEstimateRow anchor, CopiedRow row)
    {
        if (_estimate is not { } snapshot || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial:false } cursor || _scopedPositionInsertOriginals is not { } originals ||
            !originals.TryGetValue(anchor.Source.SystemId,out var section)) return;
        var source=anchor.Source;
        var anchorId=(long)anchor.Id;
        var owner=_scopedSession;
        var visit=_scopedEstimateVisit;
        var cs=_sqlConnectionString;
        var window=Window.GetWindow(this);
        bool SameOwner() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            ReferenceEquals(snapshot,_estimate) && ReferenceEquals(originals,_scopedPositionInsertOriginals) &&
            visit==_scopedEstimateVisit && _scopedReadNonce==nonce && _scopedSession==owner && _sqlConnectionString==cs &&
            ReferenceEquals(window,Window.GetWindow(this)) && _scopedStructureIdentity==section.Identity &&
            _scopedCursor?.IsCompletedContinuationOf(cursor)==true && ReferenceEquals(anchor.Source,source) &&
            ReferenceEquals(EstimateGrid.CurrentItem,anchor) && ReferenceEquals(EstimateGrid.SelectedItem,anchor) &&
            EstimateGrid.SelectedItems.Count==1 && CommandSelectionCurrent([anchor]);
        bool BeforeAdmission() => SameOwner() && !snapshot.Locked && !_serverConflict &&
            _publishedEstimateRevision==_serverRevision && _visibleEstimateMode=="estimate" && !_inlineStagesOn &&
            EstimateWriteStateCurrent() && ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind)==true;
        try
        {
            if (!BeforeAdmission()) return;
            if (!await Task.Run(() => SqlRootPositionInsertCommand.SupportsClipboardRoot(section,row,anchorId)))
                throw new SqlWriteDependencyException("Эта строка или порядок раздела пока не поддерживаются вставкой в S-01.");
            if (!BeforeAdmission()) return;
            var catalogId=await SqlRootPositionInsertCommand.CaptureClipboardCatalogAsync(cs,nonce,row,cursor);
            if (!BeforeAdmission()) return;
            var prepared=await Task.Run(() =>
            {
                var command=SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(nonce,section,row,catalogId,anchorId,Guid.NewGuid(),owner);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            });
            if (!BeforeAdmission()) return;
            await SubmitScopedEstimateAsync(prepared,"Вставка строки из буфера","root_position_creation",row.Name,
                ownerBeforeAdmission:BeforeAdmission);
        }
        catch (Exception ex) { if (SameOwner()) SetStatus(ex.Message,true); }
    }
}
