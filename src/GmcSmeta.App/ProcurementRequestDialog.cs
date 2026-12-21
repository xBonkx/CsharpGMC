using System.Collections.ObjectModel;
using System.Diagnostics;
using ClosedXML.Excel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Supplier chooser, editable request preview and final Excel save (Python request_dialog.py).</summary>
public sealed class ProcurementRequestDialog : Window
{
    private sealed record SupplierChoice(string Name, int NewCount, int TotalCount)
    {
        public string Label => $"{Name} — {NewCount} не заказано из {TotalCount}";
    }

    public sealed class PreviewLine
    {
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";
        public decimal Quantity { get; set; }
        public decimal OriginalQuantity { get; init; }
        public decimal? UnitPrice { get; set; }
        public string Note { get; set; } = "";
        public string Systems { get; init; } = "";
        public IReadOnlyList<long> PositionIds { get; init; } = Array.Empty<long>();
    }

    private readonly ProcurementRequestPlanner.DocumentInfo _document;
    private readonly IReadOnlyList<SqlServerProcurement.BuyRow> _source;
    private readonly IReadOnlySet<long> _children;
    private readonly ComboBox _supplier;
    private readonly TextBox _number;
    private readonly TextBox _due;
    private readonly TextBox _note;
    private readonly CheckBox _onlyNew;
    private readonly CheckBox _merge;
    private readonly CheckBox _withPrices;
    private readonly CheckBox _mark;
    private readonly DataGrid _grid;
    private readonly TextBlock _count;
    private readonly Button _make;
    private readonly ObservableCollection<PreviewLine> _display = new();
    private CancellationTokenSource? _ownedSave;
    private int _previewVersion;

    internal sealed record OwnedPublication(string Connection, string Nonce,
        ProcurementRequestPlanner.ReportSnapshot Report, Func<bool> OwnerCurrent, Func<SqlWriteFeedCursor?> ReadFloor);
    internal OwnedPublication? ScopedPublication { get; init; }

    public bool FileSaved { get; private set; }
    public IReadOnlyList<long> MarkedIds { get; private set; } = Array.Empty<long>();
    public string RequestNumber => _number.Text.Trim();
    public string Supplier => (_supplier.SelectedItem as SupplierChoice)?.Name ?? "";
    internal bool OnlyNew => _onlyNew.IsChecked == true;
    // Scoped owners prepare the exact complete intent before publishing Excel.
    // The delegate performs local validation only, never dispatch or SQL.
    internal Func<string, bool, IReadOnlyList<long>, string, Task<SqlWritePreparedCommand>>? PrepareMarking { get; init; }
    internal SqlWritePreparedCommand? PreparedMarking { get; private set; }

