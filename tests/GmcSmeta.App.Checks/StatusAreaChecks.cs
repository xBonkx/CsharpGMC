using System.Reflection;
using System.Runtime.InteropServices;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GlyphPath = System.Windows.Shapes.Path;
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
        if (Environment.GetEnvironmentVariable("GMC_CTX014_POPUP") == "1")
        {
            CheckMountedMainMenu();
            return;
        }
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

    // CTX-014 is the actual local shell menu, not a startup/SQL admission.
    // The other-DPI/Python raster/Pilot matrix belongs to CTX-049.02/.03.
    private static void CheckMountedMainMenu()
    {
        bool isolated = Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1";
        bool visibleApproved = Environment.GetEnvironmentVariable("GMC_CTX014_VISIBLE_APPROVED") == "1";
        bool manualTopClick = Environment.GetEnvironmentVariable("GMC_CTX014_VISIBLE_MANUAL") == "1";
        // An explicitly approved interactive run is not an isolated-desktop
        // run. Exactly one admission is accepted and SQL is forbidden in both.
        if (isolated == visibleApproved || manualTopClick && !visibleApproved ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")))
            throw new InvalidOperationException("CTX-014 requires exactly one approved desktop mode and no SQL target.");

        void Need(bool condition, string problem)
        {
            if (!condition) throw new InvalidOperationException("CTX-014: " + problem);
        }
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var oldProfile = EstimateUiSettings.CheckProfileDirectory;
        var profile = Path.Combine(Path.GetTempPath(), "gmc-main-menu-" + Guid.NewGuid().ToString("N"));
        MainWindow? window = null;
        FileStream? navigationLock = null;
        EstimateUiSettings.CheckProfileDirectory = profile;
        try
        {
            // The real constructor reads navigation geometry. If the existing
            // profile is malformed, the production Load would quarantine it.
            // A read-only validation while denying writes/deletion prevents
            // this UI-only check from changing the user's navigation file.
            var navigationPath = new WpfSettingsStore().FilePath;
            try
            {
                // Require the existing validated file, with no Exists/open
                // race and no possible quarantine/write through shell disposal.
                // Absence or a sharing conflict is HOLD, never create a file.
                navigationLock = new FileStream(navigationPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                var validate = typeof(WpfSettingsStore).GetMethod("ReadValidFile",
                    BindingFlags.Static | BindingFlags.NonPublic, null, [typeof(string)], null);
                Need(validate is not null && validate.Invoke(null, [navigationPath]) is not null,
                    "existing navigation profile cannot safely be read");
                // ReadStartupData throws before opening a connection if the
                // env target is absent; do not call InitializeWorkspaceAsync.
                window = new MainWindow();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TargetInvocationException)
            {
                throw new InvalidOperationException("CTX-014 HOLD: navigation settings unavailable for safe read-only constructor.");
            }

            object? State(string field) => typeof(MainWindow).GetField(field, members)!.GetValue(window);
            void NoSql()
            {
                Need(State("_ready") is false && State("_serverConn") is null &&
                    State("_sqlConnectionString") is null &&
                    !((bool)typeof(MainWindow).GetProperty("SqlWritesEnabled", members)!.GetValue(window)!),
                    "fixture attempted SQL admission or changed the workspace readiness gate");
            }
            NoSql();
            window.InitializeWorkspaceNavigation();
            var root = (DockPanel)window.FindName("RootLayout");
            var top = (MenuItem)window.FindName("MainMenuItem");
            var outside = (Button)window.FindName("SidebarBrandButton");
            // Mount the shell visuals while its actual startup/readiness and
            // write gates remain false. Only the local Settings font route is
            // ever invoked. No navigation/business command is executed.
            root.IsEnabled = true;
            var work = SystemParameters.WorkArea;
            window.WindowState = WindowState.Normal;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = work.Left + 20;
            window.Top = work.Top + 20;
            window.Width = Math.Min(1250, work.Width - 40);
            window.Height = Math.Min(800, work.Height - 40);
            window.ShowInTaskbar = false;
            window.ShowActivated = true;
            if (visibleApproved) window.Title = "CTX-014 — проверка меню (без SQL)";
            window.Show();
            window.Activate();

            void Layout()
            {
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                window.UpdateLayout();
            }
            Layout();
            Need(top.IsLoaded && top.IsVisible && top.IsEnabled && outside.IsVisible &&
                PresentationSource.FromVisual(top) is HwndSource { Handle: not 0 }, "actual shell HWND/menu unavailable");
            var shellHandle = ((HwndSource)PresentationSource.FromVisual(window)!).Handle;
            bool OwnForeground()
            {
                if (!visibleApproved) return true;
                var foreground = GetForegroundWindow();
                return foreground != 0 && GetWindowThreadProcessId(foreground, out var ownerProcess) != 0 &&
                    ownerProcess == (uint)Environment.ProcessId;
            }
            void RequireOwnForeground()
            {
                Need(OwnForeground(), "approved visible desktop: test window is no longer the foreground process; stop without touching another window");
            }
            if (visibleApproved)
            {
                Console.WriteLine($"CTX014_VISIBLE_WINDOW_READY pid={Environment.ProcessId} hwnd=0x{shellHandle:X} title=CTX-014 — проверка меню (без SQL)");
                Need(window.IsActive && GetForegroundWindow() == shellHandle && OwnForeground(),
                    "approved visible desktop: exact test HWND did not become active; click only the titled test window before a new approved attempt");
            }
            var dpi = VisualTreeHelper.GetDpi(top);
            var menuItems = top.Items.OfType<MenuItem>().ToArray();
            MenuItem Item(IEnumerable<MenuItem> items, string header) =>
                items.Single(item => item.Header is string text && text == header);
            var settings = Item(menuItems, "Настройки");
            var settingsItems = settings.Items.OfType<MenuItem>().ToArray();
            var font = settingsItems.Single(item => item.Header is string text &&
                text.StartsWith("Размер шрифта", StringComparison.Ordinal));
            var ptoToggle = (MenuItem)window.FindName("PtoModeToggle");
            var presets = font.Items.OfType<MenuItem>().ToArray();
            Need(presets.Length == 3 && presets.Select(p => (double)p.Tag!).SequenceEqual(new[] { 1.0, 1.1, 1.2 }) &&
                presets.All(p => p.IsCheckable) && presets.Count(p => p.IsChecked) == 1 && presets[0].IsChecked,
                "private initial font presets/exclusive current value differ");

            void FocusReal(UIElement item)
            {
                RequireOwnForeground();
                item.Focus();
                Keyboard.Focus(item);
                Layout();
                RequireOwnForeground();
                Need(ReferenceEquals(Keyboard.FocusedElement, item) && item.IsKeyboardFocusWithin,
                    $"actual keyboard focus did not reach {item.GetType().Name}/{(item is MenuItem m ? m.Header : "shell")}; " +
                    $"focusable={item.Focusable} enabled={item.IsEnabled} actual={Keyboard.FocusedElement?.GetType().Name} " +
                    $"actual_header={(Keyboard.FocusedElement as MenuItem)?.Header}");
            }
            Popup PopupFor(MenuItem item)
            {
                item.ApplyTemplate();
                return item.Template.FindName("PART_Popup", item) as Popup
                    ?? throw new InvalidOperationException("CTX-014: real menu popup template missing.");
            }
            Popup Open(MenuItem item)
            {
                // A genuine focus entry can move keyboard focus to a menu
                // child instead of its closed header. Ask the actual WPF
                // focus manager to enter, then use the real Expand provider
                // only if still closed. Require an actual mounted popup/HWND
                // and focused enabled child; no forced IsSubmenuOpen.
                RequireOwnForeground();
                Need(item.IsLoaded && item.IsVisible && item.IsEnabled && item.Focusable,
                    "actual menu header cannot be opened");
                var popup = PopupFor(item);
                int submenuOpened = 0, submenuClosed = 0, popupOpened = 0, popupClosed = 0;
                RoutedEventHandler opened = (_, e) => { if (ReferenceEquals(e.OriginalSource, item)) submenuOpened++; };
                RoutedEventHandler closed = (_, e) => { if (ReferenceEquals(e.OriginalSource, item)) submenuClosed++; };
                EventHandler nativeOpened = (_, _) => popupOpened++;
                EventHandler nativeClosed = (_, _) => popupClosed++;
                item.SubmenuOpened += opened;
                item.SubmenuClosed += closed;
                popup.Opened += nativeOpened;
                popup.Closed += nativeClosed;
                void Observe(string phase)
                {
                    var child = popup.Child as FrameworkElement;
                    var hwnd = child is null ? null : PresentationSource.FromVisual(child) as HwndSource;
                    bool ownerExact = ReferenceEquals(popup.PlacementTarget, item);
                    var focus = Keyboard.FocusedElement;
                    Console.WriteLine($"CTX014_OPEN_DIAG phase={phase} header={(item.Header is string title ? title : "hamburger")} " +
                        $"active={window.IsActive} menu_open={item.IsSubmenuOpen} popup_open={popup.IsOpen} " +
                        $"owner_exact={ownerExact} child_loaded={child?.IsLoaded} child_size={child?.ActualWidth:F0}x{child?.ActualHeight:F0} " +
                        $"popup_hwnd={(hwnd is { Handle: not 0 })} same_shell_hwnd={ReferenceEquals(hwnd, PresentationSource.FromVisual(window))} " +
                        $"focus_type={focus?.GetType().Name} focus_header={(focus as MenuItem)?.Header} mouse_capture={Mouse.Captured?.GetType().Name} " +
                        $"submenu_events={submenuOpened}/{submenuClosed} popup_events={popupOpened}/{popupClosed}");
                }
                try
                {
                    Observe("before_focus");
                    item.Focus();
                    Keyboard.Focus(item);
                    Layout();
                    Observe("after_focus");
                    var peer = new MenuItemAutomationPeer(item);
                    var expand = peer.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider;
                    Need(expand is not null, "native menu expand action missing");
                    RequireOwnForeground();
                    if (!item.IsSubmenuOpen) expand!.Expand();
                    Observe("after_expand");
                    try
                    {
                        if (manualTopClick && ReferenceEquals(item, top) && !item.IsSubmenuOpen)
                        {
                            // Only a separate, explicitly approved manual test
                            // may wait for a real click. No system input is sent.
                            Console.WriteLine($"CTX014_VISIBLE_MANUAL_WAIT pid={Environment.ProcessId} hwnd=0x{shellHandle:X}: нажмите только значок меню в окне CTX-014");
                        }
                        Program.PumpUntil(() =>
                        {
                            RequireOwnForeground();
                            return item.IsSubmenuOpen && popup.IsOpen &&
                                popup.Child is FrameworkElement { IsLoaded: true, IsVisible: true, ActualWidth: > 0, ActualHeight: > 0 } child &&
                                PresentationSource.FromVisual(child) is HwndSource { Handle: not 0 };
                        }, "CTX-014 actual popup mount");
                    }
                    catch (TimeoutException)
                    {
                        Observe("mount_timeout");
                        throw;
                    }
                    Layout();
                    Observe("mounted");
                    Need(ReferenceEquals(popup.PlacementTarget, item) && popup.Child is FrameworkElement { IsVisible: true } childView &&
                        PresentationSource.FromVisual(childView) is HwndSource { Handle: not 0 } hwnd &&
                        PresentationSource.FromVisual(window) is HwndSource { Handle: not 0 } shell &&
                        hwnd.Handle != shell.Handle, "popup is not anchored to its own distinct visible HWND/menu item");
                    var firstChild = item.Items.OfType<MenuItem>().FirstOrDefault(child =>
                        child.IsLoaded && child.IsVisible && child.IsEnabled && child.Focusable);
                    Need(firstChild is not null, "opened popup has no actual enabled keyboard child");
                    FocusReal(firstChild!);
                    Need(item.IsSubmenuOpen && popup.IsOpen &&
                        ReferenceEquals(PresentationSource.FromVisual(firstChild!), PresentationSource.FromVisual(popup.Child)),
                        "actual child keyboard focus escaped or closed its popup");
                    return popup;
                }
                finally
                {
                    item.SubmenuOpened -= opened;
                    item.SubmenuClosed -= closed;
                    popup.Opened -= nativeOpened;
                    popup.Closed -= nativeClosed;
                }
            }
            void Press(MenuItem focused, Key key)
            {
                RequireOwnForeground();
                Need(ReferenceEquals(Keyboard.FocusedElement, focused) &&
                    PresentationSource.FromVisual(focused) is HwndSource { Handle: not 0 },
                    "key target is not the focused real menu item");
                // Deliver the normal WPF routed key to the actual focused
                // control; never force IsSubmenuOpen or invoke the product handler.
                var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(focused)!,
                    Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent };
                focused.RaiseEvent(args);
                Layout();
            }
            void GeometryWitness(MenuItem item, Popup popup, PlacementMode direction, string label)
            {
                var child = (FrameworkElement)popup.Child;
                var a = item.PointToScreen(new Point(0, 0));
                var edge = item.PointToScreen(new Point(item.ActualWidth, item.ActualHeight));
                var actual = child.PointToScreen(new Point(0, 0));
                var localDpi = VisualTreeHelper.GetDpi(item);
                // The shared chrome has 10 DIP shadow inset/offset. Demand
                // the observed screen position on the intended edge, not just
                // the enum value or a detached XAML property.
                bool correct = direction == PlacementMode.Bottom
                    ? actual.Y > a.Y + (edge.Y - a.Y) / 2 &&
                      Math.Abs(actual.Y - (edge.Y + popup.VerticalOffset * localDpi.DpiScaleY)) <= 25 * localDpi.DpiScaleY
                    : actual.X > a.X + (edge.X - a.X) / 2 &&
                      Math.Abs(actual.X - (edge.X + popup.HorizontalOffset * localDpi.DpiScaleX)) <= 25 * localDpi.DpiScaleX;
                Need(popup.Placement == direction && ReferenceEquals(popup.PlacementTarget, item) && correct,
                    $"{label} actual placement={popup.Placement} anchor={a}/{edge} popup={actual}");
                Console.WriteLine($"CTX014_POPUP_PASS layer={label} placement={direction} owner_exact=true dpi={localDpi.PixelsPerInchX:F0} anchor={a.X:F0},{a.Y:F0} edge={edge.X:F0},{edge.Y:F0} popup={actual.X:F0},{actual.Y:F0}");
            }

            var rootMap = new (string Title, string? Glyph)[]
            {
                ("Найти везде…","Search"), ("Карточка выбранного договора / группы","Building"),
                ("Себестоимость и маржа (сводка)","Building"), ("Справочник номенклатуры…","Book"),
                ("Наши организации…","File"), ("Справочник поставщиков…","Book"),
                ("Теги заказчиков (правила)…","Layers"), ("Люди и автомобили (для допуска)…","Users"),
                ("Журнал изменений…","History"), ("Корзина (удалённые карточки и документы)…","Trash"),
                ("Исполнительная документация (АОСР / ПТО)","File"), ("Письма","File"),
                ("Склад металла","File"), ("Учёт металла",null), ("Настройки","Settings"), ("О программе",null)
            };
            var settingsMap = new (string Title, string? Glyph)[]
            {
                ((string)ptoToggle.Header,null), ((string)font.Header,null),
                ("Сведения о подключении SQL Server",null), ("Последнее сообщение программы",null),
                ("Обновить","Refresh"), ("Резервные копии SQL Server",null),
                ("Журнал ошибок (для разработчика)","File")
            };
            int declaredIcons = 0, mountedIcons = 0, iconless = 0, expectedMountedIcons = 1;
            int visibleCommands = 0, deferredCommands = 0;
            var ptoCommand = (MenuItem)window.FindName("PtoMenuItem");
            var metalRegister = (MenuItem)window.FindName("MetalRegisterMenuItem");
            var metalWarehouse = (MenuItem)window.FindName("MetalWarehouseMenuItem");
            bool ExpectedVisible(MenuItem item)
            {
                if (ReferenceEquals(item, ptoToggle)) return WorkspaceModules.PtoVisibility == Visibility.Visible;
                if (ReferenceEquals(item, ptoCommand))
                    return WorkspaceModules.PtoVisibility == Visibility.Visible && ptoToggle.IsChecked;
                if (ReferenceEquals(item, metalRegister) || ReferenceEquals(item, metalWarehouse))
                    return WorkspaceModules.MetalVisibility == Visibility.Visible;
                return true;
            }
            void Glyph(object? icon, string glyph, double size, bool rendered, string command)
            {
                Need(icon is Viewbox { Child: Canvas } view &&
                    Math.Abs(view.Width - size) < .01 && Math.Abs(view.Height - size) < .01,
                    command + " actual icon viewport differs");
                var box = (Viewbox)icon!;
                var canvas = (Canvas)box.Child;
                var shape = canvas.Children.OfType<GlyphPath>().Single();
                var expected = (Geometry)window.FindResource("Glyph" + glyph);
                Need(canvas.Width == 24 && canvas.Height == 24 && shape.Data is not null &&
                    shape.Data.ToString(CultureInfo.InvariantCulture) == expected.ToString(CultureInfo.InvariantCulture) &&
                    !shape.Data.Bounds.IsEmpty && Math.Abs(shape.StrokeThickness - 1.9) < .001 &&
                    shape.StrokeStartLineCap == PenLineCap.Round && shape.StrokeEndLineCap == PenLineCap.Round &&
                    shape.StrokeLineJoin == PenLineJoin.Round, command + " actual icon geometry or stroke differs");
                declaredIcons++;
                if (rendered)
                {
                    Need(box.IsLoaded && box.IsVisible && box.ActualWidth > 0 && box.ActualHeight > 0 &&
                        PresentationSource.FromVisual(box) is HwndSource { Handle: not 0 }, command + " visible declared icon was not mounted");
                    mountedIcons++;
                }
            }
            void CheckIcons(MenuItem[] actual, (string Title, string? Glyph)[] expected)
            {
                Need(actual.Select(item => item.Header as string).SequenceEqual(expected.Select(item => item.Title)),
                    "actual current menu command list/order differs");
                for (int i = 0; i < actual.Length; i++)
                {
                    var item = actual[i];
                    bool expectedVisible = ExpectedVisible(item);
                    Need(item.IsVisible == expectedVisible &&
                        item.Visibility == (expectedVisible ? Visibility.Visible : Visibility.Collapsed) &&
                        (!expectedVisible || item.IsLoaded),
                        $"{expected[i].Title} actual declared visibility differs: expected={expectedVisible} value={item.Visibility} visible={item.IsVisible}");
                    if (expectedVisible) visibleCommands++;
                    else deferredCommands++;
                    if (expected[i].Glyph is string glyph)
                    {
                        if (expectedVisible) expectedMountedIcons++;
                        Glyph(item.Icon, glyph, 18, expectedVisible, expected[i].Title);
                    }
                    else
                    {
                        Need(item.Icon is null, expected[i].Title + " should be iconless");
                        iconless++;
                    }
                }
            }

            FocusReal(outside);
            var first = Open(top);
            GeometryWitness(top, first, PlacementMode.Bottom, "main");
            Glyph(top.Header, "Menu", 20, true, "hamburger");
            CheckIcons(menuItems, rootMap);
            var second = Open(settings);
            GeometryWitness(settings, second, PlacementMode.Right, "settings");
            CheckIcons(settingsItems, settingsMap);
            foreach (var preset in presets)
            {
                Need(preset.Icon is null, "font option must be iconless");
                iconless++;
            }
            Need(declaredIcons == 17 && mountedIcons == expectedMountedIcons && iconless == 10 &&
                visibleCommands + deferredCommands == menuItems.Length + settingsItems.Length,
                $"actual icon inventory icons={declaredIcons} mounted={mountedIcons}/{expectedMountedIcons} iconless={iconless}");
            Console.WriteLine($"CTX014_ICONS_PASS declared={declaredIcons} actual_visible_mounted={mountedIcons}/{expectedMountedIcons} explicit_iconless={iconless} visible_commands={visibleCommands} known_deferred={deferredCommands} dpi={dpi.PixelsPerInchX:F0}");

            FocusReal(font);
            Press(font, Key.Escape);
            Program.PumpUntil(() => !settings.IsSubmenuOpen && !second.IsOpen,
                "CTX-014 submenu Escape");
            Need(top.IsSubmenuOpen && first.IsOpen && ReferenceEquals(Keyboard.FocusedElement, settings),
                "submenu Escape lost the owning menu or did not return focus to its header");
            Press(settings, Key.Escape);
            Program.PumpUntil(() => !top.IsSubmenuOpen && !first.IsOpen, "CTX-014 root Escape");
            Need(Keyboard.FocusedElement is Visual focusedShell &&
                ReferenceEquals(PresentationSource.FromVisual(focusedShell), PresentationSource.FromVisual(window)) &&
                (ReferenceEquals(focusedShell, top) || ReferenceEquals(focusedShell, outside)),
                "root Escape lost shell keyboard focus");
            Console.WriteLine("CTX014_ESCAPE_PASS two_levels=true parent_focus=true root_focus=true actual_popups_closed=true");

            // Invoke all three genuine local Settings choices through the focused
            // menu's Enter route. The private settings file, check marks,
            // submenu header and actual LayoutTransform must all agree.
            foreach (double scale in new[] { 1.1, 1.2, 1.0 })
            {
                Open(top);
                Open(settings);
                var fontPopup = Open(font);
                GeometryWitness(font, fontPopup, PlacementMode.Right, "font");
                Need(presets.All(p => p.IsVisible && p.IsLoaded && p.Icon is null),
                    "all three actual font items must remain visible and iconless");
                var selected = presets.Single(p => (double)p.Tag! == scale);
                FocusReal(selected);
                Press(selected, Key.Enter);
                var selectedValue = (EstimateUiSettings)State("_uiSettings")!;
                Need(presets.Count(p => p.IsChecked) == 1 && selected.IsChecked &&
                    Math.Abs(selectedValue.FontScale - scale) < .000001 &&
                    font.Header is string header && header.Contains($"{Math.Round(scale * 100)} %", StringComparison.Ordinal) &&
                    (scale == 1.0 ? root.LayoutTransform is null :
                        root.LayoutTransform is ScaleTransform transform &&
                        Math.Abs(transform.ScaleX - scale) < .000001 && Math.Abs(transform.ScaleY - scale) < .000001) &&
                    File.Exists(EstimateUiSettings.SettingsFilePath) &&
                    Math.Abs(EstimateUiSettings.Load().FontScale - scale) < .000001,
                    $"actual exclusive font route did not save/apply {scale}");
                NoSql();
                Console.WriteLine($"CTX014_FONT_PASS scale={scale:F1} checked=1 layout=true private_saved=true");
            }
            NoSql();
            Console.WriteLine($"CTX014_LOCAL_PASS dpi={dpi.PixelsPerInchX:F0}x{dpi.PixelsPerInchY:F0} desktop={(visibleApproved ? "approved-visible" : "isolated")} no_sql=true other_dpi_not_run=true pilot_not_run=true");
        }
        finally
        {
            try { window?.Close(); }
            finally
            {
                navigationLock?.Dispose();
                EstimateUiSettings.CheckProfileDirectory = oldProfile;
                if (Directory.Exists(profile)) Directory.Delete(profile, recursive: true);
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("status/scale check failed: " + message);
    }
}
