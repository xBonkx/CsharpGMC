using System.Windows;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private void ClearPositionSearch_Click(object sender, RoutedEventArgs e) =>
        GridSearchDebounce.ClearAndFocus(SearchBox);
}

