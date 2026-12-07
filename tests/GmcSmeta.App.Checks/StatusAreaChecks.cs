using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

/// <summary>
/// STATUS-02: the technical SQL Server/database name is available in the connection
/// diagnostics, but the status host never reserves workspace height and never exposes
/// login or password. SQL-free; the window is measured without showing.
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
            var root = (FrameworkElement)window.FindName("RootLayout");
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
                "PASS STATUS-02: status host reserves no height; technical server/database stay in read-only connection details without secrets.");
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
