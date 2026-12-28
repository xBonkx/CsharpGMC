using System.Windows;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static bool MatchesScopedStructuralChange(EstimateLoad loaded,SqlWriteAppliedChange change) =>
        loaded.StructuralReadback is { } native && native.TryGetValue(change.Target,out var value) && change.After.Equals(value);

    // Do not open the legacy writer or enable unsupported structural actions.
    // The existing real-selection and document-order rules apply to both routes.
    private bool ScopedStructureReady(EstimateDocument snapshot, IReadOnlyList<EditableEstimateRow> selection, bool reorder)
    {
        if (!ScopedStructureContextReady(snapshot, allowInlineOrder: reorder &&
                selection.Count > 0 && !selection[0].IsSystem) ||
            !CommandSelectionCurrent(selection, allowAreaSummary: reorder)) return false;
        if (selection.Count == 1 && selection[0].IsSystem)
        {
            if (_scopedCursor is not { IsPartial: false } ||
                _scopedFeedKinds?.Contains(reorder ? SqlSectionOrderCommand.FixtureKind :
                    SqlSectionRenameCommand.FixtureKind) != true) return false;
            return !reorder || ScopedOrderViewReady;
        }
        if (!reorder || selection.Count == 0) return false;
        return ScopedOrderViewReady &&
            (selection.Count == 1 || selection.All(row => !row.IsSystem &&
                row.Source.SystemId == selection[0].Source.SystemId));
    }

    private bool ScopedStructureContextReady(EstimateDocument snapshot, bool allowInlineOrder = false,
        SqlSectionIdentity? operationIdentity=null, bool forMenuNavigation = false) =>
        (operationIdentity??_scopedStructureIdentity) is { } original && original.ContractId == _contractId &&
        original.ProtocolEpoch == _scopedCursor?.ProtocolEpoch &&
        !snapshot.Locked && ScopedEstimateReady(snapshot) && EstimateWriteStateCurrent() &&
        EstimateActionSurface(forMenuNavigation) && !HasActiveEstimateEdit() &&
        (!_inlineStagesOn || allowInlineOrder && ScopedInlinePositionOrderReady);

    // Reordering preserves parent/source identity and allocations. The same
    // full unfiltered, settled stage projection required by the legacy route
    // is required here, additionally pinned to the owned scoped epoch.
    private bool ScopedInlinePositionOrderReady =>
        _inlineStagesFilter == StageAllocationPresentation.All &&
        !_inlineStagesLoading && !_inlineStageCommandBusy && _stageEditSession is null &&
        _inlineStagesData is { } data && data.ScopedCursor is { } cursor &&
        cursor.ProtocolEpoch == _scopedCursor?.ProtocolEpoch && data.Revision == _serverRevision;

    private bool ScopedOrderViewReady =>
        _temporarySort == EstimateViewProjection.DocumentOrder &&
        _temporaryGroupMode is not (EstimateGroups.Same or EstimateGroups.Type or "list") &&
        !_flatTemporaryView && !_noPriceTemporaryView &&
        string.IsNullOrWhiteSpace(EstimateSearch.Text);

    private bool ScopedSubsectionReparentReady => !_inlineStagesOn && _estimate?.MoneyFromStages == false &&
        _scopedStructureIdentity is { } identity && SqlSectionOrderCommand.SupportsReparentOwner(identity);

    // A modal picker/prompt and CommitEdit can run dispatcher callbacks.
    // Keep the original owner, journal generation and exact selected row.
    private sealed record ScopedSectionContext(EstimateDocument Snapshot, EditableEstimateRow Row,
        SqlSectionIdentity Identity, SqlWriteFeedCursor Cursor, string Nonce, Guid Owner, string Connection);

    private ScopedSectionContext? CaptureScopedSectionContext(EstimateDocument snapshot, EditableEstimateRow row) =>
        row.IsSystem && ReferenceEquals(snapshot, _estimate) &&
        (_scopedStructureIdentity ?? _scopedArticleOriginal?.LegalOwner) is { } identity && _scopedCursor is { IsPartial: false } cursor &&
        _scopedReadNonce is { } nonce
            ? new(snapshot, row, identity, cursor, nonce, _scopedSession, _sqlConnectionString) : null;

    private bool ScopedSectionOwnerCurrent(ScopedSectionContext context) =>
        context.Nonce == _scopedReadNonce && context.Owner == _scopedSession &&
        context.Connection == _sqlConnectionString && context.Identity == (_scopedStructureIdentity ?? _scopedArticleOriginal?.LegalOwner) &&
        _scopedCursor?.IsCompletedContinuationOf(context.Cursor) == true &&
        ReferenceEquals(context.Snapshot, _estimate) && ReferenceEquals(context.Row, EstimateGrid.SelectedItem) &&
        ReferenceEquals(context.Row, EstimateGrid.CurrentItem);

    private bool ScopedSectionContextCurrent(ScopedSectionContext context, bool reorder) =>
        ScopedSectionOwnerCurrent(context) &&
        ScopedStructureReady(context.Snapshot, [context.Row], reorder);

    private bool ScopedSystemAmountReady(ScopedSectionContext context) =>
        ScopedSectionOwnerCurrent(context) && !context.Snapshot.Locked && ScopedEstimateReady(context.Snapshot) &&
        EstimateWriteStateCurrent() && _visibleEstimateMode == "estimate" && !HasActiveEstimateEdit() && !_inlineStagesOn &&
        CommandSelectionCurrent([context.Row]) && !context.Snapshot.MoneyFromStages &&
        context.Snapshot.SmrMode == "systems" && _scopedCursor is { IsPartial: false } &&
        SqlSystemSmrTransferOriginal.SupportsDirectOwner(context.Identity) &&
        _scopedFeedKinds?.Contains(SqlSystemSmrTransferCommand.FixtureKind) == true;

    private bool _scopedSystemAmountPromptBusy;

    private async Task EditScopedSystemAmountAsync(ScopedSectionContext context)
    {
        if (_scopedSystemAmountPromptBusy || !GridEditInteraction.TryCommitEditor(EstimateGrid) ||
            !ScopedSystemAmountReady(context)) return;
        _scopedSystemAmountPromptBusy = true;
        string? input = null;
        var caption = $"СМР системы #{context.Row.Source.SystemId}";
        try
        {
            // Capture the exact native value before the input dialog opens.
            // The prompt displays this original; no position aggregate or
            // late recapture after accepting input can replace it.
            var system = context.Row.Source.SystemId;
            var captured = await SqlFeedSnapshot.RunOwnedSchema32Async(context.Connection, context.Nonce,
                (conn, tx, token) =>
                {
                    var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token);
                    var original = SqlSystemSmrTransferOriginal.Read(conn, tx, context.Snapshot.ContractId, token,
                        schema32Fixture: true, directSystemId: system, legalDirect: context.Identity.Kind is "main" or "dop");
                    return (Cursor: cursor, Original: original);
                }, default);
            if (!ScopedSystemAmountReady(context) ||
                !captured.Cursor.IsCompletedContinuationOf(context.Cursor) ||
                captured.Original.ProtocolEpoch != captured.Cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Выделение или смета изменились.");
            var entry = captured.Original.Entries.Single();
            if (context.Identity.Kind is ("main" or "dop") && captured.Original.Identity.LegalOwner != context.Identity ||
                entry.Id != system || entry.DirectParent != context.Row.Source.ParentSystemId ||
                !string.Equals(entry.DirectName?.Value as string ?? "", context.Row.Source.Name, StringComparison.Ordinal))
                throw new SqlWriteDependencyException("Система изменилась. Обновите смету.");
            var shown = entry.Original.Value is double value
                ? value.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "";
            var prompt = new PromptDialog("СМР системы", "Сумма только этой системы, ₽", shown)
                { Owner = Window.GetWindow(this) };
            if (prompt.ShowDialog() != true || prompt.Value == shown) return;
            input = prompt.Value.Trim();
            if (!ScopedSystemAmountReady(context))
                throw new SqlWriteDependencyException("Выделение или смета изменились.");
            var amount = input.Length == 0 ? (decimal?)null : NumberText.Parse(input);
            if (input.Length != 0 && amount is null)
                throw new ArgumentException("Введите допустимую сумму СМР.");
            var command = SqlSystemSmrTransferCommand.CreateOwnedDirect(context.Nonce, captured.Original,
                Guid.NewGuid(), context.Owner, amount);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                caption, "smr_amount", input);
        }
        catch (Exception ex)
        {
            if (input is not null)
            {
                _cellRecovery.RecordFailure(_cellRecovery.BeginContract(context.Snapshot.ContractId,
                    "smr_amount", input, caption), false, ex.Message);
                ScheduleCellRecoveryReport();
            }
            SetStatus(ex.Message, true);
        }
        finally { _scopedSystemAmountPromptBusy = false; }
    }

    private async Task RenameScopedSectionAsync()
    {
        if (_estimate is not { } snapshot ||
            EstimateGrid.SelectedItem is not EditableEstimateRow { IsSystem: true } row ||
            CaptureScopedSectionContext(snapshot, row) is not { } context ||
            !GridEditInteraction.TryCommitEditor(EstimateGrid) || !ScopedSectionContextCurrent(context, reorder: false))
            return;
        var source = row.Source;
        try
        {
            // Keep the original tied to the displayed Snapshot across the modal input.
            var original = SqlSectionRenameOriginal.FromDisplayed(context.Identity, snapshot, source.SystemId);
            if (!ScopedSectionContextCurrent(context, reorder: false) ||
                original.ProtocolEpoch != _scopedCursor?.ProtocolEpoch ||
                original.Name != source.Name || original.ParentId != source.ParentSystemId)
                throw new SqlWriteDependencyException("Раздел изменился. Обновите смету.");
            var prompt = new PromptDialog("Переименовать раздел", "Наименование раздела", original.Name)
                { Owner = Window.GetWindow(this) };
            if (prompt.ShowDialog() != true || prompt.RawValue == original.Name || prompt.Value == original.Name) return;
            const string caption = "Переименование раздела";
            if (!ScopedSectionContextCurrent(context, reorder: false))
            {
                const string message = "Переименование не отправлено: выделение или смета изменились.";
                var recovery = _cellRecovery.BeginContract(context.Snapshot.ContractId,
                    "name", prompt.RawValue, caption + $" #{source.SystemId}");
                _cellRecovery.RecordFailure(recovery, unknownCommit: false, message);
                AttachSaveCloseGuard();
                SetStatus(message, true);
                ScheduleCellRecoveryReport();
                return;
            }
            var command = SqlSectionRenameCommand.CreateOwnedSchema32(context.Nonce, original,
                Guid.NewGuid(), context.Owner, prompt.Value);
            await SubmitScopedEstimateAsync(SqlWriteExecutor.Prepare(command.Intent, command),
                caption, "name", prompt.Value);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }
    }

    // Keep this kind-specific gate separate from the shared structure guard:
    // indent and cross-system transfer have their own admitted adapter kinds.
    private bool ScopedPositionOrderAdmitted =>
        _scopedCursor is { IsPartial: false } &&
        _scopedFeedKinds?.Contains(SqlPositionOrderCommand.FixtureKind) == true;

    private ScopedDragBasis? CaptureScopedPositionOrderBasis(EstimateDocument snapshot,
        EditableEstimateRow[] selection) =>
        selection.Length > 0 && selection.All(row => !row.IsSystem) &&
        ReferenceEquals(snapshot, _estimate) && ScopedPositionOrderAdmitted &&
        _scopedStructureIdentity is { } identity && _scopedCursor is { } cursor &&
        _scopedReadNonce is { } nonce
            ? new(snapshot, cursor, identity, nonce, _scopedSession, _sqlConnectionString, selection) : null;

    private bool ScopedPositionOrderBasisCurrent(ScopedDragBasis basis) =>
        ScopedPositionOrderAdmitted && basis.Nonce == _scopedReadNonce &&
        basis.Owner == _scopedSession && basis.Connection == _sqlConnectionString &&
        basis.Identity == _scopedStructureIdentity &&
        _scopedCursor?.IsCompletedContinuationOf(basis.Cursor) == true &&
        ReferenceEquals(basis.Snapshot, _estimate) &&
        ScopedStructureReady(basis.Snapshot, basis.Selection, reorder: true);

    private async Task MoveScopedSelectionAsync(int direction)
    {
        if (_estimate is not { } snapshot) return;
        var selection = EstimateGrid.SelectedItems.OfType<EditableEstimateRow>().ToArray();
        var section = selection.Length == 1 && selection[0].IsSystem;
        var context = section ? CaptureScopedSectionContext(snapshot, selection[0]) : null;
        var positionBasis = section ? null : CaptureScopedPositionOrderBasis(snapshot, selection);
        if (!GridEditInteraction.TryCommitEditor(EstimateGrid) ||
            (section ? context is null || !ScopedSectionContextCurrent(context, reorder: true)
                     : positionBasis is null || !ScopedPositionOrderBasisCurrent(positionBasis))) return;
        var step = EstimateMovePreview.TryPlanArrowStep(snapshot, selection.Select(r => r.Source).ToArray(), direction);
        if (step is null) return;
        await ApplyScopedOrderAsync(snapshot, selection, step.Preview);
    }

    private async Task MoveScopedSectionToAnchorAsync()
    {
        if (_estimate is not { } snapshot || EstimateGrid.SelectedItem is not EditableEstimateRow { IsSystem: true } row ||
            CaptureScopedSectionContext(snapshot, row) is not { } context ||
            !ScopedSectionContextCurrent(context, reorder: true)) return;
        var source = row.Source;
        var visit = _scopedEstimateVisit;
        var window = Window.GetWindow(this);
        if (window is null) return;
        // The modal and preparation use the ordinary idle predicate. At FIFO
        // admission the submitter already owns exactly one pending reservation.
        // Keep every other owner, selection, visibility and freshness condition.
        bool OwnerCurrent() => ReferenceEquals(source,row.Source) && ScopedSectionOwnerCurrent(context) &&
            ReferenceEquals(window,Window.GetWindow(this)) && visit==_scopedEstimateVisit &&
            _scopedStructureIdentity==context.Identity && context.Identity.ContractId==_contractId &&
            _scopedCursor is {IsPartial:false} cursor && context.Identity.ProtocolEpoch==cursor.ProtocolEpoch &&
            cursor.Version==context.Cursor.Version && _scopedFeedCursor?.IsCompletedContinuationOf(cursor)==true &&
            _scopedFeedCursor.Version==cursor.Version && !_detached && IsLoaded && IsVisible && IsEnabled &&
            !snapshot.Locked && !_inlineStagesOn && !_serverConflict && _deferredFinancialReadback is null &&
            _saveError is null && !_saveAwaitingReadback && _publishedEstimateRevision==_serverRevision &&
            _reloadCancellation is null && !_refreshing && EstimateWriteStateCurrent() && EstimateActionSurface(false) &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity && CommandSelectionCurrent([row],allowAreaSummary:true) &&
            ScopedOrderViewReady && _scopedFeedKinds?.Contains(SqlSectionOrderCommand.FixtureKind)==true;
        bool Current() => OwnerCurrent() && ScopedSectionContextCurrent(context,reorder:true);
        bool allowReparent=source.ParentSystemId.HasValue && ScopedSubsectionReparentReady &&
            snapshot.NativeSectionSources is { } sources && sources.Count==snapshot.Systems && sources.Values.All(id=>id is null) &&
            snapshot.NativePositionOrders?.Count==snapshot.Positions;
        var sections = snapshot.Rows.Where(r => r.IsSystem)
            .Select(r => new EstimateDragPlan.Section(r.SystemId, r.ParentSystemId, r.SortKey, r.Name)).ToArray();
        var choices = EstimateDragPlan.SectionJumpChoices(sections, source.SystemId, allowReparent);
        if (choices.Count == 0) return;
        var picker = new SectionPickerDialog(choices.Select(c => (c.PickerId, c.Label)),
            "Переместить раздел…", allowReparent ? "Выберите место подраздела, в том числе в другой системе."
                : "Выберите место среди разделов того же уровня.")
            { Owner = Window.GetWindow(this) };
        if (picker.ShowDialog() != true || picker.SelectedSectionId is not long choice || !Current() ||
            choices.SingleOrDefault(c=>c.PickerId==choice) is not { } target) return;
        bool reparent=target.ParentId!=source.ParentSystemId;
        bool PlacementCurrent() => !reparent || allowReparent && ScopedSubsectionReparentReady;
        bool Ready() => Current() && PlacementCurrent();
        bool BeforeAdmission() => OwnerCurrent() && PlacementCurrent() && _scopedWritePending &&
            System.Threading.Volatile.Read(ref _pendingWrites)==1 && ScopedQueuePending==0 &&
            _scopedUnresolved is null && _scopedQueue?.Blocked!=true;
        // ApplyScopedOrderAsync still checks the strict idle structure guard
        // before and after preparation; only Dispatch can use our reservation.
        bool Admission() => Ready() || BeforeAdmission();
        if (!Ready()) return;
        var step=await Task.Run(()=>EstimateMovePreview.TryPlanSectionPlacement(snapshot,source.SystemId,
            target.ParentId,target.AfterId,allowReparent:reparent));
        if (step is not null && (!step.ChangesMoneyOwner || reparent) && Ready())
            await ApplyScopedOrderAsync(snapshot,[row],step.Preview,ownerBeforeAdmission:Admission,
                moneyPending:step.ChangesMoneyOwner,target:target.ParentId??source.SystemId);
    }

    private async Task ApplyScopedOrderAsync(EstimateDocument snapshot, EditableEstimateRow[] selection,
        EstimateDocument? preview, Func<bool>? ownerBeforeAdmission = null, bool moneyPending = false, long target = 0,
        Func<EstimateDocument?>? planPosition = null)
    {
        if (!ScopedStructureReady(snapshot, selection, reorder: true) || ownerBeforeAdmission?.Invoke() == false) return;
        var nonce = _scopedReadNonce!;
        var row = selection[0];
        try
        {
            SqlWritePreparedCommand prepared;
            if (row.IsSystem)
            {
                if (preview is null) return;
                var original = SqlSectionOrderOriginal.FromDisplayed(_scopedStructureIdentity!, snapshot);
                if (original.ProtocolEpoch != _scopedCursor?.ProtocolEpoch ||
                    !SqlSectionOrderOriginal.MatchesDisplayedTree(original.Entries, Sections(snapshot)))
                    throw new SqlWriteDependencyException("Порядок разделов изменился. Обновите смету.");
                var parents = Sections(preview).ToDictionary(x => x.Id, x => x.ParentId);
                var changedParents = original.Entries.Where(e => parents.GetValueOrDefault(e.Id) != e.ParentId).ToArray();
                SqlSectionOrderCommand command;
                if (changedParents.Length == 0)
                    command = SqlSectionOrderCommand.CreateOwnedSchema32(nonce, original, Guid.NewGuid(),
                        _scopedSession, Guid.NewGuid(), Sections(preview).Select(x => x.Id));
                else
                {
                    if (!ScopedSubsectionReparentReady || changedParents.Length != 1 ||
                        changedParents[0].Id != row.Source.SystemId ||
                        parents[row.Source.SystemId] is not long parent)
                        throw new SqlWriteDependencyException("Перенос подраздела недоступен в текущем контексте S-01.");
                    var siblings = Sections(preview).Where(e => e.ParentId == parent).Select(e => e.Id).ToArray();
                    var at = Array.IndexOf(siblings, (long)row.Source.SystemId);
                    if (at < 0) throw new SqlWriteDependencyException("Целевой подраздел отсутствует.");
                    var subsection = row.Source.SystemId;
                    var session = _scopedSession;
                    command = await Task.Run(() => SqlSectionOrderCommand.CreateSubsectionMoveOwnedSchema32(nonce, original,
                        Guid.NewGuid(), session, Guid.NewGuid(), subsection, parent,
                        at == 0 ? null : siblings[at - 1], SqlPositionOrderOriginal.FromDisplayed(original.Identity,
                            snapshot, subsection, minEntries: 0).Entries));
                }
                prepared = SqlWriteExecutor.Prepare(command.Intent, command);
            }
            else
            {
                if (!ScopedPositionOrderAdmitted)
                    throw new SqlWriteDependencyException("Перестановка позиций недоступна в текущем режиме S-01.");
                var identity = _scopedStructureIdentity!;
                if (identity.ProtocolEpoch != _scopedCursor?.ProtocolEpoch) return;
                var systemId = row.Source.SystemId;
                var owner = _scopedSession;
                SqlWritePreparedCommand Prepare(EstimateDocument next)
                {
                    var command = SqlPositionOrderCommand.FromDisplayedPlacement(nonce, identity, snapshot, next, systemId, owner);
                    return SqlWriteExecutor.Prepare(command.Intent, command);
                }
                if (planPosition is not null)
                {
                    // Only the frozen pointer placement takes this worker path. The drag guard
                    // watches the same layout/selection until FIFO admission; no UI gate is held.
                    var planned = await Task.Run(() =>
                    {
                        var next = planPosition();
                        return (Preview: next, Command: next is null ? null : Prepare(next));
                    });
                    if (planned.Command is null) return;
                    preview = planned.Preview;
                    prepared = planned.Command;
                }
                else
                {
                    if (preview is null) return;
                    prepared = Prepare(preview);
                }
            }
            if (!ScopedStructureReady(snapshot, selection, reorder: true) || ownerBeforeAdmission?.Invoke() == false)
                throw new SqlWriteDependencyException("Выделение или смета изменились.");
            var display = ScopedMoveDisplay(snapshot, preview, moneyPending, target);
            await SubmitScopedEstimateAsync(prepared, "Перестановка", "order",
                string.Join(", ", selection.Select(r => r.Name)),
                ownerBeforeAdmission: ownerBeforeAdmission, cellOutcome: display.Complete, displayAccepted: display.Begin);
        }
        catch (Exception ex) { SetStatus(ex.Message, true); }

        static IEnumerable<(long Id, long? ParentId)> Sections(EstimateDocument d) =>
            d.Rows.Where(r => r.IsSystem).Select(r => ((long)r.SystemId, (long?)r.ParentSystemId));
    }

    // One bounded native readback only for the confirmed structural operation.
    // Raw order values must not be inferred from the flattened WPF SortKey.
    private static IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadScopedStructureReceipt(
        SqlConnection conn, SqlTransaction tx, int contractId, SqlWritePreparedCommand pending, CancellationToken ct,
        out (long ObjectId, long? DocumentId)? restoredIdentity, out long? createdPosition,
        SqlWriteFeedCursor cursor, byte[]? expectedGenerated, out SqlSystemSmrTransferOriginal? systemTerminal,
        (SqlWriteReceipt Receipt,string Nonce,Guid Session)? confirmedSystemReadback=null)
    {
        restoredIdentity = null;
        createdPosition = null;
        systemTerminal = null;
        try
        {
            var lifecycle = SqlServerTrash.ReadScopedLifecycleReceipt(conn, tx, pending.Adapter, ct, out restoredIdentity, cursor, expectedGenerated);
            if (lifecycle is not null) return lifecycle;
            if (IsScopedStageCommand(pending.Adapter))
                return ReadScopedStageReceipt(conn, tx, contractId, pending, ct);
            if (pending.Adapter is SqlServerWorkspace.SqlContractLockCommand signature)
                return signature.ReadReceiptValues(conn, tx, contractId, ct);
            if (pending.Adapter is SqlSystemSmrTransferCommand smr)
            {
                var current=confirmedSystemReadback is {} own
                    ? smr.TryReadConfirmedAggregate(conn,tx,contractId,cursor,ct,own.Receipt,own.Nonce,own.Session) : null;
                if(current is not null)StartupTrace.Mark(current.CompanySystemsAggregate
                    ? "estimate_scoped_company_system_smr_source_aggregate_reused"
                    : "estimate_scoped_system_smr_source_aggregate_reused");
                current ??= SqlSystemSmrTransferOriginal.Read(conn, tx, contractId, ct, schema32Fixture: true,
                    directSystemId: smr.DirectSystemId, legalDirect: smr.IsLegalDirect);
                // Aggregate transfer and direct edit both require the original source scope.
                if (!smr.MatchesReadbackScope(current)) return null;
                systemTerminal = current;
                var actual = current.Entries.ToDictionary(entry =>
                    new SqlWriteTarget(SqlWriteEntity.System, entry.Id, "smr_amount"), entry => entry.Original);
                if (smr.DirectSystemId is null)
                    actual.Add(new(SqlWriteEntity.Contract, contractId, "smr_mode"), current.Identity.SmrMode);
                return actual;
            }
            if (pending.Adapter is SqlSectionRenameCommand rename)
            {
                var target = pending.Intent.Changes.Single().Target;
                var current = SqlSectionRenameOriginal.Read(conn, tx, contractId, target.Id, ct, schema32Fixture: true);
                if (!rename.MatchesReadbackScope(current)) return null;
                return new Dictionary<SqlWriteTarget, SqlWriteValue> { [target] = SqlWriteValue.From(current.Name) };
            }
            if (pending.Adapter is SqlSectionOrderCommand sections)
            {
                var current = SqlSectionOrderOriginal.Read(conn, tx, contractId, ct);
                if (!sections.MatchesReadbackScope(current)) return null;
                var entries = current.Entries;
                var actual = entries.ToDictionary(e => new SqlWriteTarget(SqlWriteEntity.System, e.Id, "order"),
                    e => SqlWriteValue.From(e.Order));
                foreach (var entry in entries)
                    actual.Add(new(SqlWriteEntity.System, entry.Id, "parent_id"), SqlWriteValue.From(entry.ParentId));
                return actual;
            }
            if (pending.Adapter is SqlRootPositionInsertCommand root)
            {
                var values=root.ReadReceiptValues(conn, tx, ct,out var id);
                if(!root.RemovesRoot) createdPosition=id;
                return values;
            }
            if (pending.Adapter is SqlProcurementFieldCommand procurement)
                return procurement.ReadRequestReceiptValues(conn, tx, contractId, ct);
            if (pending.Adapter is SqlPositionToSectionCommand promote && promote.Intent.ProtocolEpoch==cursor.ProtocolEpoch)
                return promote.ReadReceiptValues(conn,tx,expectedGenerated,ct);
            if (pending.Adapter is SqlPositionTransferCommand transfer)
                return transfer.ReadReceiptValues(conn, tx, ct);
            if (pending.Adapter is SqlExcelAppendCommand excel)
                return excel.SupportsOwnHistory ? excel.ReadSpecReceiptValues(conn,tx,contractId,cursor.ProtocolEpoch,expectedGenerated,ct) : excel.ReadReceiptValues(conn, tx, ct);
            if (pending.Adapter is SqlPositionOrderCommand or SqlPositionIndentCommand)
            {
                var system = pending.Intent.Expectations.Where(e => e.Target.Entity == SqlWriteEntity.Position &&
                    e.Target.Field == "system_id").Select(e => Convert.ToInt64(e.Expected.Value)).Distinct().Single();
                var current = SqlPositionOrderOriginal.Read(conn, tx, contractId, system, ct,
                    plainColorOrder:pending.Adapter is SqlPositionOrderCommand { IsPlainColorOrder:true },
                    colorFormulaOrder:pending.Adapter is SqlPositionOrderCommand { HasColorFormulaProof:true });
                if (pending.Adapter is SqlPositionOrderCommand order && !order.MatchesReadbackScope(current) ||
                    pending.Adapter is SqlPositionIndentCommand indent && !indent.MatchesReadbackScope(current))
                    return null;
                var entries = current.Entries;
                var actual = entries.ToDictionary(e => new SqlWriteTarget(SqlWriteEntity.Position, e.Id, "order"),
                    e => SqlWriteValue.From(e.Order));
                if (pending.Adapter is SqlPositionIndentCommand)
                    foreach (var entry in entries)
                        actual.Add(new(SqlWriteEntity.Position, entry.Id, "parent_id"), SqlWriteValue.From(entry.ParentId));
                return actual;
            }
        }
        catch (SqlWriteDependencyException) { /* changed membership cannot confirm readback */ }
        return null;

    }
}
