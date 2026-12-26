using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private bool _scopedFillWorkPreparing;

    private bool CanStartScopedFillWork(EstimateDocument snapshot) => ScopedFillWorkUnavailableReason(snapshot) is null;

    private string? ScopedFillWorkUnavailableReason(EstimateDocument snapshot, bool forMenuNavigation = false)
    {
        if (snapshot.Locked)
            return "В подписанной или заблокированной смете цены работ не меняются.";
        if (_doc is not { Kind: "kp" or "main", IsStage: false, StageRest: false, IsKpArchived: false })
            return "Заполнение цен доступно в обычном КП или основном приложении, не в этапе или допсоглашении.";
        if (_inlineStagesOn) return "Выключите режим этапов, чтобы заполнить цены работ.";
        if (_scopedFillWorkPreparing || !ScopedEstimateReady(snapshot) ||
            !EstimateActionSurface(forMenuNavigation) || HasActiveEstimateEdit())
            return "Завершите ввод и дождитесь сохранения или обновления сметы.";
        if (_scopedFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind) != true)
            return "На этом подключении не разрешена операция записи цен в режиме S-01.";
        if (!FinancialBasisCurrent(_scopedEstimateFinancial, _scopedCursor) ||
            _scopedEstimateFinancial!.Original.Identity.ObjectId != _objectId ||
            !SqlFinancialGraphCommand.SupportsFillWork(_scopedEstimateFinancial.Original))
            return "Не подтверждены исходные данные сметы или её связь с договором.";
        return null;
    }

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
            contractId == _contractId && objectId == _objectId && connection == _sqlConnectionString && session == _scopedSession &&
            nonce == _scopedReadNonce && ReferenceEquals(snapshot, _estimate) && ReferenceEquals(doc, _doc) &&
            ReferenceEquals(cursor, _scopedCursor) && ReferenceEquals(shown, _scopedEstimateFinancial) &&
            shell.IsCurrentEstimatePage(contractId, objectId, this);

        _scopedFillWorkPreparing = true;
        try
        {
            if (!OwnerCurrent()) return;
            var prepared = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, token) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, token, displayed: cursor);
                if (!checkpoint.Cursor.IsCompletedContinuationOf(cursor) ||
                    !checkpoint.EnabledKinds.Contains(SqlFinancialGraphCommand.FixtureKind))
                    throw new SqlWriteDependencyException("Режим заполнения цен больше не подтверждён.");
                // The already displayed MAIN identity includes the legal card/version and the actual annex number.
                // Keep the existing KP capture; only MAIN needs this exact estimate-cell projection.
                var original = SqlFinancialGraphOriginal.Capture(conn, tx, contractId, nonce,
                    estimateCells: shown.Original.Identity.Kind == "main");
                if (shown.Original.Identity != original.Identity || shown.Original.FixtureNonce != original.FixtureNonce ||
                    !SqlLinkedFinancialGraph.Same(shown.Original.Graph, original.Graph))
                    throw new SqlWriteDependencyException("Смета изменилась. Обновите её и повторите команду.");
                var source = SqlCatalogFillWorkSource.Read(conn, tx, contractId);
                token.ThrowIfCancellationRequested();
                var command = SqlFinancialGraphCommand.CreateFillWork(original, source, Guid.NewGuid(), session);
                return command is null ? null : SqlWriteExecutor.Prepare(command.Intent, command);
            }, default);
            if (!OwnerCurrent() || !ScopedEstimateReady(snapshot)) return;
            if (prepared is null)
            {
                SetStatus("Нет пустых цен с подходящим источником.", false);
                return;
            }

            var ids = ((SqlFinancialGraphCommand)prepared.Adapter).PositionIds.ToArray();
            if (MessageBox.Show(shell, $"Заполнить цены работ в {ids.Length} строках без цены? Ноль и уже заданные цены не меняются.",
                "Цены работ из справочника", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            if (!OwnerCurrent() || !ScopedEstimateReady(snapshot)) return;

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
