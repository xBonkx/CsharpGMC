using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

internal static class WorkspaceWindowUi
{
    public static Thickness Pad => LayoutSpacing.Get("LayoutWorkspaceDialogMargin");

    public static void ApplyChrome(Window window)
    {
        WindowWorkArea.SetFit(window, true);
        window.SetResourceReference(Control.FontFamilyProperty, "UiFontFamily");
        window.SetResourceReference(Control.FontSizeProperty, "UiBodySize");
        window.UseLayoutRounding = true;
        window.SnapsToDevicePixels = true;
        System.Windows.Media.TextOptions.SetTextFormattingMode(window, System.Windows.Media.TextFormattingMode.Display);
        System.Windows.Media.TextOptions.SetTextRenderingMode(window, System.Windows.Media.TextRenderingMode.ClearType);
    }

    public static TextBlock Heading(string title)
    {
        var heading = new TextBlock
        {
            Text = title
        };
        heading.SetResourceReference(FrameworkElement.StyleProperty, "UiHeadingText");
        heading.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormGroupHeadingGap");
        heading.SetResourceReference(TextBlock.FontSizeProperty, "UiH2Size");
        return heading;
    }

    public static void StyleTable(DataGrid grid)
    {
        grid.SetResourceReference(FrameworkElement.StyleProperty, "DocumentTable");
    }

    public static void StyleColumn(DataGridTextColumn column, TextAlignment alignment)
    {
        var element = alignment == TextAlignment.Right ? "CompactCostMoney" :
            alignment == TextAlignment.Center ? "CompactCostCenter" : "CompactCostText";
        column.ElementStyle = (Style)Application.Current.FindResource(element);
        column.EditingElementStyle = (Style)Application.Current.FindResource(
            alignment == TextAlignment.Right ? "CompactCostMoneyEditor" :
            alignment == TextAlignment.Center ? "CompactCostCenterEditor" : "CompactCostEditor");
        column.HeaderStyle = (Style)Application.Current.FindResource(
            alignment == TextAlignment.Right ? "CompactCostMoneyHeader" :
            alignment == TextAlignment.Center ? "CompactCostHeader" : "CompactCostTextHeader");
        if (alignment != TextAlignment.Left && column.Binding is Binding binding &&
            binding.Path?.Path is { Length: > 0 } path)
            TableColumnMenu.SetFitDisplayPath(column, path);
    }

    public static void StyleButton(Button button, bool primary = false, string? icon = null)
    {
        button.SetResourceReference(FrameworkElement.StyleProperty,
            primary ? "PythonToolbarPrimary" : "PythonToolbarButton");
        if (icon is not null) button.SetResourceReference(ContentControl.ContentTemplateProperty, icon);
    }

    public static TextBlock Hint(string text)
    {
        var hint = new TextBlock { Text = text };
        hint.SetResourceReference(FrameworkElement.StyleProperty, "UiSecondaryText");
        hint.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogIntroGap");
        return hint;
    }

    public static Button Button(string label, RoutedEventHandler action)
    {
        var button = new Button { Content = label, MinWidth = 80, Margin = LayoutSpacing.Get("LayoutActionLeadingGap") };
        StyleButton(button, icon: label switch
        {
            "Назад" => "IconLabelArrowBack",
            "Далее" => "IconLabelArrowForward",
            "Отметить страницу" => "IconLabelCheck",
            "Удалить" => "IconLabelTrash",
            "Обновить" => "IconLabelRefresh",
            "Добавить" or "Новый тег" => "IconLabelPlus",
            "Переименовать / объединить" => "IconLabelEdit",
            _ => null
        });
        button.Click += action;
        return button;
    }

