using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>OrderDialog equivalent: supplier, source, stage, references and payment date.</summary>
public sealed class ProcurementOrderDialog : Window
{
    private sealed record Choice(string Label, string? Code)
    {
        public override string ToString() => Label;
    }
    private readonly bool _single;
    private readonly ComboBox _source;
    private readonly ComboBox _supplier;
    private readonly ComboBox _stage;
    private readonly TextBox _order;
    private readonly CheckBox _clearOrder;
    private readonly TextBox _invoice;
    private readonly CheckBox _clearInvoice;
    private readonly CheckBox _setPayment;
    private readonly CheckBox _clearPayment;
    private readonly DatePicker _payment;

    public string? Source => (_source.SelectedItem as Choice)?.Code;
    public string? Supplier => _single || !string.IsNullOrWhiteSpace(_supplier.Text) ?
        _supplier.Text.Trim() : null;
    public string? Stage => (_stage.SelectedItem as Choice)?.Code;
    public string? OrderRef => _clearOrder.IsChecked == true ? string.Empty :
        _single || !string.IsNullOrWhiteSpace(_order.Text) ? _order.Text.Trim() : null;
    public string? InvoiceRef => _clearInvoice.IsChecked == true ? string.Empty :
        _single || !string.IsNullOrWhiteSpace(_invoice.Text) ? _invoice.Text.Trim() : null;
    public DateTime? PaidDate => _setPayment.IsChecked == true ? _payment.SelectedDate : null;
    public bool ClearPaidDate => _clearPayment.IsChecked == true;
    internal bool ChangesOwnedSupplier { get; private set; }
    internal SqlSupplierChoice? SelectedOwnedSupplier { get; private set; }

    // Called only for a scoped order after every selected physical row has been captured.
    // Enable the existing opt-in; opening or saving the dialog must never select it.
    internal void AllowReviewedPaymentClear(int selectedCount)
    {
        if (_single || selectedCount < 2) return;
        _clearPayment.Content = $"Очистить дату у всех ({selectedCount})";
        _clearPayment.IsEnabled = true;
    }

    internal void AllowReviewedOrderClear(int selectedCount)
    {
        if (_single || selectedCount < 2) return;
        _clearOrder.Content = $"Очистить у всех ({selectedCount})";
        _clearOrder.Visibility = Visibility.Visible;
    }

    internal void AllowReviewedInvoiceClear(int selectedCount)
    {
        if (_single || selectedCount < 2) return;
        _clearInvoice.Content = $"Очистить у всех ({selectedCount})";
        _clearInvoice.Visibility = Visibility.Visible;
    }

    private static string[] NormalizeSupplierNames(IEnumerable<string> names) =>
        names.Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

