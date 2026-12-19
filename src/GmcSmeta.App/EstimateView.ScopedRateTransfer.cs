using System.Data;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedRateTransferOpen;

    private bool CanOpenScopedRateTransfer() => !_scopedRateTransferOpen && ScopedRateTransferReady();

    private bool ScopedRateTransferReady() =>
        _estimate is { Locked: false, MoneyFromStages: false } snapshot && ScopedEstimateReady(snapshot) &&
        CanTransferDocument && _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        DocumentHeaderLayout.IsVisible && !_inlineStagesOn &&
        _scopedCursor is { } cursor && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
        _scopedFeedKinds?.Contains(SqlServerRateTransfer.OwnedCommand.FixtureKind) == true &&
        !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
        Window.GetWindow(this) is MainWindow main && main.IsCurrentEstimatePage(_contractId, _objectId, this);

    private async void OpenScopedRateTransfer(EstimateDocument snapshot)
    {
        if (!CanOpenScopedRateTransfer() || _scopedReadNonce is not { } nonce || _scopedCursor is not { } cursor ||
            Window.GetWindow(this) is not MainWindow main) return;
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
            _scopedFeedKinds?.Contains(SqlServerRateTransfer.OwnedCommand.FixtureKind) == true &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity &&
            ReferenceEquals(main, Window.GetWindow(this)) && main.IsCurrentEstimatePage(doc.Id, doc.ObjectId, this);
        bool Ready() => Owner() && ScopedRateTransferReady();
        _scopedRateTransferOpen = true;
        try
        {
            var sources = await ReadScopedRateSourcesAsync(sourceConnection, nonce, doc.Id, cursor);
            if (!Ready()) return;
            var dialog = new RateTransferDialog(doc.Id, doc.ObjectId, snapshot.Title, sources,
                new RateTransferDialog.OwnedSession(session, Ready,
                    (source, materials) => SqlServerRateTransfer.CaptureOwnedAsync(sourceConnection, nonce,
                        source, doc.Id, materials, displayed: cursor),
                    command => SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                        "Перенос расценок", "rate_transfer", "Подтверждённый пакет переноса (не повторять автоматически).",
                        ownerBeforeAdmission: Owner))) { Owner = main };
            dialog.ShowDialog();
        }
        catch (Exception ex) { if (Owner()) SetStatus("Перенос расценок: " + ex.Message, true); }
        finally { _scopedRateTransferOpen = false; }
    }

    private static Task<(int Id, int ObjectId, string Title)[]> ReadScopedRateSourcesAsync(
        string connection, string nonce, int target, SqlWriteFeedCursor displayed) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            _ = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            using var cmd = new SqlCommand("""
                SELECT c.id,c.object_id,o.name,c.number,c.[date],c.name FROM dbo.contracts c
                JOIN dbo.objects o ON o.id=c.object_id
                WHERE c.id<>@target AND
                """ + " " + SqlServerRateTransfer.OwnedOrdinaryRateDocumentPredicate(hold: false) +
                " ORDER BY o.name,c.[date] DESC,c.id DESC;", conn, tx);
            cmd.Parameters.Add("@target", SqlDbType.BigInt).Value = target;
            using var cancel = SqlReadCancellation.Register(cmd, ct);
            using var r = SqlReadCancellation.ExecuteReader(cmd, ct);
            var results = new List<(int, int, string)>();
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                string Text(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
                results.Add((SqlInteger.ReadInt32(r, 0), SqlInteger.ReadInt32(r, 1),
                    Text(2) + " · " + Documents.ContractTitleText("kp", Text(3), Text(4), Text(5))));
            }
            return results.ToArray();
        }, CancellationToken.None);

    private async Task<bool> TryRunScopedRateTransferHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous)
    {
        if (previous.Command.Adapter is not SqlServerRateTransfer.OwnedCommand command) return false;
        var snapshot = _estimate;
        var doc = _doc;
        var visit = _scopedEstimateVisit;
        var cursor = _scopedCursor;
        var visitStages = _inlineStagesVersion;
        var main = Window.GetWindow(this) as MainWindow;
        var steps = undo ? _scopedUndo : _scopedRedo;
        bool Owner() => steps.Count != 0 && ReferenceEquals(steps[^1].Command, previous.Command) &&
            ReferenceEquals(steps[^1].Result, previous.Result) && visit == _scopedEstimateVisit &&
            !_inlineStagesOn && _inlineStagesVersion == visitStages &&
            ReferenceEquals(snapshot, _estimate) && snapshot is { Locked: false, MoneyFromStages: false } &&
            ReferenceEquals(doc, _doc) && doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
            ReferenceEquals(cursor, _scopedCursor) && _scopedFeedCursor?.IsCompletedContinuationOf(cursor) == true &&
            _scopedFeedKinds?.Contains(command.Kind) == true && !_detached && IsLoaded && IsVisible && IsEnabled &&
            main is not null && ReferenceEquals(main, Window.GetWindow(this)) &&
            main.IsCurrentEstimatePage(doc.Id, doc.ObjectId, this) && !HasActiveEstimateEdit() && !HasNestedCacheActivity;
        if (!Owner()) return true;
        var inverse = command.CreateInverse(Guid.NewGuid(), _scopedSession, previous.Result);
        await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(inverse.Intent, inverse), undo ? "Отмена переноса расценок" : "Повтор переноса расценок",
            "rate_transfer", "Точная операция истории (не повторять автоматически).", undo ? -1 : 1, ownerBeforeAdmission: Owner);
        return true;
    }
}
