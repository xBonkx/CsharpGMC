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

    private sealed record MaterialsSupplierPublication(SqlProcurementFieldCommand Command, SqlWriteReceipt Receipt);
    private MaterialsSupplierPublication? _materialsSupplierPublication;

    private SqlTotalsArticleOriginal? _scopedMaterialsArticles;
    private ScopedMaterialsSupplierBasis? _scopedMaterialsSupplier;
    private sealed record ScopedMaterialsSnapshot(SqlWriteFeedCursor Cursor, CostMaterialsData Data, ScopedCells? Cells,
        SqlTotalsArticleOriginal? Articles, IReadOnlySet<string> EnabledKinds, ScopedMaterialsSupplierBasis? Suppliers, bool HistoryLost)
    {
        internal long MinimumValidVersion { get; init; }
        internal ScopedMaterialsMarkupBasis? Markup { get; init; }
        internal ScopedFinancialBasis? Financial { get; init; }
        internal OrdinarySalePublication<CostMaterialsPosition>? OrdinarySales { get; init; }
        internal MaterialsPalette? Palette { get; init; }
        internal SqlServerCostSummary.MaterialPlanLeaf? PlanLeaf { get; init; }
        // Only the actual native root selection's deterministic budget exit.
        // Missing/unsupported/failed cell role reads must never acquire this proof.
        internal bool CellsRootBudgetExceeded { get; init; }
    }

    private static ScopedMaterialsSnapshot ReadScopedMaterialsSnapshot(SqlConnection conn, SqlTransaction tx,
        string nonce, int contract, string kind, SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        CancellationToken token, (bool IsPhysicalStage, bool MoneyFromStages) stageGroupHint, Action<CostMaterialsData>? displayReady = null,
        bool ordinaryHint=false, bool companyFirstHint=false, MaterialsPaletteLoan? paletteLoan=null,
        SqlFinancialGraphOriginal.UnchangedSummarySource? derivedParent=null)
    {
        var cursor = checkpoint.Cursor;
        var enabledKinds = checkpoint.EnabledKinds;
        var financial = !cursor.IsPartial && enabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind);
        // Таблица, операнды наценки и финансовый граф читают позиции одним пакетом; без допуска
        // графа наценка недоступна так же, как прежде, и остаётся один пакет таблицы.
        StartupTrace.Mark("materials_scoped_native_full_read");
        var common = SqlMaterialsSnapshotRead.Read(conn, tx, contract, token,
            captureProcurementIdentity: financial || enabledKinds.Contains(SqlProcurementFieldCommand.FixtureKind),
            graphAndMarkup: financial, displayReady: displayReady,
            captureRootExtras: financial && enabledKinds.Contains(SqlSchema32NoteCommand.CommandKind),
            openingSales:financial && !checkpoint.HistoryLost?SqlOrdinarySaleOpening.Begin(tx,contract,nonce,cursor,ordinaryHint):null);
        var data = common.Data;
        SqlTotalsArticleOriginal? articles = null;
        // The shared batch's other contracts are exactly the owner's direct stages.
        // Even before one has a fixed amount, the independent article query cannot
        // return a row. Still read the complete native stage owner in this Snapshot.
        bool hasStage = common.Graph is { HasOtherContract: true } graphOwner && graphOwner.OwnerId == contract;
        try { articles = SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, contract, kind, token,
            includeTransportNote: true, stageGroupHint: stageGroupHint.IsPhysicalStage || stageGroupHint.MoneyFromStages || hasStage); }
        catch (SqlWriteDependencyException) { /* unsupported documents stay read-only */ }
        // The extra palette accepts only CompanyId > 0. Direct ordinary articles
        // require SQL NULL; extended articles carry the actual company field.
        // An absent article role is not a negative proof: keep the original lookup.
        bool noPaletteCompany = articles is { Schema32Fixture: true } && articles.ContractId == contract &&
            articles.ProtocolEpoch == cursor.ProtocolEpoch && articles.LegalOwner?.CompanyId is null;
        var materialNoteFallback = !cursor.IsPartial && enabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) &&
            MaterialsEditPolicy.AllowsOwnedNoteSnapshot(kind, stageGroupHint.IsPhysicalStage, stageGroupHint.MoneyFromStages);
        bool rootBudgetExceeded=false;
        var companyRootExclusion=CaptureMaterialsCompanyRootExclusion(tx,contract,kind,checkpoint,common,articles,stageGroupHint);
        var cells = ReadScopedMaterialsCells(conn, tx, nonce, contract, common, cursor, token, materialNoteFallback, out var planLeaf,
            materialRootBudgetExceeded:()=>rootBudgetExceeded=true,companyRootExclusion:companyRootExclusion);
        // A fresh identical complete checkpoint plus the existing native
        // article/legal owner and complete material graph fence the loan.
        // Missing/stale roles simply use the original palette reader.
        var reusePalette=paletteLoan is {} held && checkpoint.MatchesDisplayFloor(held.Cursor,held.Kinds) &&
            articles?.LegalOwner==held.Identity && held.Identity.ContractId==contract &&
            common.Graph is {HasOtherContract:false} paletteGraph && paletteGraph.OwnerId==contract
            ? held:null;
        var snapshot = new ScopedMaterialsSnapshot(cursor, data, cells, articles, enabledKinds,
            ReadScopedMaterialsSuppliers(conn, tx, contract, data, cursor, enabledKinds, token, companyFirstHint,companyRootExclusion), checkpoint.HistoryLost)
        {
            MinimumValidVersion = checkpoint.MinimumValidVersion,
            PlanLeaf = planLeaf,
            CellsRootBudgetExceeded = cells is null && rootBudgetExceeded,
            Palette = noPaletteCompany ? null : ReadMaterialsPalette(conn, tx, contract, kind, data, cells, cursor, enabledKinds, token, stageGroupHint.IsPhysicalStage,reusePalette,common.Graph,companyRootExclusion),
            Markup = ReadScopedMaterialsMarkup(common, data, cursor),
            Financial = ReadScopedFinancialBasis(conn, tx, nonce, contract, cursor, enabledKinds, token, shared: common)
        };
        // Bind the new common financial-root lane to the typed plan operands
        // from the SAME Snapshot batch. No SQL or proof from a later UI row.
        if(snapshot.Financial is {} graph && snapshot.Markup is {} plans &&
            ReferenceEquals(graph.Cursor,plans.Cursor))
            snapshot=snapshot with {Financial=WithFinancialRootSeries(graph,plans.Originals,token,materialsSale:true)};
        if(snapshot.Financial is {Original.Identity.CompanyId:null or >0} prices && financial && !data.Locked &&
            (prices.Original.Identity.CompanyId.HasValue || data.Positions.Any(p=>p.NativeProcurementId.HasValue)))
        {
            var numbers=new Dictionary<(long,string),SqlScopedNumericCell>();
            // A plain owner already has exact scalar originals for vacant
            // roots. Capture only the missing procurement-backed group roles.
            var roots=data.Positions.Where(p=>p is {ParentId:null,Work:false,IsAreaSummary:false})
                .GroupBy(p=>MaterialsMerge.IdentityKey(p.Name,p.Unit)).Where(g=>g.Count()>1).SelectMany(g=>g)
                .Where(p=>prices.Original.Identity.CompanyId.HasValue || p.NativeProcurementId.HasValue);
            AppendGroupMaterialPrices(conn,tx,nonce,roots.Select(p=>new GroupPriceSource(p.Id,p.SystemId,p.Name,p.Unit,
                p.Fact.HasValue,true,p.NativeProcurementId,p.NativeSaleValues,p.NativeCostValues)),prices,numbers,false,token);
            snapshot=snapshot with {Financial=prices with {GroupPrices=numbers}};
        }
        if(snapshot.Financial is {} tab && snapshot.Markup is {} markup &&
            ReferenceEquals(markup.Cursor,tab.Cursor) && ReferenceEquals(tab.Original.Graph,common.Graph) &&
            data.Positions.Any(p=>p is {ParentId:null,IsAreaSummary:true,Work:false,Fact:null,NativeProcurementId:>0}))
        {
            var proof=ProveDerivedMaterialsGraph(derivedParent,tab,checkpoint,nonce,contract,token);
            if(proof is not null)snapshot=snapshot with {Financial=tab with {DerivedMaterialsGraph=proof}};
        }
        if (OrdinarySalePublication<CostMaterialsPosition>.OpeningPublicationFor(data,cursor) is {} opening)
            return snapshot with { OrdinarySales=opening };
        if (snapshot.HistoryLost || snapshot.Financial is not { } financialBasis ||
            !ReferenceEquals(financialBasis.Original.Graph, common.Graph) ||
            SqlLinkedFinancialGraph.OrdinarySaleSource(tx, financialBasis.Original) is not { } source)
            return snapshot;
        var proofs = data.CaptureOrdinarySales(contract, cursor, (system, id, qty, price) =>
            source.Capture(tx, system, id, qty, price), token);
        return snapshot with { OrdinarySales = proofs };
    }

    // Runs only in the existing native Materials worker. The separate canonical
    // parent is already held, and the shared graph has just been read. Compare
    // once (never on editor admission); no extra SQL or inferred native seal.
    private static DerivedMaterialsGraphWitness? ProveDerivedMaterialsGraph(
        SqlFinancialGraphOriginal.UnchangedSummarySource? parent,ScopedFinancialBasis tab,
        SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,string nonce,int contract,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(parent is null || !SqlFinancialGraphOriginal.MatchesWarmNativeSummary(parent,nonce,contract,checkpoint) ||
            !SqlNoteWriteBaseline.IsIndependentNumericOwner(parent.Original.Identity) ||
            parent.Original.Graph.HasOtherContract || parent.Original.Graph.HasLinkedWarmTerms ||
            !ReferenceEquals(tab.Cursor,checkpoint.Cursor) || tab.Original.Identity!=parent.Original.Identity ||
            tab.Original.FixtureNonce!=nonce || tab.Original.SummaryLink is not null ||
            tab.Original.Graph.OwnerId!=contract || tab.Original.Graph.HasOtherContract)
        {
            StartupTrace.Mark("materials_derived_plan_parent_unavailable");
            return null;
        }
        if(!SqlLinkedFinancialGraph.Same(parent.Original.Graph,tab.Original.Graph))
        {
            StartupTrace.Mark("materials_derived_plan_parent_graph_mismatch");
            return null;
        }
        token.ThrowIfCancellationRequested();
        StartupTrace.Mark("materials_derived_plan_parent_graph_proved");
        return new(parent,tab.Original,tab.Cursor);
    }

    // Only the just-read article owner and complete native graph in THIS
    // Snapshot may disprove the ordinary NULL-company cell readers. A cached
    // UI owner, absent article role, linked stage or incomplete feed is not proof.
    private static SqlPlainPositionRead.CompanyRootExclusion? CaptureMaterialsCompanyRootExclusion(
        SqlTransaction tx,int contract,string kind,SqlFeedSnapshot.OwnedProjectionCheckpoint checkpoint,
        SqlMaterialsSnapshotRead.Result common,SqlTotalsArticleOriginal? articles,
        (bool IsPhysicalStage,bool MoneyFromStages) stageGroupHint)
    {
        var cursor=checkpoint.Cursor;
        return kind=="kp" && !stageGroupHint.IsPhysicalStage && !stageGroupHint.MoneyFromStages &&
            !checkpoint.HistoryLost && !cursor.IsPartial && !common.Data.Locked &&
            checkpoint.EnabledKinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) &&
            checkpoint.EnabledKinds.Contains(SqlSchema32NoteCommand.CommandKind) &&
            common.Graph is {HasOtherContract:false} graph && graph.OwnerId==contract &&
            articles is {Schema32Fixture:true,StageGroup:false,LegalHasActs:false,LegalOwner:{ } owner} &&
            articles.ContractId==contract && articles.ProtocolEpoch==cursor.ProtocolEpoch &&
            owner.ContractId==contract && owner.ObjectId==articles.ObjectId && owner.ProtocolEpoch==cursor.ProtocolEpoch &&
            SqlNoteWriteBaseline.IsIndependentNumericOwner(owner)
            ? new(tx,owner,cursor):null;
    }

    private void PublishScopedMaterialsSnapshot(ScopedMaterialsSnapshot scoped, MaterialsPreparedProjection prepared,
        string localRevision, MaterialsSupplierPublication? supplierPublication = null,
        bool supplierMatches = false, long pricePreviewReadback = 0, bool prewarm = false,
        CostTabIdentityPreview[]? identityReadback = null, bool preferAddressedGroupPatch=false)
    {
        var visit = _materialsFeedVisit;
        var load = _materialsLoadVersion;
        var document = _estimate;
        var owner = _scopedCursor;
        var displayed = _scopedMaterialsCursor;
        var observed = _materialsFeedObserved;
        // A prewarm publishes to the still-hidden tab while the estimate is shown.
        bool PublicationCurrent() => !_detached &&
            (_visibleEstimateMode == "materials" || prewarm && _visibleEstimateMode == "estimate") &&
            _materialsFeedVisit == visit && _materialsLoadVersion == load &&
            localRevision == _serverRevision &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(owner, _scopedCursor) &&
            ReferenceEquals(displayed, _scopedMaterialsCursor) && ReferenceEquals(observed, _materialsFeedObserved) &&
            ReferenceEquals(scoped.Data, _materialsData) &&
            ReferenceEquals(supplierPublication, _materialsSupplierPublication);

        // A refresh may raise synchronous WPF presentation/selection events.
        // Neither the old nor the new SQL originals may authorize edits until
        // the authoritative rows and the current filter have been published.
        _materialsRevision = "";
        _materialsData = scoped.Data;
        _materialsPreparedProjection = prepared;
        try
        {
            MaterialsPrepareCache();
            MaterialsRebuild(preserveRows: true,preferAddressedGroupPatch:preferAddressedGroupPatch);
            if (!PublicationCurrent()) return;
            _materialsPendingOrder = null;
            PublishScopedMaterialsEvidence(scoped);
            _materialsRevision = localRevision;
            if (supplierPublication is not null)
            {
                _materialsSupplierPublication = null;
                if (!supplierMatches || scoped.HistoryLost)
                {
                    ClearScopedEstimateHistory();
                    SetStatus("Поставщик записан, но актуальные группы или история изменились. Показаны данные SQL; отмена недоступна.", true);
                }
                else SetStatus("Поставщик сохранён; группы сверены с SQL Server.", false);
            }
            UpdateUndoButtons();
            SettleMaterialsSalePreviews(pricePreviewReadback);
            if (_materialsFeedVisit == visit && _materialsLoadVersion == load && _materialsRevision == localRevision &&
                ReferenceEquals(scoped.Data, _materialsData) && ReferenceEquals(scoped.Cursor, _scopedMaterialsCursor))
                ClearCostTabIdentityPreview(identityReadback);
        }
        catch (Exception ex)
        {
            if (!PublicationCurrent()) return;
            // Keep the last observed journal identity for the next explicit
            // reload, but do not admit writes against a partially bound view.
            _scopedMaterialsCells = null;
            _materialsPlanLeaf = null;
            _scopedMaterialsSupplier = null;
            _scopedMaterialsInvoiceFact = null;
            _scopedMaterialsArticles = null;
            _scopedMaterialsCursor = null;
            SetStatus("Материалы: ошибка публикации данных — " + ex.Message, true);
            throw;
        }
    }

    private OrdinarySalePublication<CostMaterialsPosition>? _publishedMaterialsOrdinarySales;

    private void PublishScopedMaterialsEvidence(ScopedMaterialsSnapshot scoped)
    {
        // A complete reread restores the projection, not the expired journal history.
        if (scoped.HistoryLost) ClearScopedEstimateHistory();
        var parent = _scopedCursor;
        _materialsCellBaseline = null;
        _materialsCellBaselineRevision = "";
        _scopedMaterialsCells = scoped.Cells;
        _materialsPlanLeaf = scoped.PlanLeaf;
        _scopedMaterialsMarkup = scoped.Markup;
        _scopedMaterialsPalette = scoped.Palette;
        _scopedMaterialsFinancial = scoped.Financial;
        _publishedMaterialsOrdinarySales = scoped.OrdinarySales;
        _scopedMaterialsSupplier = scoped.Suppliers;
        _scopedMaterialsInvoiceFact = scoped.Suppliers?.InvoiceFact;
        _scopedMaterialsArticles = scoped.Articles;
        _scopedMaterialsCursor = scoped.Cursor;
        _materialsFeedBasis = scoped.Cursor;
        _materialsFeedObserved = scoped.Cursor;
        _materialsFeedKinds = scoped.EnabledKinds;
        RequestExpiredParentReadback(parent,scoped.Cursor,scoped.MinimumValidVersion);
        _ = ProbeMaterialsCatalogAsync(scoped);
    }

    private static SqlFeedSnapshot.OwnedProjectionCheckpoint CaptureMaterialsRecoveryCheckpoint(
        SqlConnection conn, SqlTransaction tx, CancellationToken ct, SqlWriteFeedCursor owner,
        SqlWriteFeedCursor? materialsBasis, SqlWriteFeedCursor? observed)
    {
        // A no-op observation advances the forward floor, but does not refresh
        // the displayed projection or prove its local Undo history is retained.
        var newestDisplay = SqlFeedSnapshot.RequireRecoveryBasis(owner, materialsBasis);
        var newest = SqlFeedSnapshot.RequireRecoveryBasis(newestDisplay, observed);
        var oldestDisplay = SqlFeedSnapshot.OldestDisplayed(owner,materialsBasis);
        return SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
            displayed: oldestDisplay, probeCursor: newest);
    }

    private bool MaterialsRowsPublished(CostMaterialsData previous) =>
        _materialsMode == "kp" && _materialsSort == "kp"
            ? _materialsKpContract == _contractId && ReferenceEquals(_materialsKpPublished, previous)
            : _materialsOrderedPublished is { } ordered && ordered.Contract == _contractId &&
                ordered.Mode == _materialsMode && ordered.Sort == _materialsSort &&
                ordered.OrderVersion == _materialsOrderVersion && ReferenceEquals(ordered.Data, previous) &&
                ReferenceEquals(ordered.Rows, _materialsBuilt);

    private bool IsVisibleMaterialsSingleNoteHistory(SqlWritePreparedCommand command) =>
        _visibleEstimateMode == "materials" && command.Adapter is SqlSchema32NoteCommand { IsSingleMaterialNote: true };

    private bool MaterialsSingleNoteHistoryPublished((SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step) =>
        step.Command.Adapter is SqlSchema32NoteCommand note && step.Result.Receipt is { } receipt &&
        MaterialHistoryPublicationCurrent(note.Kind, note.Nonce) && _scopedMaterialsCells is { } cells &&
        note.MatchesSingleMaterialNoteReadback(receipt, cells.AdditionalText);

    private Func<bool> CaptureMaterialsSingleNoteHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous)
    {
        var grid = MaterialsGrid;
        var item = grid?.CurrentCell.Item;
        // The receipt targets the row, not the selection. Only a change during handoff cancels it.
        return CaptureMaterialsScalarHistoryOwner(undo, previous, () => grid is not null &&
            ReferenceEquals(grid, MaterialsGrid) && ReferenceEquals(item, grid.CurrentCell.Item) &&
            MaterialsSingleNoteHistoryPublished(previous));
    }

    private bool IsVisibleMaterialsSaleHistory(SqlWritePreparedCommand command) =>
        _visibleEstimateMode == "materials" && command.Adapter is SqlPurchasePriceKeyCommand
            { IsDirectMaterialsSalePrice: true } or SqlPurchasePriceKeyCommand { IsDirectExistingMaterialsPrice: true } or
            SqlPurchasePriceKeyCommand { IsExplicitMaterialsPriceClear: true };

    // The parent ACK is not evidence that these Materials rows were successfully rebound.
    // Check the existing native postimage, including its formula, not the selected row or formatted text.
    private bool MaterialsSaleHistoryPublished((SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) step) =>
        step.Command.Adapter is SqlPurchasePriceKeyCommand number && step.Result.Receipt is { } receipt &&
        (_estimate is { Locked: false } || number.IsExplicitMaterialsPriceClear && number.Field == SqlPositionNumericField.PurchasePrice) &&
        MaterialHistoryPublicationCurrent(number.Kind, number.FixtureNonce) &&
        (number.IsDirectExistingMaterialsPrice
            ? _scopedMaterialsInvoiceFact is { } basis && ReferenceEquals(basis.Cursor, _scopedMaterialsCursor) &&
              number.PositionIds.Single() is var id && basis.DirectRoots?.Contains(id) == true && MatchesScopedMaterialsInvoiceFact(basis, id) &&
              (number.Field == SqlPositionNumericField.SalePrice ? basis.MarkupSales : basis.MarkupPlans)?.TryGetValue(id, out var cell) == true &&
              number.MatchesDirectMaterialsPublication(receipt, cell, basis.Originals[id])
            : _scopedMaterialsCells is { } cells && number.MatchesOwnedReadback(receipt, cells.Numbers) &&
              MaterialsSaleGroupPublished(number));

    private bool MaterialsSaleGroupPublished(SqlPurchasePriceKeyCommand number) =>
        !number.HasDisplayedGroup ||
        _materialsBuilt.Any(row => row.IsGroup && number.MatchesOwnedGroupComposition(row.MemberIds));

    private bool MaterialHistoryPublicationCurrent(string kind, string? nonce) =>
        _visibleEstimateMode == "materials" && IsLoaded && IsVisible && IsEnabled && !_detached && MaterialsPanel.IsVisible &&
        !_materialsLoading && !_materialsBusy && !_materialsFilterDeferred && !_materialsSearchDirty &&
        !_materialsProjection.IsPending && !_materialsViewProjection.IsPending && !_materialsSearchProjection.IsPending &&
        !_serverConflict && _estimate is { } estimate && _materialsData is { } data && data.Locked == estimate.Locked && MaterialsRowsPublished(data) &&
        _materialsRevision.Length != 0 && _materialsRevision == _serverRevision && _publishedEstimateRevision == _serverRevision &&
        _scopedMaterialsCursor is { } cursor && ReferenceEquals(cursor, _materialsFeedBasis) && cursor.IsCompletedContinuationOf(_scopedCursor) &&
        _materialsFeedObserved?.IsCompletedContinuationOf(cursor) == true && _materialsFeedKinds?.Contains(kind) == true && nonce is not null && _scopedReadNonce == nonce;

    private Func<bool> CaptureMaterialsSaleHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous) =>
        CaptureMaterialsScalarHistoryOwner(undo, previous, () => MaterialsSaleHistoryPublished(previous));

    private Func<bool> CaptureMaterialsScalarHistoryOwner(bool undo,
        (SqlWritePreparedCommand Command, SqlWriteExecutionResult Result) previous, Func<bool> published)
    {
        var steps = undo ? _scopedUndo : _scopedRedo;
        var visit = _materialsFeedVisit;
        var load = _materialsLoadVersion;
        var cells = _scopedMaterialsCells;
        var data = _materialsData;
        var cursor = _scopedMaterialsCursor;
        var observed = _materialsFeedObserved;
        var owner = _scopedCursor;
        var rows = MaterialsGrid?.ItemsSource;
        var window = Window.GetWindow(this);
        return () => visit == _materialsFeedVisit && load == _materialsLoadVersion && published() &&
            ReferenceEquals(cells, _scopedMaterialsCells) && ReferenceEquals(data, _materialsData) &&
            ReferenceEquals(cursor, _scopedMaterialsCursor) && ReferenceEquals(observed, _materialsFeedObserved) &&
            ReferenceEquals(owner, _scopedCursor) && rows is not null && ReferenceEquals(rows, MaterialsGrid?.ItemsSource) &&
            window is not null && ReferenceEquals(window, Window.GetWindow(this)) && steps.Count != 0 &&
            ReferenceEquals(previous.Command, steps[^1].Command) && ReferenceEquals(previous.Result, steps[^1].Result) &&
            !HasActiveEstimateEdit() && !HasNestedCacheActivity;
    }

    private bool CanPollScopedMaterials(bool foreground = false) =>
        _estimate is { } estimate && ScopedEstimateReady(estimate) &&
        MaterialsPanel.IsVisible && _visibleEstimateMode == "materials" &&
        Window.GetWindow(this) is { IsActive: true } && !_reloadAfterAttach &&
        !_reloadTimer.IsEnabled && CanReadSettledEstimate && ScopedPeerRecoveryReadReady() && !_serverConflict &&
        _materialsExcelCancellation is null && !_materialsLoading && !_materialsBusy &&
        !_materialsSearchDirty && !_materialsViewProjection.IsPending &&
        !_materialsProjection.IsPending && !_materialsSearchProjection.IsPending &&
        _materialsSupplierPublication is null &&
        _costTabSavingMode is null && !HasGridEdit(MaterialsGrid) &&
        !System.Windows.Interop.ComponentDispatcher.IsThreadModal && (foreground || Mouse.LeftButton == MouseButtonState.Released) &&
        (foreground || !(Keyboard.FocusedElement is TextBox input && IsInside(input, this)));

    private async Task PollScopedMaterialsAsync(bool foreground = false)
    {
        if (_materialsSupplierPublication is { } pending)
        {
            // Foreground read may have escaped its finally after the estimate
            // was settled. Let the existing idle owner retry a full snapshot
            // only after it can actually publish it. Never replay the write.
            if (!_materialsLoading && !_materialsBusy && _costTabSavingMode is null &&
                _scopedConfirmedReadback is null && !_saveAwaitingReadback &&
                IsLoaded && IsVisible && IsEnabled && !_detached &&
                Window.GetWindow(this) is { IsActive: true } && MaterialsPanel.IsVisible &&
                !_reloadTimer.IsEnabled && CanTransferDocument && !_serverConflict &&
                !HasGridEdit(MaterialsGrid) && !System.Windows.Interop.ComponentDispatcher.IsThreadModal &&
                Mouse.LeftButton == MouseButtonState.Released)
                await LoadMaterialsAsync(force: true, supplierRetry: pending);
            return;
        }
        if (!CanPollScopedMaterials(foreground) || _scopedCursor is not { IsPartial: false } owner ||
            _scopedReadNonce is not { } nonce || _estimate is not { } document) return;
        var displayed = _scopedMaterialsCursor;
        var basis = _materialsFeedBasis;
        var previous = _materialsData;
        var initialRevision = _materialsRevision;
        var revision = _serverRevision;
        var canProbe = previous is not null && displayed is { IsPartial: false } &&
            ReferenceEquals(basis, displayed) && displayed.IsCompletedContinuationOf(owner) &&
            initialRevision.Length != 0 && initialRevision == revision;
        var derivedParent=CaptureDerivedMaterialsParent(document,owner,nonce);
        using var cancellation = new CancellationTokenSource();
        BeginScopedEstimatePoll(MaterialsPanel, cancellation);
        var token = cancellation.Token;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        var kind = _doc.Kind;
        var stageGroupHint = (IsPhysicalStage: _doc.IsStage, MoneyFromStages: _estimate?.MoneyFromStages == true);
        var ordinaryHint=SqlOrdinarySaleOpening.MayProbe(_doc,contract,stageGroupHint.MoneyFromStages);
        // Only a captured company KP can request the additional native first
        // assignment projection. This is a query hint, not write authority.
        var companyFirstHint=_doc is { Kind: "kp", CompanyId: > 0, Locked: false, IsStage: false, StageRest: false, BaseContractId: null };
        var version = _materialsLoadVersion;
        var visit = _materialsFeedVisit;
        var viewAtStart = (_materialsMode, _materialsSort, _materialsOrderVersion);
        // Only a fully published, settled display may skip its rebuild.
        var published = canProbe && previous is not null && MaterialsRowsPublished(previous);
        var observed = _materialsFeedObserved;
        var probeCursor = observed ?? displayed ?? owner;
        var probeKinds = _materialsFeedKinds;
        var pricePreviewReadback = CaptureMaterialsSalePreviewReadback();
        var identityReadback = CaptureCostTabIdentityReadback(materials: true);
        bool Current() => !token.IsCancellationRequested && CanPollScopedMaterials(foreground) &&
            _contractId == contract && _sqlConnectionString == connection && _scopedReadNonce == nonce &&
            _materialsLoadVersion == version && _materialsFeedVisit == visit &&
            _serverRevision == revision && _materialsRevision == initialRevision &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(basis, _materialsFeedBasis) &&
            ReferenceEquals(displayed, _scopedMaterialsCursor) && ReferenceEquals(owner, _scopedCursor) &&
            ReferenceEquals(previous, _materialsData) && ReferenceEquals(observed, _materialsFeedObserved);
        try
        {
            var result = await SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = canProbe
                    ? SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct,
                        probeCursor: probeCursor, probeKinds: probeKinds, retainedDisplayed: SqlFeedSnapshot.OldestDisplayed(owner,displayed))
                    : CaptureMaterialsRecoveryCheckpoint(conn, tx, ct, owner, basis, observed);
                var snapshot = !checkpoint.Unchanged && checkpoint.Cursor.IsCompletedContinuationOf(owner) &&
                    checkpoint.Cursor.IsCompletedContinuationOf(probeCursor)
                    ? ReadScopedMaterialsSnapshot(conn, tx, nonce, contract, kind, checkpoint, ct, stageGroupHint,ordinaryHint:ordinaryHint,companyFirstHint:companyFirstHint,derivedParent:derivedParent) : null;
                return (Checkpoint: checkpoint, Snapshot: snapshot);
            }, token);
            if (!Current()) return;
            if (!result.Checkpoint.Cursor.IsCompletedContinuationOf(owner) ||
                !result.Checkpoint.Cursor.IsCompletedContinuationOf(probeCursor))
            {
                _materialsRevision = "";
                _scopedMaterialsCells = null;
                _materialsPlanLeaf = null;
                _scopedMaterialsSupplier = null;
                _scopedMaterialsInvoiceFact = null;
                _scopedMaterialsArticles = null;
                _scopedMaterialsCursor = null;
                UpdateUndoButtons();
                SetStatus("Изменилось поколение S-01. Повторно откройте документ для обновления материалов.", true);
                return;
            }
            if (result.Snapshot is { } snapshot)
            {
                // Forking the frozen sort keys copies the full sort index. An unchanged journal
                // (the usual tab revisit) needs only its checkpoint, not a row projection.
                if (viewAtStart != (_materialsMode, _materialsSort, _materialsOrderVersion)) return;
                var options = CaptureMaterialsProjectionOptions();
                // Equal data may not represent the temporary order on screen.
                var orderPreviewDisplayed = _materialsPendingOrder is { IsDisplayed: true };
                var counts=CaptureMaterialsPreparationCounts();
                var prepared = await Task.Run(() =>
                {
                    var equal=published && !orderPreviewDisplayed && previous is not null &&
                        MaterialsProjection.TryReuseEqualReadback(previous, snapshot.Data, token) is not null;
                    if(equal && OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(previous!) is null &&
                        OrdinarySalePublication<CostMaterialsPosition>.OpeningAccessor(snapshot.Data) is null)return null;
                    // A distinct native proof publication must mount its actual source even
                    // at record equality. The existing exact equality check also proves the
                    // former canonical counts; rebind those without summing a second time.
                    var retained=equal?new MaterialsPreparationCounts(
                        counts.Grouped is {} groups && ReferenceEquals(groups.Source,previous!.Positions)
                            ?groups with {Source=snapshot.Data.Positions}:null,
                        counts.Total is {} total && ReferenceEquals(total.Source,previous!.Positions)
                            ?new MaterialsTileTotals.TotalCounts(total.Total,snapshot.Data.Positions,total.ExactDeltaSafe):null):null;
                    return PrepareMaterialsProjection(snapshot.Data,options,token,previousCounts:retained);
                },token);
                if (MaterialsView is null)
                {
                    if (!Current()) return;
                    EnsureMaterialsView();
                }
                if (!Current() || _materialsMode != options.Mode || _materialsSort != options.Sort || options.OrderVersion != _materialsOrderVersion) return;
                if (prepared is null)
                {
                    // SQL proved every display field equal. Keep the existing
                    // immutable data and live rows, but never reuse write originals.
                    PublishScopedMaterialsEvidence(snapshot);
                    _materialsRevision = revision;
                    ClearCostTabIdentityPreview(identityReadback);
                    SettleMaterialsSalePreviews(pricePreviewReadback);
                    UpdateUndoButtons();
                }
                else PublishScopedMaterialsSnapshot(snapshot, prepared, revision, pricePreviewReadback: pricePreviewReadback,
                    identityReadback: identityReadback);
                // The snapshot path either published once or was superseded
                // during binding. Do not write its checkpoint a second time.
                return;
            }
            if (!result.Checkpoint.Unchanged) return;
            _materialsFeedBasis = _scopedMaterialsCursor;
            _materialsFeedObserved = result.Checkpoint.Cursor;
            _materialsFeedKinds = result.Checkpoint.EnabledKinds;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!Current()) return;
            // Do not keep an editable baseline after a failed verification.
            // Keep both retained floors for the next settled full read.
            _materialsRevision = "";
            _scopedMaterialsCells = null;
            _materialsPlanLeaf = null;
            _scopedMaterialsSupplier = null;
            _scopedMaterialsInvoiceFact = null;
            _scopedMaterialsArticles = null;
            _scopedMaterialsCursor = null;
            SetStatus("Материалы: не удалось проверить изменения. Обновите документ — " + ex.Message, true);
            UpdateUndoButtons();
        }
        finally
        {
            EndScopedEstimatePoll(cancellation);
        }
    }
}
