using System.Windows;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    // At narrow widths keep act identity/selection on one line. The full
    // caption still includes source, date, exact amount and signed status.
    public static readonly DependencyProperty CompactRowsProperty = DependencyProperty.Register(
        nameof(CompactRows), typeof(bool), typeof(AllContractActsWindow), new PropertyMetadata(false));
    public bool CompactRows
    {
        get => (bool)GetValue(CompactRowsProperty);
        set => SetValue(CompactRowsProperty, value);
    }

    private void TreeWidth_Changed(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && e.NewSize.Width > 0)
            CompactRows = e.NewSize.Width < 250;
    }
}
