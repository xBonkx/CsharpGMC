using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Demo;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class MainWindow : Window
{
    private static readonly string WindowTitle = "ГМЦ-Смета v" +
        (typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0] ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3));

    private SqlConnection? _serverConn;
    private volatile bool _startupClosed;
    private bool _startupInProgress;
    private CancellationTokenSource? _startupReadCancellation;
    private readonly string? _sqlConnectionString;

    /// <summary>
    /// Отмена/повтор всех правок сметы одной сессии (smeta/undo.py): стеки живут
    /// в памяти процесса и переживают переключение документов, снимки и запись —
    /// на SQL Server, одним Serializable-транзакцией с верификацией.
    /// </summary>
    internal static UndoManager Undo { get; private set; } = null!;

    private readonly List<DocRow> _docs = new();
    private readonly List<ObjectRow> _objects = new();
    private int _pendingOpen;
    private string? _pendingGmcs;

    private bool _ready;
    private double _sidebarWidth = 300;
    private int? _openDocumentId;
    private long _estimateOpenGeneration;
    private System.Threading.CancellationTokenSource? _estimateCacheValidation;
    private int? _pendingEstimateFocus;
    private bool _pendingEstimateActs;
    private NavigationMode? _shownMode;
    private readonly WpfSettingsStore _navigationSettings = new();
    private readonly EstimateUiSettings _uiSettings = EstimateUiSettings.Load();
    private NavigationMode _preferredNavigationMode = NavigationMode.Contracts;
    private readonly Dictionary<NavigationMode, HashSet<string>> _expanded = new();
    private readonly Dictionary<int, TreeViewItem> _documentNodes = new();
    private readonly Dictionary<int, TreeViewItem> _objectNodes = new();
    private readonly Dictionary<int, PendingNavigationDocuments> _pendingNavigationDocuments = new();
    private static readonly object NavigationPlaceholder = new();
    private sealed record PendingNavigationDocuments(IReadOnlyList<DocRow> Documents, HashSet<string>? Opened, HashSet<string>? Known);
    // На время поиска временно раскрываем совпадения, затем возвращаем состояние пользователя.
    private Dictionary<TreeViewItem, bool>? _searchExpansionSnapshot;
    private GridSearchDebounce? _navigationSearchTimer;
    private NavigationSearchIndex _navigationSearchIndex = new(Array.Empty<NavigationObject>());
    private bool _syncingNavigation;
    private (bool Wide, bool Progress)? _objectTileLayout;
    private ObjectRow? _selectedObject;
    private DirectorView? _directorView;
    public static readonly DependencyProperty CardWidthProperty = DependencyProperty.Register(
        nameof(CardWidth), typeof(double), typeof(MainWindow), new PropertyMetadata(340d));
    public double CardWidth { get => (double)GetValue(CardWidthProperty); set => SetValue(CardWidthProperty, value); }

    public MainWindow()
    {
        if (DemoMode.OwnedShellActive)
            throw new InvalidOperationException("Owned shell requires an admitted startup lease.");
        _sqlConnectionString = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION");
        BeginEarlyStartupRead();
        try { InitializeStartupShell(); }
        catch { RetireEarlyStartupRead(); throw; }
    }

    internal MainWindow(SqlWorkspaceStartupAdmission.OwnedStartupLease lease)
    {
        if (!DemoMode.OwnedShellActive || !lease.HasRetainedTransport || lease.Cursor.IsPartial)
            throw new InvalidOperationException("Owned shell startup admission is incomplete.");
        _sqlConnectionString = lease.ConnectionString;
        _ownedShellNonce = lease.Nonce;
        _ownedShellCursor = lease.Cursor;
        _ownedStartupLease = lease;
        try { InitializeStartupShell(); }
        catch { RetireEarlyStartupRead(); throw; }
    }

    private void InitializeStartupShell()
    {
        StartupTrace.Mark("main_initialize_component_begin");
        InitializeComponent();
        StartupTrace.Mark("main_initialize_component_end");
        StartupTrace.Mark("main_shell_setup_begin");
        InitializeDeferredDocumentSelection();
        Closing += (_, e) => { if (_peopleWorkspace is { } view && !view.TryLeave()) e.Cancel = true; };
        Closing += GuardShellTrashClose;
        Closing += GuardOwnedObjectHeaderClose;
        Title = WindowTitle + " — C#" +
            (GmcSmeta.Core.Demo.DemoMode.Active ? " · ТЕСТОВЫЙ РЕЖИМ" : "");
        _navigationSearchTimer = GridSearchDebounce.Create(ApplyNavigationFilter,
            () => _ready && !_startupClosed, delayMs: 180);
        InitializeEstimateCacheTrim();
        StartupTrace.Mark("main_shell_setup_end");
        StartupTrace.Mark("main_settings_apply_begin");
        ApplyFontScale(_uiSettings.FontScale);
        RestoreWindowGeometry();
        // Start maximized even when the previous session ended in a smaller window.
        WindowState = WindowState.Maximized;
        StartupTrace.Mark("main_settings_apply_end");
        StartupTrace.Mark("main_pto_menu_begin");
        InitializePtoMenu();
        StartupTrace.Mark("main_pto_menu_end");
        if (_ownedShellNonce is null)
        {
            var intent = WorkspaceStartupPolicy.ParseIntent(Environment.GetCommandLineArgs());
            _pendingOpen = intent.DocumentId;
            _pendingGmcs = intent.LinkPath;
        }
        RootLayout.IsEnabled = false;
        DatabaseLabel.Text = GmcSmeta.Core.Demo.DemoMode.Active
            ? "ТЕСТ · локальный SQL Server · подключение…" : "SQL Server · подключение…";
        ShowStartupMessage("Загрузка объектов и документов…");
    }

    private void ShowStartupMessage(string text)
    {
        StatusText.Text = text;
        var message = new TextBlock
        {
            Text = text,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = LayoutSpacing.Get("LayoutEmptyWorkspaceInset"),
        };
        message.SetResourceReference(FrameworkElement.StyleProperty, "UiWrappedHeading");
        message.SetResourceReference(TextBlock.FontSizeProperty, "UiH2Size");
        ShowPage(message);
    }

    // SQL runs only on the background worker, overlapping construction of the shell.
    // The connection is handed to the UI only after all startup reads finish.
    private StartupData ReadStartupData(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_startupClosed) throw new OperationCanceledException();
        if (_ownedShellNonce is not null || DemoMode.OwnedShellActive)
            throw new InvalidOperationException("Owned startup cannot read through the legacy protocol.");
        var cs = _sqlConnectionString;
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("Укажи GMC_SMETA_SQL_CONNECTION — подключение к отдельной тестовой базе SQL Server.");
        SqlServerWorkspace.RequirePilotDatabase(cs);
        StartupTrace.Mark("main_sql_open_begin");
        using var timing = StartupTrace.MeasureElapsed("workspace_startup_sql_open");
        var connection = SqlServerDatabase.OpenAsync(cs, token).GetAwaiter().GetResult();
        return WorkspaceStartupPolicy.ReadOwned(connection, () =>
        {
            timing?.Dispose();
            StartupTrace.Mark("main_sql_open_end");
            if (_startupClosed) throw new OperationCanceledException();
            StartupTrace.Mark("main_navigation_read_begin");
            var (objects, documents) = Workspace.ReadConsistentNavigation(connection, token);
            token.ThrowIfCancellationRequested();
            StartupTrace.Mark("main_navigation_read_end");
            if (_startupClosed) throw new OperationCanceledException();
            return new StartupData(connection, objects, documents);
        });
    }

    internal async Task<bool> InitializeWorkspaceAsync(bool offerRetry = true)
    {
        Dispatcher.VerifyAccess();
        if (_ready) return true;
        if (_startupInProgress || _startupClosed) return false;
        _startupInProgress = true;
        using var cancellation = new CancellationTokenSource();
        _startupReadCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            while (!_startupClosed)
            {
                RootLayout.IsEnabled = false;
                ShowStartupMessage("Загрузка объектов и документов…");
                try
                {
                    using var operationTiming = StartupTrace.BeginOperation();
                    using var loadTiming = StartupTrace.MeasureElapsed("workspace_startup_read");
                    var loaded = await ReadInitialWorkspaceAsync(token);
                    loadTiming?.Dispose();
                    if (_startupClosed || token.IsCancellationRequested)
                    {
                        loaded.Connection.Dispose();
                        return false;
                    }
                    _serverConn = loaded.Connection;
                    _objects.AddRange(loaded.Objects);
                    _docs.AddRange(loaded.Documents);
                    if (_ownedShellNonce is not null)
                    {
                        Undo = null!;
                        Title = SqlRuntimeAdmission.Active
                            ? WindowTitle + " — C# · S-01"
                            : WindowTitle + " — C# · S-01 · ИЗОЛИРОВАННЫЙ СТЕНД";
                        DatabaseLabel.Text = (SqlRuntimeAdmission.Active ? "S-01 · " : "S-01 · изолированная база · ") + _serverConn.Database;
                    }
                    else
                    {
                        Undo = new UndoManager(
                            id => SqlServerUndo.ReadConsistent(_sqlConnectionString!, id),
                            (id, target, expected, undo) => SqlServerUndo.Apply(_sqlConnectionString!, id, target, expected, undo),
                            (id, target, expected, undo) => SqlServerUndo.ApplyLocal(_sqlConnectionString!, id, target, expected, undo));
                        var schema31Preview = SqlSchemaCompatibility.IsPreviewDatabase(_serverConn.Database);
                        Title = GmcSmeta.Core.Demo.DemoMode.Active
                            ? WindowTitle + " — C# · ТЕСТОВЫЙ РЕЖИМ"
                            : schema31Preview
                                ? WindowTitle + " — C# · схема 31 · ТОЛЬКО ЧТЕНИЕ · суммы не проверены"
                                : WindowTitle + " — C# · SQL Server";
                        DatabaseLabel.Text = SqlServerWorkspace.DescribeConnection(_sqlConnectionString!)
                            + (GmcSmeta.Core.Demo.DemoMode.Active ? " · ТЕСТОВЫЙ РЕЖИМ" :
                                schema31Preview ? " · ПРОСМОТР v31 (не для расчётов и экспорта)" : "");
                    }
                    NewObjectButton.IsEnabled = SqlWritesEnabled || CanOfferOwnedObjectCreate;
                    ObjectNewKpButton.IsEnabled = SqlWritesEnabled;
                    ObjectPropertiesButton.IsEnabled = SqlWritesEnabled;
                    ObjectMoreButton.IsEnabled = SqlWritesEnabled;
                    ObjectRenameButton.IsEnabled = SqlWritesEnabled;
                    RestoreNavigationMode();
                    StartupTrace.Mark("main_tree_build_begin");
                    RefreshNavigation();
                    StartupTrace.Mark("main_tree_build_end");
                    ShowEmptyPage();
                    _ready = true;
                    RootLayout.IsEnabled = true;
                    // Do not give the brand button initial keyboard focus. Preserve a user-selected control.
                    if (ObjectSearch.IsVisible && (System.Windows.Input.Keyboard.FocusedElement is null ||
                        ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement, SidebarBrandButton)))
                        ObjectSearch.Focus();
                    StartupTrace.Mark("main_workspace_data_ready");
                    ObserveReadyWorkspaceRender();
                    // Dispatcher idle is a queue/layout milestone, not proof of a physical monitor frame.
                    if (StartupTrace.Enabled)
                        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() =>
                        {
                            if (_ready && !_startupClosed) StartupTrace.Mark("main_workspace_dispatcher_idle");
                        }));
                    // Consume the startup intent once, after the document list is available.
                    var openId = _pendingOpen;
                    var linkPath = _pendingGmcs;
                    _pendingOpen = 0;
                    _pendingGmcs = null;
                    if (openId != 0) OpenEstimate(openId);
                    if (linkPath is not null) OpenGmcsLink(linkPath);
                    return true;
                }
                catch (Exception e)
                {
                    _serverConn?.Dispose();
                    _serverConn = null;
                    _ready = false;
                    _objects.Clear();
                    _docs.Clear();
                    if (_startupClosed || token.IsCancellationRequested) return false;
                    RootLayout.IsEnabled = false;
                    NavigationTree.Items.Clear();
                    _documentNodes.Clear();
                    _objectNodes.Clear();
                    _pendingNavigationDocuments.Clear();
                    StartupTrace.Mark("main_initialization_error");
                    GmcSmeta.Core.Demo.DemoMode.ReportSmokeFailure("workspace-initialization", e);
                    try
                    {
                        File.WriteAllText(DiagnosticLogPath("GmcSmeta-Next-startup-error.txt"),
                            $"{DateTime.UtcNow:O}: {e.GetType().Name}");
                    }
                    catch { /* лог не критичен */ }
                    DatabaseLabel.Text = "SQL Server · не подключено";
                    ShowStartupMessage("Не удалось загрузить данные SQL Server.");
                    if (!offerRetry || _ownedShellNonce is not null) return false;
                    if (MessageBox.Show(this, e.Message + "\n\nПовторить подключение?",
                            "Не удалось открыть базу", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                            MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        Close();
                        return false;
                    }
                }
            }
            return false;
        }
        finally
        {
            if (ReferenceEquals(_startupReadCancellation, cancellation)) _startupReadCancellation = null;
            _startupInProgress = false;
        }
    }

    private NavigationMode CurrentMode => ArchiveMode.IsChecked == true ? NavigationMode.Archive :
        KpMode.IsChecked == true ? NavigationMode.Kp : NavigationMode.Contracts;

    private void RestoreNavigationMode()
    {
        try
        {
            var settings=_navigationSettings.Load().Settings;
            RestoreNavigationActivity(settings);
            if (settings.NavigationMode == "kp")
            {
                _preferredNavigationMode = NavigationMode.Kp;
                KpMode.IsChecked = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LogError(ex); }
    }

    private void RememberNavigationMode()
    {
        var mode = CurrentMode;
        if (mode == NavigationMode.Archive || mode == _preferredNavigationMode) return;
        try
        {
            var current = _navigationSettings.Load().Settings;
            _navigationSettings.Save(current with { NavigationMode = mode == NavigationMode.Kp ? "kp" : "contracts" });
            _preferredNavigationMode = mode;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LogError(ex); }
    }

    private void Navigation_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        if (!CanLeaveScopedEstimate())
        {
            var mode = _shownMode ?? _preferredNavigationMode;
            _ready = false;
            try
            {
                (mode == NavigationMode.Archive ? ArchiveMode : mode == NavigationMode.Kp ? KpMode : ContractsMode).IsChecked = true;
            }
            finally { _ready = true; }
            return;
        }
        RememberNavigationMode();
        RefreshNavigation();
        ShowEmptyPage();
    }

    private void ObjectSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _navigationSearchTimer is null) return;
        _navigationSearchTimer.Schedule(ObjectSearch.Text);
    }

    private void ClearObjectSearch_Click(object sender, RoutedEventArgs e)
    {
        GridSearchDebounce.ClearAndFocus(ObjectSearch);
    }

    private void ObjectSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || string.IsNullOrEmpty(ObjectSearch.Text)) return;
        ObjectSearch.Clear();
        e.Handled = true;
    }

    private void RestoreNavigationSearchExpansion()
    {
        if (_searchExpansionSnapshot is null) return;
        var snapshot = _searchExpansionSnapshot;
        _searchExpansionSnapshot = null; // Expansion can lazily create children.
        foreach (var (node, wasExpanded) in snapshot)
            node.IsExpanded = wasExpanded;
    }

    // Python Nav: 16 DIP per level; its 7px item padding over a 19px line is a 33-DIP row,
    // here a 17-DIP line with 8 DIP above and below. Indent only the row content.
    private static Thickness NavigationRowPadding(int depth) => new(16 * Math.Max(0, depth), 8, 4, 8);

    private void ApplyNavigationFilter()
    {
        var searching = !string.IsNullOrWhiteSpace(ObjectSearch.Text);
        if (searching)
            _searchExpansionSnapshot ??= Descendants(NavigationTree.Items)
                .ToDictionary(node => node, node => node.IsExpanded);

        _navigationSearchTimer?.Stop();
        using var timing = StartupTrace.Measure("navigation_filter");
        var visible = _navigationSearchIndex.Match(ObjectSearch.Text);
        foreach (TreeViewItem year in NavigationTree.Items)
        {
            var yearVisible = false;
            foreach (TreeViewItem node in year.Items)
            {
                var matched = node.Tag is ObjectRow obj && visible.Contains(obj.Id);
                yearVisible |= matched;
                var visibility = matched ? Visibility.Visible : Visibility.Collapsed;
                if (node.Visibility != visibility) node.Visibility = visibility;
                // Совпадение в названии документа тоже должно быть видно под объектом.
                if (searching && matched)
                {
                    EnsureObjectDocuments(node);
                    if (!node.IsExpanded) node.IsExpanded = true;
                }
            }
            var yearVisibility = yearVisible ? Visibility.Visible : Visibility.Collapsed;
            if (year.Visibility != yearVisibility) year.Visibility = yearVisibility;
            if (searching && year.Visibility == Visibility.Visible)
                year.IsExpanded = true;
        }
        if (!searching) RestoreNavigationSearchExpansion();
    }

    private static string NodeKey(TreeViewItem node) => node.Tag switch
    {
        ObjectRow o => "obj:" + o.Id, DocRow d => "doc:" + d.Id, _ => "year:" + node.Tag
    };

    private static IEnumerable<TreeViewItem> Descendants(ItemCollection items)
    {
        foreach (TreeViewItem node in items)
        {
            if (ReferenceEquals(node.Tag, NavigationPlaceholder)) continue;
            yield return node;
            foreach (var child in Descendants(node.Items)) yield return child;
        }
    }

    private void NavigationTree_PreviewDocumentInput(object sender, RoutedEventArgs e)
    {
        if (HandleReverseCopyOnlyTreeInput(e)) return;
        if (e.Handled || !_ready || _syncingNavigation ||
            ScopedShellNonce is not { } nonce || PageHost.Content is not EstimateView editing ||
            editing.ScopedNonce != nonce || _openDocumentId is not int sourceId) return;

        var target = e switch
        {
            MouseButtonEventArgs => NavigationHeaderFrom(e.OriginalSource as DependencyObject) ?? NavigationNodeUnderMouse(),
            KeyboardFocusChangedEventArgs { NewFocus: TreeViewItem node } => node,
            _ => null
        };
        static bool OrdinaryDocument(DocRow doc) => doc is { IsStage: false, StageRest: false, IsKpArchived: false } &&
            doc.Kind is "kp" or "main" or "dop";
        if (target?.Tag is not DocRow doc || doc.Id == sourceId || !OrdinaryDocument(doc) ||
            !_documentNodes.TryGetValue(doc.Id, out var current) || !ReferenceEquals(current, target)) return;
        // A price binding updates on LostFocus, before SelectedItemChanged can restore the old node.
        var pending = editing.HasUnsettledCacheWrites;
        bool offerRecovery = e is MouseButtonEventArgs { ChangedButton: MouseButton.Left } &&
            editing.CanOfferDocumentSwitchRecovery;
        if (!offerRecovery && !editing.HasDocumentSwitchInput)
        {
            if(e is MouseButtonEventArgs {ChangedButton:MouseButton.Left})TryRetireCleanSidebarRead(editing,doc);
            return;
        }
        if (_docs.FirstOrDefault(d => d.Id == sourceId) is not { } source ||
            !OrdinaryDocument(source) || !editing.MatchesDocumentIdentity(source)) return;
        e.Handled = true;
        if (offerRecovery)
        {
            QueueDocumentSwitchRecovery(editing, source, doc, target);
            return;
        }
        if(pending&&e is MouseButtonEventArgs {ChangedButton:MouseButton.Left}&&TryDeferDocumentSelection(editing,source,doc,target))return;
        if (pending || editing.HasCellRecovery) ReportScopedNavigationBlocked(editing);
        else ShowNavigationRefusal(NavigationInputHint);
    }

    private void NavigationTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        ++_treeSelectionVersion;
        CancelDeferredDocumentSelection();
        if (_startupClosed || !_ready || _syncingNavigation || e.NewValue is not TreeViewItem node ||
            ReferenceEquals(node.Tag, NavigationPlaceholder) ||
            !ReferenceEquals(NavigationTree.SelectedItem, node)) return;
        if(RefuseReverseCopyOnlySelection(node))return;
        var owner = CaptureTreeSelectionOwner();
        CommandManager.InvalidateRequerySuggested();
        if (node.Tag is DocRow destination && destination.Id != _openDocumentId &&
            !PrepareCleanDocumentDeparture(destination, owner, node)) return;
        if ((node.Tag is not DocRow selected || selected.Id != _openDocumentId) && !CanLeaveScopedEstimate())
        {
            QueueBlockedNavigationSelection(owner);
            return;
        }
        if (!owner.Matches(CaptureTreeSelectionOwner())) return;
        NavigationRefusal.Visibility = Visibility.Collapsed;
        if (node.Tag is DocRow doc) OpenEstimate(doc.Id);
        else if (node.Tag is ObjectRow obj) ShowObject(obj);
        else ShowEmptyPage();
    }

    private DirectorView CreateDirectorView(string? nonce, SqlWriteFeedCursor? displayed)
    {
        var connection = _sqlConnectionString!;
        var view = new DirectorView(connection, nonce, displayed, nonce is null ? null : () =>
            !_startupClosed && connection == _sqlConnectionString && ScopedShellNonce == nonce ? ScopedShellCursor : null);
        view.ObjectOpenRequested += id =>
        {
            if (!ReferenceEquals(PageHost.Content, view)) return;
            var obj = _objects.FirstOrDefault(o => o.Id == id);
            if (obj is not null) SelectObjectFromNavigation(obj);
        };
        return view;
    }

    // An unsettled scoped owner cannot be reopened from cache for F5 recovery.
    private bool CanLeaveScopedEstimate()
    {
        if (ScopedShellNonce is null || PageHost.Content is not EstimateView editing ||
            editing.CanTransferDocument || editing.CanLeaveCleanOpening)
            return true;
        ReportScopedNavigationBlocked(editing);
        return false;
    }

    private void ShowHome()
    {
        if (_serverConn is null || !CanLeaveScopedEstimate()) return;
        var nonce = ScopedShellNonce;
        var displayed = nonce is null ? null : ScopedShellCursor;
        if (nonce is not null && displayed is null)
        {
            StatusText.Text = "Не удалось подтвердить поколение журнала S-01. Требуется сверка.";
            return;
        }
        ActivateDocumentsWorkspace();
        if (NavigationTree.SelectedItem is TreeViewItem node) node.IsSelected = false;
        if (_directorView is null || _directorView.OwnedNonce != nonce)
            _directorView = CreateDirectorView(nonce, displayed);
        ResetPageSelection();
        ShowPage(_directorView);
        StatusText.Text = "Сводка по объектам · SQL Server";
    }

    private void ShowEmptyPage()
    {
        ActivateDocumentsWorkspace();
        ResetPageSelection();
        ShowPage(null);
        StatusText.Text = "SQL Server · выберите объект или документ слева";
    }

    private void ResetPageSelection()
    {
        EndPageRename();
        _pendingEstimateActs = false;
        _openDocumentId = null;
        _selectedObject = null;
        _objectCardItems = Array.Empty<object>();
        PublishObjectCardPage(0, true);
        ObjectTotals.DataContext = null;
        _objectTotalsUserVisible = null;
        UpdateObjectTotalsVisibility();
    }

    private void ShowPage(FrameworkElement? page)
    {
        if(!ReferenceEquals(PageHost.Content,page))CancelDeferredDocumentSelection();
        RetainScopedShellBinding();
        var nonce = ScopedShellNonce;
        // A delayed or cached page must never change the admitted protocol.
        // The owned legal card is modal; the embedded card is legacy only.
        if (page is EstimateView estimate && estimate.ScopedNonce != nonce ||
            page is DirectorView director && director.OwnedNonce != nonce ||
            nonce is not null && page is AgreementCardView)
            throw new InvalidOperationException("Изменился режим рабочего пространства. Откройте документ заново.");
        if (!ReferenceEquals(PageHost.Content,page)) EndNavigationVisit();
        ++_estimateOpenGeneration; // Invalidate background navigation, including object/home switches.
        CancelNavigationRefresh();
        CancelEstimateCacheValidation();
        _objectCardTransitionPending = false;
        CancelObjectCardRead();
        PageHost.Content = page;
        PageHost.IsEnabled = true;
        ObjectPage.ClearValue(ResponsiveToolbarPanel.KeepInputColorProperty);
        EmptyPage.Visibility = page is null ? Visibility.Visible : Visibility.Collapsed;
        CommandManager.InvalidateRequerySuggested();
        ScheduleEstimateCacheTrim();
    }

    private void Home_Click(object sender, RoutedEventArgs e) => ShowHome();

    private bool CanUsePrimaryCreate => CurrentMode == NavigationMode.Kp && ScopedShellNonce is not null
        ? !_startupClosed && _serverConn is not null
        : SqlWritesEnabled || CanOfferOwnedObjectCreate;

    private async void NewObject_Click(object sender, RoutedEventArgs e)
    {
        if (!CanUsePrimaryCreate) return;
        if (CurrentMode == NavigationMode.Kp && ScopedShellNonce is { } nonce)
            await RunOwnedPrimaryEmptyKpAsync(nonce);
        else EditObjectProperties(null);
    }
    private void ObjectProperties_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is not { } obj) return;
        if (ScopedShellNonce is not null && CurrentMode == NavigationMode.Contracts && _objectHeaderPending is null)
        {
            if (!_objectHeaderBusy && _ownedPageRenameDraft is null && CanOpenOwnedObjectLegalCard(obj))
                OpenAgreementCard(obj);
            return;
        }
        // Keep unresolved object-header receipts on their original reconciliation route.
        EditObjectProperties(obj.Id);
    }
    private void EditObjectProperties(int? id)
    {
        if (ScopedShellNonce is { } nonce)
        {
            if (id is int objectId) _=OpenOwnedObjectHeaderAsync(objectId,nonce);
            else _ = RunOwnedObjectCreateAsync(nonce);
            return; // owned shell never falls back to the legacy object writer
        }
        try
        {
            EditSqlServerObjectProperties(id);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Не удалось сохранить объект", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------------------------------------------------------- документы объекта

    private void ObjectNewContract_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is not { } obj) return;
        if (ScopedShellNonce is { } nonce)
        {
            if (sender is Button { DataContext: NewContractCardItem { ContractActions: true, CanCreate: true } tileItem } button)
            {
                ShowContractActions(obj, nonce, button, tileItem);
                return;
            }
            if (CanOpenOwnedObjectLegalCard(obj)) OpenAgreementCard(obj);
            else if (CanOfferEmptyKp(obj, CurrentMode) && (ReferenceEquals(sender, ObjectNewKpButton) ||
                sender is Button { IsLoaded: true, DataContext: NewContractCardItem { CanCreate: true } tile } &&
                ReferenceEquals(tile, _objectCardItems.LastOrDefault())))
                _ = RunOwnedEmptyKpAsync(obj, nonce);
            return; // the scoped contract action never creates a legacy estimate
        }
        NewContractFlow(obj.Id);
    }

    /// <summary>
    /// Новое КП / договор / допсоглашение или копия документа — NewContractDialog Python.
    /// Пустое содержимое создаёт документ, «копия» повторяет выбранный документ со сметой.
    /// </summary>
    private void NewContractFlow(int objectId, string kind = "kp", long? baseId = null, long? copyFrom = null,
        string? expectedRevision = null) =>
        NewSqlServerContractFlow(objectId, kind, baseId, copyFrom, expectedRevision);

    /// <summary>
    /// Свойства документа — ContractDialog Python, с кнопки «Сделать договором» тип принудительно
    /// становится договором. Подписанные документы и этапы не меняются.
    /// </summary>
    private void EditContractProperties(DocRow doc, bool makeContract = false) =>
        EditSqlServerContractProperties(doc, makeContract);

    // Обёртки для редактора сметы (kp_editor «Действия» → документ целиком).
    internal void OpenContractProperties(DocRow doc, string revision) =>
        EditSqlServerContractProperties(doc, false, revision);

    internal void MakeCurrentDocumentContract(DocRow doc, string revision)
    {
        if (ScopedShellNonce is not null)
        {
            if (CanOfferOwnedKpApplication(doc)) _ = RunOwnedKpApplicationAsync(doc);
            else MessageBox.Show(this, "Завершите запись и откройте обычное неподписанное КП.",
                "Оформить как приложение", MessageBoxButton.OK, MessageBoxImage.Information);
            return; // S-01 never changes this document through the legacy writer.
        }
        EditSqlServerContractProperties(doc, true, revision);
    }

    internal void CopyCurrentDocument(DocRow doc, string revision)
    {
        if (ScopedShellNonce is { } nonce)
        {
            if (CanOfferOwnedKpCopy(doc)) _ = RunOwnedKpCopyAsync(doc, nonce);
            else StatusText.Text = OwnedKpCopyUnavailableReason(doc) ?? "Документ изменился. Откройте меню снова.";
            return; // S-01 never copies a document via the legacy writer.
        }
        NewContractFlow(doc.ObjectId, doc.Kind, copyFrom: doc.Id, expectedRevision: revision);
    }

    internal void CreateDopAgreement(DocRow doc, string revision)
    {
        if (ScopedShellNonce is { } nonce)
        {
            if (CanOfferOwnedEmptyDop(doc)) _ = RunOwnedEmptyDopAsync(doc, nonce);
            else MessageBox.Show(this, "Снова откройте обычное основное приложение и завершите текущую правку.",
                "Создать допсоглашение", MessageBoxButton.OK, MessageBoxImage.Information);
            return; // S-01 never creates an additional document through the legacy writer.
        }
        NewContractFlow(doc.ObjectId, "dop", baseId: doc.Id, expectedRevision: revision);
    }

    internal void DeleteCurrentDocument(DocRow doc, string revision) => DeleteSqlServerContractFlow(doc, revision);

    internal void CompareCurrentDocument(DocRow doc, string revision, Func<bool> actionOwnerCurrent) =>
        OpenCompare(doc, revision, actionOwnerCurrent);

    // ---------------------------------------------------------------- действия объекта

    /// <summary>Меню «Ещё» страницы объекта.</summary>
    private void ObjectMore_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not UIElement anchor || _selectedObject is not { } obj ||
            (CurrentMode == NavigationMode.Archive && !obj.Archived)) return;
        var connection = _sqlConnectionString;
        var mode = CurrentMode;
        var server = _serverConn;
        var nonce = ScopedShellNonce;
        var visit = _estimateOpenGeneration;
        var menu = new ContextMenu();

        bool CanImport(ObjectRow target) =>
            !_excelCreateBusy && visit == _estimateOpenGeneration && nonce == ScopedShellNonce &&
            ReferenceEquals(server, _serverConn) && CanOfferObjectExcelImport(target, mode);

        void Run(Action<ObjectRow> action, bool writes = true)
        {
            var fresh = _objects.FirstOrDefault(o => o.Id == obj.Id);
            if (_objectCardTransitionPending || !ReferenceEquals(PageHost.Content, ObjectPage) || _selectedObject?.Id != obj.Id ||
                connection != _sqlConnectionString || mode != CurrentMode ||
                fresh is null || fresh.Archived != obj.Archived || fresh.ArchivedOn != obj.ArchivedOn ||
                !Equals(fresh, obj) ||
                (writes && !SqlWritesEnabled))
            {
                StatusText.Text = "Объект или режим изменились. Откройте меню заново.";
                return;
            }
            action(fresh);
        }

        var import = ContextMenuIcons.Create("Загрузить КП / смету из Excel…", "Upload", CanImport(obj));
        import.Click += (_, _) => Run(current =>
        {
            if (CanImport(current)) _ = ImportExcelForObjectAsync(current.Id);
        }, writes: false);
        menu.Items.Add(import);
        if (WorkspaceModules.PassportsAvailable && mode != NavigationMode.Contracts)
        {
            var passports = ContextMenuIcons.Create("Паспорта вентиляционных систем…", "File", SqlWritesEnabled);
            passports.Click += (_, _) => Run(current => OpenObjectTool(current, "Паспорта вентиляции",
                (conn, target) => new PassportsWindow(conn, target.Id, target.Name, target.Address)));
            menu.Items.Add(passports);
        }
        AppendEmptyFolderMove(menu, obj, action => Run(action,writes:ScopedShellNonce is null));
        menu.Items.Add(new Separator());
        var finish = ContextMenuIcons.Create(obj.Archived ? "Вернуть в работу" : "Архивировать папку…", "Check",
            SqlWritesEnabled || CanOfferOwnedObjectArchive(obj));
        finish.Click += (_, _) => Run(FinishSqlServerObject, writes: ScopedShellNonce is null);
        menu.Items.Add(finish);
        // Python object_view.act_year is visible only for archived objects.
        if (obj.Archived)
        {
            var year = ContextMenuIcons.Create("Изменить год в архиве…", "History", SqlWritesEnabled || CanOfferOwnedObjectArchive(obj));
            year.Click += (_, _) => Run(ChangeSqlServerObjectArchiveYear, writes: ScopedShellNonce is null);
            menu.Items.Add(year);
        }
        menu.Items.Add(new Separator());
        if (nonce is not null) AddEmptyObjectTrashMenu(menu,obj,()=>
            mode==CurrentMode && connection==_sqlConnectionString && visit==_estimateOpenGeneration &&
            ReferenceEquals(PageHost.Content,ObjectPage) && _selectedObject?.Id==obj.Id);
        else
        {
            var delete = ContextMenuIcons.Create("Удалить папку со всеми документами…", "Trash",
                SqlWritesEnabled && !obj.Archived && !_workspaceDeletionBusy && !_workspaceDeletionUncertain, danger: true);
            delete.Click += (_, _) => Run(DeleteSqlServerObjectFlow);
            menu.Items.Add(delete);
        }
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // Confirm the exact object before displaying a mutation dialog; keep this
    // revision until the writer commits, rather than accepting a new revision
    // after a colleague has changed the record while the dialog is open.
    private (string Connection, string Revision, NavigationMode Mode)? CaptureObjectMutation(ObjectRow obj)
    {
        if (!SqlWritesEnabled || _serverConn is null || _sqlConnectionString is not { } connection)
            return null;
        try
        {
            var revision = SqlServerDatabase.Revision(_serverConn);
            var fresh = Workspace.Objects(_serverConn).FirstOrDefault(row => row.Id == obj.Id);
            if (string.IsNullOrWhiteSpace(revision) || !Equals(fresh, obj) ||
                revision != SqlServerDatabase.Revision(_serverConn))
                throw new InvalidOperationException("Объект изменился. Обновите список перед операцией.");
            return (connection, revision, CurrentMode);
        }
        catch (Exception ex)
        {
            LogError(ex);
            StatusText.Text = "Операция отменена: " + ex.Message;
            return null;
        }
    }

    private bool ObjectMutationCurrent(ObjectRow obj,
        (string Connection, string Revision, NavigationMode Mode) target)
    {
        if (SqlWritesEnabled && target.Connection == _sqlConnectionString &&
            target.Mode == CurrentMode && _objects.Any(row => Equals(row, obj))) return true;
        StatusText.Text = "Объект или режим изменились. Повторите операцию.";
        return false;
    }

    /// <summary>Завершить объект (в архив) или вернуть в работу — finish_object эталона.</summary>
    private void FinishSqlServerObject(ObjectRow obj)
    {
        if (ScopedShellNonce is not null) { _ = RunOwnedObjectArchiveAsync(obj, changeYear: false); return; }
        if (!SqlWritesEnabled)
        {
            StatusText.Text = "Изменения разрешены только в GmcSmetaPilot_*.";
            return;
        }
        if (CaptureObjectMutation(obj) is not { } target) return;
        if (!obj.Archived)
        {
            var documents = _docs.Where(d => d.ObjectId == obj.Id).ToArray();
            var preview = string.Join("\n", documents.Take(12).Select(d => "• " + d.NavigationName));
            if (documents.Length > 12) preview += $"\n… ещё {documents.Length - 12}";
            var question = $"Архивировать ВСЮ папку «{obj.Name}»?\n\n" +
                $"Будут скрыты из работы все документы ({documents.Length}), включая КП, договоры, ДС и этапы.\n" +
                preview + $"\n\nВ архиве {DateTime.Today.Year} года. Ничего не удаляется. " +
                "Это не архивирование отдельной сметы.";
            if (MessageBox.Show(this, question, "Архивирование папки", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        }
        if (!ObjectMutationCurrent(obj, target)) return;
        try
        {
            SqlServerWorkspace.SetObjectArchived(
                target.Connection, obj.Id, !obj.Archived, target.Revision);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Не удалось изменить объект", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ReloadAndSelect(obj.Id);
        StatusText.Text = obj.Archived ? "Объект возвращён в работу" : "Объект в архиве — вкладка «Архив» над списком";
    }

    /// <summary>Изменить год в архиве — change_archive_year эталона.</summary>
    private void ChangeSqlServerObjectArchiveYear(ObjectRow obj)
    {
        if (!obj.Archived) return;
        if (ScopedShellNonce is not null) { _ = RunOwnedObjectArchiveAsync(obj, changeYear: true); return; }
        if (!SqlWritesEnabled)
        {
            StatusText.Text = "Изменения разрешены только в GmcSmetaPilot_*.";
            return;
        }
        if (CaptureObjectMutation(obj) is not { } target) return;
        var current = obj.ArchivedOn.Length >= 4 && int.TryParse(obj.ArchivedOn[..4], out var year)
            ? year : DateTime.Today.Year;
        var dialog = new ArchiveYearDialog(obj.Name, current, DateTime.Today.Year) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Year == current ||
            !ObjectMutationCurrent(obj, target)) return;
        try
        {
            SqlServerWorkspace.ChangeArchiveYear(
                target.Connection, obj.Id, dialog.Year, target.Revision);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Не удалось изменить год", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ReloadAndSelect(obj.Id);
        StatusText.Text = $"Объект перенесён в архив {dialog.Year} года";
    }

    // ---------------------------------------------------------------- переименование на месте

    /// <summary>Переименовать объект через новую запись и обновить списки — Python rename_object.</summary>
    private void SaveObjectRename(int objectId, string name, string expectedRevision)
    {
        try
        {
            SaveSqlServerObjectRename(objectId, name, expectedRevision);
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Не удалось переименовать объект", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ReloadAndSelect(objectId);
        StatusText.Text = $"Объект переименован: «{name.Trim()}»";
    }

    /// <summary>Двойной щелчок по заголовку объекта — как eventFilter в Python ObjectPage.</summary>
    private void ObjectTitle_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && _selectedObject is not null)
        {
            BeginPageRename();
            e.Handled = true;
        }
    }

    private void ObjectRename_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedObject is not null) BeginPageRename();
    }

    private (ObjectRow Object, string Connection, string Revision, NavigationMode Mode)? _pageRenameTarget;

    private void BeginPageRename()
    {
        if (_selectedObject is not { } obj || obj.Archived || CurrentMode == NavigationMode.Archive) return;
        if (ScopedShellNonce is { } nonce)
        {
            _ = RenameOwnedObjectAsync(obj,nonce,page:true);
            return;
        }
        if (CaptureObjectMutation(obj) is not { } target) return;
        _pageRenameTarget = (obj, target.Connection, target.Revision, target.Mode);
        ShowPageRenameEditor(obj.Name);
    }

    private void ShowPageRenameEditor(string name)
    {
        ObjectRenameBox.Text = name;
        ObjectTitle.Visibility = ObjectRenameButton.Visibility = Visibility.Collapsed;
        ObjectRenameBox.Visibility = Visibility.Visible;
        ObjectRenameBox.Focus();
        ObjectRenameBox.SelectAll();
    }

    private void EndPageRename()
    {
        _pageRenameTarget = null;
        _ownedPageRenameDraft = null;
        if (ObjectRenameBox.Visibility != Visibility.Visible) return;
        ObjectRenameBox.Visibility = Visibility.Collapsed;
        ObjectTitle.Visibility = ObjectRenameButton.Visibility = Visibility.Visible;
    }

    private void ObjectRenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Escape) return;
        e.Handled = true;
        if (e.Key == Key.Escape)
        {
            EndPageRename();        // Escape — отмена, как в Python
            return;
        }
        SavePageRename();
    }

    private void ObjectRenameBox_LostFocus(object sender, RoutedEventArgs e) => SavePageRename();

    /// <summary>returnPressed/editingFinished: пустое или совпадающее имя ничего не пишет.</summary>
    private void SavePageRename()
    {
        if (ObjectRenameBox.Visibility != Visibility.Visible) return;
        var target = _pageRenameTarget;
        var owned = _ownedPageRenameDraft;
        var name = ObjectRenameBox.Text.Trim();
        EndPageRename();
        if (owned is not null)
        {
            _ = SaveOwnedPageRenameAsync(owned,name);
            return;
        }
        if (target is not { } captured || _selectedObject?.Id != captured.Object.Id ||
            !ObjectMutationCurrent(captured.Object, (captured.Connection, captured.Revision, captured.Mode))) return;
        if (name.Length > 0 && name != captured.Object.Name)
            SaveObjectRename(captured.Object.Id, name, captured.Revision);
    }

    private void DocumentCard_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: int id } button ||
            ContextMenuTarget.IsKeyboardInvocation(e) && !button.IsKeyboardFocused ||
            _docs.FirstOrDefault(doc => doc.Id == id) is not { } target ||
            !CardDocumentCurrent(target)) return;
        var menu = new ContextMenu();
        var mode = CurrentMode;
        bool Current() => button.IsLoaded && button.IsVisible && button.IsEnabled &&
            Equals(button.Tag, id) && mode == CurrentMode && CardDocumentCurrent(target);
        AddDocumentFileMenu(menu, target, Current, cardOwner: true);
        if (CanOfferOwnedEmptyDopTrash(target) && _sqlConnectionString is { } connection &&
            CaptureDocumentFileRoute(connection) is { Nonce: not null } dopRoute)
        {
            menu.Items.Add(new Separator());
            var delete = ContextMenuIcons.Create("Удалить допсоглашение…", "Trash", false, danger: true);
            delete.ToolTip = ScopedDocumentDeleteUnavailable;
            ToolTipService.SetShowOnDisabled(delete, true);
            BindOwnedEmptyDopTrash(menu, delete, target, () => Current() && DocumentFileRouteCurrent(dopRoute));
            menu.Items.Add(delete);
        }
        else if (ScopedShellNonce is not null && target.Kind=="kp")
        {
            menu.Items.Add(new Separator());
            AddKpTrashToMenu(menu, target, target.Positions > 0, Current);
        }
        ContextMenuTarget.OpenRowMenu(button, e, menu);
    }

    private void BindOwnedEmptyDopTrash(ContextMenu menu, MenuItem delete, DocRow doc, Func<bool> targetCurrent)
    {
        menu.Opened += async (_, _) => await EnableProbedEmptyDopTrashAsync(delete, doc,
            () => menu.IsOpen && targetCurrent());
        delete.Click += (_, _) =>
        {
            if (!delete.IsEnabled) return;
            if (targetCurrent()) _ = RunOwnedEmptyDopTrashAsync(doc, delete);
            else StatusText.Text = "Документ изменился. Обновите список и откройте меню снова.";
        };
    }

    private sealed record DocumentFileRoute(string Connection, EstimateView? ScopedOwner, string? Nonce,
        long NavigationGeneration, SqlWriteFeedCursor? Cursor);

    private DocumentFileRoute? CaptureDocumentFileRoute(string connection)
    {
        if (_startupClosed || connection != _sqlConnectionString) return null;
        // An explicitly admitted shell retains its protocol after leaving an
        // estimate. Object cards and the tree must not reopen legacy windows.
        var nonce = ScopedShellNonce;
        var cursor = nonce is null ? null : ScopedShellCursor;
        if (nonce is not null && cursor is null) return null;
        if (nonce is not null && PageHost.Content is EstimateView owner)
            return owner.CanOpenOwnedFiles(connection, nonce)
                ? new(connection, owner, nonce, _estimateOpenGeneration, cursor) : null;
        return new(connection, null, nonce, _estimateOpenGeneration, cursor);
    }

    private bool DocumentFileRouteCurrent(DocumentFileRoute route) =>
        !_startupClosed && route.Connection == _sqlConnectionString &&
        route.NavigationGeneration == _estimateOpenGeneration && route.Nonce == ScopedShellNonce &&
        (route.Nonce is null || ScopedShellCursor?.IsCompletedContinuationOf(route.Cursor) == true) &&
        (route.ScopedOwner is { } owner
            ? ReferenceEquals(PageHost.Content, owner) && owner.CanOpenOwnedFiles(route.Connection, route.Nonce!)
            : route.Nonce is null || PageHost.Content is not EstimateView);

    private bool LegacyAttachmentCurrent(DocumentFileRoute route, DocRow doc) =>
        route.Nonce is null && SqlWritesEnabled && DocumentFileRouteCurrent(route) &&
        _docs.Any(current => Equals(current, doc));

    // Keep this modal read-owner check independent of both write admission and
    // the initiating menu/button's visual state (WPF disables its owner).
    private bool AttachmentReadOwnerCurrent(DocumentFileRoute route, DocRow doc, NavigationMode mode, bool cardOwner = false) =>
        DocumentFileRouteCurrent(route) && mode == CurrentMode &&
        (cardOwner ? CardDocumentCurrent(doc) : _docs.Any(current => current.Id == doc.Id && Equals(current, doc)));

    private void AddDocumentFileMenu(ContextMenu menu, DocRow doc, Func<bool>? menuTarget = null, bool cardOwner = false)
    {
        var connection = _sqlConnectionString;
        var route = connection is null ? null : CaptureDocumentFileRoute(connection);
        var archiveReadOnly = doc.IsKpArchived;
        // Only the scoped owner projection proves archived КП attachments.
        // Do not reopen an archived document through the legacy file writer.
        if (archiveReadOnly && (doc.Kind != "kp" || route is not { Nonce: not null, Cursor.IsPartial: false })) return;
        var mode = CurrentMode;
        bool ReadTarget() => route is not null && AttachmentReadOwnerCurrent(route, doc, mode, cardOwner);
        bool ValidTarget() => ReadTarget() && menuTarget?.Invoke() != false;
        if (doc.Kind is "main" or "dop")
        {
            var signed = ContextMenuIcons.Create("Подписанный PDF", "Check");
            signed.IsEnabled = route is not null;
            signed.Click += async (_, _) =>
            {
                if (route is not null && ValidTarget())
                    await AttachmentWindow.OpenSignedAsync(this, route.Connection, doc.Id, doc.Title, ValidTarget,
                        route.Nonce, route.Cursor, expectedObjectId: doc.ObjectId, scopedReadFloor: () => ScopedShellCursor,
                        modalReadAdmission: ReadTarget);
            };
            menu.Items.Add(signed);
            var select = new MenuItem { Header = "Добавить / выбрать PDF документа…", IsEnabled = route is not null };
            select.Click += (_, _) =>
            {
                if (route is not null && ValidTarget())
                    new AttachmentWindow(route.Connection, doc.Id, doc.Title, signedOnly: true, ownedSchema32Nonce: route.Nonce,
                        expectedObjectId: doc.ObjectId, displayed: route.Cursor,
                        legacyAdmission: () => LegacyAttachmentCurrent(route, doc), readAdmission: ReadTarget,
                        scopedReadFloor: () => ScopedShellCursor)
                        { Owner = this }.ShowDialog();
            };
            menu.Items.Add(select);
        }
        var attachments = ContextMenuIcons.Create("Файлы документа…", "Clip");
        attachments.IsEnabled = route is not null;
        attachments.Click += (_, _) =>
        {
            if (route is not null && ValidTarget())
            {
                var floor = route.Cursor;
                if (archiveReadOnly)
                {
                    var current = ScopedShellCursor;
                    if (current?.IsCompletedContinuationOf(route.Cursor) != true) return;
                    floor = current;
                }
                // Restoring the КП elsewhere does not turn this archive viewer
                // into a writer. Reopen from the active document to edit files.
                new AttachmentWindow(route.Connection, doc.Id, doc.Title, signedOnly: false, ownedSchema32Nonce: route.Nonce,
                        expectedObjectId: doc.ObjectId, displayed: floor,
                        legacyAdmission: () => LegacyAttachmentCurrent(route, doc), pinnedReadOnly: archiveReadOnly, readAdmission: ReadTarget,
                        scopedReadFloor: () => ScopedShellCursor)
                     { Owner = this }.ShowDialog();
            }
        };
        menu.Items.Add(attachments);
        if (doc.Kind is "main" or "dop")
        {
            var writableFiles = route is not null && route?.Nonce is null && SqlWritesEnabled && !doc.IsStage && !doc.StageRest &&
                _objects.Any(o => o.Id == doc.ObjectId && !o.Archived);
            var canReadLetters = route is { Nonce: not null, Cursor.IsPartial: false } && IsScopedLetterDocument(doc);
            var letters = new MenuItem { Header = "Письма документа…", IsEnabled = writableFiles || canReadLetters };
            letters.Click += (_, _) => { if (ValidTarget()) OpenContractDocuments(doc, false); };
            menu.Items.Add(letters);
            // Use the already applied local UI mode for menu presentation; a
            // redirected profile can make a settings-file read block the dispatcher.
            // OpenContractDocuments still rechecks the persisted mode at execution.
            if (WorkspaceModules.PtoAvailable && PtoModeVisibility == Visibility.Visible)
            {
                var pto = new MenuItem { Header = "АОСР документа…", IsEnabled = writableFiles };
                pto.Click += (_, _) => { if (ValidTarget()) OpenContractDocuments(doc, true); };
                menu.Items.Add(pto);
            }
        }
    }

    private void OpenContractDocuments(DocRow target, bool pto)
    {
        if (!pto && ScopedShellNonce is not null)
        {
            OpenScopedDocumentLetterHeaders(target);
            return;
        }
        // The independent letter/PTO writers are not admitted by S-01.
        if (PageHost.Content is EstimateView { ScopedNonce: not null } ||
            !SqlWritesEnabled || _sqlConnectionString is not { } connection ||
            (pto && (!WorkspaceModules.PtoAvailable || !PtoUserSettings.Enabled))) return;
        var doc = _docs.FirstOrDefault(d => d.Id == target.Id && d.ObjectId == target.ObjectId &&
            d.Kind == target.Kind && (d.Kind is "main" or "dop"));
        if (doc is null || !CanOpenContractWorkspace(doc) ||
            _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } obj) return;
        RunNavigationAction(pto ? "АОСР документа" : "Письма документа", () =>
        {
            Window dialog = pto ? new PtoWindow(connection, obj.Id, doc.Id) :
                new LettersWindow(connection, obj, contractContext: doc);
            dialog.Owner = this;
            dialog.ShowDialog();
        });
    }

    private void CardLetters_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (CardFileTarget(sender) is { } doc) OpenContractDocuments(doc, false);
    }

    private void CardPto_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (CardFileTarget(sender) is { } doc) OpenContractDocuments(doc, true);
    }

    private bool CardDocumentCurrent(DocRow doc) =>
        !_objectCardTransitionPending && ReferenceEquals(PageHost.Content, ObjectPage) &&
        _selectedObject?.Id == doc.ObjectId &&
        _objects.Any(row => Equals(row, _selectedObject)) &&
        _docs.Any(current => Equals(current, doc));

    private DocRow? CardFileTarget(object sender) =>
        sender is Button { Tag: int id, IsLoaded: true } ?
            _docs.FirstOrDefault(doc => doc.Id == id && (doc.Kind is "main" or "dop") &&
                CardDocumentCurrent(doc)) : null;

    private async void CardSignedPdf_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (CardFileTarget(sender) is { } doc && _sqlConnectionString is { } connection &&
            CaptureDocumentFileRoute(connection) is { } route)
        {
            var mode = CurrentMode;
            await AttachmentWindow.OpenSignedAsync(this, route.Connection, doc.Id, doc.Title, () =>
                AttachmentReadOwnerCurrent(route, doc, mode, cardOwner: true),
                route.Nonce, route.Cursor, expectedObjectId: doc.ObjectId, scopedReadFloor: () => ScopedShellCursor);
        }
    }

    private void CardSignedPdfMenu_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button button || CardFileTarget(sender) is not { } doc ||
            _sqlConnectionString is not { } connection || CaptureDocumentFileRoute(connection) is not { } route) return;
        var menu = new ContextMenu { PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var mode = CurrentMode;
        bool ReadTarget() => AttachmentReadOwnerCurrent(route, doc, mode, cardOwner: true);
        // Python object_view.py: signed PDF split-button menu has no icon.
        var select = new MenuItem { Header = "Добавить / выбрать подписанный PDF…" };
        select.Click += (_, _) =>
        {
            if (button.IsLoaded && ReadTarget())
                new AttachmentWindow(route.Connection, doc.Id, doc.Title, signedOnly: true, ownedSchema32Nonce: route.Nonce,
                        expectedObjectId: doc.ObjectId, displayed: route.Cursor,
                        legacyAdmission: () => LegacyAttachmentCurrent(route, doc), readAdmission: ReadTarget,
                        scopedReadFloor: () => ScopedShellCursor)
                    { Owner = this }.ShowDialog();
        };
        menu.Items.Add(select);
        menu.IsOpen = true;
    }

    private void CardFiles_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (CardFileTarget(sender) is { } doc && _sqlConnectionString is { } connection &&
            CaptureDocumentFileRoute(connection) is { } route && DocumentFileRouteCurrent(route))
        {
            var mode = CurrentMode;
            bool ReadTarget() => AttachmentReadOwnerCurrent(route, doc, mode, cardOwner: true);
            new AttachmentWindow(route.Connection, doc.Id, doc.Title, signedOnly: false, ownedSchema32Nonce: route.Nonce,
                        expectedObjectId: doc.ObjectId, displayed: route.Cursor,
                        legacyAdmission: () => LegacyAttachmentCurrent(route, doc), readAdmission: ReadTarget,
                        scopedReadFloor: () => ScopedShellCursor)
                { Owner = this }.ShowDialog();
        }
    }

    private void DocumentCard_Click(object sender, RoutedEventArgs e)
    {
        if (!e.Handled && ReferenceEquals(e.OriginalSource, sender) && sender is Button { Tag: int id }) OpenEstimate(id);
    }

    private void ObjectCards_SizeChanged(object sender, SizeChangedEventArgs e) => ResizeCards();
    private void ObjectCards_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportWidthChange != 0) ResizeCards();
    }

    private void ResizeCards()
    {
        if (ObjectCardsScroll is null) return;
        var cardWidth = ObjectCardLayout.Measure(ObjectCardsScroll.ViewportWidth, ObjectCardsScroll.ActualWidth).CardWidth;
        if (CardWidth != cardWidth) CardWidth = cardWidth;
        LayoutObjectTotals();
        UpdateObjectTotalsVisibility();
    }

    private void LayoutObjectTotals()
    {
        if (ObjectTotals.DataContext is not ObjectDocuments documents) return;
        var state = (Wide: PageHost.ActualWidth >= 1100, Progress: documents.ShowProgress);
        if (_objectTileLayout == state) return;
        _objectTileLayout = state;
        var gap = (double)FindResource("LayoutObjectTileGap");
        ObjectTotalsLayout.Apply(ObjectTotals, ObjectTotalCard, ObjectProgressCard,
            ObjectMaterialsCard, ObjectSmrCard, ObjectEarnedCard, state.Wide, state.Progress, gap);
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    private EstimateSummaryPanel? _summarySidebarOwner;
    private bool _summarySidebarRestore;

    // Match the Python summary: widen the document for its duration and
    // restore the user's previous choice when leaving the actual visible page.
    internal void SetSummarySidebarActive(EstimateSummaryPanel panel, bool active)
    {
        if (active)
        {
            if (ReferenceEquals(_summarySidebarOwner, panel)) return;
            if (_summarySidebarOwner is null)
            {
                _summarySidebarRestore = Sidebar.Visibility == Visibility.Visible;
                SetSidebarVisible(false);
            }
            _summarySidebarOwner = panel;
        }
        else if (ReferenceEquals(_summarySidebarOwner, panel))
        {
            _summarySidebarOwner = null;
            SetSidebarVisible(_summarySidebarRestore);
        }
    }

    private void ToggleSidebar()
    {
        var visible = Sidebar.Visibility != Visibility.Visible;
        if (_summarySidebarOwner is not null) _summarySidebarRestore = visible;
        SetSidebarVisible(visible);
    }

    private void SetSidebarVisible(bool visible)
    {
        if ((Sidebar.Visibility == Visibility.Visible) == visible) return;
        var hide = !visible;
        var restoreFocus = hide
            ? Sidebar.IsKeyboardFocusWithin || SidebarSplitter.IsKeyboardFocusWithin
            : ShowSidebarButton.IsKeyboardFocusWithin;
        if (hide && SidebarColumn.ActualWidth >= 270) _sidebarWidth = SidebarColumn.ActualWidth;
        SidebarColumn.MinWidth = hide ? 0 : 270;
        SidebarColumn.Width = new GridLength(hide ? 0 : Math.Max(270, _sidebarWidth));
        SplitterColumn.Width = new GridLength(hide ? 0 : (double)FindResource("LayoutSidebarSplitterWidth"));
        Sidebar.Visibility = SidebarSplitter.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        ShowSidebarButton.Visibility = hide ? Visibility.Visible : Visibility.Collapsed;
        // Transfer focus only if the hidden panel owned it. Do not steal focus from an editor.
        if (restoreFocus)
        {
            if (hide) ShowSidebarButton.Focus();
            else ObjectSearch.Focus();
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (RefuseReverseCopyOnlyKeyboard(e) || !_ready) return;
        if (CanUsePrimaryCreate && e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            NewObject_Click(this, new RoutedEventArgs());
            return;
        }
        if (e.Key == Key.I && Keyboard.Modifiers == ModifierKeys.Control && CanOpenExcelImport)
        {
            e.Handled = true;
            ImportExcelFromObject_Click(this, e);
            return;
        }
        if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ToggleSidebar();
            e.Handled = true; return;
        }
        if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None &&
            FocusedNavigationNode() is { Tag: ObjectRow target } node)
        {
            e.Handled = true;
            if (!e.IsRepeat && _objectNodes.TryGetValue(target.Id, out var currentNode) &&
                ReferenceEquals(currentNode, node))
                RenameObject(target);
        }
    }

    /// <summary>Объект, над которым выполняются команды: выделенный в дереве или открытая страница объекта.</summary>
    private ObjectRow? CommandObject()
    {
        if (NavigationTree.SelectedItem is TreeViewItem { Tag: ObjectRow o }) return o;
        if (NavigationTree.SelectedItem is TreeViewItem { Tag: DocRow d })
            return _objects.FirstOrDefault(x => x.Id == d.ObjectId);
        return _selectedObject;
    }

    // A selected tree node can remain selected while a different editor owns focus.
    private TreeViewItem? FocusedNavigationNode() => ContextMenuTarget.KeyboardTreeNode(NavigationTree);

    private void RenameObject(ObjectRow? target)
    {
        if (ScopedShellNonce is { } nonce)
        {
            if(target is not null) _ = RenameOwnedObjectAsync(target,nonce,page:false);
            return;
        }
        if (!SqlWritesEnabled || target is null ||
            _objects.FirstOrDefault(obj => obj.Id == target.Id && !obj.Archived) is not { } obj) return;
        if (CaptureObjectMutation(obj) is not { } captured) return;
        var dialog = new PromptDialog("Переименовать объект", "Название объекта", obj.Name) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Value.Trim().Length > 0 &&
            dialog.Value.Trim() != obj.Name && ObjectMutationCurrent(obj, captured))
            SaveObjectRename(obj.Id, dialog.Value.Trim(), captured.Revision);
    }

    // ---------------------------------------------------------------- контекстное меню дерева

    /// <summary>Меню дерева — как _tree_menu в Python, пока только команды, перенесённые на SQL Server.</summary>
    private void NavigationTree_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // A readable SQL connection may export/view documents, but mutations
        // and legacy editing windows are still Pilot-only.
        if (_serverConn is null || _sqlConnectionString is null || _startupClosed)
        {
            NavigationTree.ContextMenu = null;
            e.Handled = true;
            return;
        }
        // ПКМ по пустой области не должен использовать ранее выбранный объект.
        // Клавиатурный вызов требует фактического фокуса на выбранном узле.
        var keyboard = ContextMenuTarget.IsKeyboardInvocation(e);
        TreeViewItem? target = keyboard ? FocusedNavigationNode() : NavigationNodeUnderMouse();
        if (keyboard && target is null)
        {
            NavigationTree.ContextMenu = null;
            e.Handled = true;
            return;
        }
        var menu = BuildNavigationContextMenu(target);
        ContextMenuTarget.OpenRowMenu(keyboard ? target! : NavigationTree, e, menu);
    }

    internal ContextMenu BuildNavigationContextMenu(TreeViewItem? target)
    {
        if(ReverseCopyOnlyActive)return BuildReverseCopyOnlyMenu(target);
        var menu = new ContextMenu();
        var menuMode = CurrentMode;
        var menuConnection = _sqlConnectionString;
        var menuNonce = ScopedShellNonce;
        bool MenuCurrent() => !_startupClosed && _serverConn is not null &&
            CurrentMode == menuMode && menuConnection == _sqlConnectionString && menuNonce==ScopedShellNonce;
        bool CanWriteMenu() => MenuCurrent() && SqlWritesEnabled;
        // A folder/document menu is scoped to the clicked node. Creating an
        // unrelated object belongs to the blank area/year menu or main toolbar.
        if (target?.Tag is not (ObjectRow or DocRow))
        {
            bool CanCreate() => CanWriteMenu() || MenuCurrent() && CanOfferOwnedObjectCreate;
            var create = ContextMenuIcons.Create("Новая папка объекта…", "FolderPlus", CanCreate());
            create.Click += (_, _) => { if (CanCreate()) EditObjectProperties(null); };
            menu.Items.Add(create);
        }
        // Global history and trash already live in the main menu (Python).
        // Keep only target-specific commands here.

        if (target is { Tag: ObjectRow selected })
        {
            // Bind each command to the node under the cursor, never CommandObject()
            // or the previously opened object card.
            void AddObjectCommand(string title, Action<ObjectRow> action, string glyph, bool enabled = true, string shortcut = "", bool danger = false,
                bool ownedHeader = false, bool ownedArchive = false, bool ownedEmptyKp = false)
            {
                bool CanUseCommand()=>CanWriteMenu() || ownedHeader && MenuCurrent() && ScopedShellNonce is not null &&
                    menuMode!=NavigationMode.Archive || ownedArchive && MenuCurrent() && CanOfferOwnedObjectArchive(selected) ||
                    ownedEmptyKp && MenuCurrent() && CanOfferEmptyKp(selected, menuMode);
                var item = ContextMenuIcons.Create(title, glyph, enabled && CanUseCommand(), shortcut, danger);
                item.Click += (_, _) =>
                {
                    if (!CanUseCommand() || !enabled ||
                        !_objectNodes.TryGetValue(selected.Id, out var currentNode) ||
                        !ReferenceEquals(currentNode, target) ||
                        _objects.FirstOrDefault(obj => obj.Id == selected.Id) is not { } fresh ||
                        !Equals(fresh, selected))
                    {
                        StatusText.Text = "Объект изменился. Обновите список и повторите команду.";
                        return;
                    }
                    action(fresh);
                };
                menu.Items.Add(item);
            }
            if (CurrentMode == NavigationMode.Archive && !selected.Archived)
            {
                return menu; // This branch contains only archived KP, not the whole active folder.
            }
            if (menuNonce is not null && menuMode == NavigationMode.Contracts)
            {
                // In Contracts, "Добавить документ…" could only invoke a KP-only route.
                // Keep the same admitted legal card as the object page button.
                bool CanOpenLegalCard(ObjectRow obj) => ScopedShellCursor is { IsPartial: false } &&
                    !_objectHeaderBusy && _objectHeaderPending is null && _ownedPageRenameDraft is null &&
                    CanOpenOwnedObjectLegalCard(obj);
                AddObjectCommand("Юридический договор…", obj =>
                {
                    if (CanOpenLegalCard(obj)) OpenAgreementCard(obj);
                }, "File", CanOpenLegalCard(selected), ownedHeader: true);
            }
            else
                AddObjectCommand(menuMode == NavigationMode.Kp ? "Новое КП…" : "Добавить документ…", obj =>
                {
                    if (menuNonce is { } nonce)
                        _ = RunOwnedEmptyKpAsync(obj, nonce, fromTree: true);
                    else NewContractFlow(obj.Id);
                }, "FilePlus", !selected.Archived, ownedEmptyKp: true);
            AddObjectCommand("Импорт КП в эту папку…", obj => _ = ImportExcelForObjectAsync(obj.Id), "Upload", !selected.Archived, ownedHeader:true);
            menu.Items.Add(new Separator());
            AddObjectCommand("Переименовать", RenameObject, "Edit", !selected.Archived, "F2", ownedHeader:true);
            if (menuNonce is { } objectNonce && menuMode == NavigationMode.Contracts)
            {
                bool CanOpenFolderTag(ObjectRow obj) => ScopedShellCursor is { IsPartial: false } &&
                    !_objectHeaderBusy && _objectHeaderPending is null && _ownedPageRenameDraft is null &&
                    CanOpenOwnedObjectLegalCard(obj);
                AddObjectCommand("Изменить папку и тег…", obj =>
                {
                    if (CanOpenFolderTag(obj))
                        _ = OpenOwnedObjectHeaderAsync(obj.Id, objectNonce, folderAndTagOnly: true, requireUnambiguousLegalCard: true);
                }, "Edit", CanOpenFolderTag(selected), ownedHeader: true);
            }
            else
                AddObjectCommand("Свойства объекта…", obj => EditObjectProperties(obj.Id), "Edit", !selected.Archived,
                    ownedHeader:menuMode==NavigationMode.Kp);
            if (menuNonce is { } historyNonce)
            {
                if (GetOwnedObjectHeaderHistory(selected,historyNonce,undo:true) is { } undoHeader)
                    AddObjectCommand("Отменить изменение объекта", obj =>
                        _=RunOwnedObjectHeaderHistoryAsync(obj,historyNonce,undoHeader,undo:true), "Undo", ownedHeader:true);
                if (GetOwnedObjectHeaderHistory(selected,historyNonce,undo:false) is { } redoHeader)
                    AddObjectCommand("Вернуть изменение объекта", obj =>
                        _=RunOwnedObjectHeaderHistoryAsync(obj,historyNonce,redoHeader,undo:false), "Redo", ownedHeader:true);
            }
            if (menuMode == NavigationMode.Contracts)
            {
                if (menuNonce is not null)
                {
                    bool HistoryTargetCurrent() => MenuCurrent() &&
                        _objectNodes.TryGetValue(selected.Id, out var node) && ReferenceEquals(node,target);
                    var historyAvailable = !selected.Archived && ScopedShellCursor is { IsPartial: false };
                    AddObjectCommand("Выданные списки допуска…", obj => OpenAccessListHistory(obj, HistoryTargetCurrent),
                        "Users", historyAvailable, ownedHeader:true);
                    AddObjectCommand("Выданные приказы…", obj => OpenAccessListHistory(obj, HistoryTargetCurrent, showOrders: true),
                        "File", historyAvailable, ownedHeader:true);
                    AddObjectCommand("Приказы об ответственных…", obj => OpenScopedOrders(obj, HistoryTargetCurrent),
                        "FilePlus", historyAvailable && !selected.Archived, ownedHeader:true);
                }
                else
                {
                    AddObjectCommand("Список людей на допуск…", obj =>
                        OpenObjectTool(obj, "Допуск", (connection, current) => new PeopleWindow(connection, current.Id)), "Users");
                    AddObjectCommand("Приказы об ответственных…", obj =>
                        OpenObjectTool(obj, "Приказы", (connection, current) =>
                            new OrdersWindow(connection, current.Id)), "File");
                }
            }
            menu.Items.Add(new Separator());
            AppendEmptyFolderMove(menu, selected, action =>
            {
                if ((CanWriteMenu() || menuNonce is not null && MenuCurrent() && menuMode!=NavigationMode.Archive) &&
                    _objectNodes.TryGetValue(selected.Id, out var currentNode) &&
                    ReferenceEquals(currentNode, target) &&
                    _objects.FirstOrDefault(obj => obj.Id == selected.Id) is { } fresh && Equals(fresh, selected))
                    action(fresh);
                else StatusText.Text = "Объект изменился. Откройте меню заново.";
            });
            AddObjectCommand(selected.Archived ? "Вернуть в работу" : "Архивировать папку…",
                FinishSqlServerObject, "Check", ownedArchive: true);
            if (selected.Archived)
                AddObjectCommand("Изменить год в архиве…", ChangeSqlServerObjectArchiveYear, "History", ownedArchive: true);
            menu.Items.Add(new Separator());
            if(menuNonce is not null) AddEmptyObjectTrashMenu(menu,selected,()=>MenuCurrent() &&
                _objectNodes.TryGetValue(selected.Id,out var node) && ReferenceEquals(node,target));
            else
                AddObjectCommand("Удалить папку со всеми документами…", DeleteSqlServerObjectFlow, "Trash",
                !selected.Archived && !_workspaceDeletionBusy && !_workspaceDeletionUncertain, danger: true);
        }
        else if (target is { Tag: DocRow doc })
        {
            var parent = _objects.FirstOrDefault(row => row.Id == doc.ObjectId);
            bool ValidDocumentTarget() => MenuCurrent() && parent is not null &&
                _objects.Any(row => Equals(row, parent)) &&
                _documentNodes.TryGetValue(doc.Id, out var currentNode) &&
                ReferenceEquals(currentNode, target) &&
                _docs.Any(current => current.Id == doc.Id && Equals(current, doc));
            void RunDocumentCommand(Action action)
            {
                if (ValidDocumentTarget()) action();
                else StatusText.Text = "Документ изменился. Обновите список и откройте меню снова.";
            }
            void RunDocumentWrite(Action action)
            {
                if (CanWriteMenu()) RunDocumentCommand(action);
            }
            // The context menu can open during the exact document's readback.
            // Re-evaluate only local predicates, without SQL or rebinding to a new row.
            var refresh = new List<Action>();
            string? LocalRefusal()
            {
                if (!ValidDocumentTarget()) return "Документ изменился. Откройте меню заново.";
                if (parent is not { Archived: false } || doc.IsKpArchived) return "Документ или папка в архиве.";
                if (doc.Locked) return "Документ подписан или заблокирован. Изменения запрещены.";
                if (doc.IsStage || doc.StageRest) return "Для этапа или остатка эта команда недоступна.";
                if (ScopedShellCursor is not { IsPartial: false }) return "Список ещё не подтверждён. Дождитесь загрузки или нажмите F5.";
                if (!CanStartDocumentMutation(doc)) return "Дождитесь завершения загрузки, записи или сверки документа.";
                return null;
            }
            void BindScoped(MenuItem item, Func<bool> enabled, Func<string> reason)
            {
                void Update()
                {
                    item.IsEnabled = ValidDocumentTarget() && enabled();
                    item.ToolTip = item.IsEnabled ? null : LocalRefusal() ?? reason();
                }
                ToolTipService.SetShowOnDisabled(item, true);
                refresh.Add(Update);
                Update();
            }
            var activeWrite = SqlWritesEnabled && parent is { Archived: false } && !doc.IsKpArchived;
            var contractWorkspace = activeWrite && (doc.Kind is "main" or "dop") && !doc.IsStage && !doc.StageRest;
            // Ordinary KP editor already exposes these tools in its document actions.
            // Keep tree lifecycle commands, exports and file access; preserve special stage routes.
            var compactKp = doc.Kind == "kp" && !doc.IsStage && !doc.StageRest;
            if (compactKp && parent is { Archived: false })
            {
                var archive = ContextMenuIcons.Create(doc.IsKpArchived ? "Вернуть КП в работу…" : "Перенести КП в архив…",
                    "Check", menuNonce is null ? SqlWritesEnabled : CanOfferOwnedKpArchive(doc, menuNonce));
                if (menuNonce is not null && !archive.IsEnabled)
                {
                    archive.ToolTip = OwnedKpArchiveUnavailable;
                    ToolTipService.SetShowOnDisabled(archive, true);
                }
                archive.Click += (_, _) =>
                {
                    if (menuNonce is null) RunDocumentWrite(() => ToggleKpArchive(doc));
                    else RunDocumentCommand(() => RunOwnedKpArchive(doc, menuNonce));
                };
                menu.Items.Add(archive);
            }
            if (doc.Kind == "kp" && !doc.IsKpArchived)
            {
                var editable = activeWrite && !doc.Locked && !doc.IsStage && !doc.StageRest;
                var make = ContextMenuIcons.Create(menuNonce is null ? "Оформить как приложение…" :
                    "Оформить как приложение к существующему договору…", "Check",
                    menuNonce is null ? editable : CanOfferOwnedKpApplication(doc));
                make.Click += (_, _) =>
                {
                    if (menuNonce is null) RunDocumentWrite(() => EditContractProperties(doc, makeContract: true));
                    else if (ValidDocumentTarget() && CanOfferOwnedKpApplication(doc))
                        _ = RunOwnedKpApplicationAsync(doc);
                };
                menu.Items.Add(make);
                var copy = ContextMenuIcons.Create(doc.StageRest ? "Создать КП из остатка…" : "Создать копию КП (вариант)…", "Duplicate",
                    menuNonce is null ? activeWrite : CanOfferOwnedKpCopy(doc));
                if (menuNonce is not null && !copy.IsEnabled)
                {
                    copy.ToolTip = OwnedKpCopyUnavailableReason(doc);
                    ToolTipService.SetShowOnDisabled(copy, true);
                }
                copy.Click += (_, _) =>
                {
                    if (menuNonce is null) RunDocumentWrite(() => NewContractFlow(doc.ObjectId, doc.Kind, copyFrom: doc.Id));
                    else if (ValidDocumentTarget() && CanOfferOwnedKpCopy(doc))
                        _ = RunOwnedKpCopyAsync(doc, menuNonce);
                };
                if (menuNonce is not null && !copy.IsEnabled && CanPrepareOwnedKpCopyFromTree(doc))
                    BindOwnedKpCopyFromTree(menu, copy, doc, menuNonce, ValidDocumentTarget);
                menu.Items.Add(copy);
                if (menuNonce is not null && CanOfferOwnedKpCopyUndo(doc))
                {
                    var undoCopy = ContextMenuIcons.Create("Отменить создание этой копии КП…", "Undo");
                    undoCopy.Click += (_, _) =>
                    {
                        if (ValidDocumentTarget() && CanOfferOwnedKpCopyUndo(doc))
                            _ = RunOwnedKpCopyUndoAsync(doc);
                    };
                    menu.Items.Add(undoCopy);
                }
                if (!compactKp)
                {
                    var scopedStages = ScopedShellNonce is not null && parent is { Archived: false };
                    var stages = ContextMenuIcons.Create("Этапы (разбивка)…", "Stage", activeWrite || scopedStages);
                    stages.Click += (_, _) =>
                    {
                        if (scopedStages) RunDocumentCommand(() => OpenStages(doc));
                        else RunDocumentWrite(() => OpenStages(doc));
                    };
                    menu.Items.Add(stages);
                }
            }
            else if (doc.Kind == "main")
            {
                var dop = ContextMenuIcons.Create("Создать допсоглашение…", "FilePlus",
                    menuNonce is null ? activeWrite && !doc.IsStage : CanOfferOwnedEmptyDop(doc));
                if (menuNonce is not null)
                    BindScoped(dop, () => CanOfferOwnedEmptyDop(doc), () =>
                        "Для нового ДС нужно основное приложение с действующим юридическим договором и организацией.");
                dop.Click += (_, _) =>
                {
                    if (menuNonce is null) RunDocumentWrite(() => NewContractFlow(doc.ObjectId, "dop", baseId: doc.Id));
                    else if (ValidDocumentTarget() && CanOfferOwnedEmptyDop(doc))
                        _ = RunOwnedEmptyDopAsync(doc, menuNonce);
                };
                menu.Items.Add(dop);
                var move = ContextMenuIcons.Create("Перенести в другой договор / группу…", "FilePlus",
                    menuNonce is null ? activeWrite && !doc.IsStage : CanPrepareOwnedLegalTransfer(doc));
                if (menuNonce is not null)
                    BindScoped(move, () => CanPrepareOwnedLegalTransfer(doc) && OwnedLegalTransferMenuIssue(doc) is null, () =>
                        OwnedLegalTransferMenuIssue(doc) ?? "Для переноса требуется основное приложение с действующим договором и доступный маршрут S-01.");
                move.Click += (_, _) =>
                {
                    if (menuNonce is null) RunDocumentWrite(() => MoveCurrentContract(doc));
                    else if (ValidDocumentTarget())
                    {
                        if (CanOfferOwnedLegalTransfer(doc)) _ = RunOwnedLegalTransferAsync(doc);
                        else PrepareOwnedLegalTransferFromTree(doc, ValidDocumentTarget);
                    }
                };
                menu.Items.Add(move);
            }
            menu.Items.Add(new Separator());
            var exportKp = ContextMenuIcons.Create("Сохранить в Excel / PDF…", "Download");
            var exportEstimate = new MenuItem { Header = "Сохранить смету в Excel…" };
            exportEstimate.Click += (_, _) => RunDocumentCommand(() => ExportEstimate(doc));
            exportKp.Items.Add(exportEstimate);
            exportKp.Items.Add(new Separator());
            void AddKpExport(string label, bool pdf, bool internalPrices = false,
                bool positional = false, bool vatLine = false)
            {
                var command = new MenuItem { Header = label };
                command.Click += (_, _) => RunDocumentCommand(() => ExportKpDocument(doc, internalPrices, positional, pdf, vatLine));
                exportKp.Items.Add(command);
            }
            AddKpExport("КП / смета — Excel (как в Python)", pdf: false);
            AddKpExport("КП / смета — PDF", pdf: true);
            AddKpExport("КП — Excel, с выделением НДС", pdf: false, vatLine: true);
            AddKpExport("КП — PDF, с выделением НДС", pdf: true, vatLine: true);
            exportKp.Items.Add(new Separator());
            AddKpExport("Внутренние расценки — Excel", pdf: false, internalPrices: true);
            AddKpExport("Внутренние расценки — PDF", pdf: true, internalPrices: true);
            exportKp.Items.Add(new Separator());
            AddKpExport("Позиционная смета — Excel", pdf: false, positional: true);
            AddKpExport("Позиционная смета — PDF", pdf: true, positional: true);
            menu.Items.Add(exportKp);
            if (!compactKp || doc.IsKpArchived)
            {
                var compare = ContextMenuIcons.Create("Сравнить с другим документом…", "List");
                compare.Click += (_, _) => RunDocumentCommand(() => OpenCompare(doc));
                menu.Items.Add(compare);
                var documentHistory = ContextMenuIcons.Create("История изменений…", "History");
                documentHistory.Click += (_, _) => RunDocumentCommand(() => OpenHistory(doc.Id));
                menu.Items.Add(documentHistory);
            }
            if (contractWorkspace)
            {
                menu.Items.Add(new Separator());
                var procurement = ContextMenuIcons.Create("Закупки (контроль оборудования)…", "List", contractWorkspace);
                procurement.Click += (_, _) => RunDocumentWrite(() => OpenProcurement(doc));
                menu.Items.Add(procurement);
                var shipping = ContextMenuIcons.Create("Выдача на объект…", "Upload", contractWorkspace);
                shipping.Click += (_, _) => RunDocumentWrite(() => OpenShipments(doc));
                menu.Items.Add(shipping);
                var acts = ContextMenuIcons.Create("КС-2 (акты)…", "File", contractWorkspace);
                acts.Click += (_, _) => RunDocumentWrite(() => OpenActs(doc));
                menu.Items.Add(acts);
            }
            else if (ScopedShellNonce is not null && parent is { Archived: false } &&
                doc.Kind is ("main" or "dop") && !doc.IsStage && !doc.StageRest)
            {
                menu.Items.Add(new Separator());
                var procurement = ContextMenuIcons.Create("Закупки (контроль оборудования)…", "List");
                procurement.Click += (_, _) => RunDocumentCommand(() => OpenProcurement(doc));
                menu.Items.Add(procurement);
                var shipping = ContextMenuIcons.Create("Выдача на объект…", "Upload");
                shipping.Click += (_, _) => RunDocumentCommand(() => OpenShipments(doc));
                menu.Items.Add(shipping);
                var acts = ContextMenuIcons.Create("КС-2 (акты)…", "File");
                acts.Click += (_, _) => RunDocumentCommand(() => OpenActs(doc));
                menu.Items.Add(acts);
            }
            menu.Items.Add(new Separator());
            if (!doc.IsKpArchived || menuNonce is not null) AddDocumentFileMenu(menu, doc, ValidDocumentTarget);
            var link = ContextMenuIcons.Create("Создать ссылку .gmcs…", "FilePlus");
            link.Click += (_, _) => RunDocumentCommand(() => CreateGmcsLink(doc));
            menu.Items.Add(link);
            if (!compactKp)
            {
                Func<Task>? CaptureOwnedEdit() => menuNonce is not null && parent is { Archived: false } &&
                    doc is { Kind: "main" or "dop", Locked: false, IsStage: false, StageRest: false } &&
                    PageHost.Content is EstimateView editor && IsCurrentEstimatePage(doc.Id, doc.ObjectId, editor)
                        ? editor.CaptureTreeHeaderEdit(doc, menuConnection, menuNonce,
                            () => ValidDocumentTarget() && CanStartDocumentMutation(doc) ? ScopedShellCursor : null)
                        : null;
                bool CanPrepareTreeHeader() => menuMode == NavigationMode.Contracts && menuNonce is not null &&
                    menuConnection is not null && parent is { Archived: false } && doc.Kind is ("main" or "dop") &&
                    _openDocumentId != doc.Id && !_objectCardTransitionPending &&
                    EstimateView.IsOwnedContractHeaderDocument(doc) && ScopedShellCursor is { IsPartial: false } &&
                    PageHost.Content is not EstimateView { CanTransferDocument: false } &&
                    ValidDocumentTarget() && CanStartDocumentMutation(doc);
                var props = ContextMenuIcons.Create("Свойства документа…", "Edit", menuNonce is null
                    ? activeWrite && !doc.Locked && !doc.IsStage && !doc.StageRest
                    : CaptureOwnedEdit() is not null || CanPrepareTreeHeader());
                if (menuNonce is not null)
                    BindScoped(props, () => CaptureOwnedEdit() is not null || CanPrepareTreeHeader(), () =>
                        "Свойства недоступны для текущего состояния документа. Откройте смету и дождитесь её загрузки.");
                props.Click += async (_, _) =>
                {
                    if (menuNonce is null) RunDocumentWrite(() => EditContractProperties(doc));
                    else if (CaptureOwnedEdit() is { } ownedEdit) await ownedEdit();
                    else if (CanPrepareTreeHeader() && menuConnection is { } connection && menuNonce is { } nonce &&
                        ScopedShellCursor is { IsPartial: false } shown)
                    {
                        OpenEstimate(doc.Id);
                        if (PageHost.Content is not EstimateView view) return;
                        var visit = _estimateOpenGeneration;
                        bool SameSelection() => visit == _estimateOpenGeneration && ValidDocumentTarget() &&
                            ReferenceEquals(NavigationTree.SelectedItem, target) &&
                            IsCurrentEstimatePage(doc.Id, doc.ObjectId, view) &&
                            ScopedShellCursor?.IsCompletedContinuationOf(shown) == true;
                        if (SameSelection())
                            view.RequestOwnedHeaderEdit(doc, connection, nonce, shown,
                                () => SameSelection() && CanStartDocumentMutation(doc) ? ScopedShellCursor : null,
                                editOwner: SameSelection);
                    }
                };
                menu.Items.Add(props);
            }
            if (menuNonce is not null && doc.Kind=="kp")
            {
                menu.Items.Add(new Separator());
                AddKpTrashToMenu(menu, doc, doc.Positions > 0, ValidDocumentTarget);
            }
            else if (!doc.IsKpArchived)
            {
                menu.Items.Add(new Separator());
                var delete = ContextMenuIcons.Create(
                    doc.Kind switch { "main" => "Удалить приложение…", "dop" => "Удалить допсоглашение…", _ => "Удалить КП…" },
                    "Trash", ScopedShellNonce is null && activeWrite && !doc.Locked && !doc.IsStage && !doc.StageRest &&
                        !_workspaceDeletionBusy && !_workspaceDeletionUncertain, danger: true);
                if (ScopedShellNonce is not null)
                {
                    if (doc.Kind == "main")
                        BindScoped(delete, () => false, () => "Перенос основного приложения в корзину с восстановлением ещё не подключён в S-01.");
                    else
                    {
                        delete.ToolTip = LocalRefusal() ?? ScopedDocumentDeleteUnavailable;
                        ToolTipService.SetShowOnDisabled(delete, true);
                    }
                }
                if (menuNonce is null) delete.Click += (_, _) => RunDocumentWrite(() => DeleteSqlServerContractFlow(doc));
                else if (doc.Kind == "dop")
                    BindOwnedEmptyDopTrash(menu, delete, doc, ValidDocumentTarget);
                menu.Items.Add(delete);
            }
            if (refresh.Count > 0)
            {
                var pending = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                void Update()
                {
                    if (!menu.IsOpen || !ValidDocumentTarget())
                    {
                        pending.Stop();
                        if (menu.IsOpen) menu.IsOpen = false;
                        return;
                    }
                    foreach (var update in refresh) update();
                }
                pending.Tick += (_, _) => Update();
                menu.Opened += (_, _) => { Update(); if (menu.IsOpen) pending.Start(); };
                menu.Closed += (_, _) => pending.Stop();
            }
        }

        return menu;
    }

    private TreeViewItem? NavigationNodeUnderMouse()
    {
        var point = Mouse.GetPosition(NavigationTree);
        return NavigationHeaderFrom(NavigationTree.InputHitTest(point) as DependencyObject);
    }

    private TreeViewItem? NavigationHeaderFrom(DependencyObject? hit)
    {
        for (DependencyObject? node = hit;
             node is not null && node != NavigationTree;)
        {
            if (node is Border { Name: "HeaderBorder", TemplatedParent: TreeViewItem item }) return item;
            // A container also owns the expanded children area. Only its header is a row target.
            if (node is TreeViewItem) return null;
            node = node is System.Windows.Media.Visual || node is System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    /// <summary>
    /// Окно «Корзина» (main_window.show_trash): вернуть объект или документ;
    /// после возврата дерево перечитывается и восстановленное открывается.
    /// </summary>
    private void OpenTrash()
    {
        if (_emptyKpTrashBusy || _shellTrashBusy) return;
        if (_emptyKpTrashPending is not null)
        {
            _ = RecoverEmptyKpTrashAsync();
            return;
        }
        if (_shellTrashPending is not null)
        {
            if (ScopedShellNonce is { } recoveryNonce)
                _ = OpenOwnedShellTrashAsync(recoveryNonce);
            else StatusText.Text = "Сначала вернитесь к исходному подключению S-01 и сверьте операцию корзины.";
            return;
        }
        if (PageHost.Content is EstimateView { ScopedNonce: not null } scoped)
        {
            // The scoped estimate owns the FIFO, epoch and readback. Never
            // open the legacy trash writer from that workspace.
            _ = scoped.OpenScopedStageTrashAsync();
            return;
        }
        if (ScopedShellNonce is { } nonce)
        {
            _ = OpenOwnedShellTrashAsync(nonce);
            return;
        }
        if (!SqlWritesEnabled || _serverConn is not { } server || _sqlConnectionString is not { } connection || _startupClosed) return;
        bool LegacyTrashCurrent() => !_startupClosed && SqlWritesEnabled &&
            connection == _sqlConnectionString && ReferenceEquals(server, _serverConn);
        try
        {
            var dialog = new TrashWindow(connection, LegacyTrashCurrent) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Restored is not { } restored || !LegacyTrashCurrent()) return;
            if (restored.Kind == "object")
            {
                ReloadAndSelect(checked((int)restored.Id));
            }
            else
            {
                var objectId = SqlServerWorkspace.ReadContract(server, restored.Id).ObjectId;
                ReloadAndSelect(checked((int)objectId));
                OpenEstimate(checked((int)restored.Id));
            }
            StatusText.Text = "Возвращено из корзины";
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Корзина", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>
    /// Окно «История изменений» (main_window.py → history_dialog.show_history).
    /// contractId — документ и его объект; null — последние 3000 записей всей базы.
    /// </summary>
    internal void OpenHistory(long? contractId)
    {
        if (_sqlConnectionString is not { } connection) return;
        try
        {
            var route = CaptureDocumentFileRoute(connection);
            if (route is null || !DocumentFileRouteCurrent(route)) return;
            var target = contractId is long id ? _docs.FirstOrDefault(d => d.Id == id) : null;
            bool ContextCurrent() => DocumentFileRouteCurrent(route) &&
                (contractId is null || target is not null && DocumentLocallyCurrent(target));
            if (route.Nonce is not null && !ContextCurrent()) return;
            new HistoryWindow(connection, contractId, target?.ObjectId, route.Nonce, route.Cursor,
                route.Nonce is null ? null : ContextCurrent,
                route.Nonce is null ? null : () => ScopedShellCursor) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Журнал изменений",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OpenEstimate(int contractId, int? focusPosition = null, bool showStages = false,
        bool showActs = false)
    {
        if (_startupClosed || _serverConn is null || _sqlConnectionString is null) return;
        if (EmptyKpTrashAffects(contractId))
        {
            StatusText.Text = "Сначала сверьте перенос этого документа в корзину через F5.";
            return;
        }
        if (KpApplicationAffects(contractId))
        {
            StatusText.Text = "Сначала сверьте оформление этого КП через F5.";
            return;
        }
        if (LegalTransferAffects(contractId))
        {
            StatusText.Text = "Сначала сверьте перенос приложения через F5.";
            return;
        }
        if (KpArchiveAffects(contractId))
        {
            StatusText.Text = "Сначала сверьте архивирование этого КП через F5.";
            return;
        }
        if (_docs.FirstOrDefault(d => d.Id == contractId && d.IsKpArchived) is { } archivedKp)
        {
            await ShowArchivedKpAsync(archivedKp);
            return;
        }
        if (ScopedShellNonce is { } nonce)
        {
            if (ScopedShellCursor is null)
            {
                StatusText.Text = "Не удалось подтвердить поколение журнала S-01. Требуется сверка.";
                return;
            }
            if (_openDocumentId == contractId && PageHost.Content is EstimateView current && current.ScopedNonce == nonce)
            {
                if (showStages) current.RequestInlineStages();
                if (showActs) current.RequestContractActs();
                if (focusPosition is int position) current.FocusPositionFromSearch(position);
                return;
            }
            var target = _docs.FirstOrDefault(d => d.Id == contractId);
            if (target is not null && focusPosition is null && !showStages && !showActs &&
                !PrepareCleanDocumentDeparture(target, CaptureTreeSelectionOwner())) return;
            if (!CanLeaveScopedEstimate()) return;
            try
            {
                if (target is not null)
                    OpenScopedEstimate(target, _sqlConnectionString, nonce, focusPosition, showStages, showActs);
            }
            catch (Exception ex) { LogError(ex); StatusText.Text = ex.Message; }
            return;
        }
        ActivateDocumentsWorkspace();
        if (_openDocumentId == contractId)
        {
            if (showStages && PageHost.Content is EstimateView stagePage)
                stagePage.RequestInlineStages();
            if (showActs && PageHost.Content is EstimateView actsPage)
            {
                // A cached page is disabled until the revision fence completes.
                if (actsPage.IsEnabled) actsPage.RequestContractActs();
                else _pendingEstimateActs = true;
            }
            if (focusPosition is int position && PageHost.Content is EstimateView current)
            {
                if (current.IsEnabled) current.FocusPositionFromSearch(position);
                else _pendingEstimateFocus = position;
            }
            return;
        }
        var doc = _docs.FirstOrDefault(d => d.Id == contractId);
        if (doc is null) return;
        _pendingEstimateFocus = focusPosition;
        _pendingEstimateActs = showActs;
        long request = -1;
        EstimateView? cached = null;
        System.Threading.CancellationTokenSource? validation = null;
        try
        {
            if (_estimateCache.TryGetValue(contractId, out cached))
            {
                if (cached.ScopedNonce is not null || ScopedShellNonce is not null)
                    throw new InvalidOperationException("Изменился режим редактора. Откройте документ заново.");
                if (!showStages && !showActs && focusPosition is null && TryResumePendingCostQueue(doc, cached))
                    return;
                // Show cached rows immediately, but block ALL commands, including
                // exports and nested workspace editors, until revision validation.
                cached.IsEnabled = false;
                ShowPage(cached);
                request = _estimateOpenGeneration;
                validation = new System.Threading.CancellationTokenSource();
                _estimateCacheValidation = validation;
                var token = validation.Token;
                _selectedObject = null;
                _openDocumentId = contractId;
                SynchronizeNavigation(doc);
                SetEstimateStatus($"{doc.Title} · проверка актуальности данных…", false);
                using var cacheOperation = StartupTrace.BeginOperation();
                using var cacheTiming = StartupTrace.MeasureElapsed("estimate_cache_validation");
                StartupTrace.Mark("estimate_cache_validation_begin");

                // Never discard an editor which still owns local writes/readback.
                // A failed reconciliation can be retried without replaying writes.
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                var waiting = System.Diagnostics.Stopwatch.StartNew();
                var recoveryRequested = false;
                while (true)
                {
                    while (true)
                    {
                        if (!IsCurrentEstimateOpen(request, contractId, cached)) return;
                        if (!cached.CacheReadOrWriteInProgress && !cached.NestedCacheAsyncInProgress)
                        {
                            // A retained WPF row editor can prevent readback forever.
                            // Preserve any live input before releasing it; never replay SQL.
                            if (!cached.TryFinishSummaryEditorForCache())
                                throw new InvalidOperationException("Не удалось завершить редактор сводной. Введённые данные не сброшены.");
                            if (cached.HasUnsettledCacheWrites && !recoveryRequested)
                            {
                                recoveryRequested = true;
                                cached.RequestRefresh();
                            }
                            if (!cached.HasUnsettledCacheWrites) break;
                        }
                        if (waiting.Elapsed > TimeSpan.FromSeconds(15))
                            throw new InvalidOperationException("Сохранение или сверка предыдущих правок ещё не завершены.");
                        await Task.Delay(50, token);
                    }
                    if (!IsCurrentEstimateOpen(request, contractId, cached)) return;
                    var revision = await Task.Run(async () =>
                    {
                        token.ThrowIfCancellationRequested();
                        using var conn = await SqlServerDatabase.OpenAsync(_sqlConnectionString!, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        return await SqlServerDatabase.RevisionAsync(conn, token).ConfigureAwait(false);
                    }, token);
                    if (!IsCurrentEstimateOpen(request, contractId, cached)) return;
                    // A scheduled readback may have started during revision I/O.
                    if (cached.CacheReadOrWriteInProgress || cached.HasUnsettledCacheWrites || cached.NestedCacheAsyncInProgress)
                        continue;
                    StartupTrace.Mark("estimate_cache_validation_end");
                    // Navigation metadata may have been refreshed during the revision probe.
                    var latest = _docs.FirstOrDefault(d => d.Id == contractId);
                    if (latest is null || !_objects.Any(o => o.Id == latest.ObjectId))
                        throw new InvalidOperationException("Документ больше недоступен. Обновите список.");
                    doc = latest;
                    if (cached.MatchesDocumentMetadata(doc) && cached.CanReuseCacheRevision(revision))
                    {
                        _estimateCacheOrder.Remove(contractId);
                        _estimateCacheOrder.AddFirst(contractId);
                        cached.IsEnabled = true;
                        TraceEstimateCache("estimate_cache_hit");
                        CompleteEstimateOpen(doc, cached);
                        cached.ScheduleCellRecoveryReport();
                        if (showStages) cached.RequestInlineStages();
                        return;
                    }
                    break;
                }
                // A failed input report is session-owned, not part of SQL
                // readback. Offer its explicit recovery before replacing a
                // stale cached editor; never silently drop it on navigation.
                if (cached.HasCellRecovery)
                {
                    cached.ShowCellRecoveryReport(this);
                    if (!IsCurrentEstimateOpen(request, contractId, cached)) return;
                    if (cached.HasCellRecovery)
                        throw new InvalidOperationException("Скопируйте или отбросьте список несохранённых правок перед повторным открытием сметы.");
                }
                // The cached snapshot is obsolete. Keep existing revision/undo
                // guards: only a new authoritative load may replace its rows.
                if (!WorkspaceNavigationPolicy.CanReplaceCachedEstimate(cached.CanTransferDocument,
                        cached.HasUnsettledCacheWrites, cached.CacheReadOrWriteInProgress))
                    throw new InvalidOperationException("Смета содержит незавершённые операции. Повторите открытие после сверки.");
                _estimateCache.Remove(contractId);
                _estimateCacheOrder.Remove(contractId);
            }

            if (ScopedShellNonce is not null) return;
            TraceEstimateCache("estimate_cache_miss");
            var page = new EstimateView(_serverConn, doc, _sqlConnectionString!);
            CacheEstimate(contractId, page);
            ShowPage(page);
            _selectedObject = null;
            _openDocumentId = contractId;
            SynchronizeNavigation(doc);
            CompleteEstimateOpen(doc, page, loading: true);
            if (showStages) page.RequestInlineStages();
        }
        catch (OperationCanceledException) when (validation?.IsCancellationRequested == true)
        {
            // Superseded by navigation or window close; no error on the new page.
            TraceEstimateCache("estimate_cache_cancelled");
        }
        catch (Exception ex)
        {
            if (_startupClosed || (request >= 0 &&
                (request != _estimateOpenGeneration || _openDocumentId != contractId))) return;
            LogError(ex);
            if (GmcSmeta.Core.Demo.DemoMode.SmokeTest)
            {
                GmcSmeta.Core.Demo.DemoMode.ReportSmokeFailure("open-estimate", ex);
                return;
            }
            if (cached is not null && request >= 0)
            {
                // Fail closed: stale rows cannot be edited or exported.
                // Leave the old cache/queue intact and offer explicit retry.
                var retryFocus = _pendingEstimateFocus;
                var retryActs = _pendingEstimateActs;
                _openDocumentId = null;
                var panel = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = LayoutSpacing.Get("LayoutEmptyWorkspaceInset"),
                };
                panel.Children.Add(new TextBlock
                {
                    Text = "Не удалось проверить актуальность сметы.\n" + ex.Message,
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 520,
                    TextAlignment = TextAlignment.Center,
                });
                var retry = new Button
                {
                    Content = "Повторить загрузку",
                    Style = (Style)FindResource("PrimaryButton"),
                    Margin = LayoutSpacing.Get("LayoutPreviewSectionGap"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                retry.Click += (_, _) => OpenEstimate(contractId, retryFocus, showStages, retryActs);
                panel.Children.Add(retry);
                ShowPage(panel);
                SetEstimateStatus("Смета не проверена · редактирование недоступно", true);
                StartupTrace.Mark("estimate_cache_validation_failed");
                return;
            }
            MessageBox.Show(this, ex.Message, "Не удалось открыть смету",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            // The owning request disposes after SQL completes; never clear a newer CTS.
            if (ReferenceEquals(_estimateCacheValidation, validation))
                _estimateCacheValidation = null;
            validation?.Dispose();
        }
    }

    private void CancelEstimateCacheValidation()
    {
        var validation = _estimateCacheValidation;
        _estimateCacheValidation = null;
        validation?.Cancel();
    }

    private bool IsCurrentEstimateOpen(long request, int contractId, EstimateView cached) =>
        !_startupClosed && ScopedShellNonce is null && cached.ScopedNonce is null &&
        request == _estimateOpenGeneration &&
        _openDocumentId == contractId && ReferenceEquals(PageHost.Content, cached);

    // Both navigation and the editor use the same foreground, so a previous
    // error does not colour an unrelated document's normal status red.
    internal void SetEstimateStatus(string message, bool error)
    {
        StatusText.Text = message;
        StatusText.Foreground = new System.Windows.Media.SolidColorBrush(error
            ? System.Windows.Media.Color.FromRgb(0xC5, 0x30, 0x30)
            : System.Windows.Media.Color.FromRgb(0x64, 0x74, 0x8B));
    }

    private void CompleteEstimateOpen(DocRow doc, EstimateView page, bool loading = false)
    {
        SetEstimateStatus(loading ? $"{doc.Title} · загрузка сметы…" : doc.Title, false);
        if(!loading) BeginNavigationVisit(doc.ObjectId,CurrentMode,page);
        if (_pendingEstimateFocus is int position)
        {
            _pendingEstimateFocus = null;
            page.FocusPositionFromSearch(position);
        }
        if (_pendingEstimateActs)
        {
            _pendingEstimateActs = false;
            page.RequestContractActs();
        }
    }

    private void SynchronizeNavigation(DocRow doc, bool rebuildTree = false)
    {
        var wasSyncing = _syncingNavigation;
        var wasReady = _ready;
        _syncingNavigation = true;
        try
        {
            var obj = _objects.First(o => o.Id == doc.ObjectId);
            var mode = WorkspaceNavigationPolicy.ForDocument(obj.Archived || doc.IsKpArchived, doc.Kind);
            if (mode != CurrentMode)
            {
                _ready = false;
                (mode == NavigationMode.Archive ? ArchiveMode : mode == NavigationMode.Kp ? KpMode : ContractsMode).IsChecked = true;
                _ready = wasReady;
                RememberNavigationMode();
                rebuildTree = true;
            }
            if (rebuildTree) RefreshNavigation();
            // The ordinary tree-click route has already selected this node.
            // Reassigning it or requesting UIA scrolling here is redundant.
            if (_documentNodes.TryGetValue(doc.Id, out var alreadySelected) &&
                ReferenceEquals(NavigationTree.SelectedItem, alreadySelected) && alreadySelected.IsSelected) return;
            // A direct open, .gmcs link or global search may target a document
            // in a branch that has never been expanded in this session.
            if (_objectNodes.TryGetValue(doc.ObjectId, out var objectNode))
                EnsureObjectDocuments(objectNode);
            if (_documentNodes.TryGetValue(doc.Id, out var node))
            {
                for (var parent = ItemsControl.ItemsControlFromItemContainer(node) as TreeViewItem;
                     parent is not null; parent = ItemsControl.ItemsControlFromItemContainer(parent) as TreeViewItem)
                    if (!parent.IsExpanded) parent.IsExpanded = true;
                if (ReferenceEquals(NavigationTree.SelectedItem, node) && node.IsSelected) return;
                if (!node.IsSelected) node.IsSelected = true;
                if (ReferenceEquals(NavigationTree.SelectedItem, node) && node.IsVisible) node.BringIntoView();
            }
        }
        finally { _ready = wasReady; _syncingNavigation = wasSyncing; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _startupClosed = true;
        _startupReadCancellation?.Cancel();
        RetireEarlyStartupRead();
        CancelNavigationRefresh();
        _peopleWorkspace?.CloseView();
        CancelEstimateCacheValidation();
        CancelObjectCardRead();
        _navigationSearchTimer?.Stop();
        _estimateCacheTrimTimer?.Stop();
        EndNavigationVisit();
        if (_ready) RememberWindowGeometry();
        _serverConn?.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Размер обычного окна переживает перезапуск; при запуске окно разворачивается.</summary>
    private void RestoreWindowGeometry()
    {
        try
        {
            var settings = _navigationSettings.Load().Settings;
            // Если монитор сменился/стал меньше, окно не должно вылезти за рабочую область.
            var geometry = ObjectCardLayout.RestoreGeometry(settings.WindowWidth, settings.WindowHeight,
                SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height, MinWidth, MinHeight);
            if (geometry is { } size)
            {
                Width = size.Width;
                Height = size.Height;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LogError(ex); }
    }

    private void RememberWindowGeometry()
    {
        try
        {
            // В развёрнутом виде ActualWidth — весь экран, а нужно «нормальное» окно до разворота.
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, ActualWidth, ActualHeight)
                : RestoreBounds;
            var loaded = _navigationSettings.Load();
            var next = RetainNavigationActivity(loaded.Settings);
            if (bounds.Width >= MinWidth && bounds.Height >= MinHeight) next = next with
            {
                WindowWidth = Math.Round(bounds.Width),
                WindowHeight = Math.Round(bounds.Height),
                WindowMaximized = WindowState == WindowState.Maximized,
            };
            if (!loaded.Recovered && next == loaded.Settings) return;
            _navigationSettings.Save(next);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LogError(ex); }
    }

    // ---------------------------------------------------------------- настройки (main_window.py:1262-1287)

    /// <summary>theme.FONT_SCALES эталона: пункты подменю «Размер шрифта».</summary>
    internal static readonly (string Title, double Scale)[] FontScaleOptions =
    {
        ("Обычный", 1.0), ("Чуть крупнее", 1.1), ("Крупный", 1.2),
    };

    /// <summary>set_font_scale эталона: масштаб всего интерфейса, сохраняется между запусками.</summary>
    internal void ApplyFontScale(double scale)
    {
        if (RootLayout is null) return;
        scale = Math.Clamp(scale, 0.9, 1.3);
        RootLayout.LayoutTransform = Math.Abs(scale - 1.0) < 0.01
            ? null : new System.Windows.Media.ScaleTransform(scale, scale);
    }


    private Window? _aboutWindow;

    private void ShowAbout()
    {
        if (_aboutWindow is { } existing) { existing.Activate(); return; }
        var database = "—";
        try
        {
            if (_sqlConnectionString is not null)
                database = new SqlConnectionStringBuilder(_sqlConnectionString).InitialCatalog;
        }
        catch (ArgumentException) { }
        // Diagnose the actual admitted shell and currently opened editor, not
        // the database name, shortcut title or a generic "test" flag. This is
        // local information and does not open a SQL connection.
        string LaunchReport()
        {
            var nonce=ScopedShellNonce;
            var mode=nonce is null
                ? SqlRuntimeAdmission.Active || DemoMode.OwnedShellActive
                    ? "S-01: сессия не подтверждена" : "Обычный режим (не S-01)"
                : SqlRuntimeAdmission.Active ? "S-01: runtime" : "S-01: изолированный стенд";
            var editor=PageHost.Content is EstimateView page
                ? page.ScopedNonce is null ? "Старый маршрут (не S-01)"
                    : page.ScopedNonce==nonce ? "S-01" : "S-01: изменился владелец сессии"
                : "Смета не открыта";
            var build=typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? typeof(MainWindow).Assembly.GetName().Version?.ToString() ?? "—";
            return $"Режим запуска: {mode}\nОткрытая смета: {editor}\nСборка: {build}";
        }
        var window = new Window
        {
            Title = "О программе", Owner = this, ShowInTaskbar = false,
            Width = 690, Height = 550, MinWidth = 480, MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        DynamicFormLayout.Apply(window);
        var panel = new DockPanel();
        panel.SetResourceReference(MarginProperty, "LayoutFormDialogMargin");
        var heading = new TextBlock { Text = $"{WindowTitle} · SQL Server\nБаза: {database}\nПользователь: {Environment.UserName}\nНастройки: {EstimateUiSettings.SettingsFilePath}",
            TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(MarginProperty, "LayoutFormGroupSeparatorGap");
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.SetResourceReference(MarginProperty, "LayoutReviewFooterGap");
        DockPanel.SetDock(actions, Dock.Bottom); panel.Children.Add(actions);
        var report = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = LaunchReport()+"\n\nНажмите «Проверить работоспособность». Данные и права не изменяются." };
        var diagnostics = new StackPanel();
        diagnostics.SetResourceReference(MarginProperty, "LayoutFormGroupSeparatorGap");
        DockPanel.SetDock(diagnostics, Dock.Top); panel.Children.Add(diagnostics);
        var diagnosisToggle = new CheckBox
        {
            Name = "PerformanceDiagnosticsToggle", Content = "Диагностика производительности",
            IsChecked = PerformanceDiagnostics.IsEnabled, VerticalAlignment = VerticalAlignment.Center
        };
        var diagnosisStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Name = "PerformanceDiagnosticsStatus" };
        var openLogs = new Button { Content = "Открыть журналы", Name = "PerformanceDiagnosticsOpenLogs" };
        WorkspaceWindowUi.StyleButton(openLogs);
        openLogs.SetResourceReference(MarginProperty, "LayoutDialogActionGap");
        var diagnosisActions = new StackPanel { Orientation = Orientation.Horizontal };
        diagnosisActions.Children.Add(diagnosisToggle); diagnosisActions.Children.Add(openLogs);
        diagnostics.Children.Add(diagnosisActions); diagnostics.Children.Add(diagnosisStatus);
        var captureLayout = new Button
        {
            Name = "PerformanceLayoutSnapshotButton", Content = "Снять показатели таблиц",
            HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = "Разовый снимок уже созданных строк и ячеек основного окна, без названий и значений. Не сохраняется автоматически."
        };
        WorkspaceWindowUi.StyleButton(captureLayout);
        diagnostics.Children.Add(captureLayout);
        void RefreshDiagnosticsStatus()
        {
            diagnosisToggle.IsChecked = PerformanceDiagnostics.IsEnabled;
            diagnosisStatus.Text = PerformanceDiagnostics.HasWriteError
                ? "Не удалось записать журнал. Повторите включение или проверьте доступ к папке."
                : PerformanceDiagnostics.IsEnabled
                    ? "Запись включена. Локальные журналы ввода, ожиданий и SQL; без содержимого смет."
                    : "Запись выключена. Настройка сохраняется на этом компьютере.";
        }
        RefreshDiagnosticsStatus();
        diagnosisToggle.Click += (_, _) =>
        {
            try { PerformanceDiagnostics.SetEnabled(diagnosisToggle.IsChecked == true); }
            catch (Exception)
            {
                MessageBox.Show(window, "Не удалось сохранить настройку диагностики. Проверьте доступ к локальной папке.", window.Title);
            }
            RefreshDiagnosticsStatus();
        };
        openLogs.Click += (_, _) =>
        {
            try { PerformanceDiagnostics.OpenLogDirectory(); }
            catch (Exception) { MessageBox.Show(window, "Не удалось открыть папку журналов.", window.Title); }
        };
        panel.Children.Add(report);
        Button Action(string caption, bool primary = false)
        {
            var button = new Button { Content = caption };
            WorkspaceWindowUi.StyleButton(button, primary: primary);
            button.SetResourceReference(MarginProperty, "LayoutDialogActionGap");
            actions.Children.Add(button); return button;
        }
        var check = Action("Проверить работоспособность", primary: true);
        var copy = Action("Скопировать отчёт");
        var close = Action("Закрыть"); close.Click += (_, _) => window.Close();
        CancellationTokenSource? active = null;
        window.Closed += (_, _) => { _aboutWindow = null; active?.Cancel(); };
        captureLayout.Click += (_, _) =>
        {
            if (active is not null || _startupClosed) return;
            try { report.Text = PerformanceLayoutSnapshot.Capture(this).ToReport(); }
            catch (Exception) { report.Text = "Не удалось снять показатели таблиц. Повторите попытку."; }
        };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(report.Text); }
            catch (System.Runtime.InteropServices.ExternalException)
            { MessageBox.Show(window, "Буфер обмена занят. Повторите копирование.", window.Title); }
        };
        check.Click += async (_, _) =>
        {
            if (active is not null || _startupClosed) return;
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            active = cancellation;
            check.IsEnabled = copy.IsEnabled = captureLayout.IsEnabled = false;
            var launch=LaunchReport()+"\n\n";
            report.Text = launch+"Проверяем подключение и готовность S-01…";
            try
            {
                var nonce = ScopedShellNonce;
                report.Text = launch+await SqlRuntimeHealthCheck.CheckAsync(_sqlConnectionString, nonce,
                    nonce is null ? null : ScopedShellCursor, cancellation.Token);
            }
            catch (OperationCanceledException) { report.Text = launch+"Проверка не завершена: истекло время ожидания или окно закрыто."; }
            catch (Exception) { report.Text = launch+"Проверка не завершена. Повторите её или обратитесь к администратору."; }
            finally
            {
                active = null;
                if (ReferenceEquals(_aboutWindow, window)) check.IsEnabled = copy.IsEnabled = captureLayout.IsEnabled = true;
            }
        };
        window.Content = panel;
        _aboutWindow = window;
        window.Show();
    }


    private static string DiagnosticLogPath(string fileName) => DemoMode.Active
        ? DemoMode.ProfilePath(Path.Combine(DemoMode.ProfileRoot, fileName))
        : Path.Combine(Path.GetTempPath(), fileName);

    /// <summary>Технический лог ошибок: %TEMP%\gmcsmeta-next.log (для разбора, пользователю не нужен).</summary>
    private static void LogError(Exception ex)
    {
        try
        {
            File.AppendAllText(DiagnosticLogPath("gmcsmeta-next.log"), $"{DateTime.Now:dd.MM.yyyy HH:mm:ss}  {ex}\n\n");
        }
        catch
        {
            // лог — не повод падать
        }
    }

}
