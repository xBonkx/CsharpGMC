using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;

namespace GmcSmeta.App;

internal sealed class KsSelectedGroupDialog : Window
{
    private readonly TextBox _number = new();
    private string? _acceptedNumber;
    public string GroupNumber => _acceptedNumber ?? _number.Text.Trim();

    internal KsSelectedGroupDialog(IReadOnlyList<Ks2RowVm> rows)
    {
        Title = "Объединить в КС-3";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutComfortableDialogInset") };
        panel.Children.Add(new TextBlock
        {
            Text = $"Выбрано КС-2: {rows.Count} · {Money.Format(rows.Sum(r => r.Info.Total))} ₽",
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Text = string.Join("\n", rows.Take(8).Select(r => r.TreeLabel)) +
                (rows.Count > 8 ? "\n…" : ""),
            TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutPreviewNoticeInset")
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Номер общей КС-3. Состав будет сохранён в SQL Server. Номера КС-2 не изменятся.",
            TextWrapping = TextWrapping.Wrap
        });
        _number.Text = GmcSmeta.Core.Domain.KsWorkspaceProjection.GroupKey(rows[0].Info);
        _number.Margin = LayoutSpacing.Get("LayoutDialogNumberGap");
        panel.Children.Add(_number);
        var validation = new TextBlock { Foreground = System.Windows.Media.Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(validation);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "Сохранить КС-3", IsDefault = false, IsEnabled = false,
            Padding = LayoutSpacing.Get("LayoutCompactDialogActionPadding") };
        _number.TextChanged += (_, _) => RefreshGroupNumber(ok, validation, out _);
        ok.Click += (_, _) =>
        {
            if (RefreshGroupNumber(ok, validation, out var number))
            {
                // DialogResult starts Closing; preserve the exact validated number.
                _acceptedNumber = number;
                DialogResult = true;
            }
            else _number.Focus();
        };
        RefreshGroupNumber(ok, validation, out _);
        buttons.Children.Add(ok);
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap"), Padding = LayoutSpacing.Get("LayoutCompactDialogActionPadding") };
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
        ModalFormKeyboard.Configure(this, _number, cancel, _number, cancel, ok);
    }

    private bool RefreshGroupNumber(Button ok, TextBlock validation, out string number)
    {
        // Live validation and a retry always use the current input, not a prior Save.
        number = _number.Text.Trim();
        var valid = GmcSmeta.Core.Domain.KsSelectedGroupPreview.IsValidGroupNumber(number);
        ok.IsEnabled = valid;
        validation.Text = valid ? "" : "Укажите номер КС-3 до 40 символов без точки.";
        validation.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        return valid;
    }
}
