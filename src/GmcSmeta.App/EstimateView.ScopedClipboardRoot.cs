using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool CanStartScopedClipboardInsert(EditableEstimateRow? anchor, CopiedRow? row) =>
        anchor is { IsVirtual:false, IsSystem:false, IsSub:false, IsAreaSummary:false } && !anchor.Source.OutOfKp &&
        row is not null && row.Children is not { Count:>0 } &&
        ReferenceEquals(EstimateGrid.CurrentItem,anchor) && CanStartScopedPositionInsert(anchor) &&
        _scopedPositionInsertOriginals?.TryGetValue(anchor.Source.SystemId,out var section)==true && section.RequiresProtectedIdentity;

    private bool CanStartScopedClipboardRoot(EditableEstimateRow? anchor) =>
        ClipboardRows.Count==1 && CanStartScopedClipboardInsert(anchor,ClipboardRows[0]);

    private bool CanStartScopedDuplicateRoot(EditableEstimateRow? anchor, CopiedRow? row) =>
        CanStartScopedClipboardInsert(anchor,row);

    private async Task DuplicateScopedRootAsync()
    {
        if (_estimate is not { Locked:false } snapshot || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { IsPartial:false } || _scopedPositionInsertOriginals is null) return;
        var visit=_scopedEstimateVisit;
        var selected=EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var anchor=EstimateGrid.SelectedItem as EditableEstimateRow;
        var source=anchor?.Source;
        if (selected.Length!=1 || anchor is null || !ReferenceEquals(selected[0],anchor))
        {
            SetStatus("В S-01 доступна копия одной обычной строки без комплектующих.",true);
            return;
        }
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid)) return;
        if (!ReferenceEquals(snapshot,_estimate) || nonce!=_scopedReadNonce || visit!=_scopedEstimateVisit ||
            !ReferenceEquals(EstimateGrid.SelectedItem,anchor) || EstimateGrid.SelectedItems.Count!=1 ||
            !ReferenceEquals(anchor.Source,source) || !CommandSelectionCurrent([anchor]))
        {
            SetStatus("Смета или выделение изменились. Повторите копирование строки.",true);
            return;
        }
        var picked=BuildClipboardFromSelection();
        if (picked.Count!=1 || !CanStartScopedDuplicateRoot(anchor,picked[0]))
        {
            SetStatus("В S-01 доступна копия одной обычной строки без комплектующих в подходящем разделе.",true);
            return;
        }
        // The same insertion core is used by Ctrl+V; duplicate never writes
        // the OS clipboard or replaces the internal copied-row set.
        await InsertScopedClipboardRootAsync(anchor,picked[0],"Копия строки");
    }

    private Task PasteScopedClipboardRootAsync(EditableEstimateRow anchor, CopiedRow row) =>
        InsertScopedClipboardRootAsync(anchor,row,"Вставка строки из буфера");

    private async Task InsertScopedClipboardRootAsync(EditableEstimateRow anchor, CopiedRow row, string caption)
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
            await SubmitScopedEstimateAsync(prepared,caption,"root_position_creation",row.Name,
                ownerBeforeAdmission:BeforeAdmission);
        }
        catch (Exception ex) { if (SameOwner()) SetStatus(ex.Message,true); }
    }
}
