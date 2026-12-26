using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace GmcSmeta.App;

/// <summary>
/// Выбор года архива крупными кнопками (перенос ArchiveYearDialog): чипы последних восьми лет
/// плюс поле «Другой год»; выбранный год подсвечивается, «Сейчас» — у текущего.
/// </summary>
public partial class ArchiveYearDialog : Window
{
    public int Year { get; private set; }
    private bool _syncing;

    public ArchiveYearDialog(string name, int current, int thisYear)
    {
        InitializeComponent();
        Year = current;
        ObjectName.Text = name;
        var years = Enumerable.Range(thisYear - 7, 8).Append(current).Distinct().OrderDescending();
        foreach (var year in years)
        {
            var chip = new ToggleButton
            {
                Content = year.ToString(CultureInfo.InvariantCulture),
                IsChecked = year == current,
                Style = (Style)Resources["YearChip"],
                ToolTip = year == current ? "Сейчас" : null,
                Tag = year,
                TabIndex = YearGrid.Children.Count,
            };
            chip.Click += (_, _) => Pick(year);
            YearGrid.Children.Add(chip);
        }
        Pick(current);
        Loaded += (_, _) => { YearBox.Focus(); YearBox.SelectAll(); };
    }

    private void Pick(int year)
    {
        _syncing = true;
        try { YearBox.Text = year.ToString(CultureInfo.InvariantCulture); }
        finally { _syncing = false; }
        RefreshYearFromText();
    }

    private void YearBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing || YearBox is null || YearGrid is null || MoveButton is null || YearValidationMessage is null) return;
        RefreshYearFromText();
    }

    private bool RefreshYearFromText()
    {
        var valid = int.TryParse(YearBox.Text.Trim(), CultureInfo.InvariantCulture, out var year) && year is >= 2000 and <= 2100;
        if (valid) Year = year;
        MoveButton.IsEnabled = valid;
        YearValidationMessage.Text = valid ? "" : "Укажите год от 2000 до 2100.";
        foreach (ToggleButton chip in YearGrid.Children) chip.IsChecked = valid && (int)chip.Tag == year;
        return valid;
    }

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        if (RefreshYearFromText()) DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
