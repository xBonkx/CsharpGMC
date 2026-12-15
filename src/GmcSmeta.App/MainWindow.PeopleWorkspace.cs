using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private PeopleView? _peopleWorkspace;
    private string? _peopleWorkspaceConnection;
    private bool _restoringWorkspaceTab;

    private void OpenPeopleWorkspace()
    {
        if (!SqlWritesEnabled || _sqlConnectionString is not { } connection || _startupClosed) return;
        // A retained directory belongs to the connection on which it was opened.
        if (_peopleWorkspace is not null && _peopleWorkspaceConnection != connection)
        {
            ClosePeopleWorkspace();
            if (_peopleWorkspace is not null) return;
        }
        if (_peopleWorkspace is null)
        {
            var view = new PeopleView(connection, legacyAdmission: () => LegacyReferenceContextCurrent(connection));
            _peopleWorkspaceConnection = connection;
            view.CloseRequested += ClosePeopleWorkspace;
            _peopleWorkspace = view;
            PeopleWorkspaceHost.Content = view;
        }
        AuxWorkspaceTabs.Visibility = Visibility.Visible;
        AuxWorkspaceTabs.SelectedItem = PeopleWorkspaceTab;
    }

    private void ActivateDocumentsWorkspace()
    {
        if (_peopleWorkspace is not null)
            AuxWorkspaceTabs.SelectedItem = DocumentsWorkspaceTab;
    }

    private void AuxWorkspaceTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, AuxWorkspaceTabs) || _restoringWorkspaceTab ||
            DocumentsWorkspaceSurface is null || PeopleWorkspaceHost is null) return;
        var showPeople = ReferenceEquals(AuxWorkspaceTabs.SelectedItem, PeopleWorkspaceTab) &&
            _peopleWorkspace is not null;
        // A retained legacy directory can be selected without its menu command.
        // Recheck admission before showing it again.
        if (showPeople && (_peopleWorkspaceConnection is not { } connection ||
            !LegacyReferenceContextCurrent(connection)))
        {
            _restoringWorkspaceTab = true;
            try { AuxWorkspaceTabs.SelectedItem = DocumentsWorkspaceTab; }
            finally { _restoringWorkspaceTab = false; }
            StatusText.Text = "Справочник людей и автомобилей пока недоступен в этом режиме.";
            DocumentsWorkspaceSurface.Visibility = Visibility.Visible;
            PeopleWorkspaceHost.Visibility = Visibility.Collapsed;
            return;
        }
        if (!showPeople && PeopleWorkspaceHost.Visibility == Visibility.Visible &&
            _peopleWorkspace is { } view && !view.TryLeave())
        {
            _restoringWorkspaceTab = true;
            try { AuxWorkspaceTabs.SelectedItem = PeopleWorkspaceTab; }
            finally { _restoringWorkspaceTab = false; }
            return;
        }
        DocumentsWorkspaceSurface.Visibility = showPeople ? Visibility.Collapsed : Visibility.Visible;
        PeopleWorkspaceHost.Visibility = showPeople ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClosePeopleWorkspace()
    {
        if (_peopleWorkspace is not { } view || !view.TryLeave()) return;
        view.CloseRequested -= ClosePeopleWorkspace;
        view.CloseView();
        _peopleWorkspace = null;
        _peopleWorkspaceConnection = null;
        AuxWorkspaceTabs.SelectedItem = DocumentsWorkspaceTab;
        PeopleWorkspaceHost.Visibility = Visibility.Collapsed;
        PeopleWorkspaceHost.Content = null;
        DocumentsWorkspaceSurface.Visibility = Visibility.Visible;
        AuxWorkspaceTabs.Visibility = Visibility.Collapsed;
    }
}
