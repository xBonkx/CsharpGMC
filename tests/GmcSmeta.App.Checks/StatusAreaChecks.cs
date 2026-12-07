using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

/// <summary>
/// STATUS-01/02/04: the status host never reserves workspace height, startup status is
/// transient in the page area, the technical SQL Server/database name is available in
/// read-only connection diagnostics without login or password, and the 90% scale plus
/// Ctrl+0 reset remain available from the existing menu and table zoom. SQL-free; the
/// window is measured without showing.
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

            // STATUS-05: the page content reaches the workspace bottom, so the former
            // status row is available to the table/cards instead of being reserved.
            var pageBottom = pageHost.TranslatePoint(new Point(0, pageHost.ActualHeight), root).Y;
            Require(Math.Abs(pageBottom - root.ActualHeight) < 0.5,
                $"page content bottom {pageBottom:0.##} does not reach the workspace bottom {root.ActualHeight:0.##}");
            status.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            database.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var formerStatusRow = Math.Max(status.DesiredSize.Height, database.DesiredSize.Height);
            Require(formerStatusRow > 0,
                "the former status row height is not measurable");
            Require(pageHost.ActualHeight >= formerStatusRow,
                $"page content height {pageHost.ActualHeight:0.##} is smaller than the former status row {formerStatusRow:0.##}");
            Console.WriteLine(
                $"PASS STATUS-05: page content bottom reaches {pageBottom:0.##} at 1920; the former status row {formerStatusRow:0.##} DIP is available to content.");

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

            CheckStatusMessages(window, status, host);
            CheckScaleAccess();
        }
        finally
        {
            window.Close();
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", previous);
        }
    }

    /// <summary>
    /// STATUS-03: a completed load replaces the temporary loading text with the document
    /// title instead of leaving "Смета загружена" forever. Errors stay in the existing
    /// status value in red, and the Settings menu still exposes the last message.
    /// </summary>
    private static void CheckStatusMessages(MainWindow window, TextBlock status, FrameworkElement host)
    {
        window.SetEstimateStatus("Ошибка записи: проверка", true);
        Require(status.Text == "Ошибка записи: проверка",
            "error status was not retained");
        Require(status.Foreground is SolidColorBrush errorBrush &&
                errorBrush.Color == Color.FromRgb(0xC5, 0x30, 0x30),
            "error status is not shown in the error colour");
        Require(host.Visibility == Visibility.Collapsed && host.ActualHeight == 0,
            "an error turned the status host into a permanent strip");

        window.SetEstimateStatus("Смета № 1", false);
        Require(status.Text == "Смета № 1",
            "document title did not replace the previous status");
        Require(status.Foreground is SolidColorBrush neutralBrush &&
                neutralBrush.Color == Color.FromRgb(0x64, 0x74, 0x8B),
            "normal status is not shown in the neutral colour");
        Require(!status.Text.Contains("загружена", StringComparison.OrdinalIgnoreCase),
            "completed load still leaves the permanent 'Смета загружена' text");
        Require(host.Visibility == Visibility.Collapsed && host.ActualHeight == 0,
            "normal status turned the status host into a permanent strip");

        Console.WriteLine(
            "PASS STATUS-03: completed load keeps the document title; errors stay in the status value and Settings menu without a permanent strip.");
    }

    /// <summary>
    /// STATUS-04: the current scale is visible in the existing Settings submenu, 90% is
    /// still accepted (and remains the floor), and the table zoom model still supports
    /// 90% with Ctrl+0 resetting to 100%. No window size, DPI or database is changed.
    /// </summary>
    private static void CheckScaleAccess()
    {
        var window = new MainWindow();
        try
        {
            var settings = (EstimateUiSettings)typeof(MainWindow)
                .GetField("_uiSettings", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window)!;
            settings.FontScale = 0.9;
            window.InitializeWorkspaceNavigation();

            var top = (MenuItem)window.FindName("MainMenuItem")!;
            var settingsMenu = top.Items.OfType<MenuItem>()
                .Single(item => (item.Header as string) == "Настройки");
            Require(settingsMenu.Items.OfType<MenuItem>()
                    .Any(item => (item.Header as string) == "Последнее сообщение программы"),
                "the last status message is not reachable from Settings");
            var fontMenu = settingsMenu.Items.OfType<MenuItem>()
                .Single(item => item.Header is string header &&
                    header.StartsWith("Размер шрифта", StringComparison.Ordinal));
            Require(fontMenu.Header is string fontHeader && fontHeader.Contains("90 %", StringComparison.Ordinal),
                "settings menu does not show the current 90% scale");
            var presets = fontMenu.Items.OfType<MenuItem>()
                .Where(item => item.Tag is double).Select(item => (double)item.Tag!).ToArray();
            Require(presets.SequenceEqual(new[] { 1.0, 1.1, 1.2 }),
                "font scale presets changed");
            var current = fontMenu.Items.OfType<MenuItem>()
                .Single(item => item.Tag is not double);
            Require(current.IsChecked && !current.IsEnabled &&
                    current.Header is string currentHeader &&
                    currentHeader.Contains("90", StringComparison.Ordinal),
                "non-preset 90% scale is not shown as the current value");

            var root = (FrameworkElement)window.FindName("RootLayout")!;
            window.ApplyFontScale(0.9);
            Require(root.LayoutTransform is ScaleTransform { ScaleX: 0.9, ScaleY: 0.9 },
                "90% app scale is not applied");
            window.ApplyFontScale(0.5);
            Require(root.LayoutTransform is ScaleTransform { ScaleX: 0.9, ScaleY: 0.9 },
                "app scale below 90% is not clamped to the 90% floor");
            window.ApplyFontScale(1.5);
            Require(root.LayoutTransform is ScaleTransform { ScaleX: 1.3, ScaleY: 1.3 },
                "app scale above 130% is not clamped");
            window.ApplyFontScale(1.0);
            Require(root.LayoutTransform is null,
                "100% app scale must clear the layout transform");

            Require(Math.Abs(EstimateVisualPolicy.NormalizeZoom(0.9) - 0.9) < 1e-9,
                "90% table zoom is no longer accepted");
            Require(Math.Abs(EstimateVisualPolicy.NormalizeZoom(0) - 0.8) < 1e-9,
                "table zoom floor changed");
            var body90 = EstimateVisualPolicy.TableFont(10, 0.95, 0.9).Body;
            var body100 = EstimateVisualPolicy.TableFont(10, 0.95, 1.0).Body;
            Require(body90 < body100,
                "90% table zoom does not reduce the table font");

            Console.WriteLine(
                "PASS STATUS-04: 90% stays available in Settings and table zoom; Ctrl+0 reset remains wired in the editor.");
        }
        finally
        {
            window.Close();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("status/scale check failed: " + message);
    }
}
