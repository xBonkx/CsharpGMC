using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>
/// Python proc_dialogs.MovementDialog: one dated movement for many positions,
/// with editable quantities, optional document/recipient and direct-to-site flag.
/// Does not touch the database until the caller commits the complete batch.
/// </summary>
public sealed class ProcurementMovementDialog : Window
{
    public enum ReceiptMode { Ordinary, ScopedFirst, ScopedSecond, ScopedThird, ScopedObjectReturn }
    private readonly ReceiptMode _receiptMode;
    public sealed class Line
    {
        public long PositionId { get; init; }
        public string Name { get; init; } = "";
        public string Unit { get; init; } = "";
        public decimal Planned { get; init; }
        public decimal Received { get; init; }
        public decimal Issued { get; init; }
        public decimal Quantity { get; set; }
    }

    private readonly DataGrid _grid;
    private readonly DatePicker _date;
    private DateTime? _acceptedMovementDate;
    private (string Document, string Note, bool DirectToSite)? _acceptedMovementDetails;
    private readonly TextBox _document;
    private readonly TextBox _note;
    private readonly CheckBox _direct;
    private readonly ObservableCollection<Line> _lines;
    private readonly string _kind;

    public IReadOnlyList<SqlServerProcurement.MovementInput> Items { get; private set; } =
        Array.Empty<SqlServerProcurement.MovementInput>();
    // Before confirmation, expose only valid visible input to the held-dialog
    // view. After confirmation, return the accepted date, not the live picker.
    public DateTime? MovementDate => _acceptedMovementDate ??
        (KsCreateActDialog.TryParseVisibleDate(_date, out var date) ? date.Date : null);
    public string Document => _acceptedMovementDetails?.Document ?? _document.Text.Trim();
    public string Note => _acceptedMovementDetails?.Note ?? _note.Text.Trim();
    public bool DirectToSite => _acceptedMovementDetails?.DirectToSite ?? (_direct.IsChecked == true);

