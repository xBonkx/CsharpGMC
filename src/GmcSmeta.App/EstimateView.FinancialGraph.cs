using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record ScopedFinancialBasis(SqlWriteFeedCursor Cursor, SqlFinancialGraphOriginal Original)
    {
        internal SqlEstimateIdentityCommand.LinkedQuantitySeries? LinkedQuantities { get; init; }
        internal OrdinarySalePublication<EstimateRow>? EstimateSales { get; init; }
        internal SqlFinancialGraphCommand.LinkedLiteralPriceSeries? LinkedPriceSeries { get; init; }
        internal SqlFinancialGraphCommand.FinancialRootSeries? FinancialRoots { get; init; }
        internal IReadOnlyDictionary<(long,string),SqlScopedNumericCell>? GroupPrices { get; init; }
        internal DerivedMaterialsGraphWitness? DerivedMaterialsGraph { get; init; }
        internal bool LegalMainSummaryPriceProven { get; init; }
        internal bool LegalAddendumSummaryPlanProven { get; init; }
    }
    // A witness on the existing tab basis, not a second cache or a native seal.
    // Any later graph/cursor replacement retires it without touching either graph.
    private sealed record DerivedMaterialsGraphWitness(SqlFinancialGraphOriginal.UnchangedSummarySource Parent,
        SqlFinancialGraphOriginal Tab,SqlWriteFeedCursor TabCursor)
    {
        internal bool Matches(ScopedFinancialBasis? parent,SqlWriteFeedCursor? parentCursor,ScopedFinancialBasis tab,
            IReadOnlySet<string>? parentKinds,IReadOnlySet<string>? tabKinds) =>
            parent is not null && parentKinds is not null && tabKinds is not null &&
            Parent.EnabledKinds.SetEquals(parentKinds) && Parent.EnabledKinds.SetEquals(tabKinds) &&
            ReferenceEquals(Parent.Original,parent.Original) &&
            ReferenceEquals(Parent.Cursor,parentCursor) && ReferenceEquals(Parent.Cursor,parent.Cursor) &&
            ReferenceEquals(Tab,tab.Original) && ReferenceEquals(TabCursor,tab.Cursor) &&
            TabCursor.IsSameCompletedCheckpoint(parentCursor);
    }
    private ScopedFinancialBasis? _scopedEstimateFinancial;
    private LinkedStageClientMoney.ReadSource? _linkedStageOpening;

    // Immutable, already authoritative parent money only. No pending forecast,
    // archived/foreign owner, stale cursor or failed readback may leave the page.
    internal LinkedStageClientMoney.ReadSource? CaptureLinkedMoneySource(string connection,string nonce,SqlWriteFeedCursor floor,bool navigation)
    {
        if(connection!=_sqlConnectionString || nonce!=_scopedReadNonce ||
            _doc is not {Kind:"kp",IsStage:false,StageRest:false,IsKpArchived:false,Locked:false} ||
            _estimate is not {MoneyFromStages:false,Locked:false} || _serverConflict || _cellMoneyUnknown ||
            _scopedWritePending || _scopedCellBurst is not null || _scopedConfirmedReadback is not null ||
            _scopedUnresolved is not null || HasUnsettledCacheWrites || navigation && !CanTransferDocument ||
            _publishedEstimateRevision!=_serverRevision || _scopedCursor is not {} cursor ||
            !floor.IsSameCompletedCheckpoint(cursor) || !(_scopedFeedCursor??cursor).IsSameCompletedCheckpoint(cursor) ||
            _scopedFeedKinds is not {} kinds || !kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind) ||
            _scopedEstimateFinancial is not {} basis || !FinancialBasisCurrent(basis,cursor) ||
            basis.Original.ClientStageMoney?.Owns(basis.Original.Graph)!=true || !basis.Original.Graph.HasOtherContract)return null;
        return new(basis.Original,cursor,kinds.ToHashSet(StringComparer.Ordinal));
    }

    // Never install the historical single-price proof as a general financial snapshot.
    private ScopedFinancialBasis? _historicalKpSale;

    private ScopedFinancialBasis? HistoricalSaleFor(IReadOnlyList<long> ids,string? field) =>
        field=="price" && ids.Count==1 && _scopedEstimateFinancial is null &&
        _historicalKpSale is {} b && FinancialBasisCurrent(b,_scopedCursor) &&
        b.Original.FixtureNonce==_scopedReadNonce && b.Original.HistoricalSale?.CanEdit(b.Original,ids[0])==true ? b : null;

    private ScopedFinancialBasis? FinancialForEditor(IReadOnlyList<long> ids,string? field)=>
        _scopedEstimateFinancial ?? HistoricalSaleFor(ids,field);
    private ScopedFinancialBasis? _scopedSummaryFinancial;
    private ScopedFinancialBasis? _scopedMaterialsFinancial;

    // `shared`: the Materials Snapshot batch already read the positions and the graph with
    // them. A graph that exceeded its limits withholds the basis exactly as the former
    // separate read did; the table of that batch does not depend on it.
    private static ScopedFinancialBasis? ReadScopedFinancialBasis(SqlConnection connection, SqlTransaction transaction,
        string nonce, int contract, SqlWriteFeedCursor cursor, IReadOnlySet<string> kinds, CancellationToken token, bool allowNumberedMainPrice = false, bool estimateCells = false,
        SqlMaterialsSnapshotRead.Result? shared = null, SqlMaterialMarkupOriginal.SummarySelection? summaryPlans = null,
        LinkedStageClientMoney.ReadSource? linkedOpening=null,EstimateDocument? linkedDocument=null,LinkedStageClientMoney.ParentOrderRead? fullParentOrders=null,bool sealLinkedRead=false)
    {
        if (cursor.IsPartial || !kinds.Contains(SqlPurchasePriceKeyCommand.FixtureKind)) return null;
        token.ThrowIfCancellationRequested();
        try
        {
            var original = shared is { } read
                ? read.Graph is { } graph ? SqlFinancialGraphOriginal.Capture(connection, transaction, contract, nonce, graph: graph) : null
                : SqlFinancialGraphOriginal.Capture(connection, transaction, contract, nonce, allowNumberedMainPrice, estimateCells, summaryPlans: summaryPlans, token: token,sealLinkedRead:sealLinkedRead);
            token.ThrowIfCancellationRequested();
            if (original is null) return null;
            if (original.Identity.ProtocolEpoch != cursor.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение финансового снимка.");
            // Optional exact linked client display proof; an unsupported
            // graph must not revoke the existing writer.
            if(original.Graph.HasOtherContract || original.Identity.StageOf is not null)
            {
                // The destination still owns its fresh native graph and
                // legal identity. Borrow only exact sidecar data, once.
                var borrowed=linkedDocument is not null?linkedOpening?.TryBorrowStage(original,linkedDocument,cursor,kinds,token):null;
                if(borrowed is not null)StartupTrace.Mark("estimate_scoped_stage_client_money_handoff");
                var clientMoney=borrowed??LinkedStageClientMoney.TryRead(connection,transaction,original,token,fullParentOrders);
                // A fixed linked parent has no client-stage sidecar. Retain
                // the exact native original (not an equal clone of its seal).
                if(clientMoney is not null)original=original with {ClientStageMoney=clientMoney};
            }
            return new(cursor, original);
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    // Called by the existing estimate Snapshot worker after both the native
    // graph and display DTO are available at the same completed checkpoint.
    // An unsupported proof never withholds the established financial editor.
    private static ScopedFinancialBasis? WithLinkedLiteralPriceSeries(SqlConnection conn,SqlTransaction tx,ScopedFinancialBasis? basis,
        EstimateDocument document,CancellationToken token)
    {
        if(basis is null) return null;
        try
        {
            var proof=SqlFinancialGraphCommand.LinkedLiteralPriceSeries.CaptureNative(conn,tx,basis.Original,document,token);
            return ReferenceEquals(proof,basis.LinkedPriceSeries) ? basis : basis with {LinkedPriceSeries=proof};
        }
        catch(Exception ex) when(ex is SqlWriteDependencyException or System.IO.InvalidDataException or ArgumentException or OverflowException or KeyNotFoundException)
        { return basis with {LinkedPriceSeries=null}; }
    }

    private SqlFinancialGraphOriginal.UnchangedSummarySource? CaptureWarmSummarySource(EstimateDocument? document,SqlWriteFeedCursor? owner) =>
        document is not null && owner is not null && ScopedEstimateReady(document) &&
        !HasUnsettledCacheWrites && !HasActiveCostGridEdit() && _scopedFeedKinds is { } kinds &&
        _scopedEstimateFinancial is { } parent && FinancialBasisCurrent(parent,owner) &&
        (parent.Original.Identity.CompanyId is >0 || SqlFinancialGraphCommand.SupportsSummaryNumberedMainPlanClear(parent.Original) ||
            SqlFinancialGraphOriginal.SupportsWarmLegalPair(parent.Original) ||
            SqlFinancialGraphOriginal.SupportsWarmNativeSummary(parent.Original)) &&
        !document.Locked && parent.Original.FixtureNonce==_scopedReadNonce
            ? new(parent.Original,owner,kinds.ToHashSet()) : null;

    private bool FinancialBasisCurrent(ScopedFinancialBasis? basis, SqlWriteFeedCursor? cursor) =>
        basis is not null && cursor is { IsPartial: false } && ReferenceEquals(basis.Cursor, cursor) &&
        basis.Original.Identity.ContractId == _contractId && basis.Original.Identity.ProtocolEpoch == cursor.ProtocolEpoch;

    private bool CanEditFinancialCell(EditableEstimateRow row, string? field,SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? deferredOwner=null)
    {
        if (FinancialRootEditorReady(row,field,out _)) return true;
        if (_scopedCellBurst?.FinancialRootBasis is not null) return false;
        if(field=="price" && LinkedPriceSeriesEditorReady(row,out _,out _)) return true;
        if (field is not ("price" or "purchase_price" or "work_price" or "qty") || _estimate is not { } estimate ||
            field == "qty" && (row.IsGroup || row.Source.ParentPositionId is not null) ||
            !FinancialBasisCurrent(FinancialForEditor([row.Id],field), _scopedCursor) || !ScopedEstimateReadyForDeferred(estimate,deferredOwner) ||
            _scopedCellBurst is not null || _inlineStagesOn || _visibleEstimateMode != "estimate" &&
                !(deferredOwner is not null&&OwnsDeferredFinancialDrain(deferredOwner)&&_deferredFinancialDrain is {} drain&&DeferredLinkedNavigationCurrent(drain.Origin.Burst)) ||
            row.IsSystem || row.IsSub && field != "purchase_price" || row.IsAreaSummary && field == "qty" || row.OutOfKp ||
            !(row.IsGroup ? EstimateGrid.Items.Contains(row) : !row.IsVirtual && ContainsEstimateRow(row)) ||
            !EstimateEditorPolicy.CellAllowed(field, row.IsVirtual, row.IsSystem, row.IsSub,
                row.IsGroup, row.IsAreaSummary, estimate.Locked, estimate.SmrMode == "pos", estimate.BasisAllowed,
                _serverConflict, Volatile.Read(ref _pendingWrites))) return false;
        if(_scopedEstimateFinancial is null)
            return !row.IsVirtual && !row.IsGroup && !row.IsSub && !row.IsAreaSummary && HistoricalSaleFor([row.Id],field) is not null;
        if (_scopedEstimateFinancial.Original is { IsNumberedMain: true, EstimateCells: false } && (row.IsGroup || row.IsAreaSummary)) return false;
        var ids = row.IsGroup ? row.GroupMemberIds : new[] { (long)row.Id };
        return ids.Count is >= 1 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
            ids.All(id => SqlFinancialGraphCommand.SupportsCell(_scopedEstimateFinancial!.Original, id, field));
    }

    private bool NeedsFinancialGraph(IEnumerable<long> ids, string field) =>
        field is ("price" or "purchase_price" or "work_price") &&
        FinancialBasisCurrent(_scopedEstimateFinancial, _scopedCursor) &&
        ids.Any(id => _scopedCells?.Numbers.ContainsKey((id, field)) != true);


    // Linked quantity is a single direct editor route, not a bulk/paste capability.
    private bool NeedsFinancialEditorGraph(IReadOnlyList<long> ids, string field) =>
        HistoricalSaleFor(ids,field) is not null || NeedsFinancialGraph(ids,field) || field == "qty" && ids.Count == 1 &&
        FinancialBasisCurrent(_scopedEstimateFinancial, _scopedCursor) &&
        _scopedCells?.Numbers.ContainsKey((ids[0], field)) != true &&
        SqlFinancialGraphCommand.SupportsCell(_scopedEstimateFinancial!.Original, ids[0], field);

    // A company quantity retains its old identity formula pin, and now also
    // pins the exact financial Snapshot used by the typed root reservation.
    // Do not widen NeedsFinancialEditorGraph: it gates old bulk/paste/fallback.
    private ScopedFinancialBasis? EstimateFormulaFinancialBasis(IReadOnlyList<long> ids,string field) =>
        NeedsFinancialEditorGraph(ids,field) ? FinancialForEditor(ids,field) :
        field=="qty" && ids.Count==1 && NeedsIdentityQuantity(ids[0]) &&
        _scopedEstimateFinancial is {} basis && FinancialBasisCurrent(basis,_scopedCursor) &&
        basis.FinancialRoots?.CanReserve(basis.Original,ids[0],field)==true ? basis : null;

    private bool TryGetFinancialFormulaOriginal(ScopedFinancialBasis? basis, long id, string field, out ScopedFormulaOriginal original)
    {
        original = default;
        if (basis is null || !FinancialBasisCurrent(basis, _scopedCursor) ||
            !SqlFinancialGraphCommand.TryGetEditorEvidence(basis.Original, id, field, out var native, out var formula))
            return false;
        original = new(basis, native, formula);
        return true;
    }

    // Only a display forecast of the existing full-graph sale. Keep the
    // exact current raw operands; the m² quantity is stored by its owner,
    // not calculated from the editor or the component list on this path.
    private SqlWriteChange? LegacyAreaSalePreview(EditableEstimateRow row,string field,string input,
        ScopedFinancialBasis? basis,EstimateDocument? document,SqlWriteFeedCursor? cursor)
    {
        if(field!="price" || row.IsGroup || row.IsVirtual || row.IsSub || !row.IsAreaSummary ||
            !OrdinaryEstimateMoneyOwner || document is null || basis is null || !FinancialBasisCurrent(basis,cursor) ||
            basis.Original.Identity is not {Kind:"kp",CompanyId:>0,Locked:false,StageOf:null,AgreementId:null,BaseContractId:null} ||
            basis.Original.Graph.HasOtherContract || basis.Original.SummaryLink is not null ||
            !ReferenceEquals(_scopedIdentityCursor,cursor) || _scopedEstimateIdentity is not {EstimateCells:true} identity ||
            identity.Owner!=basis.Original.Identity || identity.Nonce!=basis.Original.FixtureNonce ||
            !identity.HasChildren(row.Id) || !identity.Rows.TryGetValue(row.Id,out var root) ||
            root is not {Parent:null,StageSource:null,SourceOwner:null,Outside:false} || root.System!=row.Source.SystemId ||
            !SqlFinancialGraphCommand.IsLegacyAreaSummary(root.Extra.Value as string) ||
            row.Source is not {ParentPositionId:null,OutOfKp:false,NativeReadValues:{ } raw} source ||
            !raw.MatchesSaleDisplay(source.Qty,source.Price) || !raw.MatchesSaleBefore("qty",root.Quantity) ||
            source.Amount!=Money.Amount(source.Qty,source.Price) ||
            !basis.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"qty"),out var quantity) || !quantity.Equals(root.Quantity) ||
            !basis.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"formulas"),out var map) || !map.Equals(root.Formulas) ||
            !basis.Original.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,row.Id,"price"),out var price) ||
            SqlServerDatabase.ValidateCellInput(field,input,out _,out _,out var value) is not null || value is not decimal number)
            return null;
        var change=new SqlWriteChange(new(SqlWriteEntity.Position,row.Id,field),price,SqlWriteValue.From((double)number));
        return SqlFinancialGraphCommand.MatchesEstimateGroupPosition(basis.Original,document,source,change)?change:null;
    }

    // Share only the optional native sale proof, never the tab editor or
    // group reservation. Capture inside the exact already-published owner
    // checkpoint; fallback is the old full writer, not a second authority.
    private static async Task<SqlFinancialGraphCommand?> TryPrepareRestCopyPriceAsync(ScopedFinancialBasis? basis,
        SqlWriteFeedCursor? cursor,string? nonce,string connection,long position,string input,Guid session,
        SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? reservation=null,string field="price",SqlMaterialMarkupOriginal? costPlan=null)
    {
        if(field is not ("price" or "purchase_price") || reservation is not null && reservation.Offer.Field!=field ||
            basis is null || cursor is null || nonce is null || !basis.Cursor.IsSameCompletedCheckpoint(cursor) ||
            !basis.Original.Graph.HasOtherContract || basis.Original.Identity is not {Kind:"kp",CompanyId:>0,StageOf:null,Locked:false} ||
            basis.Original.SummaryLink is not null || position<=0 || input.Length>32 ||
            string.IsNullOrWhiteSpace(input) || input.TrimStart().StartsWith('=') || NumberText.FormulaText(input) is not null ||
            basis.Original.Graph.LinkedTopology().Incoming(position).Count!=1) return null;
        try
        {
            return await SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor);
                if(checkpoint.HistoryLost||!checkpoint.Cursor.IsSameCompletedCheckpoint(cursor)||
                    !checkpoint.EnabledKinds.Contains(SqlFinancialGraphCommand.FixtureKind))return null;
                return costPlan is not null
                    ? reservation is null && field=="purchase_price" && costPlan.PositionId==position
                        ? SqlFinancialGraphCommand.TryPrepareAddressedRestCopyCostPurchase(conn,tx,basis.Original,costPlan,input,Guid.NewGuid(),session,ct) : null
                    : reservation is null
                    ? field=="purchase_price"
                        ? SqlFinancialGraphCommand.TryPrepareAddressedRestCopyPurchase(conn,tx,basis.Original,position,input,Guid.NewGuid(),session,ct)
                        : SqlFinancialGraphCommand.TryPrepareAddressedRestCopySale(conn,tx,basis.Original,position,input,Guid.NewGuid(),session,ct)
                    : reservation.TryPrepareAddressedRestCopy(conn,tx,basis.Original,Guid.NewGuid(),session,ct);
            },default);
        }
        catch(SqlException){return null;} // read-only optional transaction is already disposed
    }

    private async Task SubmitFinancialInputAsync(EditableEstimateRow row, string field, string input,
        IReadOnlyList<long> ids, Func<bool>? ownerBeforeAdmission, bool ordinaryGroup,
        SqlFinancialGraphCommand.DeferredFullGraphCell.Reservation? deferred=null,CellEditRecoveryLedger.Attempt? preparedRecovery=null,
        PendingCellDisplay.Edit? deferredPriceEdit=null)
    {
        var cells = _scopedCells;
        var key = row.GroupKey;
        var displayedMembers = row.GroupMemberIds;
        var basis = ordinaryGroup?_scopedEstimateFinancial:FinancialForEditor(ids,field);
        var document = _estimate;
        var cursor = _scopedCursor;
        var session = _scopedSession;
        var nonce = _scopedReadNonce;
        var connection = _sqlConnectionString;
        var source = row.Source;
        var recovery = preparedRecovery??_cellRecovery.Begin(ids, field, input, source.Name);
        var preparing = false;
        Action<PendingCellOutcome>? pricePreview = null;
        Action<PendingCellOutcome>? enteredGroupPreview = null;
        var pendingPriceEdit=deferredPriceEdit;
        SqlWriteChange? legacyAreaSale=null;
        var groupWork = row.IsGroup; // All existing groups use the same admitted group display; writer/receipt unchanged.
        var groupIdentity = ordinaryGroup && (field == "purchase_price" || field is ("price" or "work_price") && PreparedGroupMoneyReady) && OrdinaryEstimateMoneyOwner &&
            _temporaryGroupMode == EstimateGroups.Same && ids.Count is >= 2 and <= SqlPurchasePriceKeyCommand.MaxOwnedPositions &&
            (field == "work_price" ? document?.SmrMode == "pos" : ids.Count > SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers) &&
            input.Length<=32 && (!string.IsNullOrWhiteSpace(input) || field=="purchase_price" &&
                ids.Count is >SqlPurchasePriceKeyCommand.MaxInteractivePurchaseMembers and <=SqlPurchasePriceWriteCommand.MaxPositions) &&
            ReferenceEquals(cursor,_scopedIdentityCursor) ? _scopedEstimateIdentity : null;
        SqlPurchasePriceKeyCommand.PreparedEstimateGroup? groupProof = null;
        var groupDisplayedAmount = row.Source.Amount;
        decimal? groupAmount = null;
        EstimateGroups.PreparedRateFrame? groupRates = null;
        AcceptedMoneyImage? groupMoney = null;
        EstimateDocument? linkedMoney=null;
        var canProjectGroupMoney = PreparedGroupMoneyReady && OrdinaryEstimateMoneyOwner;
        var metadata = _doc;
        var visit = _scopedEstimateVisit;
        var stageVisit = _inlineStagesVersion;
        bool SourceCurrent() => ReferenceEquals(document, _estimate) &&
            ReferenceEquals(cursor, _scopedCursor) && session == _scopedSession && nonce == _scopedReadNonce &&
            connection == _sqlConnectionString && !_detached && document is not null &&
            ReferenceEquals(metadata, _doc) && (visit == _scopedEstimateVisit || deferred is not null&&OwnsDeferredFinancialDrain(deferred)&&
            _deferredFinancialDrain is {} drain&&DeferredWriterVisitCurrent(drain.Origin.Burst,visit)) && stageVisit == _inlineStagesVersion;
        bool OwnerCurrent() => SourceCurrent() &&
            ReferenceEquals(basis, ordinaryGroup?_scopedEstimateFinancial:FinancialForEditor(ids,field));
        bool Current() => OwnerCurrent() && (ordinaryGroup
            ? ReferenceEquals(cells, _scopedCells) && row.GroupKey == key && ReferenceEquals(row.GroupMemberIds,displayedMembers) &&
                CanEditScopedCell(row, field)
            : CanEditFinancialCell(row, field,deferred)) && (ownerBeforeAdmission?.Invoke() ?? true);
        // Dispatch has already counted our write; only the idle editor checks above may require zero pending.
        bool HandoffCurrent() => OwnerCurrent() && ScopedIdentityHandoffReady() &&
            IsLoaded && IsVisible && IsEnabled && (EstimateTablePanel.IsVisible && _visibleEstimateMode == "estimate" ||
                deferred is not null&&OwnsDeferredFinancialDrain(deferred)&&_deferredFinancialDrain is {} drain&&DeferredLinkedNavigationCurrent(drain.Origin.Burst)) &&
            !_inlineStagesOn && _publishedEstimateRevision == _serverRevision &&
            (ordinaryGroup ? ReferenceEquals(cells, _scopedCells) && row.GroupKey == key : FinancialBasisCurrent(basis, cursor)) &&
            _scopedFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) == true &&
            (row.IsGroup ? EstimateGrid.Items.Contains(row) && ReferenceEquals(row.GroupMemberIds,displayedMembers)
                : ContainsEstimateRow(row) && ids.Count == 1 && row.Id == ids[0]) &&
            (ownerBeforeAdmission?.Invoke() ?? true);
        try
        {
            if(deferred is not null)StartupTrace.Mark("deferred_existing_financial_writer_begin");
            if ((ordinaryGroup ? cells is null || nonce is null : basis is null) || !Current()||
                deferred is not null&&(ordinaryGroup||field!=deferred.Offer.Field||ids.Count!=1||ids[0]!=deferred.Offer.Row.Id||
                    deferred.Input!=input||preparedRecovery is null||preparedRecovery.Field!=field||preparedRecovery.Input!=input||
                    !preparedRecovery.PositionIds.SequenceEqual(ids)))
                throw new SqlWriteDependencyException("Изменился исходный редактор цены.");
            _scopedWritePending = true;
            preparing = true;
            if (!groupWork)
            {
                legacyAreaSale=deferred is null ? LegacyAreaSalePreview(row,field,input,basis,document,cursor) : null;
                if(legacyAreaSale is null)SetStatus(field == "qty" ? "Подготовка изменения количества…" : "Подготовка изменения цены…", false);
                else SyncTotalsEditAvailability();
                if (OwnerCurrent())
                {
                    if(deferred is not null&&pendingPriceEdit is {} retained&&row.OwnsPendingNumericEdit(field,retained))
                        pricePreview=outcome=>row.CompletePendingNumericEdit(field,retained,outcome);
                    else if(deferred is not null)
                        pricePreview=BeginScopedPricePreview(row,field,input,nativeChange:deferred.Change,capturePriceEdit:edit=>pendingPriceEdit=edit);
                    else if(legacyAreaSale is {} area)
                        pricePreview=BeginScopedPricePreview(row,field,input,nativeChange:area,capturePriceEdit:edit=>pendingPriceEdit=edit,legacyAreaSale:true);
                    else pricePreview = BeginScopedPricePreview(row, field, input);
                }
            }
            else
            {
                // Pin the original header; paint only its resolved numeric
                // draft, not members or dependent money, before preparation.
                if(OwnerCurrent() && ReferenceEquals(row.GroupMemberIds,displayedMembers) &&
                    (ReferenceEquals(ids,displayedMembers) || displayedMembers.SequenceEqual(ids)))
                    enteredGroupPreview=BeginEnteredGroupPricePreview(row,field,input);
                SyncTotalsEditAvailability();
            }
            var prepared = await Task.Run(async () =>
            {
                SqlWritePreparedCommand WithFinancialDisplay(SqlWritePreparedCommand command)
                {
                    if(groupWork && !displayedMembers.SequenceEqual(ids))return command;
                    var graph = groupWork && command.Adapter is SqlFinancialGraphCommand financial && basis is not null && document is not null
                        ? financial.PreparedEstimateGroupPreview(basis.Original,document,ids,field,input) : null;
                    if(groupWork)
                        groupRates = command.Adapter is SqlFinancialGraphCommand ? graph?.Rates :
                            EstimateGroups.PreparedRates(ids, field, command.Intent.Changes);
                    if(command.Adapter is SqlFinancialGraphCommand {HasLinkedClientMoney:true} linked)
                    {
                        if((!groupWork && ids.Count==1 || groupRates is not null) && document is not null &&
                            ReferenceEquals(command.Intent,linked.Intent) &&
                            linked.PreviewLinkedClientMoney(document,CancellationToken.None,ids) is {} client)
                        {
                            linkedMoney=client.Parent;
                            if(groupWork && field=="price")
                            {
                                var members=ids.ToHashSet();
                                groupAmount=client.Parent.PositionsInOrder.Where(r=>members.Contains(r.Id)).Sum(r=>r.Amount);
                            }
                        }
                        // One native model for the scalar and grouped display.
                        // A refused exact proof never becomes a second forecast.
                        return command;
                    }
                    if(!groupWork)return command;
                    if (groupRates is null || !canProjectGroupMoney || document is null || field is not ("price" or "work_price")) return command;
                    var edits = command.Adapter is SqlFinancialGraphCommand ? graph?.Edits :
                        (command.Adapter as SqlPurchasePriceKeyCommand)?.PreparedEstimatePreviewEdits(field,input) ??
                            groupRates.Rates.Select(rate => new EstimateEditPreview.Edit(checked((int)rate.Key), field,
                                (rate.Value ?? 0m).ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
                    IReadOnlyList<SqlWriteChange>? projectionChanges=command.Adapter is SqlFinancialGraphCommand ? graph?.ProjectionChanges : command.Intent.Changes;
                    if (edits is not null && projectionChanges is not null && EstimateEditPreview.TryCreate(document, edits) is { } image &&
                        AcceptedMoneyImage.Create(document, image, [projectionChanges], CancellationToken.None) is { } verified)
                        groupMoney = verified;
                    return command;
                }
                var inputs = ids.ToDictionary(id => id, _ => input);
                if (ordinaryGroup)
                {
                    var groupedCommand = PrepareScopedNumeric(field, inputs, cells!, nonce!, session, key, formulaCreationFromEstimateEditor: true);
                    if (!displayedMembers.SequenceEqual(ids)) throw new SqlWriteDependencyException("Изменился исходный состав группы.");
                    if (groupIdentity is not null && groupedCommand.Adapter is SqlPurchasePriceKeyCommand group && document is not null)
                        groupProof = group.IsOwnedFinancialSelection
                            ? SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromBulk(group,groupIdentity,key,document,groupDisplayedAmount,cells!.Numbers)
                            : field == "purchase_price" ? SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromPurchase(group,groupIdentity,key,document,groupDisplayedAmount,cells!.Numbers) ??
                              SqlPurchasePriceKeyCommand.PreparedEstimateGroup.From(group,groupIdentity,key) :
                              SqlPurchasePriceKeyCommand.PreparedEstimateGroup.FromMoney(group,groupIdentity,key,document,groupDisplayedAmount,cells!.Numbers);
                    if (groupProof is not null && !ReferenceEquals(groupProof.Command,groupedCommand.Adapter))
                        return SqlWriteExecutor.Prepare(groupProof.Command.Intent,groupProof.Command);
                    if (field == "price" && groupProof is null && document is not null)
                        groupAmount = EstimateGroups.PreviewPreparedPriceAmount(document, ids, groupDisplayedAmount, groupedCommand.Intent.Changes);
                    return groupProof is null ? WithFinancialDisplay(groupedCommand) : groupedCommand;
                }
                SqlFinancialGraphCommand? addressedRest=null;
                if(field=="price" && ids.Count==1 && !groupWork && (deferred is null || !deferred.Offer.FixedRootOnly))
                {
                    addressedRest=await TryPrepareRestCopyPriceAsync(basis,cursor,nonce,connection,ids[0],input,session,deferred);
                    if(addressedRest is not null)StartupTrace.Mark(deferred is null?"estimate_addressed_rest_copy_sale":"deferred_addressed_rest_copy_sale");
                }
                else if(field=="purchase_price" && ids.Count==1 && !groupWork && (deferred is null || !deferred.Offer.FixedRootOnly))
                {
                    addressedRest=await TryPrepareRestCopyPriceAsync(basis,cursor,nonce,connection,ids[0],input,session,reservation:deferred,field:field);
                    if(addressedRest is not null)StartupTrace.Mark("estimate_addressed_rest_copy_purchase");
                }
                var command = addressedRest ?? (basis!.Original.HistoricalSale is {} historical
                    ? historical.Prepare(basis.Original,ids.Single(),input,Guid.NewGuid(),session)
                    : field == "qty"
                    ? SqlFinancialGraphCommand.CreateEstimateRootQuantity(basis!.Original, ids.Single(), input, Guid.NewGuid(), session)
                    : SqlFinancialGraphCommand.CreateCells(basis!.Original, field, inputs, Guid.NewGuid(), session));
                if(deferred is not null)
                {
                    if(!deferred.MatchesPrepared(basis!.Original,command))
                    {
                        StartupTrace.Mark("deferred_existing_financial_prepare_refused");
                        throw new SqlWriteDependencyException("Отложенная цена изменила ожидаемый состав финансовой операции.");
                    }
                    StartupTrace.Mark("deferred_existing_financial_prepare_verified");
                }
                return WithFinancialDisplay(SqlWriteExecutor.Prepare(command.Intent, command));
            });
            _scopedWritePending = false;
            preparing = false;
            if (!Current()) throw new SqlWriteDependencyException("Данные или редактор изменились во время подготовки. Ввод сохранён для восстановления.");
            if (groupProof is not null)
            {
                if (!ReferenceEquals(groupIdentity,_scopedEstimateIdentity) || !ReferenceEquals(cursor,_scopedIdentityCursor) ||
                    ids is not long[] members || !AcceptPreparedGroupPrice(row,members,field,input,nonce!,prepared,groupProof,recovery,displayedMembers))
                    throw new SqlWriteDependencyException("Изменился исходный состав группы. Ввод не отправлен.");
                return;
            }
            if (groupWork)
                await SubmitScopedGroupedPriceAsync(prepared, row, ids, field, input, HandoffCurrent, groupAmount, groupRates, groupMoney,linkedMoney,preparedRecovery);
            else
            {
                var target=new SqlWriteTarget(SqlWriteEntity.Position,row.Id,field);
                var native=prepared.Intent.Changes.SingleOrDefault(change=>change.Target==target);
                Action<PendingCellOutcome>? moneyPreview=null;
                bool MoneySourceCurrent()=>SourceCurrent() && IsLoaded && IsVisible && IsEnabled &&
                    EstimateTablePanel.IsVisible && _visibleEstimateMode=="estimate" && !_inlineStagesOn;
                await SubmitScopedCellAsync(prepared, ids, row.Source.Name, field, input, HandoffCurrent,
                    outcome=>
                    {
                        NotifyPendingCellOutcome(pricePreview,outcome);
                        NotifyPendingCellOutcome(moneyPreview,outcome);
                    },displayAccepted:()=>
                    {
                        if(native is null || !OwnerCurrent() || !ReferenceEquals(row.Source,source))return;
                        // The normal full factory already proved this exact
                        // deferred literal, so keep its existing Edit token.
                        // A different/stale preview still uses normal handling.
                        if((deferred is not null&&native==deferred.Change || legacyAreaSale is not null&&native==legacyAreaSale)&&
                            pendingPriceEdit is {} token&&pricePreview is not null&&row.OwnsPendingNumericEdit(field,token))return;
                        NotifyPendingCellOutcome(pricePreview,PendingCellOutcome.Rejected);
                        pricePreview=null;
                        if(OwnerCurrent() && ReferenceEquals(row.Source,source) && source.MatchesNativeNumber(field,native.Expected))
                        {
                            pricePreview=BeginScopedPricePreview(row,field,input,nativeChange:native,legacyAreaSale:legacyAreaSale is not null);
                            if(pricePreview is not null && linkedMoney is {} linked && document is {MoneyFromStages:false})
                                moneyPreview=BeginAdmittedFinancialFooterPreview(document,linked,MoneySourceCurrent);
                        }
                    },preparedRecovery:preparedRecovery,deferredOwner:deferred);
            }
        }
        catch (Exception ex)
        {
            NotifyPendingCellOutcome(pricePreview, PendingCellOutcome.Rejected);
            if(deferred is not null&&pendingPriceEdit is {} token)row.CompletePendingNumericEdit(field,token,PendingCellOutcome.Rejected);
            _cellRecovery.RecordFailure(recovery, false, ex.Message);
            if(deferred is not null)StartupTrace.Mark("deferred_existing_financial_writer_refused");
            StartupTrace.Sample("rejected_numeric_financial_catch", preparing ? 1 : 0);
            if (preparing) RestoreRejectedPreparedNumericText(row, source, field, input, OwnerCurrent);
            SetStatus(ex.Message, true);
            ScheduleCellRecoveryReport();
        }
        finally
        {
            NotifyPendingCellOutcome(enteredGroupPreview,PendingCellOutcome.Rejected);
            if (preparing) _scopedWritePending = false;
        }
    }


    private async Task SubmitFinancialSummaryMarkupInputAsync(ScopedSummaryInlineEdit edit, string input)
    {
        var basis = _scopedSummaryFinancial;
        var session = _scopedSession;
        var ids = edit.MemberIds.ToArray();
        SummaryRateInput? native=null;
        var recovery = _cellRecovery.Begin(ids, "markup", input, edit.Row.Name);
        var handedOff=false;
        bool Current() => session == _scopedSession && ScopedSummaryInlineAdmissionCurrent(edit) &&
            (native is not null || ReferenceEquals(basis,_scopedSummaryFinancial) && FinancialBasisCurrent(basis,_scopedSummaryCursor));
        try
        {
            if(OrdinarySummaryMarkupRow(edit.Row,edit.Mode) && OrdinarySummaryMarkupPairsReady(ids,edit.NumericOriginals))native=SummaryRatePlan(edit);
            if (native is null && basis is null || !Current()) throw new SqlWriteDependencyException("Изменился исходный редактор наценки.");
            var percent = SummaryMarkupInput.Parse(input) ?? throw new ArgumentException("Недопустимая наценка.");
            await PrepareAndSubmitSummaryMarkupAsync(edit,input,percent,edit.Row.Name,Current,()=>
            {
                if(native is not null)return PrepareScopedSummaryRateCommand(native,input,session);
                var command = SqlFinancialGraphCommand.CreateSummaryMarkup(basis!.Original, ids, percent, Guid.NewGuid(), session);
                return SqlWriteExecutor.Prepare(command.Intent, command);
            },()=>handedOff=true,native);
        }
        catch (Exception ex)
        {
            if(!handedOff)
            {
                _cellRecovery.RecordFailure(recovery, false, ex.Message);
                AttachSaveCloseGuard();
                ScheduleCellRecoveryReport();
            }
            if(Current())SetStatus(ex.Message, true);
        }
    }

}
