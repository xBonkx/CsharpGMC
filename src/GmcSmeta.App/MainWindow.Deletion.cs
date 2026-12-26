using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    internal const string ScopedDocumentDeleteUnavailable =
        "Для этого документа перенос и восстановление из корзины в режиме S-01 недоступны.";

    private bool _workspaceDeletionBusy;
    private bool _workspaceDeletionUncertain;

    private bool CanDeleteWorkspace => SqlWritesEnabled && !_startupClosed &&
        !_workspaceDeletionBusy && !_workspaceDeletionUncertain;

    private bool DeletionDocumentsSettled(IEnumerable<long> ids) =>
        ids.All(id => id <= int.MaxValue && id > 0 &&
            (!_estimateCache.TryGetValue((int)id, out var editor) || editor.CanTransferDocument));

    private void InvalidateDeletedDocuments(IEnumerable<long> ids)
    {
        foreach (var id in ids)
        {
            var key = checked((int)id);
            _estimateCache.Remove(key);
            _estimateCacheOrder.Remove(key);
            Undo?.Forget(key);
        }
    }

    private async Task<T> ReadOrDeleteAsync<T>(Func<T> operation)
    {
        // Prevent navigation while the worker is preparing a snapshot or committing.
        // Modal prompts run outside this helper, with the normal WPF owner handling.
        var enabled = IsEnabled;
        IsEnabled = false;
        try { return await Task.Run(operation); }
        finally { IsEnabled = enabled; }
    }

    private void DeletionFailed(Exception ex, bool writeAttempted, IReadOnlyList<long> affected, int objectId, bool wholeObject)
    {
        LogError(ex);
        if (ex is TrashCommitUnknownException)
        {
            _workspaceDeletionUncertain = true;
            InvalidateDeletedDocuments(affected);
            if ((_openDocumentId is int open && affected.Contains(open)) ||
                (wholeObject && _selectedObject?.Id == objectId))
                ShowEmptyPage();
            WorkspaceDeletionDialog.Warn(this, "Результат удаления неизвестен", ex.Message +
                "\nНе повторяйте удаление. Проверьте папку и корзину; для следующей операции откройте программу заново.");
            _ = ReloadNavigationAfterWriteAsync(rebuildTree: true);
            return;
        }
        WorkspaceDeletionDialog.Warn(this, writeAttempted ? "Не удалось удалить" : "Удаление недоступно", ex.Message);
    }

    private async void DeleteSqlServerObjectFlow(ObjectRow obj)
    {
        if (!CanDeleteWorkspace || obj.Archived ||
            CaptureObjectMutation(obj) is not { } target) return;
        var page = PageHost.Content;
        var navigation = _estimateOpenGeneration;
        var data = _navigationDataGeneration;
        bool Current() => !_startupClosed && ObjectMutationCurrent(obj, target) &&
            navigation == _estimateOpenGeneration && data == _navigationDataGeneration &&
            ReferenceEquals(page, PageHost.Content);
        if (!DeletionDocumentsSettled(_docs.Where(d => d.ObjectId == obj.Id).Select(d => (long)d.Id)))
        {
            StatusText.Text = "Сначала завершите сохранение всех документов папки.";
            return;
        }

        _workspaceDeletionBusy = true;
        CancelEventHandler preventClose = (_, args) => args.Cancel = true;
        Closing += preventClose;
        bool attempted = false;
        IReadOnlyList<long> affected = Array.Empty<long>();
        try
        {
            StatusText.Text = "Проверка возможности восстановления папки…";
            var preview = await ReadOrDeleteAsync(() =>
                SqlServerWorkspace.PrepareObjectDelete(target.Connection, obj.Id, target.Revision));
            affected = preview.DocumentIds;
            if (!Current() || !DeletionDocumentsSettled(preview.DocumentIds)) return;

            var info = preview.Info;
            var label = WorkspaceDeletePresentation.TargetLabel(info.Name, obj.Id);
            var bullets = string.Join("\n", info.Details.Select(d => "• " + d));
            var question = $"Удалить папку «{label}» со всеми документами?\n\n" +
                (bullets.Length > 0 ? bullets : "Папка пуста.") +
                "\n\nКопия сохранится в корзине. Если работы завершены — лучше отправить папку в архив.";
            if (!WorkspaceDeletionDialog.Confirm(this, "Удаление папки", question)) return;
            if (new ConfirmDeleteDialog(label, info.Details, "карточка") { Owner = this }.ShowDialog() != true ||
                !Current() || !DeletionDocumentsSettled(preview.DocumentIds)) return;

            attempted = true;
            StatusText.Text = "Удаление папки…";
            await ReadOrDeleteAsync(() =>
            {
                SqlServerWorkspace.DeleteObject(target.Connection, obj.Id, target.Revision, preview.DocumentIds, preview.ReviewedSnapshot);
                return true;
            });
            InvalidateDeletedDocuments(preview.DocumentIds);
            _syncingNavigation = true;
            try { if (NavigationTree.SelectedItem is TreeViewItem selected) selected.IsSelected = false; }
            finally { _syncingNavigation = false; }
            _selectedObject = null;
            ShowEmptyPage();
            try { await ReloadNavigationDataAsync(); RefreshNavigation(); }
            catch (Exception ex) { LogError(ex); StatusText.Text = "Карточка удалена. Обновите список (F5)."; return; }
            StatusText.Text = "Карточка удалена. Копия сохранена в корзине.";
        }
        catch (Exception ex) { DeletionFailed(ex, attempted, affected, obj.Id, wholeObject: true); }
        finally { Closing -= preventClose; _workspaceDeletionBusy = false; }
    }

    private async void DeleteSqlServerContractFlow(DocRow doc, string? expectedRevision = null)
    {
        if (ScopedShellNonce is not null)
        {
            if (CanOfferOwnedEmptyDopTrash(doc))
                await RunOwnedEmptyDopTrashAsync(doc);
            else StatusText.Text = ScopedDocumentDeleteUnavailable;
            return;
        }
        if (!CanDeleteWorkspace || doc.IsKpArchived || doc.Locked || doc.IsStage || doc.StageRest ||
            _objects.FirstOrDefault(row => row.Id == doc.ObjectId && !row.Archived) is not { } parent ||
            CaptureObjectMutation(parent) is not { } captured || !CanStartDocumentMutation(doc)) return;
        var page = PageHost.Content;
        var navigation = _estimateOpenGeneration;
        var data = _navigationDataGeneration;
        bool Current() => !_startupClosed && ObjectMutationCurrent(parent, captured) &&
            navigation == _estimateOpenGeneration && data == _navigationDataGeneration &&
            ReferenceEquals(page, PageHost.Content) && DocumentLocallyCurrent(doc) && CanStartDocumentMutation(doc);

        _workspaceDeletionBusy = true;
        CancelEventHandler preventClose = (_, args) => args.Cancel = true;
        Closing += preventClose;
        bool attempted = false;
        try
        {
            if (!DocumentMatchesServer(doc, captured.Revision) ||
                (expectedRevision is not null && captured.Revision != expectedRevision))
                throw new InvalidOperationException("Документ изменился. Обновите список.");
            StatusText.Text = "Проверка возможности восстановления документа…";
            var info = await ReadOrDeleteAsync(() => SqlServerWorkspace.PrepareContractDeleteWithDiscard(
                captured.Connection, doc.Id, doc.ObjectId, captured.Revision));
            if (!Current()) return;

            var label = WorkspaceDeletePresentation.TargetLabel(info.Title, doc.Id);
            var objectLabel = WorkspaceDeletePresentation.TargetLabel(info.ObjectName, doc.ObjectId);
            var details = info.Details.Prepend($"объект: {objectLabel}").ToArray();
            var bullets = string.Join("\n", details.Select(d => "• " + d));
            var question = $"Удалить «{label}»?\n\n{bullets}\n\n" +
                "Все системы и позиции документа будут удалены. Копия сохранится в корзине.";
            if (info.DiscardToken is not null)
            {
                question = $"Удалить «{label}»?\n\nОбычное удаление недоступно: корзина не восстановит следующие данные:\n• " +
                    string.Join("\n• ", info.DiscardLosses) +
                    "\n\nСмета сохранится в корзине, перечисленные данные — нет.";
                details = details.Concat(info.DiscardLosses.Select(loss => "без восстановления: " + loss)).ToArray();
            }
            if (!WorkspaceDeletionDialog.Confirm(this, "Удаление", question, discard: info.DiscardToken is not null)) return;
            if (new ConfirmDeleteDialog(label, details, "документ") { Owner = this }.ShowDialog() != true ||
                !Current()) return;

            attempted = true;
            StatusText.Text = "Удаление документа…";
            await ReadOrDeleteAsync(() =>
            {
                SqlServerWorkspace.DeleteContract(captured.Connection, doc.Id, captured.Revision, doc.ObjectId, info.DiscardToken);
                return true;
            });
            InvalidateDeletedDocuments(new[] { (long)doc.Id });
            if (_openDocumentId == doc.Id) ShowEmptyPage();
            try { ReloadAndSelect(doc.ObjectId); }
            catch (Exception ex) { LogError(ex); StatusText.Text = "Документ удалён. Обновите список (F5)."; return; }
            StatusText.Text = $"Документ удалён: «{info.Title}». Копия сохранена в корзине.";
        }
        catch (Exception ex) { DeletionFailed(ex, attempted, new[] { (long)doc.Id }, doc.ObjectId, wholeObject: false); }
        finally { Closing -= preventClose; _workspaceDeletionBusy = false; }
    }
}
