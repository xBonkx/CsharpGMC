using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private bool _workspaceNavigationAttached;
    private bool _navigationRefreshInProgress;
    private CancellationTokenSource? _navigationRefreshCancellation;

    private void CancelNavigationRefresh()
    {
        _navigationRefreshCancellation?.Cancel();
        _ownedTreeWorkspaceRead?.Cancel();
    }
    private long _navigationDataGeneration;

    internal void InitializeWorkspaceNavigation()
    {
        if (_workspaceNavigationAttached) return;
        _workspaceNavigationAttached = true;

        var top = MainMenuItem;
        if (top is not null)
        {
            MenuItem Item(string title, Action action, string? glyph = null, string gesture = "",
                bool local = false, bool writes = false)
            {
                var item = glyph is null
                    ? new MenuItem { Header = title, InputGestureText = gesture }
                    : ContextMenuIcons.Create(title, glyph, shortcut: gesture);
                item.Click += (_, _) =>
                {
                    if (writes && !SqlWritesEnabled) return;
                    if (local) RunLocalNavigationAction(title, action);
                    else RunNavigationAction(title, action);
                };
                if (writes)
                    top.SubmenuOpened += (_, _) => item.IsEnabled = SqlWritesEnabled;
                return item;
            }

            // Preserve the existing XAML handlers and Pto visibility binding,
            // but use the same top-level order as Python's _build_main_menu.
            top.Items.Clear();
            top.Items.Add(Item("Найти везде…", OpenGlobalSearch, "Search", "Ctrl+P"));
            top.Items.Add(new Separator());
            top.Items.Add(Item("Карточка выбранного договора / группы", () =>
            {
                if (CommandObject() is { } obj) ReloadAndSelect(obj.Id);
                else StatusText.Text = "Сначала выберите карточку";
            }, "Building"));
            top.Items.Add(Item("Себестоимость и маржа (сводка)", ShowHome, "Building"));
            var catalog=Item("Справочник номенклатуры…", () =>
            {
                var nonce=ScopedShellNonce;
                if(_sqlConnectionString is not { } connection || (nonce is null && !SqlWritesEnabled)) return;
                bool Current()=>!_startupClosed && connection==_sqlConnectionString &&
                    nonce==ScopedShellNonce && (nonce is not null || SqlWritesEnabled);
                new CatalogWindow(connection,nonce,Current,nonce is null ? null : RequireScopedShellCursor(),
                    () => Current() ? ScopedShellCursor : null) { Owner=this }.ShowDialog();
            },"Book",local: true);
            catalog.IsEnabled=SqlWritesEnabled || ScopedShellNonce is not null;
            top.Items.Add(catalog);
            top.SubmenuOpened+=(_,_)=>catalog.IsEnabled=SqlWritesEnabled || ScopedShellNonce is not null;
            bool LegacyReferenceCurrent(string connection) =>
                !_startupClosed && ScopedShellNonce is null && SqlWritesEnabled &&
                connection == _sqlConnectionString;
            var companies = Item("Наши организации…", () =>
            {
                var nonce = ScopedShellNonce;
                if (_sqlConnectionString is not { } connection ||
                    (nonce is null && !LegacyReferenceCurrent(connection))) return;
                bool Current() => !_startupClosed && connection == _sqlConnectionString && nonce == ScopedShellNonce;
                var dialog = nonce is null
                    ? new CompanyWindow(connection, () => LegacyReferenceCurrent(connection))
                    : new CompanyWindow(connection, null, new CompanyWindow.OwnedCompanyRead(
                        nonce, RequireScopedShellCursor(), () => Current() ? ScopedShellCursor : null));
                dialog.Owner = this;
                dialog.ShowDialog();
            }, "File", local: true);
            companies.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null;
            top.Items.Add(companies);
            top.SubmenuOpened += (_, _) => companies.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null;
            // Its independent creation capability is checked inside the scoped directory.
            var supplierDirectory=Item("Справочник поставщиков…",OpenScopedSupplierDirectory,"Book",local:true);
            supplierDirectory.IsEnabled=ScopedShellNonce is not null;
            top.Items.Add(supplierDirectory);
            top.SubmenuOpened+=(_,_)=>supplierDirectory.IsEnabled=ScopedShellNonce is not null;
            // The tag window already has its own nonce-bound snapshot, writer,
            // receipt and recovery route. Do not hide it behind legacy admission.
            var tags = Item("Теги заказчиков (правила)…", () =>
            {
                var nonce = ScopedShellNonce;
                if (_sqlConnectionString is not { } connection ||
                    (nonce is null && !LegacyReferenceCurrent(connection))) return;
                var displayed = nonce is null ? null : RequireScopedShellCursor();
                bool Current() => !_startupClosed && connection == _sqlConnectionString && nonce == ScopedShellNonce;
                new TagsWindow(connection, nonce, () => LegacyReferenceCurrent(connection),
                    displayed, () => Current() ? ScopedShellCursor : null) { Owner = this }.ShowDialog();
            }, "Layers");
            tags.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null;
            top.Items.Add(tags);
            top.SubmenuOpened += (_, _) => tags.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null;
            var people = Item("Люди и автомобили (для допуска)…", OpenPeopleWorkspace, "Users");
            people.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null;
            top.Items.Add(people);
            top.SubmenuOpened += (_, _) => people.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null;
            top.Items.Add(Item("Журнал изменений…", () => OpenHistory(null), "History"));
            var trash = Item("Корзина (удалённые карточки и документы)…", OpenTrash, "Trash");
            top.Items.Add(trash);
            top.SubmenuOpened += (_, _) => trash.IsEnabled = SqlWritesEnabled || ScopedShellNonce is not null;
            top.Items.Add(new Separator());
            ContextMenuIcons.Set(PtoMenuItem, "File");
            top.Items.Add(PtoMenuItem);
            // Exact Python order, with the C# metal register retained after warehouse.
            foreach (var tool in new[] { LettersMenuItem, MetalWarehouseMenuItem, MetalRegisterMenuItem })
            {
                // Metal register has no Python main-menu counterpart; do not borrow its icon.
                if (ReferenceEquals(tool, MetalRegisterMenuItem)) tool.Icon = null;
                else ContextMenuIcons.Set(tool, "File");
                top.Items.Add(tool);
            }
            void UpdateLettersMenu()
            {
                LettersMenuItem.IsEnabled = SqlWritesEnabled || ScopedShellCursor is not null;
                LettersMenuItem.ToolTip = ScopedShellNonce is not null
                    ? "Письма всех доступных объектов. Только просмотр списка." : null;
            }
            UpdateLettersMenu();
            top.SubmenuOpened += (_, _) =>
            {
                UpdateLettersMenu();
                foreach (var tool in new[] { PtoMenuItem, MetalWarehouseMenuItem, MetalRegisterMenuItem })
                    tool.IsEnabled = SqlWritesEnabled;
            };
            // SQL Server-specific backup information, not Python's SQLite file actions.
            var settings = ContextMenuIcons.Create("Настройки", "Settings");
            settings.Items.Add(PtoModeToggle);
            var fontMenu = new MenuItem { Header = $"Размер шрифта · {Math.Round(_uiSettings.FontScale * 100)} %" };
            foreach (var (title, scale) in FontScaleOptions)
            {
                var option = new MenuItem
                {
                    Header = title,
                    IsCheckable = true,
                    IsChecked = Math.Abs(scale - _uiSettings.FontScale) < 0.000001,
                    Tag = scale,
                };
                // Use the owning menu directly: popup visual/logical ancestry is not
                // a reliable source of the command's intended target.
                option.Click += (_, _) => SelectFontScale(fontMenu, option, scale);
                fontMenu.Items.Add(option);
            }
            // Older or manually configured preferences can contain any scale in
            // the supported range. Show that current value without rounding it to
            // a preset or silently changing the saved preference.
            if (!fontMenu.Items.OfType<MenuItem>().Any(option => option.IsChecked))
            {
                fontMenu.Items.Insert(0, new MenuItem
                {
                    Header = $"Текущий масштаб · {Math.Round(_uiSettings.FontScale * 100, 2)} %",
                    IsCheckable = true,
                    IsChecked = true,
                    IsEnabled = false,
                });
            }
            settings.Items.Add(fontMenu);
            settings.Items.Add(new Separator());
            settings.Items.Add(Item("Сведения о подключении SQL Server", ShowConnectionDetails, local: true));
            settings.Items.Add(Item("Последнее сообщение программы", () =>
                MessageBox.Show(this, StatusText.Text, "Сообщение программы", MessageBoxButton.OK, MessageBoxImage.Information), local: true));
            settings.Items.Add(Item("Обновить", RefreshWorkspaceNavigation, "Refresh", "F5"));
            settings.Items.Add(new Separator());
            settings.Items.Add(Item("Резервные копии SQL Server", ShowServerBackupInfo, local: true));
            settings.Items.Add(Item("Журнал ошибок (для разработчика)", OpenWorkspaceErrorLog, "File", local: true));
            top.Items.Add(settings);
            top.Items.Add(new Separator());
            top.Items.Add(Item("О программе", ShowAbout, local: true));
        }

        PreviewKeyDown += WorkspaceNavigationKeyDown;
    }

    private void ShowConnectionDetails() =>
        MessageBox.Show(this, ConnectionDetailsText(), "Подключение SQL Server",
            MessageBoxButton.OK, MessageBoxImage.Information);

    /// <summary>
    /// Диагностика подключения: технические сервер и база остаются доступны,
    /// но логин, пароль и полная строка подключения не раскрываются.
    /// </summary>
    internal string ConnectionDetailsText()
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(DatabaseLabel.Text))
            lines.Add(DatabaseLabel.Text);
        if (!string.IsNullOrWhiteSpace(_sqlConnectionString))
        {
            try
            {
                var builder = new SqlConnectionStringBuilder(_sqlConnectionString);
                if (!string.IsNullOrWhiteSpace(builder.DataSource))
                    lines.Add("Сервер: " + builder.DataSource);
                if (!string.IsNullOrWhiteSpace(builder.InitialCatalog))
                    lines.Add("База: " + builder.InitialCatalog);
            }
            catch (ArgumentException)
            {
                // Malformed or partially configured string: keep the safe label only.
            }
        }
        if (lines.Count == 0)
            lines.Add("SQL Server · не подключено");
        lines.Add("");
        lines.Add("Логин и пароль не отображаются.");
        lines.Add("Окно только для диагностики; база не изменяется.");
        return string.Join(Environment.NewLine, lines);
    }

    // SQL Server backups belong to the server administrator, never a local file copy.
    private void ShowServerBackupInfo() =>
        MessageBox.Show(this,
            "Резервные копии SQL Server создаются и хранятся на сервере. " +
            "Уточните расписание и каталог у администратора SQL Server. " +
            "Эта команда не создаёт резервную копию и не изменяет базу.",
            "Резервные копии", MessageBoxButton.OK, MessageBoxImage.Information);

    private void SelectFontScale(MenuItem fontMenu, MenuItem selected, double scale)
    {
        if (_startupClosed || !fontMenu.Items.Contains(selected) || !selected.IsEnabled) return;
        // The disabled current-scale indicator is not an available preset.
        foreach (var option in fontMenu.Items.OfType<MenuItem>().ToArray())
        {
            if (option.Tag is not double)
                fontMenu.Items.Remove(option);
            else
                option.IsChecked = ReferenceEquals(option, selected);
        }
        ApplyFontScale(scale);
        fontMenu.Header = $"Размер шрифта · {Math.Round(scale * 100)} %";
        _uiSettings.FontScale = scale;
        _uiSettings.Save();
        StatusText.Text = "Размер шрифта изменён";
    }

    private void WorkspaceNavigationKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || _startupClosed || RefuseReverseCopyOnlyKeyboard(e)) return;
        if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control)
        {
            RunNavigationAction("Найти везде", OpenGlobalSearch);
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            RunNavigationAction("Обновить", RefreshWorkspaceNavigation);
            e.Handled = true;
        }
    }

    private void RunNavigationAction(string title, Action action)
    {
        if (_serverConn is null || _sqlConnectionString is null || _startupClosed) return;
        RunLocalNavigationAction(title, action);
    }

    private void RunLocalNavigationAction(string title, Action action)
    {
        if (_startupClosed) return;
        try { action(); }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OpenGlobalSearch()
    {
        if (_sqlConnectionString is not { } connection) return;
        var route = CaptureDocumentFileRoute(connection);
        if (route is null) return;
        var navigation = _estimateOpenGeneration;
        var mode = CurrentMode;
        var host = PageHost.Content;
        var displayed = route.Cursor;
        bool Current() => WorkspaceNavigationPolicy.CanContinueCommand(navigation, _estimateOpenGeneration,
            connection, _sqlConnectionString, _startupClosed, _ready) &&
            DocumentFileRouteCurrent(route) &&
            (route.Nonce is null || mode == CurrentMode && ReferenceEquals(PageHost.Content, host) &&
                (displayed is null || ScopedShellCursor is { } current &&
                    current.IsCompletedContinuationOf(displayed)));
        if (!Current()) return;
        var dialog = new GlobalSearchWindow(connection, route.Nonce, displayed,
            Current, () => Current() ? ScopedShellCursor : null) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.SelectedResult is not { } hit || !Current()) return;
        if (route.Nonce is not null && dialog.SearchCursor is null) return;
        if (hit.ObjectId is < 1 or > int.MaxValue) return;

        if (hit.Kind == "object" && route.Nonce is null)
        {
            ReloadAndSelect((int)hit.ObjectId);
            return;
        }
        try
        {
            StatusText.Text = "Обновление списка объектов и документов…";
            await ReloadNavigationDataAsync(Current, dialog.SearchCursor);
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (Current()) StatusText.Text = "Не удалось обновить список: " + ex.Message + " · Повторите F5.";
            return;
        }
        if (!Current()) return;
        if (hit.Kind == "object")
        {
            var target = _objects.FirstOrDefault(o => o.Id == hit.ObjectId);
            if (target is not null) SelectObjectFromNavigation(target);
            else StatusText.Text = "Объект больше недоступен";
            return;
        }
        if (hit.Kind == "agreement")
        {
            var target = _objects.FirstOrDefault(o => o.Id == hit.ObjectId && !o.Archived);
            if (target is null || hit.AgreementId is not long legalId || legalId <= 0 ||
                (route.Nonce is null && !SqlWritesEnabled))
            {
                StatusText.Text = "Договор больше недоступен для открытия реквизитов";
                return;
            }
            OpenAgreementCard(target, legalId);
            return;
        }
        if (hit.ContractId is < 1 or > int.MaxValue ||
            _docs.FirstOrDefault(d => d.Id == hit.ContractId) is not { } doc ||
            doc.ObjectId != hit.ObjectId ||
            _objects.FirstOrDefault(o => o.Id == doc.ObjectId) is not { } targetObject)
        {
            StatusText.Text = "Документ больше недоступен";
            return;
        }
        var position = hit.Kind == "position" && hit.PositionId is > 0 and <= int.MaxValue
            ? (int?)hit.PositionId : null;
        // OpenEstimate focuses the attached editor immediately on a same-ID hit.
        // Do not hand it a position from a document whose native identity changed.
        if (route.Nonce is not null && position is not null && _openDocumentId == doc.Id &&
            PageHost.Content is EstimateView editor && editor.ScopedNonce == route.Nonce &&
            !editor.MatchesDocumentIdentity(doc))
        {
            StatusText.Text = "Документ изменился. Обновите список и повторите поиск.";
            return;
        }
        var acceptedGeneration = _navigationDataGeneration;
        var acceptedCursor = route.Nonce is null ? null : ScopedShellCursor;
        var targetMode = WorkspaceNavigationPolicy.ForDocument(targetObject.Archived || doc.IsKpArchived, doc.Kind);
        // Tree selection/expansion can invoke synchronous callbacks. An equal
        // document ID or a newer cursor is not the snapshot accepted above.
        bool AcceptedHitCurrent(NavigationMode expectedMode) => route.Nonce is null ||
            DocumentFileRouteCurrent(route) && _ready && expectedMode == CurrentMode &&
            ReferenceEquals(PageHost.Content, host) && acceptedGeneration == _navigationDataGeneration &&
            acceptedCursor is not null && ScopedShellCursor is { } current &&
            current.Version == acceptedCursor.Version && current.IsCompletedContinuationOf(acceptedCursor) &&
            _docs.Any(row => ReferenceEquals(row, doc)) &&
            _objects.Any(row => ReferenceEquals(row, targetObject));

        if (!AcceptedHitCurrent(mode)) return;
        ObjectSearch.Clear();
        if (!AcceptedHitCurrent(mode)) return;
        SynchronizeNavigation(doc, rebuildTree: true);
        if (!AcceptedHitCurrent(targetMode)) return;
        OpenEstimate(doc.Id, position);
    }

    // Manual F5 reads on its own guarded SQL connection. Keep the existing
    // synchronous post-write reload path, and never publish an obsolete result.
    private async void RefreshWorkspaceNavigation()
    {
        if (_emptyKpTrashBusy) { ShowKpTrashBusyOnRefresh(); return; }
        if (_emptyKpTrashPending is not null) { await RecoverEmptyKpTrashAsync(); return; }
        if (HasKpApplicationToSettle) { await RecoverKpApplicationAsync(); return; }
        if (HasLegalTransferToSettle) { await RecoverOwnedLegalTransferAsync(); return; }
        if (HasKpCopyToSettle) { await RecoverOwnedKpCopyAsync(); return; }
        if (_objectArchiveBusy) return;
        if (_objectArchivePending is not null) { await RecoverOwnedObjectArchiveAsync(); return; }
        if (_kpArchiveBusy || _shellTrashBusy) return;
        if (_kpArchivePending is not null)
        {
            await RecoverOwnedKpArchiveAsync();
            return;
        }
        if (_shellTrashPending is not null)
        {
            if (ScopedShellNonce is { } recoveryNonce)
                await OpenOwnedShellTrashAsync(recoveryNonce);
            else StatusText.Text = "Сначала вернитесь к исходному подключению S-01 и сверьте операцию корзины.";
            return;
        }
        if (!_ready || _startupClosed || _navigationRefreshInProgress ||
            _serverConn is null || _sqlConnectionString is not { } connection) return;
        if (ObjectRenameBox.Visibility == Visibility.Visible)
        {
            StatusText.Text = "Завершите переименование объекта перед обновлением.";
            return;
        }

        _navigationRefreshInProgress = true;
        using var cancellation = new CancellationTokenSource();
        _navigationRefreshCancellation = cancellation;
        var token = cancellation.Token;
        using var operationTiming = StartupTrace.BeginOperation();
        var navigationGeneration = _estimateOpenGeneration;
        var dataGeneration = _navigationDataGeneration;
        var selected = CommandObject()?.Id;
        var nonce = ScopedShellNonce;
        bool IsCurrent() => !token.IsCancellationRequested && !_startupClosed && _ready &&
            navigationGeneration == _estimateOpenGeneration &&
            dataGeneration == _navigationDataGeneration &&
            connection == _sqlConnectionString && nonce == ScopedShellNonce;

        const string loading = "Обновление списка объектов и документов…";
        StatusText.Text = loading;
        try
        {
            (List<ObjectRow> Objects, List<DocRow> Documents, SqlWriteFeedCursor? Cursor) loaded = nonce is not null
                ? await Workspace.ReadOwnedNavigationAsync(connection, nonce, token, RequireScopedShellCursor())
                : await Task.Run(() =>
            {
                StartupTrace.Mark("main_navigation_refresh_begin");
                using var timing = StartupTrace.MeasureElapsed("navigation_refresh_sql_open");
                using var read = SqlServerDatabase.OpenAsync(connection, token).GetAwaiter().GetResult();
                timing?.Dispose();
                var result = Workspace.ReadConsistentNavigation(read, token);
                StartupTrace.Mark("main_navigation_refresh_end");
                return (result.Objects, result.Documents, Cursor: (SqlWriteFeedCursor?)null);
            }, token);

            if (!IsCurrent())
            {
                if (!_startupClosed && StatusText.Text == loading)
                    StatusText.Text = "Обновление списка отменено: нажмите F5 повторно.";
                return;
            }
            if (!IsEnabled || !RootLayout.IsEnabled ||
                System.Windows.Interop.ComponentDispatcher.IsThreadModal ||
                ObjectRenameBox.Visibility == Visibility.Visible)
            {
                StatusText.Text = "Завершите текущую операцию и повторите F5.";
                return;
            }

            // Validate the active editor against the unpublished snapshot. If it
            // cannot be detached, keep both the visible rows and the feed cursor.
            var editing = PageHost.Content as EstimateView;
            var candidate = editing is not null && _openDocumentId is not null
                ? loaded.Documents.FirstOrDefault(d => d.Id == _openDocumentId)
                : null;
            var doc = candidate is not null && loaded.Objects.Any(o => o.Id == candidate.ObjectId)
                ? candidate : null;
            if (editing is not null && _openDocumentId is not null && !editing.CanTransferDocument &&
                (doc is null || !editing.MatchesDocumentIdentity(doc)))
            {
                StatusText.Text = doc is null
                    ? "Документ изменён или удалён. Завершите редактирование и повторите F5."
                    : "Документ изменился. Дождитесь сверки и повторите F5.";
                return;
            }

            if (nonce is not null) RetainScopedNavigationCursor(loaded.Cursor);
            var changed = ApplyNavigationData(loaded.Objects, loaded.Documents);
            if (PageHost.Content is ArchivedKpPreview preview && _openDocumentId == preview.Document.Id)
            {
                if (!IsCurrent()) return;
                var current = loaded.Documents.FirstOrDefault(row => MatchesArchivedKpPreview(row, preview.Document));
                if (current is not null && loaded.Objects.Any(o => o.Id == current.ObjectId))
                {
                    StatusText.Text = $"Архив КП · {current.Title}";
                    await ShowArchivedKpAsync(current, rebuildTree: changed);
                }
                else
                {
                    if (changed) RefreshNavigation();
                    if (!IsCurrent() || !ReferenceEquals(PageHost.Content, preview)) return;
                    ShowEmptyPage();
                    StatusText.Text = "Архивное КП изменилось или больше не доступно в этой папке.";
                }
                return;
            }
            if (editing is { } estimate && doc is not null)
            {
                if (!estimate.MatchesDocumentIdentity(doc))
                {
                    // Same ID and mode: reopening alone would keep the materialized node under the old object.
                    if (nonce is not null && estimate.ScopedNonce == nonce && CurrentMode == NavigationMode.Kp &&
                        doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
                        loaded.Objects.Any(o => o.Id == doc.ObjectId && !o.Archived) &&
                        _documentNodes.TryGetValue(doc.Id, out var oldNode) && oldNode.Tag is DocRow shown &&
                        shown.ObjectId != doc.ObjectId && estimate.MatchesDocumentIdentity(doc with { ObjectId = shown.ObjectId }))
                    {
                        bool MoveCurrent() => IsCurrent() && _openDocumentId == doc.Id &&
                            ReferenceEquals(estimate, PageHost.Content) &&
                            loaded.Cursor?.IsCompletedContinuationOf(ScopedShellCursor) == true && CanLeaveScopedEstimate();
                        if (!MoveCurrent()) return;
                        RefreshNavigation();
                        if (!MoveCurrent()) return; // A synchronous tree callback may have changed the visit or started an edit.
                    }
                    _estimateCache.Remove(doc.Id);
                    _estimateCacheOrder.Remove(doc.Id);
                    _openDocumentId = null;
                    OpenEstimate(doc.Id);
                    return;
                }
                var kpFloor = nonce is not null && estimate.ScopedNonce == nonce &&
                    doc is { Kind: "kp", IsStage: false, StageRest: false } ? loaded.Cursor : null;
                if (kpFloor is not null) estimate.RetainScopedEstimateReadFloor(kpFloor);
                if (changed) SynchronizeNavigation(doc, rebuildTree: true);
                if (kpFloor is not null && (!IsCurrent() || !ReferenceEquals(estimate, PageHost.Content))) return;
                estimate.RequestRefresh();
                StatusText.Text = $"{doc.Title}  ·  список объектов и документов обновлён";
                return;
            }
            if (selected is int id && _objects.FirstOrDefault(x => x.Id == id) is { } obj)
            {
                SelectObjectFromNavigation(obj, preserveSearch: true, rebuildTree: changed);
                return;
            }
            if (changed) RefreshNavigation();
            if (ReferenceEquals(PageHost.Content, _directorView) && _directorView is not null)
                _directorView.RequestRefresh();
            else
                ShowEmptyPage();
            StatusText.Text = "Данные объектов и документов обновлены из SQL Server";
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            if (!_startupClosed && StatusText.Text == loading)
                StatusText.Text = "Обновление списка отменено: нажмите F5 повторно.";
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (IsCurrent())
                StatusText.Text = "Не удалось обновить список: " + ex.Message + " · Повторите F5.";
        }
        finally
        {
            if (ReferenceEquals(_navigationRefreshCancellation, cancellation)) _navigationRefreshCancellation = null;
            _navigationRefreshInProgress = false;
        }
    }

    // Post-write refresh runs the same guarded, revision-fenced read as the
    // manual F5, on a worker thread with its own SQL connection. The heavy
    // totals and metadata batch never executes on the UI thread; the
    // navigation generation still invalidates a stale manual F5 snapshot.
    private async Task ReloadNavigationDataAsync(Func<bool>? contextCurrent = null, SqlWriteFeedCursor? displayed = null)
    {
        var generation = ++_navigationDataGeneration;
        CancelNavigationRefresh();
        var connection = _sqlConnectionString
            ?? throw new InvalidOperationException("Нет открытого подключения к SQL Server.");
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var nonce = ScopedShellNonce;
        if (nonce is not null)
        {
            var shell = RequireScopedShellCursor();
            if (displayed is null || shell.IsCompletedContinuationOf(displayed)) displayed = shell;
            else if (!displayed.IsCompletedContinuationOf(shell))
                throw new SqlWriteDependencyException("Изменилось поколение протокола навигации S-01.");
        }
        (List<ObjectRow> Objects, List<DocRow> Documents, SqlWriteFeedCursor? Cursor) loaded = nonce is not null
            ? await Workspace.ReadOwnedNavigationAsync(connection, nonce, token, displayed)
            : await Task.Run(() =>
            {
                using var read = SqlServerDatabase.OpenAsync(connection, token).GetAwaiter().GetResult();
                var result = Workspace.ReadConsistentNavigation(read, token);
                return (result.Objects, result.Documents, Cursor: (SqlWriteFeedCursor?)null);
            }, token).ConfigureAwait(true);
        if (_startupClosed) return;
        if (contextCurrent?.Invoke() == false || nonce != ScopedShellNonce || !WorkspaceNavigationPolicy.CanPublishData(generation, _navigationDataGeneration,
                connection, _sqlConnectionString, _startupClosed))
            throw new OperationCanceledException("Обновление списка устарело. Повторите F5.");
        if (nonce is not null) RetainScopedNavigationCursor(loaded.Cursor);
        ApplyNavigationData(loaded.Objects, loaded.Documents);
    }

    // Fire-and-forget post-write refresh; failures never crash the caller.
    private async Task ReloadNavigationAfterWriteAsync(bool rebuildTree)
    {
        try
        {
            await ReloadNavigationDataAsync();
            if (rebuildTree) RefreshNavigation();
        }
        catch (Exception ex) { LogError(ex); }
    }

    private async void ReloadAndSelect(int objectId)
    {
        if (_sqlConnectionString is not { } connection || !CanLeaveScopedEstimate()) return;
        var navigation = _estimateOpenGeneration;
        var nonce = ScopedShellNonce;
        bool Current() => nonce == ScopedShellNonce && WorkspaceNavigationPolicy.CanContinueCommand(navigation, _estimateOpenGeneration,
            connection, _sqlConnectionString, _startupClosed, _ready);
        // A write can be accepted while navigation loads. Keep its original
        // editor and navigation basis available for the existing reconciliation.
        bool CanPublishSelection() => Current() && CanLeaveScopedEstimate();
        try
        {
            await ReloadNavigationDataAsync(CanPublishSelection);
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (CanPublishSelection()) StatusText.Text = "Не удалось обновить список: " + ex.Message + " · Повторите F5.";
            return;
        }
        if (!Current()) return;
        if (!CanLeaveScopedEstimate()) return;
        if (_objects.FirstOrDefault(o => o.Id == objectId) is not { } obj)
        {
            RefreshNavigation();
            if (nonce is not null && !CanPublishSelection()) return;
            ShowEmptyPage();
            StatusText.Text = "Объект больше недоступен";
            return;
        }
        SelectObjectFromNavigation(obj);
    }

    private bool ApplyNavigationData(List<ObjectRow> objects, List<DocRow> documents)
    {
        if (_objects.SequenceEqual(objects) && _docs.SequenceEqual(documents)) return false;
        _objects.Clear(); _objects.AddRange(objects);
        _docs.Clear(); _docs.AddRange(documents);
        return true;
    }

    private void SelectObjectFromNavigation(ObjectRow obj, bool preserveSearch = false, bool rebuildTree = true,
        Workspace.ScopedObjectNavigation? scopedNavigation = null)
    {
        var objectDocs = _docs.Where(d => d.ObjectId == obj.Id).ToArray();
        var active = objectDocs.Where(d => !d.IsKpArchived).ToArray();
        var archiveOnly = objectDocs.Any(d => d.IsKpArchived) &&
            (CurrentMode == NavigationMode.Archive || active.Length == 0);
        var mode = scopedNavigation?.CardMode ?? WorkspaceNavigationPolicy.ForObject(obj.Archived || archiveOnly, CurrentMode,
            active.Select(d => d.Kind), obj.EmptyMode);
        _ready = false;
        (mode == NavigationMode.Archive ? ArchiveMode : mode == NavigationMode.Kp ? KpMode : ContractsMode).IsChecked = true;
        if (!preserveSearch) ObjectSearch.Clear();
        _ready = true;
        RememberNavigationMode();
        rebuildTree |= _shownMode != mode;
        if (rebuildTree) RefreshNavigation();
        if (_objectNodes.TryGetValue(obj.Id, out var node) && (rebuildTree || !node.IsSelected))
        {
            if (ItemsControl.ItemsControlFromItemContainer(node) is TreeViewItem year) year.IsExpanded = true;
            _syncingNavigation = true;
            try { node.IsSelected = true; }
            finally { _syncingNavigation = false; }
            if (node.Visibility == Visibility.Visible) node.BringIntoView();
        }
        if (scopedNavigation is not null) ShowObject(obj, scopedNavigation);
        else ShowObject(obj);
    }

    private void OpenWorkspaceErrorLog()
    {
        new ErrorJournalWindow(this).ShowDialog();
    }
}
