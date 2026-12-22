using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private EditableEstimateRow? _scopedGroupPricePreview;
    private readonly HashSet<EditableEstimateRow> _scopedColorPreviewRows = new(ReferenceEqualityComparer.Instance);

    private static bool IsScopedGroupPreviewPrice(string field) => field is "price" or "purchase_price" or "work_price";

    private Action<PendingCellOutcome>? BeginScopedPricePreview(EditableEstimateRow row, string field, string input,
        decimal? preparedPrice = null, decimal? groupAmount = null)
    {
        bool RowCurrent() => row.IsGroup ? EstimateGrid.Items.Contains(row) : _rows.Contains(row);
        if (field is not ("price" or "purchase_price" or "work_price" or "qty") ||
            row.IsVirtual && !row.IsGroup || row.IsGroup && !IsScopedGroupPreviewPrice(field) || row.IsSystem || row.IsSub ||
            _detached || !EstimateTablePanel.IsVisible || !RowCurrent() ||
            SqlServerDatabase.ValidateCellInput(field, input, out _, out _, out var value) is not null)
            return null;

        var visit = _scopedEstimateVisit;
        var document = _estimate;
        if (row.IsGroup) _scopedGroupPricePreview = row;
        // The SQL writer uses FLOAT; project the same native round trip as
        // the reader only for an ordinary root with independent quantities.
        decimal? native = !row.IsGroup && !row.IsAreaSummary && value.HasValue
            ? Money.FromDouble((double)value.Value) : null;
        var text = field == "qty" ? EstimateVisualPolicy.Quantity(preparedPrice ?? value ?? 0m) :
            preparedPrice is decimal common ? EstimateVisualPolicy.Money(common)
            : value is > 0m ? EstimateVisualPolicy.Money(value) : "—";
        // The authoritative sale column renders its formatted zero as a dash;
        // keep the unrounded native decimal for the independent row amount below.
        if (field is ("price" or "work_price") && preparedPrice.HasValue && text == EstimateVisualPolicy.Money(0m)) text = "—";
        var complete = row.BeginNumericPreview(field, text, native);
        // Expanded members bind their own rows. Mark those same bounded originals
        // too, without enumerating the grid or treating a preview as a receipt.
        var rows = _rows;
        var members = preparedPrice.HasValue && row.IsGroup && field is ("purchase_price" or "price")
            ? row.GroupMemberIds.Select(id => RowViewIndex.ByPositionId[(int)id].BeginNumericPreview(field, text, preparedPrice)).ToArray()
            : null;
        if (groupAmount.HasValue) row.SetEditAmountPreview(false, groupAmount);
        return outcome =>
        {
            if (visit != _scopedEstimateVisit || !ReferenceEquals(document, _estimate)) return;
            if (RowCurrent())
            {
                complete(outcome);
                if (groupAmount.HasValue && outcome != PendingCellOutcome.Confirmed)
                    row.SetEditAmountPreview(outcome == PendingCellOutcome.Uncertain);
            }
            if (members is not null && ReferenceEquals(rows, _rows))
                foreach (var settle in members) NotifyPendingCellOutcome(settle, outcome);
        };
    }

    private Action? _clearPreparedPurchasePreview;
    private Action<PendingCellOutcome> BeginPreparedPurchasePreview(EditableEstimateRow header, ScopedCellBurst burst, decimal price)
    {
        _clearPreparedPurchasePreview?.Invoke();
        var pair = burst.PurchasePair!;
        var visit = _scopedEstimateVisit;
        var rows = _rows;
        var text = EstimateVisualPolicy.Money(price);
        var active = true;
        var confirmed = false;
        var painted = new Dictionary<DataGridRow,(EditableEstimateRow Item, Action<PendingCellOutcome> Settle)>();
        bool Current() => active && visit == _scopedEstimateVisit && !_detached && !_serverConflict &&
            ReferenceEquals(rows,_rows) && ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(burst.Document,_estimate) &&
            ReferenceEquals(burst.Cursor,_scopedCursor) && _temporaryGroupMode == EstimateGroups.Same && EstimateTablePanel.IsVisible;
        void Remove(DataGridRow container)
        {
            if (painted.Remove(container,out var old)) NotifyPendingCellOutcome(old.Settle,PendingCellOutcome.Rejected);
        }
        void Paint(DataGridRow container)
        {
            if (painted.TryGetValue(container,out var old) && ReferenceEquals(old.Item,container.Item)) return;
            Remove(container);
            if (!Current() || container.Item is not EditableEstimateRow item) return;
            if (item.IsGroup)
            {
                if (item.GroupKey != pair.Key || !item.GroupMemberIds.SequenceEqual(pair.Members)) return;
                _scopedGroupPricePreview = item;
            }
            else if (item.IsVirtual || item.IsSub || item.IsSystem || item.IsAreaSummary || item.OutOfKp ||
                !pair.Members.Contains(item.Id) || !RowViewIndex.ByPositionId.TryGetValue(item.Id,out var own) ||
                !ReferenceEquals(own,item)) return;
            var settle = item.BeginNumericPreview("purchase_price",text,price);
            if (!Current() || !ReferenceEquals(container.Item,item) || !painted.TryAdd(container,(item,settle)))
                NotifyPendingCellOutcome(settle,PendingCellOutcome.Rejected);
            else if (confirmed) NotifyPendingCellOutcome(settle,PendingCellOutcome.Confirmed);
        }
        void Loading(object? sender, DataGridRowEventArgs e) => Paint(e.Row);
        void Unloading(object? sender, DataGridRowEventArgs e) => Remove(e.Row);
        void Clear()
        {
            if (!active) return;
            active = false;
            _clearPreparedPurchasePreview = null;
            var group = _scopedGroupPricePreview;
            _scopedGroupPricePreview = null;
            EstimateGrid.LoadingRow -= Loading;
            EstimateGrid.UnloadingRow -= Unloading;
            foreach (var old in painted.Values.ToArray()) NotifyPendingCellOutcome(old.Settle,PendingCellOutcome.Rejected);
            painted.Clear();
            group?.SetEditAmountPreview(false);
        }
        _clearPreparedPurchasePreview = Clear;
        _scopedGroupPricePreview = header;
        EstimateGrid.LoadingRow += Loading;
        EstimateGrid.UnloadingRow += Unloading;
        foreach (var container in GridViewportOffsets.RealizedRows(EstimateGrid).ToArray()) Paint(container);
        return outcome =>
        {
            if (outcome != PendingCellOutcome.Confirmed || !Current()) { Clear(); return; }
            confirmed = true;
            foreach (var old in painted.Values.ToArray()) NotifyPendingCellOutcome(old.Settle,outcome);
        };
    }

    private Task SubmitScopedGroupedPriceAsync(SqlWritePreparedCommand prepared, EditableEstimateRow row,
        IReadOnlyList<long> ids, string field, string input, Func<bool>? ownerBeforeAdmission, decimal? groupAmount = null)
    {
        var document = _estimate;
        var metadata = _doc;
        var cursor = _scopedCursor;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        var key = row.GroupKey;
        bool OwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled && EstimateTablePanel.IsVisible &&
            _visibleEstimateMode == "estimate" && visit == _scopedEstimateVisit && session == _scopedSession &&
            nonce == _scopedReadNonce && connection == _sqlConnectionString && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(metadata, _doc) &&
            EstimateGrid.Items.Contains(row) && row.GroupKey == key && row.GroupMemberIds.SequenceEqual(ids);
        Action<PendingCellOutcome>? preview = null;
        return SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input,
            ownerBeforeAdmission: () => (ownerBeforeAdmission?.Invoke() ?? true) && OwnerCurrent() && ScopedIdentityHandoffReady(),
            cellOutcome: outcome =>
            {
                NotifyPendingCellOutcome(preview, outcome);
                if (groupAmount.HasValue && outcome == PendingCellOutcome.Rejected &&
                    visit == _scopedEstimateVisit && ReferenceEquals(document, _estimate) && EstimateGrid.Items.Contains(row))
                    row.SetEditAmountPreview(false);
            },
            displayAccepted: () =>
            {
                if (!OwnerCurrent()) return;
                preview = BeginScopedPricePreview(row, field, input);
                if (groupAmount is decimal amount) row.SetEditAmountPreview(false, amount);
            });
    }

    private Task SubmitScopedColorPreviewAsync(SqlWritePreparedCommand prepared, EstimateDocument snapshot,
        IReadOnlyList<long> ids, string color)
    {
        var visit = _scopedEstimateVisit;
        var source = EstimateGrid.ItemsSource;
        var settle = new List<Action<PendingCellOutcome>>();
        bool OwnerCurrent() => !_detached && EstimateTablePanel.IsVisible &&
            visit == _scopedEstimateVisit && ReferenceEquals(snapshot, _estimate) &&
            ReferenceEquals(source, EstimateGrid.ItemsSource);
        void Paint()
        {
            if (!OwnerCurrent()) return;
            var targets = ids.ToHashSet();
            // The prepared command, rather than a live selection, supplies every exact target.
            var changes = prepared.Intent.Changes.Where(c => c.Target.Entity == SqlWriteEntity.Position &&
                c.Target.Field == "cost_color" && c.Desired.Value is null or string).ToDictionary(c => c.Target.Id,
                    c => RowColorPalette.Normalize(c.Desired.Value as string));
            if (!targets.SetEquals(changes.Keys)) return;
            ClearScopedColorPreviews();
            if (!OwnerCurrent()) return;
            var rows = EstimateGrid.Items.OfType<EditableEstimateRow>().ToArray();
            foreach (var row in rows)
            {
                if (!OwnerCurrent()) return;
                if (row.IsSystem || row.IsTypeHeader || row.IsPendingInsert) continue;
                string? value = null;
                if (row.IsGroup)
                {
                    if (row.GroupMemberIds.All(changes.ContainsKey))
                        value = RowColorPalette.Common(row.GroupMemberIds.Select(id => changes[id]));
                }
                else if (changes.TryGetValue(row.Id, out var own)) value = own;
                if (value is null) continue;
                _scopedColorPreviewRows.Add(row);
                settle.Add(row.BeginColorPreview(value));
            }
        }
        return SubmitScopedCellAsync(prepared, ids, "Цвет строк", "cost_color", color,
            cellOutcome: outcome =>
            {
                if (!OwnerCurrent()) return;
                foreach (var complete in settle) NotifyPendingCellOutcome(complete, outcome);
            }, displayAccepted: Paint);
    }

    private void ClearScopedEstimatePricePreviews()
    {
        _clearPreparedPurchasePreview?.Invoke();
        var group = _scopedGroupPricePreview;
        _scopedGroupPricePreview = null;
        group?.ClearPricePreview();
        group?.SetEditAmountPreview(false);
        foreach (var row in _rows) row.ClearPricePreview();
        ClearScopedColorPreviews();
    }

    private void ClearScopedColorPreviews()
    {
        var rows = _scopedColorPreviewRows.ToArray();
        _scopedColorPreviewRows.Clear();
        foreach (var row in rows) row.ClearColorPreview();
    }

    // Status publication cannot turn a successfully committed operation into a rejected write.
    private static void NotifyPendingCellOutcome(Action<PendingCellOutcome>? callback, PendingCellOutcome outcome)
    {
        try { callback?.Invoke(outcome); }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }
}
