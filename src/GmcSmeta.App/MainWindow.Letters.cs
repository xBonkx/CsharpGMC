using System.Windows;
using GmcSmeta.Core.Domain;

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
        if (CommandObject() is not { Archived: false } obj || mode == NavigationMode.Archive)
        {
            StatusText.Text = "Выберите открытый объект или его документ. В S-01 показаны письма только этого объекта.";
            return;
        }

        bool Current() => _ready && !_objectCardTransitionPending && ReferenceEquals(host, PageHost.Content) &&
            navigationData == _navigationDataGeneration && mode == CurrentMode && openDocument == _openDocumentId &&
            DocumentFileRouteCurrent(route) && Equals(CommandObject(), obj) && _objects.Contains(obj) &&
            (host is EstimateView editor
                ? _docs.Any(doc => doc.Id == openDocument && doc.ObjectId == obj.Id && editor.MatchesDocumentIdentity(doc))
                : !ReferenceEquals(host, ObjectPage) || Equals(_selectedObject, obj));
        if (!Current())
        {
            StatusText.Text = "Карточка изменилась. Выберите объект ещё раз, затем откройте «Письма».";
            return;
        }
        ShowScopedObjectLetterHeaders(obj, route.Connection, nonce, displayed, Current);
    }
}
