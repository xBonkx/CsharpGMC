using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private void ToggleInlineStagesPanel_Click(object sender, RoutedEventArgs e)
    {
        SetInlineStagesPanelHidden(InlineStagesPanelBody.Visibility == Visibility.Visible);
        SaveEstimateUiSettings();
    }

    private void SetInlineStagesPanelHidden(bool hidden)
    {
        // Presentation only: keep stage mode, filter, selection and columns intact.
        InlineStagesPanelBody.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        InlineStagesCollapseRotation.Angle = hidden ? 0 : 180;
        var description = hidden ? "Развернуть панель этапов" : "Свернуть панель этапов";
        InlineStagesCollapseButton.ToolTip = description;
        System.Windows.Automation.AutomationProperties.SetName(InlineStagesCollapseButton, description);
        _uiSettings.InlineStagesPanelHidden = hidden;
    }

    // Match ordinary estimate headers, including live Ctrl+wheel zoom,
    // border, padding and resize grippers. Tint only the stage header.
    private Style CreateInlineStageHeaderStyle(int index, bool rest)
    {
        var style = new Style(typeof(DataGridColumnHeader))
        {
            BasedOn = EstimateGrid.ColumnHeaderStyle ??
                (Style)FindResource("ReportGridHeader")
        };
        style.Setters.Add(new Setter(Control.BackgroundProperty,
            StageBrush(rest ? "#F1F4F9" : StageTints[index % StageTints.Length])));
        style.Setters.Add(new Setter(Control.ForegroundProperty,
            StageBrush(rest ? "#334155" : StageInk[index % StageInk.Length])));
        style.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new EventSetter(ButtonBase.ClickEvent,
            new RoutedEventHandler(InlineStageHeader_Click)));
        return style;
    }

    private static DataTemplate CreateInlineStageHeaderTemplate()
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding());
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding { Converter = new NonBlankToolTipConverter() });
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        return new DataTemplate { VisualTree = text };
    }

    private readonly Dictionary<long, (TextBlock Amount, TextBlock Status, Button Button)> _inlineStageCardText = new();

    private void UpdateStageCardPreview(long id, int count, decimal amount, bool isRest)
    {
        if (!_inlineStageCardText.TryGetValue(id, out var card)) return;
        // Exact full stage total is not available until SQL recalculates
        // its own rates, SMR, discounts and VAT. Display a distinct estimate.
        card.Amount.Text = "Итого: сверка…";
        card.Amount.ToolTip = "Полная сумма этапа уточняется в SQL Server";
        card.Status.Text = (isRest ? "Остаток" : $"{count} поз.") +
            $" · по ценам КП: {N2(amount)} ₽";
        card.Status.ToolTip = "Предварительная стоимость объёмов по ценам полного КП, не итог этапа";
        card.Button.ToolTip = card.Status.ToolTip;
    }

    private void AddCard(long id, string name, string amount, string status,
        string tint, string ink, bool warning)
    {
        var body = new StackPanel();
        var heading = new DockPanel();
        heading.Children.Add(new Border
        {
            Width = 8, Height = 8, CornerRadius = new CornerRadius(4),
            Background = StageBrush(ink), Margin = LayoutSpacing.Get("LayoutStageStatusDotGap"),
            VerticalAlignment = VerticalAlignment.Center
        });
        heading.Children.Add(new TextBlock
        {
            Text = name, FontWeight = FontWeights.SemiBold,
            Foreground = StageBrush("#334155"),
            TextWrapping = TextWrapping.Wrap, ToolTip = name
        });
        body.Children.Add(heading);
        var amountText = new TextBlock
        {
            Text = amount, FontWeight = FontWeights.SemiBold,
            Foreground = StageBrush("#0F172A"),
            TextWrapping = TextWrapping.Wrap, ToolTip = amount
        };
        amountText.SetResourceReference(TextBlock.FontSizeProperty, "UiBodySize");
        amountText.SetResourceReference(FrameworkElement.MarginProperty, "LayoutStageCardValueGap");
        body.Children.Add(amountText);
        var statusText = new TextBlock
        {
            Text = status, TextWrapping = TextWrapping.Wrap, ToolTip = status
        };
        statusText.SetResourceReference(TextBlock.FontSizeProperty, "UiCaptionSize");
        if (warning) statusText.Foreground = StageBrush("#B91C1C");
        else statusText.SetResourceReference(TextBlock.ForegroundProperty, "UiMutedTextBrush");
        body.Children.Add(statusText);
        var button = new Button
        {
            Style = (Style)FindResource("PythonToolbarButton"),
            Content = body, Background = StageBrush(tint),
            BorderBrush = StageBrush(warning ? "#FCA5A5" : "#E4E8EF"),
            BorderThickness = new Thickness(1), Padding = LayoutSpacing.Get("LayoutStageCardPadding"),
            Margin = LayoutSpacing.Get("LayoutCompactToolbarItemGap"), Width = 218,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ToolTip = $"{name}\n{amount}\n{status}\nМеню этапа"
        };
        var snapshot = _inlineStagesData;
        button.Click += (_, _) =>
        {
            if (snapshot is null || !ReferenceEquals(snapshot, _inlineStagesData)) return;
            var stage = snapshot.Stages.FirstOrDefault(item => item.Id == id) ??
                (snapshot.Rest?.Id == id ? snapshot.Rest : null);
            if (stage is not null) ShowInlineStageMenu(button, stage, snapshot);
        };
        _inlineStageCardText[id] = (amountText, statusText, button);
        InlineStagesCards.Children.Add(button);
    }
}
