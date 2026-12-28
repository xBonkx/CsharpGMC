using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public sealed partial class CatalogWindow
{
    private Button? _renameButton, _undoRenameButton, _deleteButton;
    private readonly Guid _renameSession = Guid.NewGuid();
    private readonly OrderedWriteGate _renameOrder = new();
    private SqlCatalogRenameCommand.Basis? _renameBasis;
    private sealed record RenameAttempt(SqlCatalogRenameCommand? Command,SqlCatalogUnusedMergeCommand? Merge,
        SqlCatalogLeafMergeCommand? Leaf,bool IsUndo,SqlWriteExecutionResult? Ack=null,SqlCatalogDeleteCommand? Delete=null)
    {
        internal ISqlWriteAdapter Adapter=>Command is not null?Command:Merge is not null?Merge:Leaf is not null?Leaf:Delete!;
        internal SqlCatalogRenameCommand.Basis Original=>Command?.Original??Merge?.Original??Leaf?.Original??Delete!.Original;
        internal SqlWriteIntent Intent=>Command?.Intent??Merge?.Intent??Leaf?.Intent??Delete!.Intent;
        internal string FixtureNonce=>Original.Nonce;
        internal SqlWriteFeedCursor ReviewedAt=>Merge?.Confirmed.Cursor??Leaf?.Confirmed.Cursor??Delete?.Confirmed.Cursor??Original.Cursor;
    }
    private RenameAttempt? _pendingRename, _renameHistory;

    private void AddOwnedRenameActions(DockPanel bar)
    {
        _renameButton = WorkspaceWindowUi.Button("Переименовать…", async (_,_) => await PrepareRenameAsync(false));
        _undoRenameButton = WorkspaceWindowUi.Button("Отменить переименование", async (_,_) => await PrepareRenameAsync(true));
        _deleteButton=WorkspaceWindowUi.Button("Удалить",async (_,_)=>await PrepareDeleteAsync());
        var buttons = WorkspaceWindowUi.Buttons(_renameButton,_undoRenameButton,_deleteButton);
        DockPanel.SetDock(buttons,Dock.Right);
        bar.Children.Add(buttons);
        SetRenameBasis(null);
        ReferenceWindowOperation.ProtectOwnerCloseWhile(this, () => _pendingRename is not null || _writing);
    }

    private bool OwnsSelectedRename(SqlServerWorkspaceNavigation.CatalogEntry entry,
        SqlServerWorkspaceNavigation.CatalogPageBasis page, SqlWriteFeedCursor cursor) =>
        !_closed && !_writing && !_previewing && _pendingRename is null && _catalogRouteCurrent() &&
        ReferenceEquals(entry,Selected) && ReferenceEquals(page,_catalogPage) &&
        ReferenceEquals(cursor,_catalogObservedCursor) && cursor.IsCompletedContinuationOf(_liveCatalogCursor?.Invoke());

    private void SetRenameBasis(SqlCatalogRenameCommand.Basis? basis)
    {
        _renameBasis = basis;
        if (_renameButton is null || _undoRenameButton is null) return;
        _renameButton.Visibility = basis is null ? Visibility.Collapsed : Visibility.Visible;
        if(_deleteButton is not null) _deleteButton.Visibility=basis?.DeleteReady==true?Visibility.Visible:Visibility.Collapsed;
        _undoRenameButton.Content = _renameHistory?.IsUndo==true ? "Повторить переименование" : "Отменить переименование";
        _undoRenameButton.Visibility = basis is not null && _renameHistory is { Command: { } own } &&
            own.Matches(basis) ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task PrepareDeleteAsync()
    {
        if(_catalogNonce is null || Selected is not {} entry || _renameBasis is not {DeleteReady:true} basis ||
            basis.Item.Id!=entry.Id || _catalogPage is not {} page || !OwnsSelectedRename(entry,page,basis.Cursor))return;
        try
        {
            SqlCatalogDeleteCommand.Review review;
            _previewing=true;
            try { review=await SqlCatalogDeleteCommand.PreviewAsync(_connectionString,basis); }
            finally { _previewing=false; }
            bool Current()=>ReferenceEquals(basis,_renameBasis) && OwnsSelectedRename(entry,page,basis.Cursor) &&
                review.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(basis.Cursor));
            if(!Current())return;
            var positions=string.Join("\n\n",review.Leaves.GroupBy(leaf=>leaf.Owner.ContractId).Select(group=>
            {
                var first=group.First();
                return $"Объект: {first.ObjectName} (ID {first.Owner.ObjectId}), КП: {first.DocumentName} (ID {first.Owner.ContractId}).\n"+
                    string.Join("\n",group.Select(leaf=>$"Раздел: {leaf.SystemName}. Позиция: «{leaf.Row.Name.Value}» ({leaf.Row.Unit.Value}), ID {leaf.Id}."));
            }));
            var message=$"Удалить «{entry.Name}» ({entry.Unit}) из справочника?\n"+
                $"История цен ({review.HistoryIds.Count} записей) будет удалена. "+
                (review.Leaves.Count==0?"Связанных позиций нет. ":$"{review.Leaves.Count} позиций потеряют привязку к справочнику, "+
                    "но сами позиции, количества и цены в КП останутся прежними. ")+
                "Удаление необратимо.\n\n"+positions;
            var command=new SqlCatalogDeleteCommand(basis,review,Guid.NewGuid(),_renameSession);
            if(!WorkspaceDeletionDialog.Confirm(this,"Удаление карточки справочника",message) || !Current())return;
            await WriteOrResolveRenameAsync(null,false,delete:command);
        }
        catch(Exception ex) { if(!_closed) WorkspaceWindowUi.Error(this,ex,"Справочник"); }
    }

    private async Task PrepareRenameAsync(bool fromHistory)
    {
        if (_catalogNonce is null || Selected is not { } entry || _renameBasis is not { } basis || basis.Item.Id != entry.Id ||
            _catalogPage is not { } page || !OwnsSelectedRename(entry,page,basis.Cursor)) return;
        try
        {
            SqlCatalogRenameCommand command;
            var undo=false;
            if (fromHistory)
            {
                if (_renameHistory is not { Ack: { } receipt, Command: { } own } prior) return;
                // Reverse only the immediately preceding owned, confirmed rename.
                // Redo is the inverse of Undo, never a replay of the initial intent.
                undo = !prior.IsUndo;
                command = own.Inverse(_renameSession,receipt,basis);
            }
            else
            {
                var values=PromptRename(entry,()=>OwnsSelectedRename(entry,page,basis.Cursor));
                if (values is not { } pair ||
                    SqlCatalogRenameCommand.FromEditor(basis,pair.Name,pair.Unit,Guid.NewGuid(),_renameSession) is not { } edit) return;
                command = edit;
                if(edit.Desired.Key!=basis.Item.Key && (basis.LeafMergeReady||basis.MergeReady||basis.HistoryMergeReady))
                {
                    SqlCatalogLeafMergeCommand.Review? leafReview=null;
                    SqlCatalogUnusedMergeCommand.Review? unusedReview=null;
                    _previewing=true;
                    try
                    {
                        if(basis.LeafMergeReady)
                            (leafReview,unusedReview)=await SqlCatalogLeafMergeCommand.PreviewAsync(_connectionString,basis,edit.Desired.Key);
                        else unusedReview=await SqlCatalogUnusedMergeCommand.PreviewAsync(_connectionString,basis,edit.Desired.Key);
                    }
                    finally { _previewing=false; }
                    if(!ReferenceEquals(basis,_renameBasis) || !OwnsSelectedRename(entry,page,basis.Cursor)) return;
                    if(leafReview is { } reviewedLeaf)
                    {
                        var review=reviewedLeaf;
                        if(!review.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(basis.Cursor))) return;
                        // Show every exact native position grouped by its
                        // actual reviewed document, not only usage counts.
                        var owners=review.Leaves.Concat(review.RetainedLeaves).GroupBy(leaf=>leaf.Owner.ContractId).ToArray();
                        var positions=string.Join("\n\n",owners.Select(group=>
                        {
                            var first=group.First();
                            return $"Объект: {first.ObjectName} (ID {first.Owner.ObjectId}), КП: {first.DocumentName} (ID {first.Owner.ContractId}).\n"+
                                string.Join("\n",group.Select(leaf=>
                                    $"Раздел: {leaf.SystemName}. Позиция: «{leaf.Row.Name.Value}» ({leaf.Row.Unit.Value}), ID {leaf.Id}. "+
                                    (leaf.Row.Catalog.MatchesNative(review.Target.Id)?"Существующая, без изменений.":"Переносится.")));
                        }));
                        var message=$"Объединить «{entry.Name}» ({entry.Unit}) с «{review.Target.Name}» ({review.Target.Unit})?\n"+
                            $"КП: {owners.Length}, переносится позиций: {review.Leaves.Count}, остаётся в целевой карточке: {review.RetainedLeaves.Count}. "+
                            (review.Leaves.Count==0?"Позиции в КП не изменятся. ":
                                "Будет изменена только привязка исходных позиций к справочнику. Наименования, количества и цены в КП останутся прежними. ")+
                            (review.History is { } history ? $"История цен: {history.SourceCount} записей в исходной, {history.TargetCount} в целевой карточке; всего {history.SourceCount+history.TargetCount} после объединения. "+
                                "Цены и реквизиты записей истории останутся прежними. " : "")+
                            "Исходная карточка будет удалена; отмены нет.\n\n"+positions;
                        var mergeLeaf=new SqlCatalogLeafMergeCommand(basis,review,edit.Desired.Key,Guid.NewGuid(),_renameSession);
                        if(!WorkspaceDeletionDialog.Confirm(this,"Объединение карточек справочника",message)) return;
                        if(!ReferenceEquals(basis,_renameBasis) || !OwnsSelectedRename(entry,page,basis.Cursor) ||
                            !review.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(basis.Cursor))) return;
                        await WriteOrResolveRenameAsync(null,false,leaf:mergeLeaf);
                        return;
                    }
                    else if(unusedReview is { } unused)
                    {
                        var review=unused;
                        if(!review.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(basis.Cursor))) return;
                        var target=review.Target;
                        var detail=review.History is { } history
                            ? $"Обе карточки без привязанных позиций. Записей истории: {history.SourceCount} и {history.TargetCount}; исходная история будет перенесена без изменения цен."
                            : "Обе карточки не используются, история цен пуста.";
                        if(MessageBox.Show(this,$"Объединить «{entry.Name}» ({entry.Unit}) с «{target.Name}» ({target.Unit})? "+
                            detail+" Исходная карточка будет удалена; отмены нет.",
                            "Справочник",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                        if(!ReferenceEquals(basis,_renameBasis) || !OwnsSelectedRename(entry,page,basis.Cursor) ||
                            !review.Cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(basis.Cursor))) return;
                        // The explicit approved pair, never a rename that turns
                        // into a merge due to a late duplicate key.
                        var merge=new SqlCatalogUnusedMergeCommand(basis,review,edit.Desired.Key,Guid.NewGuid(),_renameSession);
                        await WriteOrResolveRenameAsync(null,false,merge);
                        return;
                    }
                }
            }
            if (!ReferenceEquals(basis,_renameBasis) || !OwnsSelectedRename(entry,page,basis.Cursor)) return;
            await WriteOrResolveRenameAsync(command,undo);
        }
        catch (Exception ex) { if (!_closed) WorkspaceWindowUi.Error(this,ex,"Справочник"); }
    }

    private async Task WriteOrResolveRenameAsync(SqlCatalogRenameCommand? command,bool undo,SqlCatalogUnusedMergeCommand? merge=null,
        SqlCatalogLeafMergeCommand? leaf=null,SqlCatalogDeleteCommand? delete=null)
    {
        if (_closed || _writing || !_catalogRouteCurrent()) return;
        _writing = true;
        string? status = null;
        try
        {
            if(command is not null || merge is not null || leaf is not null || delete is not null)
            {
                var attempt=new RenameAttempt(command,merge,leaf,undo,Delete:delete);
                if (_pendingRename is not null || !ReferenceEquals(attempt.Original,_renameBasis)) return;
                var prepared = SqlWriteExecutor.Prepare(attempt.Intent,attempt.Adapter);
                var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(_renameSession,attempt.Original.Cursor.ProtocolEpoch,
                    c => Task.FromResult(SqlWriteExecutor.ExecutePrepared(_connectionString,c))));
                var ticket = _renameOrder.Reserve();
                _pendingRename = attempt;
                try
                {
                    if (!_catalogRouteCurrent() || !attempt.ReviewedAt.IsCompletedContinuationOf(_liveCatalogCursor?.Invoke()))
                        throw new SqlWriteDependencyException("Изменился владелец справочника.");
                    var result = await queue.EnqueueScoped(prepared,ticket);
                    if (!result.RequiresScopedReconciliation(_renameSession,attempt.Intent))
                    {
                        if (!result.Saved) { _pendingRename = null; throw new InvalidOperationException(result.Error ?? "Запись отклонена."); }
                        _pendingRename = _pendingRename with { Ack = result.ScopedResult };
                    }
                }
                catch
                {
                    ticket.DiscardIfUnused();
                    if (!ticket.HasQueueAdmission) _pendingRename = null;
                    throw;
                }
                finally { await queue.SealScopedAndDrainAsync(); }
            }
            var pending = _pendingRename;
            if (pending is null || !_catalogRouteCurrent()) return;
            var floor = RequireCatalogReadFloor(pending.ReviewedAt);
            var ack = pending.Ack ?? await Task.Run(() =>
                SqlWriteExecutor.ReconcileOwnedSchema32(_connectionString,pending.FixtureNonce,pending.Intent));
            if (!ReferenceEquals(pending,_pendingRename) || !_catalogRouteCurrent()) return;
            if (SqlWriteReceipt.IsConfirmedNonApplication(_renameSession,pending.Intent,ack,journalOnly:true))
            {
                _pendingRename = null;
                status = "Запись не выполнена. Данные обновлены.";
                return;
            }
            SqlWriteReceipt.RequireConfirmed(_renameSession,pending.Intent,ack);
            _pendingRename = pending = pending with { Ack = ack };
            bool matches;
            SqlWriteFeedCursor cursor;
            if(pending.Merge is { } combined)
                (matches,cursor)=await combined.ReadbackAsync(_connectionString,floor);
            else if(pending.Leaf is { } mergedLeaf)
                (matches,cursor)=await mergedLeaf.ReadbackAsync(_connectionString,floor);
            else if(pending.Delete is {} removed)
                (matches,cursor)=await removed.ReadbackAsync(_connectionString,floor);
            else
            {
                command=pending.Command!;
                var read=await command.ReadbackAsync(_connectionString,floor);
                cursor=read.Cursor;
                matches=read.Item is not null && command.Matches(new(command.FixtureNonce,read.Cursor,read.Item));
            }
            if (!ReferenceEquals(pending,_pendingRename) || !_catalogRouteCurrent() ||
                !cursor.IsCompletedContinuationOf(RequireCatalogReadFloor(floor))) return;
            _renameHistory = matches && pending.Command is not null ? pending : null;
            _pendingRename = null;
            status = matches ? pending.Delete is not null ? "Карточка удалена." : (pending.Merge is not null || pending.Leaf is not null)?"Карточки объединены.":pending.IsUndo ? "Переименование отменено." : "Переименование сохранено." :
                "Запись подтверждена журналом, но текущая позиция уже отличается.";
        }
        catch (Exception ex) { if (!_closed) WorkspaceWindowUi.Error(this,ex,"Изменение номенклатуры"); }
        finally
        {
            _writing = false;
            SetRenameBasis(null);
            if (!_closed && _catalogRouteCurrent())
            {
                if (_pendingRename is null)
                {
                    await ReloadAsync();
                    if (status is not null && !_closed) _count.Text = status;
                }
                else _count.Text = "Исход не подтверждён. Нажмите «Обновить»: только сверка, без повторной записи.";
            }
        }
    }
}
