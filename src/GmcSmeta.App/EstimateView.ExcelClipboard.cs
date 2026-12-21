using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private const string ScopedExcelTablePasteHint =
        "Для таблицы Excel выберите одну обычную строку в открытом КП. Для числового столбца выберите доступную ячейку с числом.";

    private bool CanStartScopedExcelTablePaste(EditableEstimateRow? anchor) =>
        anchor is { IsVirtual: false, IsSystem: false, IsSub: false, IsAreaSummary: false,
            IsGroup: false, IsTypeHeader: false, Source.OutOfKp: false } &&
        ReferenceEquals(EstimateGrid.CurrentItem, anchor) && CanStartScopedPositionInsert(anchor) &&
        _scopedPositionInsertOriginals?.TryGetValue(anchor.Source.SystemId, out var section) == true &&
        section.RequiresProtectedIdentity;

    private async Task PasteScopedExcelTableAsync(string text, uint expectedSequence,
        EstimateDocument snapshot, EditableEstimateRow? anchor)
    {
        if (anchor is null || _scopedReadNonce is not { } nonce ||
            _scopedPositionInsertOriginals?.TryGetValue(anchor.Source.SystemId, out var section) != true ||
            _scopedCursor is not { IsPartial: false } cursor)
        {
            SetStatus(ScopedExcelTablePasteHint, true);
            return;
        }
        var anchorRow = anchor.Source;
        var visit = _scopedEstimateVisit;
        var owner = _scopedSession;
        bool Current() => expectedSequence != 0 && expectedSequence == ClipboardMenuMetadata.Sequence &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(anchorRow, anchor.Source) && _scopedReadNonce == nonce &&
            _scopedEstimateVisit == visit && _scopedSession == owner && CanStartScopedExcelTablePaste(anchor);
        if (!Current()) { SetStatus(ScopedExcelTablePasteHint, true); return; }

        try
        {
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
            if (!(copies.Length == 1
                ? SqlRootPositionInsertCommand.SupportsClipboardRoot(section, copies[0], anchor.Id)
                : SqlRootPositionInsertCommand.SupportsClipboardBatch(section, copies, anchor.Id)))
            {
                SetStatus("Таблица не помещается в одну операцию или порядок раздела изменился.", true);
                return;
            }
            if (!ConfirmExcelPaste(table, section.Name, $"Из буфера обмена, после строки «{anchorRow.Name}»")) return;
            if (!Current())
            {
                SetStatus("КП или буфер изменились после предпросмотра. Вставка отменена.", true);
                return;
            }

            // Shared owned insert preserves both prices and notes, writes one
            // protected packet, and uses the existing own-only Undo/Redo.
            await InsertScopedClipboardRootAsync(anchor, copies[0], $"Вставка строк из Excel: {copies.Length}",
                copies.Length == 1 ? null : copies, duplicateSelectionCurrent: Current);
        }
        catch (Exception ex) { if (Current()) SetStatus("Вставка Excel: " + ex.Message, true); }
    }
}
