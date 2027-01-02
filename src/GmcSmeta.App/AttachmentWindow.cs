using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using PdfSharp.Pdf.IO;
using Microsoft.Win32;

namespace GmcSmeta.App;

/// <summary>Строка вложения договора (таблица attachments).</summary>
public sealed class AttachmentRow
{
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public string AddedBy { get; init; } = "";
    public DateTime AddedAt { get; init; }
    public string Note { get; init; } = "";
    public string Role { get; init; } = "";
    public bool IsPrimary { get; init; }
    public string SignedText => Role != "signed_contract" ? "" : IsPrimary ? "Основной PDF" : "Подписанный PDF";
    public string SizeText => Size < 1024 ? $"{Size} Б" :
        Size < 1024 * 1024 ? $"{Size / 1024.0:0.0} КБ" : $"{Size / (1024.0 * 1024.0):0.00} МБ";
    public string AddedAtText => AddedAt == DateTime.MinValue ? "" :
        AddedAt.ToString("dd.MM.yyyy HH:mm");
}

/// <summary>
/// Вложения договора (attach_dialog.py): список, добавление файлов, открытие, удаление.
/// Новые файлы сохраняются в отдельной общей папке Pilot; старые пути не мигрируются автоматически.
/// </summary>
public sealed class AttachmentWindow : Window
{
    private readonly string _connectionString;
    private readonly long _contractId;
    private readonly bool _signedOnly;
    private readonly bool _pinnedReadOnly;
    private bool _loading;
    private bool _closed;
    private bool _allowCloseDuringRead;
    private bool _ownerRevoked;
    private long? _openedObjectId;
    private CancellationTokenSource? _readCancellation;
    private CancellationTokenSource? _openCancellation;
    private long _selectionGeneration;
    // Accessed only from the owning WPF dispatcher; one direct-open request per window.
    private static readonly HashSet<Window> DirectOpenOwners = new();
    private readonly string? _scopedNonce;
    private readonly Func<bool>? _legacyAdmission;
    private readonly Func<bool>? _readAdmission;
    private readonly SqlWriteFeedCursor? _scopedLaunchCursor;
    private readonly Func<SqlWriteFeedCursor?>? _scopedReadFloor;
    private SqlServerAttachments.ScopedSnapshot? _scopedBasis;
    private SqlWriteFeedCursor? _scopedObservedCursor;
    private readonly Guid _writeSession = Guid.NewGuid();
    private readonly OrderedWriteGate _writeOrder = new();
    private sealed record PendingAttachmentWrite(SqlWritePreparedCommand Command, SqlServerAttachments.NewFile[] Files,
        AttachmentReadbackOwner Owner, SqlWriteExecutionResult? Result = null);
    private PendingAttachmentWrite? _pendingWrite;
    private sealed class AttachmentFencedCopiesRetainedException(string message) : InvalidOperationException(message) { }
    private string _revision = "";
    private string _objectFolder = "";
    private bool _archived = true;
    private readonly List<(Button Button, Func<bool> Available)> _commands = new();
    // A readable owner is independent of permission to mutate it.
    private bool ReadOwnerCurrent => !_closed && !_ownerRevoked && (_readAdmission?.Invoke() ?? true);
    private bool SingleCurrentAttachment(AttachmentRow row) =>
        _grid.SelectedItems.Count == 1 && ReferenceEquals(_grid.SelectedItem, row) && _rows.Contains(row) &&
        GridSelectionScope.IsCurrentRow(_grid, row);
    private bool CanOpenSelected => ReadOwnerCurrent && !_loading && _pendingWrite is null &&
        (_scopedNonce is null || _scopedBasis is not null) &&
        _grid.SelectedItem is AttachmentRow row && SingleCurrentAttachment(row);
    private bool LegacyAdmissionCurrent => _scopedNonce is null && !_closed && !_ownerRevoked &&
        (_legacyAdmission?.Invoke() ?? MainWindow.LegacyServiceAdmissionCurrent(this, _connectionString));
    private bool CanWriteLegacy => LegacyAdmissionCurrent && !_loading && !string.IsNullOrWhiteSpace(_revision) &&
        SqlSchemaCompatibility.IsWritablePilot(new SqlConnectionStringBuilder(_connectionString).InitialCatalog,
            new SqlConnectionStringBuilder(_connectionString).DataSource);
    // A readable owner alone cannot authorize a write, but its revocation
    // invalidates both mutation paths, including a background pre-queue handoff.
    private bool MutationOwnerCurrent => !_pinnedReadOnly && ReadOwnerCurrent && !_archived;
    private bool CanWrite => MutationOwnerCurrent && (_scopedNonce is null ? CanWriteLegacy :
        !_loading && _scopedBasis is not null && _pendingWrite is null);
    private IReadOnlyList<AttachmentRow> _rows = Array.Empty<AttachmentRow>();
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
        CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Extended,
        SelectionUnit = DataGridSelectionUnit.FullRow, MinRowHeight = 27, AlternationCount = 0,
        HeadersVisibility = DataGridHeadersVisibility.Column,
    };

    public AttachmentWindow(string connectionString, long contractId, string contractTitle, bool signedOnly = false)
        : this(connectionString, contractId, contractTitle, signedOnly, null) { }

    internal AttachmentWindow(string connectionString, long contractId, string contractTitle, bool signedOnly,
        string? ownedSchema32Nonce, long? expectedObjectId = null, SqlWriteFeedCursor? displayed = null,
        Func<bool>? legacyAdmission = null, bool pinnedReadOnly = false, Func<bool>? readAdmission = null,
        Func<SqlWriteFeedCursor?>? scopedReadFloor = null)
    {
        if (ownedSchema32Nonce is not null)
            SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, ownedSchema32Nonce);
        _scopedNonce = ownedSchema32Nonce;
        _legacyAdmission = legacyAdmission;
        _readAdmission = readAdmission;
        _scopedLaunchCursor = displayed;
        _scopedReadFloor = scopedReadFloor;
        _openedObjectId = expectedObjectId;
        _connectionString = connectionString;
        _contractId = contractId;
        _signedOnly = signedOnly;
        _pinnedReadOnly = pinnedReadOnly;
        Title = signedOnly ? $"Подписанные PDF: {contractTitle}" : $"Файлы документа: {contractTitle}";
        if (_pinnedReadOnly) Title += " (только просмотр)";
        Width = 980; Height = 560;
        MinWidth = 560; MinHeight = 360; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = System.Windows.Media.Brushes.White;

        WorkspaceWindowUi.ApplyChrome(this);
        WorkspaceWindowUi.StyleTable(_grid);
        _grid.Columns.Add(new DataGridTextColumn { Header = "Файл", Binding = new System.Windows.Data.Binding(nameof(AttachmentRow.Name)), Width = new DataGridLength(2, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Размер", Binding = new System.Windows.Data.Binding(nameof(AttachmentRow.SizeText)), Width = 90 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Кто добавил", Binding = new System.Windows.Data.Binding(nameof(AttachmentRow.AddedBy)), Width = 120 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Когда", Binding = new System.Windows.Data.Binding(nameof(AttachmentRow.AddedAtText)), Width = 130 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Отметка", Binding = new System.Windows.Data.Binding(nameof(AttachmentRow.SignedText)), Width = 145 });
        foreach (var column in _grid.Columns.OfType<DataGridTextColumn>())
            WorkspaceWindowUi.StyleColumn(column, Equals(column.Header, "Размер") ? TextAlignment.Right : TextAlignment.Left);
        TableColumnMenu.SetKey(_grid, "attachments");
        _grid.ItemsSource = _rows;
        _grid.ContextMenu = new ContextMenu();
        _grid.ContextMenuOpening += AttachmentMenu_Opening;
        _grid.MouseDoubleClick += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(_grid, source) is DataGridRow row &&
                ReferenceEquals(row.Item, _grid.SelectedItem))
                await OpenSelectedAsync();
        };

        var root = new DockPanel { Margin = LayoutSpacing.Get("LayoutFormDialogMargin") };
        Content = root;
        var heading = WorkspaceWindowUi.Heading(Title);
        DockPanel.SetDock(heading, Dock.Top); root.Children.Add(heading);
        var hint = new TextBlock { Text = "Файлы относятся только к выбранному сметному документу (приложению, ДС или КП), а не ко всему договору. Новые файлы — в общей UNC-папке (отдельный каталог тестовой базы). Отметка PDF не проверяет электронную подпись. Старые относительные пути требуют переноса. Удаление из списка не удаляет файл.", TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutFormGroupSeparatorGap") };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "UiMutedTextBrush");
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);

        var footer = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutCompactFooterGap") };
        var add = new Button { Content = "Добавить файл…", Width = 110, Height = 30, Margin = LayoutSpacing.Get("LayoutHeaderActionGap") };
        add.Click += (_, _) => AddFiles();
        var open = new Button { Content = "Открыть", Width = 100, Height = 30, Margin = LayoutSpacing.Get("LayoutHeaderActionGap") };
        open.Click += async (_, _) => await OpenSelectedAsync();
        var del = new Button { Content = "Убрать из списка", Width = 100, Height = 30, Margin = LayoutSpacing.Get("LayoutHeaderActionGap") };
        del.Click += (_, _) => DeleteSelected();
        var close = new Button { Content = "Закрыть", Width = 100, Height = 30, IsCancel = true };
        close.Click += (_, _) => DialogResult = true;
        footer.Children.Add(add);
        footer.Children.Add(open);
        if (_signedOnly)
        {
            var existing = new Button { Content = "Из прикреплённых…", Padding = LayoutSpacing.Get("LayoutCompactAttachmentPadding"), Margin = LayoutSpacing.Get("LayoutHeaderActionGap") };
            existing.Click += async (_, _) =>
            {
                if (!CanOpenExisting(out var floor)) { if (!_closed) UpdateCommands(); return; }
                new AttachmentWindow(_connectionString, _contractId, Title, false, _scopedNonce, _openedObjectId,
                    floor, () => LegacyAdmissionCurrent, pinnedReadOnly: _pinnedReadOnly, readAdmission: () => ReadOwnerCurrent,
                    scopedReadFloor: _scopedReadFloor)
                    { Owner = this }.ShowDialog();
                if (ReadOwnerCurrent) await ReloadAsync(allowClose: true);
                else if (!_closed) UpdateCommands();
            };
            _commands.Add((existing, () => CanOpenExisting(out _)));
            footer.Children.Add(existing);
        }
        else footer.Children.Add(del);
        if (_scopedNonce is not null)
        {
            var recover = new Button { Content = "Сверить запись…" };
            WorkspaceWindowUi.StyleButton(recover);
            recover.Click += async (_, _) => await RecoverAttachmentWriteAsync();
            footer.Children.Add(recover);
            _commands.Add((recover, () => !_loading && _pendingWrite is not null));
        }
        footer.Children.Add(close);
        void StyleButton(Button button, string icon, bool primary = false)
        {
            button.Style = (Style)FindResource(primary ? "PythonToolbarPrimary" : "PythonToolbarButton");
            button.ContentTemplate = (DataTemplate)FindResource("IconLabel" + icon);
            button.Width = double.NaN;
            button.Height = double.NaN;
            button.Margin = LayoutSpacing.Get("LayoutCompactToolbarItemGap");
        }
        StyleButton(add, "Plus", primary: true);
        StyleButton(open, "File");
        StyleButton(del, "Trash");
        WorkspaceWindowUi.StyleButton(close);
        _commands.Add((add, () => CanWrite));
        _commands.Add((open, () => CanOpenSelected));
        _commands.Add((del, () => CanWrite && !_signedOnly && _grid.SelectedItems.Count > 0));
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

        var roleBar = new WrapPanel { Margin = LayoutSpacing.Get("LayoutCompactSectionGap") };
        void AddRole(string label, string icon, bool signed, bool primary)
        {
            var button = new Button { Content = label };
            StyleButton(button, icon);
            bool Eligible() => _grid.SelectedItem is AttachmentRow row && CanChangeRole(row, signed, primary);
            _commands.Add((button, Eligible));
            button.Click += async (_, _) =>
            {
                if (Eligible() && _grid.SelectedItem is AttachmentRow row)
                    await ChangeRoleAsync(row, signed, primary, _revision);
            };
            roleBar.Children.Add(button);
        }
        AddRole("Отметить как подписанный PDF", "Check", true, false);
        AddRole("Сделать основным PDF", "File", true, true);
        AddRole("Снять отметку", "X", false, false);
        DockPanel.SetDock(roleBar, Dock.Top); root.Children.Add(roleBar);
        _grid.SelectionChanged += (_, _) =>
        {
            // Even A → B → A invalidates a delayed menu, confirmation, or file-open request.
            _selectionGeneration++;
            _openCancellation?.Cancel();
            UpdateCommands();
        };
        UpdateCommands();

        DockPanel.SetDock(_grid, Dock.Top);
        root.Children.Add(_grid);

        if (_scopedNonce is not null)
            ReferenceWindowOperation.ProtectOwnerCloseWhile(this,
                () => _pendingWrite is not null || _loading && !_allowCloseDuringRead);
        Loaded += async (_, _) => await ReloadAsync(allowClose: true);
        Closing += (_, e) =>
        {
            if (_loading && !_allowCloseDuringRead) e.Cancel = true;
            if (_pendingWrite is not null) e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _readCancellation?.Cancel();
            _openCancellation?.Cancel();
        };
    }

    // The shell's accepted watermark can advance while a modal is reading.
    // A revoked callback (null) is not permission to fall back to launch evidence.
    private SqlWriteFeedCursor? LiveReadFloor() =>
        _scopedReadFloor is null ? _scopedLaunchCursor : _scopedReadFloor();

    private SqlWriteFeedCursor RequireOwnedReadFloor(SqlWriteFeedCursor? basis)
    {
        if (!ReadOwnerCurrent || LiveReadFloor() is not { IsPartial: false } live)
            throw new SqlWriteDependencyException("Контекст вложений изменился. Откройте список заново.");
        return SqlFeedSnapshot.RequireRecoveryBasis(basis, live)!;
    }

    private bool CoversLiveReadFloor(SqlWriteFeedCursor? cursor) =>
        _scopedNonce is null || cursor?.IsCompletedContinuationOf(LiveReadFloor()) == true;

    // Reading the full attachment list is independent of permission to
    // change it. Paint and dispatch use the same admitted owner/floor.
    private bool CanOpenExisting(out SqlWriteFeedCursor? floor)
    {
        floor = null;
        if (!ReadOwnerCurrent || _loading || _pendingWrite is not null) return false;
        if (_scopedNonce is null) return true;
        if (_openedObjectId is not > 0 ||
            _scopedBasis is { } basis && (basis.ObjectId != _openedObjectId || basis.ContractId != _contractId))
            return false;
        try
        {
            // A failed refresh can clear the basis, not the last accepted
            // observation. Never reopen the child on an older generation.
            floor = SqlFeedSnapshot.RequireRecoveryBasis(_scopedLaunchCursor, _scopedObservedCursor);
            floor = SqlFeedSnapshot.RequireRecoveryBasis(floor, _scopedBasis?.Cursor);
            floor = RequireOwnedReadFloor(floor);
            return true;
        }
        catch (SqlWriteDependencyException)
        {
            floor = null;
            return false;
        }
    }

    private void UpdateCommands()
    {
        foreach (var command in _commands) command.Button.IsEnabled = command.Available();
    }

    private async Task ReloadAsync(bool allowClose = false)
    {
        if (_closed || _ownerRevoked || _readCancellation is not null) return;
        var pending = _pendingWrite;
        if (pending is { Result: null })
        {
            // Unknown outcome: retain the displayed original and allow only
            // journal recovery. Do not query or publish a substitute baseline.
            _loading = false;
            UpdateCommands();
            return;
        }
        using var cancellation = new CancellationTokenSource();
        _readCancellation = cancellation;
        var token = cancellation.Token;
        _loading = true;
        _allowCloseDuringRead = allowClose;
        _revision = "";
        var previousCursor = _scopedBasis?.Cursor;
        _scopedBasis = null;
        _objectFolder = "";
        _archived = true;
        UpdateCommands();
        try
        {
            // Skip a stale legacy list read; its ordinary error path clears the display
            // without revoking a temporarily unavailable owner or settling any receipt.
            if (_scopedNonce is null && pending is null && !ReadOwnerCurrent)
                throw new SqlWriteDependencyException("Снимок вложений устарел. Откройте список заново.");
            // A failed ordinary refresh revokes the writable basis, not the last accepted cursor.
            // Confirmed receipt recovery keeps its existing launch/history classification.
            var readFloor = _scopedNonce is not null && pending is null
                ? RequireOwnedReadFloor(SqlFeedSnapshot.RequireRecoveryBasis(_scopedLaunchCursor, _scopedObservedCursor))
                : _scopedLaunchCursor;
            var snapshot = await Task.Run(async () =>
            {
                SqlServerAttachments.ScopedSnapshot? scoped = _scopedNonce is { } nonce
                    ? pending is { Command.Adapter: SqlAttachmentRegisterCommand registration, Result: { } confirmed }
                        ? await SqlServerAttachments.CaptureOwnedSchema32Async(_connectionString, nonce, _contractId,
                            token, _scopedLaunchCursor, (registration, confirmed), inspectAbsentOwner: true)
                        : pending is { Command.Adapter: SqlAttachmentMetadataCommand { IsDelete: true } deletion, Result: { } deleted }
                            ? await SqlServerAttachments.CaptureOwnedSchema32Async(_connectionString, nonce, _contractId,
                                token, _scopedLaunchCursor, deletion: (deletion, deleted), inspectAbsentOwner: true)
                            : await SqlServerAttachments.CaptureOwnedSchema32Async(_connectionString, nonce, _contractId, token, readFloor,
                                inspectAbsentOwner: pending is { Result: not null })
                    : null;
                var data = scoped is null ? SqlServerAttachments.Read(_connectionString, _contractId, token) : null;
                var entries = scoped?.Entries ?? data!.Entries;
                var rows = new List<AttachmentRow>(entries.Count);
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    if (!_signedOnly || entry.Role == "signed_contract") rows.Add(ToRow(entry));
                }
                return (Rows: rows.AsReadOnly(), Folder: scoped?.Folder ?? data!.Folder,
                    Revision: data?.Revision ?? "", Archived: scoped?.Archived ?? data!.Archived, Scoped: scoped);
            }, token);
            if (_closed || token.IsCancellationRequested) return;
            if (_scopedNonce is not null && pending is null &&
                (snapshot.Scoped?.Cursor is not { IsPartial: false } currentCursor ||
                    readFloor is not null && !currentCursor.IsCompletedContinuationOf(readFloor)))
                throw new SqlWriteDependencyException("Снимок вложений устарел. Откройте список заново.");
            // A confirmed old receipt cannot certify a different journal
            // generation, but it must not prevent a fresh standalone list.
            var relation = AttachmentReadbackOwner.Relation.SameHistory;
            if (pending is not null)
            {
                var current = snapshot.Scoped ?? throw new InvalidOperationException("Нет полного снимка вложений.");
                relation = pending.Owner.Classify(current.ContractId, current.ObjectId, current.Cursor);
                if (relation == AttachmentReadbackOwner.Relation.OtherOwner)
                {
                    // SQL already confirmed the old intent. Do not publish a
                    // replacement object into the still-open original window.
                    SqlWriteReceipt.RequireConfirmed(_writeSession, pending.Command.Intent, pending.Result!);
                    RevokeAttachmentOwner();
                    _pendingWrite = null;
                    MessageBox.Show(this, "Запись подтверждена для прежнего объекта. Закройте окно и откройте нужный объект заново. Повторная запись не выполнялась." +
                        RetainedAttachmentPaths(pending), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            if (snapshot.Scoped is { } scopedOwner)
            {
                if (scopedOwner.ContractId != _contractId ||
                    (_openedObjectId is long expected && expected != scopedOwner.ObjectId))
                {
                    RevokeAttachmentOwner();
                    MessageBox.Show(this, "Владелец списка изменился. Откройте нужный объект заново.",
                        Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _openedObjectId ??= scopedOwner.ObjectId;
            }
            var pendingContinuation = relation == AttachmentReadbackOwner.Relation.SameHistory;
            var matches = pending is null || pendingContinuation && RequirePendingReadback(pending, snapshot.Scoped!);
            bool RejectStalePublication()
            {
                if (ReadOwnerCurrent && CoversLiveReadFloor(snapshot.Scoped?.Cursor)) return false;
                if (pending is null)
                    throw new SqlWriteDependencyException("Снимок вложений устарел. Откройте список заново.");
                // A stale display does not revoke a confirmed own operation.
                // Keep its files and settle its receipt, without painting the old list.
                SqlWriteReceipt.RequireConfirmed(_writeSession, pending.Command.Intent, pending.Result!);
                _pendingWrite = null;
                _rows = Array.Empty<AttachmentRow>();
                _grid.ItemsSource = _rows;
                MessageBox.Show(this, "Запись подтверждена SQL. Контекст списка изменился; откройте его заново. Повторная запись не выполнялась." +
                    RetainedAttachmentPaths(pending), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return true;
            }
            if (RejectStalePublication()) return;
            var selectionContinuation = _scopedNonce is null ||
                snapshot.Scoped?.Cursor.IsCompletedContinuationOf(previousCursor) == true;
            var selected = selectionContinuation ? (_grid.SelectedItem as AttachmentRow)?.Id : null;
            _rows = snapshot.Rows;
            _grid.ItemsSource = _rows;
            _grid.SelectedItem = _rows.FirstOrDefault(row => row.Id == selected);
            if (RejectStalePublication()) return;
            _objectFolder = snapshot.Folder;
            _archived = snapshot.Archived;
            _revision = snapshot.Revision;
            _scopedBasis = snapshot.Scoped;
            _scopedObservedCursor = snapshot.Scoped?.Cursor;
            if (pending?.Result is not null) _pendingWrite = null;
            if (!pendingContinuation)
                MessageBox.Show(this, "Операция подтверждена в прежней истории SQL. Загружен текущий список; не повторяйте запись автоматически." +
                    RetainedAttachmentPaths(pending!),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (!matches)
                MessageBox.Show(this, "Запись подтверждена журналом SQL. Точное совпадение текущего списка с результатом записи не подтверждено. Повторная запись не выполнялась." +
                    RetainedAttachmentPaths(pending!),
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (SqlServerAttachments.ConfirmedOwnerUnavailable unavailable) when
            (pending is { Result: not null } && unavailable.ContractId == _contractId &&
             unavailable.ContractId == pending.Owner.ContractId &&
             unavailable.Cursor.IsCompletedContinuationOf(pending.Owner.Cursor))
        {
            if (_closed || token.IsCancellationRequested || !ReferenceEquals(_pendingWrite, pending)) return;
            SqlWriteReceipt.RequireConfirmed(_writeSession, pending.Command.Intent, pending.Result!);
            RevokeAttachmentOwner();
            _pendingWrite = null;
            MessageBox.Show(this, "Запись подтверждена SQL, но прежний документ уже недоступен. " +
                "Окно можно закрыть. Повторная запись не выполнялась." + RetainedAttachmentPaths(pending),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            if (_closed || token.IsCancellationRequested) return;
            _rows = Array.Empty<AttachmentRow>();
            _grid.ItemsSource = _rows;
            MessageBox.Show(this, ex.Message + (pending?.Result is not null
                ? " Запись подтверждена; повторите «Сверить запись…» для обновления списка." : ""),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _readCancellation = null;
            _allowCloseDuringRead = false;
            _loading = false;
            if (!_closed) UpdateCommands();
        }
    }

    private void RevokeAttachmentOwner()
    {
        _ownerRevoked = true;
        _scopedBasis = null;
        _rows = Array.Empty<AttachmentRow>();
        _grid.ItemsSource = _rows;
    }

    private static AttachmentRow ToRow(SqlServerAttachments.Entry item) => new()
    {
        Id = item.Id, Name = item.Name, Path = item.Path, Size = item.Size, AddedBy = item.AddedBy,
        AddedAt = item.AddedAt, Note = item.Note, Role = item.Role, IsPrimary = item.IsPrimary
    };

    internal static async Task OpenSignedAsync(Window owner, string connectionString, long contractId,
        string title, Func<bool> validTarget, string? ownedSchema32Nonce = null, SqlWriteFeedCursor? displayed = null,
        long? expectedObjectId = null, Func<SqlWriteFeedCursor?>? scopedReadFloor = null, Func<bool>? modalReadAdmission = null)
    {
        if (!owner.IsLoaded || !validTarget() || !DirectOpenOwners.Add(owner)) return;
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        EventHandler closed = (_, _) => cancellation.Cancel();
        owner.Closed += closed;
        bool CanPublish() => !token.IsCancellationRequested && owner.IsLoaded && validTarget();
        try
        {
            var readFloor = displayed;
            if (ownedSchema32Nonce is not null)
            {
                // Capture the current shell evidence on its Dispatcher, never in the worker.
                var live = scopedReadFloor?.Invoke();
                if (expectedObjectId is not > 0 || displayed is not { IsPartial: false } ||
                    live?.IsCompletedContinuationOf(displayed) != true)
                    throw new SqlWriteDependencyException("Контекст вложений изменился. Откройте список заново.");
                readFloor = live;
            }
            var selection = await Task.Run(async () =>
            {
                var original = ownedSchema32Nonce is { } nonce
                    ? await SqlServerAttachments.CaptureOpenSelectionOwnedSchema32Async(connectionString, nonce,
                        contractId, null, null, true, token, readFloor)
                    : null;
                if (original is not null && original.ObjectId != expectedObjectId)
                    throw new SqlWriteDependencyException("Владелец документа изменился. Откройте список заново.");
                var entries = original?.Entries ?? SqlServerAttachments.Read(connectionString, contractId, token).Entries;
                var id = SignedPdfSelection.DirectId(entries.Select(entry =>
                    new SignedPdfSelection.Entry(entry.Id, entry.Role, entry.IsPrimary)));
                if (id is null) return (Row: (AttachmentRow?)null, ObjectId: original?.ObjectId, Cursor: original?.Cursor);
                var expected = entries.Single(entry => entry.Id == id);
                var acceptedCursor = original?.Cursor;
                var selected = ToRow(expected);
                ValidateOpenFile(selected, signedOnly: true);
                token.ThrowIfCancellationRequested();
                if (original is not null && ownedSchema32Nonce is { } readNonce)
                {
                    var fresh = await SqlServerAttachments.CaptureOpenSelectionOwnedSchema32Async(connectionString, readNonce,
                        contractId, original, null, true, token);
                    var freshId = SignedPdfSelection.DirectId(fresh.Entries.Select(entry =>
                        new SignedPdfSelection.Entry(entry.Id, entry.Role, entry.IsPrimary)));
                    if (freshId != id)
                        throw new SqlWriteDependencyException("Основной PDF изменился. Откройте список заново.");
                    RequireSameOpenEntry(expected, fresh.Entries);
                    acceptedCursor = fresh.Cursor;
                }
                return (Row: (AttachmentRow?)selected, ObjectId: original?.ObjectId, Cursor: acceptedCursor);
            }, token);
            if (!CanPublish()) return;
            bool CoversLiveFloor() => ownedSchema32Nonce is null ||
                selection.Cursor?.IsCompletedContinuationOf(scopedReadFloor?.Invoke()) == true;
            if (!CoversLiveFloor())
                throw new SqlWriteDependencyException("Снимок вложений устарел. Откройте список заново.");
            if (selection.Row is not { } row)
            {
                var readCurrent = modalReadAdmission ?? validTarget;
                if (!readCurrent()) return;
                var chooser = new AttachmentWindow(connectionString, contractId, title, signedOnly: true, ownedSchema32Nonce: ownedSchema32Nonce,
                    expectedObjectId: selection.ObjectId, displayed: selection.Cursor ?? displayed, legacyAdmission: validTarget, readAdmission: readCurrent,
                    scopedReadFloor: scopedReadFloor)
                    { Owner = owner };
                if (!CanPublish() || !readCurrent() || !CoversLiveFloor())
                {
                    chooser.Close();
                    return;
                }
                chooser.ShowDialog();
                return;
            }
            LaunchFile(row);
        }
        catch (Exception ex)
        {
            if (CanPublish()) MessageBox.Show(owner, ex.Message, "Подписанный PDF", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            owner.Closed -= closed;
            DirectOpenOwners.Remove(owner);
        }
    }

    private static void RequireSameOpenEntry(SqlServerAttachments.Entry expected,
        IReadOnlyList<SqlServerAttachments.Entry> current)
    {
        if (current.SingleOrDefault(entry => entry.Id == expected.Id) != expected)
            throw new SqlWriteDependencyException("Вложение изменилось или удалено. Обновите список.");
    }

    private static void ValidateOpenFile(AttachmentRow row, bool signedOnly)
    {
        if (!Path.IsPathFullyQualified(row.Path))
            throw new InvalidOperationException("Относительный путь требует настройки общей папки: " + row.Path);
        GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(row.Path);
        if (!File.Exists(row.Path))
            throw new FileNotFoundException("Файл отсутствует или серверная папка недоступна.", row.Path);
        if (signedOnly && (row.Role != "signed_contract" ||
            !Path.GetExtension(row.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Файл не отмечен как подписанный PDF.");
    }

    // ShellExecute stays on the STA dispatcher, only after the current target is checked.
    private static void LaunchFile(AttachmentRow row)
    {
        using var process = Process.Start(new ProcessStartInfo(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(row.Path)) { UseShellExecute = true });
    }

    private AttachmentSelectionStamp CaptureSelectionStamp() =>
        new(_selectionGeneration, _rows, _scopedBasis, _revision);

    private bool SelectionIsCurrent(AttachmentSelectionStamp stamp) =>
        !_closed && stamp.Matches(CaptureSelectionStamp());

    private void AttachmentMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (_loading || _pendingWrite is not null || ContextMenuTarget.SelectRow<AttachmentRow>(_grid, e) is not { } row) return;
        var menu = new ContextMenu();
        var selected = CaptureSelectionStamp();
        var open = ContextMenuIcons.Create("Открыть файл", "Open", CanOpenSelected);
        open.Click += async (_, _) =>
        {
            if (SelectionIsCurrent(selected) && ReferenceEquals(_grid.SelectedItem, row)) await OpenSelectedAsync();
        };
        menu.Items.Add(open);
        var revision = _revision;
        void RoleAction(string label, string glyph, bool signed, bool primary)
        {
            var item = ContextMenuIcons.Create(label, glyph, CanChangeRole(row, signed, primary));
            item.Click += async (_, _) =>
            {
                if (SelectionIsCurrent(selected) && CanChangeRole(row, signed, primary))
                    await ChangeRoleAsync(row, signed, primary, revision);
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        RoleAction("Отметить как подписанный PDF", "Check", true, false);
        RoleAction("Сделать основным PDF", "File", true, true);
        RoleAction("Снять отметку", "X", false, false);
        if (!_signedOnly)
        {
            var ids = _grid.SelectedItems.OfType<AttachmentRow>().Select(item => item.Id).OrderBy(id => id).ToArray();
            menu.Items.Add(new Separator());
            var delete = ContextMenuIcons.Create("Удалить из списка…", "Trash", CanWrite, danger: true);
            delete.Click += (_, _) =>
            {
                if (CanWrite && SelectionIsCurrent(selected) && _grid.SelectedItems.OfType<AttachmentRow>().Select(item => item.Id).OrderBy(id => id).SequenceEqual(ids))
                    DeleteSelected();
            };
            menu.Items.Add(delete);
        }
        ContextMenuTarget.OpenRowMenu(_grid, e, menu);
    }

    private static void ValidatePdf(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) ||
            !Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Выберите существующий PDF с доступным абсолютным путём.");
        using var input = File.OpenRead(path);
        using var pdf = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        if (pdf.PageCount == 0) throw new InvalidDataException("PDF не содержит страниц.");
    }

    // Keep a read-only sharing fence on the published file until SQL returns.
    // The parser owns a separate reader; disposing it cannot release this fence.
    private static FileStream OpenAttachmentGuard(string path, bool pdf)
    {
        var guard = File.OpenRead(path);
        try
        {
            if (pdf) ValidatePdf(path);
            return guard;
        }
        catch
        {
            guard.Dispose();
            throw;
        }
    }

    // The admission callback belongs to the shell's Dispatcher, not the file worker.
    // Recheck before any legacy mutation, without changing the displayed revision.
    private async Task RequireLegacyAdmissionAsync()
    {
        if (!await Dispatcher.InvokeAsync(() => MutationOwnerCurrent && LegacyAdmissionCurrent))
            throw new InvalidOperationException("Контекст вложений изменился. Откройте окно заново.");
    }

    // The toolbar, popup and dispatch must admit the same exact operation.
    // Historical non-PDF marks can still be removed, never added/promoted.
    private bool CanChangeRole(AttachmentRow row, bool signed, bool primary) =>
        CanWrite && SingleCurrentAttachment(row) &&
        (signed ? Path.GetExtension(row.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase) &&
            (row.Role != "signed_contract" || primary && !row.IsPrimary) :
            !primary && row.Role == "signed_contract");

    private async Task ChangeRoleAsync(AttachmentRow row, bool signed, bool primary, string revision)
    {
        if (!CanChangeRole(row, signed, primary) || _revision != revision) return;
        var original = _scopedBasis;
        _loading = true;
        UpdateCommands();
        try
        {
            await Task.Run(async () =>
            {
                using var fileGuard = signed
                    ? OpenAttachmentGuard(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(row.Path), pdf: true)
                    : null;
                if (_scopedNonce is null)
                {
                    await RequireLegacyAdmissionAsync();
                    SqlServerAttachments.SetSigned(_connectionString, _contractId, row.Id, row.Path, signed, primary, revision);
                }
                else
                {
                    if (original is null) throw new InvalidOperationException("Нет исходного снимка вложений.");
                    var command = SqlAttachmentMetadataCommand.CreateRole(_connectionString, _scopedNonce, original,
                        row.Id, signed, primary, Guid.NewGuid(), _writeSession);
                    await RunScopedAsync(original, command.Intent, command, []);
                }
            });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { await ReloadAsync(); }
    }

    private async void AddFiles()
    {
        if (!CanWrite) return;
        var original = _scopedBasis;
        var revision = _revision;
        var objectFolder = _objectFolder;
        var dlg = new OpenFileDialog { Multiselect = true, Title = "Добавить вложения",
            Filter = _signedOnly ? "PDF (*.pdf)|*.pdf" : "Все файлы (*.*)|*.*" };
        IsolatedFileDialogPolicy.Apply(dlg);
        if (dlg.ShowDialog(this) != true) return;
        if (!CanWrite || !ReferenceEquals(original, _scopedBasis) || revision != _revision) return;
        var selected = dlg.FileNames.ToArray();
        _loading = true;
        UpdateCommands();
        try
        {
            await Task.Run(async () =>
            {
                // Preflight is not a new edit baseline. The submitted command keeps
                // the displayed original and checks it again inside the SQL transaction.
                if (_scopedNonce is { } nonce)
                {
                    if (original is null) throw new InvalidOperationException("Нет исходного снимка вложений.");
                    await SqlServerAttachments.PreflightRegistrationOwnedSchema32Async(
                        _connectionString, nonce, original, _signedOnly);
                }
                else
                {
                    await RequireLegacyAdmissionAsync();
                    var confirmed = SqlServerAttachments.Read(_connectionString, _contractId);
                    if (confirmed.Archived || confirmed.Revision != revision ||
                        !string.Equals(confirmed.Folder, objectFolder, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Карточка или вложения изменились. Обновите список.");
                }
                var folder = SqlServerAttachments.StorageFolder(_connectionString, _contractId, objectFolder);
                if (!GmcSmeta.Core.Isolation.IsolatedProfile.Active && !Directory.Exists(objectFolder)) throw new DirectoryNotFoundException("Общая папка объекта недоступна.");
                // Validate all PDFs before copying anything.
                if (_signedOnly) foreach (var file in selected) ValidatePdf(file);
                if (_scopedNonce is null) await RequireLegacyAdmissionAsync();
                GmcSmeta.Core.Isolation.IsolatedProfile.EnsureProfileDirectory(folder);
                var files = new List<SqlServerAttachments.NewFile>();
                var ownedPaths = new List<string>();
                var publishedGuards = new List<(string Path, IDisposable Guard)>(selected.Length);
                bool retainCopies = false;
                Exception? failure = null;
                string? unconfirmedPath = null;
                try
                {
                    foreach (var src in selected)
                    {
                        var name = Path.GetFileName(src);
                        var stem = Path.GetFileNameWithoutExtension(name);
                        if (stem.Length > 70) stem = stem[..70];
                        var dst = Path.Combine(folder, stem + "_" + Guid.NewGuid().ToString("N") + Path.GetExtension(name));
                        var temp = dst + ".copying";
                        GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(dst);
                        GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(temp);
                        long copiedSize;
                        using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            // On a network error CreateNew may have an uncertain outcome.
                            // The candidate is never added to ownedPaths without a handle.
                            unconfirmedPath = temp;
                            using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                            ownedPaths.Add(temp);
                            unconfirmedPath = null;
                            input.CopyTo(output);
                            output.Flush(flushToDisk: true);
                            copiedSize = output.Length;
                        }
                        GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(temp);
                        GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(dst);
                        // A failed remote rename is not proof that dst was not created.
                        // Never delete an unconfirmed destination (including a collision).
                        unconfirmedPath = dst;
                        File.Move(temp, dst);
                        ownedPaths.Remove(temp);
                        ownedPaths.Add(dst);
                        unconfirmedPath = null;
                        var guard = OpenAttachmentGuard(dst, _signedOnly);
                        publishedGuards.Add((dst, guard));
                        if (guard.Length != copiedSize)
                            throw new IOException("Размер опубликованного вложения изменился: " + dst);
                        files.Add(new SqlServerAttachments.NewFile(name, dst, copiedSize));
                    }
                    if (_scopedNonce is null)
                    {
                        await RequireLegacyAdmissionAsync();
                        SqlServerAttachments.Register(_connectionString, _contractId, files, _signedOnly, revision);
                    }
                    else
                        await RegisterScopedAsync(original!, files);
                    retainCopies = true;
                }
                catch (Exception error)
                {
                    retainCopies = error is SqlServerAttachments.RegistrationUnconfirmedException or AttachmentFencedCopiesRetainedException;
                    failure = unconfirmedPath is null ? error : new IOException(
                        "Файловая операция не подтверждена. Путь не удалялся; проверьте его состояние: " +
                        unconfirmedPath + "\n" + error.Message, error);
                }
                finally
                {
                    failure = AttachmentFileRecovery.FinishCopies(publishedGuards, ownedPaths, retainCopies, failure,
                        path => File.Delete(GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(path)));
                }
                if (failure is not null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { await ReloadAsync(); }
    }

    // Called on the existing background file worker; the window's mutation
    // gate remains held until journal resolution and authoritative reload.
    private async Task RegisterScopedAsync(SqlServerAttachments.ScopedSnapshot original,
        IReadOnlyList<SqlServerAttachments.NewFile> files)
    {
        var nonce = _scopedNonce ?? throw new InvalidOperationException("Нет допуска S-01.");
        var command = SqlAttachmentRegisterCommand.CreateOwnedSchema32(_connectionString, nonce, original,
            files, _signedOnly, Guid.NewGuid(), _writeSession);
        await RunScopedAsync(original, command.Intent, command, files);
    }

    private Task RunScopedAsync(SqlServerAttachments.ScopedSnapshot original, SqlWriteIntent intent,
        ISqlWriteAdapter adapter, IReadOnlyList<SqlServerAttachments.NewFile> files) =>
        Dispatcher.InvokeAsync(() => SubmitScopedAsync(original, intent, adapter, files)).Task.Unwrap();

    private async Task SubmitScopedAsync(SqlServerAttachments.ScopedSnapshot original, SqlWriteIntent intent,
        ISqlWriteAdapter adapter, IReadOnlyList<SqlServerAttachments.NewFile> files)
    {
        var nonce = _scopedNonce ?? throw new InvalidOperationException("Нет допуска S-01.");
        if (!MutationOwnerCurrent || !_loading || _pendingWrite is not null || !ReferenceEquals(original, _scopedBasis))
            throw new InvalidOperationException("Карточка вложений изменилась.");
        var prepared = SqlWriteExecutor.Prepare(intent, adapter);
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_writeSession, original.Cursor.ProtocolEpoch,
            c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString, c))));
        var pending = new PendingAttachmentWrite(prepared, files.ToArray(),
            new(original.ContractId, original.ObjectId, original.Cursor));
        _pendingWrite = pending;
        try
        {
            ContractCellSaveQueue.Receipt ack;
            OrderedWriteGate.Ticket? reservation = null;
            try
            {
                reservation = _writeOrder.Reserve();
                ack = await queue.EnqueueScoped(prepared, reservation);
            }
            catch
            {
                // A failed submission before transfer must not strand the
                // local FIFO or turn an unsent file into an unknown COMMIT.
                reservation?.DiscardIfUnused();
                if (reservation is null || !reservation.HasQueueAdmission)
                    _pendingWrite = null;
                // Once transferred, retain the exact pending command and
                // copies for journal reconciliation; never dispose its ticket.
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            var result = ack.ScopedResult;
            var queriedJournal = ack.RequiresScopedReconciliation(_writeSession, intent);
            if (!queriedJournal && !ack.Saved && result is null)
            {
                _pendingWrite = null; // fresh FIFO refused dispatch
                throw new InvalidOperationException(ack.Error ?? "Регистрация не отправлена.");
            }
            if (queriedJournal)
                result = await Task.Run(() => SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, intent));
            if (result is null)
                throw new InvalidOperationException("Исход записи вложений не подтверждён.");
            if (SqlWriteReceipt.IsConfirmed(_writeSession, intent, result))
            {
                _pendingWrite = pending with { Result = result };
                return;
            }
            switch (AttachmentFileRecovery.Disposition(result, queriedJournal))
            {
                case AttachmentFileRecovery.Result.BeforeCommitRejected:
                    _pendingWrite = null;
                    break;
                case AttachmentFileRecovery.Result.FencedKeepCopies:
                    _pendingWrite = null;
                    if (pending.Files.Length != 0)
                        throw new AttachmentFencedCopiesRetainedException("Запись не выполнена." + RetainedAttachmentPaths(pending));
                    break;
            }
            throw new InvalidOperationException(ack.Error ?? "Регистрация не подтверждена.");
        }
        catch (Exception error) when (_pendingWrite is not null)
        {
            // An uncertain outcome must never enter the pre-COMMIT file cleanup.
            if (files.Count != 0)
                throw new SqlServerAttachments.RegistrationUnconfirmedException(files, error);
            throw new InvalidOperationException("Исход записи вложений не подтверждён. Используйте «Сверить запись…».", error);
        }
    }

    private static string RetainedAttachmentPaths(PendingAttachmentWrite pending) =>
        pending.Files.Length == 0 ? "" : "\nКопии не удалялись:\n" +
            string.Join("\n", pending.Files.Select(file => file.Path));

    private static bool RequirePendingReadback(PendingAttachmentWrite pending, SqlServerAttachments.ScopedSnapshot current)
    {
        var result = pending.Result ?? throw new InvalidOperationException("Нет подтверждённой квитанции.");
        return pending.Command.Adapter switch
        {
            SqlAttachmentRegisterCommand register => register.MatchesReadback(current, result),
            SqlAttachmentMetadataCommand metadata => metadata.MatchesReadback(current, result),
            _ => throw new InvalidOperationException("Неизвестная операция вложений.")
        };
    }

    private async Task RecoverAttachmentWriteAsync()
    {
        if (_loading || _scopedNonce is not { } nonce || _pendingWrite is not { } pending) return;
        _loading = true;
        UpdateCommands();
        try
        {
            var result = pending.Result ?? await Task.Run(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent));
            // A closed window or a replaced pending write must not consume this result.
            if (_closed || !ReferenceEquals(_pendingWrite, pending)) return;
            if (SqlWriteReceipt.IsConfirmed(_writeSession, pending.Command.Intent, result))
                _pendingWrite = pending with { Result = result };
            else if (AttachmentFileRecovery.Disposition(result, queriedJournal: true) ==
                AttachmentFileRecovery.Result.FencedKeepCopies)
            {
                _pendingWrite = null;
                // Do not delete files after a delayed recovery: other users may
                // now have referenced them. Report every retained path.
                var message = pending.Files.Length == 0 ? "Запись не выполнена." :
                    "Запись не выполнена. Копии сохранены:\n" +
                    string.Join("\n", pending.Files.Select(file => file.Path));
                MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else throw new InvalidOperationException("Исход записи пока не подтверждён.");
        }
        catch (Exception error)
        {
            var message = pending.Files.Length == 0 ? "Исход записи не подтверждён: " + error.Message :
                new SqlServerAttachments.RegistrationUnconfirmedException(pending.Files, error).Message;
            MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { await ReloadAsync(); }
    }

    private async Task OpenSelectedAsync()
    {
        if (!CanOpenSelected || _grid.SelectedItem is not AttachmentRow row)
        {
            if (!_closed) UpdateCommands();
            return;
        }
        var original = _scopedBasis;
        using var cancellation = new CancellationTokenSource();
        _openCancellation = cancellation;
        var token = cancellation.Token;
        _loading = true;
        _allowCloseDuringRead = true;
        UpdateCommands();
        bool CanPublish() => ReadOwnerCurrent && !token.IsCancellationRequested && SingleCurrentAttachment(row);
        try
        {
            if (!CanPublish()) return;
            await Task.Run(() => ValidateOpenFile(row, _signedOnly), token);
            if (!CanPublish()) return;
            if (_scopedNonce is { } nonce && original is not null)
            {
                var floor = RequireOwnedReadFloor(original.Cursor);
                var expected = original.Entries.Single(entry => entry.Id == row.Id);
                var fresh = await SqlServerAttachments.CaptureOpenSelectionOwnedSchema32Async(_connectionString, nonce,
                    _contractId, original, row.Id, _signedOnly, token, floor);
                RequireSameOpenEntry(expected, fresh.Entries);
                if (!fresh.Cursor.IsCompletedContinuationOf(floor) || !CoversLiveReadFloor(fresh.Cursor))
                    throw new SqlWriteDependencyException("Снимок вложений устарел. Откройте список заново.");
            }
            if (CanPublish()) LaunchFile(row);
        }
        catch (Exception ex)
        {
            if (CanPublish()) MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _openCancellation = null;
            _allowCloseDuringRead = false;
            _loading = false;
            if (!_closed) UpdateCommands();
        }
    }

    private async void DeleteSelected()
    {
        if (!CanWrite || _signedOnly || _grid.SelectedItems.Count == 0) return;
        var original = _scopedBasis;
        var revision = _revision;
        var ids = _grid.SelectedItems.OfType<AttachmentRow>().Select(row => row.Id).OrderBy(id => id).ToArray();
        var selected = CaptureSelectionStamp();
        if (MessageBox.Show(this, $"Удалить из списка {ids.Length} вложений? Файлы останутся на диске.",
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes ||
            !CanWrite || !SelectionIsCurrent(selected) ||
            !_grid.SelectedItems.OfType<AttachmentRow>().Select(row => row.Id).OrderBy(id => id).SequenceEqual(ids)) return;
        _loading = true;
        UpdateCommands();
        try
        {
            await Task.Run(async () =>
            {
                if (_scopedNonce is null)
                {
                    await RequireLegacyAdmissionAsync();
                    SqlServerAttachments.Delete(_connectionString, _contractId, ids, revision);
                }
                else
                {
                    if (original is null) throw new InvalidOperationException("Нет исходного снимка вложений.");
                    var command = SqlAttachmentMetadataCommand.CreateDelete(_connectionString, _scopedNonce, original,
                        ids, Guid.NewGuid(), _writeSession);
                    await RunScopedAsync(original, command.Intent, command, []);
                }
            });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { await ReloadAsync(); }
    }
}