    public ProcurementMovementDialog(string kind,
        IReadOnlyList<ProcurementPreviewRow> rows,
        SqlServerProcurement.MovementHistoryRow? edit = null, string defaultDocument = "", ReceiptMode receiptMode = ReceiptMode.Ordinary)
    {
        if (rows.Count == 0) throw new ArgumentException("Нет позиций для проведения движения.");
        if (receiptMode != ReceiptMode.Ordinary && (kind != (receiptMode==ReceiptMode.ScopedObjectReturn?"back":"in") || edit is not null || rows.Count != 1))
            throw new ArgumentException("Движение S-01 относится к одной позиции.");
        _kind = kind;
        _receiptMode = receiptMode;
        Title = edit is null ? SqlServerProcurement.MovementKindLabel(kind) :
            "Изменить движение — " + SqlServerProcurement.MovementKindLabel(kind);
        Width = 900;
        Height = 560;
        MinWidth = 650;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ProcurementDialogChrome.Apply(this);
        Background = System.Windows.Media.Brushes.White;

        var root = new Grid { Margin = ProcurementDialogChrome.Outer };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Content = root;

        var head = new StackPanel();
        head.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogIntroGap");
        head.Children.Add(ProcurementDialogChrome.Heading($"{Title} — позиций: {rows.Count}"));
        head.Children.Add(new TextBlock
        {
            Text = kind switch
            {
                "in" when receiptMode==ReceiptMode.ScopedFirst => "Можно принять весь объём или часть. Следующий приход возможен только при отдельном разрешении сервера и подтверждённой первой поставке.",
                "in" when receiptMode==ReceiptMode.ScopedThird => "Два исходных прихода подтверждены. Можно принять не больше остатка; перед записью программа снова проверит оба прихода и движения.",
                "in" when receiptMode==ReceiptMode.ScopedSecond => "Можно принять не больше остатка. При проведении программа проверит исходный приход, его квитанцию и отсутствие других движений/отгрузки.",
                "in" => "По умолчанию — сколько ещё не пришло. Можно провести частичную поставку.",
                "out" => "По умолчанию — сколько ещё не выдано. Выдача попадёт в ведомость объекта.",
                "back" when receiptMode==ReceiptMode.ScopedObjectReturn => "Подтверждены исходный приход и выдача. Введите не больше выданного количества; перед записью оба движения будут проверены снова.",
                "back" => "Введите количество, возвращённое с объекта.",
                _ => "Введите количество, возвращённое поставщику."
            },
            Margin = LayoutSpacing.Get("LayoutCompactTopGap"),
            TextWrapping = TextWrapping.Wrap
        });
        root.Children.Add(head);

        var form = new Grid { Margin = ProcurementDialogChrome.SectionGap };
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 155 });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        for (var i = 0; i < 3; i++)
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        static void At(Grid panel, UIElement control, int row, int col)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, col);
            if (control is FrameworkElement element)
                element.SetResourceReference(FrameworkElement.MarginProperty, col == 0 ? "LayoutFormLabelMargin" : "LayoutFormFieldMargin");
            if (control is Control input) DynamicFormLayout.Field(input);
            panel.Children.Add(control);
        }
        _date = new DatePicker
        {
            SelectedDate = edit?.Date ?? DateTime.Today,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxWidth = 180
        };
        _document = new TextBox
        {
            Text = edit?.Document ?? defaultDocument,
            ToolTip = kind == "in" ? "УПД № / накладная №" : "накладная (необязательно)",

        };
        _note = new TextBox
        {
            Text = edit?.Note ?? "",

        };
        System.Windows.Automation.AutomationProperties.SetName(_date, "Дата");
        System.Windows.Automation.AutomationProperties.SetName(_document, "Документ");
        System.Windows.Automation.AutomationProperties.SetName(_note, kind == "out" ? "Получатель" : "Примечание");
        At(form, new TextBlock { Text = "Дата", TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, 0, 0);
        At(form, _date, 0, 1);
        At(form, new TextBlock { Text = "Документ", VerticalAlignment = VerticalAlignment.Center }, 1, 0);
        At(form, _document, 1, 1);
        At(form, new TextBlock
        {
            Text = kind == "out" ? "Получатель" : "Примечание",
            VerticalAlignment = VerticalAlignment.Center
        }, 2, 0);
        At(form, _note, 2, 1);
        Grid.SetRow(form, 1);
        root.Children.Add(form);

        _lines = new ObservableCollection<Line>(rows.Select(row => new Line
        {
            PositionId = row.PositionId,
            Name = row.BuyName,
            Unit = row.Unit,
            Planned = row.QuantityValue,
            Received = row.ReceivedValue,
            Issued = row.IssuedValue,
            Quantity = edit is not null ? edit.Qty :
                kind == "in" ? Math.Max(0m, row.QuantityValue - row.ReceivedValue) :
                kind == "out" ? Math.Max(0m, row.QuantityValue - row.IssuedValue) : 0m
        }));
        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            CanUserAddRows = false,
            CanUserDeleteRows = false,
            IsReadOnly = false,
            ItemsSource = _lines,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            SelectionUnit = DataGridSelectionUnit.Cell, SelectionMode = DataGridSelectionMode.Extended,
            ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader,
            MinRowHeight = 27,
            GridLinesVisibility = DataGridGridLinesVisibility.All
        };
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Наименование", Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 180,
            IsReadOnly = true, Binding = new Binding(nameof(Line.Name))
        });
        foreach (var col in new[]
        {
            ("Ед.", nameof(Line.Unit), 60),
            ("По смете", nameof(Line.Planned), 85),
            ("Пришло", nameof(Line.Received), 85),
            ("Выдано", nameof(Line.Issued), 85)
        })
            _grid.Columns.Add(new DataGridTextColumn
            {
                Header = col.Item1, Width = col.Item3, IsReadOnly = true,
                Binding = new Binding(col.Item2)
            });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Количество", Width = 115,
            Binding = new Binding(nameof(Line.Quantity))
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.LostFocus,
                ValidatesOnExceptions = true
            }
        });
        ProcurementDialogChrome.Table(_grid);
        foreach (var column in _grid.Columns.OfType<DataGridTextColumn>())
            ProcurementDialogChrome.Column(column, column.Header?.ToString() switch
            {
                "Наименование" => TextAlignment.Left,
                "Ед." => TextAlignment.Center,
                _ => TextAlignment.Right
            });
        PreviewGridPaste.Install<Line>(_grid, nameof(Line.Quantity));
        TableColumnMenu.SetProtect(_grid, "Наименование|Ед.|Количество");
        TableColumnMenu.SetKey(_grid, "procurement-movement-preview");
        Grid.SetRow(_grid, 2);
        root.Children.Add(_grid);

        var footer = new DockPanel { Margin = ProcurementDialogChrome.FooterGap };
        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var save = new Button
        {
            Content = edit is null ? "Провести" : "Сохранить изменения",
            MinWidth = 135
        };
        save.Click += Accept;
        var cancel = new Button
        {
            Content = "Отмена", MinWidth = 90
        };
        save.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        ProcurementDialogChrome.Buttons(save, cancel, allowDefault: false);
        _date.TabIndex = 0;
        _document.TabIndex = 1;
        _note.TabIndex = 2;
        _grid.TabIndex = 3;
        save.TabIndex = 5;
        cancel.TabIndex = 6;
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);

        _direct = new CheckBox
        {
            Content = "Сразу на объект — приход не требуется",
            IsEnabled = kind == "out" && edit is null,
            Visibility = kind == "out" && edit is null ? Visibility.Visible : Visibility.Collapsed,
            VerticalAlignment = VerticalAlignment.Center
        };
        _direct.Content = new TextBlock { Text = "Сразу на объект — приход не требуется", TextWrapping = TextWrapping.Wrap };
        _direct.TabIndex = 4;
        footer.Children.Add(_direct);
        Grid.SetRow(footer, 3);
        root.Children.Add(footer);
        Loaded += (_, _) => { _document.Focus(); _document.SelectAll(); };
    }

    private void Accept(object sender, RoutedEventArgs e)
    {
        if (!GridEditInteraction.TryCommitEditor(_grid))
        {
            MessageBox.Show(this, "Исправьте некорректное количество.", "Движение");
            return;
        }
        if (!KsCreateActDialog.TryParseVisibleDate(_date, out var date))
        {
            MessageBox.Show(this, "Укажите дату движения.", "Движение");
            return;
        }
        if (_lines.Any(x => x.Quantity < 0m))
        {
            MessageBox.Show(this, "Количество не может быть отрицательным.", "Движение");
            return;
        }
        Items = _lines.Where(x => x.Quantity > 0m)
            .Select(x => new SqlServerProcurement.MovementInput(x.PositionId, x.Quantity))
            .ToArray();
        var validation = SqlServerProcurement.ValidateMovementBatch(Items, _kind);
        if (validation is not null)
        {
            MessageBox.Show(this, validation, "Движение", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if ((_receiptMode is ReceiptMode.ScopedSecond or ReceiptMode.ScopedThird) && _lines[0].Quantity>_lines[0].Planned-_lines[0].Received)
        {
            MessageBox.Show(this,_receiptMode==ReceiptMode.ScopedThird ? "Количество третьего прихода не может превышать остаток поставки." :
                "Количество второго прихода не может превышать остаток поставки.","Проверка",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        if(_receiptMode==ReceiptMode.ScopedObjectReturn && _lines[0].Quantity>_lines[0].Issued)
        {
            MessageBox.Show(this,"Количество возврата не может превышать выданное.", "Проверка",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        // DialogResult starts Closing; the writer must receive the values just accepted.
        _acceptedMovementDate = date.Date;
        _acceptedMovementDetails = (_document.Text.Trim(), _note.Text.Trim(), _direct.IsChecked == true);
        DialogResult = true;
        // A canceled Closing event leaves the dialog open for another attempt.
        if (DialogResult != true)
        {
            _acceptedMovementDate = null;
            _acceptedMovementDetails = null;
            Items = Array.Empty<SqlServerProcurement.MovementInput>();
        }
    }
}
