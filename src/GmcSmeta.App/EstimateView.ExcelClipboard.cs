using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private const string ScopedExcelTablePasteHint =
        "Для таблицы Excel выберите заголовок раздела или одну обычную строку в открытом КП. Для числового столбца выберите доступную ячейку с числом.";

    private bool CanStartScopedExcelTablePaste(EditableEstimateRow? anchor) =>
        anchor is { IsVirtual: false, IsSub: false, IsAreaSummary: false,
            IsGroup: false, IsTypeHeader: false, Source.OutOfKp: false } &&
        ReferenceEquals(EstimateGrid.CurrentItem, anchor) && CanStartScopedPositionInsert(anchor) &&
        _scopedPositionInsertOriginals?.TryGetValue(anchor.Source.SystemId, out var section) == true &&
        section.RequiresProtectedIdentity;

    private async Task PasteScopedExcelTableAsync(string text, uint expectedSequence,
        EstimateDocument snapshot, EditableEstimateRow? anchor)
    {
        if (anchor is null || _scopedReadNonce is not { } nonce ||
            _scopedPositionInsertOriginals is not { } originals ||
            !originals.TryGetValue(anchor.Source.SystemId, out var section) ||
            _scopedCursor is not { IsPartial: false } cursor)
        {
            SetStatus(ScopedExcelTablePasteHint, true);
            return;
        }
        var anchorRow = anchor.Source;
        var visit = _scopedEstimateVisit;
        var owner = _scopedSession;
        var connection = _sqlConnectionString;
        var window = Window.GetWindow(this);
        long? after = anchor.IsSystem ? null : anchor.Id;
        // Submit itself marks a pending write before it checks the owner.
        // Recheck target and snapshot here, not the initial idle-queue guard.
        bool BeforeAdmission() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            expectedSequence != 0 && expectedSequence == ClipboardMenuMetadata.Sequence &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(originals, _scopedPositionInsertOriginals) && ReferenceEquals(window, Window.GetWindow(this)) &&
            ReferenceEquals(anchorRow, anchor.Source) && _scopedReadNonce == nonce && _sqlConnectionString == connection &&
            _scopedEstimateVisit == visit && _scopedSession == owner && _scopedStructureIdentity == section.Identity &&
            ReferenceEquals(EstimateGrid.CurrentItem, anchor) && ReferenceEquals(EstimateGrid.SelectedItem, anchor) &&
            CommandSelectionCurrent([anchor]) && !snapshot.Locked && !_serverConflict &&
            _publishedEstimateRevision == _serverRevision && _visibleEstimateMode == "estimate" && !_inlineStagesOn &&
            EstimateWriteStateCurrent() && ScopedOrderViewReady && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            _scopedFeedKinds?.Contains(SqlRootPositionInsertCommand.FixtureKind) == true;
        bool Current() => BeforeAdmission() && CanStartScopedExcelTablePaste(anchor);
        if (!Current()) { SetStatus(ScopedExcelTablePasteHint, true); return; }

        try
        {
            var display = ScopedPasteDisplay(BeforeAdmission, anchorRow.SystemId, projectBatchMoney: true);
            // Excel supplies immutable text, never an internal copied-row or
            // family marker. Parse every cell before any writer is prepared.
            var (table, copies) = await Task.Run(() =>
            {
                var parsed = PastedPositions.Parse(text);
                return (parsed, PastedPositions.AsOrdinaryCopyRows(parsed));
            });
            if (!Current())
            {
                SetStatus("КП или буфер изменились. Скопируйте таблицу и повторите вставку.", true);
                return;
            }
            if (!await Task.Run(() => SqlRootPositionInsertCommand.SupportsExcelClipboardTable(section, copies, after)))
            {
                SetStatus("Таблица не помещается в одну операцию или порядок раздела изменился.", true);
                return;
            }
            if (!Current()) return;
            var catalog = await SqlRootPositionInsertCommand.CaptureClipboardBatchCatalogAsync(connection, nonce, copies, cursor, allowMissing: true);
            if (!Current()) return;
            var prepared = await Task.Run(() =>
            {
                var command = SqlRootPositionInsertCommand.CreateOwnedExcelClipboardTable(nonce, section, copies,
                    catalog, after, Guid.NewGuid(), owner);
                display.Prepare(copies, command.RootBeforeInsertion);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            if (!Current()) return;
            var destination = anchor.IsSystem ? "в конец раздела" : $"после строки «{anchorRow.Name}»";
            var preview = $"Из буфера обмена, {destination}";
            if (catalog.Contains(0)) preview += ". Новые наименования будут добавлены в справочник.";
            if (!ConfirmExcelPaste(table, section.Name, preview)) return;
            if (!Current())
            {
                SetStatus("КП или буфер изменились после предпросмотра. Вставка отменена.", true);
                return;
            }

            await SubmitScopedEstimateAsync(prepared, $"Вставка строк из Excel: {copies.Length}",
                "root_position_creation", copies[0].Name, ownerBeforeAdmission: BeforeAdmission,
                displayAccepted: display.Begin, cellOutcome: display.Settle);
        }
        catch (Exception ex) { if (Current()) SetStatus("Вставка Excel: " + ex.Message, true); }
    }
}
