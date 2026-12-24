using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private readonly CellEditRecoveryLedger _cellRecovery = new();
    internal bool HasCellRecovery => _cellRecovery.Count > 0;
    // A definite rejected edit is not an outstanding write. Only offer the
    // existing report; transfer still requires explicit resolution and all normal guards.
    internal bool DocumentSwitchRecoverySettled => !_detached && IsLoaded && IsVisible &&
        _scopedReadNonce is not null && _scopedCursor is { IsPartial: false } &&
        !_serverConflict && !_scopedWritePending && _scopedUnresolved is null &&
        _scopedCellBurst is null && _scopedConfirmedReadback is null && _scopedCellReadbacks.Count == 0 &&
        !_estimateReadbackPublicationPending && _ownedDocumentActionAfterRead is null && CanReadSettledEstimate;
    internal bool CanOfferDocumentSwitchRecovery => HasCellRecovery && !_cellRecoveryDialogOpen &&
        DocumentSwitchRecoverySettled && !_cellRecovery.Snapshot().Any(x => x.UnknownCommit);
    internal long DocumentSwitchRecoveryVersion => _cellRecovery.ReportVersion;
    private long _lastPresentedCellRecovery;
    private bool _cellRecoveryDialogOpen;

    // WPF's row BindingGroup may commit an Explicit numeric binding before an
    // asynchronous preparation rejects it. The ledger keeps the typed input;
    // restore only that unsubmitted raw field from the same authoritative row.
    private void RestoreRejectedPreparedNumericText(EditableEstimateRow row, EstimateRow source,
        string field, string input, Func<bool> ownerCurrent)
    {
        if (row.IsSystem || row.IsVirtual || row.IsGroup || row.IsSub) return;
        void Restore()
        {
            if (!ownerCurrent() || _serverConflict || _scopedUnresolved is not null ||
                _scopedCellBurst is not null || !ReferenceEquals(row.Source, source) ||
                !_rows.Contains(row) || HasActiveEstimateEdit()) return;
            switch (field)
            {
                case "price" when row.PriceText == input:
                    row.PriceText = EstimateVisualPolicy.Money(source.Price); break;
                case "qty" when row.QtyText == input:
                    row.QtyText = EstimateVisualPolicy.Quantity(source.Qty); break;
                case "purchase_price" when row.PurchaseText == input:
                    row.PurchaseText = EstimateVisualPolicy.Money(source.PurchasePrice); break;
                case "work_price" when row.WorkText == input:
                    row.WorkText = EstimateVisualPolicy.Money(source.WorkPrice); break;
            }
        }
        if (!HasActiveEstimateEdit()) Restore();
        else Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            // A faulted preparation can already be complete on the native
            // CellEditEnding stack. Wait for its binding commit, not a timer.
            if (!_scopedWritePending && !HasUnsettledCacheWrites) Restore();
        }));
    }

    internal void ScheduleCellRecoveryReport()
    {
        if (!HasCellRecovery || _cellRecovery.ReportVersion <= _lastPresentedCellRecovery) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_detached || !IsLoaded || !IsVisible || CacheReadOrWriteInProgress ||
                HasUnsettledCacheWrites || HasActiveEstimateEdit() ||
                _cellRecovery.ReportVersion <= _lastPresentedCellRecovery) return;
            if (_scopedReadNonce is not null)
            {
                // Keep the exact recovery ledger and manual menu. A background
                // completion must not steal focus or interrupt the next editor.
                SetStatus("Есть неподтверждённые правки · ПКМ → Несохранённые правки…", true);
            }
            else ShowCellRecoveryReport(Window.GetWindow(this));
        }), DispatcherPriority.Background);
    }

    internal void ShowCellRecoveryReport(Window? owner)
    {
        if (_cellRecoveryDialogOpen || !HasCellRecovery) return;
        if (CacheReadOrWriteInProgress || HasUnsettledCacheWrites)
        {
            SetStatus("Список правок будет доступен после сверки с SQL Server.", true);
            return;
        }
        var entries = _cellRecovery.Snapshot();
        var shownVersion = _cellRecovery.ReportVersion;
        var report = new StringBuilder();
        report.AppendLine("GMC-Смета · неподтверждённые правки");
        report.AppendLine($"Документ: {_doc.Title} (ID {_contractId})");
        report.AppendLine("Список в порядке ввода. Сравните с текущей сметой перед повторным вводом.");
        report.AppendLine("Запись с неизвестным результатом могла быть применена сервером.");
        foreach (var entry in entries)
        {
            var edit = entry.Edit;
            report.AppendLine();
            var identity = edit.ContractId.HasValue ? "Договор ID " + edit.ContractId : edit.IsDraft ? "Локальный черновик (не ID SQL)" : "ID SQL";
            report.AppendLine($"#{edit.Sequence} · {identity}: {string.Join(", ", edit.PositionIds)} · {edit.Label}");
            report.AppendLine($"Поле: {PendingFieldLabel(edit.Field)} ({edit.Field})");
            report.AppendLine(entry.UnknownCommit ? "Исход записи неизвестен." : "Правка отклонена или не отправлена.");
            if (!string.IsNullOrEmpty(entry.Error)) report.AppendLine(entry.Error);
            report.AppendLine("Точный ввод:");
            report.AppendLine(edit.Input);
        }
        var text = report.ToString();
        var dialog = new Window
        {
            Title = "Несохранённые правки", Width = 760, Height = 480,
            MinWidth = 480, MinHeight = 300,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        if (owner is not null) dialog.Owner = owner;
        var panel = new DockPanel { Margin = LayoutSpacing.Get("LayoutPreviewInset") };
        var intro = new TextBlock
        {
            Text = $"Серверная смета перечитана. Сохраните введённые данные ({entries.Length} правок) " +
                "для ручного восстановления. Автоматического повтора записи нет.",
            TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutFormGroupSeparatorGap")
        };
        DockPanel.SetDock(intro, Dock.Top);
        panel.Children.Add(intro);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutFormFooterGap") };
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        Button AddButton(string label)
        {
            var button = new Button { Content = label, Padding = LayoutSpacing.Get("LayoutCompactButtonPadding"),
                Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap") };
            buttons.Children.Add(button);
            return button;
        }
        var copy = AddButton("Копировать и закрыть");
        var discard = AddButton("Отбросить");
        var later = AddButton("Отложить");
        later.IsCancel = true;
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        panel.Children.Add(box);
        dialog.Content = panel;
        void Acknowledge()
        {
            _cellRecovery.Acknowledge(entries);
            if (!HasCellRecovery && !HasUnsettledCacheWrites && !_serverConflict)
                DetachSaveCloseGuard();
            dialog.Close();
        }
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show(dialog, "Буфер обмена занят. Повторите копирование.", "Несохранённые правки");
                return;
            }
            Acknowledge();
        };
        discard.Click += (_, _) =>
        {
            if (MessageBox.Show(dialog, "Отбросить сохранённый список введённых значений?",
                "Несохранённые правки", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes) Acknowledge();
        };
        _cellRecoveryDialogOpen = true;
        try
        {
            dialog.ShowDialog();
            _lastPresentedCellRecovery = shownVersion;
        }
        finally { _cellRecoveryDialogOpen = false; }
        if (HasCellRecovery)
        {
            SetStatus("Есть несохранённые правки · ПКМ → Несохранённые правки…", true);
            ScheduleCellRecoveryReport(); // A pending completion may have arrived while the modal report was open.
        }
    }
}
