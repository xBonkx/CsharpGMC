using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedLockOpening;

    private bool ScopedContractLockLifecycleCurrent(EstimateDocument snapshot) =>
        !_detached && IsLoaded && IsVisible && IsEnabled &&
        _scopedReadNonce is not null && _scopedCursor is { IsPartial: false } cursor &&
        _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
        _scopedFeedKinds?.Contains(SqlServerWorkspace.SqlContractLockCommand.FixtureKind) == true &&
        !_doc.StageRest && !_doc.IsKpArchived && _doc.Kind is ("main" or "dop" or "kp") &&
        (!_isKp || snapshot.Locked) && _visibleEstimateMode == "estimate" &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this);

    private bool ScopedContractLockCurrent(EstimateDocument snapshot) =>
        ScopedContractLockLifecycleCurrent(snapshot) && ScopedEstimateReady(snapshot) && CanTransferDocument;

    private bool CanStartScopedContractLock(EstimateDocument snapshot) =>
        !_scopedLockOpening && ScopedContractLockCurrent(snapshot);

    internal async Task ShowContractLockProgressAsync(bool desired, Func<bool> owner, CancellationToken lostPage,
        Func<Action,Action,Action<PendingCellOutcome>,Task> execute)
    {
        using var progress = new EstimateOperationStatus(EstimateOperationNotice, owner);
        // Only UI-thread Unloaded/IsVisibleChanged cancels this page token.
        using var registration = lostPage.Register(progress.Dispose);
        var operation = desired ? "Подписание" : "Снятие блокировки";
        progress.Show(operation + ": проверка…");
        await execute(() => progress.Show(operation + ": подтвердите…"),
            () => progress.Show(operation + ": ждём сервер…"), outcome =>
        {
            if (outcome == PendingCellOutcome.Confirmed) progress.Show(operation + ": сверка…");
            else progress.Dispose(); // A refusal or unknown COMMIT grants no editing right.
        });
    }

    private async Task ToggleScopedContractLockAsync(EstimateDocument snapshot)
    {
        if (!CanStartScopedContractLock(snapshot) || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { } cursor || Window.GetWindow(this) is not MainWindow main)
        {
            SetStatus("Блокировка: документ изменился или занят сохранением. Откройте меню заново.", true);
            return;
        }
        var document = _doc;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var contract = _contractId;
        var objectId = _objectId;
        var visit = _scopedEstimateVisit;
        var desired = !snapshot.Locked;
        using var cancellation = new CancellationTokenSource();
        void LostPage(object sender, RoutedEventArgs e) => cancellation.Cancel();
        void LostEstimate(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) cancellation.Cancel();
        }
        // A peer refresh can replace the reviewed snapshot without leaving
        // this page. Such a refusal belongs to this visit, not to the retired
        // snapshot. Only the exact original owner may submit a write.
        bool SameVisibleVisit() => !cancellation.IsCancellationRequested &&
            !_detached && IsLoaded && IsVisible && EstimateTablePanel.IsVisible &&
            _visibleEstimateMode == "estimate" && visit == _scopedEstimateVisit &&
            ReferenceEquals(main, Window.GetWindow(this)) &&
            _scopedReadNonce == nonce && _sqlConnectionString == connection && _scopedSession == session &&
            _contractId == contract && _objectId == objectId && main.IsCurrentEstimatePage(contract, objectId, this);
        // FIFO handoff can synchronously change WPF state while publishing
        // "Saving…". Recheck the reviewed owner there, without reapplying the
        // idle guards (the handoff has already counted this very write).
        bool OwnerCurrent() => SameVisibleVisit() &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(document, _doc) &&
            ReferenceEquals(cursor, _scopedCursor) && ScopedContractLockLifecycleCurrent(snapshot);
        bool Current() => OwnerCurrent() && ScopedEstimateReady(snapshot) && CanTransferDocument;
        void RequireReviewCurrent()
        {
            if (!Current()) throw new SqlWriteDependencyException(
                "Команда не отправлена: смета изменилась или занята сохранением. Откройте «Действия» снова.");
        }
        _scopedLockOpening = true;
        Unloaded += LostPage;
        EstimateTablePanel.IsVisibleChanged += LostEstimate;
        async Task ReviewAndSubmit(Action ask, Action admitted, Action<PendingCellOutcome> outcome)
        {
            RequireReviewCurrent(); // the visible notice may synchronously displace this owner
            // Capture before the explicit modal confirmation; the worker
            // verifies the same displayed estimate and native snapshot.
            var basis = SqlFeedSnapshot.RequireRecoveryBasis(cursor, _scopedFeedCursor) ?? cursor;
            var original = await SqlServerWorkspace.SqlContractLockCommand.CaptureReviewedAsync(
                connection, nonce, snapshot, document, basis, cancellation.Token);
            RequireReviewCurrent();
            ask();
            RequireReviewCurrent();
            if (!ConfirmContractLock(desired)) return;
            RequireReviewCurrent();
            var command = SqlServerWorkspace.SqlContractLockCommand.Create(nonce, original, desired,
                Guid.NewGuid(), session, Environment.UserName, DateTime.Now);
            // Signing/unlocking is an explicit lifecycle barrier, not a cell
            // inverse. The existing receipt/history owner handles that policy.
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                "Блокировка сметы", "locked", desired ? "1" : "0", ownerBeforeAdmission: OwnerCurrent,
                cellOutcome: outcome, displayAccepted: admitted);
        }
        try { await ShowContractLockProgressAsync(desired, OwnerCurrent, cancellation.Token, ReviewAndSubmit); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) { if (SameVisibleVisit()) SetStatus(ex.Message, true); }
        finally
        {
            Unloaded -= LostPage;
            EstimateTablePanel.IsVisibleChanged -= LostEstimate;
            _scopedLockOpening = false;
        }
    }
}
