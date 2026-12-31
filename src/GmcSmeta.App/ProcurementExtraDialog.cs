using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Compact editor for Python's "Докупили (вне КП)" positions.</summary>
public sealed class ProcurementExtraDialog : Window
{
    private readonly TextBox _name;
    private readonly TextBox _unit;
    private readonly TextBox _quantity;
    private readonly TextBox _cost;
    private readonly bool _editing;
    private (string Name, string Unit)? _acceptedIdentity;

    public string PositionName => _acceptedIdentity?.Name ?? _name.Text.Trim();
    public string Unit => _acceptedIdentity?.Unit ?? _unit.Text.Trim();
    public decimal Quantity { get; private set; }
    public decimal? PurchaseCost { get; private set; }

    public ProcurementExtraDialog(ProcurementPreviewRow? item = null, string? originalPositionName = null)
    {
        _editing = item is not null;
        Title = item is null ? "Добавить докупленное (вне КП)" :
            "Редактировать дополнительную закупку";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        MinWidth = 340;
        ResizeMode = ResizeMode.CanResize;
        Background = System.Windows.Media.Brushes.White;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ProcurementDialogChrome.Apply(this);
        var pane = new StackPanel();
        var title = ProcurementDialogChrome.Heading(Title);
        title.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormGroupSeparatorGap");
        pane.Children.Add(title);

        static TextBox Field(StackPanel container, string title, string value)
        {
            container.Children.Add(DynamicFormLayout.Secondary(title));
            var box = new TextBox { Text = value };
            DynamicFormLayout.Field(box);
            box.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormStackedFieldGap");
            System.Windows.Automation.AutomationProperties.SetName(box, title);
            container.Children.Add(box);
            return box;
        }
        _name = Field(pane, "Наименование", originalPositionName ?? item?.BuyName ?? "Новая позиция (докупили)");
        _name.TextWrapping = TextWrapping.Wrap;
        _name.MinHeight = 54;
        _name.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var unitWrap = new StackPanel();
        unitWrap.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormColumnGap");
        var qtyWrap = new StackPanel();
        Grid.SetColumn(qtyWrap, 1);
        _unit = Field(unitWrap, "Ед.", item?.Unit ?? "шт");
        _quantity = Field(qtyWrap, "Количество", item?.Qty ?? "1");
        _quantity.TextAlignment = TextAlignment.Right;
        row.Children.Add(unitWrap);
        row.Children.Add(qtyWrap);
        pane.Children.Add(row);
        _cost = Field(pane, "Фактическая цена закупки (можно пусто)", item?.CostPrice ?? "");
        _cost.TextAlignment = TextAlignment.Right;
        if (_editing)
        {
            _cost.IsEnabled = false;
            _cost.ToolTip = "Закупочная цена редактируется непосредственно в таблице.";
        }
        var actions = new WrapPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right
        };
        var save = new Button { Content = "Сохранить", MinWidth = 110 };
        save.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        save.Click += (_, _) => Accept();
        var cancel = new Button { Content = "Отмена", MinWidth = 85 };
        ProcurementDialogChrome.Buttons(save, cancel, allowDefault: false);
        _name.TabIndex = 0;
        _unit.TabIndex = 1;
        _quantity.TabIndex = 2;
        _cost.TabIndex = 3;
        save.TabIndex = 4;
        cancel.TabIndex = 5;
        actions.Children.Add(save);
        actions.Children.Add(cancel);
        Content = DynamicFormLayout.WithFooter(pane, actions);
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    private void Accept()
    {
        static bool Parse(string text, out decimal value) =>
            GmcSmeta.Core.Domain.ProcurementDisplay.TryParseNumber(text, out value);
        if (!Parse(_quantity.Text, out var qty))
        {
            MessageBox.Show(this, "Некорректное количество.", "Докупленное");
            return;
        }
        decimal? cost = null;
        // Editing never sends a purchase-cost intent; the displayed price is read-only.
        if (!_editing && !string.IsNullOrWhiteSpace(_cost.Text))
        {
            if (!Parse(_cost.Text, out var parsed))
            {
                MessageBox.Show(this, "Некорректная закупочная цена.", "Докупленное");
                return;
            }
            cost = parsed;
        }
        // Always validate fresh input, including a retry after an interrupted close.
        var name = _name.Text.Trim();
        var unit = _unit.Text.Trim();
        var error = SqlServerProcurement.ValidateExtra(name, unit, qty, cost);
        if (error is not null)
        {
            MessageBox.Show(this, error, "Докупленное", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // DialogResult starts Closing, which may reenter the controls.
        // Publish the exact validated identity together with quantity and cost.
        _acceptedIdentity = (name, unit);
        Quantity = qty;
        PurchaseCost = cost;
        DialogResult = true;
    }
}
