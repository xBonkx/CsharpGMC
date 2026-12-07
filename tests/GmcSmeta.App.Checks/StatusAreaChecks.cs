using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

/// <summary>
/// STATUS-01/02: the status host never reserves workspace height, startup status is
/// transient in the page area, and the technical SQL Server/database name is available
/// in read-only connection diagnostics without login or password. SQL-free; the window
/// is measured without showing.
/// </summary>
internal static class StatusAreaChecks
{
    public static void Run()
    {
        var previous = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",
            "Data Source=tcp:localhost;Initial Catalog=GmcSmetaPilot_Test_123;" +
            "User ID=secret_user;Password=secret_password;");
        var window = new MainWindow();
        try
        {
            var root = (DockPanel)window.FindName("RootLayout");
            root.Measure(new Size(1366, 768));
            root.Arrange(new Rect(0, 0, 1366, 768));
            root.UpdateLayout();

            var status = (TextBlock)window.FindName("StatusText");
            var database = (TextBlock)window.FindName("DatabaseLabel");
            var host = (FrameworkElement)status.Parent;
            Require(host.Visibility == Visibility.Collapsed,
                "status host is not collapsed");
            Require(host.ActualHeight == 0 && host.DesiredSize.Height == 0,
                $"status host reserves height: actual={host.ActualHeight}, desired={host.DesiredSize.Height}");
            Require(!status.IsVisible && !database.IsVisible,
                "status values are visible in the workspace");
            Require(ReferenceEquals(root.Children[0], host),
                "status host is not the first, non-docked root child");
            Require(host.ReadLocalValue(DockPanel.DockProperty) == DependencyProperty.UnsetValue,
                "status host is docked and can reserve a root edge");
            var workspace = (FrameworkElement)root.Children[1];
            Require(Math.Abs(workspace.ActualHeight - root.ActualHeight) < 0.5,
                $"workspace does not fill the root: root={root.ActualHeight}, workspace={workspace.ActualHeight}");
            var pageHost = (ContentControl)window.FindName("PageHost");
            Require(pageHost.ActualHeight > 0, "page host has no working height");
            Require(pageHost.Content is TextBlock startup && startup.Text == status.Text,
                "startup status is not transient in the page area");

            // The same zero-height rule must hold at the wide reference size.
            root.Measure(new Size(1920, 1080));
            root.Arrange(new Rect(0, 0, 1920, 1080));
            root.UpdateLayout();
            Require(host.ActualHeight == 0 && host.DesiredSize.Height == 0,
                "status host reserves height at 1920");
            Require(Math.Abs(workspace.ActualHeight - root.ActualHeight) < 0.5,
                "workspace does not fill the root at 1920");

            database.Text = "tcp:localhost · GmcSmetaPilot_Test_123";
            var details = window.ConnectionDetailsText();
            Require(details.Contains("Сервер: tcp:localhost", StringComparison.Ordinal),
                "technical server is missing from connection details");
            Require(details.Contains("База: GmcSmetaPilot_Test_123", StringComparison.Ordinal),
                "technical database is missing from connection details");
            Require(details.Contains("Логин и пароль не отображаются.", StringComparison.Ordinal),
                "connection details do not explain secret handling");
            Require(details.Contains("база не изменяется", StringComparison.Ordinal),
                "connection details do not state that the dialog is read-only");
            Require(!details.Contains("secret_user", StringComparison.Ordinal) &&
                    !details.Contains("secret_password", StringComparison.Ordinal) &&
                    !details.Contains("Password=", StringComparison.OrdinalIgnoreCase) &&
                    !details.Contains("User ID=", StringComparison.OrdinalIgnoreCase),
                "connection details expose credentials");

            Console.WriteLine(
                "PASS STATUS-01/02: status host is non-docked and reserves no height at 1366/1920; technical server/database stay in read-only connection details without secrets.");
        }
        finally
        {
            window.Close();
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", previous);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("STATUS-02 check failed: " + message);
    }
}
