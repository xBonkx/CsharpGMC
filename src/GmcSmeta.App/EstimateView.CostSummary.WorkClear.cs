using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static bool IsOrdinarySummaryWorkRow(SummaryRow row) =>
        row is { Kind: "pos", PositionId: > 0, SystemId: > 0, IsTransport: false, IsFact: false, HasKids: false,
            SupplierMixed: false, SupplierGroupKey: null, SupplierRaw.Length: 0 } &&
        row.MemberIds is [var member] && member == row.PositionId;

    private static bool SummaryWorkClearIdentityMatches(SummaryRow row, SqlScopedNumericCell original) =>
        row.PositionId == original.PositionId &&
        row.SystemId == original.Identity.SystemId &&
        string.Equals(row.Name, original.Identity.Name.Value as string ?? "", StringComparison.Ordinal) &&
        string.Equals(row.Unit, original.Identity.Unit.Value as string ?? "", StringComparison.Ordinal);

    private void AddSummaryMaterialClearItems(ContextMenu menu, SummaryRow[] selection, SummaryRow hit,
        Func<bool> menuOwnerCurrent)
    {
        if (_summaryMode != "kp" || selection.Length != 1 || !ReferenceEquals(selection[0], hit) ||
            hit is not { Kind: "pos", HasKids: false, IsTransport: false, PositionId: > 0 } ||
            hit.MemberIds is not [var id] || id != hit.PositionId ||
            _scopedReadNonce is not { } nonce || _scopedSummaryCursor is not { IsPartial: false } cursor ||
            _scopedCursor is not { IsPartial: false } owner || _summaryFeedObserved is not { IsPartial: false } observed ||
            !observed.IsCompletedContinuationOf(cursor) || Window.GetWindow(this) is not { } window) return;

        if (!hit.IsFact) Add("m_ucost", "Очистить закупочную цену материала");
        Add("m_uprice", "Очистить цену материала для клиента");
        if (SingleSummaryWorkSupplier(hit, "w_ucost") is not null)
        {
            Add("w_ucost", "Очистить закуп СМР");
            Add("w_usell", "Очистить розницу СМР");
        }

        void Add(string field, string caption)
        {
            if (string.IsNullOrWhiteSpace(SummaryInlineText(hit, field)) || !SummaryCellAllowed(hit, field) ||
                SummaryGrid.Columns.FirstOrDefault(c => SummaryColumnKey(c) == field) is not { } column ||
                CaptureSummaryEdit(hit, column, nonce, cursor, owner, observed) is not { } edit) return;

            if (field is "w_ucost" or "w_usell" &&
                (edit.SingleSaleBasis is not null || edit.SingleWorkSupplier is null ||
                 edit.NumericOriginals is null || ScopedSummarySupplierWorkMembers(hit, field, edit.NumericOriginals) is null)) return;
            bool Current() => menuOwnerCurrent() && window.IsLoaded && window.IsVisible &&
                ReferenceEquals(window, Window.GetWindow(this)) && !HasGridEdit(SummaryGrid) &&
                ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit);
            bool Ready() => Current() && SummaryCellAllowed(hit, field) && ScopedSummaryInlineAdmissionCurrent(edit);
            var item = new MenuItem { Header = caption };
            item.Click += async (_, _) =>
            {
                if (!Ready() || MessageBox.Show(window, $"{caption} для «{hit.Name}»?", caption,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes ||
                    !Ready()) return;
                await SubmitScopedSummarySinglePriceAsync(edit, string.Empty,
                    edit.SingleSaleBasis is null ? SummaryRatePlan(edit) : null, Current);
            };
            menu.Items.Add(item);
        }
    }

    private void AddScopedSummaryWorkClearItems(ContextMenu menu, SummaryRow[] selection, SummaryRow hit,
        Func<bool> menuOwnerCurrent)
    {
        if (_summaryMode != "kp" || _doc is not { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } ||
            _estimate is not { Locked: false } estimate || !ScopedSummaryInputReady(estimate) ||
            _scopedReadNonce is not { } nonce || _scopedSummaryCursor is not { IsPartial: false } cursor ||
            _summaryFeedObserved is not { IsPartial: false } observed ||
            _scopedSummaryNumbers is not { } originals || _costSummaryData is not { } data ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            Window.GetWindow(this) is not { } window ||
            selection.Length is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            !selection.Any(row => ReferenceEquals(row, hit)) || hit.SystemId <= 0) return;

        var system = hit.SystemId;
        var acrossSystems = selection.Any(row => row.SystemId != system);
        var session = _scopedSession;
        var contract = _contractId;
        var filter = _summaryTransportFilterVersion;
        var source = SummaryGrid.ItemsSource;
        var procurement = _scopedSummarySuppliers;
        // One selected KP row keeps the existing direct material items in
        // AddSummaryMaterialClearItems. Multi-row clearing reuses the atomic
        // full-selection route below.
        if (selection.Length > 1)
        {
            Add("purchase_price", "Очистить закупочную цену материала", "Очистить закупочную цену материала");
            Add("price", "Очистить цену материала для клиента", "Очистить цену материала для клиента");
        }
        Add("work_cost", "Очистить закуп СМР", "Очистить закупочную цену СМР");
        Add("work_sell", "Очистить розницу СМР", "Очистить розничную цену СМР");

        void Add(string field, string caption, string prompt)
        {
            // The supplier route already proves the entire native supplier group, including hidden
            // peers. Only the displayed selected IDs go to the writer. Never mix suppliers or
            // silently narrow a selection; the existing single-row command stays separate.
            var column = field switch { "work_cost" => "w_ucost", "work_sell" => "w_usell", _ => null };
            var supplier = selection.Length > 1 && column is not null ? SingleSummaryWorkSupplier(hit, column) : null;
            var supplierMembers = supplier is not null && procurement is not null
                ? BuildSummarySupplierWorkMembers(data.Rows, selection.Select(row => row.PositionId).ToArray(),
                    column!, originals, procurement, supplier)
                : null;
            if (supplier is not null && supplierMembers is null) return;

            bool RowMatches(SummaryRow row, SqlScopedNumericCell cell) =>
                SummaryWorkClearIdentityMatches(row, cell) && (supplier is null
                    ? IsOrdinarySummaryWorkRow(row) &&
                        procurement?.GetValueOrDefault(row.PositionId) is not { IsProcurementAbsent: false }
                    : SingleSummaryWorkSupplier(row, column!) == supplier &&
                        supplierMembers!.TryGetValue(row.PositionId, out var member) && member.InvoiceFact.HasValue == row.IsFact);

            var targets = new SqlScopedNumericCell[selection.Length];
            var ids = new HashSet<long>();
            for (var i = 0; i < selection.Length; i++)
            {
                var row = selection[i];
                if (row.PositionId <= 0 || !ids.Add(row.PositionId) ||
                    !originals.Numbers.TryGetValue((row.PositionId, field), out var number) ||
                    !number.Identity.Schema32Fixture || number.Identity.ProtocolEpoch != cursor.ProtocolEpoch ||
                    number.ContractId != contract ||
                    number.Identity is not { ParentId: null, StageSourceId: null, ComponentNumeric: false } ||
                    !RowMatches(row, number)) return; // the complete selection, never an eligible subset
                targets[i] = number;
            }
            if (targets.All(cell => cell.Value.Value is null)) return;
            // The menu names the same full selection the confirmation counts;
            // one selected row keeps the original caption.
            var item = new MenuItem { Header = targets.Length > 1 ? $"{caption} ({targets.Length})" : caption };
            SqlCostGroupOriginal Group()
            {
                if (supplier is not null && supplierMembers is not null)
                    return SqlCostGroupOriginal.FromOwnedSummarySupplierWorkCost(targets, supplier, supplierMembers);
                if (acrossSystems)
                {
                    // Capture complete same-name/unit membership from the
                    // unfiltered projection, not just the visible rows.
                    var groups = targets.Select(cell => MaterialsMerge.IdentityKey(
                        cell.Identity.Name.Value as string, cell.Identity.Unit.Value as string)).Distinct().ToArray();
                    return SqlCostGroupOriginal.FromOwnedSummarySameSelection(targets, groups,
                        SummaryFullSameIds(data.Rows, groups));
                }
                var fullGroupIds = data.Rows.Where(record => record.SystemId == system).Select(record => record.Id);
                return SqlCostGroupOriginal.FromOwnedSummary(targets, SqlCostGroupMode.System,
                    systemId: system, fullGroupIds: fullGroupIds);
            }
            item.Click += async (_, _) => await ClearAsync(targets, field, caption, prompt, Group,
                () => !selection.Where((row, i) => !RowMatches(row, targets[i])).Any());
            menu.Items.Add(item);
        }

        async Task ClearAsync(SqlScopedNumericCell[] targets, string field, string caption, string prompt,
            Func<SqlCostGroupOriginal> createGroup, Func<bool> rowsCurrent)
        {
            // Revalidate after the modal, after worker preparation and at FIFO
            // admission. Current must not test the common writer's own busy flag.
            bool Current() => menuOwnerCurrent() && SummaryDisplayCurrent && _visibleEstimateMode == "summary" &&
                SummaryPanel.IsVisible && _estimate is { Locked: false } && !HasGridEdit(SummaryGrid) &&
                !_summaryProjection.IsPending && !_summarySearchProjection.IsPending && _summaryDeferredRows is null &&
                window.IsLoaded && window.IsVisible && ReferenceEquals(window, Window.GetWindow(this)) &&
                filter == _summaryTransportFilterVersion && ReferenceEquals(source, SummaryGrid.ItemsSource) &&
                ReferenceEquals(procurement, _scopedSummarySuppliers) && _summaryFeedObserved is { } currentObserved &&
                currentObserved.Version == observed.Version && currentObserved.IsCompletedContinuationOf(observed) &&
                _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) == true &&
                ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit) && rowsCurrent();
            bool Ready() => !_scopedWritePending && ScopedSummaryInputReady(estimate) && Current();
            if (!Ready()) return;
            if (MessageBox.Show(window, $"{prompt} у выбранных позиций: {targets.Length}? Остальные цены не изменятся.",
                caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            const string changed = "Выбор или данные «Сводной» изменились. Откройте меню снова.";
            try
            {
                if (!Ready()) throw new SqlWriteDependencyException(changed);
                var resumeReload = _reloadTimer.IsEnabled;
                _reloadTimer.Stop();
                AttachSaveCloseGuard();
                _scopedWritePending = true;
                Interlocked.Increment(ref _pendingWrites);
                SqlWritePreparedCommand prepared;
                try
                {
                    prepared = await Task.Run(() =>
                    {
                        // Full membership is a witness only. The command
                        // clears exactly the selected IDs, including native 0.
                        var group = createGroup();
                        var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, targets, Guid.NewGuid(), session,
                            targets.ToDictionary(cell => cell.PositionId, _ => string.Empty), Guid.NewGuid(), group,
                            requireInEstimate: true);
                        return SqlWriteExecutor.Prepare(command.Intent, command);
                    });
                }
                finally
                {
                    _scopedWritePending = false;
                    Interlocked.Decrement(ref _pendingWrites);
                    if (resumeReload && !_detached && IsLoaded) _reloadTimer.Start();
                    if (!HasUnsettledCacheWrites) DetachSaveCloseGuard();
                }
                if (!Ready()) throw new SqlWriteDependencyException(changed);
                await SubmitScopedEstimateAsync(prepared, caption, field, string.Empty,
                    recoveryPositions: targets.Select(cell => cell.PositionId).ToArray(), ownerBeforeAdmission: Current);
            }
            catch (Exception ex)
            {
                if (menuOwnerCurrent() && _visibleEstimateMode == "summary" && SummaryPanel.IsVisible)
                    SetStatus(ex.Message, true);
            }
        }
    }
}
