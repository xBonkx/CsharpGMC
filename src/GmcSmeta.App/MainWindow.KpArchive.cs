using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private readonly Guid _kpArchiveSession = Guid.NewGuid();
    private bool _kpArchiveBusy;
    private bool _kpArchiveCloseGuardInstalled;
    private PendingKpArchive? _kpArchivePending;
    private sealed record PendingKpArchive(string Connection, string Nonce,
        SqlServerWorkspace.SqlKpArchiveCommand Command,
        long Visit, long DataGeneration, object? Page, NavigationMode Mode,
        SqlWriteExecutionResult? Confirmed = null);

    internal bool CanOfferOwnedEstimateKpArchive(DocRow doc, EstimateView estimate, string nonce) =>
        !_startupClosed && !_kpArchiveBusy && _kpArchivePending is null && !ArchiveSharesBusyShell() &&
        doc is { Kind: "kp", Locked: false, IsStage: false, StageRest: false, IsKpArchived: false, BaseContractId: null } &&
        doc.LegalIdentity?.AgreementId is null &&
        nonce == ScopedShellNonce && _sqlConnectionString is { } connection &&
        ScopedShellCursor is { IsPartial: false } floor && estimate.OffersOwnedKpArchive(connection, nonce, floor) &&
        IsCurrentEstimatePage(doc.Id, doc.ObjectId, estimate) && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc) &&
        _objects.Any(o => o.Id == doc.ObjectId && !o.Archived) &&
        SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(doc, _docs) is { } stages &&
        stages.All(CanStartDocumentMutation) && !_docs.Any(d => d.BaseContractId == doc.Id);

    internal void ArchiveOwnedKpFromEstimate(DocRow doc, EstimateView estimate, string nonce)
    {
        if (CanOfferOwnedEstimateKpArchive(doc, estimate, nonce))
            RunOwnedKpArchive(doc, nonce);
    }

    private async void RunOwnedKpArchive(DocRow doc, string nonce)
    {
        if (_kpArchiveBusy || _kpArchivePending is not null || ArchiveSharesBusyShell() || _startupClosed ||
            nonce != ScopedShellNonce || _sqlConnectionString is not { } connection ||
            doc.Kind != "kp" || doc.IsStage || doc.StageRest ||
            !_objects.Any(o => o.Id == doc.ObjectId && !o.Archived) ||
            !DocumentLocallyCurrent(doc) || !CanStartDocumentMutation(doc)) return;
        var stages = SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(doc, _docs);
        var historicalLink = SqlServerWorkspace.SqlKpArchiveCommand.IsLinkedHistoricalRestore(doc);
        var retainedBase = historicalLink && doc.BaseContractId is int baseId
            ? _docs.FirstOrDefault(d => d.Id == baseId) : null;
        if (stages is null || !stages.All(CanStartDocumentMutation) ||
            retainedBase is not null && !CanStartDocumentMutation(retainedBase))
        {
            StatusText.Text = historicalLink
                ? "Не подтверждены исходное КП, юридические связи или готовность связанных документов. Архив не изменён."
                : "Не подтверждён полный доступный набор этапов КП.";
            return;
        }
        var members = stages.Prepend(doc).ToArray();
        _kpArchiveBusy = true;
        if (!_kpArchiveCloseGuardInstalled)
        {
            Closing += (_, args) =>
            {
                if (!_kpArchiveBusy && _kpArchivePending is null) return;
                args.Cancel = true;
                StatusText.Text = "Завершите запись или сверьте операцию с архивом КП через F5 перед закрытием.";
            };
            _kpArchiveCloseGuardInstalled = true;
        }
        var layoutDisabled = false;
        var generation = _estimateOpenGeneration;
        var dataGeneration = _navigationDataGeneration;
        var page = PageHost.Content;
        bool CurrentOwner() => !_startupClosed && connection == _sqlConnectionString && nonce == ScopedShellNonce &&
            generation == _estimateOpenGeneration && dataGeneration == _navigationDataGeneration &&
            ReferenceEquals(PageHost.Content, page) && members.All(DocumentLocallyCurrent) &&
            (retainedBase is null || DocumentLocallyCurrent(retainedBase)) && !ArchiveSharesBusyShell();
        bool Current() => CurrentOwner() && members.All(CanStartDocumentMutation) &&
            (retainedBase is null || CanStartDocumentMutation(retainedBase)) &&
            SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(doc, _docs) is { } currentStages &&
            currentStages.Select(d => d.Id).SequenceEqual(stages.Select(d => d.Id));
        try
        {
            var command = await SqlServerWorkspace.SqlKpArchiveCommand.CaptureAsync(connection, nonce,
                RequireScopedShellCursor(), doc, Guid.NewGuid(), _kpArchiveSession, stages: stages);
            if (!Current() || !command.Cursor.IsCompletedContinuationOf(ScopedShellCursor)) return;
            if (MessageBox.Show(this,
                    command.RetainsActiveStages
                        ? $"Вернуть КП «{doc.NavigationName}» в работу? Все его этапы уже активны и останутся без изменений."
                        : command.IsGroup
                        ? (command.Archive ? "Перенести в архив КП вместе с его этапами?" : "Вернуть КП вместе с его этапами в работу?") +
                            $"\n\n«{doc.NavigationName}»\n" + string.Join("\n", stages.Select(d => "• " + d.NavigationName)) +
                            "\n\nПапка и остальные документы не изменятся."
                        : command.Archive
                            ? $"Перенести только КП «{doc.NavigationName}» в архив?\n\nПапка и остальные документы останутся в работе. Все данные КП сохранятся."
                            : $"Вернуть КП «{doc.NavigationName}» в работу в исходной папке?" +
                                (historicalLink ? "\n\nИсходное КП и юридические связи сохраняются. Изменится только отметка архива." : ""),
                    command.Archive ? "Архивирование КП" : "Возврат КП в работу", MessageBoxButton.YesNo, MessageBoxImage.Question,
                    MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (!Current() || !command.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("КП изменилось после подтверждения. Обновите список.");
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            CancelNavigationRefresh();
            // Cancel and IsEnabled can call back into the shell/editor. Only
            // take ownership of an enabled layout and recheck after disabling it.
            if (!RootLayout.IsEnabled || !Current() || !command.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                throw new SqlWriteDependencyException("Контекст КП изменился перед записью.");
            layoutDisabled = true;
            RootLayout.IsEnabled = false;
            var pending = new PendingKpArchive(connection, nonce, command,
                _estimateOpenGeneration, _navigationDataGeneration, PageHost.Content, CurrentMode);
            var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_kpArchiveSession, command.Cursor.ProtocolEpoch,
                input => Task.FromResult(SqlWriteExecutor.ExecutePrepared(connection, input))));
            OrderedWriteGate.Ticket? ticket = null;
            ContractCellSaveQueue.Receipt ack;
            try
            {
                if (!Current() || !command.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
                    throw new SqlWriteDependencyException("КП изменилось или ещё сохраняется. Повторите после сверки.");
                _kpArchivePending = pending;
                ticket = _shellTrashOrder.Reserve();
                var completion = queue.EnqueueScoped(prepared, ticket);
                DetachArchiveMembers(command);
                if (ticket.HasQueueAdmission)
                    pending = _kpArchivePending = pending with
                    {
                        Visit = _estimateOpenGeneration,
                        DataGeneration = _navigationDataGeneration,
                        Page = PageHost.Content,
                        Mode = CurrentMode
                    };
                ack = await completion;
            }
            catch
            {
                ticket?.DiscardIfUnused();
                if (ticket is null || !ticket.HasQueueAdmission) _kpArchivePending = null;
                throw;
            }
            finally { await queue.SealScopedAndDrainAsync(); }
            if (!ack.RequiresScopedReconciliation(_kpArchiveSession, command.Intent) && !ack.Saved)
            {
                _kpArchivePending = null;
                throw new SqlWriteDependencyException(ack.Error ?? "Операция с архивом КП отклонена.");
            }
            if (SqlWriteReceipt.IsConfirmed(_kpArchiveSession, command.Intent, ack.ScopedResult))
                _kpArchivePending = pending with { Confirmed = ack.ScopedResult };
            await FinishOwnedKpArchiveAsync();
        }
        catch (Exception ex) { ReportOwnedKpArchiveError(ex); }
        finally
        {
            if (layoutDisabled && !_startupClosed) RootLayout.IsEnabled = true;
            _kpArchiveBusy = false;
        }
    }

    private bool ArchiveSharesBusyShell() => _shellTrashBusy || _shellTrashPending is not null ||
        _excelCreateBusy || _excelCreatePending is not null;

    private bool KpArchiveAffects(int documentId) =>
        _kpArchivePending is { } pending && pending.Connection == _sqlConnectionString &&
        pending.Nonce == ScopedShellNonce && pending.Command.DocumentIds.Contains(documentId);

    private async Task RecoverOwnedKpArchiveAsync()
    {
        if (_kpArchiveBusy || _kpArchivePending is null) return;
        _kpArchiveBusy = true;
        try { await FinishOwnedKpArchiveAsync(); }
        catch (Exception ex) { ReportOwnedKpArchiveError(ex); }
        finally { _kpArchiveBusy = false; }
    }

    private void ReportOwnedKpArchiveError(Exception ex)
    {
        LogError(ex);
        if (!_startupClosed) StatusText.Text = _kpArchivePending is null ? ex.Message :
            "Результат операции с архивом КП не опубликован. Нажмите F5 для сверки; не повторяйте запись. " + ex.Message;
    }

    private async Task FinishOwnedKpArchiveAsync()
    {
        var pending = _kpArchivePending!;
        bool SameShell() => !_startupClosed && pending.Connection == _sqlConnectionString && pending.Nonce == ScopedShellNonce;
        if (!SameShell()) throw new SqlWriteDependencyException("Вернитесь в исходное подключение S-01.");
        var command = pending.Command;
        var result = pending.Confirmed ?? await Task.Run(() =>
            SqlWriteExecutor.ReconcileOwnedSchema32(pending.Connection, pending.Nonce, command.Intent));
        // Do not settle or report a recovery result into another shell state.
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось после сверки.");
        if (SqlWriteReceipt.IsConfirmedNonApplication(_kpArchiveSession, command.Intent, result, journalOnly: true))
        {
            _kpArchivePending = null;
            if (SameShell()) StatusText.Text = "Операция с архивом КП не выполнена. Отложенная запись отменена.";
            return;
        }
        _ = SqlWriteReceipt.RequireConfirmed(_kpArchiveSession, command.Intent, result);
        _kpArchivePending = pending with { Confirmed = result };
        if (!SameShell()) throw new SqlWriteDependencyException("Вернитесь в исходное подключение для чтения результата.");
        var generation = pending.Visit;
        var dataGeneration = pending.DataGeneration;
        var mode = pending.Mode;
        var ownerCard = ReferenceEquals(pending.Page, ObjectPage) && _selectedObject?.Id == command.ObjectId;
        var displayed = RequireScopedShellCursor();
        var loaded = await SqlFeedSnapshot.RunOwnedSchema32Async(pending.Connection, pending.Nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            if (!cursor.IsCompletedContinuationOf(command.Cursor))
                throw new SqlWriteDependencyException("Изменилось поколение истории архивирования.");
            Workspace.ScopedObjectNavigation? owner;
            try
            {
                owner = Workspace.ReadScopedObjectNavigation(conn, tx, checked((int)command.ObjectId), null, cursor, ct, mode);
            }
            catch (SqlWriteDependencyException)
            {
                // A concurrent removal can leave no owner to reload by ID.
                // Publish the current list, not the archived row from the receipt.
                owner = null;
            }
            if (owner is not null)
            {
                var matches = command.ArePublishedMarkers(conn, tx, owner.Documents, _kpArchiveSession, result, ct);
                return (Cursor: cursor, Owner: owner, All: ((List<ObjectRow> Objects, List<DocRow> Documents)?)null, Matches: matches);
            }
            var navigation = Workspace.ReadOwnedNavigationProjection(conn, tx, ct);
            return (Cursor: cursor, Owner: (Workspace.ScopedObjectNavigation?)null,
                All: ((List<ObjectRow> Objects, List<DocRow> Documents)?)navigation,
                Matches: command.ArePublishedMarkers(conn, tx, navigation.Documents, _kpArchiveSession, result, ct));
        }, default);
        if (!SameShell()) throw new SqlWriteDependencyException("Подключение изменилось до публикации архива КП.");
        if (generation != _estimateOpenGeneration || dataGeneration != _navigationDataGeneration ||
            mode != CurrentMode || !ReferenceEquals(pending.Page, PageHost.Content) ||
            !loaded.Cursor.IsCompletedContinuationOf(ScopedShellCursor))
        {
            _kpArchivePending = null;
            StatusText.Text = "Операция с архивом КП подтверждена журналом. Открытая страница изменилась; обновите список через F5.";
            return;
        }
        if (command.DocumentIds.Any(id => id == _openDocumentId) && PageHost.Content is EstimateView { CanTransferDocument: false })
            throw new SqlWriteDependencyException("Владелец навигации изменился во время чтения.");
        DetachArchiveMembers(command);
        if (loaded.Owner is { } fresh)
        {
            PublishScopedObjectRows(fresh);
            if (ownerCard) ShowObject(fresh.Object, fresh);
        }
        else if (loaded.All is { } navigation)
        {
            if (ownerCard) ShowEmptyPage();
            RetainScopedNavigationCursor(loaded.Cursor);
            ++_navigationDataGeneration;
            ApplyNavigationData(navigation.Objects, navigation.Documents);
        }
        RefreshNavigation();
        _kpArchivePending = null;
        StatusText.Text = loaded.Matches
            ? command.IsGroup
                ? (command.Archive ? "КП с этапами перенесено в архив" : "КП с этапами возвращено в работу")
                : (command.Archive ? "КП перенесено в архив" : "КП возвращено в работу")
            : "Операция подтверждена журналом, но текущее состояние КП уже изменилось.";
    }

    private void DetachArchiveMembers(SqlServerWorkspace.SqlKpArchiveCommand command)
    {
        if (command.DocumentIds.Any(id => id == _openDocumentId)) ShowEmptyPage();
        foreach (var id in command.DocumentIds)
        {
            _estimateCache.Remove(id);
            _estimateCacheOrder.Remove(id);
        }
    }

    private void ToggleKpArchive(DocRow doc)
    {
        // This is the legacy writer; an owned shell must never fall back to it.
        if (ScopedShellNonce is not null || PageHost.Content is EstimateView { ScopedNonce: not null } ||
            doc.Kind != "kp" || doc.IsStage || doc.StageRest ||
            _objects.FirstOrDefault(o => o.Id == doc.ObjectId && !o.Archived) is not { } parent ||
            CaptureObjectMutation(parent) is not { } captured ||
            !DocumentLocallyCurrent(doc) || !CanStartDocumentMutation(doc)) return;
        try
        {
            if (!DocumentMatchesServer(doc, captured.Revision))
                throw new InvalidOperationException("КП изменилось. Обновите список.");
            var original = new SqlServerWorkspace.KpArchiveScope(captured.Revision, doc);
            var archive = !doc.IsKpArchived;
            if (archive && (doc.BaseContractId is not null ||
                _docs.Any(d => d.StageOf == doc.Id || d.BaseContractId == doc.Id)))
                throw new InvalidOperationException("У КП есть связанные этапы или документы. Отдельное архивирование пока недоступно.");
            var title = archive ? "Архивирование КП" : "Возврат КП в работу";
            var prompt = archive
                ? $"Перенести только КП «{doc.NavigationName}» в архив?\n\nПапка и остальные документы останутся в работе. Все данные КП сохранятся."
                : $"Вернуть КП «{doc.NavigationName}» в работу в исходной папке?";
            if (MessageBox.Show(this, prompt, title, MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            if (ScopedShellNonce is not null || PageHost.Content is EstimateView { ScopedNonce: not null } ||
                !ObjectMutationCurrent(parent, captured) || !DocumentLocallyCurrent(doc) ||
                !CanStartDocumentMutation(doc))
                throw new InvalidOperationException("КП или состояние сохранения изменилось. Повторите операцию.");
            if (!SqlServerWorkspace.SetKpArchived(captured.Connection, doc.Id, archive, captured.Revision,
                    out var confirmedMarker, original)) return;

            // Prevent the old editor from remaining usable while the navigation
            // refresh runs. Its writes are settled before we discard the cache.
            if (_openDocumentId == doc.Id) ShowEmptyPage();
            _estimateCache.Remove(doc.Id);
            _estimateCacheOrder.Remove(doc.Id);
            // The archive action does not change the object or any sibling.
            var index = _docs.FindIndex(d => d.Id == doc.Id);
            if (index >= 0)
                _docs[index] = _docs[index] with { KpArchivedOn = confirmedMarker ?? "" };
            ++_navigationDataGeneration;
            RefreshNavigation();
            ReloadAndSelect(parent.Id);
            StatusText.Text = archive ? "КП перенесено в архив" : "КП возвращено в работу";
        }
        catch (Exception ex)
        {
            LogError(ex);
            MessageBox.Show(this, ex.Message, "Архив КП", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // The independently archived KP has a deliberately read-only preview:
    // no edit controls, undo, write queues or cost mutation paths are attached.
    private sealed class ArchivedKpPreview(DocRow document) : DockPanel
    {
        internal DocRow Document { get; } = document;
    }

    private async Task ShowArchivedKpAsync(DocRow doc, bool rebuildTree = false)
    {
        var nonce = ScopedShellNonce;
        if (_sqlConnectionString is not { } connection || !DocumentLocallyCurrent(doc) ||
            !CanStartDocumentMutation(doc) || PageHost.Content is EstimateView { CanTransferDocument: false }) return;
        var displayed = ScopedShellCursor;
        if (nonce is not null && displayed is null)
        {
            StatusText.Text = "Не удалось подтвердить снимок архива. Нажмите F5.";
            return;
        }
        ActivateDocumentsWorkspace();
        ResetPageSelection();
        var panel = new ArchivedKpPreview(doc) { Margin = LayoutSpacing.Get("LayoutAuxTabPageMargin") };
        var header = new StackPanel { Margin = LayoutSpacing.Get("LayoutCompactSectionGap") };
        header.Children.Add(new TextBlock { Text = doc.Title, FontSize = (double)FindResource("UiSummaryTitleSize"),
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var caption = new TextBlock { Text = "КП в архиве · загрузка…", Margin = LayoutSpacing.Get("LayoutFormStackedFieldGap") };
        header.Children.Add(caption);
        if ((nonce is null ? SqlWritesEnabled : !doc.IsStage && !doc.StageRest) &&
            _objects.Any(o => o.Id == doc.ObjectId && !o.Archived))
        {
            var linked = nonce is not null && SqlServerWorkspace.SqlKpArchiveCommand.IsLinkedHistoricalRestore(doc);
            var restore = new Button { Content = "Вернуть КП в работу…",
                IsEnabled = !linked || SqlServerWorkspace.SqlKpArchiveCommand.SelectDisplayedStages(doc, _docs) is not null,
                Style = (Style)FindResource("PythonToolbarButton"), HorizontalAlignment = HorizontalAlignment.Left };
            if (!restore.IsEnabled)
            {
                restore.ToolTip = "Не подтверждены исходное КП или юридические связи.";
                ToolTipService.SetShowOnDisabled(restore, true);
            }
            restore.Click += (_, _) =>
            {
                if (!ReferenceEquals(PageHost.Content, panel) || _openDocumentId != doc.Id ||
                    nonce != ScopedShellNonce || connection != _sqlConnectionString || !DocumentLocallyCurrent(doc)) return;
                if (nonce is null) ToggleKpArchive(doc);
                else RunOwnedKpArchive(doc, nonce);
            };
            header.Children.Add(restore);
        }
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        var grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            CanUserDeleteRows = false, RowHeaderWidth = 0, EnableRowVirtualization = true,
            EnableColumnVirtualization = true, GridLinesVisibility = DataGridGridLinesVisibility.All
        };
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        void Column(string name, string property, DataGridLength width, string? format = null)
        {
            var binding = new Binding(property) { Mode = BindingMode.OneWay };
            if (format is not null) binding.StringFormat = format;
            grid.Columns.Add(new DataGridTextColumn { Header = name, Binding = binding, Width = width });
        }
        Column("№", nameof(EstimateRow.Num), new DataGridLength(50));
        Column("Наименование", nameof(EstimateRow.Name), new DataGridLength(1, DataGridLengthUnitType.Star));
        Column("Ед.", nameof(EstimateRow.Unit), new DataGridLength(60));
        Column("Кол-во", nameof(EstimateRow.DisplayQty), new DataGridLength(90), "0.######");
        Column("Цена", nameof(EstimateRow.DisplayPrice), new DataGridLength(110), "N2");
        Column("Сумма", nameof(EstimateRow.DisplayAmount), new DataGridLength(130), "N2");
        grid.SetResourceReference(FrameworkElement.StyleProperty, "DocumentTable");
        TableColumnMenu.SetKey(grid, "archived-kp-preview");
        panel.Children.Add(grid);
        ShowPage(panel);
        _openDocumentId = doc.Id;
        SynchronizeNavigation(doc, rebuildTree);
        var generation = _estimateOpenGeneration;
        bool Current() => !_startupClosed && ScopedShellNonce == nonce && connection == _sqlConnectionString &&
            generation == _estimateOpenGeneration && _openDocumentId == doc.Id &&
            DocumentLocallyCurrent(doc) && ReferenceEquals(PageHost.Content, panel);
        try
        {
            SqlWriteFeedCursor? resultCursor = null;
            var estimate = nonce is not null
                ? await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
                {
                    resultCursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
                    var metadata = Workspace.ReadDocumentMetadata(conn, doc.Id, ct, tx);
                    RequireArchivedKpPreview(metadata, doc);
                    return EstimateReader.LoadSqlAsync(conn, doc.Id, ct, tx, includeDiscount: true)
                        .GetAwaiter().GetResult();
                }, default)
                : await Task.Run(async () =>
            {
                using var conn = await SqlServerDatabase.OpenAsync(connection, CancellationToken.None);
                var revision = SqlServerDatabase.Revision(conn);
                var metadata = Workspace.ReadDocumentMetadata(conn, doc.Id);
                RequireArchivedKpPreview(metadata, doc);
                if (string.IsNullOrWhiteSpace(revision))
                    throw new InvalidOperationException("Состояние КП изменилось. Нажмите F5.");
                var data = await EstimateReader.LoadSqlAsync(conn, doc.Id, CancellationToken.None);
                if (revision != SqlServerDatabase.Revision(conn))
                    throw new InvalidOperationException("Данные изменились во время чтения. Нажмите F5.");
                return data;
            });
            if (!Current()) return;
            if (nonce is not null && (resultCursor is not { } cursor || ScopedShellCursor is not { } required ||
                !cursor.IsCompletedContinuationOf(required)))
                throw new SqlWriteDependencyException("Изменился снимок архива. Нажмите F5.");
            grid.ItemsSource = estimate.Rows;
            caption.Text = $"КП в архиве · только просмотр · итог {Money.Format(estimate.Totals.Total)} ₽";
        }
        catch (Exception ex)
        {
            LogError(ex);
            if (Current()) caption.Text = "Не удалось открыть КП: " + ex.Message;
        }
    }
    private static void RequireArchivedKpPreview(DocRow? current, DocRow displayed)
    {
        if (!MatchesArchivedKpPreview(current, displayed))
            throw new SqlWriteDependencyException("Состояние КП изменилось. Нажмите F5.");
    }

    private static bool MatchesArchivedKpPreview(DocRow? current, DocRow displayed) =>
        current is { IsKpArchived: true } && current.Id == displayed.Id &&
        current.ObjectId == displayed.ObjectId && current.StageOf == displayed.StageOf &&
        current.StageRest == displayed.StageRest && current.KpArchivedOn == displayed.KpArchivedOn;
}
