using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // One immutable postimage per admitted operation, shared by every row painted for that command.
    // These records never enter the feed cursor, the editable rows, export or the SQL writer.
    internal sealed record MaterialMoneyBatch(IReadOnlyDictionary<long, CostMaterialsPosition> Before,
        IReadOnlyDictionary<long, CostMaterialsPosition> After)
    {
        internal (MaterialMoneyBatch Sales,ContractTotals Totals,Func<bool> Current)? DiscountPrefix { get; set; }
        internal MaterialDisplayCell? Scalar { get; set; }
        internal (int Child, int Parent)? DirectComponent { get; set; }
        internal SqlWritePreparedCommand? NativeWriter { get; set; }
        internal SqlEstimateIdentityCommand.MaterialAreaPreview? AreaQuantity { get; set; }
        internal IReadOnlyList<SqlWriteChange>? Inputs { get; init; }
        internal SqlScopedNumericCell? OtherFieldOriginal { get; set; }
        internal SqlFinancialGraphCommand.FinancialRootSeries.Reservation? RootReservation { get; init; }
        internal CostMaterialsPosition? RootCombined { get; init; }
        internal MaterialsRow? RootDisplay { get; init; }
        // A standalone own inverse owns its display until native publication,
        // even when its real receipt arrives before the aggregate worker.
        internal Func<bool>? HistoryOwner { get; set; }
        // The same native row may compose a sale with a plan, or with an
        // already accepted literal quantity. In both cases join unit operands
        // on the immutable original; the normal renderer computes sums once.
        internal static CostMaterialsPosition? Join(long id, MaterialMoneyBatch a, MaterialMoneyBatch b)
        {
            if (b.Scalar == MaterialDisplayCell.Sale) (a,b) = (b,a);
            if (a.Scalar != MaterialDisplayCell.Sale || b.Scalar is not (MaterialDisplayCell.Cost or MaterialDisplayCell.Quantity) ||
                a.After.Count != 1 || b.After.Count != 1 ||
                !a.Before.TryGetValue(id, out var source) || source is not { ParentId: null, Fact: null, NativeProcurementId: null, Work: false, IsAreaSummary: false } ||
                !ReferenceEquals(source, b.Before.GetValueOrDefault(id)) ||
                !a.After.TryGetValue(id, out var sale) || !b.After.TryGetValue(id, out var other) ||
                sale != (source with { Price = sale.Price })) return null;
            if (b.Scalar==MaterialDisplayCell.Cost)
                return other == (source with { Plan=other.Plan }) ? sale with { Plan=other.Plan } : null;
            return a.NativeWriter is {} sell && b.NativeWriter is {} qty &&
                ReferenceEquals(a.Inputs,sell.Intent.Changes) && ReferenceEquals(b.Inputs,qty.Intent.Changes) &&
                sell.Adapter is SqlPurchasePriceKeyCommand price && qty.Adapter is SqlPurchasePriceKeyCommand quantity &&
                (a.OtherFieldOriginal is {} saleOriginal && b.OtherFieldOriginal is null &&
                    price.FollowsLiteralEstimateField(quantity,saleOriginal) && SqlServerCostSummary.MatchesRootSaleSnapshot(sell,source,sale) ||
                 b.OtherFieldOriginal is {} qtyOriginal && a.OtherFieldOriginal is null &&
                    quantity.FollowsLiteralEstimateField(price,qtyOriginal) && MatchesLiteralRootNumber(sell,source,sale,"price")) &&
                MatchesLiteralRootNumber(qty,source,other,"qty") ? sale with { Qty=other.Qty } : null;
        }

        // A terminal literal quantity or КП sale advertises its exact scalar,
        // never a recalculated value. Match both native operands on the same
        // source before combining; the existing renderer supplies the amounts.
        internal static bool MatchesLiteralRootNumber(SqlWritePreparedCommand writer,CostMaterialsPosition source,
            CostMaterialsPosition painted,string field)
        {
            if (source is not { ParentId:null, Fact:null, NativeProcurementId:null, Work:false, IsAreaSummary:false } ||
                writer.Adapter is not SqlPurchasePriceKeyCommand number || !ReferenceEquals(writer.Intent,number.Intent) ||
                number.ProjectLiteralEstimateNumber() is not {} native || native.PositionId!=source.Id ||
                SqlPositionNumericPolicy.Column(native.Field)!=field ||
                writer.Intent.Changes is not [_,{Target.Id:var id,Target.Field:var targetField,Expected.Value:double before,Desired.Value:double after}] ||
                id!=source.Id || targetField!=field) return false;
            if (source.NativeReadValues is {} raw && !raw.MatchesSaleBefore(field,SqlWriteValue.From(before))) return false;
            var old=GmcSmeta.Core.Money.FromDouble(before);
            var next=GmcSmeta.Core.Money.FromDouble(after);
            return field=="qty" ? source.Qty==old && painted==(source with {Qty=next}) :
                field=="price" && source.Price==old && painted==(source with {Price=next});
        }
    }
    private SqlWritePreparedCommand? CurrentMoneyWriter(SqlWritePreparedCommand? single, SqlWriteFeedCursor? cursor) =>
        cursor is not null && single is not null && single.Intent.ClientSessionId == _scopedSession &&
        single.Intent.ProtocolEpoch == cursor.ProtocolEpoch ? single : null;

    // Bind the exact numeric operations to the existing FIFO. Label and note
    // slots do not own a contractual operand; pending and confirmed numeric
    // slots retain their actual writer and native display basis until readback.
    private SqlWritePreparedCommand[]? PendingRootMoneySeries(string mode,IReadOnlyList<IReadOnlyList<SqlWriteChange>> operations,
        out Func<bool> current,out bool exactMixed)
    {
        current=static()=>true;exactMixed=false;
        if(_scopedCellBurst is not {} burst || operations.Count==0)return null;
        var accepted=burst.Accepted.ToArray();
        var writers=accepted.Where(a=>operations.Any(op=>ReferenceEquals(op,a.Command.Intent.Changes))).Select(a=>a.Command).ToArray();
        if(writers.Length!=operations.Count || writers.Any(w=>w.Adapter is not SqlPurchasePriceKeyCommand) ||
            operations.Any(op=>writers.Count(w=>ReferenceEquals(op,w.Intent.Changes))!=1))return null;
        bool SameTickets()=>ScopedCellBurstCurrent(burst,mode) && burst.Accepted.Count==accepted.Length &&
            accepted.Select((a,i)=>ReferenceEquals(a,burst.Accepted[i])).All(own=>own);
        bool OwnMixed()=>SameTickets() && (IndependentRootPrefix(burst,mode) is not null ||
            accepted.LastOrDefault() is {} suffix &&
            KnownFirstSupplierPriceLane(burst,suffix.Id,suffix.Field,mode,suffix.Command,accepted:true)) &&
            accepted.Count(a=>a.Command.Adapter is SqlPurchasePriceKeyCommand)==writers.Length;
        bool StillPending()=>SameTickets() && accepted.Length==writers.Length &&
            accepted.All(a=>!a.Completion.IsCompleted && a.Command.Intent.ClientSessionId==_scopedSession);
        exactMixed=OwnMixed();
        bool formulas=writers.Length>=2 && writers.Any(w=>w.Intent.Changes.Any(c=>c.Target.Field is ("formula_price" or "formula_qty" or "formula_purchase_price") &&
            !c.Expected.Equals(c.Desired)));
        if(!exactMixed && (!formulas || !StillPending()))return null;
        current=exactMixed?OwnMixed:StillPending;
        return formulas?writers:null;
    }

    public sealed partial class MaterialsRow
    {
        internal MaterialMoneyBatch? PreparedMoneyBatch { get; set; }
        internal MaterialsRow? AggregateMoney { get; private set; }
        internal void ShowAggregateMoney(MaterialsRow? next)
        {
            AggregateMoney = next;
            foreach (var property in new[] { nameof(PendingAmountText), nameof(PendingPurchaseAmount), nameof(PendingMarginText), nameof(PendingMarginNegative) })
                PropertyChanged?.Invoke(this, new(property));
        }
    }

    private readonly GridSearchRequestSlot _materialsAggregateWork = new();
    private bool _materialsAggregateQueued, _materialsAggregatePainted;
    private HashSet<MaterialsRow> _materialsAggregateHeaders = [];
    internal sealed record MaterialAggregate((decimal Rev, decimal Cost, decimal Cov, int Missing, int NoPrice) Tiles,
        Dictionary<MaterialsRow, MaterialsRow> Headers)
    {
        // Display-only native successor and counts from the exact same
        // grouped projection. Never substitute either for a writable original.
        internal CostMaterialsData? ProjectedData { get; init; }
        internal MaterialsTileTotals.GroupedCounts? KpCounts { get; init; }
        internal MaterialsKpRowIndex? OrderedIndex { get; init; }
    }

    private static MaterialMoneyBatch? FinancialRootMaterialBatch(IReadOnlyCollection<MaterialMoneyBatch> items)
    {
        if(items.Count is <1 or >3)return null;
        var last=items.MaxBy(b=>b.RootReservation?.Depth??0);
        if(last?.RootReservation is not {} latest || last.RootCombined is not {} combined ||
            FinancialRootDisplayChain(latest) is not {} chain ||
            !last.Before.TryGetValue(latest.Position,out var source) || combined.Id!=source.Id ||
            items.Any(b=>b.RootReservation is null || b.Before.Count!=1 || b.After.Count!=1 ||
                !ReferenceEquals(b.Before.GetValueOrDefault(source.Id),source)))return null;
        // A replaced field slot retains only the latest native reservation
        // for its field. Earlier reservations remain in the common FIFO and
        // the immutable per-root chain, not as duplicate display slots.
        var terminal=chain.GroupBy(r=>r.Field).Select(g=>g.Last()).ToArray();
        return terminal.Length==items.Count &&
            terminal.All(token=>items.Count(b=>ReferenceEquals(token,b.RootReservation))==1)?last:null;
    }

    internal static MaterialAggregate? ProjectMaterialsAggregate(CostMaterialsData data, string mode, IReadOnlyList<MaterialsRow> built,
        IReadOnlyList<MaterialMoneyBatch> drafts, MaterialsTileTotals.GroupedCounts? grouped, MaterialsTileTotals.TotalCounts? ordered,
        CancellationToken token,bool exactOnly=false, IReadOnlyList<MaterialsRow>? flatRows=null,
        MaterialsOrderedAggregateScope? orderedScope=null)
    {
        var before = new Dictionary<long, CostMaterialsPosition>(); var after = new Dictionary<long, CostMaterialsPosition>();
        var single = new Dictionary<long, MaterialMoneyBatch>();
        // Each physical financial root contributes one already canonical image:
        // the latest exact reserved prefix, never a sum of overlapping row drafts.
        foreach(var root in drafts.Where(d=>d.RootReservation is not null).GroupBy(d=>d.RootReservation!.Position))
        {
            token.ThrowIfCancellationRequested();
            var items=root.ToArray();
            if(FinancialRootMaterialBatch(items) is not {} last || last.RootCombined is not {} combined ||
                !last.Before.TryGetValue(root.Key,out var original) || !before.TryAdd(root.Key,original))return null;
            after.Add(root.Key,combined);
        }
        foreach (var draft in drafts.Where(d=>d.RootReservation is null))
            foreach (var (id, value) in draft.After)
            {
                token.ThrowIfCancellationRequested();
                if (!draft.Before.TryGetValue(id, out var original) || value.Id != id) return null;
                if (before.TryAdd(id, original))
                {
                    if (draft.Scalar is not null) single.Add(id, draft);
                    after.Add(id, value);
                }
                else if (single.Remove(id, out var first) && MaterialMoneyBatch.Join(id, first, draft) is {} joined)
                    after[id] = joined;
                else return null;
            }
        var matched = 0; var exact = true;
        // Use the canonical Materials selector so its immutable sparse index
        // and changed-slot witness survive successive display projections.
        var next = MaterialsProjection.PreviewRows(data, after.Keys.ToHashSet(), p =>
        {
            token.ThrowIfCancellationRequested();
            matched++; exact &= ReferenceEquals(p, before[p.Id]); return after[p.Id];
        });
        if (!exact || matched != after.Count) return null;
        var positions = next.Positions;
        var plan = MaterialsKpPatchPlan.TryCreate(data, next, after.Count, mode);
        if (plan is null) return null;
        var headers = new Dictionary<MaterialsRow, MaterialsRow>();
        if (mode == "kp")
        {
            // No system headers exist in this exact ordered publication. Its total
            // already includes hidden children; use the shared decimal proof.
            if (!exactOnly && grouped is null && ordered is not null && ReferenceEquals(built, flatRows) &&
                MaterialsTileTotals.TryApplyExactTotalDelta(ordered, plan) is {} flat)
                return new(flat.Total, headers);
            var counts = grouped is null ? null : MaterialsTileTotals.TryApplyExactDelta(grouped, plan);
            if(exactOnly && counts is null)return null;
            counts ??= MaterialsTileTotals.CountBySystem(positions, token);
            foreach (var header in built.Where(r => r.IsSystemHeader && plan.FinancialSystems.Contains(r.SystemId)))
                headers[header] = MaterialsKpHeader(header.SystemId, header.Num, header.Name, false, counts.BySystem.GetValueOrDefault(header.SystemId));
            return exactOnly ? new MaterialAggregate(counts.Total,headers) {ProjectedData=next,KpCounts=counts} : new(counts.Total,headers);
        }
        var all = ordered is null ? null : MaterialsTileTotals.TryApplyExactTotalDelta(ordered, plan);
        all ??= MaterialsTileTotals.CountSnapshot(positions, token);
        if (plan.Changed.Count != 0)
        {
            // Exact warm publication: only affected group originals were frozen.
            // No mutable UI lookup is read in the worker.
            if (orderedScope is not null && PrepareMaterialsOrderedPatch(plan, orderedScope, data, built, before, token) is { } sparseHeaders)
                return new(all.Total, sparseHeaders);
            // Cold/large/ambiguous projections retain the established full path.
            var byId = positions.ToDictionary(p => p.Id);
            var index = new MaterialsKpRowIndex(built);
            var patches = PrepareMaterialsOrderedPatch(plan, index, byId, [], int.MaxValue, token);
            if (patches is not null)
            {
                foreach (var p in patches.Where(p => p.Row.IsGroup)) headers[p.Row] = p.Next;
                return new(all.Total, headers) { OrderedIndex = index };
            }
        }
        return new(all.Total, headers);
    }

    private void QueueMaterialsAggregate()
    {
        if (_materialsAggregateQueued) return;
        _materialsAggregateQueued = true;
        _materialsAggregateWork.Cancel();
        HideMaterialsContractPreview();
        Dispatcher.InvokeAsync(() => { if (_materialsAggregateQueued) RefreshMaterialsAggregate(); }, System.Windows.Threading.DispatcherPriority.DataBind);
    }

    private void HideMaterialsContractPreview()
    {
        if (MaterialsView?.MatContractPreview is { Visibility: System.Windows.Visibility.Visible } label)
        {
            label.Visibility = System.Windows.Visibility.Collapsed;
            label.Text = ""; label.ToolTip = null;
        }
    }

    // A native publication/revisit wins even if the same editable row instances were reused.
    private void ResetMaterialsAggregate(bool restoreTiles = false)
    {
        _materialsAggregateWork.Cancel();
        HideMaterialsContractPreview();
        var wasPainted = _materialsAggregatePainted;
        _materialsAggregatePainted = false;
        if (restoreTiles && wasPainted && !_detached && _materialsData is {} data)
        {
            if (ReferenceEquals(data, _materialsKpPublished) && _materialsKpCounts is {} grouped) MaterialsFillTiles(grouped.Total);
            else if (ReferenceEquals(data, _materialsOrderedPublished?.Data) && _materialsOrderedPublished is {} ordered) MaterialsFillTiles(ordered.Counts.Total);
        }
        foreach (var header in _materialsAggregateHeaders.ToArray())
            if (_materialsAggregateHeaders.Remove(header)) header.ShowAggregateMoney(null);
    }

    // The warm target's first actual root already owns an exact immutable
    // projection. Add only a distinct suffix whose old row still belongs to
    // that same snapshot; retain the earlier header labels for other systems.
    internal static MaterialAggregate? ExtendExactMaterialsAggregate(MaterialAggregate prefix,MaterialsRow header,
        MaterialMoneyBatch suffix,CancellationToken token)
    {
        if(!header.IsSystemHeader || suffix.Before.Count!=1 || suffix.After.Count!=1 ||
            suffix.Before.Values.Single() is not {} original || original.SystemId!=header.SystemId ||
            suffix.After.GetValueOrDefault(original.Id) is not {} changed || changed.SystemId!=original.SystemId ||
            prefix.ProjectedData is not {} data || prefix.KpCounts is not {ExactDeltaSafe:true} counts ||
            !ReferenceEquals(counts.Source,data.Positions) || prefix.Tiles!=counts.Total ||
            ProjectMaterialsAggregate(data,"kp",[header],[suffix],counts,null,token,exactOnly:true) is not {} next)return null;
        var headers=new Dictionary<MaterialsRow,MaterialsRow>(prefix.Headers,ReferenceEqualityComparer.Instance);
        foreach(var (row,label) in next.Headers)headers[row]=label;
        return next with {Headers=headers};
    }

    private void PublishMaterialsAggregate(MaterialAggregate? projected,
        (decimal Rev,decimal Cost,decimal Cov,int Missing,int NoPrice) baseline,Func<bool> current)
    {
        if(!current()) return;
        var fresh=projected?.Headers;
        _materialsAggregatePainted=projected is not null;
        foreach(var header in _materialsAggregateHeaders.ToArray())
        {
            if(!current()) return;
            if(fresh?.ContainsKey(header)!=true && _materialsAggregateHeaders.Remove(header)) header.ShowAggregateMoney(null);
        }
        if(fresh is not null) foreach(var (header,amount) in fresh)
        {
            if(!current()) return;
            _materialsAggregateHeaders.Add(header); header.ShowAggregateMoney(amount);
        }
        if (fresh is { Count: > 0 } && current() && MaterialsGrid is { } grid)
            TableColumnMenu.QueueDocumentWidthRows(grid, fresh.Keys);
        if(current()) MaterialsFillTiles(projected?.Tiles ?? baseline,publicationCurrent:current);
    }

    private void RestoreOwnMaterialsAggregate(AcceptedCellTab tab)
    {
        bool Owner()=>ReferenceEquals(tab,NavigableCellTab) && tab.Mode=="materials" && _visibleEstimateMode=="materials" &&
            ReferenceEquals(tab.Grid,MaterialsGrid) && ReferenceEquals(tab.Rows,tab.Grid.ItemsSource) &&
            (tab.WarmPairReturn?.Owner() ?? tab.MaterialsOriginReturn?.Invoke())==true && tab.ImageCurrent?.Invoke()==true;
        if(tab.Image is not {} image || tab.MaterialsPrepared is not {} aggregate || !Owner()) return;
        PublishMaterialsAggregate(aggregate,aggregate.Tiles,Owner);
        if(Owner() && !(tab.Delta is { IsCompletedSuccessfully: true } ready && ready.Result?.HasMaterialFacts == true))
            PaintMaterialsContractPreview(image.Totals,image,publicationCurrent:Owner);
    }

    private async void RefreshMaterialsAggregate()
    {
        _materialsAggregateQueued = false;
        // The native plan has already been accepted independently. Do not
        // calculate (or borrow a previous contract sum) until the sole KP
        // worker lends A's canonical image; it will queue this same aggregate.
        if(_acceptedCellTab is {Mode:"materials",Burst.AdoptedPrefix:{WorkPlan:{Image:null}}} deferred &&
            ExactWarmPlanTail(deferred.Burst))return;
        using var request = _materialsAggregateWork.Begin();
        var data = _materialsData; var built = _materialsBuilt; var visit = _materialsFeedVisit; var mode = _materialsMode;
        var order = _materialsOrderVersion; var sort = _materialsSort;
        var tab=_acceptedCellTab;
        bool CarriedVisit()=>tab is not null && ReferenceEquals(tab,NavigableCellTab) &&
            (tab.WarmPairReturn?.Owner() ?? tab.MaterialsOriginReturn?.Invoke())==true;
        bool Current() => order == _materialsOrderVersion && sort == _materialsSort && request.IsCurrent && !_detached && _visibleEstimateMode == "materials" &&
            (visit == _materialsFeedVisit || CarriedVisit()) &&
            mode == _materialsMode && ReferenceEquals(built, _materialsBuilt) && ReferenceEquals(data, _materialsData);
        if (data is null || !Current()) return;
        var retained = _materialsSalePreviews.Where(p => p.Value.Visit == visit && ReferenceEquals(p.Value.Snapshot, data) && p.Value.Financial).ToArray();
        var pending=Array.ConvertAll(retained,static pair=>pair.Value);
        var grouped = ReferenceEquals(data, _materialsKpPublished) ? _materialsKpCounts : null;
        var ordered = ReferenceEquals(data, _materialsOrderedPublished?.Data) ? _materialsOrderedPublished?.Counts : null;
        if (grouped is null && ordered is null) return;
        var flatRows = _materialsOrderedPublished?.FlatRowsFor(data, _contractId, mode, sort, order, ordered);
        var baseline = grouped?.Total ?? ordered!.Total;
        var estimate = _estimate; var owner = _scopedCursor;
        var cursor = _scopedMaterialsCursor; var observed = _materialsFeedObserved;
        var financial = _scopedMaterialsFinancial;
        var rowRounding = estimate is not null && FinancialBasisCurrent(financial,cursor)
            ? financial!.Original.Graph.RowRounding(financial.Original.Identity.Form) : null;
        bool SameContractBasis() => estimate is not null && estimate.ContractId == _contractId &&
            data.MatchesRowRounding(estimate) &&
            (rowRounding is null || ReferenceEquals(financial,_scopedMaterialsFinancial) &&
                estimate.Form==financial!.Original.Identity.Form && estimate.RowRounding==rowRounding) &&
            !_doc.IsStage && !_doc.StageRest && !_inlineStagesOn &&
            !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            _scopedReadNonce is not null && _publishedEstimateRevision == _serverRevision &&
            _materialsRevision.Length != 0 && _materialsRevision == _serverRevision &&
            ReferenceEquals(estimate, _estimate) && ReferenceEquals(owner, _scopedCursor) &&
            ReferenceEquals(cursor, _scopedMaterialsCursor) && ReferenceEquals(cursor, _materialsFeedBasis) &&
            ReferenceEquals(observed, _materialsFeedObserved) && cursor is not null && observed is not null &&
            owner is not null && cursor.IsCompletedContinuationOf(owner) && cursor.Version == owner.Version &&
            observed.IsCompletedContinuationOf(cursor) && observed.Version == cursor.Version;
        void Paint(MaterialAggregate? projected) => PublishMaterialsAggregate(projected,baseline,Current);
        SaleCalculation? ready = null;
        try
        {
            if (_serverConflict || _scopedUnresolved is not null || pending.Length == 0 ||
                pending.Any(v => v.Batch is null || v.Uncertain || v.SupersededFinancial))
            {
                if (_materialsAggregatePainted) Paint(null);
                return;
            }
            var batches = pending.Select(v => v.Batch!).Distinct().ToArray();
            var prefix=batches is [var only] ? only.DiscountPrefix : null;
            if (batches.Any(b=>b.DiscountPrefix is not null) && (prefix is null || !prefix.Value.Current()))
            {
                if (_materialsAggregatePainted) Paint(null);
                return;
            }
            if (prefix is {} graph) batches=[graph.Sales,batches[0]];
            bool AllPending() => pending.All(v => v.SettledAfter == long.MaxValue);
            bool StandaloneMoney() => batches is [{HistoryOwner:{} history}] ? history() : AllPending();
            // The one actual FIFO may now have an exactly confirmed head and a
            // still-running tail. Do not treat either display values or queue position as an ACK.
            // The first Materials-only literal series already owns the exact
            // native source. Carry only its display across observed КП visits.
            if(tab is {Mode:"materials",StandaloneCurrent:null,Burst.Arrival:null,BeginOwnMove:null} &&
                tab.Burst.Accepted.Count==batches.Length && tab.Burst.Accepted.All(a=>a.Field is ("qty" or "price" or "purchase_price") &&
                    DirectInput(a.Command) && batches.Any(batch=>ReferenceEquals(batch.NativeWriter,a.Command) &&
                        ReferenceEquals(batch.Inputs,a.Command.Intent.Changes))))
            {
                var accepted=tab.Burst.Accepted.ToArray(); var filter=ExportFilter(); var items=tab.Grid.ItemsSource;
                bool Stable()=>ReferenceEquals(tab,NavigableCellTab) && SameContractBasis() &&
                    ReferenceEquals(tab.Grid,MaterialsGrid) && ReferenceEquals(items,tab.Grid.ItemsSource) && ReferenceEquals(tab.Rows,items) &&
                    ReferenceEquals(built,_materialsBuilt) && mode==_materialsMode && order==_materialsOrderVersion && sort==_materialsSort && filter==ExportFilter() &&
                    _materialsSalePreviews.Count==retained.Length && retained.All(p=>!p.Value.Uncertain && !p.Value.SupersededFinancial &&
                        ReferenceEquals(p.Value,_materialsSalePreviews.GetValueOrDefault(p.Key))) &&
                    (accepted.Length==tab.Burst.Accepted.Count && accepted.Select((a,i)=>ReferenceEquals(a,tab.Burst.Accepted[i]) &&
                        PendingOrConfirmedPrice(a) && (a.ConfirmedReceipt is null || OwnCellReceipt(tab.Burst,a))).All(own=>own) ||
                        accepted is [var first] && ReferenceEquals(ExactCrossNoteMoneyTail(tab.Burst),first.Command));
                tab.MaterialsOriginReturn=ArmAcceptedCostVisits(tab,"materials",Stable);
            }
            bool OwnWarm() => tab is {Mode:"materials",Burst.AdoptedPrefix:not null} && RunningWarmPaint(tab,"materials") is not null;
            var warm=OwnWarm();
            // The latest image was produced for this same admitted prefix. Apply
            // only subsequent native operations; never re-project already prepared A…K.
            var prepared=warm ? tab!.Burst.AdoptedPrefix!.Prepared : null;
            // The first shared quantity image already has its native row
            // projection. Reusing the old Materials data would compare the
            // same-root sale against the pre-edit quantity.
            var suffixMaterials=prepared is {Count:1} ? tab!.Burst.AdoptedPrefix!.NativeImage : data;
            var suffix=prepared is {} saved && saved.Count>0 && saved.Count<=tab!.Burst.Accepted.Count && saved.Owns()
                ? tab.Burst.Accepted.Skip(saved.Count).Select(e=>e.Command.Intent.Changes).ToArray() : null;
            // The first native image/suffix was frozen while the source was
            // visible. A verified return lease may publish the completed image
            // to КП, never start a new source edit or paint a hidden grid.
            bool Carried() => prepared is {} && ReferenceEquals(tab?.WarmPairReturn?.First,tab?.Burst.AdoptedPrefix?.CanonicalInitialImage) &&
                CarriedWarmPair(tab,tab?.Burst.AdoptedPrefix);
            var series = PendingRootMoneySeries("materials",batches.Select(b=>b.Inputs!).ToArray(),out var seriesCurrent,out var exactMixedMoney);
            var mixedRoot=_scopedCellBurst;
            var mixedSlots=mixedRoot?.Accepted.ToArray();
            // A same-key literal repeat has ONE folded display batch, not one
            // batch per actual ticket. Keep it only for the exact accepted
            // chain and live mounted token; never use the fold as a receipt.
            bool OwnRepeatFold()
            {
                if(mixedRoot is not {} held || !ReferenceEquals(held,_scopedCellBurst) ||
                    mixedSlots is not {Length:>=2} slots || !slots.SequenceEqual(held.Accepted,ReferenceEqualityComparer.Instance) ||
                    retained is not [var paint] || batches is not [var batch] ||
                    !ReferenceEquals(paint.Value,_materialsSalePreviews.GetValueOrDefault(paint.Key)) ||
                    !ReferenceEquals(batch,paint.Value.Batch) || !SameContractBasis() || !Current() ||
                    !ReferenceEquals(batch.NativeWriter,slots[^1].Command) || batch.Inputs is not [var key,var folded] ||
                    slots[0].Command.Intent.Changes is not [var firstKey,var first] ||
                    slots[^1].Command.Intent.Changes is not [_,var last] ||
                    key!=firstKey || folded.Target!=first.Target || folded.Target!=last.Target ||
                    !folded.Expected.Equals(first.Expected) || !folded.Desired.Equals(last.Desired))return false;
                bool confirmed=slots.All(a=>a.ConfirmedReceipt is not null);
                return (!confirmed || ExactDirectCostQuantityReceipts(held)) &&
                    ReferenceEquals(RepeatMaterialQuantity(held,paint.Key.Row,"qty",readingOwn:confirmed,fullPrefix:true),slots[^1]);
            }
            var foldedQuantity=batches is [var foldedBatch] && foldedBatch.NativeWriter is {} foldedWriter &&
                foldedWriter.Adapter is SqlPurchasePriceKeyCommand {Field:SqlPositionNumericField.Quantity} &&
                foldedBatch.Inputs is not null && !ReferenceEquals(foldedBatch.Inputs,foldedWriter.Intent.Changes);
            if(foldedQuantity && !OwnRepeatFold())
            {
                if(_materialsAggregatePainted)Paint(null);
                return;
            }
            var repeatFold=foldedQuantity?batches[0].Inputs:null;
            bool OwnRepeatMoney()=>repeatFold is not null && OwnRepeatFold();
            var supplierPriceTail=mixedSlots is [_,{Command.Adapter:SqlMaterialSupplierCreateCommand},_];
            // The supplier itself changes no amount. Every numeric command
            // still needs its complete immutable postimage; a missing head
            // must not produce a tail-only subtotal against the old snapshot.
            if(supplierPriceTail && !exactMixedMoney)
            {
                if(_materialsAggregatePainted)Paint(null);
                return;
            }
            // Preparing a financial writer consumes its predecessor's own receipt.
            // A numeric-only series therefore has exactly the same settled head
            // as a series containing a note; a note is not a monetary witness.
            var groupedDrafts=retained.Any(p=>p.Value.GroupDraft is not null);
            bool CurrentGroupDrafts()=>!groupedDrafts || !_serverConflict && _scopedUnresolved is null &&
                retained.All(p=>p.Value.GroupDraft is {} draft && !p.Value.Uncertain && draft.Owns() &&
                    ReferenceEquals(draft.Burst,_scopedCellBurst));
            bool OwnGroupedMoney()
            {
                if(mixedRoot is not {GroupLane:{Mode:"materials"} groups} held ||
                    !ReferenceEquals(held,_scopedCellBurst) || !groups.Owner() || !ScopedCellBurstCurrent(held,"materials") ||
                    mixedSlots is null || !mixedSlots.SequenceEqual(held.Accepted,ReferenceEqualityComparer.Instance) ||
                    !mixedSlots.All(a=>GroupWorkAccepted(held,a) && PendingOrConfirmedPrice(a)))return false;
                if(!groupedDrafts)return mixedSlots.Length==batches.Length && mixedSlots.All(a=>
                    (a.ConfirmedReceipt is null || OwnCellReceipt(held,a)) && batches.Count(b=>
                    ReferenceEquals(b.NativeWriter,a.Command) && ReferenceEquals(b.Inputs,a.Command.Intent.Changes))==1);
                // The latest visual slots may fold many genuine tickets into
                // one display-only native image per cohort. The actual FIFO,
                // not that fold, still owns every receipt and Undo operation.
                if(!CurrentGroupDrafts() || mixedSlots.Length!=groups.Reservations.Count ||
                    mixedSlots.Where((a,i)=>!ReferenceEquals(a.Command,groups.Reservations[i].Prepared)).Any())return false;
                var confirmed=mixedSlots.TakeWhile(a=>a.ConfirmedReceipt is not null).Count();
                if(mixedSlots.Skip(confirmed).Any(a=>a.ConfirmedReceipt is not null) ||
                    confirmed>0 && !ExactGroupWorkReceiptPrefix(held,confirmed))return false;
                var terminal=groups.Reservations.GroupBy(r=>(r.Row,r.Field)).Select(g=>g.Last()).ToArray();
                if(terminal.Length!=retained.Length || terminal.Any(r=>retained.Count(p=>
                    ReferenceEquals(p.Value.GroupDraft?.Reservation,r))!=1))return false;
                // A company physical root in this group FIFO is a real
                // graph reservation. It shares the same draft/cohort display,
                // not the separate scalar-only aggregate/receipt mechanism.
                if(groups.Reservations.Any(r=>r.FinancialReservation is not null) &&
                    (groups.CompanyBasis is not {} company || company.FinancialRoots is not {} roots ||
                     groups.Reservations.Where(r=>r.FinancialReservation is not null).Any(r=>
                        !ReferenceEquals(r.FinancialBasis,company) || r.FinancialReservation is not {} ticket ||
                        r.Prepared is not {Adapter:SqlFinancialGraphCommand graph} writer ||
                        !roots.OwnsCommand(graph,company.Original,ticket.Position,r.Field,ticket) ||
                        batches.Count(b=>ReferenceEquals(b.NativeWriter,writer) && ReferenceEquals(b.Inputs,writer.Intent.Changes) &&
                            b.Before.Count==1 && b.After.Count==1 && b.Before.ContainsKey(ticket.Position) &&
                            b.After.ContainsKey(ticket.Position))!=1)))return false;
                var cohorts=groups.Reservations.GroupBy(r=>(r.Key,Physical:r.Key is null?r.MemberIds[0]:0L)).ToArray();
                return cohorts.Length==batches.Length && cohorts.All(g=>batches.Count(b=>
                    ReferenceEquals(b.NativeWriter,g.Last().Prepared) && b.Inputs is not null)==1 &&
                    retained.Where(p=>g.Any(r=>ReferenceEquals(r,p.Value.GroupDraft?.Reservation))).All(p=>
                        ReferenceEquals(p.Value.Batch?.NativeWriter,g.Last().Prepared)));
            }
            bool CompanySupplierPairMoney()
            {
                // The actual first supplier changes no monetary operand. Only
                // the one actual distinct typed graph price owns this batch.
                if(mixedRoot is not {CompanyFirstMaterial:{} firstMaterial} held)return true;
                return CompanyFirstMaterialSourceCurrent(held,firstMaterial) && held.FinancialRootBasis is {} finance &&
                    finance.FinancialRoots is {} roots && held.FinancialReservations is [var number] &&
                    mixedSlots is [var first,{Command.Adapter:SqlFinancialGraphCommand graph} next] &&
                    mixedSlots.SequenceEqual(held.Accepted,ReferenceEqualityComparer.Instance) &&
                    ReferenceEquals(first.Command,firstMaterial.Prepared) && firstMaterial.CanFollow(number) &&
                    ReferenceEquals(held.LastFinancialReservation?.GetValueOrDefault(number.Position),number) &&
                    PendingOrConfirmedPrice(first) && PendingOrConfirmedPrice(next) &&
                    (!first.Completion.IsCompleted || OwnCompanyFirstMaterialReceipt(held,first,recorded:first.ConfirmedReceipt is not null)) &&
                    (!next.Completion.IsCompleted || OwnFinancialRootReceipt(held,next,recorded:next.ConfirmedReceipt is not null,out _)) &&
                    roots.OwnsCommand(graph,finance.Original,number.Position,number.Field,number) &&
                    batches is [var batch] && ReferenceEquals(batch.RootReservation,number) &&
                    ReferenceEquals(batch.NativeWriter,next.Command) && ReferenceEquals(batch.Inputs,next.Command.Intent.Changes);
            }
            bool OwnMixedMoney()=>exactMixedMoney && seriesCurrent() || OwnGroupedMoney() ||
                mixedRoot is {FinancialRootBasis:not null,FinancialReservations:{Count:>0} tickets} held && CompanySupplierPairMoney() &&
                ReferenceEquals(held,_scopedCellBurst) && held.CostTabOwner?.Invoke()==true && ScopedCellBurstCurrent(held,"materials") &&
                mixedSlots is not null && mixedSlots.Length==FinancialRootSlotCount(held) && mixedSlots.Length==held.Accepted.Count &&
                mixedSlots.SequenceEqual(held.Accepted,ReferenceEqualityComparer.Instance) &&
                mixedSlots.All(a=>PendingOrConfirmedPrice(a) && (!a.Completion.IsCompleted ||
                    OwnFinancialRootReceipt(held,a,recorded:a.ConfirmedReceipt is not null,out _))) &&
                mixedSlots.Count(a=>a.Command.Adapter is SqlFinancialGraphCommand)==tickets.Count &&
                batches.All(b=>b.RootReservation is {} r && b.NativeWriter is {} writer &&
                    tickets.Contains(r) && mixedSlots.Any(a=>ReferenceEquals(a.Command,writer))) &&
                retained.All(p=>!p.Value.Uncertain && !p.Value.SupersededFinancial && ReferenceEquals(p.Value,_materialsSalePreviews.GetValueOrDefault(p.Key)));
            bool Publishable() => (groupedDrafts ? OwnGroupedMoney() :
                warm ? OwnWarm() || Carried() : StandaloneMoney() || OwnMixedMoney() || OwnRepeatMoney() || tab?.MaterialsOriginReturn?.Invoke()==true) &&
                (suffix is null || prepared is {} basis && (basis.Owns() || Carried()));
            var componentFamily = batches.All(b => b.DirectComponent.HasValue);
            var componentPlan = batches.Length == 2 && batches.Any(b => b.DirectComponent.HasValue) &&
                batches.Any(b => b.Scalar == MaterialDisplayCell.Cost);
            var rootDocument=batches.Any(b=>b.RootReservation is {Field:"qty" or "price" or "purchase_price"});
            var groupRootDocument=groupedDrafts && mixedRoot?.GroupLane?.Reservations.Any(r=>r.FinancialReservation is not null)==true;
            // Genuine group+physical slots use the exact grouped FIFO below,
            // never a scalar-only root order or a synthetic net contract run.
            var exactRootOrder=groupRootDocument?OwnGroupedMoney():!rootDocument;
            var repeatedRoot=repeatFold is not null;
            IReadOnlyList<SqlWriteChange>[]? rootContract=repeatFold is not null?[repeatFold]:null;
            if(rootDocument && !groupRootDocument && _scopedCellBurst is {FinancialRootBasis:not null,FinancialReservations:{} tickets} root &&
                root.Accepted.Count(a=>a.Command.Adapter is SqlFinancialGraphCommand)==tickets.Count)
            {
                // Latest per-field paint slots are not the operation count.
                // Match them to the terminal reservation of each key and the
                // corresponding actual prepared command, in FIFO order.
                var numeric=root.Accepted.Where(a=>a.Command.Adapter is SqlFinancialGraphCommand).ToArray();
                var terminal=tickets.Select((ticket,i)=>(ticket,command:numeric[i].Command))
                    .GroupBy(pair=>(pair.ticket.Position,pair.ticket.Field)).Select(group=>group.Last()).ToArray();
                exactRootOrder=terminal.Length==batches.Length && terminal.All(pair=>batches.Count(b=>
                    ReferenceEquals(b.RootReservation,pair.ticket) && ReferenceEquals(b.NativeWriter,pair.command) &&
                    ReferenceEquals(b.Inputs,pair.command.Intent.Changes))==1);
                // A plan-only series leaves the contract's billable totals
                // unchanged. Its complete actual native tickets still own
                // the nullable purchase/margin preview above.
                repeatedRoot=tickets.Count!=batches.Length || tickets.Any(t=>!t.Before.Plan.Formulas.Equals(t.After.Plan.Formulas)) ||
                    tickets.All(t=>t.Field=="purchase_price");
                if(root.CompanyFirstMaterial is not null)
                {
                    exactRootOrder &= CompanySupplierPairMoney();
                    // The single actual B graph writer below already supports
                    // its own formula/key proof. A's generated supplier is not
                    // a numeric command or a synthetic folded price operation.
                    repeatedRoot=false;
                }
                else if(exactRootOrder && repeatedRoot)rootContract=FinancialRootLiteralContractInputs(root);
            }
            var projectContract = (groupedDrafts ? OwnGroupedMoney() : warm || StandaloneMoney() || OwnMixedMoney() || OwnRepeatMoney() || tab?.MaterialsOriginReturn?.Invoke()==true) && CompanySupplierPairMoney() && SameContractBasis() && batches.All(b => b.Inputs is not null) &&
                exactRootOrder && (!repeatedRoot || rootContract is not null);
            var contractWriter=groupedDrafts?null:CurrentMoneyWriter(batches is [var contractBatch]?contractBatch.NativeWriter:null,cursor);
            var detachedTextOwner=CaptureMixedTextNumberProjection("materials",contractWriter);
            var sale = !repeatedRoot && pending is [{ Batch: { Before.Count: 1, After.Count: 1, Scalar: MaterialDisplayCell.Sale, NativeWriter: {} writerForSale } } onePrice] &&
                SqlServerCostSummary.LiteralRootPrice(writerForSale) is { Target.Field: "price" } ? onePrice : null;
            if (sale is not null && projectContract)
                sale.EstimateSale = (ready = BeginSaleCalculation(estimate!, sale.Batch!.Before.Keys.Single(), sale.Batch.NativeWriter))?.Result;
            var groupInput = tab is { StandaloneCurrent:not null, Burst.Accepted:[var entry] } && batches is [var oneBatch] &&
                ReferenceEquals(oneBatch.Inputs,entry.Command.Intent.Changes) ? entry.Command.Intent.Changes : null;
            EstimateDocument? image = null;
            AcceptedMoneyImage? groupImage = null;
            void Capture(EstimateDocument result)
            {
                image = result; ready?.Capture(result);
                if (groupInput is not null) groupImage = AcceptedMoneyImage.Create(estimate!,result,[groupInput],request.Token);
            }
            var orderedOwner = _materialsOrderedPublished;
            var filterOwner = ExportFilter();
            var orderedScope = CaptureMaterialsOrderedAggregate(data, batches, request.Token);
            var (projected, contract) = await Task.Run(() =>
            {
                var aggregate = ProjectMaterialsAggregate(data, mode, built, batches, grouped, ordered, request.Token,
                    flatRows:flatRows, orderedScope:orderedScope);
                // Only complete batches with the original immutable rows contribute. Never infer
                // the contract total from the visible group, formatted cells or Materials tiles.
                ContractTotals? total = null;
                if (aggregate is not null && prefix is {} accepted) total=accepted.Totals;
                else if (aggregate is not null && projectContract)
                {
                    static SqlServerCostSummary.MaterialsComponentInput Component(MaterialMoneyBatch b)
                    {
                        var (id, parent) = b.DirectComponent!.Value;
                        return new(id, parent, b.Inputs!, b.NativeWriter);
                    }
                    if (batches is [{AreaQuantity:{} area, NativeWriter:{} areaWriter}] &&
                        ReferenceEquals(area.Basis,estimate) && ReferenceEquals(area.Materials,data) &&
                        ReferenceEquals(areaWriter,contractWriter) && ReferenceEquals(area.Command,areaWriter.Adapter) &&
                        ReferenceEquals(area.Command.Intent,areaWriter.Intent))
                    { Capture(area.Image); total=area.Image.Totals; }
                    else if (suffix is not null && prepared is {} basis)
                    {
                        if(suffix.Length==0 || tab is not null && ExactWarmPlanTail(tab.Burst))
                        { Capture(basis.Image); total=basis.Image.Totals; }
                        else total=SqlServerCostSummary.PreviewMaterialsContract(basis.Image,suffixMaterials,suffix,request.Token,share:Capture);
                    }
                    else if (componentFamily)
                        total = SqlServerCostSummary.PreviewMaterialsComponentFamily(estimate!,data,batches.Select(Component),request.Token,share: Capture);
                    else if (batches.Length == 2 && Array.Find(batches,b => b.DirectComponent.HasValue) is { } child &&
                        Array.Find(batches,b => b.Scalar is MaterialDisplayCell.Sale or MaterialDisplayCell.Cost) is { NativeWriter: { } writer } price &&
                        ReferenceEquals(price.Inputs,writer.Intent.Changes) && price.Before.Count == 1 && price.After.Count == 1 &&
                        price.Before.Values.Single() is { } original && price.After.TryGetValue(original.Id,out var next) &&
                        SqlServerCostSummary.MatchesRootPriceSnapshot(writer,original,next))
                        total = SqlServerCostSummary.PreviewMaterialsComponentFamily(estimate!,data,[Component(child)],request.Token,writer,Capture);
                    else if(rootContract is not null)
                    {
                        if(rootContract.SelectMany(op=>op).Where(c=>c.Target.Field is "qty" or "price").All(c=>c.Expected.Equals(c.Desired)))
                        { Capture(estimate!);total=estimate!.Totals; }
                        else total=SqlServerCostSummary.PreviewMaterialsContract(estimate!,data,rootContract,request.Token,share:Capture);
                    }
                    else if(groupedDrafts && mixedSlots is {Length:>0} groupSlots)
                    {
                        // The net batch is only display. Give the canonical
                        // parent calculator every actual ordered group writer.
                        var groupWriters=groupSlots.Select(a=>a.Command).ToArray();
                        total=SqlServerCostSummary.PreviewMaterialsContract(estimate!,data,
                            groupWriters.Select(w=>w.Intent.Changes),request.Token,fifo:groupWriters,share:Capture);
                    }
                    else total = SqlServerCostSummary.PreviewMaterialsContract(estimate!,data,batches.Select(b => b.Inputs!),request.Token,
                        rootWriter:contractWriter,fifo:series,share:Capture,detachedTextOwner:detachedTextOwner);
                }
                return (aggregate, total);
            }, request.Token);
            // Never install a detached index or publish a stale frozen group.
            // A filter change keeps the native snapshot but starts a fresh
            // aggregate for the new display owner.
            if (orderedScope is not null &&
                (!ReferenceEquals(orderedScope.Publication, _materialsOrderedPublished) ||
                 !ReferenceEquals(orderedScope.Index, _materialsOrderedIndex) ||
                 !ReferenceEquals(_materialsCachedPositions, data.Positions) ||
                 filterOwner != ExportFilter() || _materialsFilterDeferred || _materialsSearchDirty))
            {
                if (Current()) QueueMaterialsAggregate();
                return;
            }
            if (projected?.OrderedIndex is { } projectedIndex && Current() &&
                ReferenceEquals(orderedOwner, _materialsOrderedPublished) && projectedIndex.Matches(built) &&
                filterOwner == ExportFilter())
                _materialsOrderedIndex = projectedIndex;
            // A sibling may have been opened while this same calculation was in flight. Its
            // visual lease rechecks both owners; never republish a hidden Materials grid.
            ready?.Complete(request.IsCurrent && SameContractBasis() && AllPending());
            if (tab is { Mode: "materials" } && request.IsCurrent && Publishable() && SameContractBasis() &&
                (tab.Burst.Accepted.Count == batches.Length && tab.Burst.Accepted.All(a =>
                    batches.Any(b => ReferenceEquals(b.Inputs, a.Command.Intent.Changes))) ||
                 ExactCrossNoteMoneyTail(tab.Burst) is {} noteTail && batches is [var noteBatch] &&
                    ReferenceEquals(noteBatch.Inputs,noteTail.Intent.Changes) ||
                 ExactWarmPlanTail(tab.Burst) && tab.Burst.Accepted is [{Field:"work_price"},var ownPlan] &&
                    batches is [var planBatch] && ReferenceEquals(planBatch.NativeWriter,ownPlan.Command) &&
                    ReferenceEquals(planBatch.Inputs,ownPlan.Command.Intent.Changes)))
            {
                if (groupImage is not null) tab.Delta = Task.FromResult<AcceptedMoneyImage?>(groupImage);
                if (tab.StandaloneCurrent is null || groupImage is not null ||
                    tab.Delta is { IsCompletedSuccessfully: true } facts && facts.Result?.HasMaterialFacts == true)
                {
                    if (tab.Burst.Accepted.Count==1 || CarriedVisit()) tab.MaterialsPrepared=projected;
                    KeepAcceptedMoney(tab, image, () => SameContractBasis() && retained.All(p => !p.Value.Uncertain &&
                        _materialsSalePreviews.TryGetValue(p.Key,out var now) && ReferenceEquals(p.Value,now)));
                }
            }
            if (!Current() || !CurrentGroupDrafts() || warm && !Publishable() || repeatFold is not null && !OwnRepeatMoney() || supplierPriceTail && !seriesCurrent() ||
                prefix is {} held && (!held.Current() || !SameContractBasis() || !AllPending()) ||
                batches is [{HistoryOwner:{}}] && !StandaloneMoney()) return;
            Paint(projected);
            bool FooterCurrent()=>Current() && SameContractBasis() && Publishable() && CompanySupplierPairMoney() && seriesCurrent() &&
                (repeatFold is null || OwnRepeatMoney()) &&
                (prefix is not {} discount || discount.Current() && AllPending());
            if (contract is not null)
                PaintMaterialsContractPreview(contract,estimate!,componentFamily || componentPlan && contract==estimate!.Totals,
                    publicationCurrent:FooterCurrent);
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); if (Current() && _materialsAggregatePainted) Paint(null); }
        finally { ready?.Complete(false); }
    }

    private void PaintMaterialsContractPreview(ContractTotals contract,EstimateDocument estimate,bool unchanged=false,Func<bool>? publicationCurrent=null)
    {
        if (publicationCurrent?.Invoke()==false || MaterialsView is not {} view) return;
        var label=view.MatContractPreview;
        label.Text=unchanged
            ? $"К оплате без изменения: {MatMoney(contract.Total)} ₽ · предварительно"
            : $"По договору к оплате: {MatMoney(contract.Total)} ₽ · предварительно";
        if(publicationCurrent?.Invoke()==false) return;
        var vatLabel=estimate.VatTop ? "НДС сверху" : "в том числе НДС";
        label.ToolTip=$"{label.Text}\nДо сверки с SQL Server: СМР {MatMoney(contract.Smr)} ₽, {vatLabel} {MatMoney(contract.Vat)} ₽, " +
            $"скидка {MatMoney(contract.DiscountAmount)} ₽.";
        if(publicationCurrent?.Invoke()!=false) label.Visibility=System.Windows.Visibility.Visible;
    }

}
