using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>
/// Python cost_view.edit_transport / _transport_calc: edit both contract amounts
/// and calculate our expense as a percentage of selected supplier purchases.
/// </summary>
public sealed class CostTransportDialog : Window
{
    private readonly TextBox _customer;
    private readonly TextBox _cost;
    private readonly TextBox _percent;
    private readonly TextBlock _calculation;
    private readonly List<(SqlServerCostOperations.SupplierCost Source, CheckBox Check)> _suppliers = new();
    private readonly Button _put;
    private bool _hasAppliedCalculation;
    private bool _explicitCalculationApplied;
    private sealed record Calculation(decimal Base, decimal Percent, decimal Amount, string[] Suppliers);
    private Calculation? _result;

    public decimal? OurCost { get; private set; }
    public decimal CustomerAmount { get; private set; }
    public string CalculationNote { get; private set; } = "";
    internal bool PreserveCalculationNote { get; private set; }

    private static string Number(decimal value) => NumberText.QtyText(value);

    public CostTransportDialog((decimal? Cost, decimal Customer, string Note) current,
        IReadOnlyList<SqlServerCostOperations.SupplierCost> suppliers, bool locked,
        string? customerReadOnlyReason = null)
    {
        var customerReadOnly = locked || customerReadOnlyReason is not null;
        Title = "Транспорт — клиенту и нам";
        Width = 660;
        SizeToContent = SizeToContent.Height;
        MinWidth = 360;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        DynamicFormLayout.Apply(this);
        var root = new StackPanel();
        var intro = WorkspaceWindowUi.Heading("Транспорт учитывается в итогах документа только один раз");
        intro.TextWrapping = TextWrapping.Wrap;
        intro.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogIntroGap");
        root.Children.Add(intro);
        Grid AddField(string caption, TextBox input)
        {
            var row = new Grid();
            row.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            var label = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormColumnGap");
            DynamicFormLayout.Field(input);
            System.Windows.Automation.AutomationProperties.SetName(input, caption);
            Grid.SetColumn(input, 1);
            row.Children.Add(label);
            row.Children.Add(input);
            root.Children.Add(row);
            return row;
        }
        _customer = new TextBox {
            Text = current.Customer == 0m ? "" : Number(current.Customer), IsReadOnly = customerReadOnly,
            HorizontalContentAlignment = HorizontalAlignment.Right
        };
        AddField("Клиенту (в смете), ₽:", _customer);
        _cost = new TextBox {
            Text = current.Cost is null ? "" : Number(current.Cost.Value),
            HorizontalContentAlignment = HorizontalAlignment.Right
        };
        AddField("Нам (закуп), ₽:", _cost);
        var initialCustomerText = _customer.Text;
        var initialCostText = _cost.Text;
        root.Children.Add(DynamicFormLayout.Secondary(locked
            ? "Смета подписана: сумму клиенту менять нельзя, наш расход разрешено уточнить."
            : customerReadOnlyReason ?? "Сумма «Клиенту» совпадает с транспортом в итогах договора.", "LayoutDialogIntroGap"));
        var supplierHeading = WorkspaceWindowUi.Heading("Посчитать от закупа у поставщика");
        supplierHeading.TextWrapping = TextWrapping.Wrap;
        supplierHeading.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogIntroGap");
        root.Children.Add(supplierHeading);
        if (suppliers.Count == 0)
            root.Children.Add(DynamicFormLayout.Secondary("В смете нет строк с закупом."));

        HashSet<string> oldNames = new(StringComparer.Ordinal);
        decimal oldPct = 0m;
        try
        {
            using var json = JsonDocument.Parse(current.Note);
            if (json.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (json.RootElement.TryGetProperty("sum", out var sum) && sum.ValueKind == JsonValueKind.Number)
                    _hasAppliedCalculation = sum.TryGetDecimal(out _);
                if (json.RootElement.TryGetProperty("pct", out var pct) &&
                    pct.ValueKind == JsonValueKind.Number && pct.TryGetDecimal(out var p))
                    oldPct = p;
                if (json.RootElement.TryGetProperty("sup", out var array) &&
                array.ValueKind == JsonValueKind.Array)
                    foreach (var name in array.EnumerateArray())
                        if (name.ValueKind == JsonValueKind.String && name.GetString() is { } text)
                            oldNames.Add(text);
            }
        }
        catch (JsonException) { /* manual calculation, no remembered inputs */ }

        var supplierRows = new StackPanel();
        if (suppliers.Count > 0)
            root.Children.Add(SupplierLine(new TextBlock { Text = "Поставщик" }, "Строк", "Наш закуп, ₽"));
        foreach (var supplier in suppliers)
        {
            var check = new CheckBox {
                Content = supplier.Name,
                IsChecked = oldNames.Contains(supplier.Name),
            };
            DynamicFormLayout.WrapCaption(check);
            check.Checked += (_, _) => Recalculate();
            check.Unchecked += (_, _) => Recalculate();
            _suppliers.Add((supplier, check));
            supplierRows.Children.Add(SupplierLine(check,
                supplier.Rows + (supplier.Missing == 0 ? "" : $" (+{supplier.Missing} без закупа)"),
                supplier.Total.ToString("N2", CultureInfo.CurrentCulture)));
        }
        if (suppliers.Count > 0)
            root.Children.Add(new ScrollViewer { Content = supplierRows, MaxHeight = 270,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _percent = new TextBox {
            Text = oldPct == 0m ? "" : Number(oldPct),
            HorizontalContentAlignment = HorizontalAlignment.Right
        };
        var initialPercentText = _percent.Text;
        var initialSelection = _suppliers.Select(x => x.Check.IsChecked == true).ToArray();
        var percentRow = AddField("× процент:", _percent);
        _percent.TextChanged += (_, _) => Recalculate();
        _calculation = DynamicFormLayout.Secondary("", "LayoutDialogIntroGap");
        root.Children.Add(_calculation);
        _put = new Button {
            Content = "Вписать в «Нам»", HorizontalAlignment = HorizontalAlignment.Left
        };
        WorkspaceWindowUi.StyleButton(_put);
        _put.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogIntroGap");
        _put.Click += (_, _) => ApplyCalculation();
        _percent.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            ApplyCalculation();
        };
        root.Children.Add(_put);
        if (suppliers.Count == 0)
            percentRow.Visibility = _put.Visibility = _calculation.Visibility = Visibility.Collapsed;
        var buttons = new WrapPanel {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right
        };
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        cancel.Click += (_, _) => DialogResult = false;
        var save = new Button { Content = "Сохранить" };
        save.Click += (_, _) =>
        {
            // The editor formats amounts to fewer fractional digits than the
            // native original. Merely opening/saving is not a new amount.
            var unchangedCost = !_explicitCalculationApplied && _cost.Text == initialCostText;
            var sell = customerReadOnly || _customer.Text == initialCustomerText
                ? current.Customer : NumberText.Parse(_customer.Text);
            var cost = unchangedCost ? current.Cost : NumberText.Parse(_cost.Text);
            if ((_customer.Text.Trim().Length != 0 && sell is null) ||
                (_cost.Text.Trim().Length != 0 && cost is null) ||
                cost < 0m || sell < 0m)
            {
                MessageBox.Show(this, "Проверьте суммы транспорта.", "Транспорт",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            CustomerAmount = sell ?? 0m;
            OurCost = cost;
            PreserveCalculationNote = unchangedCost && _percent.Text == initialPercentText &&
                _suppliers.Select(x => x.Check.IsChecked == true).SequenceEqual(initialSelection);
            if (PreserveCalculationNote)
                CalculationNote = current.Note;
            else if (_hasAppliedCalculation && _result is { } result && cost is decimal expense &&
                Math.Abs(expense - result.Amount) <= 0.005m)
                CalculationNote = JsonSerializer.Serialize(new {
                    sup = result.Suppliers, pct = result.Percent, @base = result.Base, sum = result.Amount
                });
            DialogResult = true;
        };
        DynamicFormLayout.StyleActions(save, cancel);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        Content = DynamicFormLayout.WithFooter(root, buttons, "LayoutCompareDialogMargin");
        Recalculate();
        Loaded += (_, _) =>
        {
            var initial = _cost;
            initial.Focus();
            initial.SelectAll();
        };
    }

    private static Grid SupplierLine(FrameworkElement name, string rows, string total)
    {
        var line = new Grid();
        line.SetResourceReference(MarginProperty, "LayoutDialogListItemGap");
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new(140) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new(120) });
        line.Children.Add(name);
        var count = new TextBlock { Text = rows, TextAlignment = TextAlignment.Right };
        var sum = new TextBlock { Text = total, TextAlignment = TextAlignment.Right };
        Grid.SetColumn(count, 1);
        Grid.SetColumn(sum, 2);
        line.Children.Add(count);
        line.Children.Add(sum);
        return line;
    }

    private void ApplyCalculation()
    {
        if (_result is not { } result) return;
        _hasAppliedCalculation = _explicitCalculationApplied = true;
        _cost.Text = Number(result.Amount);
    }

    private void Recalculate()
    {
        if (_calculation is null || _percent is null || _put is null) return;
        var selected = _suppliers.Where(x => x.Check.IsChecked == true).ToArray();
        var pct = NumberText.Parse(_percent.Text);
        var totals = selected.Select(x => x.Source.Total).ToArray();
        var sum = SqlServerCostOperations.TransportSupplierBase(totals);
        _result = null;
        if (selected.Length > 0 && pct is decimal percent)
        {
            try
            {
                var amount = SqlServerCostOperations.TransportFromSuppliers(totals, percent);
                _result = new(sum, percent, amount, selected.Select(x => x.Source.Name).ToArray());
            }
            catch (OverflowException) { }
        }
        _put.IsEnabled = _result is not null;
        var missing = selected.Sum(x => x.Source.Missing);
        _calculation.Text = selected.Length == 0 ? "Отметьте поставщика" :
            "Выбрано " + sum.ToString("N2", CultureInfo.CurrentCulture) +
            (_result is { } result ?
                " → " + result.Amount.ToString("N2",
                    CultureInfo.CurrentCulture) + " ₽" : " (укажите процент)") +
            (missing != 0 ? " · без закупа " + missing : "");
    }
}
