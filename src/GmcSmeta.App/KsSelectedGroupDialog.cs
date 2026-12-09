using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;

namespace GmcSmeta.App;

internal sealed class KsSelectedGroupDialog : Window
{
    private readonly TextBox _number = new();
    public string GroupNumber => _number.Text.Trim();

    internal KsSelectedGroupDialog(IReadOnlyList<Ks2RowVm> rows)
    {
        Title = "Объединить в КС-3";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Выбрано КС-2: {rows.Count} · {Money.Format(rows.Sum(r => r.Info.Total))} ₽",
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Text = string.Join("\n", rows.Take(8).Select(r => r.TreeLabel)) +
                (rows.Count > 8 ? "\n…" : ""),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8)
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Номер общей КС-3. Состав будет сохранён в SQL Server. Номера КС-2 не изменятся.",
            TextWrapping = TextWrapping.Wrap
        });
        _number.Text = GmcSmeta.Core.Domain.KsWorkspaceProjection.GroupKey(rows[0].Info);
        _number.Margin = new Thickness(0, 6, 0, 12);
        panel.Children.Add(_number);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = "Сохранить КС-3", IsDefault = false, Padding = new Thickness(12, 4, 12, 4) };
        ok.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(GroupNumber)) DialogResult = true; };
        buttons.Children.Add(ok);
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;
        ModalFormKeyboard.Configure(this, _number, cancel, _number, cancel, ok);
    }
}
