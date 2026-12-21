using System.Linq;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private enum ScopedClipboardRefusal
    {
        None,
        ClipboardFormat,
        MultipleRows,
        Components,
        SourceShape,
        MultipleSelection,
        Location
    }

    private ScopedClipboardRefusal ScopedClipboardRootRefusal(EditableEstimateRow? anchor, bool ownedClipboard)
    {
        if (!ownedClipboard || ClipboardRows.Count == 0) return ScopedClipboardRefusal.ClipboardFormat;
        if (ClipboardRows.Count > PastedPositions.MaxRows) return ScopedClipboardRefusal.MultipleRows;
        if (ClipboardRows.Any(r=>r.Children is { Count: > 0 })) return ScopedClipboardRefusal.Components;
        if (ClipboardRows.Count>1 && !ClipboardOrdinaryBundle) return ScopedClipboardRefusal.SourceShape;
        if (EstimateGrid.SelectedItems.Count > 1) return ScopedClipboardRefusal.MultipleSelection;
        return CanStartScopedClipboardRoot(anchor) ? ScopedClipboardRefusal.None : ScopedClipboardRefusal.Location;
    }

    private static string ScopedClipboardRootRefusalMessage(ScopedClipboardRefusal refusal, int copiedCount) => refusal switch
    {
        ScopedClipboardRefusal.ClipboardFormat =>
            "Формат буфера обмена не поддерживается. Скопируйте обычные строки в смете (Ctrl+C).",
        ScopedClipboardRefusal.MultipleRows =>
            $"Скопировано строк: {copiedCount}. За раз можно вставить до {PastedPositions.MaxRows} обычных строк.",
        ScopedClipboardRefusal.Components =>
            "Строка содержит комплектующие. Пакет с комплектующими пока не поддерживается, ничего не вставлено.",
        ScopedClipboardRefusal.SourceShape =>
            "Скопируйте отдельные обычные позиции без комплектующих, а не заголовок раздела или группу.",
        ScopedClipboardRefusal.MultipleSelection =>
            "Выделено несколько строк. Для вставки выберите одну обычную строку.",
        _ => "Неподходящее место вставки: выберите одну обычную строку КП в подходящем разделе."
    };

    private string ScopedClipboardPasteRefusal()
    {
        var selected = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        if (selected.Length > 1)
            return ScopedClipboardRootRefusalMessage(ScopedClipboardRefusal.MultipleSelection, ClipboardRows.Count);
        var anchor = EstimateGrid.SelectedItem as EditableEstimateRow;
        if (selected.Length != 1 || anchor is null || !ReferenceEquals(selected[0], anchor))
            return "Выберите одну актуальную строку для вставки.";
        if (!CommandSelectionCurrent(selected))
            return "Выбери актуальную строку и заверши сохранение перед командой.";
        var clipboard = ReadClipboardMenuAvailability();
        if (clipboard.Kind == ClipboardMenuKind.InternalHint)
        {
            var refusal = ScopedClipboardRootRefusal(anchor, ClipboardIsOurs);
            return refusal == ScopedClipboardRefusal.None
                ? "Вставка сейчас недоступна: завершите редактирование или дождитесь сверки сметы."
                : ScopedClipboardRootRefusalMessage(refusal, ClipboardRows.Count);
        }
        var cell = ContextMenuTarget.KeyboardCell(EstimateGrid);
        if (!cell.IsValid || cell.Item is not EditableEstimateRow target || !ReferenceEquals(target, anchor))
            return "Неподходящее место вставки: выберите ячейку в обычной строке сметы.";
        if (!CanPasteScopedNumber(anchor, Field(cell.Column)))
            return "Неподходящее место вставки: выберите ячейку количества, цены, закупки или работы " +
                "в доступной строке. В S-01 из Excel вставляется только числовой столбец.";
        return "Вставка сейчас недоступна: завершите редактирование или дождитесь сверки сметы.";
    }

    private string ScopedClipboardPasteHint(ClipboardMenuAvailability clipboard, EditableEstimateRow? selected)
    {
        if (clipboard.Kind != ClipboardMenuKind.InternalHint)
            return "В S-01 из Excel вставляется только числовой столбец — в ячейку количества, цены, закупки " +
                "или работы обычной строки.";
        var refusal = ScopedClipboardRootRefusal(selected, ClipboardIsOurs);
        return refusal == ScopedClipboardRefusal.None
            ? "Для вставки выберите одну обычную строку и ячейку в подходящем разделе."
            : ScopedClipboardRootRefusalMessage(refusal, ClipboardRows.Count);
    }

    private bool CanStartScopedClipboardInsert(EditableEstimateRow? anchor, CopiedRow? row) =>
        anchor is { IsVirtual:false, IsSystem:false, IsSub:false, IsAreaSummary:false } && !anchor.Source.OutOfKp &&
        row is not null && row.Children is not { Count:>0 } &&
        ReferenceEquals(EstimateGrid.CurrentItem,anchor) && CanStartScopedPositionInsert(anchor) &&
        _scopedPositionInsertOriginals?.TryGetValue(anchor.Source.SystemId,out var section)==true && section.RequiresProtectedIdentity;

    private bool CanStartScopedClipboardRoot(EditableEstimateRow? anchor) =>
        ClipboardRows.Count is >0 and <=PastedPositions.MaxRows && (ClipboardRows.Count==1 || ClipboardOrdinaryBundle) && ClipboardRows.All(r=>r.Children is not {Count:>0}) &&
        CanStartScopedClipboardInsert(anchor,ClipboardRows[0]);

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

    private async Task InsertScopedClipboardRootAsync(EditableEstimateRow anchor, CopiedRow row, string caption, CopiedRow[]? bundle=null,uint? sequence=null)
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
        bool BeforeAdmission() => SameOwner() && (sequence is null || sequence==ClipboardSequenceAtCopy && sequence==ClipboardMenuMetadata.Sequence) && !snapshot.Locked && !_serverConflict &&
            _publishedEstimateRevision==_serverRevision && _visibleEstimateMode=="estimate" && !_inlineStagesOn &&
            EstimateWriteStateCurrent() && ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind)==true;
        try
        {
            if (!BeforeAdmission()) return;
            if (!await Task.Run(() => bundle is null ? SqlRootPositionInsertCommand.SupportsClipboardRoot(section,row,anchorId) :
                SqlRootPositionInsertCommand.SupportsClipboardBatch(section,bundle,anchorId)))
                throw new SqlWriteDependencyException("Неподходящее место вставки: эта строка или порядок раздела не поддерживаются в S-01.");
            if (!BeforeAdmission()) return;
            long[] catalog=bundle is null ? [await SqlRootPositionInsertCommand.CaptureClipboardCatalogAsync(cs,nonce,row,cursor)] :
                await SqlRootPositionInsertCommand.CaptureClipboardBatchCatalogAsync(cs,nonce,bundle,cursor);
            if (!BeforeAdmission()) return;
            var prepared=await Task.Run(() =>
            {
                var command=bundle is null ? SqlRootPositionInsertCommand.CreateOwnedClipboardRoot(nonce,section,row,catalog[0],anchorId,Guid.NewGuid(),owner) :
                    SqlRootPositionInsertCommand.CreateOwnedClipboardBatch(nonce,section,bundle,catalog,anchorId,Guid.NewGuid(),owner);
                return SqlWriteExecutor.Prepare(command.Intent,command);
            });
            if (!BeforeAdmission()) return;
            await SubmitScopedEstimateAsync(prepared,caption,"root_position_creation",row.Name,
                ownerBeforeAdmission:BeforeAdmission);
        }
        catch (Exception ex) { if (SameOwner()) SetStatus(ex.Message,true); }
    }
}
