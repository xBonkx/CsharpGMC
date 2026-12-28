using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Compatibility host for the object-specific access-list dialog and external callers.</summary>
public class PeopleWindow : Window
{
    private readonly PeopleView _view;

    public PeopleWindow(string connectionString, long? objectId = null)
        : this(new PeopleView(connectionString, objectId)) { }

    internal PeopleWindow(string connection, long objectId, string nonce, SqlAccessListIssueCommand.Snapshot basis,
        Func<SqlWriteFeedCursor?> liveCursor, Func<bool> admission)
        : this(new PeopleView(connection, objectId, null, nonce, basis.Cursor, liveCursor, admission, basis)) { }

    private PeopleWindow(PeopleView view)
    {
        _view = view;
        Title = _view.Title;
        Width = 1200;
        Height = 760;
        MinWidth = 840;
        MinHeight = 550;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = _view;
        Loaded += (_, _) => WindowState = WindowState.Maximized;
        _view.CloseRequested += Close;
        Closing += (_, e) => { if (!_view.TryLeave()) e.Cancel = true; };
        ReferenceWindowOperation.ProtectOwnerCloseWhile(this, () => _view.HasPendingMutation);
        Closed += (_, _) => _view.CloseView();
    }
}