    public static DataGrid Table(bool multiple = false)
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            CanUserDeleteRows = false, CanUserReorderColumns = false,
            SelectionMode = multiple ? DataGridSelectionMode.Extended : DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow,
            MinRowHeight = 30, AlternationCount = 2, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
        };
        StyleTable(grid);
        return grid;
    }

    public static DataGridTextColumn Column(string label, string name, double width = 0)
    {
        var column = new DataGridTextColumn { Header = label, Binding = new Binding(name),
            Width = width > 0 ? new DataGridLength(width) : new DataGridLength(1, DataGridLengthUnitType.Star) };
        StyleColumn(column, name switch
        {
            "PriceText" or "PurchaseText" or "QtyText" or "Uses" => TextAlignment.Right,
            "Unit" or "Date" => TextAlignment.Center,
            _ => TextAlignment.Left
        });
        return column;
    }

    public static StackPanel Buttons(params UIElement[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }

    public static void Error(Window owner, Exception ex, string title) =>
        MessageBox.Show(owner, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
}

/// <summary>Ctrl+P — cancellable, stale-safe search across objects, documents and positions.</summary>
public sealed class GlobalSearchWindow : Window
{
    private readonly string _connectionString;
    private readonly TextBox _input = new() { MinHeight = 34,
        ToolTip = "Объект, юридический договор, приложение, ДС, КП или позиция: несколько слов в любом порядке" };
    private readonly TextBlock _status = WorkspaceWindowUi.Hint("Начните печатать — поиск по всей базе");
    private readonly ListBox _results = new();
    private readonly GridSearchDebounce _delay;
    private readonly GridSearchRequestSlot _searchRequest = new();
    private readonly SemaphoreSlim _searchGate = new(1, 1);
    private bool _closed;
    private readonly string? _scopedNonce;
    private SqlWriteFeedCursor? _observedSearchCursor;
    private long _searchVisit;
    private sealed record SearchPresentation(long Visit, string Query,
        IReadOnlyList<SqlServerWorkspaceNavigation.SearchHit> Hits, SqlWriteFeedCursor? Cursor);
    private SearchPresentation? _presentedSearch;
    // Hand the shell only the cursor of the actual chosen presentation, not an acquired read.
    internal SqlWriteFeedCursor? SearchCursor { get; private set; }
    private bool _contextLost;
    private readonly Func<bool>? _contextCurrent;
    private readonly Func<SqlWriteFeedCursor?>? _liveSearchCursor;

    public SqlServerWorkspaceNavigation.SearchHit? SelectedResult { get; private set; }

    public GlobalSearchWindow(string connectionString) : this(connectionString, null, null, null) { }

    internal GlobalSearchWindow(string connectionString, string? nonce, SqlWriteFeedCursor? displayed,
        Func<bool>? contextCurrent, Func<SqlWriteFeedCursor?>? liveSearchCursor = null)
    {
        if (nonce is not null && contextCurrent is null)
            throw new ArgumentNullException(nameof(contextCurrent));
        if (nonce is not null && liveSearchCursor is null)
            throw new ArgumentNullException(nameof(liveSearchCursor));
        _scopedNonce = nonce;
        _observedSearchCursor = displayed;
        _contextCurrent = contextCurrent;
        _liveSearchCursor = liveSearchCursor;
        _connectionString = connectionString;
        Title = "Найти везде"; Width = 720; Height = 520;
        MinWidth = 520; MinHeight = 360; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WorkspaceWindowUi.ApplyChrome(this);
        _input.SetResourceReference(FrameworkElement.StyleProperty, "PythonSearch");
        var panel = new DockPanel();
        panel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutCompareDialogMargin");
        Content = panel;
        var search = ReferenceWindowUi.Search(_input,"Объект, договор, приложение, ДС, КП или позиция: «Махалина», «Ballu BSO», «№ 5»…");
        DockPanel.SetDock(search, Dock.Top);
        panel.Children.Add(search);
        var resultStyle = new Style(typeof(ListBoxItem));
        resultStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var resultText = new FrameworkElementFactory(typeof(TextBlock));
        resultText.SetBinding(TextBlock.TextProperty, new Binding("Display"));
        resultText.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        _results.ItemTemplate = new DataTemplate { VisualTree = resultText };
        ScrollViewer.SetHorizontalScrollBarVisibility(_results, ScrollBarVisibility.Disabled);
        resultStyle.Setters.Add(new Setter(Control.PaddingProperty,LayoutSpacing.Get("LayoutListItemPadding")));
        resultStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Display") { Converter = new NonBlankToolTipConverter() }));
        _results.ItemContainerStyle = resultStyle;
        _status.Margin = LayoutSpacing.Get("LayoutPreviewNoticeInset");
        DockPanel.SetDock(_status, Dock.Top);
        panel.Children.Add(_status);
        var help = WorkspaceWindowUi.Hint("↑ ↓ — выбрать, Enter — открыть, Esc — закрыть");
        help.Margin = LayoutSpacing.Get("LayoutCompactFooterGap");
        DockPanel.SetDock(help, Dock.Bottom);
        panel.Children.Add(help);
        panel.Children.Add(_results);

        _delay = GridSearchDebounce.Create(() => _ = SearchAsync(), () => !_closed);
        _input.TextChanged += (_, _) =>
        {
            if (_closed || _contextLost) return;
            var query = _input.Text;
            var visit = InvalidateSearch();
            if (!OwnsSearch(visit, query)) return;
            _results.ItemsSource = null;
            if (!OwnsSearch(visit, query)) return;
            _status.Text = "Поиск…";
            if (OwnsSearch(visit, query)) _delay.Restart();
        };
        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down || e.Key == Key.Up)
            {
                if (_results.Items.Count > 0)
                {
                    var step = e.Key == Key.Down ? 1 : -1;
                    var source = _results.ItemsSource;
                    _results.SelectedIndex = Math.Clamp(_results.SelectedIndex + step, 0, _results.Items.Count - 1);
                    if (ReferenceEquals(source, _results.ItemsSource) && _results.SelectedItem is { } selected)
                        _results.ScrollIntoView(selected);
                }
                e.Handled = true;
            }
            else if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
        };
        _results.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(_results, source) is ListBoxItem item &&
                ReferenceEquals(item.Content, _results.SelectedItem))
                OpenSelected();
        };
        _results.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { OpenSelected(); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { DialogResult = false; e.Handled = true; }
        };
        Loaded += async (_, _) => { _input.Focus(); await SearchAsync(); };
        Activated += (_, _) => CheckContext();
        IsVisibleChanged += (_, _) =>
        {
            if (_closed || IsVisible || SelectedResult is not null) return;
            var query = _input.Text;
            var visit = InvalidateSearch();
            if (OwnsSearch(visit, query)) _results.ItemsSource = null;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            InvalidateSearch();
        };
    }

    private bool OwnsSearch(long visit, string query) =>
        !_closed && !_contextLost && visit == _searchVisit && _input.Text == query;

    private long InvalidateSearch()
    {
        var visit = ++_searchVisit;
        _presentedSearch = null;
        _delay.Stop();
        _searchRequest.Cancel();
        return visit;
    }

    private bool CheckContext()
    {
        if (_closed || _contextLost) return false;
        if (_contextCurrent?.Invoke() != false) return !_closed && !_contextLost;
        if (_closed || _contextLost) return false;
        _contextLost = true;
        InvalidateSearch();
        if (_closed) return false;
        _results.ItemsSource = null;
        if (_closed) return false;
        _input.IsEnabled = false;
        if (!_closed) _status.Text = "Исходное окно изменилось. Откройте поиск заново.";
        return false;
    }

    private async Task SearchAsync()
    {
        var query = _input.Text;
        var visit = ++_searchVisit;
        _presentedSearch = null;
        if (!CheckContext() || !OwnsSearch(visit, query)) return;
        _delay.Stop();
        using var request = _searchRequest.Begin();
        var ct = request.Token;
        bool Current() => OwnsSearch(visit, query) && request.IsCurrent;
        IReadOnlyList<SqlServerWorkspaceNavigation.SearchHit>? hits = null;
        try
        {
            if (!Current()) return;
            _results.ItemsSource = null;
            if (!Current()) return;
            _status.Text = "Поиск в SQL Server…";
            if (!Current()) return;
            var cursor = _observedSearchCursor;
            await _searchGate.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                if (!Current() || !CheckContext() || !Current()) return;
                if (_scopedNonce is { } nonce)
                {
                    cursor = _observedSearchCursor;
                    var live = _liveSearchCursor?.Invoke();
                    if (!Current()) return;
                    if (live is not { IsPartial: false } || cursor is not { IsPartial: false })
                        throw new System.Data.DBConcurrencyException("Снимок поиска недоступен.");
                    if (live.IsCompletedContinuationOf(cursor)) cursor = live;
                    else if (!cursor.IsCompletedContinuationOf(live))
                        throw new System.Data.DBConcurrencyException("Изменилось поколение протокола поиска.");
                    (hits, cursor) = await SqlServerWorkspaceNavigation.SearchOwnedAsync(_connectionString, nonce, cursor, query, ct);
                }
                else
                    hits = await SqlServerWorkspaceNavigation.SearchAsync(_connectionString, query, ct);
            }
            finally { _searchGate.Release(); }

            bool CanPublish()
            {
                if (!Current() || !CheckContext() || !Current()) return false;
                if (_scopedNonce is not null &&
                    (cursor is not { IsPartial: false } ||
                     _observedSearchCursor is not { IsPartial: false } previous ||
                     _liveSearchCursor?.Invoke() is not { IsPartial: false } latest ||
                     !cursor.IsCompletedContinuationOf(previous) ||
                     !cursor.IsCompletedContinuationOf(latest)))
                    throw new System.Data.DBConcurrencyException("Снимок поиска устарел. Повторите поиск.");
                return Current();
            }

            if (!CanPublish()) return;
            _observedSearchCursor = cursor;
            var view = CollectionViewSource.GetDefaultView(hits);
            if (!CanPublish()) return;
            if (!view.GroupDescriptions.OfType<PropertyGroupDescription>().Any(g => g.PropertyName == "KindTitle"))
                view.GroupDescriptions.Add(new PropertyGroupDescription("KindTitle"));
            if (!CanPublish()) return;
            _results.ItemsSource = hits;
            bool BoundCurrent() => CanPublish() && ReferenceEquals(_results.ItemsSource, hits);
            if (!BoundCurrent()) return;
            if (hits.Count > 0 && !hits.Any(item => ReferenceEquals(item, _results.SelectedItem)))
                _results.SelectedIndex = 0;
            if (!BoundCurrent()) return;
            _status.Text = string.IsNullOrWhiteSpace(query)
                ? "Начните печатать — показаны активные объекты"
                : hits.Count == 0 ? "Ничего не найдено"
                : $"Найдено: {hits.Count}" + (hits.Count >= 60 ? " · возможны ещё результаты" : "");
            if (!BoundCurrent()) return;
            _presentedSearch = new(visit, query, hits, cursor);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (Current() && CheckContext() && Current() &&
                (_results.ItemsSource is null || ReferenceEquals(_results.ItemsSource, hits)))
            {
                _results.ItemsSource = null;
                if (Current() && _results.ItemsSource is null) _status.Text = "Ошибка поиска: " + ex.Message;
            }
        }
        finally
        {
            if (Current() && _presentedSearch is null && hits is not null && ReferenceEquals(_results.ItemsSource, hits))
            {
                _results.ItemsSource = null;
                if (Current() && _results.ItemsSource is null) _status.Text = "Результаты изменились. Повторите поиск.";
            }
        }
    }

    private void OpenSelected()
    {
        if (_presentedSearch is not { } presented ||
            _results.SelectedItem is not SqlServerWorkspaceNavigation.SearchHit hit ||
            !presented.Hits.Any(item => ReferenceEquals(item, hit))) return;
        bool CurrentHit() => OwnsSearch(presented.Visit, presented.Query) && IsVisible &&
            !(_searchRequest.IsPending || _delay.IsEnabled) && ReferenceEquals(_presentedSearch, presented) &&
            ReferenceEquals(_results.ItemsSource, presented.Hits) && ReferenceEquals(_results.SelectedItem, hit);
        if (!CurrentHit() || !CheckContext() || !CurrentHit()) return;
        // Refresh a still-selected stale hit through the existing request, never a newer query or selection.
        if (_scopedNonce is not null &&
            (presented.Cursor is not { IsPartial: false } shown ||
             _liveSearchCursor?.Invoke() is not { IsPartial: false } latest ||
             !shown.IsCompletedContinuationOf(latest)))
        {
            if (CurrentHit()) _ = SearchAsync();
            return;
        }
        if (!CurrentHit()) return;
        SearchCursor = presented.Cursor;
        SelectedResult = hit;
        DialogResult = true;
    }
}

