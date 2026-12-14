using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private int _materialsFeedVisit;
    private SqlWriteFeedCursor? _materialsFeedBasis;
    private SqlWriteFeedCursor? _materialsFeedObserved;
    private IReadOnlySet<string>? _materialsFeedKinds;

    private sealed record ScopedMaterialsSnapshot(SqlWriteFeedCursor Cursor, CostMaterialsData Data, ScopedCells? Cells);

    private static ScopedMaterialsSnapshot ReadScopedMaterialsSnapshot(SqlConnection conn, SqlTransaction tx,
        string nonce, int contract, SqlWriteFeedCursor cursor, CancellationToken token)
    {
        var data = SqlServerCostSummary.MaterialsDataInSnapshot(conn, tx, contract, token);
        return new(cursor, data, ReadScopedMaterialsCells(conn, tx, nonce, contract, data, cursor, token));
    }

    private void PublishScopedMaterialsSnapshot(ScopedMaterialsSnapshot scoped, MaterialsPreparedProjection prepared,
        string localRevision)
    {
        _materialsData = scoped.Data;
        _materialsPreparedProjection = prepared;
        _materialsCellBaseline = null;
        _materialsCellBaselineRevision = "";
        _scopedMaterialsCells = scoped.Cells;
        _scopedMaterialsCursor = scoped.Cursor;
        MaterialsPrepareCache();
        MaterialsRebuild(preserveRows: true);
        _materialsRevision = localRevision;
    }

    private bool CanPollScopedMaterials() =>
        _scopedReadNonce is not null && IsLoaded && IsVisible && IsEnabled && !_detached &&
        MaterialsPanel.IsVisible && _visibleEstimateMode == "materials" &&
        Window.GetWindow(this) is { IsActive: true } && !_reloadAfterAttach &&
        !_reloadTimer.IsEnabled && CanTransferDocument && !_serverConflict &&
        !_materialsLoading && !_materialsBusy && !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
        _costTabSavingMode is null && _materialsData is not null && _materialsRevision.Length != 0 &&
        _materialsRevision == _serverRevision && !HasGridEdit(MaterialsGrid) &&
        !(Keyboard.FocusedElement is TextBox input && IsInside(input, this));

    private async Task PollScopedMaterialsAsync()
    {
        if (!CanPollScopedMaterials() || _scopedMaterialsCursor is not { IsPartial: false } displayed ||
            _scopedCursor is not { IsPartial: false } owner || _scopedReadNonce is not { } nonce ||
            !displayed.IsCompletedContinuationOf(owner))
            return;
        using var cancellation = new CancellationTokenSource();
        _scopedEstimatePollCancellation = cancellation;
        var token = cancellation.Token;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var version = _materialsLoadVersion;
        var visit = _materialsFeedVisit;
        var revision = _materialsRevision;
        var options = CaptureMaterialsProjectionOptions();
        var sameBasis = ReferenceEquals(displayed, _materialsFeedBasis);
        var probeCursor = sameBasis ? _materialsFeedObserved ?? displayed : displayed;
        var probeKinds = sameBasis ? _materialsFeedKinds : null;
        bool Current() => !token.IsCancellationRequested && CanPollScopedMaterials() &&
            _contractId == contract && _sqlConnectionString == connection && _scopedReadNonce == nonce &&
            _materialsLoadVersion == version && _materialsFeedVisit == visit && _materialsRevision == revision &&
            ReferenceEquals(displayed, _scopedMaterialsCursor) && ReferenceEquals(owner, _scopedCursor);
        try
        {
            var result = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                    probeCursor: probeCursor, probeKinds: probeKinds);
                var snapshot = !checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner)
                    ? ReadScopedMaterialsSnapshot(conn, tx, nonce, contract, checkpoint.Cursor, ct) : null;
                return (Checkpoint: checkpoint, Snapshot: snapshot);
            }, token);
            if (!Current()) return;
            if (!result.Checkpoint.Cursor.IsCompletedContinuationOf(owner))
            {
                _materialsRevision = "";
                _scopedMaterialsCells = null;
                _scopedMaterialsCursor = null;
                SetStatus("Изменилось поколение S-01. Повторно откройте документ для обновления материалов.", true);
                return;
            }
            if (result.Snapshot is { } snapshot)
            {
                var prepared = await Task.Run(() => PrepareMaterialsProjection(snapshot.Data, options, token), token);
                if (!Current() || _materialsMode != options.Mode || _materialsSort != options.Sort || options.OrderVersion != _materialsOrderVersion) return;
                PublishScopedMaterialsSnapshot(snapshot, prepared, revision);
            }
            _materialsFeedBasis = _scopedMaterialsCursor;
            _materialsFeedObserved = result.Checkpoint.Cursor;
            _materialsFeedKinds = result.Checkpoint.EnabledKinds;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (Current()) SetStatus("Материалы: не удалось проверить изменения — " + ex.Message, true);
        }
        finally
        {
            if (ReferenceEquals(_scopedEstimatePollCancellation, cancellation))
                _scopedEstimatePollCancellation = null;
        }
    }
}
