using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // A view lease, not an SQL original. Only the parent's captured native proof can write.
    private sealed record CostPurchasePaint(Func<Action<PendingCellOutcome>?> Begin,
        Func<SqlWritePreparedCommand, Action<PendingCellOutcome>?>? Prepared = null,Action? Accepted=null);
    private sealed record CostPurchaseEdit(object Row, DataGridColumn Column, long Id, string Name, string OpenText,
        ScopedFinancialBasis Parent, SqlFinancialGraphCommand.AddressedPurchase Proof, Func<bool> Owner,
        Func<SqlWriteChange, CostPurchasePaint?> Project);
    private CostPurchaseEdit? _addressedMaterialsPurchase, _addressedSummaryPurchase;

    // One prepared KP source ticket is lent to the warm cost projection,
    // never to an independent writer. Its canonical estimate image is the
    // same incremental proof used by ordinary KP price/quantity previews.
    private sealed record CrossFinancialCostSource(ScopedCellBurst Burst,ScopedFinancialBasis Parent,ScopedFinancialBasis Tab,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation Ticket,SqlWritePreparedCommand Command,
        Guid Session,Task<EstimateDeletePreview.RootSaleProjection?> ParentProjection,string Mode);

    private CrossFinancialRootPaint? PrepareCrossFinancialRootPaint(ScopedCellBurst burst,ScopedFinancialBasis tab,string mode)
    {
        if(burst.FinancialRootBasis is not {} parent || parent.FinancialRoots is not {} series ||
            burst.FinancialReservations is not [var ticket] || ticket.Previous is not null ||
            ticket.Field is not ("qty" or "price") || ticket.Position is <=0 or >int.MaxValue ||
            burst.Accepted is not [var accepted] || accepted.Id!=ticket.Position || accepted.Field!=ticket.Field ||
            accepted.Command.Adapter is not SqlFinancialGraphCommand graph ||
            !series.OwnsCommand(graph,parent.Original,ticket.Position,ticket.Field,ticket) ||
            !SameFinancialRootNativeParent(tab,ticket.Position) ||
            tab.FinancialRoots?.Operands.TryGetValue(ticket.Position,out var peer)!=true ||
            !SqlFinancialGraphCommand.SameFinancialRootOperands(ticket.Before,peer))return null;
        // One task belongs to the source reservation, not the current tab.
        // Never start a second owner-wide parent fold on warm navigation.
        if(TryFinancialRootParentProjection(burst,ticket) is not {} parentProjection)return null;
        var source=new CrossFinancialCostSource(burst,parent,tab,ticket,accepted.Command,_scopedSession,parentProjection,mode);
        if(!CrossFinancialSourceCurrent(source))return null;
        return mode switch {"materials"=>PrepareMaterialsCrossFinancialRootPaint(source),"summary"=>PrepareSummaryCrossFinancialRootPaint(source),_=>null};
    }

    // The existing FinancialRootSeries owns every actual native reservation.
    // A warm cost lane may extend distinct roots, not alter the same root
    // or acquire an unproved formula/structural writer. Both projections use
    // the same native reservation prefix.
    private static bool CrossFinancialFieldSupported(string mode,string field) =>
        field is ("qty" or "price" or "purchase_price") || mode=="summary" && IsFinancialPlanningField(field);

    private static bool CrossFinancialAffectsParent(string field)=>field is "qty" or "price";

    private static bool CrossFinancialReservationPrefix(ScopedCellBurst burst,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation first,string mode)
    {
        if(burst.FinancialRootBasis is not {} parent || parent.FinancialRoots is not {} series ||
            burst.FinancialReservations is not {Count:>0} tickets ||
            mode is not ("materials" or "summary") || tickets.Count>SqlWriteQueueMode.MaxPendingCommands ||
            !ReferenceEquals(tickets[0],first) || burst.CompanyRows is not {} ids ||
            ids.Count!=tickets.Count || burst.LastFinancialReservation is not {} latest || latest.Count!=tickets.Count)
            return false;
        return tickets.All(t=>ids.Contains(t.Position) && ReferenceEquals(latest.GetValueOrDefault(t.Position),t) &&
            t.Previous is null && series.OwnsReservation(parent.Original,t,null) &&
            CrossFinancialFieldSupported(mode,t.Field));
    }

    private bool CrossFinancialSourceCurrent(CrossFinancialCostSource source)
    {
        var burst=source.Burst;
        if(!ReferenceEquals(burst,_scopedCellBurst) || !ReferenceEquals(burst.Document,_estimate) ||
            !ReferenceEquals(source.Parent,burst.FinancialRootBasis) || !ReferenceEquals(source.Parent,_scopedEstimateFinancial) ||
            !ReferenceEquals(burst.Cursor,_scopedCursor) || source.Session!=_scopedSession ||
            _scopedReadNonce!=burst.Nonce || _serverConflict || _saveError is not null || _scopedUnresolved is not null ||
            !CrossFinancialReservationPrefix(burst,source.Ticket,source.Mode) ||
            burst.FinancialReservations is not {} tickets || burst.Accepted.Count==0 || burst.Accepted.Count>tickets.Count ||
            !ReferenceEquals(burst.Accepted[0].Command,source.Command) || source.Parent.FinancialRoots is not {} series)return false;
        // Preparation may lag behind the actual Enter reservations. For the
        // admitted prefix, however, match every typed command to its slot and
        // every completed SQL operation to its own exact receipt.
        for(int i=0;i<burst.Accepted.Count;i++)
        {
            var accepted=burst.Accepted[i];var ticket=tickets[i];
            if(accepted.Id!=ticket.Position || accepted.Field!=ticket.Field ||
                accepted.Command.Adapter is not SqlFinancialGraphCommand graph ||
                !series.OwnsCommand(graph,source.Parent.Original,ticket.Position,ticket.Field,ticket) ||
                !PendingOrConfirmedPrice(accepted))return false;
            if(accepted.Completion.IsCompleted &&
                (!accepted.Completion.IsCompletedSuccessfully ||
                 !SqlWriteReceipt.IsConfirmed(source.Session,accepted.Command.Intent,accepted.Completion.Result.ScopedResult) ||
                 !series.OwnsReceipt(graph,accepted.Completion.Result.ScopedResult!.Receipt!,source.Session)))return false;
        }
        return true;
    }

    private static bool CrossFinancialAmountMatches(SqlWriteValue? native,decimal? shown,bool nullIsZero) =>
        native is not null && (native.Value switch
        {
            null=>nullIsZero?shown==0m:shown is null,
            double raw when double.IsFinite(raw) && Math.Abs(raw)<(double)decimal.MaxValue=>Money.FromDouble(raw)==shown,
            _=>false
        });

    private static async Task<EstimateDeletePreview.RootSaleProjection?> PrepareCrossFinancialParent(
        CrossFinancialCostSource source,CancellationToken token)
    {
        // Cancellation retires this view's wait, not the shared source proof.
        var parent=await source.ParentProjection.WaitAsync(token).ConfigureAwait(false);
        return parent is {Applied:1} && ReferenceEquals(parent.Source,source.Burst.Document)?parent:null;
    }

    private static EstimateDeletePreview.RootSaleProjection? ExtendCrossFinancialParent(CrossFinancialCostSource source,
        EstimateDeletePreview.RootSaleProjection parent,SqlFinancialGraphCommand.FinancialRootSeries.Reservation ticket,
        int applied=1,SqlFinancialGraphCommand.FinancialRootSeries.Reservation? appliedLast=null)
    {
        appliedLast??=source.Ticket;
        if(!CrossFinancialReservationPrefix(source.Burst,source.Ticket,source.Mode) ||
            source.Burst.FinancialReservations is not {} tickets || applied<1 || applied>=SqlWriteQueueMode.MaxPendingCommands ||
            applied>tickets.Count || tickets.Count>applied+1 || !ReferenceEquals(tickets[applied-1],appliedLast) ||
            tickets.Count==applied+1 && !ReferenceEquals(tickets[applied],ticket) ||
            tickets.Take(applied).Any(t=>t.Position==ticket.Position) ||
            ticket.Previous is not null || ticket.Position is <=0 or >int.MaxValue ||
            !ReferenceEquals(parent.Source,source.Burst.Document) ||
            parent.Applied!=tickets.Take(applied).Count(t=>CrossFinancialAffectsParent(t.Field)) ||
            !CrossFinancialFieldSupported(source.Mode,ticket.Field) ||
            source.Parent.FinancialRoots is not {} series || !series.OwnsReservation(source.Parent.Original,ticket,null))return null;
        // Preflight the actual reserved domain footprint before painting an
        // independent suffix. Its real prepared command is checked again by
        // CanAppendFinancialRootInputs after the predecessor's own receipt.
        if(series.ReservationScope(source.Parent.Original,ticket) is not {} scope ||
            tickets.Take(applied).Any(previous=>series.ReservationScope(source.Parent.Original,previous) is not {} prior ||
                prior.ConflictsWith(scope)))return null;
        return !CrossFinancialAffectsParent(ticket.Field)?parent:parent.Append(new EstimateEditPreview.Edit((int)ticket.Position,ticket.Field,ticket.Input)
            {FinancialReservation=ticket});
    }

    private sealed record CrossFinancialParentImage(EstimateDeletePreview.RootSaleProjection Parent,int Count,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation Last);

    // Both cost tables advance the same display-only prefix. The view payload
    // contains their respective native projected sums, never writer originals.
    private sealed record CrossFinancialProjectionPrefix<TView>(TView View,
        EstimateDeletePreview.RootSaleProjection Parent,int Count,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation Last) where TView:class
    {
        internal CrossFinancialProjectionPrefix<TView>? Prepare(CrossFinancialCostSource source,
            SqlFinancialGraphCommand.FinancialRootSeries.Reservation ticket,
            Func<TView,EstimateDeletePreview.RootSaleProjection,TView?> project)
        {
            if(ExtendCrossFinancialParent(source,Parent,ticket,Count,Last) is not {} parent ||
                project(View,parent) is not {} view)return null;
            return new(view,parent,Count+1,ticket);
        }

        internal static bool Commit(CrossFinancialCostSource source,ref CrossFinancialProjectionPrefix<TView> current,
            CrossFinancialProjectionPrefix<TView> before,CrossFinancialProjectionPrefix<TView> after)
        {
            if(!ReferenceEquals(current,before) || after.Count!=before.Count+1 ||
                !CrossFinancialReservationPrefix(source.Burst,source.Ticket,source.Mode) ||
                source.Burst.FinancialReservations is not {} tickets || tickets.Count!=after.Count ||
                !ReferenceEquals(tickets[before.Count-1],before.Last) || !ReferenceEquals(tickets[^1],after.Last))return false;
            current=after;
            // Keep the accepted canonical KP image, not another projection
            // worker. A return can borrow it even while SQL preparation lags.
            source.Burst.FinancialAcceptedParent=new(after.Parent,after.Count,after.Last);
            return true;
        }
    }

    // Use the common dispatcher reservation chain as the only source of new
    // raw operands. Fold only the display before/after of each numeric target;
    // every native command, formula map and receipt remains a separate ticket.
    private static SqlFinancialGraphCommand.FinancialRootSeries.Reservation[]? FinancialRootDisplayChain(
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? latest)
    {
        if(latest is null)return [];
        var chain=new List<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>(latest.Depth);
        for(var next=latest;next is not null;next=next.Previous)
        {
            if(next.Position!=latest.Position || next.Field is not ("qty" or "price" or "purchase_price" or "work_cost" or "work_sell") ||
                next.Depth!=latest.Depth-chain.Count || chain.Count==SqlWriteQueueMode.MaxPendingCommands)return null;
            chain.Add(next);
        }
        if(chain.Count!=latest.Depth)return null;
        chain.Reverse();
        return chain.ToArray();
    }

    private static SqlWriteChange[]? FinancialRootDisplayChanges(
        IReadOnlyList<SqlFinancialGraphCommand.FinancialRootSeries.Reservation> chain)
    {
        var fields=new Dictionary<SqlWriteTarget,SqlWriteChange>(3);
        foreach(var ticket in chain)
        {
            var change=ticket.Change;
            if(change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,ticket.Position,ticket.Field))return null;
            if(fields.TryGetValue(change.Target,out var previous))
            {
                if(!previous.Desired.Equals(change.Expected))return null;
                change=new(change.Target,previous.Expected,change.Desired);
            }
            fields[change.Target]=change;
        }
        return fields.Values.ToArray();
    }

    // The existing contract preview accepts one scalar per key. A repeat can
    // use its terminal display fold only when every actual command proves
    // the exact raw operands. Changed native quantity keys already use the
    // canonical numeric value. A Materials plan key does not affect the
    // contractual total; retain it in its actual command/receipt only.
    // These are display inputs, never receipts.
    private static IReadOnlyList<SqlWriteChange>[]? FinancialRootLiteralContractInputs(ScopedCellBurst burst)
    {
        if(burst.FinancialRootBasis is not {} basis || basis.FinancialRoots is not {} series ||
            burst.FinancialReservations is not {} tickets || tickets.Count!=burst.Accepted.Count(a=>a.Command.Adapter is SqlFinancialGraphCommand) ||
            tickets.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands)return null;
        var numeric=burst.Accepted.Where(a=>a.Command.Adapter is SqlFinancialGraphCommand).ToArray();
        for(int i=0;i<tickets.Count;i++)
        {
            var token=tickets[i];var accepted=numeric[i];
            if(accepted.Id!=token.Position || accepted.Field!=token.Field ||
                accepted.Command.Adapter is not SqlFinancialGraphCommand command ||
                !series.OwnsCommand(command,basis.Original,token.Position,token.Field,token) ||
                !accepted.Command.Intent.Changes.Contains(token.Change) ||
                accepted.Command.Intent.Changes.Any(c=>c.Target!=token.Change.Target &&
                    (c.Target!=new SqlWriteTarget(SqlWriteEntity.Position,token.Position,"formulas") ||
                        !c.Expected.Equals(token.Before.Plan.Formulas) || !c.Desired.Equals(token.After.Plan.Formulas) ||
                        token.Field!="qty" && !(token.Field=="purchase_price" && token.PriceFormulaKey && !basis.Original.EstimateCells) &&
                        !c.Expected.Equals(c.Desired))))
                return null;
        }
        var result=new List<IReadOnlyList<SqlWriteChange>>();
        foreach(var root in tickets.GroupBy(t=>t.Position))
        {
            if(FinancialRootDisplayChain(root.Last()) is not {} chain || !chain.SequenceEqual(root,ReferenceEqualityComparer.Instance) ||
                FinancialRootDisplayChanges(chain) is not {} folded)return null;
            result.Add(folded);
        }
        return result.ToArray();
    }

    private static SqlFinancialGraphCommand.FinancialRootSeries.Reservation? PreviousFinancialRootField(
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? previous,string field)
    {
        for(var item=previous;item is not null;item=item.Previous)
            if(item.Field==field)return item;
        return null;
    }

    // The WPF editor still binds its confirmed raw value. A repeat opens the
    // exact *own projected* literal instead, so a return to the confirmed
    // value is a real write, and an unchanged repeat is not. Preserve the
    // first physical text composition as the established editor helper does.
    private static void OpenFinancialRootRepeatLiteral(DataGridPreparingCellForEditEventArgs e,string text)
    {
        if(GridEditInteraction.FindTextEditor(e.EditingElement) is {} box)
            OpenNativeNumericEditor(e,box,text);
    }

    private CostPurchaseEdit? CaptureCostPurchase(object row, DataGridColumn column, long id, long system,
        string name, string unit, decimal qty, decimal sale, decimal? plan, string openText, string mode,
        Func<bool> tabOwner, Func<SqlWriteChange, CostPurchasePaint?> project)
    {
        bool summary = mode == "summary";
        var tab = summary ? _scopedSummaryFinancial : _scopedMaterialsFinancial;
        var cursor = summary ? _scopedSummaryCursor : _scopedMaterialsCursor;
        var seen = summary ? _summaryFeedObserved : _materialsFeedObserved;
        var kinds = summary ? _summaryFeedKinds : _materialsFeedKinds;
        var parent = _scopedEstimateFinancial;
        var owner = _scopedCursor;
        var nonce = _scopedReadNonce;
        var session = _scopedSession;
        var connection = _sqlConnectionString;
        var contract = _contractId;
        if (column.IsReadOnly || tab is null || parent is null || owner is null || cursor is null || seen is null ||
            !FinancialBasisCurrent(parent,owner) || !FinancialBasisCurrent(tab,cursor) ||
            !cursor.IsCompletedContinuationOf(owner) || cursor.Version != owner.Version ||
            !seen.IsCompletedContinuationOf(cursor) || seen.Version != cursor.Version ||
            kinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind) != true ||
            parent.Original.Identity != tab.Original.Identity || tab.Original.Graph.OwnerId != contract ||
            parent.Original.FixtureNonce != nonce || tab.Original.FixtureNonce != nonce ||
            parent.Original.AddressedPurchases?.TryGetValue(id,out var proof) != true ||
            proof is null || !proof.MatchesDisplay(parent.Original,id,system,name,unit) || !CompanyRowAvailable(id,mode,addressed:true))
            return null;
        // The two publications may be different Snapshot transactions. Compare the native
        // operands actually used by this row; same generation AND watermark are required.
        var left = parent.Original.Graph.Cells;
        var right = tab.Original.Graph.Cells;
        bool Same(string field, out SqlWriteValue value)
        {
            var key = new SqlWriteTarget(SqlWriteEntity.Position,id,field);
            return left.TryGetValue(key,out value!) && right.TryGetValue(key,out var other) && value.Equals(other);
        }
        bool Number(string field, decimal? display, bool nullIsZero) =>
            Same(field,out var native) && (native.Value switch {
                null => nullIsZero ? display == 0m : display is null,
                double raw when double.IsFinite(raw) && Math.Abs(raw) < (double)decimal.MaxValue => Money.FromDouble(raw) == display,
                _ => false
            });
        if (!Same("formulas",out _) || !Number("purchase_price",plan,false) || !Number("qty",qty,true) || !Number("price",sale,true))
            return null;
        bool Owns() => !_detached && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            session == _scopedSession && connection == _sqlConnectionString && contract == _contractId && nonce == _scopedReadNonce &&
            ReferenceEquals(parent,_scopedEstimateFinancial) && ReferenceEquals(owner,_scopedCursor) &&
            ReferenceEquals(tab,summary ? _scopedSummaryFinancial : _scopedMaterialsFinancial) &&
            ReferenceEquals(cursor,summary ? _scopedSummaryCursor : _scopedMaterialsCursor) &&
            ReferenceEquals(cursor,summary ? _summaryFeedBasis : _materialsFeedBasis) &&
            ReferenceEquals(seen,summary ? _summaryFeedObserved : _materialsFeedObserved) &&
            ReferenceEquals(kinds,summary ? _summaryFeedKinds : _materialsFeedKinds) && tabOwner();
        return Owns() ? new(row,column,id,name,openText,parent,proof,Owns,project) : null;
    }

    private CostPurchaseEdit? CaptureMaterialsPurchase(DataGridBeginningEditEventArgs e)
    {
        if (ScopedMaterialsField(e.Column.Header?.ToString() ?? "") != "purchase_price" || _materialsMode != "kp" ||
            e.Row.Item is not MaterialsRow { IsGroup:false, IsSub:false, IsWork:false, IsSystemHeader:false, HasChildren:false,
                HasFact:false, Source:{ ParentId:null, Work:false, IsAreaSummary:false, Fact:null, NativeProcurementId:null, Supplier.Length:0 } source } row ||
            !MaterialsEditPolicy.CellAllowed(e.Column.Header!.ToString()!,false,MaterialsLocked,false) ||
            _materialsData is not {Locked:false} data || _materialsBusy || _materialsLoading ||
            _materialsSearchDirty || _materialsViewProjection.IsPending || _materialsSearchProjection.IsPending || _materialsProjection.IsPending ||
            !_materialsById.TryGetValue(row.PositionId,out var confirmed) || !ReferenceEquals(confirmed,source) ||
            source.Id!=row.PositionId || row.Name!=source.Name || row.Unit!=source.Unit ||
            row.QtyRaw!=source.Qty.ToString("0.############################",Ru) || row.Price!=source.Price ||
            row.Plan!=source.Plan || row.UnitCost!=source.UnitCost || row.CostRaw!=MaterialsPlanInput(source) ||
            _scopedMaterialsCells?.Numbers.ContainsKey((row.PositionId,"purchase_price")) == true ||
            MaterialsGrid is not {IsReadOnly:false} grid || !GridSelectionScope.IsCurrentRow(grid,row)) return null;
        // A genuine current typed root uses the common rate FIFO, including
        // NULL/formula plans. It must not be preempted by this older lane.
        if(_scopedCellBurst?.AddressedPurchaseLane!=true && _scopedMaterialsCursor is {} cursor &&
            MaterialsFinancialRootOperand(row,"purchase_price",cursor) is not null)return null;
        var items=grid.ItemsSource; var load=_materialsLoadVersion; var order=_materialsOrderVersion;
        var paintOwner=new MaterialPaintOwner(_materialsFeedVisit,_contractId,_scopedReadNonce,data);
        bool Owns() => paintOwner.Current(this) && _materialsMode=="kp" && _materialsRevision==_serverRevision &&
            load==_materialsLoadVersion && order==_materialsOrderVersion && ReferenceEquals(source,row.Source) &&
            row.PositionId==source.Id && row.Name==source.Name && row.Unit==source.Unit && row.Plan==source.Plan &&
            row.UnitCost==source.UnitCost && row.Price==source.Price && row.CostRaw==MaterialsPlanInput(source) &&
            row.QtyRaw==source.Qty.ToString("0.############################",Ru) &&
            ReferenceEquals(items,grid.ItemsSource) && GridSelectionScope.IsCurrentRow(grid,row);
        CostPurchasePaint? Project(SqlWriteChange change)
        {
            var display=ProjectMaterialsMoney([change],"purchase_price",new Dictionary<long,CostMaterialsPosition>{{source.Id,source}},[row]).GetValueOrDefault(row);
            return display?.PreparedMoneyBatch is null ? null : new(() => Owns() ?
                PaintMaterialsCell(row,display.CostText,MaterialDisplayCell.Cost,paintOwner,display) : null);
        }
        return CaptureCostPurchase(row,e.Column,source.Id,source.SystemId,source.Name,source.Unit,source.Qty,source.Price,
            source.Plan,row.CostRaw,"materials",Owns,Project);
    }

    // The existing draft dictionary owns both the early display-only slot and
    // its actual operation slot. The key before Prepare is NOT a SQL operation.
    // These weak associations carry only a proven before row and header index.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SummaryMoneyDraft,CostSummaryRow> _addressedSummaryBefore=new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SummaryProjection,AddressedSummaryHeaders> _addressedSummaryHeaders=new();
    internal sealed record AddressedSummaryHeaderRefs(IReadOnlyDictionary<long,SummaryRow> Systems,
        SummaryRow Total,IReadOnlyDictionary<long,SummaryRow?> Positions,int Count)
    {
        internal IReadOnlyDictionary<SummaryRow,int>? AggregateSlots { get; init; }
    }

    // The usual KP row emission already visits every live row. Capture its
    // exact detached references there, not by inspecting the virtualized
    // DataGrid at the first user edit. The same collector handles an old
    // in-place/filtered publication whose mounted objects cannot be borrowed.
    private sealed class AddressedSummaryHeaderBuilder
    {
        private readonly Dictionary<long,SummaryRow> systems=new();
        private readonly Dictionary<long,SummaryRow?> positions=new();
        private readonly Dictionary<SummaryRow,int> slots=new(ReferenceEqualityComparer.Instance);
        private SummaryRow? total;
        private int count;
        private bool valid=true;
        internal void Add(SummaryRow row)
        {
            var slot=count++;
            if(row.IsSystemHeader || row.IsTotalRow)slots[row]=slot;
            if(row.IsSystemHeader && (row.SupplierGroupKey is not null || !systems.TryAdd(row.SystemId,row)))valid=false;
            if(row.IsTotalRow) {if(total is not null)valid=false;total=row;}
            if(row.IsPositionRow && row.MemberIds is [var id] && id>0 && id==row.PositionId)
            {
                // The same mounted index also owns affected ordinary leaves.
                // Capture their exact slots while emitting rows, not on Enter.
                if(positions.TryAdd(id,row))slots[row]=slot;
                else positions[id]=null;
            }
        }
        internal AddressedSummaryHeaderRefs? Finish(IReadOnlyDictionary<long,SummaryKpGroupProjection> groups,int expectedCount)=>
            valid && total is not null && count==expectedCount && systems.Count==groups.Count &&
            groups.Keys.All(systems.ContainsKey) ? new(systems,total,positions,count){AggregateSlots=slots}:null;
    }

    private sealed record AddressedSummaryHeaders(object Items,long Generation,int Visit,int Load,
        SqlWriteFeedCursor? Owner,string? Nonce,AddressedSummaryHeaderRefs Rows)
    {
        internal IReadOnlyDictionary<long,SummaryRow> Systems=>Rows.Systems;
        internal SummaryRow Total=>Rows.Total;
        internal IReadOnlyDictionary<long,SummaryRow?> Positions=>Rows.Positions;
    }

    private AddressedSummaryHeaders BindSummaryHeaders(SummaryProjection baseline,object items,long generation,
        AddressedSummaryHeaderRefs rows)
    {
        var headers=new AddressedSummaryHeaders(items,generation,_summaryFeedVisit,_summaryLoadVersion,_scopedCursor,_scopedReadNonce,rows);
        _addressedSummaryHeaders.Remove(baseline);
        _addressedSummaryHeaders.Add(baseline,headers);
        return headers;
    }

    // One header lookup per exact mounted KP view, shared by ordinary
    // addressed purchases and warm cross-tab sparse projections.
    private AddressedSummaryHeaders? MountedSummaryHeaders(SummaryProjection baseline,DataGrid grid,
        IReadOnlyDictionary<long,SummaryKpGroupProjection> groups,long generation,bool allowBuild=true)
    {
        if(grid.ItemsSource is not {} items || !ReferenceEquals(baseline,_summaryAggregateBaseline) ||
            !ReferenceEquals(baseline.AmountSnapshot.Data,_costSummaryData) ||
            !ReferenceEquals(groups,_summaryPublishedKpGroups))return null;
        if(_addressedSummaryHeaders.TryGetValue(baseline,out var cached) &&
            ReferenceEquals(cached.Items,items) && cached.Generation==generation &&
            cached.Visit==_summaryFeedVisit && cached.Load==_summaryLoadVersion &&
            ReferenceEquals(cached.Owner,_scopedCursor) && cached.Nonce==_scopedReadNonce &&
            cached.Rows.Count==grid.Items.Count)return cached;
        if(!allowBuild)return null;
        using var timing=StartupTrace.Measure("summary_header_index_mounted_fallback");
        var builder=new AddressedSummaryHeaderBuilder();
        foreach(var r in grid.Items.OfType<SummaryRow>())builder.Add(r);
        return builder.Finish(groups,grid.Items.Count) is {} rows ? BindSummaryHeaders(baseline,items,generation,rows):null;
    }

    private bool TryPaintAddressedSummaryDrafts(SummaryProjection baseline,Action<CostSummaryAmounts>? complete=null)
    {
        try { return TryPaintAddressedSummaryDraftsCore(baseline,complete); }
        catch(Exception ex) when (ex is OverflowException or ArgumentException or InvalidOperationException)
        {
            // An unpaintable/reentered display is not a failed SQL command.
            System.Diagnostics.Trace.WriteLine(ex);
            return false;
        }
    }

    private bool TryPaintAddressedSummaryDraftsCore(SummaryProjection baseline,Action<CostSummaryAmounts>? complete)
    {
        if (_summaryMoneyRequest.IsPending || _summaryRetryFrame is not null || _summaryConfirmedOrder is not null ||
            _summaryReadOnlyShape || _summaryDeferredRows is not null || _summarySearchDirty || _summaryLoading || _summaryBusy ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending ||
            _visibleEstimateMode!="summary" || _summaryMode!="kp" || _summarySort!="kp" || !ScopedSummaryUnfiltered ||
            !ReferenceEquals(_summaryAggregateBaseline,baseline) || baseline.Filtered || !baseline.AmountSnapshot.Exact ||
            _costSummaryData is not {} data || !ReferenceEquals(data,baseline.AmountSnapshot.Data) ||
            !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) ||
            _summaryPublishedKpGroups is not {} groups || _summaryPublishedKpMembership is not {} member ||
            !ReferenceEquals(groups,member.Groups) || SummaryGrid is not {} grid || grid.ItemsSource is not {} items ||
            _scopedCursor is not {} owner || _scopedSummaryCursor is not {} cursor || !ReferenceEquals(owner,_scopedSummaryOwner) ||
            !ReferenceEquals(cursor,_summaryFeedBasis) || cursor.Version!=owner.Version || !cursor.IsCompletedContinuationOf(owner) ||
            _summaryFeedObserved is not {} seen || seen.Version!=cursor.Version || !seen.IsCompletedContinuationOf(cursor) ||
            _summaryRevision!=_serverRevision || _serverConflict || _scopedUnresolved is not null || _saveError is not null ||
            baseline.Shown!=data.Rows.Count) return false;

        var options=CaptureSummaryProjectionOptions();
        if (!member.Matches(MakeSummaryProjectionInput(data,_summarySearchIndex,_summaryLabels,options))) return false;
        var visit=_summaryFeedVisit;var load=_summaryLoadVersion;var generation=_summaryViewRestoreGeneration;
        var nonce=_scopedReadNonce;var version=_summaryDraftGeneration;var filter=_summaryTransportFilterVersion;
        bool Current()=>!_detached && _visibleEstimateMode=="summary" && _summaryMode=="kp" && _summarySort=="kp" &&
            ScopedSummaryUnfiltered && !_summarySearchDirty && !_summaryReadOnlyShape && _summaryDeferredRows is null &&
            !_serverConflict && _scopedUnresolved is null && _saveError is null && filter==_summaryTransportFilterVersion &&
            visit==_summaryFeedVisit && load==_summaryLoadVersion && generation==_summaryViewRestoreGeneration &&
            version==_summaryDraftGeneration && nonce==_scopedReadNonce && _summaryRevision==_serverRevision &&
            ReferenceEquals(owner,_scopedCursor) && ReferenceEquals(owner,_scopedSummaryOwner) &&
            ReferenceEquals(cursor,_scopedSummaryCursor) && ReferenceEquals(seen,_summaryFeedObserved) &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(baseline,_summaryAggregateBaseline) &&
            ReferenceEquals(groups,_summaryPublishedKpGroups) && ReferenceEquals(member,_summaryPublishedKpMembership) &&
            ReferenceEquals(grid,SummaryGrid) && ReferenceEquals(items,grid.ItemsSource);

        if(MountedSummaryHeaders(baseline,grid,groups,generation) is not {} headers)return false;

        if(_summaryMoneyDrafts.Values.Any(d=>d.RootReservation?.Field is "work_cost" or "work_sell"))
            return TryPaintFixedSummaryWorkDrafts(baseline,grid,options,Current,()=>version=++_summaryDraftGeneration,complete);

        // Every draft must be from this exact addressed literal path, with a
        // distinct physical root and unchanged filter/missing-price flags.
        // The global exact decimal certificate also proves every group subset.
        var costs=new Dictionary<long,decimal>();
        var ids=new HashSet<long>();
        var amounts=baseline.Amounts;
        decimal totalCost=amounts.MaterialCost;
        foreach(var draft in _summaryMoneyDrafts.Values)
        {
            if (!draft.Complete || !draft.FixedDocument || draft.Text ||
                draft.PriceOwner is not null && !(draft.RootReservation is {Previous:null,Field:"purchase_price"} &&
                    ReferenceEquals(draft.Rows,draft.RootCombined)) ||
                !_addressedSummaryBefore.TryGetValue(draft,out var old) || draft.Rows.Count!=1 ||
                draft.Rows.GetValueOrDefault(old.Id) is not {} next || !ids.Add(old.Id) ||
                draft.Inputs is not {} inputs || !SqlServerCostSummary.CompleteSummaryMoneyScope(inputs,draft.Rows,out var fixedDocument) ||
                !fixedDocument || old.SystemId!=next.SystemId || old.Qty!=next.Qty ||
                old.UPrice!=next.UPrice || old.MSell!=next.MSell || old.WCost!=next.WCost || old.WSell!=next.WSell ||
                CostMissingPriceIndex.FlagsOf(old)!=CostMissingPriceIndex.FlagsOf(next) ||
                !ExactDecimalSum.Fits(old.MCost) || !ExactDecimalSum.Fits(next.MCost) ||
                !groups.TryGetValue(old.SystemId,out var group) || !headers.Systems.TryGetValue(old.SystemId,out var header) ||
                !header.MemberIds.Contains(old.Id) || header.CostUnitRaw.Length!=0 || !GridSelectionScope.IsCurrentRow(grid,header))return false;
            // Do not change the subject's rounding: both amounts already came
            // from the canonical Summary finalizer; change only this subtotal.
            costs[old.SystemId]=costs.GetValueOrDefault(old.SystemId,group.Amounts.MaterialCost)-old.MCost+next.MCost;
            totalCost-=old.MCost;totalCost+=next.MCost;
        }
        if(!GridSelectionScope.IsCurrentRow(grid,headers.Total) || !Current())return false;
        amounts=amounts with {MaterialCost=totalCost};
        var labels=new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance);
        foreach(var (system,cost) in costs)
        {
            var a=groups[system].Amounts;
            labels.Add(headers.Systems[system],SetSummaryAmounts(new(),cost,a.MaterialSell,a.WorkCost,a.WorkSell));
        }
        if(ids.Count!=0)
        {
            var total=SetSummaryAmounts(new(),amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell);
            total.TotalCostText=SumText(amounts.TotalCost);
            total.TotalSellText=SumText(amounts.PositionSell);
            labels.Add(headers.Total,total);
        }
        // Invalidate prior idle-frame publication, not SQL or the accepted FIFO.
        version=++_summaryDraftGeneration;
        if(!PublishSummaryAggregateLabels(SummaryAggregateLabels,_summaryPaintedGroups,labels,Current))return false;
        _summaryDisplayMissing=_summaryMissingIndex; // flags are proven unchanged
        var painted=SummaryFillTiles(amounts.MaterialCost,amounts.MaterialSell,amounts.WorkCost,amounts.WorkSell,
            data,amounts,false,_summaryMissingIndex.CountAny(CostMissingPrice.MaterialCost),
            baseline.Shown,data.Rows.Count,publicationCurrent:Current);
        if(painted && Current())complete?.Invoke(amounts);
        return painted;
    }

    private sealed record SummaryFixedWorkFrame(SummaryProjection Baseline,CostMissingPriceIndex InitialMissing,
        CrossSummarySparse Result,IReadOnlyDictionary<long,SqlFinancialGraphCommand.FinancialRootSeries.Reservation> Latest,
        IReadOnlyDictionary<long,CrossSummaryHeader> Scopes);

    // Reuse the same native group/missing/total delta used by the warm joint
    // price/quantity route. The separate indexed seed never replaces the
    // mounted authoritative Summary; only its unchanged native row refs are
    // retained. Extend an already painted reservation prefix, not every row
    // or all previous accepted work changes on each Enter.
    private bool TryPaintFixedSummaryWorkDrafts(SummaryProjection baseline,DataGrid grid,SummaryProjectionOptions options,
        Func<bool> current,Action advanceGeneration,Action<CostSummaryAmounts>? complete)
    {
        if(baseline.IndexedAmounts is not {Exact:true} seed ||
            !CostRowPreview.HasMatchingIndex(seed.Data.Rows,SqlServerCostSummary.PreviewRowId) ||
            !ReferenceEquals(seed.Amounts,baseline.AmountSnapshot.Amounts) ||
            seed.NoCost!=baseline.AmountSnapshot.NoCost ||
            seed.Data.DocumentTotals!=baseline.AmountSnapshot.Data.DocumentTotals ||
            _summaryMoneyDrafts.Count==0 || !current())return false;
        var drafts=_summaryMoneyDrafts.Values.ToArray();
        if(drafts.Any(d=>!d.Complete || !d.FixedDocument || d.Text || d.PriceOwner is null ||
            d.RootReservation is not {Field:"work_cost" or "work_sell"} ticket ||
            !_addressedSummaryBefore.TryGetValue(d,out var old) || old.Id!=ticket.Position ||
            d.Inputs is not [var change] || !change.Equals(ticket.Change) ||
            old.NativeProcurementId is not null || !old.ProcurementIdentityKnown ||
            !CostRowPreview.TryGetUniqueById(seed.Data.Rows,old.Id,SqlServerCostSummary.PreviewRowId,out var seeded) ||
            !ReferenceEquals(old,seeded) || !GridSelectionScope.IsCurrentRow(grid,d.PriceOwner)))return false;

        var latest=new Dictionary<long,SqlFinancialGraphCommand.FinancialRootSeries.Reservation>();
        var posts=new Dictionary<long,(CostSummaryRow Row,SummaryRow Mounted)>();
        foreach(var root in drafts.GroupBy(d=>d.RootReservation!.Position))
        {
            if(FinancialRootSummaryDraft(root.ToArray()) is not {} draft ||
                draft.RootReservation is not {} ticket || draft.PriceOwner is not {} row ||
                draft.RootCombined?.GetValueOrDefault(root.Key) is not {} post ||
                !ReferenceEquals(row.ShownMoney.Value,draft.RootDisplay) || post.Id!=root.Key || post.SystemId!=row.SystemId)
                return false;
            latest.Add(root.Key,ticket);posts.Add(root.Key,(post,row));
        }
        var missing=_summaryMissingIndex;
        var prior=_summaryFixedWorkFrame;
        bool reuse=prior is not null && ReferenceEquals(prior.Baseline,baseline) &&
            ReferenceEquals(prior.InitialMissing,missing) && prior.Scopes.Values.All(s=>CrossSummaryHeaderCurrent(s,grid)) &&
            prior.Latest.All(p=>latest.TryGetValue(p.Key,out var now) &&
                FinancialRootDisplayChain(now)?.Any(t=>ReferenceEquals(t,p.Value))==true);
        var candidate=reuse?prior!.Result:null;
        var scopes=reuse?new Dictionary<long,CrossSummaryHeader>(prior!.Scopes):new();
        foreach(var (id,ticket) in latest)
        {
            if(reuse && prior!.Latest.TryGetValue(id,out var before) && ReferenceEquals(before,ticket))continue;
            var (post,row)=posts[id];
            if(AdvanceFixedSummaryWork(baseline,seed,missing,grid,options,scopes,candidate,row,id,post) is not {} advanced)return false;
            candidate=advanced;
        }
        if(candidate is null || !current() || !scopes.Values.All(s=>CrossSummaryHeaderCurrent(s,grid)))return false;
        advanceGeneration();
        bool Owns()=>current() && ReferenceEquals(_summaryMissingIndex,missing) &&
            scopes.Values.All(s=>CrossSummaryHeaderCurrent(s,grid));
        if(!PublishCrossSummaryMoney(candidate.Projection,candidate.Missing,candidate.Labels,null,Owns))return false;
        if(!Owns())return false;
        _summaryFixedWorkFrame=new(baseline,missing,candidate,latest,scopes);
        complete?.Invoke(candidate.Projection.Amounts);
        StartupTrace.Mark("summary_financial_work_sparse_immediate");
        return true;
    }

    private CostPurchaseEdit? CaptureSummaryPurchase(DataGridBeginningEditEventArgs e)
    {
        // During an addressed read the exact owner is still mounted. CaptureCostPurchase
        // checks CompanyRowAvailable for this specific physical ID and lease before returning.
        if (SummaryColumnKey(e.Column)!="m_ucost" || _summaryMode!="kp" || !ScopedSummaryUnfiltered ||
            _estimate is not {Locked:false} || _summaryReadOnlyShape || !SummaryDisplayOwnerCurrent ||
            (_refreshing && _scopedCellBurst is not {AddressedPurchaseLane:true}) || _summarySupplierDialogOpen ||
            _summaryProjection.IsPending || _summarySearchProjection.IsPending || _summaryDeferredRows is not null ||
            e.Row.Item is not SummaryRow {Kind:"pos",IsTransport:false,IsWork:false,HasKids:false,IsFact:false,
                SupplierMixed:false,SupplierGroupKey:null,SupplierRaw.Length:0,MemberIds:[var id]} row ||
            id!=row.PositionId || !SummaryCommandPolicy.CanEdit(row.Kind,"m_ucost",false,false,1,id,false) ||
            _scopedSummaryNumbers?.Numbers.ContainsKey((id,"purchase_price")) == true ||
            SummaryGrid is not {IsReadOnly:false} grid || !GridSelectionScope.IsCurrentRow(grid,row) ||
            _costSummaryData is not {} data || !CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var native) ||
            native is not {ProcurementIdentityKnown:true, NativeProcurementId:null, FactPrice:null,Fact:false,Kids:false,Work:false,Supplier.Length:0} ||
            native.SystemId!=row.SystemId || native.Name!=row.Name || native.Unit!=row.Unit || row.QtyRaw!=NumberText.QtyText(native.Qty) ||
            row.PriceUnitRaw!=SummaryMoneyDisplay.Unit(native.UPrice,false,true).Raw ||
            row.CostUnitRaw!=SummaryMoneyDisplay.Unit(native.UCost,false,false,forceMissing:native.NoCost).Raw) return null;
        var visit=_summaryFeedVisit; var load=_summaryLoadVersion; var items=grid.ItemsSource;
        var owner=_scopedSummaryOwner; var filter=_summaryTransportFilterVersion;
        var qtyRaw=row.QtyRaw; var costRaw=row.CostUnitRaw; var saleRaw=row.PriceUnitRaw;
        bool Owns() => ReferenceEquals(owner,_scopedCursor) && ReferenceEquals(owner,_scopedSummaryOwner) &&
            _visibleEstimateMode=="summary" && _summaryMode=="kp" && visit==_summaryFeedVisit && load==_summaryLoadVersion &&
            _summaryRevision==_serverRevision && filter==_summaryTransportFilterVersion && ScopedSummaryUnfiltered &&
            ReferenceEquals(data,_costSummaryData) && ReferenceEquals(items,grid.ItemsSource) &&
            row.MemberIds is [var current] && current==id && row.PositionId==id && row.Name==native.Name && row.Unit==native.Unit &&
            row.QtyRaw==qtyRaw && row.PriceUnitRaw==saleRaw && row.CostUnitRaw==costRaw && GridSelectionScope.IsCurrentRow(grid,row);
        return CaptureCostPurchase(row,e.Column,id,row.SystemId,row.Name,row.Unit,native.Qty,native.UPrice,native.Plan,
            row.CostUnitRaw,"summary",Owns,change=>ProjectSummaryRootMoney(row,native,data,change,Owns,graph=>graph.IsAddressedPurchase));
    }

    // Both native purchase lanes and the ordinary financial-root lane use the
    // canonical existing row finalizer, one paint owner and one draft ledger.
    // Only a fixed document purchase may publish an *early* aggregate; price
    // and quantity additionally depend on the prepared authoritative graph.
    private CostPurchasePaint? ProjectSummaryRootMoney(SummaryRow row,CostSummaryRow native,
        CostSummaryData data,SqlWriteChange change,Func<bool> owns,Func<SqlFinancialGraphCommand,bool> ownsCommand,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? reservation=null,CrossSummaryFinancialFrame? borrowed=null,int mountedSlot=-1)
    {
        var id=native.Id;
        var field=change.Target.Field;
        var column=field switch {"purchase_price"=>"m_ucost","price"=>"m_uprice","qty"=>"qty","work_cost"=>"w_ucost","work_sell"=>"w_usell",_=>null};
        if(column is null || change.Target!=new SqlWriteTarget(SqlWriteEntity.Position,id,field))return null;
        // Use the reader's rounding and fact/plan rules, on one already
        // proven row. A repeat folds to the initial native before-image, not
        // the newer formatted cell; its actual receipt input stays unchanged.
        SqlWriteChange[] folded=[change];
        if(reservation is not null)
        {
            if(FinancialRootDisplayChain(reservation) is not {} chain ||
                FinancialRootDisplayChanges(chain) is not {} projection ||
                !SummaryFinancialRootPaintCurrent(row,reservation.Previous))return null;
            folded=projection;
        }
        var originalField=folded.Single(c=>c.Target==change.Target);
        var money=SqlServerCostSummary.PreparedMoneyRows(data with {Rows=[native]},[id],[originalField]);
        if (money.GetValueOrDefault(id) is not {} post) return null;
        var marks=SummaryMoneyDisplay.ActiveMarkKinds(_summaryMissingOn,SummaryMissingSelected());
        var shown=SummaryRowFromRec(ToRec(post),marks,row.IsOdd,row.IsIndented);
        IReadOnlyDictionary<long,CostSummaryRow> combined=money;
        var combinedLabel=shown;
        if(folded.Length>1)
        {
            combined=SqlServerCostSummary.PreparedMoneyRows(data with {Rows=[native]},[id],folded);
            if(combined.GetValueOrDefault(id) is not {} combinedRow)return null;
            combinedLabel=SummaryRowFromRec(ToRec(combinedRow),marks,row.IsOdd,row.IsIndented);
        }
        CrossSummaryJoint? joint=null;
        if(borrowed is not null)
        {
            if(reservation is null || PrepareCrossSummaryJoint(borrowed,row,native,combined,reservation) is not {} ready)return null;
            joint=ready;
        }
        SummaryProjection? aggregate=null;
        SummaryMoneyDraft? early=null;
        Guid displayKey=Guid.Empty;
        bool paintedEarly=false;
        CostSummaryAmounts? earlyAmounts=null;
        bool OwnDraft()=>early is not null && _summaryMoneyDrafts.TryGetValue(displayKey,out var own) && ReferenceEquals(own,early);
        void RetireDependentQuantity()
        {
            // The newer slot may be on the very same field. Only a failed
            // predecessor in that exact reservation chain may retire it.
            if(reservation is null || !ReferenceEquals(data,_costSummaryData) ||
                !_summaryMoneyDrafts.Values.Any(d=>ReferenceEquals(d.PriceOwner,row) &&
                    d.RootReservation is {Field:"qty"} ticket &&
                    FinancialRootDisplayChain(ticket)?.Any(r=>ReferenceEquals(r,reservation))==true) ||
                !QuantityPreviews.TryGetValue(row,out var display) ||
                !_costTabPreviews.TryGetValue(display,out var pending) || !ReferenceEquals(pending.Row,row))return;
            ClearCostTabIdentityPreview(pending);
        }
        void Settle(PendingCellOutcome outcome)
        {
            if(!OwnDraft() || aggregate is null)return;
            if(outcome==PendingCellOutcome.Rejected)
            {
                _summaryMoneyDrafts.Remove(displayKey);
                RetireDependentQuantity();
                if(ReferenceEquals(aggregate,_summaryAggregateBaseline))
                {
                    if(reservation is not null)UpdateSummaryCombinedPrice(row,data);
                    if(joint is not null)
                    {
                        if(ReferenceEquals(joint.Frame.Prefix,joint.Before) && joint.Frame.Owner())
                            PublishCrossSummaryMoney(joint.Before.View.Projection,joint.Before.View.Missing,
                                joint.Before.View.Labels,joint.Before.Parent.Document.Totals,joint.Frame.Owner);
                    }
                    else if(!TryPaintAddressedSummaryDrafts(aggregate))RefreshSummaryMoneyDrafts(aggregate,discardPrevious:true);
                }
            }
            else if(outcome==PendingCellOutcome.Uncertain)
            {
                _summaryMoneyDrafts[displayKey]=early! with {Complete=false};
                RetireDependentQuantity();
                if(ReferenceEquals(aggregate,_summaryAggregateBaseline))
                {
                    if(reservation is not null)UpdateSummaryCombinedPrice(row,data);
                    if(joint is not null)
                    {
                        if(ReferenceEquals(joint.Frame.Prefix,joint.Before) && joint.Frame.Owner())
                            PublishCrossSummaryMoney(joint.Before.View.Projection,joint.Before.View.Missing,
                                joint.Before.View.Labels,joint.Before.Parent.Document.Totals,joint.Frame.Owner);
                    }
                    else RefreshSummaryMoneyDrafts(aggregate,discardPrevious:true);
                }
            }
            else if(joint is null)ScheduleSummaryDeferredFrame();
        }
        Action<PendingCellOutcome>? Begin()
        {
            if (!owns() || reservation is not null && !SummaryFinancialRootPaintCurrent(row,reservation.Previous)) return null;
            if (_scopedCellBurst is null) ClearSummarySalePreview(_summarySalePreviewOwner);
            if (!owns()) return null;
            var token=_summarySalePreviewOwner ??= new([]);
            var complete=field=="qty"
                ? BeginCostTabIdentityPreview(row,"qty",shown.QtyRaw,new(()=>shown))
                : row.BeginSalePricePreview(field switch {"price"=>shown.PriceUnitText,"work_cost"=>shown.WorkCostText,
                        "work_sell"=>shown.WorkSellText,_=>shown.CostUnitText},column,
                    marked:field switch {"price"=>shown.PriceMark,"work_cost"=>shown.WorkCostMark,
                        "work_sell"=>shown.WorkSellMark,_=>shown.CostMark},money:new(()=>shown));
            if (!owns() || !ReferenceEquals(token,_summarySalePreviewOwner)) { complete(PendingCellOutcome.Rejected); return null; }
            token.Cells.Add(complete);
            if((reservation is not null || field=="purchase_price") && _summaryAggregateBaseline is {} baseline &&
                ReferenceEquals(data,baseline.AmountSnapshot.Data) && owns())
            {
                // A provisional display key remains local; SQL creates the
                // real operation only after this synchronous paint returns.
                aggregate=baseline; displayKey=Guid.NewGuid();
                early=new(money,true,field is ("purchase_price" or "work_cost" or "work_sell"),PriceOwner:reservation is null?null:row,Inputs:[change],
                    RootReservation:reservation,RootCombined:reservation is null?null:combined,RootDisplay:reservation is null?null:combinedLabel);
                _addressedSummaryBefore.Add(early,native);
                _summaryMoneyDrafts.Add(displayKey,early);
                if(reservation is not null)
                {
                    UpdateSummaryCombinedPrice(row,data);
                    if(!owns() || !OwnDraft() || !ReferenceEquals(row.ShownMoney.Value,combinedLabel))
                    {
                        complete(PendingCellOutcome.Rejected);Settle(PendingCellOutcome.Rejected);return null;
                    }
                    if(joint is not null)
                    {
                        bool JointOwner()=>owns() && joint.Frame.Owner() && ReferenceEquals(joint.Frame.Prefix,joint.Before) &&
                            CrossSummaryHeaderCurrent(joint.Scope,SummaryGrid);
                        if(!PublishCrossSummaryMoney(joint.After.View.Projection,joint.After.View.Missing,joint.After.View.Labels,
                            joint.After.Parent.Document.Totals,JointOwner))
                        { complete(PendingCellOutcome.Rejected);Settle(PendingCellOutcome.Rejected);return null; }
                        StartupTrace.Mark("cross_financial_summary_joint_exact");
                        return outcome=>{try{complete(outcome);}finally{Settle(outcome);}};
                    }
                    if((field=="purchase_price" && reservation.Previous is null || field is ("work_cost" or "work_sell")) &&
                        TryPaintAddressedSummaryDrafts(baseline,amounts=>earlyAmounts=amounts))
                    {
                        paintedEarly=true;
                        StartupTrace.Mark("summary_addressed_group_immediate");
                    }
                    else if(reservation.Previous is not null)
                        RefreshSummaryMoneyDrafts(baseline,discardPrevious:true);
                    else if(field=="qty" && _summaryMode=="same" &&
                        _scopedCellBurst is {SummaryGroupLane:{CompanyBasis:not null} sameLane} sameBurst &&
                        sameLane.Reservations.Count>=3 && sameLane.Reservations.Count>sameBurst.Accepted.Count &&
                        sameLane.Reservations[0] is {Key.Mode:SqlCostGroupMode.Same,Field:"price",Prepared:not null} &&
                        ReferenceEquals(sameLane.Reservations[^1].FinancialReservation,reservation))
                        // Pure display only: the exact pending token already
                        // owns its row; never await its earlier SQL receipt here.
                        RefreshSummaryMoneyDrafts(baseline);
                    return outcome=>{try{complete(outcome);}finally{Settle(outcome);}};
                }
                var paintGeneration=_summaryDraftGeneration;
                if(!TryPaintAddressedSummaryDrafts(baseline))
                {
                    if(OwnDraft())_summaryMoneyDrafts.Remove(displayKey);
                    early=null;
                    // Normally the fast admission failed before any paint.
                    // A reentrant view replacement gets the regular recovery.
                    if((!owns() || paintGeneration!=_summaryDraftGeneration) && ReferenceEquals(baseline,_summaryAggregateBaseline))
                        RefreshSummaryMoneyDrafts(baseline,discardPrevious:true);
                }
                else StartupTrace.Mark("summary_addressed_group_immediate");
            }
            return outcome=>{try{complete(outcome);}finally{Settle(outcome);}};
        }
        return new(Begin, prepared =>
        {
            if(!owns() || prepared.Adapter is not SqlFinancialGraphCommand graph || !ownsCommand(graph) ||
                !prepared.Intent.Changes.Contains(change))return null;
            if(reservation is not null && OwnDraft() && aggregate is not null && ReferenceEquals(aggregate,_summaryAggregateBaseline))
            {
                var complete=SqlServerCostSummary.CompleteSummaryMoneyScope(prepared.Intent.Changes,money,out var fixedDocument);
                if(!complete || fixedDocument!=early!.FixedDocument)return null;
                var key=prepared.Intent.OperationId;
                var admitted=early! with {Inputs=prepared.Intent.Changes,RootWriter=fixedDocument?null:prepared,
                    // Preserve this very draft and its callback if the actual
                    // prepared scalar later lends its FIFO to a complete group.
                    DisplayWriter=prepared,MountedSlot=SummaryMountedAt(row,mountedSlot)?mountedSlot:-1,
                    FinishIdleRow=CaptureSummaryDisplayIdleRow(prepared,aggregate)};
                if(!_summaryMoneyDrafts.TryAdd(key,admitted))return null;
                _addressedSummaryBefore.Add(admitted,native);
                _summaryMoneyDrafts.Remove(displayKey);displayKey=key;early=admitted;
                if(joint is null && (!paintedEarly || _summaryMoneyDrafts.Values.Any(d=>!d.FixedDocument || !d.Complete)))
                    RefreshSummaryMoneyDrafts(aggregate);
                else if(joint is null && earlyAmounts is {} exactAmounts && data.DocumentTotals is {} contract)
                    CaptureCompanySummaryTotals(aggregate,exactAmounts,aggregate.AmountSnapshot.NoCost,contract);
                return null;
            }
            if(OwnDraft() && aggregate is not null && ReferenceEquals(aggregate,_summaryAggregateBaseline) &&
                prepared.Intent.Changes.Count==2 && prepared.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"formulas") && c.Expected.Equals(c.Desired)))
            {
                // Promote the exact same row image, not another calculation.
                var key=prepared.Intent.OperationId;
                var admitted=early! with {Inputs=prepared.Intent.Changes,FinishIdleRow=CaptureSummaryDisplayIdleRow(prepared,aggregate)};
                if(_summaryMoneyDrafts.TryAdd(key,admitted))
                {
                    _addressedSummaryBefore.Add(admitted,native);
                    _summaryMoneyDrafts.Remove(displayKey);displayKey=key;early=admitted;
                    return null; // original paint callback consumes this receipt
                }
            }
            if(OwnDraft())_summaryMoneyDrafts.Remove(displayKey);
            early=null;
            return WithSummaryAggregate(null,prepared,money);
        },joint is null?null:joint.Commit);
    }

    // Only the real BeginningEdit handler may retire this tab's unpublished ACK read.
    // The complete candidate was already captured against both native publications.
    private bool ContinueAddressedCostEdit(CostPurchaseEdit edit,object sender,DataGridBeginningEditEventArgs e,string mode)
    {
        if (!_refreshing && _reloadCancellation is null) return true;
        var grid=mode=="materials"?MaterialsGrid:SummaryGrid;
        return grid is not null && ReferenceEquals(sender,grid) &&
            ReferenceEquals(edit.Row,e.Row.Item) && ReferenceEquals(edit.Column,e.Column) &&
            ReferenceEquals(grid.ItemContainerGenerator.ItemFromContainer(e.Row),edit.Row) &&
            edit.Owner() && TryContinueScopedInputReadback(mode,edit.Id);
    }

    // Null means the independently admitted old editor handles this input (e.g. formula).
    // Stale or refused proof is never replaced with a fresh original on commit.
    private bool? EndCostPurchase(CostPurchaseEdit edit, DataGridCellEditEndingEventArgs e)
    {
        if (!ReferenceEquals(edit.Row,e.Row.Item) || !ReferenceEquals(edit.Column,e.Column) || !edit.Owner() ||
            GridEditInteraction.FindTextEditor(e.EditingElement) is not {} editor) return false;
        var input=editor.Text;
        if (input==edit.OpenText) return true;
        if (!edit.Proof.TryLiteral(edit.Parent.Original,input,out var price) || price is null) return null;
        if (edit.Project(price) is not {} paint) return false;
        return QueueCompanyRow(edit.Row,edit.Id,edit.Name,input,edit.Parent,edit.Proof,edit.Owner,paint.Begin,paint.Prepared);
    }
}
