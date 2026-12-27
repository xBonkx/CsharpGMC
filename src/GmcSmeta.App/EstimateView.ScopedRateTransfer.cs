using System.Windows;
using System.Windows.Input;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedRateTransferOpen;

    private bool CanOpenScopedRateTransfer() => !_scopedRateTransferOpen && ScopedRateTransferReady();

    private bool ScopedRateTransferAdmitted() =>
        SqlWriteProtocolAdmission.IsFixture32Kind(SqlServerRateTransfer.OwnedCommand.FixtureKind) &&
        _scopedFeedKinds?.Contains(SqlServerRateTransfer.OwnedCommand.FixtureKind) == true;

    private bool ScopedRateTransferReady() =>
        _estimate is { Locked: false, MoneyFromStages: false } snapshot && ScopedEstimateReady(snapshot) &&
        CanTransferDocument && SqlServerRateTransfer.IsOwnedOrdinaryRateKp(_doc) &&
        DocumentHeaderLayout.IsVisible && !_inlineStagesOn &&
        _scopedCursor is { } cursor && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
        ScopedRateTransferAdmitted() &&
        !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this);

    private void OpenScopedRateTransfer(EstimateDocument snapshot)
    {
        if (!CanOpenScopedRateTransfer() || _scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
            !ReferenceEquals(snapshot, _estimate) || Window.GetWindow(this) is not MainWindow main)
        {
            SetStatus(RateTransferUnavailableReason(), true);
            return;
        }
        var sourceConnection = _sqlConnectionString;
        var doc = _doc;
        var visit = _scopedEstimateVisit;
        var stageVisit = _inlineStagesVersion;
        var session = _scopedSession;
        bool Owner() => !_detached && IsLoaded && IsVisible && IsEnabled && !_inlineStagesOn &&
            DocumentHeaderLayout.IsVisible && _scopedEstimateVisit == visit && _inlineStagesVersion == stageVisit &&
            _scopedReadNonce == nonce && _sqlConnectionString == sourceConnection && _scopedSession == session &&
            ReferenceEquals(snapshot, _estimate) && ReferenceEquals(doc, _doc) && ReferenceEquals(cursor, _scopedCursor) &&
            _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
            ScopedRateTransferAdmitted() &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            ReferenceEquals(main, Window.GetWindow(this)) && main.IsCurrentEstimatePage(doc.Id, doc.ObjectId, this);
        bool Ready() => Owner() && ScopedRateTransferReady();
        _scopedRateTransferOpen = true;
        try
        {
            var sources = main.CaptureScopedRateDonors(doc, this, allowOtherObjects: true);
            if (!Ready())
            {
                if (!_detached && IsLoaded && IsVisible && main.IsCurrentEstimatePage(doc.Id, doc.ObjectId, this))
                    SetStatus("КП изменилось. Ничего не записано. Повторите перенос.", true);
                return;
            }
            if (sources.Count == 0)
            {
                SetStatus("Нет другого доступного обычного КП для переноса расценок.", false);
                return;
            }
            bool SourceCurrent(int id) => sources.TryGetValue(id, out var source) &&
                main.ScopedRateDonorCurrent(doc, source, this, allowOtherObjects: true);
            var dialog = new RateTransferDialog(doc.Id, doc.ObjectId, snapshot.Title,
                sources.Values.Select(source => (source.Id, source.ObjectId, source.Title)).ToArray(),
                new RateTransferDialog.OwnedSession(session, Ready, SourceCurrent,
                    (source, materials, purchase) => SqlServerRateTransfer.CaptureOwnedAsync(sourceConnection, nonce,
                        source, doc.Id, materials, displayed: cursor, requiredObjectId: doc.ObjectId, purchase: purchase,
                        requiredSourceObjectId: sources[source].ObjectId),
                    command => SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                        "Перенос расценок", "rate_transfer", "Проверенное выделение (не повторять автоматически).",
                        ownerBeforeAdmission: () => Owner() && SourceCurrent(command.SourceId)))) { Owner = main };
            dialog.ShowDialog();
        }
        catch (Exception ex) { if (Owner()) SetStatus("Перенос расценок: " + ex.Message, true); }
        finally { _scopedRateTransferOpen = false; CommandManager.InvalidateRequerySuggested(); }
    }

    // Both availability and the post-reservation owner check use the same
    // exact recipient, protocol and surface. Only the initial history check
    // requires an idle FIFO; its own reservation cannot invalidate this proof.
    private bool ScopedRateTransferHistorySurfaceCurrent(SqlServerRateTransfer.OwnedCommand command) =>
        _estimate is { Locked: false, MoneyFromStages: false } && !_inlineStagesOn &&
        DocumentHeaderLayout.IsVisible && SqlServerRateTransfer.IsOwnedOrdinaryRateKp(_doc) &&
        command.FixtureNonce == _scopedReadNonce && command.Intent.ClientSessionId == _scopedSession &&
        _scopedCursor is { IsPartial:false } cursor && command.Intent.ProtocolEpoch == cursor.ProtocolEpoch &&
        _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true && ScopedRateTransferAdmitted() &&
        command.Intent.Expectations.Any(e => e.Target is { Entity:SqlWriteEntity.Contract, Field:"rate_transfer_original" } target && target.Id == _contractId) &&
        !_detached && IsLoaded && IsVisible && IsEnabled && !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this);

    private async Task<bool> TryRunScopedRateTransferHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous)
    {
        if (previous.Command.Adapter is not SqlServerRateTransfer.OwnedCommand command) return false;
        var snapshot = _estimate;
        var doc = _doc;
        var visit = _scopedEstimateVisit;
        var cursor = _scopedCursor;
        var visitStages = _inlineStagesVersion;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var main = Window.GetWindow(this) as MainWindow;
        var steps = undo ? _scopedUndo : _scopedRedo;
        bool Owner() => steps.Count != 0 && ReferenceEquals(steps[^1].Command, previous.Command) &&
            ReferenceEquals(steps[^1].Result, previous.Result) && visit == _scopedEstimateVisit &&
            _inlineStagesVersion == visitStages && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(doc, _doc) &&
            ReferenceEquals(cursor, _scopedCursor) && nonce == _scopedReadNonce && connection == _sqlConnectionString &&
            session == _scopedSession && main is not null && ReferenceEquals(main, Window.GetWindow(this)) &&
            SqlWriteReceipt.IsConfirmed(session, previous.Command.Intent, previous.Result) && ScopedRateTransferHistorySurfaceCurrent(command);
        if (!Owner()) return true;
        var inverse = command.CreateInverse(Guid.NewGuid(), session, previous.Result);
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(inverse.Intent, inverse), undo ? "Отмена переноса расценок" : "Повтор переноса расценок",
            "rate_transfer", "Точная операция истории (не повторять автоматически).", undo ? -1 : 1, ownerBeforeAdmission: Owner);
        return true;
    }
}