/// <summary>Catalog manage mode: bounded page reads and price history, using existing SQL write service.</summary>
public sealed partial class CatalogWindow : Window
{
    private readonly string _connectionString;
    private readonly TextBox _filter = new() { MinHeight = 32,
        ToolTip = "Несколько слов в любом порядке" };
    private readonly TextBlock _count = WorkspaceWindowUi.Hint("");
    private readonly DataGrid _items = WorkspaceWindowUi.Table();
    private readonly DataGrid _history = WorkspaceWindowUi.Table();
    private readonly GridSearchDebounce _delay;
    private readonly Button _prev;
    private readonly Button _next;
    private int _page;
    private int _request;
    private readonly GridSearchRequestSlot _pageRequest = new();
    private readonly GridSearchRequestSlot _historyRequest = new();
    private bool _closed;
    private bool _writing;
    private bool _previewing;
    private string _revision = "";

    private bool CanWrite => !_closed && !_writing && !_previewing && !_delay.IsEnabled &&
        _writablePilot && _catalogRouteCurrent() && !string.IsNullOrWhiteSpace(_revision);
    private readonly bool _writablePilot;
    private readonly string? _catalogNonce;
    private SqlWriteFeedCursor? _catalogCursor;
    private SqlServerWorkspaceNavigation.CatalogPageBasis? _catalogPage;
    // Last complete snapshot that proved the retained displayed page.
    private SqlWriteFeedCursor? _catalogObservedCursor;
    private readonly Func<bool> _catalogRouteCurrent;
    private readonly Func<SqlWriteFeedCursor?>? _liveCatalogCursor;
    private readonly bool _pickOneForEstimate;
    private readonly bool _allowMultipleForEstimate;
    internal (SqlServerWorkspaceNavigation.CatalogEntry Item, SqlWriteFeedCursor Cursor, decimal Quantity)? EstimatePick { get; private set; }
    internal IReadOnlyList<(SqlServerWorkspaceNavigation.CatalogEntry Item, SqlWriteFeedCursor Cursor, decimal Quantity)>? EstimatePicks { get; private set; }

