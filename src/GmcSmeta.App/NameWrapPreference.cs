using System.ComponentModel;
using System.IO;
using System.Windows.Controls;
using System.Windows;
using System.Windows.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>
/// Python common.view_button / enable_wrap: one local preference for estimate,
/// materials and procurement. Only name display changes, never document data.
/// </summary>
public sealed class NameWrapPreference : INotifyPropertyChanged
{
    private static string FilePath => Path.Combine(
        Path.GetDirectoryName(EstimateUiSettings.SettingsFilePath)!, "wrap-names.txt");

    public static NameWrapPreference Current { get; } = new();

    private NameWrapPreference() => IsEnabled = Load();

    public bool IsEnabled { get; private set; }
    public TextWrapping EditorWrapping => IsEnabled ? TextWrapping.Wrap : TextWrapping.NoWrap;

    public event PropertyChangedEventHandler? PropertyChanged;

    private static bool Load()
    {
        try
        {
            var path = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(FilePath);
            if (File.Exists(path) && bool.TryParse(File.ReadAllText(path), out var enabled))
                return enabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
            (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException))
        {
            // Fall back to the original estimate preference.
        }
        return EstimateUiSettings.Load().WrapNames;
    }

    internal void SetEnabled(bool enabled)
    {
        if (IsEnabled == enabled) return;
        IsEnabled = enabled;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEnabled)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EditorWrapping)));
        try
        {
            var path = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(FilePath);
            GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(Path.GetDirectoryName(path)!);
            var temporary = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path + ".tmp");
            File.WriteAllText(temporary, enabled.ToString());
            File.Move(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(temporary), GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException ||
            (GmcSmeta.Core.Isolation.IsolatedProfile.Active && ex is InvalidOperationException))
        {
            // UI preferences are best effort; never block document editing.
        }
    }

    internal static void AddMenuItem(ContextMenu menu, Func<bool> isCurrent)
    {
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Длинные названия", IsEnabled = false });
        var item = new MenuItem
        {
            Header = "В несколько строк (строка становится выше)",
            IsCheckable = true,
            IsChecked = Current.IsEnabled
        };
        item.Click += (_, _) =>
        {
            if (isCurrent()) Current.SetEnabled(item.IsChecked);
        };
        menu.Items.Add(item);
    }
}

/// <summary>Display only: retain the original value for editing, tooltips and exports.</summary>
public sealed class SingleLineNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        NameDisplayText.SingleLine(value as string);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

 
/// <summary>One-way cell display, preserving raw multiline text in the row model.</summary>
public sealed class WrapAwareNameConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var name = values.Length > 0 ? values[0] as string ?? "" : "";
        return values.Length > 1 && values[1] is false ? NameDisplayText.SingleLine(name) : name;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
