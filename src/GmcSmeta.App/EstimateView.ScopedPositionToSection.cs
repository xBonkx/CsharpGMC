using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CanStartScopedPositionToSection(IReadOnlyList<EditableEstimateRow> selection)
    {
        if(selection.Count==0 || _estimate is not { } current || current.MoneyFromStages ||
            _scopedSystemCreateOriginal is not { } original || original.Identity!=_scopedStructureIdentity ||
            _scopedFeedKinds?.Contains(SqlPositionToSectionCommand.FixtureKind)!=true ||
            !ScopedStructureContextReady(current) || !ScopedOrderViewReady || HasNestedCacheActivity)
            return false;
        var sourceSystem=selection[0].Source.SystemId;
        if(selection.Count>SqlPositionToSectionCommand.MaxSelection(original) ||
            SqlPositionToSectionCommand.LegacySectionAnchor(original.Sections,sourceSystem) is null ||
            !CommandSelectionCurrent(selection) ||
            !selection.Any(r=>ReferenceEquals(EstimateGrid.SelectedItem,r)) ||
            !selection.Any(r=>ReferenceEquals(EstimateGrid.CurrentItem,r)) ||
            current.NativePositionOrders is not { } orders || orders.Count!=current.Positions ||
            selection.Any(row=>row is not {IsVirtual:false,IsSystem:false,IsSub:false,IsAreaSummary:false,IsGroup:false,IsTypeHeader:false}
                || row.Source.SystemId!=sourceSystem || row.Source.ParentPositionId is not null || row.Source.OutOfKp
                || string.IsNullOrWhiteSpace(row.Name) || row.Name.Length>255))
            return false;
        var ids=selection.Select(row=>(long)row.Id).ToHashSet();
        return ids.Count==selection.Count && !orders.Values.Any(r=>r.ParentId is { } parent && ids.Contains(parent)
            || r.StageSource is { } stage && ids.Contains(stage));
    }

    private async Task PromoteScopedPositionAsync()
    {
        var selection=EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if(!CanStartScopedPositionToSection(selection) || _estimate is not { } document ||
            _scopedSystemCreateOriginal is not { } original || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not {IsPartial:false} shown) return;
        var sources=selection.Select(row=>row.Source).ToArray();
        var selected=selection.Select((row,i)=>(Id:(long)row.Id,Name:sources[i].Name)).ToArray();
        var visit=_scopedEstimateVisit; var owner=_scopedSession;
        var connection=_sqlConnectionString; var window=Window.GetWindow(this);
        bool BeforeAdmission() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            ReferenceEquals(window,Window.GetWindow(this)) && ReferenceEquals(document,_estimate) &&
            visit==_scopedEstimateVisit && owner==_scopedSession && _scopedReadNonce==nonce && _sqlConnectionString==connection &&
            _scopedCursor?.IsCompletedContinuationOf(shown)==true && ReferenceEquals(original,_scopedSystemCreateOriginal) &&
            original.Identity==_scopedStructureIdentity && !document.Locked && !_inlineStagesOn &&
            !_serverConflict && _serverRevision==_publishedEstimateRevision && ScopedOrderViewReady &&
            EstimateWriteStateCurrent() && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlPositionToSectionCommand.FixtureKind)==true &&
            !selection.Where((row,i)=>!ReferenceEquals(row.Source,sources[i])).Any() &&
            CanStartScopedPositionToSection(selection);
        if(!GridEditInteraction.TryCommitEditor(EstimateGrid) || !BeforeAdmission()) return;
        var label=selected.Length==1 ? "Превратить в раздел" : "Превратить в разделы";
        var question=selected.Length==1 ? $"Создать раздел «{selected[0].Name}» и перенести в него выбранную позицию?" :
            $"Создать отдельный раздел для каждой выбранной позиции ({selected.Length})?";
        if(MessageBox.Show(window,question,label,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes ||
            !BeforeAdmission()) return;
        try
        {
            var command=await SqlPositionToSectionCommand.CaptureAsync(connection,nonce,shown,original,document,selected,owner,Guid.NewGuid());
            if(!BeforeAdmission()) return;
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent,command),
                label,SqlPositionToSectionCommand.Field,selected.Length==1 ? selected[0].Name : $"Позиций: {selected.Length}",ownerBeforeAdmission:BeforeAdmission);
        }
        catch(Exception ex) { if(BeforeAdmission()) SetStatus(ex.Message,true); }
    }

    private async Task<bool> TryRunScopedPositionToSectionHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous)
    {
        if(previous.Command.Adapter is not SqlPositionToSectionCommand promote) return false;
        if(!ScopedHistoryReady(undo) || _estimate is not { } document || !ScopedStructureContextReady(document) ||
            _scopedReadNonce is not { } nonce || _scopedCursor is not {IsPartial:false} shown || undo==promote.IsUndo)
            throw new SqlWriteDependencyException("Изменилась смета или история преобразования.");
        var window=Window.GetWindow(this); var connection=_sqlConnectionString;
        var visit=_scopedEstimateVisit; var owner=_scopedSession; var stack=undo?_scopedUndo:_scopedRedo;
        bool SameHistory() => !_detached && IsLoaded && IsEnabled && IsVisible && EstimateTablePanel.IsVisible &&
            ReferenceEquals(window,Window.GetWindow(this)) && ReferenceEquals(document,_estimate) &&
            visit==_scopedEstimateVisit && owner==_scopedSession && nonce==_scopedReadNonce && connection==_sqlConnectionString &&
            _scopedCursor?.IsCompletedContinuationOf(shown)==true && !_serverConflict &&
            _publishedEstimateRevision==_serverRevision && !_inlineStagesOn && EstimateWriteStateCurrent() &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && stack.Count>0 &&
            _scopedFeedKinds?.Contains(SqlPositionToSectionCommand.FixtureKind)==true &&
            ReferenceEquals(stack[^1].Command,previous.Command) && ReferenceEquals(stack[^1].Result,previous.Result);
        var ids=await promote.ResolveAsync(connection,owner,previous.Result,shown);
        if(!SameHistory() || !ScopedHistoryReady(undo))
            throw new SqlWriteDependencyException("Изменилась смета или история преобразования.");
        var command=promote.CreateInverse(owner,previous.Result,Guid.NewGuid(),ids);
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent,command),
            undo?"Отмена преобразования в раздел":"Повтор преобразования в раздел",SqlPositionToSectionCommand.Field,"",
            undo?-1:1,ownerBeforeAdmission:SameHistory);
        return true;
    }
}
