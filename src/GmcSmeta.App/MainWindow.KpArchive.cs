using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private void ToggleKpArchive(DocRow doc)
    {
        // This is the legacy writer; an owned shell must never fall back to it.
        if (ScopedShellNonce is not null || PageHost.Content is EstimateView { ScopedNonce: not null } ||
            doc.Kind != "kp" || doc.IsStage || doc.StageRest ||
            _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } parent ||
            CaptureObjectMutation(parent) is not { } captured ||
            !DocumentLocallyCurrent(doc) || !CanStartDocumentMutation(doc)) return;
        try
        {
            if (!DocumentMatchesServer(doc, captured.Revision))
                throw new InvalidOperationException("КП изменилось. Обновите список.");
            var original = new SqlServerWorkspace.KpArchiveScope(captured.Revision, doc);
            var archive = !doc.IsKpArchived;
            if (archive && (doc.BaseContractId is not null ||
                _docs.Any(d => d.StageOf == doc.Id || d.BaseContractId == doc.Id)))
                throw new InvalidOperationException("У КП есть связанные этапы или документы. Отдельное архивирование пока недоступно.");
            var title = archive ? "Архивирование КП" : "Возврат КП в работу";
            var prompt = archive
                ? $"Перенести только КП «{doc.NavigationName}» в архив?\n\nПапка и остальные документы останутся в работе. Все данные КП сохранятся."
                : $"Вернуть КП «{doc.NavigationName}» в работу в исходной папке?";
            if (MessageBox.Show(this, prompt, title, MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (ScopedShellNonce is not null || PageHost.Content is EstimateView { ScopedNonce: not null } ||
                !ObjectMutationCurrent(parent, captured) || !DocumentLocallyCurrent(doc) ||
                !CanStartDocumentMutation(doc))
                throw new InvalidOperationException("КП или состояние сохранения изменилось. Повторите операцию.");
            if (!SqlServerWorkspace.SetKpArchived(captured.Connection, doc.Id, archive, captured.Revision, original)) return;

            // Prevent the old editor from remaining usable while the navigation
            // refresh runs. Its writes are settled before we discard the cache.
            if (_openDocumentId == doc.Id) ShowEmptyPage();
            _estimateCache.Remove(doc.Id);
            _estimateCacheOrder.Remove(doc.Id);
            // The archive action does not change the object or any sibling.
            var index = _docs.FindIndex(d => d.Id == doc.Id);
            if (index >= 0)
                _docs[index] = _docs[index] with { KpArchivedOn = archive
                    ? DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "" };
            ++_navigationDataGeneration;
            RefreshNavigation();
            ReloadAndSelect(parent.Id);
            StatusText.Text = archive ? "КП перенесено в архив" : "КП возвращено в работу";
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Архив КП", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // The independently archived KP has a deliberately read-only preview:
    // no edit controls, undo, write queues or cost mutation paths are attached.
    private async Task ShowArchivedKpAsync(DocRow doc)
    {
        if (ScopedShellNonce is not null || PageHost.Content is EstimateView { ScopedNonce: not null } ||
            _sqlConnectionString is not { } connection || !CanStartDocumentMutation(doc)) return;
        ResetPageSelection();
        var panel = new DockPanel { Margin = LayoutSpacing.Get("LayoutAuxTabPageMargin") };
        var header = new StackPanel { Margin = LayoutSpacing.Get("LayoutCompactSectionGap") };
        header.Children.Add(new TextBlock { Text = doc.Title, FontSize = (double)FindResource("UiSummaryTitleSize"),
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var caption = new TextBlock { Text = "КП в архиве · загрузка…", Margin = LayoutSpacing.Get("LayoutFormStackedFieldGap") };
        header.Children.Add(caption);
        if (SqlWritesEnabled && _objects.Any(o => o.Id == doc.ObjectId && !o.Archived))
        {
            var restore = new Button { Content = "Вернуть КП в работу…",
                Style = (Style)FindResource("PythonToolbarButton"), HorizontalAlignment = HorizontalAlignment.Left };
            restore.Click += (_, _) =>
            {
                if (ReferenceEquals(PageHost.Content, panel) && DocumentLocallyCurrent(doc))
                    ToggleKpArchive(doc);
            };
            header.Children.Add(restore);
        }
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            CanUserDeleteRows = false, RowHeaderWidth = 0, EnableRowVirtualization = true,
            EnableColumnVirtualization = true, GridLinesVisibility = DataGridGridLinesVisibility.All
        };
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        void Column(string name, string property, DataGridLength width, string? format = null)
        {
            var binding = new Binding(property) { Mode = BindingMode.OneWay };
            if (format is not null) binding.StringFormat = format;
            grid.Columns.Add(new DataGridTextColumn { Header = name, Binding = binding, Width = width });
        }
        Column("№", nameof(EstimateRow.Num), new DataGridLength(50));
        Column("Наименование", nameof(EstimateRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star));
        Column("Ед.", nameof(EstimateRow.Unit), new DataGridLength(60));
        Column("Кол-во", nameof(EstimateRow.DisplayQty), new DataGridLength(90), "0.######");
        Column("Цена", nameof(EstimateRow.DisplayPrice), new DataGridLength(110), "N2");
        Column("Сумма", nameof(EstimateRow.DisplayAmount), new DataGridLength(130), "N2");
        grid.SetResourceReference(FrameworkElement.StyleProperty, "DocumentTable");
        TableColumnMenu.SetKey(grid, "archived-kp-preview");
        panel.Children.Add(grid);
        ShowPage(panel);
        _openDocumentId = doc.Id;
        SynchronizeNavigation(doc);
        var generation = _estimateOpenGeneration;
        bool Current() => !_startupClosed && ScopedShellNonce is null && connection == _sqlConnectionString &&
            generation == _estimateOpenGeneration && _openDocumentId == doc.Id &&
            DocumentLocallyCurrent(doc) && ReferenceEquals(PageHost.Content, panel);
        try
        {
            var estimate = await Task.Run(async () =>
            {
                using var conn = await SqlServerDatabase.OpenAsync(connection, CancellationToken.None);
                var revision = SqlServerDatabase.Revision(conn);
                var metadata = Workspace.ReadDocumentMetadata(conn, doc.Id);
                if (metadata is null || !metadata.IsKpArchived || metadata.ObjectId != doc.ObjectId ||
                    metadata.KpArchivedOn != doc.KpArchivedOn || string.IsNullOrWhiteSpace(revision))
                    throw new InvalidOperationException("Состояние КП изменилось. Нажмите F5.");
                var data = await EstimateReader.LoadSqlAsync(conn, doc.Id, CancellationToken.None);
                if (revision != SqlServerDatabase.Revision(conn))
                    throw new InvalidOperationException("Данные изменились во время чтения. Нажмите F5.");
                return data;
            });
            if (!Current()) return;
            grid.ItemsSource = estimate.Rows;
            caption.Text = $"КП в архиве · только просмотр · итог {Money.Format(estimate.Totals.Total)} ₽";
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (Current()) caption.Text = "Не удалось открыть КП: " + ex.Message;
        }
    }
}
