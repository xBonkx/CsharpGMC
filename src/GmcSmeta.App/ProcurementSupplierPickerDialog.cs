using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

internal sealed class ProcurementSupplierPickerDialog : Window
{
    private sealed record Entry(SqlSupplierChoice Choice)
    {
        public string Caption => $"#{Choice.Id}  ·  {Choice.Name}";
    }

    private readonly TextBox _search = new() { MaxLength = SqlServerSuppliers.NameLimit, MinWidth = 240 };
    private readonly ListBox _list = new() { DisplayMemberPath = nameof(Entry.Caption), Height = 290 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _next = new() { Content = "Дальше", IsEnabled = false };
    private readonly Button _choose = new() { Content = "Назначить", IsEnabled = false };
    private readonly Func<string,long,CancellationToken,Task<SqlSupplierChoice.DirectoryPage>> _read;
    private readonly Func<bool> _contextCurrent;
    private CancellationTokenSource? _request;
    private Entry[]? _offered;
    private long? _nextAfter;
    private bool _closed;
    internal SqlSupplierChoice? Choice { get; private set; }
    internal string? RequestedName { get; private set; }

    internal ProcurementSupplierPickerDialog(string initial,
        Func<string,long,CancellationToken,Task<SqlSupplierChoice.DirectoryPage>> read, Func<bool> contextCurrent, bool allowCreate = true)
    {
        _read = read;
        _contextCurrent = contextCurrent;
        Title = "Поставщик для выделенных";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 590;
        MinWidth = 420;
        SizeToContent = SizeToContent.Height;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(FontSizeProperty, "UiBodySize");

        var form = new StackPanel();
        form.SetResourceReference(MarginProperty,"LayoutFormDialogMargin");
        form.Children.Add(DynamicFormLayout.Secondary("Найдите поставщика и выберите нужную запись по имени и номеру.",
            "LayoutFormGroupHeadingGap"));
        var tools = new WrapPanel();
        _search.Text = initial.Length <= _search.MaxLength ? initial : "";
        AutomationProperties.SetName(_search,"Поиск поставщика по имени");
        DynamicFormLayout.Field(_search);
        tools.Children.Add(_search);
        Button find = new() { Content = "Найти", IsDefault = true };
        Configure(find);
        find.Click += async (_, _) => await LoadAsync(0);
        tools.Children.Add(find);
        Configure(_next);
        _next.Click += async (_, _) =>
        {
            if (_nextAfter is { } id) await LoadAsync(id);
        };
        tools.Children.Add(_next);
        form.Children.Add(tools);
        AutomationProperties.SetName(_list,"Найденные поставщики");
        form.Children.Add(_list);
        form.Children.Add(_status);
        _search.TextChanged += (_, _) =>
        {
            _request?.Cancel();
            ClearPage("Нажмите «Найти», чтобы обновить список.");
        };
        _list.SelectionChanged += (_, _) => _choose.IsEnabled = _list.SelectedItem is Entry;
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        var clear = new Button { Content = "Очистить поставщика" };
        var create = new Button { Content = "Создать и назначить" };
        Configure(_choose, primary: true);
        Configure(clear);
        Configure(create);
        Configure(cancel);
        _choose.Click += (_, _) =>
        {
            if (_closed || !_contextCurrent() || _list.SelectedItem is not Entry row ||
                _offered is null || !_offered.Any(entry => ReferenceEquals(entry, row))) return;
            Choice = row.Choice;
            DialogResult = true;
        };
        clear.Click += (_, _) =>
        {
            if (_closed || !_contextCurrent()) return;
            Choice = null;
            DialogResult = true;
        };
        create.Click += (_, _) =>
        {
            if (!allowCreate || _closed || !_contextCurrent() || string.IsNullOrWhiteSpace(_search.Text)) return;
            RequestedName = _search.Text;
            DialogResult = true;
        };
        cancel.Click += (_, _) => DialogResult = false;
        actions.Children.Add(clear);
        if (allowCreate) actions.Children.Add(create);
        actions.Children.Add(cancel);
        actions.Children.Add(_choose);
        form.Children.Add(actions);
        Content = form;
        DynamicFormLayout.Apply(this);
        Loaded += (_, _) => { _search.Focus(); _search.SelectAll(); };
        Closed += (_, _) => { _closed = true; _request?.Cancel(); };
        ClearPage("Введите часть имени или оставьте поле пустым для просмотра всех записей. Поиск идёт по страницам.");
    }

    private static void Configure(Button button, bool primary = false)
    {
        button.SetResourceReference(StyleProperty, primary ? "PythonToolbarPrimary" : "PythonToolbarButton");
        button.SetResourceReference(MarginProperty, "LayoutDialogActionGap");
    }

    private void ClearPage(string status)
    {
        _offered = null;
        _list.ItemsSource = null;
        _status.Text = status;
        _nextAfter = null;
        _choose.IsEnabled = _next.IsEnabled = false;
    }

    private async Task LoadAsync(long after)
    {
        if (_closed || !_contextCurrent()) return;
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        var search = _search.Text;
        bool Current() => !_closed && !request.IsCancellationRequested && ReferenceEquals(request, _request) &&
            _search.Text == search && _contextCurrent();
        ClearPage("Поиск…");
        try
        {
            if (!Current()) return;
            var page = await _read(search,after,request.Token);
            if (!Current()) return;
            var offered = page.Choices.Select(c => new Entry(c)).ToArray();
            _list.ItemsSource = offered;
            if (!Current()) return; // a reentrant text change or newer search owns the next page
            _offered = offered;
            _nextAfter = page.NextAfterId;
            _next.IsEnabled = _nextAfter.HasValue;
            _status.Text = page.Choices.Count == 0
                ? (_next.IsEnabled ? "На этой странице нет совпадений. Нажмите «Дальше»." : "Конец списка. На этой странице нет совпадений.")
                : (_next.IsEnabled ? "Можно перейти на следующую страницу." : "Конец списка.");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (Current()) ClearPage("Не удалось прочитать справочник: " + ex.Message); }
        finally { if (ReferenceEquals(request, _request)) _request = null; }
    }
}
