using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private Action? _clearScopedDiscountDisplay;

    private bool CanShowScopedPriceDiscount => OrdinaryEstimateMoneyOwner && CanShowPendingInsert &&
        _visibleEstimateMode == "estimate" && EstimateTablePanel.IsVisible &&
        _scopedCellBurst is null && !_cellMoneyPreviewActive && _clearScopedDiscountDisplay is null &&
        !HasActiveEstimateEdit() && !HasNestedCacheActivity;

    private (Action Begin, Action<PendingCellOutcome> Complete) ScopedPriceDiscountDisplay(EstimateDocument source,
        SqlFinancialGraphCommand.DiscountPriceDisplay? projection, Func<bool> owner) =>
        ScopedDocumentMoneyDisplay(source, projection?.Money, owner, row =>
        {
            var section = projection!.Money.Rows[row.SortKey];
            return section.IsSystem && section.SystemId == row.Source.SystemId ? section.Amount : null;
        }, projection?.Prices);

    // One lifecycle for confirmed-base financial projections. Structural commands
    // supply only a changed existing section; draft rows never acquire real IDs.
    private (Action Begin, Action<PendingCellOutcome> Complete) ScopedDocumentMoneyDisplay(EstimateDocument source,
        EstimateDocument? money, Func<bool> owner, Func<EditableEstimateRow, decimal?> sectionAmount,
        IReadOnlyDictionary<int, decimal>? prices = null)
    {
        var tokens = new Dictionary<DataGridRow, (EditableEstimateRow Row, Action<PendingCellOutcome> Settle)>();
        var confirmed = false;
        bool active = false;
        void Paint(DataGridRow container)
        {
            if (tokens.TryGetValue(container, out var previous))
            {
                if (ReferenceEquals(previous.Row, container.Item)) return;
                tokens.Remove(container);
                NotifyPendingCellOutcome(previous.Settle, PendingCellOutcome.Rejected);
            }
            if (!active || money is null || container.Item is not EditableEstimateRow row || row.IsVirtual || !owner() ||
                row.SortKey < 0 || row.SortKey >= source.Rows.Count || row.Source != source.Rows[row.SortKey]) return;
            if (row.IsSystem)
            {
                if (sectionAmount(row) is not decimal amount || amount == row.Source.Amount) return;
                tokens.Add(container, (row, outcome => { if (outcome != PendingCellOutcome.Confirmed) row.SetEditAmountPreview(false); }));
                row.SetEditAmountPreview(false, amount);
            }
            else if (prices is not null && prices.TryGetValue(row.Id, out var price))
            {
                var token = row.BeginPricePreview(price == 0m ? "—" : EstimateVisualPolicy.Money(price), price);
                // A notification can synchronously hide the tab or recycle this row.
                if (!active || !owner() || !ReferenceEquals(row, container.Item) || !tokens.TryAdd(container, (row, token)))
                { NotifyPendingCellOutcome(token, PendingCellOutcome.Rejected); return; }
                if (confirmed) NotifyPendingCellOutcome(token, PendingCellOutcome.Confirmed);
            }
        }
        void Loading(object? sender, DataGridRowEventArgs e) => Paint(e.Row);
        void Unloading(object? sender, DataGridRowEventArgs e)
        {
            if (tokens.Remove(e.Row, out var old)) NotifyPendingCellOutcome(old.Settle, PendingCellOutcome.Rejected);
        }
        void Clear()
        {
            if (!active) return;
            active = false;
            _clearScopedDiscountDisplay = null;
            EstimateGrid.LoadingRow -= Loading;
            EstimateGrid.UnloadingRow -= Unloading;
            EstimateTablePanel.IsVisibleChanged -= VisibilityChanged;
            Unloaded -= Detached;
            foreach (var token in tokens.Values) NotifyPendingCellOutcome(token.Settle, PendingCellOutcome.Rejected);
            tokens.Clear();
        }
        void Withdraw()
        {
            if (!active) return;
            Clear();
            if (!_detached && IsLoaded && ReferenceEquals(source, _estimate)) PublishEstimateMoney(source);
        }
        void Detached(object? sender, RoutedEventArgs e) => Withdraw();
        void VisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
        {
            if (!EstimateTablePanel.IsVisible) Withdraw();
        }
        void Begin()
        {
            if (money is null || !owner() || !CanShowScopedPriceDiscount) return;
            active = true;
            _clearScopedDiscountDisplay = Clear;
            EstimateGrid.LoadingRow += Loading;
            EstimateGrid.UnloadingRow += Unloading;
            EstimateTablePanel.IsVisibleChanged += VisibilityChanged;
            Unloaded += Detached;
            // Do not enumerate Items or touch thousands of off-screen WPF models.
            // Recycling drops the old token; scrolling binds the correct new one.
            foreach (var container in GridViewportOffsets.RealizedRows(EstimateGrid).ToArray())
                Paint(container);
            if (!active || !owner()) return;
            PublishEstimateMoney(money);
            SourceCheckChip.Visibility = Visibility.Collapsed;
            TotalCaption.Text += " (предварительно)";
            TotalsSummary.Text += " · Сверка с SQL Server…";
        }
        void Complete(PendingCellOutcome outcome)
        {
            if (outcome != PendingCellOutcome.Confirmed) { Withdraw(); return; }
            confirmed = true;
            foreach (var token in tokens.Values.ToArray()) NotifyPendingCellOutcome(token.Settle, outcome);
            // Keep future realized rows on the same display until authoritative readback.
        }
        return (Begin, Complete);
    }
}
