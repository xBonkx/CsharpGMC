using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private Action? _clearScopedDiscountDisplay;
    private EstimateDocument? _paintedDiscountMoney;

    private bool CanShowScopedPriceDiscount => OrdinaryEstimateMoneyOwner && CanShowPendingInsert &&
        _visibleEstimateMode == "estimate" && EstimateTablePanel.IsVisible &&
        _scopedCellBurst is null && !_cellMoneyPreviewActive && _clearScopedDiscountDisplay is null &&
        !HasActiveEstimateEdit() && !HasNestedCacheActivity;

    private async Task<bool> TryRunSmrPriceDiscountHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous)
    {
        if (previous.Command.Adapter is not SqlFinancialGraphCommand {PriceDiscountSmrMode:not null} discount ||
            _estimate is not {} document || document.SmrMode!=discount.PriceDiscountSmrMode || !CanShowScopedPriceDiscount || !ScopedPriceDiscountReady(document) ||
            _scopedEstimateFinancial is not { } basis || _scopedCursor is not { } cursor ||
            Window.GetWindow(this) is not MainWindow shell || !shell.IsCurrentEstimatePage(_contractId,_objectId,this)) return false;
        var session=_scopedSession; var visit=_scopedEstimateVisit; var connection=_sqlConnectionString;
        var steps=undo ? _scopedUndo : _scopedRedo;
        bool ViewCurrent() => !_detached && IsLoaded && IsVisible && OrdinaryEstimateMoneyOwner &&
            EstimateTablePanel.IsVisible && _visibleEstimateMode=="estimate" && visit==_scopedEstimateVisit && session==_scopedSession &&
            _scopedReadNonce==discount.FixtureNonce && connection==_sqlConnectionString && ReferenceEquals(document,_estimate) &&
            ReferenceEquals(cursor,_scopedCursor) && ReferenceEquals(basis,_scopedEstimateFinancial) && ReferenceEquals(shell,Window.GetWindow(this)) &&
            shell.IsCurrentEstimatePage(_contractId,_objectId,this) && !_serverConflict && _publishedEstimateRevision==_serverRevision;
        bool Owner() => ViewCurrent() && steps.Count>0 && ReferenceEquals(steps[^1].Command,previous.Command) && ReferenceEquals(steps[^1].Result,previous.Result);
        var (prepared,projection)=await Task.Run(() =>
        {
            // The same protected inverse is submitted even when display proof is unavailable.
            var inverse=discount.CreateInverse(session,previous.Result,Guid.NewGuid());
            return (SqlWriteExecutor.Prepare(inverse.Intent,inverse),
                discount.MatchesReadback(basis.Original) ? inverse.PreviewEstimatePriceDiscount(document) : null);
        });
        if (!Owner() || !ScopedHistoryReady(undo)) throw new SqlWriteDependencyException("Контекст истории скидки изменился.");
        var display=ScopedPriceDiscountDisplay(document,projection,ViewCurrent);
        await SubmitScopedEstimateAsync(prepared,undo?"Отмена скидки на расценки":"Повтор скидки на расценки",
            "price","Скидка на расценки",undo?-1:1,ownerBeforeAdmission:Owner,displayAccepted:display.Begin,cellOutcome:display.Complete,
            discountImage:discount.PriceDiscountSmrMode is ("sum" or "pos" or "systems") ? projection : null,checkedInverseBasis:basis.Original);
        return true;
    }

    private (Action Begin, Action<PendingCellOutcome> Complete) ScopedPriceDiscountDisplay(EstimateDocument source,
        SqlFinancialGraphCommand.DiscountPriceDisplay? projection, Func<bool> owner) =>
        ScopedDocumentMoneyDisplay(source, projection?.Money, owner, row =>
        {
            var section = projection!.Money.Rows[row.SortKey];
            return section.IsSystem && section.SystemId == row.Source.SystemId ? section.Amount : null;
        }, projection?.Prices, projection?.WorkPrices);

    // One lifecycle for confirmed-base financial projections. Structural commands
    // supply only a changed existing section; draft rows never acquire real IDs.
    private (Action Begin, Action<PendingCellOutcome> Complete) ScopedDocumentMoneyDisplay(EstimateDocument source,
        EstimateDocument? money, Func<bool> owner, Func<EditableEstimateRow, decimal?> sectionAmount,
        IReadOnlyDictionary<int, decimal>? prices = null, IReadOnlyDictionary<int, decimal>? workPrices = null)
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
                var amount = sectionAmount(row);
                var note = prices is not null && money.SmrMode=="systems" && money.Rows[row.SortKey].Note!=row.Source.Note
                    ? money.Rows[row.SortKey].Note : null;
                if (amount==row.Source.Amount) amount=null;
                if (amount is null && note is null) return;
                tokens.Add(container,(row, outcome => { if (outcome!=PendingCellOutcome.Confirmed) row.SetSectionDiscountPreview(null,null); }));
                row.SetSectionDiscountPreview(amount,note);
            }
            else if (prices is not null)
            {
                bool Current() => active && owner() && ReferenceEquals(row, container.Item);
                static string Display(decimal amount) => amount == 0m ? "—" : EstimateVisualPolicy.Money(amount);
                var sale = prices.TryGetValue(row.Id, out var price) ? row.BeginPricePreview(Display(price), price) : null;
                // Either notification may synchronously detach the page or recycle the container.
                var work = Current() && workPrices is not null && workPrices.TryGetValue(row.Id, out var value) ?
                    row.BeginNumericPreview("work_price", Display(value), value) : null;
                if (sale is null && work is null) return;
                void Settle(PendingCellOutcome outcome)
                {
                    NotifyPendingCellOutcome(sale, outcome);
                    NotifyPendingCellOutcome(work, outcome);
                }
                if (!Current() || !tokens.TryAdd(container, (row, Settle))) { Settle(PendingCellOutcome.Rejected); return; }
                if (confirmed) Settle(PendingCellOutcome.Confirmed);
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
            if (ReferenceEquals(_paintedDiscountMoney,money)) _paintedDiscountMoney=null;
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
            if (!EstimateTablePanel.IsVisible && !(RetainingAcceptedCellTab && NavigableCellTab is { Mode:"estimate",
                StandaloneCurrent:not null } tab && ReferenceEquals(tab.Burst.Document,source) && ReferenceEquals(tab.Image,money))) Withdraw();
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
            if (prices is not null && active && owner()) _paintedDiscountMoney=money;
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