    public ProcurementRequestDialog(
        ProcurementRequestPlanner.DocumentInfo document,
        IReadOnlyList<SqlServerProcurement.BuyRow> source,
        IReadOnlySet<long> childIds, string nextNumber, string preferredSupplier)
    {
        _document = document;
        _source = source;
        _children = childIds;
        Title = "Заявка поставщику";
        Width = 1000;
        Height = 700;
        MinWidth = 720;
        MinHeight = 490;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ProcurementDialogChrome.Apply(this);
        Background = System.Windows.Media.Brushes.White;

        var root = new Grid { Margin = ProcurementDialogChrome.RequestOuter };
        for (var i = 0; i < 5; i++)
            root.RowDefinitions.Add(new RowDefinition
            { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Content = root;
        var heading = new StackPanel();
        heading.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogIntroGap");
        heading.Children.Add(ProcurementDialogChrome.Heading("Заявка поставщику"));
        heading.Children.Add(DynamicFormLayout.Secondary(document.ObjectName + " · " + document.Title,
            "LayoutFormLabelFieldGap"));
        root.Children.Add(heading);

        var form = new WrapPanel { Margin = ProcurementDialogChrome.SectionGap };
        static StackPanel Field(string caption, Control control, int width)
        {
            var wrapper = new StackPanel
            {
                Width = width, Margin = LayoutSpacing.Get("LayoutRequestFieldGap")
            };
            wrapper.Children.Add(DynamicFormLayout.Secondary(caption, "LayoutDialogListItemGap"));
            DynamicFormLayout.Field(control);
            System.Windows.Automation.AutomationProperties.SetName(control, caption);
            wrapper.Children.Add(control);
            return wrapper;
        }
        var all = ProcurementRequestPlanner.SupplierCounts(source, childIds, onlyNew: false);
        var fresh = ProcurementRequestPlanner.SupplierCounts(source, childIds)
            .ToDictionary(x => x.Supplier, x => x.Count, StringComparer.Ordinal);
        _supplier = new ComboBox
        {
            ItemsSource = all.Select(x => new SupplierChoice(
                x.Supplier, fresh.GetValueOrDefault(x.Supplier), x.Count)).ToArray(),
            DisplayMemberPath = nameof(SupplierChoice.Label),
            MaxDropDownHeight = 420, IsTextSearchEnabled = true
        };
        TextSearch.SetTextPath(_supplier, nameof(SupplierChoice.Label));
        _supplier.SelectionChanged += (_, _) => Rebuild();
        form.Children.Add(Field("Поставщик", _supplier, 380));
        _number = new TextBox { Text = nextNumber };
        form.Children.Add(Field("Номер заявки", _number, 120));
        _due = new TextBox { ToolTip = "например: до 15.11.2026 или «как можно скорее»" };
        form.Children.Add(Field("Срок поставки", _due, 195));
        _note = new TextBox { ToolTip = "Доставка на объект / самовывоз, контакт для связи…" };
        form.Children.Add(Field("Примечание", _note, 225));
        Grid.SetRow(form, 1);
        root.Children.Add(form);

        var options = new WrapPanel();
        options.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormGroupSeparatorGap");
        _onlyNew = new CheckBox { Content = "Только ещё не заказанное",
            ToolTip = "Строки со статусом «Заказано», «Оплачено», «На складе»… в заявку не попадут",
            IsChecked = true, Margin = LayoutSpacing.Get("LayoutRequestOptionGap") };
        _merge = new CheckBox { Content = "Одинаковые из разных систем — одной строкой",
            IsChecked = true, Margin = LayoutSpacing.Get("LayoutRequestOptionGap") };
        _withPrices = new CheckBox { Content = "С ценами (наш закуп)",
            ToolTip = "Обычно заявку шлют без цен — поставщик сам выставит счёт",
            Margin = LayoutSpacing.Get("LayoutRequestOptionGap") };
        _mark = new CheckBox { Content = "Отметить строки «Заказано» с номером заявки",
            IsChecked = true, Margin = LayoutSpacing.Get("LayoutRequestOptionGap") };
        options.Children.Add(_onlyNew);
        options.Children.Add(_merge);
        options.Children.Add(_withPrices);
        options.Children.Add(_mark);
        _onlyNew.Checked += (_, _) => Rebuild();
        _onlyNew.Unchecked += (_, _) => Rebuild();
        _merge.Checked += (_, _) => Rebuild();
        _merge.Unchecked += (_, _) => Rebuild();
        Grid.SetRow(options, 2);
        root.Children.Add(options);

        _grid = new DataGrid
        {
            ItemsSource = _display, AutoGenerateColumns = false,
            CanUserAddRows = false, CanUserDeleteRows = false,
            MinRowHeight = 27, GridLinesVisibility = DataGridGridLinesVisibility.All,
            SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
            ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader,
            HeadersVisibility = DataGridHeadersVisibility.Column
        };
        void Col(string title, string property, int width, bool readOnly)
        {
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = title,
                MinWidth = width == 0 ? 180 : 0,
                Width = width == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star)
                                  : new DataGridLength(width),
                IsReadOnly = readOnly,
                Binding = new Binding(property)
                {
                    Mode = readOnly ? BindingMode.OneWay : BindingMode.TwoWay,
                    UpdateSourceTrigger = UpdateSourceTrigger.LostFocus,
                    ValidatesOnExceptions = true
                }
            });
        }
        Col("Наименование", nameof(PreviewLine.Name), 0, false);
        Col("Ед.", nameof(PreviewLine.Unit), 55, false);
        Col("Кол-во", nameof(PreviewLine.Quantity), 80, false);
        Col("Закуп, ед.", nameof(PreviewLine.UnitPrice), 100, false);
        Col("Примечание", nameof(PreviewLine.Note), 165, false);
        Col("Системы", nameof(PreviewLine.Systems), 165, true);
        ProcurementDialogChrome.Table(_grid);
        foreach (var column in _grid.Columns.OfType<DataGridTextColumn>())
            ProcurementDialogChrome.Column(column, column.Header?.ToString() switch
            {
                "Ед." or "Кол-во" => TextAlignment.Center,
                "Закуп, ед." => TextAlignment.Right,
                _ => TextAlignment.Left
            });
        PreviewGridPaste.Install<PreviewLine>(_grid, nameof(PreviewLine.Name), nameof(PreviewLine.Unit), nameof(PreviewLine.Quantity), nameof(PreviewLine.UnitPrice), nameof(PreviewLine.Note));
        TableColumnMenu.SetProtect(_grid, "Наименование|Ед.|Кол-во|Закуп, ед.");
        TableColumnMenu.SetKey(_grid, "procurement-request-preview");
        Grid.SetRow(_grid, 3);
        root.Children.Add(_grid);

