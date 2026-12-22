using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedSystemCopyPreparing;

    private bool CanStartScopedSystemCopy(EditableEstimateRow? row) =>
        !_scopedSystemCopyPreparing && _estimate is { } snapshot && _scopedReadNonce is not null &&
        _scopedCursor is { IsPartial: false } && _scopedStructureIdentity is { } owner &&
        SqlSystemCopyCommand.Supports(owner) && _scopedFeedKinds?.Contains(SqlSystemCopyCommand.FixtureKind) == true &&
        ScopedStructureContextReady(snapshot) && ScopedOrderViewReady && !HasNestedCacheActivity &&
        row is not null && CommandSelectionCurrent([row]) && CopySourceSystem(row) is { } system &&
        (owner.StageOf is null || system.ParentSystemId is null && Window.GetWindow(this) is MainWindow shell &&
            shell.ScopedSystemCopyDestinations(_doc, this).Length != 0) &&
        SqlSystemCopyCommand.SupportsPlainSystem(snapshot, system.Source.SystemId);

    private async Task CopyScopedSystemAsync()
    {
        var row = EstimateGrid.SelectedItem as EditableEstimateRow;
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) || !CanStartScopedSystemCopy(row) ||
            _estimate is not { } snapshot || _scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
            _scopedStructureIdentity is not { } owner || CopySourceSystem(row) is not { } source ||
            Window.GetWindow(this) is not { } window) return;
        var sourceId = source.Source.SystemId;
        var visit = _scopedEstimateVisit;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        bool OwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(window, Window.GetWindow(this)) && visit == _scopedEstimateVisit &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            session == _scopedSession && nonce == _scopedReadNonce && owner == _scopedStructureIdentity &&
            connection == _sqlConnectionString && _scopedFeedKinds?.Contains(SqlSystemCopyCommand.FixtureKind) == true &&
            _visibleEstimateMode == "estimate" && !_inlineStagesOn && !_serverConflict &&
            _publishedEstimateRevision == _serverRevision && EstimateWriteStateCurrent() &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && ScopedOrderViewReady &&
            row is not null && CommandSelectionCurrent([row]) && ReferenceEquals(source, CopySourceSystem(row));

        Action<PendingCellOutcome>? settle = null;
        var outcome = PendingCellOutcome.Rejected;
        _scopedSystemCopyPreparing = true;
        try
        {
            var names = _rows.Where(r => r.IsSystem).Select(r => r.Name).ToArray();
            var suggested = SqlServerSystemCopy.SuggestName(source.Name, names);
            var main = window as MainWindow;
            if (owner.StageOf.HasValue && source.ParentSystemId is not null) return;
            var destinations = main is not null && source.ParentSystemId is null
                ? main.ScopedSystemCopyDestinations(_doc,this) : [];
            if (owner.StageOf.HasValue && destinations.Length == 0)
            {
                SetStatus("Нет доступного обычного КП для копирования из этапа.", true);
                return;
            }
            string name;
            if (destinations.Length != 0 && main is not null)
            {
                bool DestinationCurrent(DocRow d) => OwnerCurrent() && main.ScopedSystemCopyDestinationCurrent(_doc,this,d);
                var choose = new SystemCopyDialog(window,source.Name,suggested,[_doc,..destinations],_contractId,
                    (d,ct) => CaptureScopedCopyDestinationAsync(snapshot,sourceId,connection,nonce,owner,cursor,d,
                        () => DestinationCurrent(d),ct));
                if (choose.ShowDialog() != true || !OwnerCurrent() || choose.Target is not { } target) return;
                name = choose.NewName;
                if (target.Id != _contractId)
                {
                    if (choose.CheckedDestination is not { Destination: { } other } external ||
                        other.Identity.ContractId != target.Id || other.Identity.ObjectId != target.ObjectId ||
                        target.ObjectId != owner.ObjectId && external.CrossObjects?.Matches(owner,other.Identity) != true || !DestinationCurrent(target) || !ScopedStructureContextReady(snapshot)) return;
                    var command = await Task.Run(() =>
                    {
                        var copy = SqlSystemCopyCommand.Create(nonce,external,name,Guid.NewGuid(),session);
                        return SqlWriteExecutor.Prepare(copy.Intent,copy);
                    });
                    if (!DestinationCurrent(target) || !ScopedStructureContextReady(snapshot)) return;
                    var transferred = false;
                    try
                    {
                        await SubmitScopedEstimateAsync(command,$"Копирование в «{target.Title}»",SqlSystemCopyCommand.CopyField,name,
                            ownerBeforeAdmission: () => DestinationCurrent(target),displayAccepted: () => transferred = true);
                    }
                    finally { if (transferred) main.RefreshSystemCopyTarget(target.Id); }
                    if (visit == _scopedEstimateVisit && main.IsCurrentEstimatePage(_contractId,_objectId,this) &&
                        session == _scopedSession && nonce == _scopedReadNonce && !_serverConflict && _saveError is null &&
                        !_saveAwaitingReadback && _scopedConfirmedReadback is null && _scopedUndo.Count != 0 &&
                        ReferenceEquals(_scopedUndo[^1].Command,command))
                        SetStatus($"Система «{name}» скопирована в «{target.Title}». Отмена — в этом КП.",false);
                    return;
                }
            }
            else
            {
                var dialog = new PromptDialog("Копировать систему в текущее КП",
                    source.ParentSystemId is null ? "Название копии системы (без распределения по этапам)" : "Название копии подраздела",suggested) { Owner = window };
                if (dialog.ShowDialog() != true || !OwnerCurrent()) return;
                name = dialog.Value.Trim();
            }
            if (owner.StageOf.HasValue) return;
            var seed = _nextPendingInsertId;
            var hideParts = _ordinaryComponentsCollapsed;
            var paint = CanShowPendingInsert && EstimateTablePanel.IsVisible;
            var (shape, drafts) = await Task.Run(() =>
            {
                var layout = SqlSystemCopyCommand.CaptureDisplayed(snapshot, sourceId);
                var rows = paint && !layout.Order.Any(e => e.ParentId == sourceId)
                    ? SystemCopyDraftRows(snapshot.Rows, sourceId, name, seed, hideParts) : null;
                return (layout, rows);
            });
            if (!OwnerCurrent() || !ScopedStructureContextReady(snapshot)) return;
            if (drafts is { } block)
            {
                var display = ScopedSystemCopyDisplay(OwnerCurrent, source, seed, hideParts, block);
                settle = display.Settle;
                try { display.Begin(); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            }
            if (!OwnerCurrent()) return;
            // Run the canonical calculation alongside the native snapshot proof;
            // it does not hold a writer, mutate a draft ID, or block the dispatcher.
            var projectMoney = drafts.HasValue && CanShowScopedPriceDiscount;
            var calculating = projectMoney
                ? Task.Run(() => SqlSystemCopyCommand.PreviewLeafMoney(snapshot, sourceId, remove: false))
                : Task.FromResult<SqlSystemCopyCommand.LeafMoney?>(null);
            var basis = await SqlSystemCopyCommand.CaptureAsync(connection, nonce, owner, shape, cursor);
            if (!OwnerCurrent() || !ScopedStructureContextReady(snapshot)) return;
            var prepared = await Task.Run(() =>
            {
                var command = SqlSystemCopyCommand.Create(nonce, basis, name, Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            var money = await calculating;
            if (!OwnerCurrent() || !ScopedStructureContextReady(snapshot)) return;
            var displayMoney = ScopedCopyMoneyDisplay(snapshot, cursor, money, drafts?.Rows[0]);
            await SubmitScopedEstimateAsync(prepared,
                "Копирование системы", SqlSystemCopyCommand.CopyField, name, ownerBeforeAdmission: OwnerCurrent,
                cellOutcome: result => { outcome = result; displayMoney.Complete(result); }, displayAccepted: displayMoney.Begin);
        }
        catch (Exception ex) { if (OwnerCurrent()) SetStatus(ex.Message, true); }
        finally { _scopedSystemCopyPreparing = false; NotifyPendingCellOutcome(settle, outcome); }
    }

    private async Task<SqlSystemCopyCommand.Basis?> CaptureScopedCopyDestinationAsync(EstimateDocument snapshot,
        int source, string connection,string nonce,SqlSectionIdentity owner,SqlWriteFeedCursor cursor,DocRow target,
        Func<bool> current,CancellationToken ct)
    {
        if (!current() || !ScopedStructureContextReady(snapshot)) return null;
        var shape = await Task.Run(() => SqlSystemCopyCommand.CaptureDisplayed(snapshot,source,owner.StageOf.HasValue),ct);
        if (!current() || !ScopedStructureContextReady(snapshot)) return null;
        SqlSystemCopyCommand.ReviewedOwners? pair = target.ObjectId == owner.ObjectId ? null :
            new(owner.ContractId,owner.ObjectId,target.Id,target.ObjectId);
        var basis = await SqlSystemCopyCommand.CaptureAsync(connection,nonce,owner,shape,cursor,ct,target,pair);
        return !ct.IsCancellationRequested && current() && ScopedStructureContextReady(snapshot) ? basis : null;
    }

    private (Action Begin, Action<PendingCellOutcome> Complete) ScopedCopyMoneyDisplay(EstimateDocument source,
        SqlWriteFeedCursor cursor, SqlSystemCopyCommand.LeafMoney? money, EditableEstimateRow? draft)
    {
        var visit = _scopedEstimateVisit;
        var session = _scopedSession;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        bool DisplayOwner() => !_detached && IsLoaded && IsVisible && visit == _scopedEstimateVisit &&
            session == _scopedSession && nonce == _scopedReadNonce && connection == _sqlConnectionString &&
            ReferenceEquals(source, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true && _scopedFeedCursor.Version == cursor.Version &&
            _visibleEstimateMode == "estimate" && EstimateTablePanel.IsVisible && !_serverConflict &&
            _publishedEstimateRevision == _serverRevision;
        var display = ScopedDocumentMoneyDisplay(source, money?.Money, DisplayOwner, row =>
            money is not null && money.Parent == row.Source.SystemId ? money.ParentAmount : null);
        return (Begin, display.Complete);
        void Begin()
        {
            if (money is null || !DisplayOwner() || !CanShowScopedPriceDiscount) return;
            display.Begin();
            if (draft is { IsSystem: true, IsPendingInsert: true } && DisplayOwner())
                draft.SetEditAmountPreview(false, money.LeafAmount);
        }
    }

    private (Action Begin, Action<PendingCellOutcome> Settle) ScopedSystemCopyDisplay(
        Func<bool> owner, EditableEstimateRow source, int seed, bool hideParts, (List<EditableEstimateRow> Rows, int Next) block) =>
        ScopedInsertBlockDisplay(owner, visible =>
        {
            // The native copy is immediately after its source leaf, including a leaf subsection.
            if (_nextPendingInsertId != seed || hideParts != _ordinaryComponentsCollapsed ||
                !EstimateTablePanel.IsVisible || !visible.Contains(source)) return null;
            var at = PendingInsertIndex(visible, source.Source.SystemId, null);
            if (at < 0) return null;
            _nextPendingInsertId = block.Next;
            return (at, block.Rows);
        });

    // Only the already-admitted leaf graph is mirrored. Generated headings and numbering are
    // deliberately not guessed. All draft IDs, including component-parent links, stay local.
    internal static (List<EditableEstimateRow> Rows, int Next)? SystemCopyDraftRows(
        IReadOnlyList<EstimateRow> source, int system, string name, int next, bool hideParts)
    {
        if (next >= 0 || name.Length is < 1 or > 255) return null;
        var rows = new List<EditableEstimateRow>();
        var section = next;
        var roots = new Dictionary<int, int>();
        var headerSeen = false;
        foreach (var row in source)
        {
            if (row.SystemId != system || hideParts && row.IsSub) continue;
            if (next == int.MinValue) return null;
            var id = next--;
            int? parent = null;
            if (row.IsSystem)
            {
                if (headerSeen) return null;
                headerSeen = true;
            }
            else if (!headerSeen || row.OutOfKp || row.IsAreaSummary) return null;
            else if (row.ParentPositionId is int oldParent)
            {
                if (!row.IsSub || !roots.TryGetValue(oldParent, out var mapped)) return null;
                parent = mapped;
            }
            else if (row.IsSub || !roots.TryAdd(row.Id, id)) return null;
            var draft = new EditableEstimateRow(row with { Id = id, SystemId = section, ParentPositionId = parent,
                Name = row.IsSystem ? name : row.Name, Num = "", Amount = 0m })
                { IsPendingInsert = true, IsAmountPending = true, DisplayNum = "…" };
            if (!row.IsSystem && !row.IsSub)
            {
                try { draft.SetEditAmountPreview(false, row.Amount,
                    row.WorkPrice is decimal rate && rate != 0m ? row.Qty * rate : null); }
                catch (OverflowException) { /* unchanged writer; leave dependent amount pending */ }
            }
            rows.Add(draft);
        }
        return headerSeen ? (rows, next) : null;
    }

    private bool CanDeleteOwnScopedSystemCopy(EditableEstimateRow? row) =>
        row is { IsSystem: true } &&
        ReferenceEquals(EstimateGrid.SelectedItem, row) && CommandSelectionCurrent([row]) &&
        _estimate is { } snapshot && ScopedStructureContextReady(snapshot) && ScopedOrderViewReady &&
        !HasNestedCacheActivity && ScopedHistoryReady(undo: true) &&
        _scopedUndo[^1] is { Command.Adapter: SqlSystemCopyCommand copy } previous &&
        copy.MatchesOwnCreatedCopy(row.Source.SystemId, _scopedSession, previous.Result);

    private async Task DeleteOwnScopedSystemCopyAsync(EditableEstimateRow row)
    {
        if (!CanDeleteOwnScopedSystemCopy(row) || Window.GetWindow(this) is not { } window) return;
        var previous = _scopedUndo[^1];
        var snapshot = _estimate;
        var visit = _scopedEstimateVisit;
        var source = row.Source;
        var name = row.Name;
        bool TargetCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            ReferenceEquals(window, Window.GetWindow(this)) && _visibleEstimateMode == "estimate" &&
            visit == _scopedEstimateVisit && ReferenceEquals(snapshot, _estimate) &&
            ReferenceEquals(row.Source, source) && row.Name == name &&
            ReferenceEquals(EstimateGrid.SelectedItem, row) && CommandSelectionCurrent([row]) &&
            _scopedUndo.Count != 0 && ReferenceEquals(_scopedUndo[^1].Command, previous.Command) &&
            ReferenceEquals(_scopedUndo[^1].Result, previous.Result);
        if (!TargetCurrent() || MessageBox.Show(window,
            $"Удалить свою копию «{name}» со всеми скопированными строками? Исходная система останется.",
            "Удалить свою копию системы", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes || !TargetCurrent() || !CanDeleteOwnScopedSystemCopy(row)) return;
        try
        {
            await TryRunScopedSystemCopyHistoryAsync(undo: true, previous, TargetCurrent, source.SystemId);
        }
        catch (Exception ex) { if (TargetCurrent()) SetStatus(ex.Message, true); }
    }

    private bool ScopedCopyHistoryTargetCurrent(SqlSystemCopyCommand copy) => Window.GetWindow(this) is MainWindow shell &&
        shell.ScopedSystemCopyHistoryTargetCurrent(_doc,this,copy);

    private async Task<bool> TryRunScopedSystemCopyHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous,
        Func<bool>? commandOwner = null, long? expectedRemovedCopy = null)
    {
        if (previous.Command.Adapter is not SqlSystemCopyCommand command) return false;
        var steps = undo ? _scopedUndo : _scopedRedo;
        var visit = _scopedEstimateVisit;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var snapshot = _estimate;
        var cursor = _scopedCursor;
        var shell = Window.GetWindow(this) as MainWindow;
        bool DestinationCurrent() => command.OtherContract is null || shell is not null &&
            ReferenceEquals(shell,Window.GetWindow(this)) && ScopedCopyHistoryTargetCurrent(command);
        if (!DestinationCurrent()) { SetStatus("Назначение недоступно для истории копирования. Сверьте оба КП.",true); return true; }
        bool Current() => commandOwner?.Invoke() != false && DestinationCurrent() && steps.Count != 0 &&
            ReferenceEquals(steps[^1].Command, previous.Command) &&
            ReferenceEquals(steps[^1].Result, previous.Result) && visit == _scopedEstimateVisit &&
            session == _scopedSession && command.FixtureNonce == _scopedReadNonce && connection == _sqlConnectionString &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            _scopedFeedKinds?.Contains(SqlSystemCopyCommand.FixtureKind) == true &&
            !_detached && IsLoaded && IsVisible && IsEnabled && _visibleEstimateMode == "estimate" &&
            !_inlineStagesOn && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
        if (!Current() || snapshot is null || cursor is null || !ScopedStructureContextReady(snapshot)) return true;
        if (_scopedSystemCopyPreparing) return true;
        Action<PendingCellOutcome>? redoSettle = null;
        EditableEstimateRow? redoHeading = null;
        int? redoSource = null;
        _scopedSystemCopyPreparing = true;
        try
        {
            if (!undo && command.OtherContract is null && CanShowPendingInsert && EstimateTablePanel.IsVisible)
            {
                var seed = _nextPendingInsertId;
                var hideParts = _ordinaryComponentsCollapsed;
                var draft = await Task.Run<(int Source, (List<EditableEstimateRow> Rows, int Next) Block)?>(() =>
                    command.DisplayedRedo(snapshot, session, previous.Result) is { } source &&
                    SystemCopyDraftRows(snapshot.Rows, source.Source, source.Name, seed, hideParts) is { } block
                        ? (source.Source, block) : null);
                if (!Current() || !ScopedStructureContextReady(snapshot)) return true;
                if (draft is { } copy && _rows.FirstOrDefault(r => r.IsSystem &&
                        r.Source.SystemId == copy.Source) is { } anchor)
                {
                    var display = ScopedSystemCopyDisplay(Current, anchor, seed, hideParts, copy.Block);
                    redoSettle = display.Settle;
                    redoHeading = copy.Block.Rows[0];
                    redoSource = copy.Source;
                    try { display.Begin(); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
                }
            }
            if (Current() && ScopedStructureContextReady(snapshot))
                await RunHistoryAsync();
        }
        finally
        {
            _scopedSystemCopyPreparing = false;
            // A pre-admission refusal or SQL proof failure may not call cellOutcome.
            NotifyPendingCellOutcome(redoSettle, PendingCellOutcome.Rejected);
        }
        return true;

        async Task RunHistoryAsync()
        {
            var next = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, command.FixtureNonce, (conn, tx, token) =>
            {
                var live = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, cursor);
                if (!live.IsCompletedContinuationOf(cursor)) throw SqlSystemCopyCommand.Changed();
                return command.CreateHistory(conn, tx, session, previous.Result, Guid.NewGuid(), token);
            }, default);
            if (!Current() || !ScopedStructureContextReady(snapshot)) return;
            if (expectedRemovedCopy is long id && !next.RemovesCopyWithId(id)) throw SqlSystemCopyCommand.Changed();
            var projectMoney = CanShowScopedPriceDiscount;
            var (removed, money, prepared) = await Task.Run(() =>
            {
                var removal = undo ? next.DisplayedRemoval(snapshot) : null;
                return (removal, projectMoney && (removal ?? redoSource) is int leaf
                    ? SqlSystemCopyCommand.PreviewLeafMoney(snapshot, leaf, remove: undo) : null, SqlWriteExecutor.Prepare(next.Intent, next));
            });
            if (!Current() || !ScopedStructureContextReady(snapshot)) return;
            var displayMoney = ScopedCopyMoneyDisplay(snapshot, cursor, money, redoHeading);
            var grid = EstimateGrid;
            var selected = grid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
            var primary = grid.SelectedItem as EditableEstimateRow;
            var current = grid.CurrentCell;
            var visible = grid.ItemsSource as IList<EditableEstimateRow>;
            List<EditableEstimateRow>? kept = null;
            object? published = null;
            bool DisplayCurrent() => !_detached && visit == _scopedEstimateVisit && ReferenceEquals(snapshot, _estimate) &&
                session == _scopedSession && EstimateTablePanel.IsVisible && CanShowPendingInsert;
            void HideOwnCopy()
            {
                // Admission has pinned the confirmed selected copy; only now may the view
                // remove its selected row. The DB checks/undo still use the receipt, not the grid.
                if (!undo) { displayMoney.Begin(); return; }
                if (removed is not int id || visible is null || !DisplayCurrent() ||
                    !ReferenceEquals(visible, grid.ItemsSource) || !visible.Any(r => r.IsSystem && r.Source.SystemId == id))
                    return;
                kept = visible.Where(r => r.Source.SystemId != id).ToList();
                if (EstimateGridRowUpdates.PublishFull(grid, kept, reuseSource: true, preserveViewport: true,
                    preserveAllSelection: true))
                {
                    published = grid.ItemsSource;
                    displayMoney.Begin();
                }
            }
            void RestoreOwnCopy(PendingCellOutcome result)
            {
                displayMoney.Complete(result);
                NotifyPendingCellOutcome(redoSettle, result);
                redoSettle = null;
                if (result == PendingCellOutcome.Confirmed || kept is null || !DisplayCurrent() ||
                    !ReferenceEquals(published, grid.ItemsSource) || grid.ItemsSource is not IList<EditableEstimateRow> shown ||
                    !GridRowSequence.SameReferences(shown, kept)) return;
                // Do not steal a selection made by the operator during SQL. Use current
                // authoritative rows/filters, never restore an old document into a new tab.
                var restoreSelection = grid.SelectedItems.Count == 0;
                if (ApplyFilter(deleteReadback: true) && restoreSelection && grid.SelectedItems.Count == 0)
                    GridSelectionScope.RestoreResolvedRows(grid, selected, primary, current.Item as EditableEstimateRow,
                        current.Column, DisplayCurrent);
            }
            if (next.OtherContract is long destination)
            {
                // Both the history step and its readback belong to the source editor;
                // only the other document's checked copy changes. Never paint a local removal/redo.
                var transferred = false;
                try
                {
                    await SubmitScopedEstimateAsync(prepared,undo ? "Отмена копирования в другое КП" : "Повтор копирования в другое КП",
                        SqlSystemCopyCommand.CopyField,"Проверенная междокументная копия",undo ? -1 : 1,
                        ownerBeforeAdmission: Current,displayAccepted: () => transferred = true);
                }
                finally { if (transferred) shell!.RefreshSystemCopyTarget(checked((int)destination)); }
                return;
            }
            await SubmitScopedEstimateAsync(prepared,
                undo ? "Отмена копирования системы" : "Повтор копирования системы",
                SqlSystemCopyCommand.CopyField, "Проверенная собственная копия", undo ? -1 : 1, ownerBeforeAdmission: Current,
                displayAccepted: HideOwnCopy, cellOutcome: RestoreOwnCopy);
        }
    }
}
