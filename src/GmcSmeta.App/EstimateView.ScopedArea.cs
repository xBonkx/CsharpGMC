using System.Data;
using System.IO;
using System.Windows;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record AreaHistoryProbe(SqlAreaBySystemCommand Command, SqlWriteExecutionResult Result);

    private sealed record ScopedAreaPublication(EstimateDocument Displayed, SqlWriteFeedCursor Cursor, string Nonce,
        SqlAreaBySystemCommand.Original? Original, Guid? CanUndo, Guid? CanRedo, SqlWriteExecutionResult? PendingResult,
        string? ScopeRefusal = null, Guid? CanExpand = null, SqlAreaBySystemCommand.ReopenedSource? Reopened = null,
        string? CollapseRefusal = null, SqlAreaBySystemCommand.ReopenedSource.Removal? Removal = null);

    private ScopedAreaPublication? _scopedPublishedArea;

    private AreaHistoryProbe? CaptureScopedAreaHistoryProbe(bool undo)
    {
        var source = undo ? _scopedUndo : _scopedRedo;
        return source.Count != 0 && source[^1].Command.Adapter is SqlAreaBySystemCommand command
            ? new(command, source[^1].Result) : null;
    }

    private bool TryGetLatestOwnAreaHistory(out (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step)
    {
        step=default;
        var index=_scopedUndo.FindLastIndex(item=>item.Command.Adapter is SqlAreaBySystemCommand);
        if(index<0) return false;
        // Never skip an invalid newer area step to resurrect an older one.
        step=_scopedUndo[index];
        return SqlWriteReceipt.IsConfirmed(_scopedSession,step.Command.Intent,step.Result);
    }

    private AreaHistoryProbe? CaptureScopedAreaExpansionProbe() =>
        TryGetLatestOwnAreaHistory(out var step) ? new((SqlAreaBySystemCommand)step.Command.Adapter,step.Result) : null;

    // Called inside the very Snapshot which read the estimate, before it can
    // be published. Never assemble command originals from another modal read.
    private static ScopedAreaPublication? ReadScopedAreaProjection(SqlConnection conn, SqlTransaction tx, string nonce,
        EstimateDocument document, SqlWriteFeedCursor cursor, IReadOnlySet<string> enabled, bool ordinaryKp,
        (SqlWritePreparedCommand Command, SqlWriteReceipt Receipt, bool HistoryOwnerCurrent)? pending,
        AreaHistoryProbe? undo, AreaHistoryProbe? redo, AreaHistoryProbe? expand, Guid session, CancellationToken token)
    {
        if (!ordinaryKp || cursor.IsPartial || document.Locked || document.MoneyFromStages ||
            !enabled.Contains(SqlAreaBySystemCommand.FixtureKind)) return null;

        SqlAreaBySystemCommand.Inspection inspection;
        try
        {
            if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token))
                return new(document, cursor, nonce, null, null, null, null, "Не подтверждён защищённый журнал свёртки м².");
            inspection = SqlAreaBySystemCommand.Original.ReadOwned(conn, tx, document.ContractId, token);
            if (inspection.Identity.ProtocolEpoch != cursor.ProtocolEpoch) return null;
        }
        catch (SqlWriteDependencyException ex)
        {
            // Expected scoped refusals are synthesized by the domain probe, not raw SQL errors.
            return new(document, cursor, nonce, null, null, null, null, ex.Message);
        }
        catch (Exception ex) when (AreaExpectedOwnerRefusal(ex)) { return null; }

        SqlAreaBySystemCommand.Original? original = null;
        string? collapseRefusal = null;
        try { original = SqlAreaBySystemCommand.Original.ForDisplay(conn,tx,inspection,token); }
        catch (SqlWriteDependencyException ex) { collapseRefusal = ex.Message; }
        catch (Exception ex) when (AreaExpectedOwnerRefusal(ex)) { /* ineligible for a first collapse */ }

        SqlWriteExecutionResult? pendingResult = null;
        if (pending is { Command.Adapter: SqlAreaBySystemCommand command } live &&
            command.FixtureNonce == nonce && command.Intent.ProtocolEpoch == cursor.ProtocolEpoch &&
            command.Intent.ClientSessionId==session)
        {
            try
            {
                var confirmed = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, live.Receipt);
                // Reconciliation supplies only the ordinary receipt; reattach
                // generated IDs from the existing immutable journal slot.
                var hydrated = command.AttachCommittedIds(conn, tx, confirmed, token);
                command.RequireReadbackEdges(conn, tx, hydrated, token);
                if (command.MatchesReadback(inspection, hydrated)) pendingResult = hydrated;
            }
            catch (Exception ex) when (AreaExpectedOwnerRefusal(ex)) { /* confirmed but no longer publishable */ }
        }

        Guid? VerifyHistoryProbe(AreaHistoryProbe? probe,bool recheckSource=false)
        {
            if (probe is not { Command: { } candidate, Result: { } recorded } || candidate.FixtureNonce != nonce ||
                candidate.Intent.ProtocolEpoch != cursor.ProtocolEpoch ||
                !SqlWriteReceipt.IsConfirmed(session,candidate.Intent,recorded)) return null;
            try
            {
                if (pending?.Command.Intent.OperationId == candidate.Intent.OperationId)
                {
                    if(pendingResult is null) return null;
                    if(recheckSource) candidate.RequireStoredExpansionSource(conn,tx,pendingResult,session,token);
                    return pendingResult.Receipt?.OperationId;
                }
                if(!candidate.MatchesReadback(inspection,recorded)) return null;
                candidate.RequireReadbackEdges(conn, tx, recorded, token);
                if(recheckSource) candidate.RequireStoredExpansionSource(conn,tx,recorded,session,token);
                return candidate.Intent.OperationId;
            }
            catch (Exception ex) when (AreaExpectedOwnerRefusal(ex)) { return null; }
        }

        var canUndo=VerifyHistoryProbe(undo);
        var canRedo=VerifyHistoryProbe(redo);
        // Ordinary Ctrl+Z has already verified the top step in this snapshot.
        // The extra read-only locator is only for an older, still-current own
        // area operation, not a document-wide search through the journal.
        var canExpand=expand is not null && undo is not null &&
            ReferenceEquals(expand.Command,undo.Command) && ReferenceEquals(expand.Result,undo.Result)
            ? canUndo : VerifyHistoryProbe(expand,recheckSource:true);
        SqlAreaBySystemCommand.ReopenedSource? reopened=null;
        // Deletion history owns only its inverse. Explicit Expand still
        // belongs to the original V2 locator after an exact restoration.
        if(expand?.Command.IsRemovalHistory==true) canExpand=null;
        // An older retained local step may no longer own the current image.
        // A selected-group Redo owns only that group's inverse, not its
        // still-collapsed siblings. Resolve only the marker in THIS native
        // Snapshot; never search earlier Undo or infer a section by its name.
        if ((canExpand is null || expand?.Command.IsPartialOwnRecollapse==true) && pending is null && original is null)
        {
            try { reopened=SqlAreaBySystemCommand.ReadReopenedSource(conn,tx,nonce,inspection,session,token); }
            catch (Exception ex) when (AreaExpectedOwnerRefusal(ex) || ex is EndOfStreamException)
            { /* no exact source or authenticated owner: do not offer a write */ }
        }
        SqlAreaBySystemCommand.ReopenedSource.Removal? removal=null;
        if(original is null && document.Rows.Where(r=>r.IsAreaSummary).Take(2).ToArray() is [var summary])
        {
            try
            {
                var plan=SqlAreaBySystemCommand.ReadRemoval(conn,tx,nonce,inspection,session,summary.Id,token);
                if(plan is not null && summary.SystemId==plan.Section &&
                    document.Rows.Where(r=>r.ParentPositionId==summary.Id).Select(r=>(long)r.Id).Order()
                        .SequenceEqual(plan.Children.Order())) removal=plan;
            }
            catch(Exception ex) when(AreaExpectedOwnerRefusal(ex) || ex is EndOfStreamException) { }
        }
        return new(document,cursor,nonce,original,canUndo,canRedo,pendingResult,CanExpand:canExpand,Reopened:reopened,
            CollapseRefusal:collapseRefusal,Removal:removal);
    }

    private static bool AreaExpectedOwnerRefusal(Exception ex) =>
        ex is SqlWriteDependencyException or InvalidDataException or DBConcurrencyException or
            OverflowException or FormatException or ArgumentException or System.Text.Json.JsonException;

    private void PublishScopedAreaReadback(ScopedAreaPublication? area) =>
        _scopedPublishedArea = area is not null && ReferenceEquals(area.Displayed, _estimate) &&
            ReferenceEquals(area.Cursor, _scopedCursor) && area.Nonce == _scopedReadNonce ? area : null;

    private bool SettleScopedAreaReadback(SqlWritePreparedCommand pending, bool historyOwnerCurrent, bool scopedContinuation)
    {
        if (!scopedContinuation || _scopedPublishedArea is not { } area ||
            area.Cursor.ProtocolEpoch != pending.Intent.ProtocolEpoch ||
            area.PendingResult is not { } hydrated ||
            !SqlWriteReceipt.IsConfirmed(_scopedSession, pending.Intent, hydrated)) return false;

        // Only enrich the already tracked step. Reload cannot invent Undo or
        // put back a step retired while navigation/recovery was underway.
        if (historyOwnerCurrent)
        {
            HydrateTop(_scopedUndo);
            HydrateTop(_scopedRedo);
        }
        _expandedAreaSummaries.Clear();
        return true;

        void HydrateTop(List<(SqlWritePreparedCommand Command, SqlWriteExecutionResult Result)> history)
        {
            if (history.Count == 0) return;
            var last = history[^1];
            if (ReferenceEquals(last.Command, pending)) history[^1] = (last.Command, hydrated);
        }
    }

    private bool ScopedAreaOwnerCurrent(ScopedAreaPublication area, EstimateDocument snapshot, bool forMenuNavigation = false) =>
        ReferenceEquals(area, _scopedPublishedArea) && ReferenceEquals(area.Displayed, snapshot) &&
        ReferenceEquals(snapshot, _estimate) && ReferenceEquals(area.Cursor, _scopedCursor) &&
        area.Nonce == _scopedReadNonce && snapshot.ContractId == _contractId && !snapshot.Locked &&
        !_detached && IsLoaded && IsVisible && IsEnabled && !_serverConflict &&
        _saveError is null && !_saveAwaitingReadback && !_refreshing && _reloadCancellation is null &&
        _publishedEstimateRevision == _serverRevision && EstimateWriteStateCurrent() &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        !_inlineStagesOn && EstimateActionSurface(forMenuNavigation) &&
        DocumentHeaderLayout.IsVisible && !HasActiveEstimateEdit() && !HasNestedCacheActivity && !HasCellRecovery &&
        _scopedFeedCursor?.IsCompletedContinuationOf(area.Cursor) == true &&
        _scopedFeedKinds?.Contains(SqlAreaBySystemCommand.FixtureKind) == true &&
        Window.GetWindow(this) is MainWindow shell && shell.IsCurrentEstimatePage(_contractId, _objectId, this);

    private Func<bool> CaptureScopedAreaOwner(ScopedAreaPublication area, EstimateDocument snapshot)
    {
        var document = _doc;
        var visit = _scopedEstimateVisit;
        var stageVisit = _inlineStagesVersion;
        var shell = Window.GetWindow(this);
        return () => visit == _scopedEstimateVisit && stageVisit == _inlineStagesVersion &&
            ReferenceEquals(document, _doc) && ReferenceEquals(shell, Window.GetWindow(this)) &&
            ScopedAreaOwnerCurrent(area, snapshot);
    }

    private string ScopedAreaUnavailableReason(EstimateDocument snapshot, bool undo, bool rectangularOnly = false,
        bool whole = false, bool forMenuNavigation = false)
    {
        if (snapshot.Locked) return "Смета подписана или заблокирована: менять группы м² нельзя.";
        if (_inlineStagesOn) return "Выключите режим этапов для изменения групп м².";
        if (_scopedFeedKinds?.Contains(SqlAreaBySystemCommand.FixtureKind) != true)
            return "Для сворачивания м² нет допуска в текущем подключении S-01.";
        if (_scopedPublishedArea is { } area && ScopedAreaOwnerCurrent(area, snapshot, forMenuNavigation) &&
            (area.ScopeRefusal ?? (undo ? null : area.CollapseRefusal)) is { } reason) return reason;
        if (!undo && TryGetScopedArea(snapshot, rectangularOnly: false, whole: false, out _, out var basis, forMenuNavigation))
        {
            if (whole && basis.WholeVariant is null)
                return $"Для сворачивания на всё КП не подтверждено безопасное создание или использование корневого раздела «{Area.AllSystems}».";
            if (rectangularOnly && (whole ? basis.WholeRectangularVariant : basis.RectangularVariant) is null)
                return "В этом КП нет строк для сворачивания в режиме «только прямоугольные».";
        }
        if (undo && ReferenceEquals(snapshot, _scopedPublishedArea?.Displayed) && !snapshot.Rows.Any(row => row.IsAreaSummary)) return "В этом КП нет свёрнутых групп м².";
        return undo
            ? "Не удалось подтвердить исходные строки и раздел м². Для разворота нужен снимок свёртки из журнала и неизменённый состав КП."
            : "Нужно обычное неподписанное КП без формул, связей и готовых групп м². Если данные менялись, нажмите F5.";
    }

    private bool CanStartScopedArea(EstimateDocument snapshot, bool rectangularOnly = false, bool whole = false, bool forMenuNavigation = false) =>
        TryGetScopedArea(snapshot, rectangularOnly, whole, out _, out _, forMenuNavigation);

    private bool TryGetScopedArea(EstimateDocument snapshot, bool rectangularOnly, bool whole,
        out ScopedAreaPublication area, out SqlAreaBySystemCommand.Original original, bool forMenuNavigation = false)
    {
        area = null!;
        original = null!;
        if (_scopedPublishedArea is not { Original: { } basis } publication ||
            (whole ? (rectangularOnly ? basis.WholeRectangularVariant : basis.WholeVariant)
                : (rectangularOnly ? basis.RectangularVariant : basis)) is not { } selected ||
            selected.Identity.ObjectId != _objectId || !ScopedAreaOwnerCurrent(publication, snapshot, forMenuNavigation) ||
            !ScopedEstimateReady(snapshot) || !CanTransferDocument) return false;
        area = publication;
        original = selected;
        return true;
    }

    private bool OwnAreaHistoryStepCurrent(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step, bool forMenuNavigation = false)
    {
        var history = undo ? _scopedUndo : _scopedRedo;
        return _estimate is { } snapshot && _scopedPublishedArea is { } area &&
            ScopedAreaOwnerCurrent(area, snapshot, forMenuNavigation) && history.Count != 0 &&
            ReferenceEquals(history[^1].Command, step.Command) && ReferenceEquals(history[^1].Result, step.Result) &&
            (undo ? area.CanUndo : area.CanRedo) == step.Command.Intent.OperationId &&
            SqlWriteReceipt.IsConfirmed(_scopedSession, step.Command.Intent, step.Result);
    }

    private bool TopOwnAreaHistoryStep((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step) =>
        _scopedUndo.Count!=0 && ReferenceEquals(_scopedUndo[^1].Command,step.Command) &&
        ReferenceEquals(_scopedUndo[^1].Result,step.Result);

    private bool OwnAreaExpansionStepCurrent((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step, bool forMenuNavigation = false) =>
        _estimate is { } snapshot && _scopedPublishedArea is { } area &&
        ScopedAreaOwnerCurrent(area,snapshot,forMenuNavigation) && area.CanExpand==step.Command.Intent.OperationId &&
        TryGetLatestOwnAreaHistory(out var latest) && ReferenceEquals(latest.Command,step.Command) &&
        ReferenceEquals(latest.Result,step.Result);

    private bool CanExpandOwnScopedArea(EstimateDocument snapshot,long? summaryId=null, bool forMenuNavigation = false) =>
        TryGetOwnAreaExpansion(snapshot,summaryId,out _,forMenuNavigation) || TryGetReopenedAreaExpansion(snapshot,summaryId,forMenuNavigation) is not null;

    private SqlAreaBySystemCommand.ReopenedSource? TryGetReopenedAreaExpansion(EstimateDocument snapshot,long? summaryId, bool forMenuNavigation = false) =>
        ScopedEstimateReady(snapshot) ? CurrentReopenedAreaExpansion(snapshot,summaryId,forMenuNavigation) : null;

    // The common writer counts its own pending write before FIFO admission.
    // Recheck the exact durable owner there, independently of the idle guard
    // which is still required before preparing/submitting the command.
    private SqlAreaBySystemCommand.ReopenedSource? CurrentReopenedAreaExpansion(EstimateDocument snapshot,long? summaryId, bool forMenuNavigation = false)
    {
        if (_scopedPublishedArea is not { Reopened: { } source } area ||
            !ScopedAreaOwnerCurrent(area,snapshot,forMenuNavigation) || !source.CanExpand(_scopedSession,summaryId)) return null;
        if (area.CanExpand is null) return source;
        // Do not bypass an actual retained inverse. Only a selected sibling
        // outside the latest selected-group Redo may use this separate exact
        // durable source. Full menu/own Ctrl+Z keep their existing meaning.
        if (summaryId is not long selected || !TryGetLatestOwnAreaHistory(out var step) ||
            !OwnAreaExpansionStepCurrent(step,forMenuNavigation) || step.Command.Adapter is not SqlAreaBySystemCommand { IsPartialOwnRecollapse:true } own) return null;
        try { return own.HasOwnSummary(step.Result,_scopedSession,selected) ? null : source; }
        catch (Exception ex) when (AreaExpectedOwnerRefusal(ex)) { return null; }
    }

    private bool TryGetOwnAreaExpansion(EstimateDocument snapshot,long? summaryId,
        out (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) previous, bool forMenuNavigation = false)
    {
        previous=default;
        if(!ScopedEstimateReady(snapshot) || !TryGetLatestOwnAreaHistory(out previous) ||
            !OwnAreaExpansionStepCurrent(previous,forMenuNavigation) ||
            TopOwnAreaHistoryStep(previous) && !ScopedHistoryReady(undo:true, areaMenuNavigation:forMenuNavigation)) return false;
        var command=(SqlAreaBySystemCommand)previous.Command.Adapter;
        try
        {
            return summaryId is long selected
                ? command.HasOwnSummary(previous.Result, _scopedSession, selected)
                : command.HasOwnUnexpandedGroups(previous.Result, _scopedSession);
        }
        catch (Exception ex) when (AreaExpectedOwnerRefusal(ex)) { return false; }
    }

    private static string ScopedAreaModeLabel(bool rectangularOnly, bool whole) =>
        (rectangularOnly ? "Только прямоугольные " : "") + (whole ? "на всё КП" : "по системам");

    private async Task CollapseScopedAreaAsync(bool rectangularOnly = false, bool whole = false)
    {
        if (_estimate is not { } snapshot ||
            !TryGetScopedArea(snapshot, rectangularOnly, whole, out var area, out var original)) return;
        var owner = CaptureScopedAreaOwner(area, snapshot);
        var scope = whole ? "на всё КП" : "по системам";
        var prompt = rectangularOnly
            ? $"Свернуть м² {scope}, оставив круглые и неоднозначные воздуховоды и фасонку отдельными строками?"
            : $"Свернуть воздуховоды, фасонку и изоляцию в м² {scope}?";
        if (MessageBox.Show(Window.GetWindow(this),
            prompt + "\n\n" +
            $"Исходные позиции останутся вложенными: {original.Groups.Sum(group => group.Rows.Count)} строк " +
            $"в {original.Groups.Count} группах. Свернуть можно только показанный состав КП.",
            "Сворачивание в м²", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes) return;

        if (!owner() || !CanStartScopedArea(snapshot, rectangularOnly, whole)) return;
        try
        {
            var session = _scopedSession;
            var prepared = await Task.Run(() =>
            {
                var command = SqlAreaBySystemCommand.Prepare(area.Nonce, original, Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            if (session != _scopedSession || !owner() || !CanStartScopedArea(snapshot, rectangularOnly, whole)) return;
            await SubmitScopedEstimateAsync(prepared, "Сворачивание м²", "m2_mode",
                ScopedAreaModeLabel(rectangularOnly, whole),
                ownerBeforeAdmission: owner);
        }
        catch (Exception ex) { if (owner()) SetStatus(ex.Message, true); }
    }

    private async Task ExpandOwnScopedAreaAsync(long? summaryId = null, Func<bool>? selectionCurrent = null)
    {
        if (_estimate is not { } snapshot) return;
        var retained=TryGetOwnAreaExpansion(snapshot,summaryId,out var previous);
        var reopened=retained ? null : TryGetReopenedAreaExpansion(snapshot,summaryId);
        if (_scopedPublishedArea is not { } area || (!retained && reopened is null))
        {
            SetStatus(ScopedAreaUnavailableReason(snapshot, undo: true), true);
            return;
        }
        var owner = CaptureScopedAreaOwner(area, snapshot);
        bool Handoff() => owner() && selectionCurrent?.Invoke() != false &&
            (retained ? OwnAreaExpansionStepCurrent(previous) :
                ReferenceEquals(reopened,CurrentReopenedAreaExpansion(snapshot,summaryId)));
        bool Ready() => ScopedEstimateReady(snapshot) && Handoff();
        if (!Ready() || MessageBox.Show(Window.GetWindow(this),
            summaryId is null ? "Развернуть все оставшиеся группы м² по исходному снимку? Раздел будет удалён, только если его создала эта свёртка." :
                "Развернуть только выбранную строку м²? Остальные группы и цены не изменятся.",
            "Развернуть м²", MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) != MessageBoxResult.Yes || !Ready()) return;
        try
        {
            if (retained && summaryId is null && previous.Command?.Adapter is SqlAreaBySystemCommand { IsExpansion: false } &&
                TopOwnAreaHistoryStep(previous))
            {
                await TryRunScopedAreaHistoryAsync(true, previous, owner);
                return;
            }
            var session = _scopedSession;
            var prepared = await Task.Run(() =>
            {
                var command = reopened is not null ? reopened.Prepare(Guid.NewGuid(),session,summaryId) :
                    ((SqlAreaBySystemCommand)previous.Command!.Adapter)
                    .PrepareOwnExpand(previous.Result, Guid.NewGuid(), session, summaryId);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            });
            // An older own area operation is a new explicit command. Do
            // not pop or rewrite a more recent, unrelated Undo entry.
            if (session != _scopedSession || !Ready()) return;
            await SubmitScopedEstimateAsync(prepared,
                summaryId.HasValue ? "Разворачивание выбранной строки м²" : "Разворачивание оставшихся групп м²", "m2_mode",
                "Исходные строки", ownerBeforeAdmission: Handoff);
        }
        catch (Exception ex) { if (owner()) SetStatus(ex.Message, true); }
    }

    private async Task<bool> TryRunScopedAreaHistoryAsync(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous, Func<bool>? modalOwner = null)
    {
        if (previous.Command.Adapter is not SqlAreaBySystemCommand areaCommand) return false;
        if (!ScopedHistoryReady(undo) || !OwnAreaHistoryStepCurrent(undo, previous) ||
            _estimate is not { } snapshot || _scopedPublishedArea is not { } area)
            throw new SqlWriteDependencyException("Состав или история м² изменились. Обновите КП.");
        var Current = modalOwner ?? CaptureScopedAreaOwner(area, snapshot);
        bool Handoff() => Current() && OwnAreaHistoryStepCurrent(undo, previous);
        if (!Handoff()) return true;
        var session = _scopedSession;
        var prepared = await Task.Run(() =>
        {
            var command = areaCommand.IsRemovalHistory
                ? areaCommand.ReverseRemoval(previous.Result,Guid.NewGuid(),session)
                : areaCommand.IsExpansion
                ? areaCommand.PrepareOwnRedo(previous.Result, Guid.NewGuid(), session)
                : areaCommand.PrepareOwnExpand(previous.Result, Guid.NewGuid(), session);
            return SqlWriteExecutor.Prepare(command.Intent, command);
        });
        if (session != _scopedSession || !Handoff() || !ScopedHistoryReady(undo)) return true;
        if(areaCommand.IsRemovalHistory)
        {
            await SubmitScopedEstimateAsync(prepared,areaCommand.RestoresRemoval?"Удаление группы м²":"Восстановление группы м²",
                "m2_mode",areaCommand.RestoresRemoval?"":"Группа м²",undo ? -1 : 1,ownerBeforeAdmission:Handoff);
            return true;
        }
        await SubmitScopedEstimateAsync(prepared,
            areaCommand.IsExpansion ? "Сворачивание м²" : "Разворачивание м²", "m2_mode",
            !areaCommand.IsExpansion ? "Исходные строки" : ScopedAreaModeLabel(areaCommand.RectangularOnly, areaCommand.WholeContract),
            undo ? -1 : 1, ownerBeforeAdmission: Handoff);
        return true;
    }
}
