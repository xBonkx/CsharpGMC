using SqlEmptyDopTrashRestoreCommand = GmcSmeta.Core.Db.SqlServerTrash.SqlEmptyDopTrashRestoreCommand;
using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private async Task<InlineStagesSnapshot> ReadScopedInlineStagesAsync(string nonce, CancellationToken token)
    {
        var estimate = _estimate ?? throw new InvalidOperationException("Нет полного КП.");
        var revision = _serverRevision;
        var cursor = _scopedCursor ?? throw new InvalidOperationException("Нет курсора S-01.");
        var observed = _scopedStageObservedCursor;
        var feed = _scopedFeedCursor;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var session = _scopedSession;
        var floor = cursor;
        foreach (var previous in new[] { observed, feed })
        {
            if (previous is null || floor.IsCompletedContinuationOf(previous)) continue;
            if (!previous.IsCompletedContinuationOf(floor))
                throw new SqlWriteDependencyException("Изменилось поколение журнала этапов.");
            floor = previous;
        }
        bool Current() => !token.IsCancellationRequested && !_detached && _inlineStagesOn &&
            _scopedReadNonce == nonce && _sqlConnectionString == connection && _contractId == contract &&
            _scopedSession == session && ReferenceEquals(estimate, _estimate) && revision == _serverRevision &&
            ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(observed, _scopedStageObservedCursor) &&
            ReferenceEquals(feed, _scopedFeedCursor);
        var linkedSource=CaptureLinkedMoneySource(connection,nonce,floor,navigation:false);
        await _inlineStagesReadGate.WaitAsync(token);
        SqlServerStages.ScopedDistribution data;
        try
        {
            if (!Current()) throw new SqlWriteDependencyException("Контекст этапов изменился.");
            data = await SqlServerStages.CaptureOwnedStageDistributionAsync(
                connection, nonce, contract, floor, token,linkedSource);
        }
        finally { _inlineStagesReadGate.Release(); }
        // The stage table is a coherent independent Snapshot. Compare the
        // actual displayed parent membership and quantities, not a global rev.
        var snapshot = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var roots = estimate.Rows.Where(r => !r.IsSystem && !r.IsSub && !r.OutOfKp)
                .ToDictionary(r => (long)r.Id);
            if (!data.Cursor.IsCompletedContinuationOf(floor) || roots.Count != data.Rows.Count ||
                data.Rows.Any(r => !roots.TryGetValue(r.SrcId, out var root) ||
                    root.SystemId != r.SystemId || root.Qty != r.Qty || root.Price != r.Price ||
                    root.Name != r.Name || root.Unit != r.Unit))
                throw new SqlWriteDependencyException("Полное КП изменилось; обновите документ и распределение.");
            var stages = data.Stages.ToList();
            return new InlineStagesSnapshot(stages, data.Rows.ToDictionary(r => checked((int)r.SrcId)),
                data.Remaining, data.Totals.ToDictionary(t => (long)t.Id, t => t.Total), revision,
                StageAllocationPresentation.IndexSourcesBySystem(data.Rows.Select(r => (r.SystemId, r.SrcId))),
                StageAllocationPresentation.Summarize(stages.Count,
                    data.Rows.Select(r => (r.Price, r.Rest, (IReadOnlyList<decimal>)r.PerStage)), out var allocationAmounts),
                data.FullMutationProblem, allocationAmounts,
                ScopedCursor: data.Cursor, FeedHistoryLost: data.HistoryLost);
        }, token);
        if (!Current())
            throw new SqlWriteDependencyException("Полное КП изменилось; обновите документ и распределение.");
        return snapshot;
    }

    private bool ScopedStageReady(InlineStagesSnapshot snapshot, bool forCreation = false, bool forDeletion = false) =>
        _estimate is { } estimate && ScopedEstimateReady(estimate) && _inlineStagesOn &&
        _visibleEstimateMode == "estimate" && !_inlineStagesLoading && !_inlineStageCommandBusy &&
        ReferenceEquals(snapshot, _inlineStagesData) && snapshot.ScopedCursor is { } cursor &&
        cursor.IsCompletedContinuationOf(_scopedCursor) && snapshot.Revision == _serverRevision &&
        (forCreation ? ScopedStageCreationContextCurrent(snapshot) :
         forDeletion ? ScopedStageDeletionContextCurrent(snapshot) : InlineStageParentEditable(snapshot));

    private bool ScopedStageCreationContextCurrent(InlineStagesSnapshot snapshot) =>
        snapshot.FullMutationProblem is null && !_stageReadbackRequired &&
        _estimate is { Locked: false } && _isKp &&
        _doc is { Kind: "kp", StageOf: null, StageRest: false, Locked: false, IsKpArchived: false, BaseContractId: null } &&
        _scopedFeedKinds?.Contains(SqlStageCreationCommand.FixtureKind) == true &&
        _stageEditSession is null && !HasActiveEstimateEdit() &&
        !HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm: true);

    private bool CanCreateScopedInlineStage(InlineStagesSnapshot snapshot) =>
        !HasUnsettledCacheWrites && ScopedStageReady(snapshot, forCreation: true);

    private bool ScopedStageDeletionContextCurrent(InlineStagesSnapshot snapshot) =>
        snapshot.FullMutationProblem is null && !_stageReadbackRequired &&
        _doc is { Kind: "kp", StageOf: null, StageRest: false, Locked: false, IsKpArchived: false,
            BaseContractId: null } && _estimate is { Locked: false } &&
        _scopedFeedKinds?.Contains(SqlStageRestoreCommand.FixtureKind) == true && _stageEditSession is null &&
        !HasActiveEstimateEdit() && !HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm: true);

    private bool CanDeleteScopedInlineStage(InlineStagesSnapshot snapshot, SqlServerStages.StageInfo stage) =>
        stage.Id is > 0 and <= int.MaxValue && stage.StageSum is null &&
        (stage.Rest ? ReferenceEquals(snapshot.Rest, stage) && stage.Locked && stage.EmptyAutomaticRestCandidate &&
            snapshot.Metrics.UnassignedCount == 0 && snapshot.Stages.All(s => !s.Locked && s.StageSum is null) :
            !stage.Locked && snapshot.Stages.Any(item => ReferenceEquals(stage, item))) &&
        _scopedFeedKinds?.Contains(SqlStageDeleteCommand.FixtureKind) == true && !HasUnsettledCacheWrites &&
        ScopedStageReady(snapshot, forDeletion: true) && Window.GetWindow(this) is MainWindow main &&
        main.IsCurrentEstimatePage(_contractId, _objectId, this);

    private Func<bool> CaptureScopedStageOwner(InlineStagesSnapshot? snapshot, string nonce, bool forOwnSubmission = false)
    {
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var session = _scopedSession;
        var estimate = _estimate;
        var window = Window.GetWindow(this);
        var version = _inlineStagesVersion;
        // A tab round-trip can keep the stage snapshot. Observe the existing
        // visibility generations as well as stage-mode and refresh changes.
        var visits = (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit);
        var cursor = _scopedCursor;
        var observed = _scopedStageObservedCursor;
        var feed = _scopedFeedCursor;
        return () => _inlineStagesVersion == version && _scopedSession == session &&
            visits == (_materialsFeedVisit, _summaryFeedVisit, _totalsFeedVisit) &&
            _scopedReadNonce == nonce && _sqlConnectionString == connection && _contractId == contract &&
            window is not null && ReferenceEquals(window, Window.GetWindow(this)) &&
            ReferenceEquals(estimate, _estimate) && ReferenceEquals(cursor, _scopedCursor) &&
            ReferenceEquals(observed, _scopedStageObservedCursor) && ReferenceEquals(feed, _scopedFeedCursor) &&
            (forOwnSubmission ? snapshot is null && estimate is not null && !_detached && IsLoaded && IsVisible &&
                IsEnabled && _scopedWritePending && Volatile.Read(ref _pendingWrites) == 1 && ScopedQueuePending == 0 :
                snapshot is null ? estimate is not null && ScopedEstimateReady(estimate) : CanRunInlineStageCommand(snapshot));
    }

    private static bool IsScopedStageCommand(ISqlWriteAdapter adapter) =>
        adapter is SqlStageCreationCommand or SqlStageRenameCommand or SqlStageAllocationCommand or SqlStageTargetCommand
            or SqlStageDeleteCommand or SqlStageRestoreCommand;

    internal async Task OpenScopedStageTrashAsync()
    {
        Func<bool>? owner = null;
        try
        {
            if (_scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
                _estimate is not { } estimate || !ScopedEstimateReady(estimate) || !CanTransferDocument)
                throw new SqlWriteDependencyException("Завершите текущие правки и сверку перед открытием корзины S-01.");
            if (Window.GetWindow(this) is not { } window) return;
            var session = _scopedSession;
            var launchOwner = CaptureScopedStageOwner(null, nonce);
            // Returning to the same cached view is not the same dialog visit.
            var retired = false;
            void RetireOwner(object sender, RoutedEventArgs e) => retired = true;
            void RetireVisibility(object sender, DependencyPropertyChangedEventArgs e)
            {
                if (e.NewValue is false) retired = true;
            }
            owner = () => !retired && launchOwner() && CanTransferDocument;
            if (!owner()) return;
            TrashWindow dialog;
            Unloaded += RetireOwner;
            IsVisibleChanged += RetireVisibility;
            try
            {
                var floor = SqlFeedSnapshot.RequireRecoveryBasis(cursor, _scopedFeedCursor);
                floor = SqlFeedSnapshot.RequireRecoveryBasis(floor, _scopedStageObservedCursor);
                dialog = new TrashWindow(_sqlConnectionString, nonce, 0, cursor.ProtocolEpoch,
                    scopedReadCurrent: owner, scopedReadFloor: floor) { Owner = window };
                if (dialog.ShowDialog() != true) return;
            }
            finally
            {
                Unloaded -= RetireOwner;
                IsVisibleChanged -= RetireVisibility;
            }
            if (!owner()) return;
            if(dialog.ScopedForgetBatch is { } ordinaryBatch)
            {
                var forget=SqlTrashForgetCommand.CreateOwnedBatchSchema32(nonce,ordinaryBatch,Guid.NewGuid(),session);
                await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(forget.Intent,forget),
                    "Окончательное удаление из корзины","trash_snapshot",$"Выбранные записи: {ordinaryBatch.Count}");
                return;
            }
            if (dialog.ScopedForgetSelection is { } discard)
            {
                var forget = SqlTrashForgetCommand.CreateOwnedSchema32(nonce, discard, Guid.NewGuid(), session);
                await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(forget.Intent, forget),
                    "Окончательное удаление из корзины", "trash_snapshot", discard.Entry.Title);
                return;
            }
            if (dialog.ScopedEmptyDopSelection is { } paired)
            {
                var restore = new SqlEmptyDopTrashRestoreCommand(nonce, paired, Guid.NewGuid(), session);
                var prepared = SqlWriteExecutor.Prepare(restore.Intent, restore);
                var submissionOwner = CaptureScopedStageOwner(null, nonce, forOwnSubmission: true);
                Unloaded += RetireOwner;
                IsVisibleChanged += RetireVisibility;
                try
                {
                    await SubmitScopedEstimateAsync(prepared, "Восстановление допсоглашения", "empty_dop_restored",
                        paired.Entry.Title, ownerBeforeAdmission: () => !retired && submissionOwner() &&
                            (Window.GetWindow(this) is not MainWindow shell || shell.CanStartScopedTrashLifecycle(restore, this)));
                }
                finally
                {
                    Unloaded -= RetireOwner;
                    IsVisibleChanged -= RetireVisibility;
                }
                return;
            }
            if (dialog.ScopedStandaloneSelection is { } standalone)
            {
                // A settled unrelated estimate does not need its own financial
                // readback for a shell-owned, independently restored document.
                if (window is MainWindow shell && CaptureSettledRestoreOwner(standalone) is {} retained &&
                    await shell.TryRunSettledIndependentRestoreAsync(nonce,standalone,this,retained))
                    return;
                var restore = SqlStandaloneTrashRestoreCommand.CreateOwnedSchema32(nonce, standalone, Guid.NewGuid(), session);
                await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(restore.Intent, restore),
                    "Восстановление из корзины", "trash_restored", standalone.Entry.Title);
                return;
            }
            var batch=dialog.ScopedRestoreBatch;
            if (dialog.ScopedSelection is not { } original)
            {
                if(batch is null) return;
                original=batch.Common;
            }
            if (original.Group.Epoch != _scopedCursor?.ProtocolEpoch ||
                (original.Snapshot.FullId == _contractId &&
                    (original.Snapshot.ObjectId != _objectId ||
                    (_inlineStagesOn && (_inlineStagesData is not { } stages ||
                        !(ScopedStageReady(stages) || ScopedStageReady(stages, forDeletion: true)) ||
                        !MatchesScopedStageMembers(stages, original.Group))))))
                throw new SqlWriteDependencyException("Контекст КП или распределение изменились. Повторите выбор после обновления.");
            var command = batch is null?SqlStageRestoreCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session):
                SqlStageRestoreCommand.CreateOwnedBatchSchema32(nonce,batch,Guid.NewGuid(),session);
            var restoreOwner = CaptureScopedStageOwner(null, nonce, forOwnSubmission: true);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                original.RestDeletion is not null ? "Восстановление пустого остатка" :
                    batch is null?"Восстановление этапа":"Восстановление этапов","stage_restored",
                batch is null?original.Snapshot.Name:$"Этапов: {batch.Members.Count}",
                ownerBeforeAdmission: original.RestDeletion is null ? null : () => !retired && restoreOwner() &&
                    Window.GetWindow(this) is MainWindow shell && shell.CanStartScopedTrashLifecycle(command, this));
        }
        catch (Exception ex) { if (owner?.Invoke() != false) SetStatus("Корзина этапов: " + ex.Message, true); }
    }

    private bool CanReverseScopedConditionalHistory(SqlWritePreparedCommand prepared, SqlWriteExecutionResult result)
    {
        // Stage allocation and money have intentionally irreversible shapes.
        // Rate transfers also require their exact inverse factory. Do not put
        // an unusable entry above earlier history, in either history direction.
        try
        {
            if (prepared.Adapter is SqlStageAllocationCommand allocation)
                _ = allocation.CreateInverse(_scopedSession, result, Guid.NewGuid());
            else if (prepared.Adapter is SqlStageTargetCommand money)
                _ = money.CreateInverse(_scopedSession, result, Guid.NewGuid());
            else if (prepared.Adapter is SqlStageDeleteCommand { IsEmptyRest: true })
                return SqlWriteReceipt.IsConfirmed(_scopedSession, prepared.Intent, result);
            else if (prepared.Adapter is SqlServerRateTransfer.OwnedCommand rates)
                _ = rates.CreateInverse(Guid.NewGuid(), _scopedSession, result);
            else return false;
            return true;
        }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }
        catch (OverflowException) { return false; }
    }

    private async Task UndoOwnEmptyRestAsync(SqlStageDeleteCommand deletion,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step)
    {
        if (_scopedReadNonce is not { } nonce || _scopedSession != deletion.Intent.ClientSessionId ||
            Window.GetWindow(this) is not MainWindow main || !main.IsCurrentEstimatePage(_contractId, _objectId, this)) return;
        var owner = CaptureScopedStageOwner(null, nonce);
        var admissionOwner = CaptureScopedStageOwner(null, nonce, forOwnSubmission: true);
        bool OriginalStep() => _scopedUndo.Count != 0 && ReferenceEquals(_scopedUndo[^1].Command, step.Command) &&
            ReferenceEquals(_scopedUndo[^1].Result, step.Result) && main.IsCurrentEstimatePage(_contractId, _objectId, this) &&
            _scopedFeedKinds?.Contains(SqlStageRestoreCommand.FixtureKind) == true;
        var inverse = await SqlStageRestoreCommand.CaptureOwnEmptyRestAsync(_sqlConnectionString, deletion,
            step.Result, _scopedSession, Guid.NewGuid());
        if (!owner() || !OriginalStep() || !ScopedHistoryReady(true)) return;
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(inverse.Intent, inverse), "Отмена удаления пустого остатка",
            "stage_restored", "Остаток", historyDirection: -1,
            ownerBeforeAdmission: () => admissionOwner() && OriginalStep() && main.CanStartScopedTrashLifecycle(inverse, this));
    }

    private static bool MatchesScopedStageMembers(InlineStagesSnapshot snapshot, SqlStageCreationCommand.Original original)
    {
        var displayed = snapshot.Stages.AsEnumerable();
        if (snapshot.Rest is { } rest) displayed = displayed.Append(rest);
        return original.Members.SequenceEqual(displayed.OrderBy(s => s.Id)
            .Select(s => new SqlStageCreationCommand.Member(s.Id, s.No, s.Rest, s.Locked, s.Name, s.StageSum is not null)));
    }

    private static bool MatchesScopedAllocation(InlineStagesSnapshot snapshot, SqlStageAllocationCommand.Original original,
        IReadOnlyList<long>? selected, SqlServerStages.StageTableRow? predecessor = null)
    {
        if (!MatchesScopedStageMembers(snapshot, original.Group) ||
            !(selected ?? snapshot.Rows.Keys.Select(id => (long)id).OrderBy(id => id).ToArray())
                .OrderBy(id => id).SequenceEqual(original.Rows.Select(r => r.Id).OrderBy(id => id))) return false;
        var targetStages = original.TargetStages.ToHashSet();
        foreach (var row in original.Rows)
        {
            var shown = predecessor is not null && predecessor.SrcId == row.Id
                ? predecessor : snapshot.Rows.GetValueOrDefault(checked((int)row.Id));
            if (shown is null || row.Source[0].SystemId != shown.SystemId ||
                row.Source[0].DisplayQuantity != shown.Qty ||
                shown.PerStage.Length != snapshot.Stages.Count ||
                shown.StageFormulas.Count != snapshot.Stages.Count) return false;
            var amounts = row.Allocations.ToDictionary(q => q.Stage,
                q => q.Quantity.Value is double value ? Money.FromDouble(value) : 0m);
            var remaining = shown.Qty;
            for (var i = 0; i < snapshot.Stages.Count; i++)
            {
                var stage = snapshot.Stages[i].Id;
                var quantity = amounts.GetValueOrDefault(stage);
                if (shown.PerStage[i] != quantity) return false;
                remaining -= quantity;
                if (!targetStages.Contains(stage)) continue;
                var root = row.Destination(stage).FirstOrDefault();
                var formula = EstimateCellFormula.Read(root?.RawFormulas ?? "", "qty");
                if (formula != shown.StageFormulas[i]) return false;
            }
            // Compare the exact displayed signed remainder used by the same
            // StageBatchPlanner; do not silently clamp over-allocation.
            if (remaining != shown.Rest) return false;
        }
        return true;
    }

    private async Task SubmitScopedStageAsync(InlineStagesSnapshot snapshot, SqlWritePreparedCommand prepared,
        string caption, string field, string input, Func<bool>? current = null)
    {
        if (current is not null && !current()) return;
        if (!ScopedStageReady(snapshot) || HasActiveEstimateEdit())
            throw new SqlWriteDependencyException("Распределение изменилось или редактор ещё открыт.");
        await SubmitScopedEstimateAsync(prepared, caption, field, input);
    }

    private async Task CreateScopedStageAsync(InlineStagesSnapshot snapshot, bool rest)
    {
        if (_scopedReadNonce is not { } nonce ||
            !(rest ? CanRunInlineStageCommand(snapshot) : CanCreateScopedInlineStage(snapshot))) return;

        var document = _doc;
        var main = Window.GetWindow(this) as MainWindow;
        var visit = _scopedEstimateVisit;
        var contract = _contractId;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var owner = rest ? null : CaptureScopedStageOwner(null, nonce);
        var admissionOwner = rest ? null : CaptureScopedStageOwner(null, nonce, forOwnSubmission: true);
        bool SamePage() => main is not null && main.IsCurrentEstimatePage(contract, document.ObjectId, this) &&
            ReferenceEquals(document, _doc) && visit == _scopedEstimateVisit &&
            ReferenceEquals(snapshot, _inlineStagesData) && _inlineStagesOn && _visibleEstimateMode == "estimate" &&
            !_inlineStagesLoading && !_inlineStageCommandBusy && ScopedStageCreationContextCurrent(snapshot);
        bool BeforeAdmission() => SamePage() && admissionOwner?.Invoke() == true && !_serverConflict &&
            _scopedUnresolved is null && _saveError is null && !_saveAwaitingReadback;
        if (!rest && (!SamePage() || owner?.Invoke() != true)) return;

        try
        {
            // A rest uses the displayed allocation, so compare that entire
            // projection in the same Snapshot as its existing native digest.
            var original = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var group = SqlStageCreationCommand.Read(conn, tx, contract, rest, ct);
                if (rest)
                {
                    var (_, rows, _) = SqlServerStages.ReadStageDistributionCore(conn, contract, tx, ct);
                    if (rows.Count != snapshot.Rows.Count || rows.Any(row =>
                        !snapshot.Rows.TryGetValue(checked((int)row.SrcId), out var shown) ||
                        row.SystemId != shown.SystemId || row.Qty != shown.Qty || row.Price != shown.Price ||
                        row.Rest != shown.Rest || !row.PerStage.SequenceEqual(shown.PerStage) ||
                        !row.StageFormulas.SequenceEqual(shown.StageFormulas)))
                        throw new SqlWriteDependencyException("Распределение для остатка изменилось.");
                }
                return group;
            }, default);
            if (!rest && (!SamePage() || owner?.Invoke() != true || !CanCreateScopedInlineStage(snapshot))) return;
            if (!MatchesScopedStageMembers(snapshot, original) || original.Epoch != snapshot.ScopedCursor?.ProtocolEpoch ||
                !rest && (original.FullId != contract || original.ObjectId != document.ObjectId ||
                    original.AgreementId != document.LegalIdentity?.AgreementId || original.Name != document.Name))
                throw new SqlWriteDependencyException("Полное КП или состав этапов изменились.");
            var command = SqlStageCreationCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session);
            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            if (rest)
                await SubmitScopedStageAsync(snapshot, prepared, "Создание остатка", "stage_creation", "Остаток");
            else
                await SubmitScopedEstimateAsync(prepared, "Создание этапа", "stage_creation", "Этап",
                    ownerBeforeAdmission: BeforeAdmission);
        }
        catch (Exception ex) { if (rest || SamePage() && owner?.Invoke() == true) SetStatus("Этапы: " + ex.Message, true); }
    }

    // The child's header belongs to the shown estimate, not the hidden Materials
    // preparation. Keep the same strict foreground/readback/recovery barriers.
    private bool ChildStageRenameReadSettled =>
        IsSettledForRead(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery;

    private bool CanStartScopedChildStageRename(EstimateDocument snapshot) =>
        !_stageRenameOpening && ScopedEstimateReady(snapshot) && ChildStageRenameReadSettled && !snapshot.Locked &&
        _doc is { Kind: "kp", StageOf: > 0, StageRest: false, Locked: false, IsKpArchived: false,
            BaseContractId: null, LegalIdentity: not null } &&
        _scopedFeedKinds?.Contains(SqlStageRenameCommand.FixtureKind) == true &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this);

    private string ScopedChildStageRenameUnavailableReason() =>
        _scopedFeedKinds?.Contains(SqlStageRenameCommand.FixtureKind) != true
            ? "На этом подключении S-01 не разрешено переименование этапа."
            : "Откройте неподписанный этап и дождитесь завершения записи и сверки.";

    private async Task RenameScopedChildKpAsync(EstimateDocument estimate)
    {
        if (_stageRenameOpening) return;
        var document = _doc;
        if (!CanStartScopedChildStageRename(estimate) || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { } displayed || document.StageOf is not int fullId ||
            Window.GetWindow(this) is not MainWindow main)
        {
            SetStatus(ScopedChildStageRenameUnavailableReason(), true);
            return;
        }

        var connection = _sqlConnectionString;
        var stageId = _contractId;
        var session = _scopedSession;
        var observed = _scopedFeedCursor;
        var visit = _scopedEstimateVisit;
        var owner = CaptureScopedStageOwner(null, nonce);
        var admissionOwner = CaptureScopedStageOwner(null, nonce, forOwnSubmission: true);
        bool SamePage() => ReferenceEquals(document, _doc) && visit == _scopedEstimateVisit &&
            main.IsCurrentEstimatePage(stageId, document.ObjectId, this) &&
            _scopedFeedKinds?.Contains(SqlStageRenameCommand.FixtureKind) == true;
        bool Current() => SamePage() && owner() && ChildStageRenameReadSettled;
        bool BeforeAdmission() => SamePage() && admissionOwner() && !HasActiveEstimateEdit() &&
            !HasNestedCacheActivityFor(allowHiddenMaterialsPrewarm: true) && !HasCellRecovery &&
            !_serverConflict && _scopedUnresolved is null && _saveError is null && !_saveAwaitingReadback;

        _stageRenameOpening = true;
        try
        {
            var original = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed: displayed,
                    retainedDisplayed: observed);
                if (checkpoint.HistoryLost || !checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                    !checkpoint.EnabledKinds.Contains(SqlStageRenameCommand.FixtureKind))
                    throw new SqlWriteDependencyException("Изменился допуск этапа. Обновите документ.");
                return SqlStageRenameCommand.Read(conn, tx, fullId, stageId, ct);
            }, default);
            if (!Current()) return;
            if (original.Epoch != displayed.ProtocolEpoch || !original.MatchesDisplayedChild(document))
                throw new SqlWriteDependencyException("Этап изменился. Обновите документ и повторите.");

            var name = StageMutationPolicy.EditableName(original.ParentName, original.Name);
            if (PromptChildKpName(name) is not { } input || !Current()) return;
            var command = SqlStageRenameCommand.CreateOwnedSchema32(nonce, original, input, Guid.NewGuid(), session);
            if (command.Intent.Changes[0].Expected.Equals(command.Intent.Changes[0].Desired)) return;
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command), "Название этапа", "name", input,
                ownerBeforeAdmission: BeforeAdmission);
        }
        catch (Exception ex) { if (SamePage()) SetStatus("Переименование этапа: " + ex.Message, true); }
        finally { _stageRenameOpening = false; }
    }

    private async Task InvokeScopedStageActionAsync(SqlServerStages.StageInfo stage, string action, InlineStagesSnapshot snapshot)
    {
        var deletion = action == "delete";
        if (_scopedReadNonce is not { } nonce ||
            !(deletion ? CanDeleteScopedInlineStage(snapshot, stage) : CanRunInlineStageCommand(snapshot))) return;
        var owner = CaptureScopedStageOwner(deletion ? null : snapshot, nonce);
        var session = _scopedSession;
        bool Current() => owner() && (deletion ? CanDeleteScopedInlineStage(snapshot, stage) :
            ReferenceEquals(stage, snapshot.Rest) || snapshot.Stages.Any(item => ReferenceEquals(stage, item)));
        if (!Current()) return;
        try
        {
            if (action == "rename")
            {
                var original = await SqlStageRenameCommand.CaptureOwnedSchema32Async(_sqlConnectionString, nonce, _contractId, stage.Id);
                if (!Current()) return;
                if (original.Epoch != snapshot.ScopedCursor?.ProtocolEpoch ||
                    original.Name != stage.Name) throw new SqlWriteDependencyException("Этап изменился.");
                var dialog = new PromptDialog("Название этапа", "Название", original.Name) { Owner = Window.GetWindow(this) };
                if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value)) return;
                if (!Current()) return;
                var command = SqlStageRenameCommand.CreateOwnedSchema32(nonce, original, dialog.Value, Guid.NewGuid(), session);
                await SubmitScopedStageAsync(snapshot, SqlWriteExecutor.Prepare(command.Intent, command),
                    "Название этапа", "name", dialog.Value, current: Current);
            }
            else if (action is "money" or "systems")
            {
                var data = await SqlStageTargetCommand.CaptureOwnedDialogAsync(_sqlConnectionString, nonce, _contractId, stage.Id);
                if (!Current()) return;
                if (!data.CanSubmit || snapshot.ScopedCursor is not { } displayed ||
                    !data.Cursor.IsCompletedContinuationOf(displayed) ||
                    _scopedStageObservedCursor is { } observed && !data.Cursor.IsCompletedContinuationOf(observed) ||
                    _scopedFeedCursor is { } feed && !data.Cursor.IsCompletedContinuationOf(feed) ||
                    data.Original.Identity.Name != stage.Name)
                    throw new SqlWriteDependencyException("Деньги этапа недоступны. Обновите распределение.");
                SqlStageTargetCommand command;
                if (action == "money")
                {
                    var dialog = new StageMoneyDialog(data.Money) { Owner = Window.GetWindow(this) };
                    if (dialog.ShowDialog() != true) return;
                    if (!Current()) return;
                    command = SqlStageTargetCommand.CreateMoneyOwnedSchema32(nonce, data.Original, dialog.Smr,
                        dialog.Transport, dialog.ContractTarget, Guid.NewGuid(), session, dialog.WriteSmr, dialog.WriteTransport);
                }
                else
                {
                    if (!data.Money.SignedStageExists || data.Systems.Count == 0)
                        throw new SqlWriteDependencyException("Для СМР по системам нужен подписанный этап и распределённые позиции.");
                    var dialog = new StageSystemsMoneyDialog(data.Money.Name, data.Systems) { Owner = Window.GetWindow(this) };
                    if (dialog.ShowDialog() != true) return;
                    if (!Current()) return;
                    command = SqlStageTargetCommand.CreateSystemsOwnedSchema32(nonce, data.Original, dialog.Amounts,
                        Guid.NewGuid(), session, dialog.ChangedIds);
                }
                await SubmitScopedStageAsync(snapshot, SqlWriteExecutor.Prepare(command.Intent, command),
                    "Деньги этапа", "stage_money", stage.Name, current: Current);
            }
            else if (action == "delete")
            {
                // Capture the exact restorable payload before confirmation.
                var original = stage.Rest
                    ? await SqlStageDeleteCommand.CaptureOwnedEmptyRestAsync(_sqlConnectionString, nonce, _contractId, stage.Id,
                        shown: snapshot.ScopedCursor)
                    : await SqlStageDeleteCommand.CaptureOwnedSchema32Async(_sqlConnectionString, nonce, _contractId, stage.Id);
                if (!Current()) return;
                if (!MatchesScopedStageMembers(snapshot, original.Context.Group) ||
                    original.Context.Group.Epoch != snapshot.ScopedCursor?.ProtocolEpoch ||
                    original.Context.Financial.Identity.Name != stage.Name)
                    throw new SqlWriteDependencyException("Этап изменился.");
                if (!ConfirmStageCommand(stage.Rest
                    ? $"Переместить пустой автоматический остаток «{stage.Name}» в корзину?\n" +
                        "Распределение по этапам и суммы полного КП не изменятся. Копия сохранится на 30 дней."
                    : $"Удалить «{stage.Name}»? Копия сохранится в корзине (30 дней).\n" +
                    $"Разделов: {original.Proof.Systems}; строк: {original.Proof.Positions}. " +
                    "Распределение количеств и денег полного КП будет пересчитано.")) return;
                if (!Current()) return;
                var command = SqlStageDeleteCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(), session);
                var admissionOwner = CaptureScopedStageOwner(null, nonce, forOwnSubmission: true);
                await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                    stage.Rest ? "Удаление пустого остатка" : "Удаление этапа", "stage_exists", stage.Name, ownerBeforeAdmission: () =>
                        admissionOwner() && ReferenceEquals(snapshot, _inlineStagesData) && _inlineStagesOn &&
                        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this) &&
                        _scopedFeedKinds?.Contains(SqlStageDeleteCommand.FixtureKind) == true &&
                        (!stage.Rest || main.CanStartScopedTrashLifecycle(command, this)) && ScopedStageDeletionContextCurrent(snapshot));
            }
            else if (action is "put" or "clear")
            {
                var original = await SqlStageAllocationCommand.CaptureOwnedSelectionAsync(
                    _sqlConnectionString, nonce, _contractId, [stage.Id], null, displayed: snapshot.ScopedCursor);
                if (!Current()) return;
                if (original.Group.Epoch != snapshot.ScopedCursor?.ProtocolEpoch ||
                    !MatchesScopedAllocation(snapshot, original, null) || !MatchesScopedBatchSource(original))
                    throw new SqlWriteDependencyException("Распределение изменилось.");
                var command = await PrepareScopedStageBatchAsync(() => action == "put"
                    ? SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, original, StageBatchPlanner.Action.PutRemaining,
                        stage.Id, Guid.NewGuid(), session)
                    : SqlStageAllocationCommand.CreateClearOwnedSchema32(nonce, original, stage.Id, Guid.NewGuid(), session));
                if (!Current()) return;
                if (command is null) { RequestRefresh(); return; }
                if (!ConfirmStageCommand(action == "put" ? "Перенести весь положительный остаток в этот этап?"
                    : "Убрать все распределённые строки из этапа?")) return;
                if (!Current()) return;
                await SubmitScopedStageAsync(snapshot, command,
                    "Распределение этапа", "stage_allocation", action, current: Current);
            }
        }
        catch (Exception ex) { if (Current()) SetStatus("Этапы: " + ex.Message, true); }
    }

    private static bool MatchesFrozenStageSource(StageCellEdit edit, SqlStageAllocationCommand.Original original) =>
        edit.SourceGraph is { } shown && original.Rows.Count == 1 &&
        MatchesStageSourceGraph(shown, original.Rows[0].Source);

    private bool MatchesScopedBatchSource(SqlStageAllocationCommand.Original original)
    {
        if (_estimate is not { } estimate) return false;
        var roots = original.Rows.Select(r => r.Id).ToHashSet();
        // One scan of the already published model; no second full snapshot,
        // per-root search or extra SQL read. Out-of-KP children are excluded
        // by the native source query as well.
        return MatchesStageSourceGraph(
            estimate.Rows.Where(r => !r.IsSystem && !r.OutOfKp && roots.Contains(r.ParentPositionId ?? r.Id)),
            original.Rows.SelectMany(r => r.Source));
    }

    private static bool MatchesStageSourceGraph(IEnumerable<EstimateRow> shown,
        IEnumerable<SqlStageAllocationCommand.Node> native)
    {
        var byId = native.ToDictionary(n => n.Id);
        foreach (var row in shown)
        {
            // Remove the matched ID: duplicate and missing displayed nodes
            // must both refuse the whole operation.
            if (!byId.Remove(row.Id, out var n) ||
                n.ParentId != row.ParentPositionId || n.SystemId != row.SystemId ||
                n.DisplayQuantity != row.Qty ||
                // The Estimate reader normalizes SQL NULL to display-empty.
                !string.Equals(n.RawFormulas ?? "", row.Formulas, StringComparison.Ordinal))
                return false;
        }
        return byId.Count == 0;
    }

    // The existing StageEditSession owns the projected input and its frozen
    // predecessors. Only this drain prepares immutable commands; SQL itself
    // always runs through the same EstimateView ContractCellSaveQueue.
    private async Task DrainScopedStageCellsAsync(StageEditSession session)
    {
        StageCellEdit? active = null;
        try
        {
            await Task.Yield(); // let WPF CellEditEnding unwind
            var nonce = session.Nonce ?? throw new InvalidOperationException("Нет допуска S-01.");
            var epoch = session.Snapshot.ScopedCursor?.ProtocolEpoch ??
                throw new InvalidOperationException("Нет курсора распределения.");
            var connection = _sqlConnectionString;
            var contract = _contractId;
            var objectId = _objectId;
            var shell = Window.GetWindow(this);
            // The legacy editability check is disabled in the scoped shell.
            // Reuse its active-page ownership check, leaving authoritative
            // archive/lock and exact target admission to the scoped writer.
            bool Current() => StageCellContextCurrent(session) && !_doc.IsKpArchived &&
                _contractId == contract && _objectId == objectId && shell is MainWindow main &&
                ReferenceEquals(main, Window.GetWindow(this)) && main.IsCurrentEstimatePage(_contractId, _objectId, this);
            while (session.Waiting.Count > 0)
            {
                await WaitForStageCellConfirmationAsync();
                if (!Current())
                    throw new SqlWriteDependencyException("Распределение изменилось; оставшиеся правки не отправлены.");
                var edit = session.Waiting.Dequeue();
                active = edit;
                var original = await SqlStageAllocationCommand.CaptureOwnedSchema32Async(
                    connection, nonce, contract, edit.StageId, [edit.Before.SrcId], displayed: session.Snapshot.ScopedCursor);
                // A modal confirmation can run a nested Dispatcher loop while
                // capture is outstanding. Do not send until it has resolved.
                await WaitForStageCellConfirmationAsync();
                if (!Current() || original.Group.Epoch != epoch ||
                    original.Group.ObjectId != objectId ||
                    !MatchesScopedAllocation(session.Snapshot, original, [edit.Before.SrcId], edit.Before) ||
                    !MatchesFrozenStageSource(edit, original))
                    throw new SqlWriteDependencyException("Исходные количества или формулы изменились.");
                // A repeated edit must also match its exact own native
                // predecessor receipt, including components and NULLs.
                if (_scopedStageReadbacks.TryGetValue((edit.StageId, edit.Before.SrcId), out var prior) &&
                    !prior.Matches(original, requireNativeIdentity: true))
                    throw new SqlWriteDependencyException("Ранее подтверждённая строка этапа изменилась.");
                var command = SqlStageAllocationCommand.CreateOwnedSchema32(nonce, original,
                    [new(edit.StageId, edit.Before.SrcId, edit.Change.Quantity, edit.Change.Formula)],
                    Guid.NewGuid(), _scopedSession);
                var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
                var outcome = await DispatchScopedEstimateAsync(prepared, connection, nonce, epoch, Current);
                if (outcome.Confirmed is null)
                {
                    if (outcome.Unknown)
                    {
                        _scopedUnresolved = new(prepared, edit.Recovery, 0, StageBurst: true);
                        active = null; // exact intent retained for journal-only recovery
                    }
                    throw new SqlWriteDependencyException(outcome.Failure ?? "SQL Server не подтвердил объём этапа.");
                }
                RecordScopedFinancialHistory(prepared, outcome.Confirmed, 0, stageBurst: true);
                _saveAwaitingReadback = true;
                active = null;
            }
        }
        catch (Exception ex)
        {
            session.Stopped = true;
            _serverConflict = true;
            _saveError ??= (_scopedUnresolved is not null ? "Исход записи этапа неизвестен: " : "Этап не сохранён: ") + ex.Message;
            if (active is not null) _cellRecovery.RecordFailure(active.Recovery, false, ex.Message);
            while (session.Waiting.TryDequeue(out var skipped))
                _cellRecovery.RecordFailure(skipped.Recovery, false, "Не отправлено: " + ex.Message);
            if (!_detached)
            {
                InlineStagesCards.IsEnabled = false;
                InlineStagesSummary.Text = "Распределение предварительное · ошибка записи, требуется сверка";
            }
        }
        finally
        {
            session.Running = false;
            _scopedWritePending = false;
            _saveAwaitingReadback = true;
            Interlocked.Decrement(ref _pendingWrites);
            SetStatus(_saveError ?? "Этапы записаны · ожидается сверка…", _saveError is not null);
            _reloadTimer.Stop();
            _reloadTimer.Start();
            RunRequestedRefreshNow();
        }
    }

    private async Task RunScopedStageBatchAsync(InlineStagesSnapshot snapshot, StageBatchPlanner.Action action,
        long? stageId, IReadOnlyList<long> selected, Func<bool> confirm)
    {
        if (_scopedReadNonce is not { } nonce || !ScopedStageReady(snapshot)) return;
        var owner = CaptureScopedStageOwner(snapshot, nonce);
        var session = _scopedSession;
        bool Current() => owner() && SelectedStageSourceIds().SequenceEqual(selected);
        if (!Current()) return;
        try
        {
            var targets = stageId is long target ? new[] { target } : Array.Empty<long>();
            var original = await SqlStageAllocationCommand.CaptureOwnedSelectionAsync(
                _sqlConnectionString, nonce, _contractId, targets, selected, displayed: snapshot.ScopedCursor);
            if (!Current()) return;
            if (original.Group.Epoch != snapshot.ScopedCursor?.ProtocolEpoch ||
                !MatchesScopedAllocation(snapshot, original, selected) || !MatchesScopedBatchSource(original))
                throw new SqlWriteDependencyException("Выделение или распределение изменилось.");
            var command = await PrepareScopedStageBatchAsync(() =>
                SqlStageAllocationCommand.CreateBatchOwnedSchema32(nonce, original, action, stageId, Guid.NewGuid(), session));
            if (!Current()) return;
            if (command is null) { RequestRefresh(); return; }
            if (!confirm() || !Current()) return;
            await SubmitScopedStageAsync(snapshot, command,
                "Массовое распределение", "stage_allocation", string.Join(", ", selected), current: Current);
        }
        catch (Exception ex) { if (Current()) SetStatus("Этапы: " + ex.Message, true); }
    }

    private async Task TransferScopedStageSelectionAsync()
    {
        if(_scopedReadNonce is not {} nonce || _inlineStagesData is not {} snapshot ||
            !BulkStageAllowed || !ScopedStageReady(snapshot) || Window.GetWindow(this) is not {} window ||
            _scopedFeedKinds?.Contains(SqlStageAllocationCommand.FixtureKind)!=true) return;
        var selected=SelectedStageSourceIds();
        var owner=CaptureScopedStageOwner(snapshot,nonce);
        var admission=CaptureScopedStageOwner(null,nonce,forOwnSubmission:true);
        var session=_scopedSession;
        bool Current()=>owner() && ScopedStageReady(snapshot) && SelectedStageSourceIds().SequenceEqual(selected);
        bool BeforeAdmission()=>admission() && ReferenceEquals(snapshot,_inlineStagesData) && _inlineStagesOn &&
            _visibleEstimateMode=="estimate" && !_serverConflict && _scopedUnresolved is null &&
            !HasActiveEstimateEdit() && _scopedFeedKinds?.Contains(SqlStageAllocationCommand.FixtureKind)==true &&
            SelectedStageSourceIds().SequenceEqual(selected);
        var stages=snapshot.Stages.Where(s=>!s.Locked && !s.Rest && s.StageSum is null).ToArray();
        if(selected.Count==0 || stages.Length<2 || !Current()) return;
        // The same existing ID-backed chooser is used twice. This is a move
        // of the allocated VOLUME of selected parent rows, not their physical IDs.
        var fromPicker=new SectionPickerDialog(stages.Select(s=>(s.Id,s.Name)),
            "Перенести между этапами","Из какого этапа перенести весь объём выделенных позиций?","Далее","Исходный этап")
            {Owner=window};
        if(fromPicker.ShowDialog()!=true || fromPicker.SelectedSectionId is not long from || !Current()) return;
        var toPicker=new SectionPickerDialog(stages.Where(s=>s.Id!=from).Select(s=>(s.Id,s.Name)),
            "Перенести между этапами","В какой этап добавить этот объём?","Далее","Этап назначения"){Owner=window};
        if(toPicker.ShowDialog()!=true || toPicker.SelectedSectionId is not long to || !Current()) return;
        try
        {
            var original=await SqlStageAllocationCommand.CaptureOwnedSelectionAsync(_sqlConnectionString,nonce,
                _contractId,[from,to],selected,displayed:snapshot.ScopedCursor);
            if(!Current()) return;
            if(original.Group.Epoch!=snapshot.ScopedCursor?.ProtocolEpoch ||
                !MatchesScopedAllocation(snapshot,original,selected) || !MatchesScopedBatchSource(original))
                throw new SqlWriteDependencyException("Распределение или исходный состав изменились.");
            var prepared=await PrepareScopedStageBatchAsync(()=>SqlStageAllocationCommand.CreateTransferOwnedSchema32(
                nonce,original,from,to,Guid.NewGuid(),session));
            if(!Current()) return;
            if(prepared is null) {SetStatus("В исходном этапе нет объёма выбранных позиций.",false);return;}
            var count=((SqlStageAllocationCommand)prepared.Adapter).TransferPositionCount;
            var text=$"Перенести весь объём {count} позиций из «{stages.Single(s=>s.Id==from).Name}» "+
                $"в «{stages.Single(s=>s.Id==to).Name}»?\nПолное КП и распределение остальных этапов не изменятся.";
            if(MessageBox.Show(window,text,"Распределение этапов",MessageBoxButton.YesNo,MessageBoxImage.Question,
                MessageBoxResult.No)!=MessageBoxResult.Yes || !Current() || HasActiveEstimateEdit()) return;
            await SubmitScopedEstimateAsync(prepared,"Перенос между этапами","stage_allocation",
                string.Join(", ",selected),ownerBeforeAdmission:BeforeAdmission);
        }
        catch(Exception ex) {if(Current()) SetStatus("Этапы: "+ex.Message,true);}
    }

    // Hashing and scope preparation can cover thousands of native fields.
    // The delegate closes over the frozen SQL graph/session only, not WPF.
    private static Task<SqlWritePreparedCommand?> PrepareScopedStageBatchAsync(
        Func<SqlStageAllocationCommand?> create) => Task.Run<SqlWritePreparedCommand?>(() =>
    {
        var command = create();
        return command is null ? null : SqlWriteExecutor.Prepare(command.Intent, command);
    });

    private static IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadScopedStageReceipt(
        SqlConnection conn, SqlTransaction tx, int fullId, SqlWritePreparedCommand pending, CancellationToken token)
    {
        if (pending.Adapter is SqlStageAllocationCommand allocation) return allocation.ReadReceiptValues(conn, tx, token);
        if (pending.Adapter is SqlStageTargetCommand money) return money.ReadReceiptValues(conn, tx, token);
        if (pending.Adapter is SqlStageDeleteCommand deletion) return deletion.ReadReceiptValues(conn, tx, token);
        var change = pending.Intent.Changes.Single();
        if (pending.Adapter is SqlStageRenameCommand rename)
            return new Dictionary<SqlWriteTarget, SqlWriteValue>
                { [change.Target] = SqlWriteValue.From(rename.ReadReceiptName(conn, tx, fullId, token)) };
        if (pending.Adapter is SqlStageCreationCommand creation)
        {
            _ = creation.ReadCreatedId(conn, tx, fullId, pending.Intent.OperationId, token);
            return new Dictionary<SqlWriteTarget, SqlWriteValue> { [change.Target] = SqlWriteValue.From(pending.Intent.OperationId.ToString("N")) };
        }
        throw new InvalidOperationException("Неизвестный маршрут этапов.");
    }
}
