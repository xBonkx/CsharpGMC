using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedFillWorkPreparing;

    private bool CanStartScopedFillWork(EstimateDocument snapshot) =>
        !_scopedFillWorkPreparing && ScopedEstimateReady(snapshot) && !_inlineStagesOn &&
        _visibleEstimateMode == "estimate" && !HasActiveEstimateEdit() &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        FinancialBasisCurrent(_scopedEstimateFinancial, _scopedCursor) &&
        _scopedEstimateFinancial!.Original.Identity is
            { Kind: "kp", StageOf: null, Locked: false, CompanyId: null, AgreementId: null, BaseContractId: null } &&
        _scopedFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind) == true;

    private async Task FillScopedWorkAsync(EstimateDocument snapshot)
    {
        if (!CanStartScopedFillWork(snapshot) || _scopedReadNonce is not { } nonce ||
            _scopedCursor is not { } cursor || _scopedEstimateFinancial is not { } shown ||
            Window.GetWindow(this) is not MainWindow shell)
            return;

        var contractId = _contractId;
        var objectId = _objectId;
        var connection = _sqlConnectionString;
        var session = _scopedSession;
        var visit = _scopedEstimateVisit;
        var stageVisit = _inlineStagesVersion;
        var doc = _doc;
        bool OwnerCurrent() => !_detached && IsLoaded && IsVisible && IsEnabled &&
            !_inlineStagesOn && _visibleEstimateMode == "estimate" && !HasActiveEstimateEdit() &&
            visit == _scopedEstimateVisit && stageVisit == _inlineStagesVersion &&
            contractId == _contractId && connection == _sqlConnectionString && session == _scopedSession &&
            nonce == _scopedReadNonce && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(doc, _doc) &&
            ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(shown, _scopedEstimateFinancial) &&
            shell.IsCurrentEstimatePage(contractId, objectId, this);

        _scopedFillWorkPreparing = true;
        try
        {
            if (!OwnerCurrent()) return;
            var command = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, token) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, token, displayed: cursor);
                if (!checkpoint.Cursor.IsCompletedContinuationOf(cursor) ||
                    !checkpoint.EnabledKinds.Contains(SqlFinancialGraphCommand.FixtureKind))
                    throw new SqlWriteDependencyException("Режим заполнения цен больше не подтверждён.");
                var original = SqlFinancialGraphOriginal.Capture(conn, tx, contractId, nonce);
                if (shown.Original.Identity != original.Identity || shown.Original.FixtureNonce != original.FixtureNonce ||
                    !SqlLinkedFinancialGraph.Same(shown.Original.Graph, original.Graph))
                    throw new SqlWriteDependencyException("Смета изменилась. Обновите её и повторите команду.");
                var source = SqlCatalogFillWorkSource.Read(conn, tx, contractId);
                token.ThrowIfCancellationRequested();
                return SqlFinancialGraphCommand.CreateFillWork(original, source, Guid.NewGuid(), session);
            }, default);
            if (!OwnerCurrent() || !ScopedEstimateReady(snapshot)) return;
            if (command is null)
            {
                SetStatus("Нет пустых цен с подходящим источником.", false);
                return;
            }

            var ids = command.PositionIds.ToArray();
            if (MessageBox.Show(shell, $"Заполнить пустые цены работ в {ids.Length} строках? Уже заполненные цены не меняются.",
                "Цены работ из справочника", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (!OwnerCurrent() || !ScopedEstimateReady(snapshot)) return;

            var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            await SubmitScopedCellAsync(prepared, ids, "Цены работ из справочника", "work_price", "",
                ownerBeforeAdmission: OwnerCurrent);
        }
        catch (Exception ex)
        {
            if (!OwnerCurrent()) return;
            var reason = ex is Microsoft.Data.SqlClient.SqlException { Number: 8622 }
                ? "SQL не смог адресно прочитать цены. Ничего не изменено."
                : ex.Message;
            SetStatus(reason, true);
            MessageBox.Show(shell, reason, "Цены работ из справочника", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _scopedFillWorkPreparing = false; }
    }
}