    private bool PageInvalidationCurrent(int generation) =>
        !_closed && generation == _request && _catalogRouteCurrent();

    private bool InvalidatePage()
    {
        if (_closed || !_catalogRouteCurrent()) return false;
        var generation = ++_request;
        bool Current() => PageInvalidationCurrent(generation);
        // Cancellation and WPF property notifications can reenter this window.
        _pageRequest.Cancel();
        if (!Current()) return false;
        _historyRequest.Cancel();
        if (!Current()) return false;
        _revision = "";
        _catalogPage = null;
        SetRenameBasis(null);
        if (!Current()) return false;
        _history.ItemsSource = null;
        if (!Current()) return false;
        _prev.IsEnabled = false;
        if (!Current()) return false;
        _next.IsEnabled = false;
        return Current();
    }

    public CatalogWindow(string connectionString) : this(connectionString,null,null) { }

    internal CatalogWindow(string connectionString,string? ownedNonce,Func<bool>? routeCurrent,
        SqlWriteFeedCursor? displayed = null, Func<SqlWriteFeedCursor?>? liveCatalogCursor = null,
        string? readOnlyHint = null, bool pickOneForEstimate = false, bool allowMultipleForEstimate = false)
    {
        if ((pickOneForEstimate || allowMultipleForEstimate) && (ownedNonce is null || routeCurrent is null))
            throw new ArgumentException("Для выбора позиции нужен точный снимок владельца S-01.");
        if (ownedNonce is not null && liveCatalogCursor is null)
            throw new ArgumentNullException(nameof(liveCatalogCursor));
        _connectionString = connectionString;
        _catalogNonce=ownedNonce;
        _liveCatalogCursor=liveCatalogCursor;
        _pickOneForEstimate=pickOneForEstimate || allowMultipleForEstimate;
        _allowMultipleForEstimate=allowMultipleForEstimate;
        _catalogCursor=displayed;
        _catalogObservedCursor=displayed;
        _catalogRouteCurrent=routeCurrent ?? (() => MainWindow.LegacyServiceAdmissionCurrent(this, connectionString));
        if(ownedNonce is not null) SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString,ownedNonce);
        var builder = new SqlConnectionStringBuilder(connectionString);
        _writablePilot = ownedNonce is null &&
            SqlSchemaCompatibility.IsWritablePilot(builder.InitialCatalog, builder.DataSource);
        Title = "Справочник номенклатуры"; Width = 1180; Height = 680;
        MinWidth = 780; MinHeight = 480; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WorkspaceWindowUi.ApplyChrome(this);
        _filter.SetResourceReference(FrameworkElement.StyleProperty, "PythonSearch");
        var root = new DockPanel { Margin = WorkspaceWindowUi.Pad };
        Content = root;
        var heading = WorkspaceWindowUi.Heading("Справочник");
        DockPanel.SetDock(heading, Dock.Top);
        root.Children.Add(heading);
        var hint = WorkspaceWindowUi.Hint(_catalogNonce is null
            ? "Наполняется из КП. Цена — последняя записанная; история содержит источник и дату."
            : readOnlyHint ?? "Цены и история доступны для просмотра. Переименование доступно только при подтверждённом допуске.");
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        var search = ReferenceWindowUi.Search(_filter,"Поиск: несколько слов в любом порядке, например «клапан 500 250»");
        DockPanel.SetDock(search, Dock.Top); search.Margin = LayoutSpacing.Get("LayoutCompactSectionGap");
        root.Children.Add(search);