        var footer = new DockPanel { Margin = ProcurementDialogChrome.FooterGap };
        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right
        };
        _make = new Button
        {
            Content = "Сформировать заявку (Excel)",
            MinWidth = 210
        };
        _make.Click += Make;
        buttons.Children.Add(_make);
        var cancel = new Button
        {
            Content = "Закрыть", MinWidth = 90
        };
        _make.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        ProcurementDialogChrome.Buttons(_make, cancel, "ProcurementRequestPrimary", allowDefault: false);
        _supplier.TabIndex = 0;
        _number.TabIndex = 1;
        _due.TabIndex = 2;
        _note.TabIndex = 3;
        _onlyNew.TabIndex = 4;
        _merge.TabIndex = 5;
        _withPrices.TabIndex = 6;
        _mark.TabIndex = 7;
        _grid.TabIndex = 8;
        _make.TabIndex = 9;
        cancel.TabIndex = 10;
        _make.SetResourceReference(ContentControl.ContentTemplateProperty, "IconLabelExcel");
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        _count = ProcurementDialogChrome.Hint("");
        _count.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(_count);
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);

        var select = _supplier.Items.OfType<SupplierChoice>()
            .FirstOrDefault(x => x.Name == preferredSupplier);
        _supplier.SelectedItem = select ?? _supplier.Items.OfType<SupplierChoice>().FirstOrDefault();
        Rebuild();
        Loaded += (_, _) => _supplier.Focus();
    }

    private void Rebuild()
    {
        if (_display is null || _onlyNew is null || _merge is null ||
            _count is null || _make is null)
            return;
        ++_previewVersion;
        _display.Clear();
        var supplier = Supplier;
        if (supplier.Length > 0)
            foreach (var p in ProcurementRequestPlanner.CreateRows(_source, _children, supplier,
                         _onlyNew.IsChecked == true, _merge.IsChecked == true))
                _display.Add(new PreviewLine
                {
                    Name = p.Name, Unit = p.Unit, Quantity = p.Quantity,
                    OriginalQuantity = p.Quantity, UnitPrice = p.UnitPrice,
                    Note = p.Note, Systems = p.SystemsText,
                    PositionIds = p.PositionIds.ToArray()
                });
        _count.Text = _display.Count == 0
            ? "Нет строк: назначьте поставщика или снимите «Только ещё не заказанное»."
            : $"В заявке строк: {_display.Count} · кол-во и примечания можно изменить перед выгрузкой.";
        _make.IsEnabled = _display.Count != 0;
    }

    protected override void OnClosed(EventArgs e)
    {
        _ownedSave?.Cancel();
        base.OnClosed(e);
    }

    private async void Make(object sender, RoutedEventArgs args)
    {
        if (_ownedSave is not null) return;
        if (!GridEditInteraction.TryCommitEditor(_grid))
        {
            MessageBox.Show(this, "Исправьте ошибки в таблице.", "Заявка");
            return;
        }
        if (_display.Any(x => string.IsNullOrWhiteSpace(x.Name) ||
                              string.IsNullOrWhiteSpace(x.Unit) ||
                              x.Quantity <= 0m || x.Quantity > 1_000_000_000m ||
                              decimal.Round(x.Quantity, 6) != x.Quantity ||
                              x.UnitPrice < 0m))
        {
            MessageBox.Show(this, "Проверьте наименования, ед., количества и цены.", "Заявка");
            return;
        }
        if (_mark.IsChecked == true && _display.Any(x => x.Quantity != x.OriginalQuantity))
        {
            MessageBox.Show(this, "Изменённое количество в печатной заявке не равно " +
                "количеству исходных строк. Снимите «Отметить строки Заказано», " +
                "чтобы не отметить заказанной полную позицию по ошибке.", "Частичная заявка");
            return;
        }
        string CurrentNumber() => string.IsNullOrWhiteSpace(_number.Text) ? "б/н" : _number.Text.Trim();
        var number = CurrentNumber();
        var rows = _display.Select(x =>
        {
            var line = new ProcurementRequestPlanner.RequestRow
            {
                Name = x.Name, Unit = x.Unit, Quantity = x.Quantity,
                UnitPrice = x.UnitPrice, Note = x.Note
            };
            line.PositionIds.AddRange(x.PositionIds);
            return line;
        }).ToArray();
        var supplier = Supplier;
        var day = DateTime.Today;
        var due = _due.Text.Trim();
        var note = _note.Text.Trim();
        var withPrices = _withPrices.IsChecked == true;
        var mark = _mark.IsChecked == true;
        var marked = mark
            ? rows.SelectMany(r => r.PositionIds).Distinct().ToArray()
            : Array.Empty<long>();
        var filename = $"Заявка №{number} {supplier} {_document.ObjectName} {day:dd.MM.yyyy}.xlsx";
        var author = Environment.UserName;
        XLWorkbook Render() => ProcurementRequestExcel.Create(_document, supplier, number, day,
            due, note, author, rows, withPrices);
        if (ScopedPublication is { } owned)
        {
            var options = new ProcurementRequestPlanner.SupplierWorkbookOptions(supplier, OnlyNew,
                _merge.IsChecked == true, withPrices, number == owned.Report.Number);
            var preview = _previewVersion;
            bool SameCopy() => preview == _previewVersion && Supplier == options.Supplier && OnlyNew == options.OnlyNew &&
                (_merge.IsChecked == true) == options.Merge && (_withPrices.IsChecked == true) == withPrices &&
                (_mark.IsChecked == true) == mark && CurrentNumber() == number && _due.Text.Trim() == due &&
                _note.Text.Trim() == note && DateTime.Today == day;
            await SaveOwnedWorkbookAsync(owned, options, filename, Render, SameCopy, marked, number);
            return;
        }
        var success = XlsxExport.SaveCreatedWorkbook(this, filename, Render);
        if (!success) return;
        CompleteSave(marked, null);
    }

    private async Task SaveOwnedWorkbookAsync(OwnedPublication owned, ProcurementRequestPlanner.SupplierWorkbookOptions options,
        string filename, Func<XLWorkbook> render, Func<bool> sameCopy, IReadOnlyList<long> marked,
        string number)
    {
        using var cancellation = new CancellationTokenSource();
        _ownedSave = cancellation;
        var token = cancellation.Token;
        var owner = Owner;
        ExportFilePublication.PreparedExport? staged = null;
        Control[] inputs = [_supplier, _number, _due, _note, _onlyNew, _merge, _withPrices, _mark, _grid, _make];
        var enabled = inputs.Select(control => control.IsEnabled).ToArray();
        bool IsCurrent() => !token.IsCancellationRequested && ReferenceEquals(cancellation, _ownedSave) &&
            IsLoaded && IsVisible && ReferenceEquals(owner, Owner) && owned.OwnerCurrent() && sameCopy();
        try
        {
            foreach (var input in inputs) input.IsEnabled = false;
            if (!IsCurrent()) return;
            SqlWritePreparedCommand? prepared = null;
            if (marked.Count != 0)
            {
                try
                {
                    if (PrepareMarking is not { } prepare)
                        throw new InvalidOperationException("Для этой заявки не подключена запись статусов.");
                    prepared = await prepare(options.Supplier, options.OnlyNew, marked, number);
                }
                catch (Exception ex)
                {
                    if (IsCurrent())
                        MessageBox.Show(this, "Весь пакет отметки недоступен: " + ex.Message +
                            "\nМожно снять «Отметить строки Заказано» и сохранить только Excel.", "Заявка");
                    return;
                }
                if (!IsCurrent()) return;
            }
            var path = ContractDocumentSave.Destination(this, "Сохранить в Excel", "Excel (*.xlsx)|*.xlsx",
                ".xlsx", XlsxExport.SanitizeFileName(filename));
            if (path is null || !IsCurrent()) return;
            staged = await Task.Run(() => ExportFilePublication.Stage(path, stream =>
            {
                token.ThrowIfCancellationRequested();
                using var workbook = render();
                if (workbook.Worksheets.Count == 0) throw new InvalidOperationException("В книге нет листов.");
                workbook.SaveAs(stream);
            }), token);
            if (!IsCurrent()) return;
            var verified = await ProcurementRequestPlanner.VerifyOwnedSupplierWorkbookAsync(
                owned.Connection, owned.Nonce, owned.Report, options, token);
            if (!IsCurrent() || !verified.IsCompletedContinuationOf(owned.ReadFloor())) return;
            // No Dispatcher yield between file replacement and handing the
            // already prepared optional mark back to its original owner.
            staged.Publish();
            CompleteSave(marked, prepared);
            staged = null; // Publish already released the temporary file.
            _ = Task.Run(() =>
            {
                try { using var viewer = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch { /* A missing or slow viewer cannot affect the saved file or status handoff. */ }
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsLoaded && IsVisible && !token.IsCancellationRequested)
                MessageBox.Show(this, ex.Message, "Экспорт", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            // A refused or cancelled export may still own a file on a slow share.
            // Staging and publication are done at this point; only the temp is touched.
            if (staged is not null) await Task.Run(staged.Dispose);
            _ownedSave = null;
            if (IsLoaded && IsVisible)
            {
                for (var i = 0; i < inputs.Length; i++) inputs[i].IsEnabled = enabled[i];
                _make.IsEnabled = _display.Count != 0;
            }
        }
    }

    private void CompleteSave(IReadOnlyList<long> marked, SqlWritePreparedCommand? prepared)
    {
        FileSaved = true;
        MarkedIds = marked;
        PreparedMarking = prepared;
        DialogResult = true;
    }
}
