using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _excelCreateSession = Guid.NewGuid();
    private sealed record PendingExcelCreate(string Connection, string Nonce, SqlExcelCreateCommand Command,
        long Visit, long DataGeneration, object? Page, NavigationMode Mode,
        SqlWriteExecutionResult? Confirmed = null);
    private PendingExcelCreate? _excelCreatePending;
    private bool _excelCreateBusy;
    private bool _excelCreateCloseGuardInstalled;
    private static bool ExcelImportPageReady(object? page) =>
        page is not EstimateView editor || editor.CanTransferDocument;

    private bool CanOpenExcelImport => _ready && !_startupClosed && !_excelCreateBusy && !ReverseCopyOnlyActive &&
        (SqlWritesEnabled || ScopedShellNonce is not null &&
            (_excelCreatePending is not null ||
                CurrentMode != NavigationMode.Archive && ExcelImportPageReady(PageHost.Content)));

    private bool CanOfferObjectExcelImport(ObjectRow obj, NavigationMode mode) =>
        !_startupClosed && _serverConn is not null && !obj.Archived &&
        (SqlWritesEnabled || ScopedShellNonce is not null && mode != NavigationMode.Archive);

    private void ImportExcel_CanExecute(object sender, CanExecuteRoutedEventArgs e) =>
        e.CanExecute = CanOpenExcelImport;

    /// <summary>Импорт Excel из главного окна или карточки объекта.</summary>
    private async void ImportExcelFromObject_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenExcelImport) return;
        await ImportExcelForObjectAsync(CommandObject() is { Archived: false } obj ? obj.Id : null);
    }

    internal static Microsoft.Win32.OpenFileDialog CreateExcelCreatePicker() =>
        IsolatedFileDialogPolicy.Apply(new Microsoft.Win32.OpenFileDialog
        {
            Title = "Импорт КП и смет из Excel",
            Filter = "Книги Excel (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls",
            CheckFileExists = true
        });

    private async Task ImportExcelForObjectAsync(int? preferredObjectId, Func<bool>? sourceCurrent = null)
    {
        if (_sqlConnectionString is null || _serverConn is null || _excelCreateBusy) return;
        if (sourceCurrent?.Invoke() == false) return;
        var scopedNonce = ScopedShellNonce;
        if (scopedNonce is null && !SqlWritesEnabled) return;
        if (scopedNonce is not null && _excelCreatePending is not null)
        {
            await RunOwnedExcelCreateAsync(scopedNonce, null, null, null, () => false);
            return; // A recovery request never re-opens or resubmits the workbook.
        }
        var preferred = preferredObjectId is int id ? _objects.FirstOrDefault(obj => obj.Id == id && !obj.Archived) : null;
        if (preferredObjectId is not null && preferred is null)
        {
            StatusText.Text = "Объект больше недоступен для импорта. Обновите список.";
            return;
        }
        var modeAtStart = CurrentMode;
        var connection = _sqlConnectionString;
        var server = _serverConn;
        var page = PageHost.Content;
        var visit = _estimateOpenGeneration;
        bool ContextCurrent() => !_startupClosed && sourceCurrent?.Invoke() != false && (scopedNonce is null ? SqlWritesEnabled :
            scopedNonce == ScopedShellNonce && ExcelImportPageReady(page)) &&
            connection == _sqlConnectionString &&
            ReferenceEquals(server, _serverConn) && ReferenceEquals(page, PageHost.Content) &&
            visit == _estimateOpenGeneration && modeAtStart == CurrentMode &&
            (preferred is null || _objects.Any(obj => Equals(obj, preferred)));
        // A live scoped editor already refuses this owner after the dialog.
        // Do not open the picker just to discard the user's selection.
        if (scopedNonce is not null && !ContextCurrent()) return;
        var fileDialog = CreateExcelCreatePicker();
        if (fileDialog.ShowDialog(this) != true || !ContextCurrent()) return;

        var fileName = fileDialog.FileName;

        // The digest belongs to the same locked file handle as the parsed rows.
        string parsedFingerprint;
        ExcelImportResult result;
        using (var cancel = new CancellationTokenSource())
        {
            var loading = ImportProgressWindow("Чтение и разбор Excel…", cancel);
            loading.Show();
            try
            {
                (parsedFingerprint, result) = await Task.Run(
                    () => ExcelWorkbookReader.ReadWithFingerprint(fileName, cancel.Token), cancel.Token);
            }
            catch (OperationCanceledException)
            {
                StatusText.Text = "Чтение Excel отменено.";
                return;
            }
            catch (Exception ex)
            {
                StatusText.Text = "Ошибка импорта: " + ex.Message;
                MessageBox.Show(this, ex.Message, "Импорт Excel", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally { loading.Close(); }
        }
        if (!ContextCurrent()) return;
        if (result.Blocks.Count == 0)
        {
            MessageBox.Show(this, "В книге не найдено таблиц КП.\n" + string.Join("\n", result.Notes),
                "Импорт Excel", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        async Task<bool> FileCurrentAsync()
        {
            try
            {
                var fingerprint = await Task.Run(() => SqlServerExcelExistingUpdate.FileFingerprint(fileName));
                if (!ContextCurrent()) return false;
                if (fingerprint == parsedFingerprint)
                    return true;
                StatusText.Text = "Файл изменился. Импорт отменён.";
            }
            catch (Exception ex) { if (ContextCurrent()) StatusText.Text = "Не удалось проверить Excel: " + ex.Message; }
            return false;
        }
        if (!ContextCurrent() || !await FileCurrentAsync()) return;

        if (scopedNonce is not null)
        {
            try
            {
                var basis = await SqlExcelCreateCommand.CaptureAsync(connection, scopedNonce, preferred?.Id,
                    RequireScopedShellCursor());
                if (!ContextCurrent() || ScopedShellCursor is not { } current ||
                    !basis.Cursor.IsCompletedContinuationOf(current) ||
                    (preferred is not null && basis.Name != preferred.Name) || !await FileCurrentAsync()) return;
                var loaded = basis.Members.Where(m => !string.IsNullOrEmpty(m.File))
                    .Select(m => Path.GetFileName(m.File!.Replace('\\', '/')) + "|" + (m.Sheet ?? ""))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var existingKeys = new Dictionary<long, IReadOnlySet<string>>();
                if (preferred is not null) existingKeys.Add(preferred.Id, loaded);
                var ownedPreview = new ExcelImportPreviewWindow(this, result,
                    preferred is null ? [] : [preferred], basis.Bases.Select(x => x.Document).ToArray(), preferred?.Id,
                    existingKeys,
                    basis.Legal.Select(x => x.Company).DistinctBy(x => x.Id).ToArray(),
                    basis.Legal.Select(x => x.Target).ToArray(), ownedBasis: basis);
                if (ownedPreview.ShowDialog() != true || !ContextCurrent() || !await FileCurrentAsync()) return;
                var scopedTarget = ownedPreview.ObjectId;
                if (scopedTarget is not null && scopedTarget != preferred?.Id)
                    throw new SqlWriteDependencyException("Объект импорта изменился. Откройте импорт заново.");
                await RunOwnedExcelCreateAsync(scopedNonce, scopedTarget is null ? basis.ForNewObject() : basis,
                    fileName, ownedPreview.Choices.ToArray(),
                    () => ContextCurrent() && ScopedShellCursor is { } live && basis.Cursor.IsCompletedContinuationOf(live),
                    scopedTarget is null ? ownedPreview.NewObjectName : null, parsedFingerprint);
            }
            catch (Exception ex) { if (ContextCurrent()) StatusText.Text = "Импорт Excel: " + ex.Message; }
            return;
        }

        // Read only metadata once, not one network query for each preview block.
        Dictionary<long, IReadOnlySet<string>> existing;
        List<ObjectRow> objects;
        List<DocRow> documents;
        IReadOnlyList<CompanyInfo> companies;
        IReadOnlyList<ExcelImportLegalTarget>? legalTargets;
        string revision;
        try
        {
            (existing, objects, documents, companies, legalTargets, revision) = await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.Open(connection);
                var before = SqlServerDatabase.Revision(conn);
                var freshObjects = Workspace.Objects(conn);
                var freshDocuments = Workspace.ReadAllDocumentMetadata(conn);
                var freshCompanies = SqlServerWorkspace.Companies(conn);
                var freshLegalTargets = SqlServerExcelImport.ReadLegalImportTargets(conn);
                using var query = new SqlCommand(
                    "SELECT object_id,source_file,source_sheet FROM dbo.contracts WHERE source_file<>N''", conn);
                using var reader = query.ExecuteReader();
                var keys = new Dictionary<long, HashSet<string>>();
                while (reader.Read())
                {
                    var id = SqlInteger.ReadInt64(reader, 0);
                    var file = reader.IsDBNull(1) ? "" : Path.GetFileName(reader.GetString(1).Replace('\\', '/'));
                    var sheet = reader.IsDBNull(2) ? "" : reader.GetString(2);
                    if (!keys.TryGetValue(id, out var set)) keys[id] = set = new(StringComparer.OrdinalIgnoreCase);
                    set.Add(file + "|" + sheet);
                }
                reader.Close();
                if (string.IsNullOrWhiteSpace(before) || before != SqlServerDatabase.Revision(conn))
                    throw new InvalidOperationException("Данные изменились во время чтения. Повторите импорт.");
                return (keys.ToDictionary(p => p.Key, p => (IReadOnlySet<string>)p.Value), freshObjects, freshDocuments, freshCompanies, freshLegalTargets, before);
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Не удалось проверить повторный импорт:\n" + ex.Message,
                "Импорт Excel", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        if (!ContextCurrent() || (preferred is not null && !objects.Any(obj => Equals(obj, preferred))))
        {
            StatusText.Text = "Исходная карточка изменилась или недоступна. Импорт отменён; выберите объект заново.";
            return;
        }

        // Python flow: a new-document preview immediately after reading the file.
        var preview = new ExcelImportPreviewWindow(this, result, objects, documents,
            preferredObjectId, existing, companies, legalTargets);
        if (preview.ShowDialog() != true || !ContextCurrent() || !await FileCurrentAsync()) return;
        var selections = preview.Choices;
        var target = preview.ObjectId;
        var name = preview.NewObjectName;
        using var writeCancellation = new CancellationTokenSource();
        var progress = ImportProgressWindow($"Запись {selections.Sum(s => s.Block.PositionCount)} строк в SQL Server…",
            writeCancellation);
        progress.Show();
        try
        {
            if (!ContextCurrent()) return;
            var saved = await Task.Run(() => SqlServerExcelImport.Import(
                connection, target, name, fileName, selections,
                revision, writeCancellation.Token), writeCancellation.Token);
            // A confirmed import is not permission to retarget a newer shell visit.
            if (!ContextCurrent()) return;
            ReloadAndSelect(checked((int)saved.ObjectId));
            StatusText.Text = $"Загружено документов: {saved.ContractIds.Count}, строк: " +
                selections.Sum(s => s.Block.PositionCount) + ".";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Импорт отменён. SQL-транзакция откатилась.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Не удалось выполнить импорт Excel: " + ex.Message;
            MessageBox.Show(this, ex.Message + "\n\nИзменения одного импорта выполняются транзакционно.",
                "Ошибка импорта Excel", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { progress.Close(); }
    }

    private async Task RunOwnedExcelCreateAsync(string nonce, SqlExcelCreateCommand.Basis? basis,
        string? fileName, IReadOnlyList<ExcelImportChoice>? choices, Func<bool> admissionCurrent,
        string? newObjectName = null, string? workbookFingerprint = null)
    {
        if (_excelCreateBusy || _shellTrashBusy || _startupClosed || _sqlConnectionString is not { } connection ||
            ScopedShellNonce != nonce) return;
        if (_excelCreatePending is { } pendingOwner &&
            (pendingOwner.Connection != connection || pendingOwner.Nonce != nonce))
        {
            StatusText.Text = "Импорт относится к прежнему подключению. Повтор заблокирован до сверки.";
            return;
        }
        var generation = _estimateOpenGeneration;
        var dataGeneration = _navigationDataGeneration;
        var server = _serverConn;
        var mode = CurrentMode;
        var page = PageHost.Content;
        if (_excelCreatePending is { } existingOwner)
        {
            generation = existingOwner.Visit;
            dataGeneration = existingOwner.DataGeneration;
            mode = existingOwner.Mode;
            page = existingOwner.Page;
        }
        bool PublicationCurrent() => !_startupClosed && nonce == ScopedShellNonce && connection == _sqlConnectionString &&
            generation == _estimateOpenGeneration && dataGeneration == _navigationDataGeneration &&
            mode == CurrentMode && ReferenceEquals(server, _serverConn) && ReferenceEquals(page, PageHost.Content);
        _excelCreateBusy = true;
        if (!_excelCreateCloseGuardInstalled)
        {
            Closing += (_, args) =>
            {
                if (!_excelCreateBusy && _excelCreatePending is null) return;
                args.Cancel = true;
                StatusText.Text = "Завершите запись или сверку импорта Excel перед закрытием.";
            };
            _excelCreateCloseGuardInstalled = true;
        }
        var enabled = RootLayout.IsEnabled;
        var layoutDisabled = false;
        var publishObject = (int?)null;
        string? publishedStatus = null;
        try
        {
            if (_excelCreatePending is null)
            {
                if (basis is null || fileName is null || choices is null || !admissionCurrent()) return;
                // The handle validated off the dispatcher stays open until
                // admission and receipt handling for this submitted workbook.
                using var workbook = await Task.Run(() => PinExcelImportWorkbook(fileName, workbookFingerprint));
                if (!PublicationCurrent() || !admissionCurrent()) return;
                // The modal preview is closed and its accepted rows are no longer edited.
                // Keep all UI state checks on the dispatcher; only snapshot processing runs here.
                var (command, prepared) = await Task.Run(() =>
                {
                    var built = new SqlExcelCreateCommand(nonce, basis, fileName, choices, Guid.NewGuid(), _excelCreateSession,
                        newObjectName, workbookFingerprint);
                    return (built, SqlWriteExecutor.Prepare(built.Intent, built));
                });
                if (!PublicationCurrent() || !admissionCurrent()) return;
                if (_shellTrashBusy) return;
                CancelNavigationRefresh();
                layoutDisabled = true;
                RootLayout.IsEnabled = false;
                // Disabling the editor changes transient UI readiness; only the
                // stable owner/connection may be used for this final guard.
                if (!PublicationCurrent()) return;
                StatusText.Text = "Запись сметы Excel…";
                if (!PublicationCurrent() || ScopedShellCursor is not { IsPartial: false } live ||
                    !basis.Cursor.IsCompletedContinuationOf(live)) return;
                // Below there are no WPF setters before reservation/admission.
                var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_excelCreateSession, basis.Cursor.ProtocolEpoch,
                    submission => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, submission))));
                var submitted = new PendingExcelCreate(connection, nonce, command,
                    generation, dataGeneration, page, mode);
                _excelCreatePending = submitted;
                OrderedWriteGate.Ticket? ticket = null;
                try
                {
                    ticket = _shellTrashOrder.Reserve();
                    var ack = await queue.EnqueueScoped(prepared, ticket);
                    var uncertain = ack.RequiresScopedReconciliation(_excelCreateSession, command.Intent);
                    if (!uncertain && !ack.Saved)
                    {
                        _excelCreatePending = null;
                        throw new SqlWriteDependencyException(ack.Error ?? "Импорт Excel отклонён.");
                    }
                    if (!uncertain && ack.ScopedResult is { } result)
                        _excelCreatePending = submitted with { Confirmed = result };
                }
                catch
                {
                    ticket?.DiscardIfUnused();
                    if (ticket is null || !ticket.HasQueueAdmission) _excelCreatePending = null;
                    throw;
                }
                finally { await queue.SealScopedAndDrainAsync(); }
            }

            layoutDisabled = true;
            RootLayout.IsEnabled = false;
            var pending = _excelCreatePending!;
            var outcome = pending.Confirmed ?? await Task.Run(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(connection, nonce, pending.Command.Intent));
            if (SqlWriteReceipt.IsConfirmedNonApplication(_excelCreateSession, pending.Command.Intent, outcome, journalOnly: true))
            {
                _excelCreatePending = null;
                throw new SqlWriteDependencyException("Запись не выполнена. Для новой попытки заново откройте импорт.");
            }
            _ = SqlWriteReceipt.RequireConfirmed(_excelCreateSession, pending.Command.Intent, outcome);
            _excelCreatePending = pending with { Confirmed = outcome };
            var read = await pending.Command.ReadConfirmedAsync(connection, _excelCreateSession, outcome);
            _excelCreatePending = null;
            if (!PublicationCurrent())
            {
                if (!_startupClosed)
                    StatusText.Text = "Импорт Excel подтверждён журналом. Открытая страница изменилась; обновите список (F5).";
                return;
            }
            if (!read.Superseded) publishObject = checked((int)read.ObjectId);
            publishedStatus = read.Superseded
                ? "Импорт подтверждён, но документы уже изменены или перемещены. Обновите список."
                : $"Загружено документов: {read.Count}.";
        }
        catch (Exception ex)
        {
            if (PublicationCurrent())
                StatusText.Text = _excelCreatePending is null ? "Импорт Excel: " + ex.Message :
                    "Импорт Excel требует сверки. Откройте импорт снова, чтобы сверить результат, а не повторить запись. " + ex.Message;
        }
        finally
        {
            if (layoutDisabled) RootLayout.IsEnabled = enabled;
            _excelCreateBusy = false;
            CommandManager.InvalidateRequerySuggested();
        }
        if (!PublicationCurrent()) return;
        if (publishedStatus is not null) StatusText.Text = publishedStatus;
        if (publishObject is int objectId && PublicationCurrent()) ReloadAndSelect(objectId);
    }

    private static FileStream PinExcelImportWorkbook(string path, string? fingerprint)
    {
        var handle = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (fingerprint is not { Length: 64 } ||
                !string.Equals(SqlServerExcelExistingUpdate.FileFingerprint(handle, default), fingerprint, StringComparison.OrdinalIgnoreCase))
                throw new SqlWriteDependencyException("Файл Excel изменился после предпросмотра; импорт не отправлен.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private Window ImportProgressWindow(string message, CancellationTokenSource cancellation)
    {
        var progress = new Window
        {
            Title = "Импорт Excel", Width = 450, Height = 155,
            Owner = this, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var content = new StackPanel { Margin = LayoutSpacing.Get("LayoutComfortableDialogInset") };
        content.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap,
            Margin = LayoutSpacing.Get("LayoutDialogIntroGap") });
        content.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 8 });
        var cancel = new Button { Content = "Отмена", Width = 92,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = LayoutSpacing.Get("LayoutFormFooterGap") };
        cancel.Click += (_, _) => { cancellation.Cancel(); cancel.IsEnabled = false; };
        content.Children.Add(cancel);
        progress.Content = content;
        progress.Closing += (_, e) => { if (!cancellation.IsCancellationRequested) cancellation.Cancel(); };
        return progress;
    }
}