    private async Task LoadSupplierNamesAsync(string[] captured, CancellationToken token)
    {
        try
        {
            var full = await Task.Run(() => NormalizeSupplierNames(captured.Select(name =>
            {
                token.ThrowIfCancellationRequested();
                return name;
            })), token);
            if (token.IsCancellationRequested) return;
            _supplier.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (token.IsCancellationRequested) return;
                var text = _supplier.Text;
                _supplier.ItemsSource = full;
                if (_supplier.Text != text) _supplier.Text = text;
            }));
        }
        catch (OperationCanceledException) { }
        catch { /* Suggestions are optional: keep the initial rows and free input. */ }
    }

    public ProcurementOrderDialog(IReadOnlyList<ProcurementPreviewRow> rows,
        IEnumerable<string> supplierNames) : this(rows, supplierNames, null, null) { }

    internal ProcurementOrderDialog(IReadOnlyList<ProcurementPreviewRow> rows, IEnumerable<string> supplierNames,
        Func<string, long, CancellationToken, Task<SqlSupplierChoice.DirectoryPage>>? readSupplierPage,
        Func<bool>? supplierContextCurrent)
    {
        if ((readSupplierPage is null) != (supplierContextCurrent is null))
            throw new ArgumentException("Для выбора поставщика нужен исходный контекст.");
        if (rows.Count == 0) throw new ArgumentException("Нет строк для заказа.");
        _single = rows.Count == 1;
        var current = _single ? rows[0] : null;
        Title = "Заказ / оплата";
        Width = 620;
        Height = 485;
        MinWidth = 560;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ProcurementDialogChrome.Apply(this);
        Background = System.Windows.Media.Brushes.White;
        var root = new StackPanel();
        var title = ProcurementDialogChrome.Heading($"Заказ / оплата — позиций: {rows.Count}");
        title.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormGroupHeadingGap");
        root.Children.Add(title);
        root.Children.Add(DynamicFormLayout.Secondary(
            "При массовом изменении пустые поля не изменяются. Цена закупки редактируется в таблице.", "LayoutDialogIntroGap"));

        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 145 });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        for (var i = 0; i < 6; i++)
            form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        static void Place(Grid panel, string title, FrameworkElement editor, int index)
        {
            var label = DynamicFormLayout.Secondary(title, "LayoutFormLabelMargin");
            label.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(label, index);
            panel.Children.Add(label);
            if (editor is Control input) DynamicFormLayout.Field(input);
            editor.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
            System.Windows.Automation.AutomationProperties.SetName(editor, title);
            editor.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(editor, index);
            Grid.SetColumn(editor, 1);
            panel.Children.Add(editor);
        }
        _source = new ComboBox();
        if (!_single) _source.Items.Add(new Choice("— не менять —", null));
        _source.Items.Add(new Choice("Закупка у поставщика", "buy"));
        _source.Items.Add(new Choice("Изготовление в нашем цеху", "shop"));
        _source.SelectedItem = _source.Items.OfType<Choice>()
            .FirstOrDefault(x => x.Code == current?.Source) ?? _source.Items[0];
        Place(form, "Источник", _source, 0);

        _supplier = new ComboBox { IsEditable = true, IsTextSearchEnabled = true };
        if (readSupplierPage is null)
        {
            var captured = supplierNames as string[] ?? supplierNames.ToArray();
            _supplier.ItemsSource = captured.Length > 32
                ? NormalizeSupplierNames(captured.Take(32))
                : NormalizeSupplierNames(captured);
            _supplier.Text = current?.Supplier ?? "";
            Place(form, "Поставщик", _supplier, 1);
            if (captured.Length > 32)
            {
                var supplierNamesCancel = new CancellationTokenSource();
                Closed += (_, _) => { supplierNamesCancel.Cancel(); supplierNamesCancel.Dispose(); };
                _ = LoadSupplierNamesAsync(captured, supplierNamesCancel.Token);
            }
        }
        else
        {
            var supplierPanel = new StackPanel();
            var shown = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            var buttonsPanel = new WrapPanel();
            var chooseSupplier = new Button { Content = "Выбрать…", TabIndex = 1 };
            var keepSupplier = new Button { Content = "Не менять", IsEnabled = false, TabIndex = 1 };
            chooseSupplier.SetResourceReference(StyleProperty, "PythonToolbarButton");
            keepSupplier.SetResourceReference(StyleProperty, "PythonToolbarButton");
            keepSupplier.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
            var originalName = current?.Supplier ?? "";
            string KeepLabel() => string.IsNullOrWhiteSpace(originalName)
                ? "Без изменений" : "Без изменений: " + originalName;
            shown.Text = KeepLabel();
            chooseSupplier.Click += (_, _) =>
            {
                bool Current() => IsLoaded && IsVisible && supplierContextCurrent!();
                if (!Current()) return;
                var picker = new ProcurementSupplierPickerDialog(
                    ChangesOwnedSupplier ? SelectedOwnedSupplier?.Name ?? "" : originalName,
                    readSupplierPage, Current, allowCreate: false) { Owner = this };
                if (picker.ShowDialog() != true || !Current() || picker.RequestedName is not null) return;
                SelectedOwnedSupplier = picker.Choice;
                ChangesOwnedSupplier = true;
                shown.Text = SelectedOwnedSupplier is { } selected ? $"#{selected.Id} · {selected.Name}" : "Очистить поставщика";
                keepSupplier.IsEnabled = true;
            };
            keepSupplier.Click += (_, _) =>
            {
                SelectedOwnedSupplier = null;
                ChangesOwnedSupplier = false;
                shown.Text = KeepLabel();
                keepSupplier.IsEnabled = false;
            };
            buttonsPanel.Children.Add(chooseSupplier);
            buttonsPanel.Children.Add(keepSupplier);
            supplierPanel.Children.Add(shown);
            supplierPanel.Children.Add(buttonsPanel);
            Place(form, "Поставщик", supplierPanel, 1);
        }

        _stage = new ComboBox();
        void FillStage()
        {
            var previous = (_stage.SelectedItem as Choice)?.Code ?? current?.Stage;
            _stage.Items.Clear();
            if (!_single) _stage.Items.Add(new Choice("— не менять —", null));
            _stage.Items.Add(new Choice("—", ""));
            if (Source == "shop")
            {
                _stage.Items.Add(new Choice("Заявка в цех", "shop_queued"));
                _stage.Items.Add(new Choice("В изготовлении", "shop_work"));
                _stage.Items.Add(new Choice("Не делаем", "skip"));
            }
            else
            {
                foreach (var s in new[]
                {
                    new Choice("Заказано", "ordered"),
                    new Choice("Счёт", "invoice"),
                    new Choice("Оплачено", "paid"),
                    new Choice("По факту / монтажники", "fact"),
                    new Choice("Не заказываем", "skip")
                })
                    _stage.Items.Add(s);
            }
            _stage.SelectedItem = _stage.Items.OfType<Choice>()
                .FirstOrDefault(x => x.Code == previous) ?? _stage.Items[0];
        }
        Place(form, "Статус", _stage, 2);
        bool ownedShopNeedsExplicitSupplier = false;
        _source.SelectionChanged += (_, _) =>
        {
            FillStage();
            if (readSupplierPage is null && Source == "shop" && string.IsNullOrWhiteSpace(_supplier.Text))
                _supplier.Text = "Цех";
            // Legacy suggests the shop supplier when changing to shop with an
            // empty field. A partial directory cannot infer the physical ID.
            ownedShopNeedsExplicitSupplier = readSupplierPage is not null && Source == "shop" &&
                string.IsNullOrWhiteSpace(current?.Supplier);
        };
        FillStage();
        _order = new TextBox { Text = current?.OrderRef ?? "", ToolTip = "заявка 146 / заказ № 191 / ЗВК 219" };
        _clearOrder = new CheckBox { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        _clearOrder.SetResourceReference(MarginProperty, "LayoutOrderDateOptionGap");
        System.Windows.Automation.AutomationProperties.SetName(_clearOrder, "Очистить номера заявок / заказов у всех выделенных");
        _clearOrder.Checked += (_, _) => _order.IsEnabled = false;
        _clearOrder.Unchecked += (_, _) => _order.IsEnabled = true;
        var orderRow = new DockPanel();
        DockPanel.SetDock(_clearOrder, Dock.Right);
        orderRow.Children.Add(_clearOrder);
        DynamicFormLayout.Field(_order);
        System.Windows.Automation.AutomationProperties.SetName(_order, "Заявка / заказ");
        orderRow.Children.Add(_order);
        Place(form, "Заявка / заказ", orderRow, 3);
        _invoice = new TextBox { Text = current?.InvoiceRef ?? "", ToolTip = "№ счёта" };
        _clearInvoice = new CheckBox { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        _clearInvoice.SetResourceReference(MarginProperty, "LayoutOrderDateOptionGap");
        System.Windows.Automation.AutomationProperties.SetName(_clearInvoice, "Очистить номера счетов у всех выделенных");
        _clearInvoice.Checked += (_, _) => _invoice.IsEnabled = false;
        _clearInvoice.Unchecked += (_, _) => _invoice.IsEnabled = true;
        var invoiceRow = new DockPanel();
        DockPanel.SetDock(_clearInvoice, Dock.Right);
        invoiceRow.Children.Add(_clearInvoice);
        DynamicFormLayout.Field(_invoice);
        invoiceRow.Children.Add(_invoice);
        Place(form, "Счёт", invoiceRow, 4);
        var paymentRow = new WrapPanel { Orientation = Orientation.Horizontal };
        _setPayment = new CheckBox
        {
            Content = "Указать дату", VerticalAlignment = VerticalAlignment.Center,
            Margin = LayoutSpacing.Get("LayoutOrderDateOptionGap")
        };
        _payment = new DatePicker
        {
            SelectedDate = current?.PaidDate ?? DateTime.Today, Width = 150, IsEnabled = false
        };
        _clearPayment = new CheckBox
        {
            Content = "Очистить дату", IsEnabled = _single,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = LayoutSpacing.Get("LayoutOrderDateInputGap")
        };
        _setPayment.Checked += (_, _) =>
        {
            _payment.IsEnabled = true;
            _clearPayment.IsChecked = false;
        };
        _setPayment.Unchecked += (_, _) => _payment.IsEnabled = false;
        _clearPayment.Checked += (_, _) =>
        {
            _setPayment.IsChecked = false;
            _payment.IsEnabled = false;
        };
        paymentRow.Children.Add(_setPayment);
        paymentRow.Children.Add(_payment);
        paymentRow.Children.Add(_clearPayment);
        Place(form, "Оплата", paymentRow, 5);
        root.Children.Add(form);
        root.Children.Add(new TextBlock
        {
            Text = "Позиции: " + string.Join("; ", rows.Take(6)
                       .Select(r => r.BuyName.Length > 40 ? r.BuyName[..40] + "…" : r.BuyName)) +
                   (rows.Count > 6 ? " …" : ""),
            TextWrapping = TextWrapping.Wrap,
            Margin = LayoutSpacing.Get("LayoutOrderHintGap")
        });

        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var save = new Button { Content = "Сохранить", MinWidth = 110 };
        save.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        save.Click += (_, _) =>
        {
            if (_clearOrder.IsChecked == true && (Source is not null || Supplier is not null ||
                ChangesOwnedSupplier || Stage is not null || InvoiceRef is not null ||
                _setPayment.IsChecked == true || ClearPaidDate))
            {
                MessageBox.Show(this, "Очистку номера заявки / заказа выполните отдельно от других правок.", "Заказ / оплата");
                return;
            }
            if (ownedShopNeedsExplicitSupplier && !ChangesOwnedSupplier)
            {
                MessageBox.Show(this, "Выберите поставщика для цеха или явно очистите его.", "Заказ / оплата");
                return;
            }
            if (_setPayment.IsChecked == true && _payment.SelectedDate is null)
            {
                MessageBox.Show(this, "Укажите дату оплаты.", "Заказ / оплата");
                return;
            }
            DialogResult = true;
        };
        var cancel = new Button { Content = "Отмена", MinWidth = 90 };
        ProcurementDialogChrome.Buttons(save, cancel, allowDefault: false);
        _source.TabIndex = 0;
        _supplier.TabIndex = 1;
        _stage.TabIndex = 2;
        _order.TabIndex = 3;
        _clearOrder.TabIndex = 4;
        _invoice.TabIndex = 5;
        _clearInvoice.TabIndex = 6;
        _setPayment.TabIndex = 7;
        _payment.TabIndex = 8;
        _clearPayment.TabIndex = 9;
        save.TabIndex = 10;
        cancel.TabIndex = 11;
        buttons.Children.Add(save);
        buttons.Children.Add(cancel);
        Content = DynamicFormLayout.WithFooter(root, buttons);
        Loaded += (_, _) => _source.Focus();
    }
}
