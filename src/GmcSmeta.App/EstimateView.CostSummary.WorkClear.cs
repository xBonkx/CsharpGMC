using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Source and postimage are display-only. Real save, receipt, inverse and
    // unknown-COMMIT recovery remain exclusively in the existing command queue.
    private sealed record SystemTransferFrame(AcceptedMoneyImage Delta,SqlSystemSmrTransferOriginal Native,SummaryProjection Before,CostSummaryAmounts.Snapshot After)
    {
        internal Action? Withdraw;
        internal void Outcome(PendingCellOutcome outcome)
        {
            if(outcome!=PendingCellOutcome.Confirmed)Withdraw?.Invoke();
            Withdraw=null;
        }
    }

    private static SystemTransferFrame? PrepareSystemTransferFrame(EstimateDocument source,
        SqlSystemSmrTransferOriginal native,SqlWritePreparedCommand writer,SummaryProjection? baseline)
    {
        if(baseline is not {AmountSnapshot:{Exact:true} amounts} ||
            AcceptedMoneyImage.FromSystemTransfer(source,native,writer,default) is not {} image ||
            image.ProjectSummary(amounts.Data,amounts,default) is not {Exact:true} after ||
            !ReferenceEquals(after.Data.Rows,amounts.Data.Rows) || !ReferenceEquals(after.Data.Extra,amounts.Data.Extra))return null;
        return new(image,native,baseline,after);
    }

    private void CaptureAdmittedSystemTransfer(SystemTransferFrame frame,SqlWritePreparedCommand writer,
        Task<ContractCellSaveQueue.Receipt> completion,CellEditRecoveryLedger.Attempt recovery)
    {
        var doc=frame.Delta.Basis;var before=frame.Before;var data=before.AmountSnapshot.Data;var native=frame.Native;
        if(!ReferenceEquals(frame.Delta.SystemTransferWriter,writer) || _scopedCursor is not {IsPartial:false} owner ||
            _scopedReadNonce is not {} nonce || !ReferenceEquals(native,_scopedSummaryTransfer) || writer.FixtureNonce!=nonce ||
            writer.Intent.ProtocolEpoch!=owner.ProtocolEpoch || writer.Intent.ClientSessionId!=_scopedSession ||
            _scopedEstimatePollTimer is null || _visibleEstimateMode!="summary" || !SummaryPanel.IsVisible ||
            native.Identity.ObjectId!=_objectId || !ReferenceEquals(before,_summaryAggregateBaseline) || _summaryMode!="kp" || _doc.CompanyId is not null ||
            SummaryGrid is not {} grid || grid.ItemsSource is not {} rows || HasGridEdit(grid))return;
        var session=_scopedSession;var conn=_sqlConnectionString;var basis=_scopedSummaryCursor;var seen=_summaryFeedObserved;
        var filter=_summaryTransportFilterVersion;var options=CaptureSummaryProjectionOptions();var kinds=_scopedFeedKinds;
        var visits=new AcceptedCostVisits(()=>(_scopedEstimateVisit,_materialsFeedVisit,_summaryFeedVisit),page=>page switch
            {"estimate"=>EstimateTablePanel.IsVisible,"summary"=>SummaryPanel.IsVisible,"materials"=>MaterialsPanel.IsVisible,_=>TotalsPanel.IsVisible},()=>_totalsFeedVisit);
        bool Same(SqlWriteFeedCursor? c)=>c?.IsSameCompletedCheckpoint(owner)==true;
        bool Source()=>!_detached && ReferenceEquals(doc,_estimate) && ReferenceEquals(owner,_scopedCursor) &&
            session==_scopedSession && conn==_sqlConnectionString && nonce==_scopedReadNonce && ReferenceEquals(native,_scopedSummaryTransfer) &&
            ReferenceEquals(before,_summaryAggregateBaseline) && ReferenceEquals(before.AmountSnapshot,_summaryPublishedAmounts) &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(rows,grid.ItemsSource) &&
            _summaryMoneyDrafts.Count==0 && _summaryDeferredRows is null && !_summaryProjection.IsPending && !_summarySearchProjection.IsPending &&
            filter==_summaryTransportFilterVersion && SummaryOptionsStillCurrent(options);
        bool Stable()=>Source() && OrdinaryEstimateMoneyOwner && !_serverConflict && _scopedUnresolved is null &&
            _saveError is null && !_summaryBusy && !_summaryLoading && _publishedEstimateRevision==_serverRevision &&
            _summaryRevision==_serverRevision && ReferenceEquals(owner,_scopedSummaryOwner) && ReferenceEquals(basis,_scopedSummaryCursor) &&
            ReferenceEquals(basis,_summaryFeedBasis) && Same(basis) && ReferenceEquals(seen,_summaryFeedObserved) && Same(seen) &&
            Same(_scopedFeedCursor??owner) && ReferenceEquals(kinds,_scopedFeedKinds) && kinds is not null && kinds.Contains(writer.Intent.Kind) &&
            _summaryFeedKinds?.SetEquals(kinds)==true;
        bool Owns()=>!completion.IsCompleted && visits.Current && Stable();
        if(StartStandaloneMoney(doc,owner,nonce,doc.ContractId,writer,completion,recovery,frame.Outcome,Owns,"smr_mode") is not {} tab)return;
        var warmTotals=CaptureAcceptedWarmTotals(doc,owner,nonce,Stable);
        // A mode change loans amounts only, not the old fixed-mode KP header/editor.
        bool Target(string mode)=>Owns() && (mode=="summary" || mode=="totals" && warmTotals() ||
            mode=="estimate" && doc.SmrMode=="systems" && SharedSaleLayout && PreparedGroupMoneyReady && !_estimateProjectionPublishing && !HasActiveEstimateEdit() &&
            _rowViewIndex is {} index && ReferenceEquals(index.Rows,_rows) &&
            (tab.Display is not null && _visibleEstimateMode=="estimate" || frame.Delta.Sections.All(p=>index.FindSection(p.Before.SystemId) is {} row && ReferenceEquals(row.Source,p.Before) && row.DisplayNote==p.Before.Note)));
        tab.WarmDiscountTarget=Target;
        tab.BeginOwnMove=(from,to)=>Target(to)?visits.Begin(from,to,Stable):null;
        tab.Delta=Task.FromResult<AcceptedMoneyImage?>(frame.Delta);
        tab.AcceptedSummarySource=data;
        KeepAcceptedMoney(tab,frame.Delta.Document,Owns,frame.After);
        void Paint()
        {
            bool Current()=>Owns() && ReferenceEquals(tab,NavigableCellTab) && _visibleEstimateMode=="summary";
            if(Current())PaintSummaryTileValues(before with {AmountSnapshot=frame.After},_summaryMissingIndex,publicationCurrent:Current,
                provisionalContract:frame.Delta.Document.Totals);
        }
        tab.SummaryOriginReturn=Owns;
        tab.RestoreSummaryAggregate=Paint;
        frame.Withdraw=()=>
        {
            if(Source())PaintSummaryTileValues(before,_summaryMissingIndex,publicationCurrent:Source);
        };
        Paint();
    }
    internal static SummaryRow[] SummaryNativeClearRows(SummaryRow[] selection, string field, IEnumerable<SqlWriteChange> changes)
    {
        var cleared = changes.Where(c => c.Target.Entity == SqlWriteEntity.Position && c.Target.Field == field &&
            (c.Desired.Value is null || field == "price" && c.Desired.Value is 0d)).Select(c => c.Target.Id).ToHashSet();
        return selection.Where(r => r.Kind == "pos" && r.MemberIds is [var id] && id == r.PositionId && cleared.Contains(id)).ToArray();
    }

    internal static (string Column, SummaryMoneyDisplay.UnitCell Cell)? PreparedSummaryClearCell(
        string field, IReadOnlySet<string>? missingKinds)
    {
        var spec = field switch
        {
            "work_cost" => ("w_ucost", "nowcost"), "work_sell" => ("w_usell", "nowsell"),
            "price" => ("m_uprice", "noprice"), _ => default
        };
        return spec.Item1 is null ? null : (spec.Item1,
            SummaryMoneyDisplay.Unit(null, false, field == "price", missingKinds?.Contains(spec.Item2) == true));
    }

    private Action<PendingCellOutcome>? BeginSummaryPlanClear(IEnumerable<SummaryRow> candidates, long[] targets,
        SqlWritePreparedCommand prepared, CostSummaryData data, IReadOnlyDictionary<long, CostSummaryRow> money, Func<bool> current)
    {
        var ids = targets.ToHashSet();
        var cleared = prepared.Intent.Changes.Where(c => c.Target.Entity == SqlWriteEntity.Position &&
            c.Target.Field == "purchase_price" && c.Desired.Value is null && ids.Contains(c.Target.Id))
            .Select(c => c.Target.Id).ToHashSet();
        if (cleared.Count == 0) return null;
        // FinalizeRows marks missing cost from unrounded retail, not the displayed rounded sum.
        var marks = data.Rows.Where(r => cleared.Contains(r.Id) && r.ProcurementIdentityKnown &&
                !r.Fact && r.FactPrice is null && (!r.Kids || money.TryGetValue(r.Id, out var updated) && !updated.Kids))
            .ToDictionary(r => r.Id, r => r.Qty != 0m && r.UPrice != 0m);
        var labels = new Dictionary<SummaryRow, SummaryMoneyDisplay.UnitCell>(ReferenceEqualityComparer.Instance);
        foreach (var row in candidates)
            if (PreparedSummaryPlanClearLabel(row, marks, allowClearedChildren: true) is { } label) labels[row] = label;
        return BeginSummaryDisplay(labels.Keys.ToArray(), row =>
            row.BeginSalePricePreview(labels[row].Text, "m_ucost", marked: labels[row].Marked, money: SummaryMoneyForDisplay(row, money)), current);
    }

    internal static SummaryMoneyDisplay.UnitCell? PreparedSummaryPlanClearLabel(SummaryRow row, IReadOnlyDictionary<long, bool> marks, bool allowClearedChildren = false)
    {
        if (row.IsTransport || row.IsFact || row.HasKids && !allowClearedChildren || row.Kind is not ("pos" or "system") ||
            row.MemberIds.Length == 0 || row.Kind == "pos" && row.MemberIds is [var sole] && row.PositionId != sole ||
            !row.MemberIds.All(marks.ContainsKey)) return null;
        return SummaryMoneyDisplay.Unit(null, false, false, forceMissing: row.Kind == "pos" && row.MemberIds.Any(id => marks[id]));
    }

    private static bool IsOrdinarySummaryWorkRow(SummaryRow row) =>
        row is { Kind: "pos", PositionId: > 0, SystemId: > 0, IsTransport: false, IsFact: false, HasKids: false,
            SupplierMixed: false, SupplierGroupKey: null, SupplierRaw.Length: 0 } &&
        row.MemberIds is [var member] && member == row.PositionId;

    private static bool SummaryWorkClearIdentityMatches(SummaryRow row, SqlScopedNumericCell original) =>
        row.PositionId == original.PositionId &&
        row.SystemId == original.Identity.SystemId &&
        string.Equals(row.Name, original.Identity.Name.Value as string ?? "", StringComparison.Ordinal) &&
        string.Equals(row.Unit, original.Identity.Unit.Value as string ?? "", StringComparison.Ordinal);

    private bool IsScopedSummarySupplierHeading(SummaryRow row) =>
        _scopedReadNonce is not null && _summaryMode == "sup" &&
        row is { Kind: "system", IsTransport: false, SupplierGroupKey.Length: > 0 };

    private bool ScopedSummaryPlainPriceKp => _scopedReadNonce is not null &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        _estimate is { Locked: false, MoneyFromStages: false };

    private bool IsScopedSummarySystemHeading(SummaryRow row) =>
        _summaryMode == "kp" && ScopedSummaryPlainPriceKp &&
        row is { Kind: "system", SystemId: > 0, IsTransport: false, SupplierGroupKey: null };

    private bool IsScopedSummarySamePriceGroup(SummaryRow row, bool allowMain = false) =>
        _summaryMode == "same" && (ScopedSummaryPlainPriceKp || allowMain && ScopedSummaryLegalMainPrice) &&
        row is { Kind: "pos", IsTransport: false, SupplierGroupKey: null };

    private bool ScopedSummaryLegalMainPrice => _scopedReadNonce is not null &&
        _doc is { Kind: "main", IsStage: false, StageRest: false, IsKpArchived: false } &&
        _estimate is { Locked: false, MoneyFromStages: false } &&
        _scopedSummaryFinancial?.LegalMainSummaryPriceProven == true;

    private bool IsScopedSummaryLegalMainSystemHeading(SummaryRow row) =>
        ScopedSummaryLegalMainPrice && _summaryMode == "kp" &&
        row is { Kind: "system", SystemId: > 0, IsTransport: false, SupplierGroupKey: null };

    private bool IsScopedSummaryLinkedPlanSystemHeading(SummaryRow row) =>
        _summaryMode == "kp" &&
        _doc is { StageRest: false, IsKpArchived: false } &&
        _estimate is { Locked: false } &&
        row is { Kind: "system", SystemId: > 0, IsTransport: false, SupplierGroupKey: null } &&
        FinancialBasisCurrent(_scopedSummaryNumberedPlan, _scopedSummaryCursor) &&
        (_doc.IsStage || _estimate.MoneyFromStages || _doc.Kind == "dop" ||
            _scopedSummaryNumberedPlan!.Original.IsNumberedMain ||
            _doc.Kind == "main" && !ScopedSummaryLegalMainPrice);

    internal static SqlFinancialGraphCommand.SummaryPlanClearTarget[]? LinkedSummaryPlanMembers(
        SqlFinancialGraphOriginal original, long system, IReadOnlyList<CostSummaryRow> rows,
        IReadOnlyList<SqlFinancialGraphCommand.SummaryPlanClearTarget> targets, bool unfilteredHeading)
    {
        if (targets.Count == 0) return null;
        var full = rows.Where(r => r.SystemId == system).Take(SqlPurchasePriceKeyCommand.MaxOwnedPositions + 1).ToArray();
        if (full.Length is < 1 or > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            full.Any(r => r is not { ProcurementIdentityKnown: true, Fact: false, Kids: false, FactPrice: null })) return null;
        var members = full.Select(r => new SqlFinancialGraphCommand.SummaryPlanClearTarget(
            new(r.Id, r.SystemId, r.Name, r.Unit), r.NativeProcurementId)).ToArray();
        var selected = targets.ToHashSet();
        // A complete ДС heading cannot omit a row. A filtered heading or explicit selection
        // may cover a subset; every native member is still guarded.
        return selected.Count == targets.Count &&
            (!unfilteredHeading || original.Identity.Kind != "dop" || selected.Count == members.Length) &&
            selected.IsSubsetOf(members) && SqlFinancialGraphCommand.MatchesLinkedSummaryPlanSystem(original, system, members)
            ? members : null;
    }

    private void AddSummaryMaterialClearItems(ContextMenu menu, SummaryRow[] selection, SummaryRow hit,
        Func<bool> menuOwnerCurrent)
    {
        var supplierHeading = IsScopedSummarySupplierHeading(hit);
        var systemHeading = IsScopedSummarySystemHeading(hit);
        var sameGroup = IsScopedSummarySamePriceGroup(hit);
        var materialGroup = systemHeading || sameGroup;
        var groupHeading = supplierHeading || materialGroup;
        // A physical leaf under “Без поставщика” can already edit its customer
        // price inline. Its heading is not a target for that scalar writer.
        var supplierSale = SummarySupplierScalarLeaf(hit, "m_uprice");
        var checkNativeValue = groupHeading || supplierSale is not null;
        if (selection.Length != 1 || !ReferenceEquals(selection[0], hit) ||
            (!groupHeading && (_summaryMode != "kp" && supplierSale is null ||
                hit is not { Kind: "pos", HasKids: false, IsTransport: false, PositionId: > 0 } ||
                hit.MemberIds is not [var id] || id != hit.PositionId)) ||
            _scopedReadNonce is not { } nonce || _scopedSummaryCursor is not { IsPartial: false } cursor ||
            _scopedCursor is not { IsPartial: false } owner || _summaryFeedObserved is not { IsPartial: false } observed ||
            !observed.IsCompletedContinuationOf(cursor) || Window.GetWindow(this) is not { } window) return;
        var name = hit.Name;
        var unit = hit.Unit;
        var materialKey = sameGroup ? MaterialsMerge.IdentityKey(name, unit) : default;
        // Retain the existing split between plain plan clear and its separate
        // procurement/financial fallback. Neither fact nor a supplier owns
        // the independent customer price or either planning-work field.
        var plainMaterialPlanGroup = !materialGroup || _costSummaryData is { } data && !data.Rows.Any(row =>
            (systemHeading ? row.SystemId == hit.SystemId : MaterialsMerge.IdentityKey(row.Name, row.Unit) == materialKey) &&
            row is not { ProcurementIdentityKnown: true, NativeProcurementId: null, Fact: false, Kids: false });

        var filter = _summaryTransportFilterVersion;
        var items = SummaryGrid.ItemsSource;
        if (!supplierHeading)
        {
            if (!hit.IsFact && supplierSale is null && plainMaterialPlanGroup) Add("m_ucost", "Очистить закупочную цену материала");
            Add("m_uprice", "Очистить цену материала для клиента");
        }
        if (materialGroup || supplierHeading || SingleSummaryWorkSupplier(hit, "w_ucost") is not null)
        {
            Add("w_ucost", "Очистить закуп СМР");
            Add("w_usell", "Очистить розницу СМР");
        }

        void Add(string field, string caption)
        {
            if ((!checkNativeValue && string.IsNullOrWhiteSpace(SummaryInlineText(hit, field))) ||
                !plainMaterialPlanGroup && !SummaryGroupWorkAvailable(hit, field) || !SummaryCellAllowed(hit, field) ||
                SummaryGrid.Columns.FirstOrDefault(c => SummaryColumnKey(c) == field) is not { } column ||
                CaptureSummaryEdit(hit, column, nonce, cursor, owner, observed) is not { } edit) return;

            if (supplierSale is not null && (!ReferenceEquals(supplierSale, edit.ScalarSupplier) ||
                _scopedCellBurst is not null || _scopedWritePending)) return;
            if (field is "w_ucost" or "w_usell")
            {
                if (edit.SingleSaleBasis is not null || (!groupHeading && edit.SingleWorkSupplier is null) ||
                    edit.NumericOriginals is null ||
                    (!materialGroup && ScopedSummarySupplierWorkMembers(hit, field, edit.NumericOriginals) is null)) return;
            }
            // A blank aggregate can hide different prices. Inspect the native
            // values and own formula; an already-zero customer price needs no clear.
            if (checkNativeValue && (edit.NumericOriginals is not { } originals ||
                !edit.MemberIds.Any(memberId => originals.Numbers.TryGetValue(
                    (memberId, ScopedSummaryNumericField(field)!), out var number) &&
                    (number.FormulaEvidence.Value is not null ||
                     (field == "m_uprice" ? number.Value.Value is double amount && amount != 0d :
                         number.Value.Value is not null))))) return;
            bool Current() => menuOwnerCurrent() && window.IsLoaded && window.IsVisible &&
                ReferenceEquals(window, Window.GetWindow(this)) && !HasGridEdit(SummaryGrid) &&
                (!(groupHeading || supplierSale is not null) || filter == _summaryTransportFilterVersion &&
                    ReferenceEquals(items, SummaryGrid.ItemsSource) && hit.Name == name && hit.Unit == unit) &&
                (!systemHeading || IsScopedSummarySystemHeading(hit)) &&
                (!sameGroup || IsScopedSummarySamePriceGroup(hit)) &&
                ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit);
            bool Ready() => (supplierSale is null || _scopedCellBurst is null && !_scopedWritePending) &&
                Current() && (plainMaterialPlanGroup || SummaryGroupWorkAvailable(hit, field)) &&
                SummaryCellAllowed(hit, field) && ScopedSummaryInlineAdmissionCurrent(edit);
            var item = new MenuItem { Header = groupHeading ? $"{caption} ({edit.MemberIds.Length})" : caption };
            item.Click += async (_, _) =>
            {
                var target = groupHeading ? $"«{name}», позиций в текущем виде: {edit.MemberIds.Length}" : $"«{hit.Name}»";
                if (!Ready() || MessageBox.Show(window, $"{caption} для {target}?", caption,
                    MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes ||
                    !Ready()) return;
                if (materialGroup && TryQueueSummaryGroupWork(edit,string.Empty) is bool queued)
                {
                    if (!queued) SetStatus("Состав группы или данные изменились. Откройте меню снова.", true);
                    return;
                }
                await SubmitScopedSummarySinglePriceAsync(edit, string.Empty,
                    edit.SingleSaleBasis is null ? SummaryRatePlan(edit) : null, Current);
            };
            menu.Items.Add(item);
        }
    }

    private void AddScopedSummaryWorkClearItems(ContextMenu menu, SummaryRow[] selection, SummaryRow hit,
        Func<bool> menuOwnerCurrent)
    {
        var legalMainSystem = IsScopedSummaryLegalMainSystemHeading(hit);
        var kpSystem = IsScopedSummarySystemHeading(hit);
        var sameGroup = IsScopedSummarySamePriceGroup(hit, allowMain: true);
        var linkedSystem = IsScopedSummaryLinkedPlanSystemHeading(hit);
        var groupedPlan = legalMainSystem || kpSystem || sameGroup || linkedSystem;
        var linkedGroup = _summaryMode is "same" or "sup" && hit.MemberIds.Length > 0 &&
            hit.Kind is "pos" or "system" && !hit.IsTransport && FinancialBasisCurrent(_scopedSummaryNumberedPlan, _scopedSummaryCursor);
        if ((!groupedPlan && !linkedGroup && (_summaryMode != "kp" || hit.Kind != "pos")) ||
            (groupedPlan && (selection.Length != 1 || hit.MemberIds.Length < 1)) ||
            _doc is not { Kind: "kp" or "main" or "dop", StageRest: false, IsKpArchived: false } document ||
            _estimate is not { Locked: false } estimate || !ScopedSummaryInputReady(estimate) ||
            _scopedReadNonce is not { } nonce || _scopedSummaryCursor is not { IsPartial: false } cursor ||
            _summaryFeedObserved is not { IsPartial: false } observed ||
            _costSummaryData is not { } data ||
            _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            Window.GetWindow(this) is not { } window ||
            selection.Length < 1 ||
            !selection.Any(row => ReferenceEquals(row, hit)) || !linkedGroup && hit.SystemId <= 0) return;

        var system = hit.SystemId;
        var acrossSystems = selection.Any(row => row.SystemId != system);
        var session = _scopedSession;
        var contract = _contractId;
        var filter = _summaryTransportFilterVersion;
        var source = SummaryGrid.ItemsSource;
        var procurement = _scopedSummarySuppliers;
        // All fallback admissions in this opening inspect the same captured rows.
        // Keep duplicate/missing ID evidence, and build nothing if no fallback needs it.
        ILookup<long, CostSummaryRow>? displayedById = null;
        ILookup<long, CostSummaryRow> DisplayedById() => displayedById ??= data.Rows.ToLookup(row => row.Id);
        // A single row keeps the current direct menu if it is supported.
        // Otherwise the same exact graph route is also valid for one row.
        const string purchase = "Очистить закупочную цену материала";
        var main = document.Kind == "main";
        var addendum = document.Kind == "dop";
        var planBasis = FinancialBasisCurrent(_scopedSummaryNumberedPlan, cursor) ? _scopedSummaryNumberedPlan : null;
        var numbered = main && planBasis?.Original.IsNumberedMain == true ? planBasis : null;
        var large = selection.Length > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            hit.MemberIds.Length > SqlPurchasePriceKeyCommand.MaxOwnedPositions;
        var extendedOnly = document.IsStage || estimate.MoneyFromStages || linkedGroup && !sameGroup || large ||
            linkedSystem && document.Kind == "kp";
        var familyClear = planBasis is not null && (extendedOnly ||
            addendum && _scopedSummaryFinancial?.LegalAddendumSummaryPlanProven != true ||
            main && numbered is null && _scopedSummaryFinancial?.LegalMainSummaryPriceProven != true ||
            acrossSystems && (main || addendum) || data.Rows.Count > SqlPurchasePriceKeyCommand.MaxOwnedPositions ||
            data.PlanComponents.Count > 0 && (groupedPlan || selection.Length > 1 || hit.HasKids ||
                data.PlanComponents.Any(c => c.Parent == hit.PositionId)));
        if (familyClear) AddFamilyClear(planBasis!);
        if (extendedOnly || familyClear && (groupedPlan || addendum || numbered is not null) ||
            main && numbered is null && !ScopedSummaryLegalMainPrice) return;
        var linkedSelection = (addendum || numbered is not null) && !groupedPlan && selection.Length > 1 &&
            !acrossSystems && !estimate.MoneyFromStages;
        if (addendum || numbered is not null)
        {
            if (linkedSelection || linkedSystem || (!groupedPlan && selection.Length == 1 &&
                (!SummaryCellAllowed(hit, "m_ucost") || string.IsNullOrWhiteSpace(SummaryInlineText(hit, "m_ucost")))))
                AddFinancialPlanClear(purchase, numbered);
            return;
        }
        if (groupedPlan)
        {
            AddFinancialPlanClear(purchase);
            return; // the other group actions have their own admissions
        }
        if (main)
        {
            if (_scopedSummaryFinancial?.LegalMainSummaryPriceProven != true) return;
            AddFinancialPlanClear(purchase);
            AddFinancialSaleClear("Очистить цену материала для клиента");
        }
        else if (selection.Length > 1)
        {
            if (!familyClear && !Add("purchase_price", purchase, purchase)) AddFinancialPlanClear(purchase);
            const string sale = "Очистить цену материала для клиента";
            if (!Add("price", sale, sale)) AddFinancialSaleClear(sale);
        }
        else if (!SummaryCellAllowed(hit, "m_ucost") || string.IsNullOrWhiteSpace(SummaryInlineText(hit, "m_ucost")))
            AddFinancialPlanClear(purchase);
        AddWorkClear("work_cost", "Очистить закуп СМР", "Очистить закупочную цену СМР");
        AddWorkClear("work_sell", "Очистить розницу СМР", "Очистить розничную цену СМР");

        void AddWorkClear(string field, string caption, string prompt)
        {
            var singleKp = !main && selection.Length == 1;
            if ((!main && Add(field, caption, prompt)) ||
                selection.Length > WorkPriceBatchPolicy.MaxBatchRows ||
                _scopedSummaryFinancial is not { } basis || basis.Original.Identity.Kind != document.Kind ||
                !FinancialBasisCurrent(basis, cursor)) return;

            // The one-row fallback is only for a separate, supplierless purchase.
            // Named suppliers retain their existing single/group proof.
            static bool Supplierless(SummaryRow row) => row is { SupplierRaw.Length: 0, SupplierMixed: false };
            bool MatchesSingleProcurement(SummaryRow row, CostSummaryRow record) =>
                Supplierless(row) && record is { Supplier.Length: 0, ProcurementIdentityKnown: true, NativeProcurementId: > 0 } &&
                procurement?.GetValueOrDefault(record.Id) is { IsProcurementAbsent: false, SupplierId: null, SupplierName: null } witness &&
                witness.ProcurementId == record.NativeProcurementId && witness.NativeInvoiceFact.HasValue == record.Fact;
            var displayed = DisplayedById();
            var targets = new SqlFinancialGraphCommand.SummaryPlanClearTarget[selection.Length];
            var ids = new HashSet<long>();
            var hasValue = false;
            var cost = field == "work_cost";
            for (var i = 0; i < selection.Length; i++)
            {
                var row = selection[i];
                var target = new SqlFinancialGraphCommand.SummarySaleTarget(row.PositionId, row.SystemId, row.Name, row.Unit);
                var visible = displayed[target.Position].Take(2).ToArray();
                if (!MatchesFinancialRow(row, target) || !ids.Add(target.Position) ||
                    visible is not [{ Kids: false } record] ||
                    singleKp && !MatchesSingleProcurement(row, record) ||
                    cost && (row.IsFact || !record.ProcurementIdentityKnown || record.Fact) ||
                    !SqlFinancialGraphCommand.TryGetSummaryWorkClearEvidence(basis.Original, target, field, out var native))
                    return; // discard the entire selection, never skip an ineligible row
                targets[i] = new(target, cost ? record.NativeProcurementId : null);
                hasValue |= native.Value is not null;
            }
            if (!hasValue) return;

            var item = new MenuItem { Header = targets.Length == 1 ? caption : $"{caption} ({targets.Length})" };
            SqlWritePreparedCommand Prepare()
            {
                var command = SqlFinancialGraphCommand.CreateSummaryWorkClear(basis.Original, targets, field, Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }
            item.Click += async (_, _) => await ClearAsync(targets.Select(target => target.Row.Position).ToArray(),
                field, caption, prompt, Prepare, () => ReferenceEquals(basis, _scopedSummaryFinancial) &&
                    FinancialBasisCurrent(basis, _scopedSummaryCursor) &&
                    !selection.Where((row, i) => cost && row.IsFact ||
                        singleKp && !Supplierless(row) || !MatchesFinancialRow(row, targets[i].Row)).Any());
            menu.Items.Add(item);
        }

        bool Add(string field, string caption, string prompt)
        {
            if (_scopedSummaryNumbers is not { } originals) return false;
            // The supplier route already proves the entire native supplier group, including hidden
            // peers. Only the displayed selected IDs go to the writer. Never mix suppliers or
            // silently narrow a selection; the existing single-row command stays separate.
            var column = field switch { "work_cost" => "w_ucost", "work_sell" => "w_usell", _ => null };
            var supplier = selection.Length > 1 && column is not null ? SingleSummaryWorkSupplier(hit, column) : null;
            var supplierMembers = supplier is not null && procurement is not null
                ? BuildSummarySupplierWorkMembers(data.Rows, selection.Select(row => row.PositionId).ToArray(),
                    column!, originals, supplier)
                : null;
            if (supplier is not null && supplierMembers is null) return false;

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
                    !RowMatches(row, number)) return false; // the complete selection, never an eligible subset
                targets[i] = number;
            }
            if (targets.All(cell => cell.Value.Value is null)) return false;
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
            SqlWritePreparedCommand Prepare()
            {
                // Full membership is a witness only. The command clears
                // exactly the selected IDs, including native zero.
                var group = Group();
                var command = SqlPurchasePriceKeyCommand.CreateOwnedLogicalGroup(nonce, targets, Guid.NewGuid(), session,
                    targets.ToDictionary(cell => cell.PositionId, _ => string.Empty), Guid.NewGuid(), group,
                    requireInEstimate: true);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }
            item.Click += async (_, _) => await ClearAsync(targets.Select(cell => cell.PositionId).ToArray(),
                field, caption, prompt, Prepare, () => !selection.Where((row, i) => !RowMatches(row, targets[i])).Any());
            menu.Items.Add(item);
            return true;
        }

        void AddFamilyClear(ScopedFinancialBasis basis)
        {
            if (selection.Any(r => r.IsTransport || r.IsFact || r.MemberIds.Length == 0 ||
                r.Kind is not ("pos" or "system"))) return;
            var frozen = selection.Select(r => r.MemberIds.ToArray()).ToArray();
            var roots = frozen.SelectMany(ids => ids).ToArray();
            var chosen = roots.ToHashSet();
            if (chosen.Count != roots.Length) return;
            var components = data.PlanComponents.Where(c => chosen.Contains(c.Parent)).ToArray();
            var visible = data.Rows.Where(r => chosen.Contains(r.Id)).ToArray();
            if (visible.Length != roots.Length || visible.Any(r => !r.ProcurementIdentityKnown || r.Fact || r.FactPrice.HasValue) ||
                components.Any(c => c.Fact) || linkedSystem && visible.Any(r => r.SystemId != system)) return;
            if (components.Length == 0 && selection.Length == 1 && !groupedPlan && !linkedGroup &&
                SummaryCellAllowed(hit, "m_ucost") && !string.IsNullOrWhiteSpace(SummaryInlineText(hit, "m_ucost"))) return;
            var description = components.Length == 0 ? purchase :
                $"{purchase} вместе с комплектующими ({components.Length})";
            var item = new MenuItem { Header = $"{description} ({roots.Length})" };
            long? complete = (linkedSystem || legalMainSystem || kpSystem) && ScopedSummaryUnfiltered ? system : null;
            bool Current() => ReferenceEquals(basis, _scopedSummaryNumberedPlan) &&
                ReferenceEquals(data, _costSummaryData) && FinancialBasisCurrent(basis, _scopedSummaryCursor) &&
                !selection.Where((r, i) => r.IsFact || !frozen[i].AsSpan().SequenceEqual(r.MemberIds)).Any();
            SqlWritePreparedCommand Prepare()
            {
                var command = SqlFinancialGraphCommand.CreateSummaryFamilyClear(basis.Original, data, roots, complete,
                    Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }
            item.Click += async (_, _) => await ClearAsync(roots, "purchase_price", purchase, description,
                Prepare, Current, clearFamilies: true);
            menu.Items.Add(item);
        }

        void AddFinancialPlanClear(string caption, ScopedFinancialBasis? numberedBasis = null)
        {
            if (familyClear) return;
            var basis = numberedBasis ?? _scopedSummaryFinancial;
            if (basis is null || !FinancialBasisCurrent(basis, cursor) ||
                document.Kind != basis.Original.Identity.Kind ||
                main && numberedBasis is null && !basis.LegalMainSummaryPriceProven ||
                addendum && !basis.LegalAddendumSummaryPlanProven) return;
            var original = addendum ? basis.Original with { EstimateCells = true } : basis.Original;
            var groupIds = groupedPlan ? hit.MemberIds.ToArray() : null;
            var groupName = hit.Name;
            var groupUnit = hit.Unit;
            var priceKey = sameGroup ? MaterialsMerge.IdentityKey(groupName, groupUnit) : default;
            bool InGroup(CostSummaryRow record) => sameGroup
                ? MaterialsMerge.IdentityKey(record.Name, record.Unit) == priceKey : record.SystemId == system;
            // Only KP has a plain numeric group action when no procurements exist.
            // A linked ДС system instead proves every native member and missing purchase below.
            if (groupedPlan && document.Kind == "kp")
            {
                var hasPurchase = false;
                foreach (var record in data.Rows)
                {
                    if (!InGroup(record)) continue;
                    if (record is not { ProcurementIdentityKnown: true, Fact: false, Kids: false }) return;
                    hasPurchase |= record.NativeProcurementId.HasValue;
                }
                if (!hasPurchase) return; // the plain numeric group already supplies this action
            }
            var displayed = DisplayedById();
            var targets = new SqlFinancialGraphCommand.SummaryPlanClearTarget[groupIds?.Length ?? selection.Length];
            var ids = new HashSet<long>();
            var hasValue = false;
            for (var i = 0; i < targets.Length; i++)
            {
                var row = groupIds is null ? selection[i] : hit;
                var visible = displayed[groupIds is null ? row.PositionId : groupIds[i]].Take(2).ToArray();
                if (visible is not [{ ProcurementIdentityKnown: true, Fact: false, Kids: false } record])
                    return; // a fact (including zero) or unknown procurement rejects the entire selection
                SqlFinancialGraphCommand.SummarySaleTarget target = groupIds is null
                    ? new(row.PositionId, row.SystemId, row.Name, row.Unit)
                    : new(record.Id, record.SystemId, record.Name, record.Unit);
                if ((groupIds is null ? !MatchesFinancialRow(row, target) : !InGroup(record)) ||
                    row.IsFact || !ids.Add(target.Position) ||
                    !SqlFinancialGraphCommand.TryGetSummaryMaterialClearEvidence(original, target,
                        "purchase_price", out var price, out var formula)) return;
                targets[i] = new(target, record.NativeProcurementId);
                hasValue |= price.Value is not null || formula.Value is not null;
            }
            if (!hasValue) return;
            SqlFinancialGraphCommand.SummaryPlanClearTarget[]? linkedMembers = null;
            if (linkedSystem || linkedSelection)
            {
                linkedMembers = LinkedSummaryPlanMembers(original, system, data.Rows, targets, unfilteredHeading: linkedSystem && ScopedSummaryUnfiltered);
                if (linkedMembers is null) return;
            }
            var countLabel = linkedMembers is { Length: var total } && total != targets.Length
                ? $"{targets.Length} из {total}" : targets.Length.ToString();
            var item = new MenuItem { Header = $"{caption} ({countLabel})" };
            SqlWritePreparedCommand Prepare()
            {
                var command = SqlFinancialGraphCommand.CreateSummaryPlanClear(original, targets, Guid.NewGuid(), session,
                    linkedSystem: linkedMembers is not null ? system : null, linkedMembers: linkedMembers);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }
            item.Click += async (_, _) => await ClearAsync(targets.Select(target => target.Row.Position).ToArray(),
                "purchase_price", caption, groupIds is null ? caption : $"{caption} в группе «{groupName}»",
                Prepare, () => (numberedBasis is null ? ReferenceEquals(basis, _scopedSummaryFinancial) :
                        ReferenceEquals(basis, _scopedSummaryNumberedPlan) && _summaryMode == "kp") &&
                    FinancialBasisCurrent(basis, _scopedSummaryCursor) &&
                    (groupIds is null
                        ? !selection.Where((row, i) => row.IsFact || !MatchesFinancialRow(row, targets[i].Row)).Any()
                        : (linkedSystem ? IsScopedSummaryLinkedPlanSystemHeading(hit) :
                            sameGroup ? IsScopedSummarySamePriceGroup(hit, allowMain: true) :
                            main ? IsScopedSummaryLegalMainSystemHeading(hit) : IsScopedSummarySystemHeading(hit)) &&
                            hit.SystemId == system && hit.Name == groupName && hit.Unit == groupUnit &&
                            groupIds.AsSpan().SequenceEqual(hit.MemberIds)));
            menu.Items.Add(item);
        }

        void AddFinancialSaleClear(string caption)
        {
            if (_scopedSummaryFinancial is not { } basis || !FinancialBasisCurrent(basis, cursor) ||
                document.Kind != basis.Original.Identity.Kind ||
                document.Kind == "main" && !basis.LegalMainSummaryPriceProven ||
                _summaryFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind) != true) return;
            var targets = new SqlFinancialGraphCommand.SummarySaleTarget[selection.Length];
            var ids = new HashSet<long>();
            var hasValue = false;
            for (var i = 0; i < selection.Length; i++)
            {
                var row = selection[i];
                var target = new SqlFinancialGraphCommand.SummarySaleTarget(row.PositionId, row.SystemId, row.Name, row.Unit);
                if (!MatchesFinancialRow(row, target) || !ids.Add(target.Position) ||
                    !SqlFinancialGraphCommand.TryGetSummarySaleClearEvidence(basis.Original, target, out var price, out var formula))
                    return; // the whole selection must have price/formula evidence
                targets[i] = target;
                hasValue |= price.Value is double amount && amount != 0d || formula.Value is not null;
            }
            if (!hasValue) return;
            var item = new MenuItem { Header = $"{caption} ({targets.Length})" };
            SqlWritePreparedCommand Prepare()
            {
                var command = SqlFinancialGraphCommand.CreateSummarySaleClear(basis.Original, targets, Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            }
            item.Click += async (_, _) => await ClearAsync(targets.Select(target => target.Position).ToArray(),
                "price", caption, caption, Prepare, () => ReferenceEquals(basis, _scopedSummaryFinancial) &&
                    FinancialBasisCurrent(basis, _scopedSummaryCursor) &&
                    _summaryFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind) == true &&
                    !selection.Where((row, i) => !MatchesFinancialRow(row, targets[i])).Any(), linked: true);
            menu.Items.Add(item);
        }

        static bool MatchesFinancialRow(SummaryRow row, SqlFinancialGraphCommand.SummarySaleTarget target) =>
            row is { Kind: "pos", HasKids: false, IsTransport: false, SupplierGroupKey: null, PositionId: > 0 } &&
            row.MemberIds is [var id] && id == target.Position && row.PositionId == target.Position &&
            row.SystemId == target.System && row.Name == target.Name && row.Unit == target.Unit;

        async Task ClearAsync(long[] targets, string field, string caption, string prompt,
            Func<SqlWritePreparedCommand> prepare, Func<bool> rowsCurrent, bool linked = false, bool clearFamilies = false)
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
            var confirmation = linked
                ? $"{prompt} у выбранных позиций: {targets.Length}? Связанные расчёты обновятся по обычным правилам."
                : $"{prompt} у выбранных позиций: {targets.Length}? Остальные цены не изменятся.";
            if (MessageBox.Show(window, confirmation, caption, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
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
                IReadOnlyDictionary<long, CostSummaryRow> money;
                try
                {
                    (prepared, money) = await Task.Run(() =>
                    {
                        var command = prepare();
                        return (command, SqlServerCostSummary.PreparedMoneyRows(data, targets, command.Intent.Changes, clearFamilies));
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
                Action<PendingCellOutcome>? preview = null;
                await SubmitScopedEstimateAsync(prepared, caption, field, string.Empty,
                    recoveryPositions: targets, ownerBeforeAdmission: Current,
                    cellOutcome: outcome => NotifyPendingCellOutcome(preview, outcome),
                    displayAccepted: () =>
                    {
                        // Paint only admitted members of this frozen view. Membership, sort,
                        // missing counts and editor originals remain owned by the confirmed projection.
                        if (field == "purchase_price")
                        {
                            preview = BeginSummaryPlanClear(groupedPlan || linkedGroup ? SummaryGrid.Items.OfType<SummaryRow>() : selection,
                                targets, prepared, data, money, Current);
                            preview = WithSummaryAggregate(preview, prepared, money);
                            return;
                        }
                        if (groupedPlan || PreparedSummaryClearCell(field, _summaryMissingOn ? SummaryMissingSelected() : null)
                            is not { } display) return;
                        var edited = SummaryNativeClearRows(selection, field, prepared.Intent.Changes);
                        preview = BeginSummaryDisplay(edited, row => row.BeginSalePricePreview(display.Cell.Text, display.Column,
                            markup: field == "price" ? null : "", marked: display.Cell.Marked, money: SummaryMoneyForDisplay(row, money)), Current);
                        preview = WithSummaryAggregate(preview, prepared, money);
                    });
            }
            catch (Exception ex)
            {
                if (menuOwnerCurrent() && _visibleEstimateMode == "summary" && SummaryPanel.IsVisible)
                    SetStatus(ex.Message, true);
            }
        }
    }
}