        var pager = new DockPanel { Margin = LayoutSpacing.Get("LayoutCompactSectionGap") };
        DockPanel.SetDock(pager, Dock.Top); root.Children.Add(pager);
        var nav = WorkspaceWindowUi.Buttons(
            _prev = WorkspaceWindowUi.Button("Назад", (_, _) => { _page = Math.Max(0, _page - 1); _ = ReloadAsync(); }),
            _next = WorkspaceWindowUi.Button("Далее", (_, _) => { _page++; _ = ReloadAsync(); }));
        _prev.IsEnabled = _next.IsEnabled = false;
        DockPanel.SetDock(nav, Dock.Right); pager.Children.Add(nav);
        pager.Children.Add(_count);

        var footer = WorkspaceWindowUi.Buttons(
            WorkspaceWindowUi.Button("Обновить", async (_, _) => await ReloadAsync()),
            WorkspaceWindowUi.Button("Закрыть", (_, _) => Close()));
        if (pickOneForEstimate)
        {
            var quantity = new TextBox { Text = "1", MinWidth = 72, Margin = LayoutSpacing.Get("LayoutWorkspaceQuantityPickerGap"),
                VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Количество новой строки" };
            System.Windows.Automation.AutomationProperties.SetName(quantity, "Количество");
            var pick = WorkspaceWindowUi.Button("Выбрать одну позицию", (_, _) => SelectForEstimate(quantity.Text));
            footer.Children.Insert(0,pick);
            footer.Children.Insert(0,quantity);
        }
        if (allowMultipleForEstimate)
        {
            _items.SelectionMode = DataGridSelectionMode.Extended;
            var quantity = new TextBox { Text = "1", MinWidth = 72, Margin = LayoutSpacing.Get("LayoutWorkspaceQuantityPickerGap"),
                VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Количество каждой отмеченной позиции" };
            System.Windows.Automation.AutomationProperties.SetName(quantity, "Количество");
            var pick = WorkspaceWindowUi.Button("Добавить отмеченные", (_, _) => SelectManyForEstimate(quantity.Text));
            footer.Children.Insert(0,pick);
            footer.Children.Insert(0,quantity);
        }
        footer.Margin = LayoutSpacing.Get("LayoutCompactFooterGap");
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var sections = new Grid();
        sections.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight=90 });
        sections.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
        sections.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight=120 });
        _items.Columns.Add(WorkspaceWindowUi.Column("Наименование", "Name"));
        _items.Columns.Add(WorkspaceWindowUi.Column("Ед.", "Unit", 70));
        _items.Columns.Add(WorkspaceWindowUi.Column("Цена", "PriceText", 110));
        _items.Columns.Add(WorkspaceWindowUi.Column("Закуп.", "PurchaseText", 110));
        _items.Columns.Add(WorkspaceWindowUi.Column("Исп.", "Uses", 70));
        sections.Children.Add(_items); Grid.SetRow(_items, 0);
        var splitter=ReferenceWindowUi.HistorySplitter();
        sections.Children.Add(splitter); Grid.SetRow(splitter,1);
        var historyPanel=new DockPanel{Margin=LayoutSpacing.Get("LayoutCompactTopGap")};
        var historyBar=new DockPanel{Margin=LayoutSpacing.Get("LayoutCompactCaptionGap")};
        var historyActions=WorkspaceWindowUi.Buttons(
            WorkspaceWindowUi.Button("Переименовать / объединить", async (_,_)=>await RenameAsync()),
            WorkspaceWindowUi.Button("Удалить", async (_,_)=>await DeleteAsync()));
        if(_catalogNonce is null)
        {
            DockPanel.SetDock(historyActions,Dock.Right);
            historyBar.Children.Add(historyActions);
        }
        else if (readOnlyHint is null && !_pickOneForEstimate)
            AddOwnedRenameActions(historyBar);
        historyBar.Children.Add(WorkspaceWindowUi.Heading("История цен"));
        DockPanel.SetDock(historyBar,Dock.Top);historyPanel.Children.Add(historyBar);
        _history.Columns.Add(WorkspaceWindowUi.Column("Объект", "Object"));
        _history.Columns.Add(WorkspaceWindowUi.Column("Документ", "Contract"));
        _history.Columns.Add(WorkspaceWindowUi.Column("Дата", "Date", 110));
        _history.Columns.Add(WorkspaceWindowUi.Column("Система", "System"));
        _history.Columns.Add(WorkspaceWindowUi.Column("Кол-во", "QtyText", 90));
        _history.Columns.Add(WorkspaceWindowUi.Column("Цена", "PriceText", 110));
        _history.Columns.Add(WorkspaceWindowUi.Column("Закуп.", "PurchaseText", 110));
        TableColumnMenu.SetKey(_items, "catalog-manage");
        _items.CanUserReorderColumns = true;
        TableColumnMenu.SetKey(_history, "catalog-price-history");
        _history.CanUserReorderColumns = true;
        historyPanel.Children.Add(_history);sections.Children.Add(historyPanel); Grid.SetRow(historyPanel, 2);
        root.Children.Add(sections);

        _delay = GridSearchDebounce.Create(() => { _page = 0; _ = ReloadAsync(); },
            () => !_closed, delayMs: 220);
        _filter.TextChanged += (_, _) =>
        {
            if (_closed) return;
            var generation = _request + 1;
            if (!InvalidatePage()) return;
            _page = 0;
            _items.ItemsSource = null;
            if (!PageInvalidationCurrent(generation)) return;
            _count.Text = "Поиск…";
            if (PageInvalidationCurrent(generation)) _delay.Restart();
        };
        _items.SelectionChanged += async (_, _) => await LoadHistoryAsync();
        Loaded += async (_, _) => { _filter.Focus(); await ReloadAsync(); };
        Closing += (_, args) =>
        {
            if (!_writing && _pendingRename is null) return;
            args.Cancel = true;
            _count.Text = _writing ? "Дождитесь завершения записи." : "Нажмите «Обновить» для сверки своей операции.";
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _delay.Stop();
            ++_request;
            _pageRequest.Cancel();
            _historyRequest.Cancel();
            _revision = "";
        };
    }

    private SqlServerWorkspaceNavigation.CatalogEntry? Selected =>
        _items.SelectedItem as SqlServerWorkspaceNavigation.CatalogEntry;

    private void SelectForEstimate(string input)
    {
        if (_closed || _catalogNonce is null || !_catalogRouteCurrent() || _delay.IsEnabled ||
            Selected is not { } entry || entry.EstimateOffer is null || _catalogCursor is not { IsPartial:false } shown ||
            _catalogPage is not { } page || !page.Rows.Any(row => ReferenceEquals(row,entry)))
            return;
        try
        {
            if (!shown.IsCompletedContinuationOf(RequireCatalogReadFloor(shown)))
                throw new SqlWriteDependencyException("Справочник изменился. Обновите список.");
            if (GmcSmeta.Core.NumberText.Parse(input) is not decimal quantity || quantity <= 0m)
                throw new ArgumentException("Укажите количество больше нуля.");
            if (!_catalogRouteCurrent() || !ReferenceEquals(entry,Selected) || !ReferenceEquals(page,_catalogPage))
                return;
            EstimatePick=(entry,shown,quantity);
            DialogResult=true;
        }
        catch (Exception ex) { if (!_closed && _catalogRouteCurrent()) WorkspaceWindowUi.Error(this,ex,Title); }
    }

    private void SelectManyForEstimate(string input)
    {
        if (_closed || _catalogNonce is null || !_catalogRouteCurrent() || _delay.IsEnabled ||
            _catalogCursor is not { IsPartial:false } shown || _catalogPage is not { } page)
            return;
        try
        {
            var picked=_items.SelectedItems.OfType<SqlServerWorkspaceNavigation.CatalogEntry>().ToArray();
            if (picked.Length==0) throw new ArgumentException("Отметьте хотя бы одну позицию.");
            if (picked.Length>=SqlPositionOrderOriginal.MaxPositions)
                throw new ArgumentException("Отмечено слишком много позиций для одного добавления.");
            if (picked.Any(entry=>entry.EstimateOffer is null || !page.Rows.Any(row=>ReferenceEquals(row,entry))))
                throw new ArgumentException("Выбранная позиция недоступна для добавления. Обновите список.");
            if (picked.Select(entry=>entry.Id).Distinct().Count()!=picked.Length)
                throw new ArgumentException("Позиции справочника не должны повторяться.");
            if (!shown.IsCompletedContinuationOf(RequireCatalogReadFloor(shown)))
                throw new SqlWriteDependencyException("Справочник изменился. Обновите список.");
            if (GmcSmeta.Core.NumberText.Parse(input) is not decimal quantity || quantity <= 0m)
                throw new ArgumentException("Укажите количество больше нуля.");
            var ordered=page.Rows.Where(row=>picked.Any(entry=>ReferenceEquals(entry,row))).ToArray();
            var current=_items.SelectedItems.OfType<SqlServerWorkspaceNavigation.CatalogEntry>().ToArray();
            if (!_catalogRouteCurrent() || !ReferenceEquals(page,_catalogPage) ||
                !current.SequenceEqual(picked,ReferenceEqualityComparer.Instance)) return;
            EstimatePicks=ordered.Select(entry=>(entry,shown,quantity)).ToArray();
            DialogResult=true;
        }
        catch (Exception ex) { if (!_closed && _catalogRouteCurrent()) WorkspaceWindowUi.Error(this,ex,Title); }
    }

    private SqlWriteFeedCursor RequireCatalogReadFloor(SqlWriteFeedCursor? retained)
    {
        var live = _liveCatalogCursor?.Invoke();
        if (retained is null || live is null)
            throw new System.Data.DBConcurrencyException("Снимок справочника недоступен.");
        return SqlFeedSnapshot.RequireRecoveryBasis(retained,live)!;
    }

    private async Task ReloadAsync()
    {
        if (_closed || _writing || !_catalogRouteCurrent()) return;
        if (_pendingRename is not null) { await WriteOrResolveRenameAsync(null, false); return; }
        _delay.Stop();
        var generation = _request + 1; // InvalidatePage reserves exactly one generation.
        var pageNumber = _page;
        var search = _filter.Text;
        var previousSelection = Selected;
        var previousSource = _items.ItemsSource;
        // Refresh and the authoritative rename/Undo reload use the same
        // current management page. Retain only its actual selected row ID;
        // never reuse the old row, history or editable native basis.
        long? retainedId = _catalogNonce is not null && _renameButton is not null &&
            _catalogPage is { } previousPage && previousPage.Query == search && previousPage.Skip == pageNumber * 200 &&
            previousSelection is { } selected && previousPage.Rows.Take(200).Any(row => ReferenceEquals(row, selected)) &&
            GridSelectionScope.IsCurrentRow(_items, selected) ? selected.Id : null;
        bool SamePage() => !_closed && !_writing && generation == _request && _catalogRouteCurrent() &&
            _page == pageNumber && _filter.Text == search;
        if (!InvalidatePage() || !SamePage()) return;
        if (!ReferenceEquals(Selected, previousSelection) || !ReferenceEquals(_items.ItemsSource, previousSource)) retainedId = null;
        _items.ItemsSource = null;
        if (!SamePage()) return;
        if (Selected is not null) retainedId = null;
        using var request = _pageRequest.Begin();
        var token = request.Token;
        bool IsCurrent() => request.IsCurrent && SamePage();
        try
        {
            _count.Text = "Загрузка…";
            if (!IsCurrent()) return;
            var skip = pageNumber * 200;
            // 201st row is a cheap look-ahead; no expensive COUNT over a 50k-item catalog.
            IReadOnlyList<SqlServerWorkspaceNavigation.CatalogEntry> rows;
            if(_catalogNonce is { } nonce)
            {
                var floor=RequireCatalogReadFloor(_catalogObservedCursor ?? _catalogCursor);
                var result=await SqlServerWorkspaceNavigation.CatalogOwnedPageAsync(
                    _connectionString,nonce,search,skip,201,floor,token,includeEstimateOffer: _pickOneForEstimate);
                if (!IsCurrent()) return;
                if(result.Cursor.IsPartial ||
                    (_catalogObservedCursor is { } observed && !result.Cursor.IsCompletedContinuationOf(observed)) ||
                    !result.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(floor)))
                    throw new System.Data.DBConcurrencyException("Снимок справочника устарел.");
                _catalogPage = new(search,skip,201,result.Rows);
                _catalogObservedCursor=_catalogCursor=result.Cursor;
                rows=result.Rows;
            }
            else
            {
                var result=await Task.Run(()=>SqlServerWorkspaceNavigation.CatalogSnapshot(
                    _connectionString,search,skip,201,token:token),token);
                if (!IsCurrent()) return;
                _revision=result.Revision;
                rows=result.Rows;
            }
            var visible = rows.Take(200).ToArray();
            _items.ItemsSource = visible;
            if (!IsCurrent()) return;
            if (retainedId is long id && Selected is null && ReferenceEquals(_items.ItemsSource, visible) &&
                _catalogPage is { } currentPage && ReferenceEquals(currentPage.Rows, rows))
            {
                var matches = visible.Where(row => row.Id == id).Take(2).ToArray();
                if (matches.Length == 1 && IsCurrent()) GridSelectionScope.SelectSingleRow(_items, matches[0]);
                // SelectionChanged owns the fresh history and rename basis.
                if (!IsCurrent()) return;
            }
            _prev.IsEnabled = pageNumber > 0;
            if (!IsCurrent()) return;
            _next.IsEnabled = rows.Count > 200;
            if (!IsCurrent()) return;
            _count.Text = $"Страница {pageNumber + 1} · {Math.Min(200, rows.Count)} записей";
        }
        catch (Exception ex)
        {
            if (!IsCurrent()) return;
            ++generation;
            if (!InvalidatePage() || !SamePage()) return;
            _items.ItemsSource = null;
            if (!SamePage()) return;
            _count.Text = _catalogNonce is null
                ? "Не удалось загрузить справочник. Нажмите «Обновить»."
                : "Снимок недоступен. Обновите справочник или откройте его заново.";
            if (SamePage()) WorkspaceWindowUi.Error(this, ex, "Справочник");
        }
    }

    private async Task LoadHistoryAsync()
    {
        var entry = Selected;
        var pageGeneration = _request;
        var cursor=_catalogCursor;
        var observed=_catalogObservedCursor;
        var page=_catalogPage;
        var floor=observed ?? cursor;
        var revision = _revision;
        // The request slot handles nested cancellation callbacks. Reserve it
        // before clearing the history, which can also reenter selection.
        using var request = _historyRequest.Begin();
        var token = request.Token;
        bool OwnsHistoryVisit() => !_closed && pageGeneration == _request && request.IsCurrent &&
            revision == _revision && ReferenceEquals(cursor,_catalogCursor) &&
            ReferenceEquals(observed,_catalogObservedCursor) && ReferenceEquals(Selected,entry) &&
            ReferenceEquals(page,_catalogPage);
        bool IsCurrent() => OwnsHistoryVisit() && !_writing && _catalogRouteCurrent();
        if (!OwnsHistoryVisit()) return;
        SetRenameBasis(null);
        if (!OwnsHistoryVisit()) return;
        _history.ItemsSource = null;
        if (!IsCurrent() || entry is null ||
            (_catalogNonce is null ? string.IsNullOrWhiteSpace(revision) : cursor is null)) return;
        var id = entry.Id;
        try
        {
            if (_catalogNonce is { } nonce)
            {
                if (page is null || floor is not { } verifiedAt) return;
                floor=RequireCatalogReadFloor(floor);
                var result=await SqlServerWorkspaceNavigation.CatalogOwnedHistoryAsync(
                    _connectionString,nonce,entry,page,verifiedAt,floor,token,inspectRename:_renameButton is not null);
                if (!IsCurrent()) return;
                if (!result.Cursor.IsCompletedContinuationOf(cursor!) ||
                    !result.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(floor)))
                    throw new System.Data.DBConcurrencyException("Снимок истории цен устарел.");
                _catalogObservedCursor=result.Cursor;
                _history.ItemsSource=result.Rows;
                if (OwnsSelectedRename(entry,page,result.Cursor)) SetRenameBasis(result.Rename);
            }
            else
            {
                var rows=await Task.Run(()=>SqlServerWorkspaceNavigation.PriceHistory(_connectionString, id, revision, token), token);
                if (IsCurrent()) _history.ItemsSource = rows;
            }
        }
        catch (System.Data.DBConcurrencyException)
        {
            if (IsCurrent())
            {
                var generation = _request + 1;
                if (!InvalidatePage()) return;
                _items.ItemsSource = null;
                if (PageInvalidationCurrent(generation))
                    _count.Text = "Каталог изменился. Нажмите «Обновить».";
            }
        }
        catch (Exception ex)
        {
            if (IsCurrent()) WorkspaceWindowUi.Error(this, ex, "История цен");
        }
    }

    private (string Name,string Unit)? PromptRename(SqlServerWorkspaceNavigation.CatalogEntry item,Func<bool> current)
    {
        var name = new PromptDialog("Переименовать", "Наименование", item.Name) { Owner = this };
        if (name.ShowDialog()!=true || name.Value.Length==0 || !current()) return null;
        var unit = new PromptDialog("Единица измерения", "Ед. изм.", item.Unit) { Owner = this };
        if (unit.ShowDialog()!=true || !current() || (name.Value==item.Name && unit.Value==item.Unit)) return null;
        return (name.Value,unit.Value);
    }

    private async Task RenameAsync()
    {
        if (!CanWrite || Selected is not { } item) return;
        var revision = _revision;
        var generation = _request;
        var values=PromptRename(item,()=>CanWrite && generation==_request && revision==_revision && ReferenceEquals(Selected,item));
        if (values is not { } pair) return;
        var (newName,newUnit)=pair;
        if (!CanWrite || generation != _request || revision != _revision || !ReferenceEquals(Selected, item)) return;
        SqlServerCatalog.MergePreview preview;
        _previewing = true; // allow page reload/close, but not another mutation
        try
        {
            preview = await Task.Run(() => SqlServerCatalog.PreviewMerge(
                _connectionString, item.Id, newName, newUnit, revision, item.Uses));
        }
        catch (Exception ex)
        {
            if (!_closed) WorkspaceWindowUi.Error(this, ex, "Справочник");
            return;
        }
        finally { _previewing = false; }
        if (!CanWrite || generation != _request || revision != _revision || !ReferenceEquals(Selected, item)) return;
        var message = preview.Target is { } target
            ? $"Объединить «{item.Name}» ({item.Unit}, {item.Uses} поз.) с «{target.Name}» ({target.Unit}, {target.Uses} поз.)? История цен и привязки исходного элемента будут перенесены в элемент назначения."
            : $"Переименовать «{item.Name}» ({item.Unit}) в «{newName}» ({newUnit})? Связано позиций: {item.Uses}.";
        if (MessageBox.Show(this, message, "Справочник", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunCatalogWriteAsync(item, revision, generation, "Переименование", () =>
            SqlServerCatalog.UpdateCatalogItem(_connectionString, item.Id, newName, newUnit, revision, item.Uses, preview));
    }

    private async Task DeleteAsync()
    {
        if (!CanWrite || Selected is not { } item) return;
        var revision = _revision;
        var generation = _request;
        if (MessageBox.Show(this,
            $"Удалить «{item.Name}» из каталога? Привязки у {item.Uses} существующих позиций будут сняты, сами позиции останутся.",
            "Удаление", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunCatalogWriteAsync(item, revision, generation, "Удаление", () =>
            SqlServerCatalog.DeleteCatalogItem(_connectionString, item.Id, revision, item.Uses));
    }

    private async Task RunCatalogWriteAsync(SqlServerWorkspaceNavigation.CatalogEntry item,
        string revision, int generation, string caption, Action action)
    {
        if (!CanWrite || generation != _request || revision != _revision ||
            !ReferenceEquals(Selected, item))
        {
            if (!_closed) _count.Text = "Справочник изменился. Выберите позицию заново.";
            return;
        }
        _writing = true;
        try
        {
            var invalidation = _request + 1;
            if (!InvalidatePage()) return;
            _count.Text = "Сохранение…";
            if (!PageInvalidationCurrent(invalidation)) return;
            await Task.Run(action);
        }
        catch (Exception ex)
        {
            if (!_closed) WorkspaceWindowUi.Error(this, ex, caption);
        }
        finally
        {
            _writing = false;
            if (!_closed) await ReloadAsync(); // reconcile even an uncertain write; never replay it
        }
    }
}
