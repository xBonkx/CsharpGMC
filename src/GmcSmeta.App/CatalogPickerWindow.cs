using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Строка выбора «Из справочника»: отметка и количество (CatalogDialog pick=True).</summary>
public sealed class CatalogPickRow : INotifyPropertyChanged
{
    private bool _selected;
    private string _qty = "1";

    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal Price { get; init; }
    public decimal PurchasePrice { get; init; }
    internal SqlServerWorkspaceNavigation.CatalogEntry? ScopedOffer {get;init;}
    public string PriceText => Price.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));
    public string PurchaseText => ScopedOffer?.PurchaseText ?? PurchasePrice.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));

    public bool Selected { get => _selected; set { if (_selected == value) return; _selected = value; Changed(); } }
    public string Qty { get => _qty; set { _qty = value; Changed(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Выбранная позиция справочника с количеством.</summary>
public sealed record CatalogPick(long Id, string Name, string Unit, decimal Qty,
    decimal Price, decimal PurchasePrice);

/// <summary>
/// «Из справочника» (Ctrl+K): поиск по номенклатуре, отметки и количество —
/// перенос CatalogDialog(pick=True) из kp_editor.add_from_catalog.
/// </summary>
public sealed class CatalogPickerWindow : Window
{
    private const int PageSize = 200;
    private readonly string _connectionString;
    private readonly TextBox _filter = new() { MinHeight = 32, ToolTip = "Несколько слов в любом порядке" };
    private readonly TextBlock _count = WorkspaceWindowUi.Hint("");
    private readonly DataGrid _items = WorkspaceWindowUi.Table();
    private readonly GridSearchDebounce _delay;
    private IReadOnlyList<CatalogPickRow> _rows = Array.Empty<CatalogPickRow>();
    private readonly Dictionary<long, CatalogPickRow> _chosen = new();
    private readonly Button _prev;
    private readonly Button _next;
    private readonly Button _add;
    private readonly Button _selectPage;
    private readonly Button _clearPage;
    private int _page;
    private readonly GridSearchRequestSlot _pageRequest = new();
    private bool _closed;
    private bool _pageReady;
    private bool _bulkSelection;
    private readonly string _expectedRevision;

    private readonly Func<string,int,int,CancellationToken,Task<IReadOnlyList<SqlServerWorkspaceNavigation.CatalogEntry>>>? _readScoped;
    private readonly Func<bool>? _scopedOwner;
    private bool OwnerCurrent() => _scopedOwner?.Invoke()!=false;

    public IReadOnlyList<CatalogPick> Picked { get; private set; } = Array.Empty<CatalogPick>();
    internal IReadOnlyList<(SqlServerWorkspaceNavigation.CatalogEntry Entry,decimal Qty)> PickedScoped {get;private set;}=[];

    public CatalogPickerWindow(string connectionString, string targetName, string expectedRevision)
        : this(connectionString,targetName,expectedRevision,null,null) {}

    internal CatalogPickerWindow(string connectionString,string targetName,
        Func<string,int,int,CancellationToken,Task<IReadOnlyList<SqlServerWorkspaceNavigation.CatalogEntry>>> readScoped,Func<bool> scopedOwner)
        : this(connectionString,targetName,"",readScoped,scopedOwner) {}

    private CatalogPickerWindow(string connectionString,string targetName,string expectedRevision,
        Func<string,int,int,CancellationToken,Task<IReadOnlyList<SqlServerWorkspaceNavigation.CatalogEntry>>>? readScoped,Func<bool>? scopedOwner)
    {
        if (readScoped is null && string.IsNullOrWhiteSpace(expectedRevision))
            throw new ArgumentException("Не задана ревизия сметы.", nameof(expectedRevision));
        _readScoped=readScoped;
        _scopedOwner=scopedOwner;
        _connectionString = connectionString;
        _expectedRevision = expectedRevision;
        Title = "Справочник номенклатуры"; Width = 980; Height = 680;
        MinWidth = 720; MinHeight = 460; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = System.Windows.Media.Brushes.White;

        WorkspaceWindowUi.ApplyChrome(this);
        _filter.SetResourceReference(FrameworkElement.StyleProperty, "PythonSearch");
        var root = new DockPanel { Margin = WorkspaceWindowUi.Pad };
        Content = root;

        var heading = WorkspaceWindowUi.Heading($"Добавить из справочника → {targetName}");
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var hint = WorkspaceWindowUi.Hint(
            $"Куда: {targetName}. Отметьте позиции и укажите количество — цена и закуп подставятся из справочника. " +
            "Отметки сохраняются при поиске и листании.");
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        var search = ReferenceWindowUi.Search(_filter,"Поиск: несколько слов в любом порядке, например «клапан 500 250»");
        DockPanel.SetDock(search, Dock.Top);search.Margin = LayoutSpacing.Get("LayoutCompactSectionGap");
        root.Children.Add(search);

        var pager = new DockPanel { Margin = LayoutSpacing.Get("LayoutCompactSectionGap") };
        DockPanel.SetDock(pager, Dock.Top); root.Children.Add(pager);
        var nav = WorkspaceWindowUi.Buttons(
            _prev = WorkspaceWindowUi.Button("Назад", (_, _) => Navigate(-1)),
            _next = WorkspaceWindowUi.Button("Далее", (_, _) => Navigate(1)));
        _filter.TabIndex = 0;
        _prev.TabIndex = 1;
        _next.TabIndex = 2;
        _prev.IsEnabled = _next.IsEnabled = false;
        DockPanel.SetDock(nav, Dock.Right); pager.Children.Add(nav);
        pager.Children.Add(_count);

        // Массовое выделение затрагивает только загруженную страницу, не все результаты поиска.
        _selectPage = WorkspaceWindowUi.Button("Отметить страницу", (_, _) => SelectCurrentPage(true));
        _clearPage = WorkspaceWindowUi.Button("Снять на странице", (_, _) => SelectCurrentPage(false));
        _selectPage.TabIndex = 3;
        _clearPage.TabIndex = 4;
        RefreshPageSelectionActions();
        var pageSelection = WorkspaceWindowUi.Buttons(_selectPage, _clearPage);
        pageSelection.HorizontalAlignment = HorizontalAlignment.Left;
        pageSelection.Margin = LayoutSpacing.Get("LayoutCompactSectionGap");
        DockPanel.SetDock(pageSelection, Dock.Top);
        root.Children.Add(pageSelection);

        _add = WorkspaceWindowUi.Button("Добавить в КП", (_, _) => Accept());
        WorkspaceWindowUi.StyleButton(_add, primary: true, icon: "IconLabelPlus");
        _add.TabIndex = 6;
        _add.IsEnabled = false;
        var cancel = WorkspaceWindowUi.Button("Отмена", (_, _) => DialogResult = false);
        cancel.IsCancel = true;
        cancel.TabIndex = 7;
        var footer = WorkspaceWindowUi.Buttons(cancel,_add);
        footer.Margin = LayoutSpacing.Get("LayoutCompactFooterGap");
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        _items.TabIndex = 5;
        _items.IsReadOnly = false;
        _items.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = "✓", Width = 37,
            Binding = new Binding(nameof(CatalogPickRow.Selected))
                { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        });
        _items.Columns.Add(ReadOnly(WorkspaceWindowUi.Column("Наименование", nameof(CatalogPickRow.Name))));
        _items.Columns.Add(ReadOnly(WorkspaceWindowUi.Column("Ед.", nameof(CatalogPickRow.Unit), 70)));
        _items.Columns.Add(new DataGridTextColumn
        {
            Header = "Кол-во", Width = 90,
            Binding = new Binding(nameof(CatalogPickRow.Qty))
                { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        });
        _items.Columns.Add(ReadOnly(WorkspaceWindowUi.Column("Цена", nameof(CatalogPickRow.PriceText), 110)));
        _items.Columns.Add(ReadOnly(WorkspaceWindowUi.Column("Закуп.", nameof(CatalogPickRow.PurchaseText), 110)));
        foreach (var col in _items.Columns.OfType<DataGridTextColumn>())
            if (col.Header?.ToString() == "Кол-во") WorkspaceWindowUi.StyleColumn(col, TextAlignment.Right);
        TableColumnMenu.SetProtect(_items, "Наименование|Кол-во");
        TableColumnMenu.SetKey(_items, "catalog-picker");
        _items.CanUserReorderColumns = true;
        _items.ItemsSource = _rows;
        root.Children.Add(_items);

        _delay = GridSearchDebounce.Create(() => { _page = 0; _ = ReloadAsync(); },
            () => !_closed, delayMs: 220);
        _filter.TextChanged += (_, _) =>
        {
            if (_closed) return;
            InvalidatePage();
            _count.Text = "Поиск…";
            _delay.Restart();
        };
        Loaded += async (_, _) => { _filter.Focus(); await ReloadAsync(); };
        Closed += (_, _) =>
        {
            _closed = true;
            _delay.Stop();
            _pageRequest.Cancel();
            _pageReady = false;
            RefreshPageSelectionActions();
            ReleasePage();
            _chosen.Clear();
        };
    }

    private static DataGridColumn ReadOnly(DataGridColumn column)
    {
        column.IsReadOnly = true;
        return column;
    }

    private bool CanChangeCurrentPageSelection() =>
        !_closed && _pageReady && _rows.Count > 0 && OwnerCurrent();

    private void RefreshPageSelectionActions() =>
        _selectPage.IsEnabled = _clearPage.IsEnabled = CanChangeCurrentPageSelection();

    private void InvalidatePage()
    {
        _pageRequest.Cancel();
        _pageReady = false;
        _add.IsEnabled = false;
        _prev.IsEnabled = _next.IsEnabled = false;
        RefreshPageSelectionActions();
    }

    private bool CommitPageEdit()
    {
        if (GridEditInteraction.TryCommitEditor(_items)) return true;
        _count.Text = "Завершите редактирование количества и повторите поиск.";
        return false;
    }

    private void ReleasePage()
    {
        foreach (var row in _rows) row.PropertyChanged -= SelectedRowChanged;
        _rows = Array.Empty<CatalogPickRow>();
        _items.ItemsSource = _rows;
    }

    private void Navigate(int step)
    {
        if (_closed || !_pageReady || !CommitPageEdit()) return;
        _page = Math.Max(0, _page + step);
        _ = ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        if (_closed) return;
        _delay.Stop();
        InvalidatePage();
        if (!CommitPageEdit()) return;
        SavePageState();
        ReleasePage();
        using var request = _pageRequest.Begin();
        var token = request.Token;
        try
        {
            _count.Text = "Загрузка…";
            var search = _filter.Text;
            var skip = _page * PageSize;
            // 201st row is a cheap look-ahead; no expensive COUNT over the catalog.
            var rows=_readScoped is { } read
                ? await read(search,skip,PageSize+1,token)
                : (await Task.Run(() => SqlServerWorkspaceNavigation.CatalogSnapshot(
                    _connectionString, search, skip, PageSize + 1, _expectedRevision,
                    includeUsageCount: false, token: token), token)).Rows;
            if (_closed || !request.IsCurrent) return;
            if (!OwnerCurrent()) return;
            var page = new List<CatalogPickRow>(Math.Min(rows.Count, PageSize));
            foreach (var entry in rows.Take(PageSize))
            {
                var row = _chosen.TryGetValue(entry.Id, out var kept) ? kept : new CatalogPickRow
                {
                    Id = entry.Id, Name = entry.Name, Unit = entry.Unit,
                    Price = entry.Price, PurchasePrice = entry.PurchasePrice,
                    ScopedOffer = _readScoped is null ? null : entry,
                };
                // Reused selections can return from other pages; avoid duplicate subscriptions.
                row.PropertyChanged -= SelectedRowChanged;
                row.PropertyChanged += SelectedRowChanged;
                page.Add(row);
            }
            _rows = page;
            _items.ItemsSource = _rows;
            _pageReady = true;
            _add.IsEnabled = true;
            _prev.IsEnabled = _page > 0;
            _next.IsEnabled = rows.Count > PageSize;
            RefreshPageSelectionActions();
            RefreshSelectionCount();
        }
        catch (Exception ex)
        {
            if (!_closed && request.IsCurrent)
            {
                _count.Text = "Поиск не завершён. Измените запрос или откройте справочник заново.";
                WorkspaceWindowUi.Error(this, ex, Title);
            }
        }
    }

    private void SelectedRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_closed || e.PropertyName != nameof(CatalogPickRow.Selected) || sender is not CatalogPickRow row)
            return;
        if (row.Selected) _chosen[row.Id] = row;
        else _chosen.Remove(row.Id);
        if (_pageReady && !_bulkSelection) RefreshSelectionCount();
    }

    private void RefreshSelectionCount() =>
        _count.Text = $"Страница {_page + 1} · {_rows.Count} записей · отмечено: {_chosen.Count}";

    /// <summary>Только текущая страница; выбор на других страницах не сбрасывается.</summary>
    internal static void SetSelectedOnPage(IEnumerable<CatalogPickRow> rows, bool selected)
    {
        foreach (var row in rows) row.Selected = selected;
    }

    private void SelectCurrentPage(bool selected)
    {
        if (_bulkSelection) return;
        var page = _rows;
        if (!CanChangeCurrentPageSelection() || !CommitPageEdit() ||
            !ReferenceEquals(_rows, page) || !CanChangeCurrentPageSelection())
        {
            RefreshPageSelectionActions();
            return;
        }
        // Individual bindings still receive actual selection changes; the page
        // counter is painted only once after the batch, not once per row.
        _bulkSelection = true;
        try { SetSelectedOnPage(_rows, selected); }
        finally { _bulkSelection = false; }
        SavePageState();
        RefreshSelectionCount();
    }

    /// <summary>Перед сменой страницы/поиска запоминаем отметки и количество.</summary>
    private void SavePageState()
    {
        foreach (var row in _rows)
        {
            if (row.Selected) _chosen[row.Id] = row;
            else _chosen.Remove(row.Id);
        }
    }

    private void Accept()
    {
        if (_closed || !_pageReady || !OwnerCurrent() || !CommitPageEdit() || !OwnerCurrent()) return;
        SavePageState();
        if (_chosen.Count == 0)
        {
            MessageBox.Show(this, "Отметьте хотя бы одну позицию.", Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var picked = new List<CatalogPick>();
        var scoped=new List<(SqlServerWorkspaceNavigation.CatalogEntry Entry,decimal Qty)>();
        foreach (var row in _chosen.Values)
        {
            if (!TryQty(row.Qty, out var qty) || qty <= 0)
            {
                MessageBox.Show(this, $"Количество для «{row.Name}» должно быть больше нуля.", Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if(_readScoped is not null)
            {
                if(row.ScopedOffer is not {EstimateOffer:not null} offer)
                {
                    MessageBox.Show(this,$"Цена позиции «{row.Name}» не подтверждена. Снимите отметку или обновите выбор.",Title,
                        MessageBoxButton.OK,MessageBoxImage.Information);
                    return;
                }
                scoped.Add((offer,qty));
            }
            picked.Add(new CatalogPick(row.Id, row.Name, row.Unit, qty, row.Price, row.PurchasePrice));
        }
        if(!OwnerCurrent()) return;
        Picked = picked;
        PickedScoped=Array.AsReadOnly(scoped.ToArray());
        DialogResult = true;
    }

    private static bool TryQty(string text, out decimal qty)
    {
        var parsed = GmcSmeta.Core.NumberText.Parse(text);
        qty = parsed.GetValueOrDefault();
        return parsed.HasValue;
    }
}
