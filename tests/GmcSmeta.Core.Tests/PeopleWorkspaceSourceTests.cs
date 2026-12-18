using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

public sealed class PeopleWorkspaceSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void DirectoryMenuUsesRetainedTabRatherThanModalWindow()
    {
        var navigation = Source("MainWindow.Navigation.cs");
        Assert.Contains("OpenPeopleWorkspace, \"Users\"", navigation);
        Assert.DoesNotContain("new PeopleWindow(_sqlConnectionString!)", navigation);
        Assert.Contains("var nonce = ScopedShellNonce;", Source("MainWindow.PeopleWorkspace.cs"));
        var markup = XDocument.Parse(Source("MainWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var tab = markup.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "AuxWorkspaceTabs");
        Assert.Equal("TabControl", tab.Name.LocalName);
        var surface = markup.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "DocumentsWorkspaceSurface");
        Assert.Contains(surface.Descendants(), e => (string?)e.Attribute(x + "Name") == "PageHost");
        Assert.Equal("UserControl", XDocument.Parse(Source("PeopleWindow.xaml")).Root!.Name.LocalName);
    }

    [Fact]
    public void TabSwitchAndCloseRespectCellCommitAndCancelReads()
    {
        var host = Source("MainWindow.PeopleWorkspace.cs");
        Assert.Contains("if (_peopleWorkspace is null)", host);
        Assert.Contains("!view.TryLeave()", host);
        Assert.Contains("if (_sqlConnectionString is not { } connection || _startupClosed) return;", host);
        Assert.Contains("if (nonce is null && !SqlWritesEnabled) return;", host);
        var reentry = host.IndexOf("if (showPeople && !(_peopleWorkspace!.ScopedAdmissionCurrent ||", StringComparison.Ordinal);
        Assert.True(reentry >= 0);
        var publish = host.IndexOf("PeopleWorkspaceHost.Visibility = showPeople ?", StringComparison.Ordinal);
        Assert.True(publish > reentry);
        Assert.Contains("AuxWorkspaceTabs.SelectedItem = DocumentsWorkspaceTab;", host[reentry..publish]);
        var leave = host.IndexOf("!view.TryLeave()", reentry, StringComparison.Ordinal);
        Assert.True(leave > reentry);
        var denied = host[reentry..leave];
        Assert.Contains("PeopleWorkspaceHost.Visibility = Visibility.Collapsed;", denied);
        Assert.Contains("DocumentsWorkspaceSurface.Visibility = Visibility.Visible;", denied);
        Assert.Contains("return;", denied);
        Assert.Contains("legacyAdmission: () =>", host);
        Assert.Contains("!_startupClosed && SqlWritesEnabled && connection == _sqlConnectionString", host);
        var people = Source("PeopleWindow.xaml.cs");
        var close = people.IndexOf("internal bool TryLeave()", StringComparison.Ordinal);
        var guard = people.IndexOf("if (!LegacyAdmissionCurrent)", close, StringComparison.Ordinal);
        Assert.True(close >= 0 && guard > close && people.IndexOf("CommitChecks()", close, StringComparison.Ordinal) > guard);
        var inline = Source("PeopleWindow.InlineEdit.cs");
        var deferred = inline.IndexOf("Dispatcher.BeginInvoke", StringComparison.Ordinal);
        Assert.True(deferred >= 0 && inline.IndexOf("!LegacyAdmissionCurrent", deferred, StringComparison.Ordinal) > deferred);
        Assert.Contains("view.CloseView();", host);
        Assert.Contains("PeopleWorkspaceHost.Content = null;", host);
        Assert.Contains("_peopleWorkspace?.CloseView();", Source("MainWindow.xaml.cs"));
        Assert.Contains("_peopleWorkspace.CanRestart", Source("MainWindow.UpdateRestart.cs"));
        var compatibility = Source("PeopleWindow.Host.cs");
        Assert.Contains("if (!_view.TryLeave()) e.Cancel = true;", compatibility);
        Assert.Contains("ProtectOwnerCloseWhile(this, () => _view.HasPendingMutation)", compatibility);
        Assert.Contains("Window.GetWindow(this) is { } owner && MainWindow.LegacyServiceAdmissionCurrent(owner, connectionString)", people);
        Assert.Contains("new OrdersWindow(_db, _objectId.Value, () => !_closed && LegacyAdmissionCurrent)", people);
        var shell = Source("MainWindow.SqlServer.cs");
        Assert.Contains("window.Dispatcher.VerifyAccess();", shell);
        Assert.Contains("if (owner is MainWindow shell)", shell);
        Assert.Contains("connection is not null && Dispatcher.CheckAccess() && !_startupClosed", shell);
        Assert.Contains("SqlWritesEnabled && connection == _sqlConnectionString", shell);
    }
}
