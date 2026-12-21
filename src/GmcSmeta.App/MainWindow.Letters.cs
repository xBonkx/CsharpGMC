using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private void Letters_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ScopedShellNonce is not null)
            {
                OpenScopedMenuLetterHeaders();
                return;
            }
            if (_sqlConnectionString is null || !SqlWritesEnabled)
                throw new InvalidOperationException(
                    "Письма в C# доступны только на тестовой базе GmcSmetaPilot_* до приёмки.");
            new LettersWindow(_sqlConnectionString) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Письма", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenScopedMenuLetterHeaders()
    {
        if (_sqlConnectionString is not { } connection ||
            CaptureDocumentFileRoute(connection) is not { Nonce: { } nonce, Cursor: { } displayed } route)
        {
            StatusText.Text = "Список писем недоступен: подключение или допуск S-01 изменились.";
            return;
        }
        var host = PageHost.Content;
        var mode = CurrentMode;
        var navigationData = _navigationDataGeneration;
        var openDocument = _openDocumentId;
        var objectIds = _objects.Where(o => !o.Archived).Select(o => o.Id).ToArray();
        bool Current() => _ready && !_objectCardTransitionPending && ReferenceEquals(host, PageHost.Content) &&
            navigationData == _navigationDataGeneration && mode == CurrentMode && openDocument == _openDocumentId &&
            DocumentFileRouteCurrent(route);
        if (!Current()) return;

        ShowScopedLetterHeaders("Письма · все доступные объекты", showObject: true, current: Current,
            read: token => SqlServerLetters.AccessibleObjectHeadersAsync(route.Connection, nonce, displayed, objectIds, token));
    }
}
