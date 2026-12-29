using System.Collections.ObjectModel;
using GmcSmeta.Core;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;
using System.Runtime.CompilerServices;
using System.Windows.Controls;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private static SummaryGroupAccumulator AccumulateSummaryGroup(IEnumerable<SummaryRec> rows)
    {
        var amounts = new SummaryGroupAccumulator();
        foreach (var row in rows)
            amounts.Add(row.MCost, row.MSell, row.WCost, row.WSell,
                row.UCost, row.UPrice, row.UWcost, row.UWsell,
                row.UCostDiff, row.UPriceDiff, row.UWcostDiff, row.UWsellDiff,
                row.NoCost, row.NoPrice, row.NowCost, row.NowSell);
        return amounts;
    }
    private sealed record SummaryMoneyDraft(IReadOnlyDictionary<long, CostSummaryRow> Rows, bool Complete, bool FixedDocument, bool Text = false, Action? FinishIdleRow = null, SummaryRow? PriceOwner = null, IReadOnlyList<SqlWriteChange>? Inputs = null,
        Func<CancellationToken, IReadOnlyDictionary<long, CostSummaryRow>?>? TextRows = null, SqlWritePreparedCommand? RootWriter = null,
        SqlFinancialGraphCommand.FinancialRootSeries.Reservation? RootReservation = null,
        IReadOnlyDictionary<long,CostSummaryRow>? RootCombined = null, SummaryRow? RootDisplay = null, SummaryMoneyDraft? TextBase = null)
    {
        internal bool AwaitStandaloneGroup { get; init; }
        internal SqlWritePreparedCommand? DisplayWriter { get; init; }
        internal int MountedSlot { get; init; } = -1;
        internal Func<bool>? FilteredSystemDisplayCurrent { get; init; }
        internal (SqlPurchasePriceKeyCommand[] Writers,IReadOnlyDictionary<long,CostSummaryRow> Rows)? GroupCombined { get; init; }
        internal SummaryRow? GroupLabel {get;init;}
        internal Task<SharedSaleFrame?>? EstimateSale { get; set; }
    }
    private static SummaryMoneyDraft DeferredSummaryText(Func<CancellationToken, IReadOnlyDictionary<long, CostSummaryRow>?> resolve,
        IReadOnlyList<SqlWriteChange>? inputs = null) =>
        new(System.Collections.Frozen.FrozenDictionary<long, CostSummaryRow>.Empty, true, true, Text: true, Inputs: inputs, TextRows: resolve);

    // Each admitted burst member owns its own entry; a rejected/late reply may only remove that entry.
    private readonly Dictionary<Guid, SummaryMoneyDraft> _summaryMoneyDrafts = new();
    private readonly GridSearchRequestSlot _summaryMoneyRequest = new();
    private static readonly ConditionalWeakTable<SummaryRow, SummaryRow> SummaryAggregateLabels = new();
    private readonly HashSet<SummaryRow> _summaryPaintedGroups = new(ReferenceEqualityComparer.Instance);
    private SummaryProjection? _summaryAggregateBaseline;
    private SummaryFixedWorkFrame? _summaryFixedWorkFrame;
    private CostMissingPriceIndex? _summaryDisplayMissing;

    private List<SummaryRow>? _summaryConfirmedOrder;
    private bool _summaryReadOnlyShape;
    private GridViewportOffsets.KeyedView? _summaryPreFilterSelection;

    private long _summaryDraftGeneration;
    private Action? _summaryRetryFrame;
    private bool _summaryFramePosted;
    private int? _summaryDraftShown;

    // WPF's row transaction can end after CellEditEnding. Retry only on an actual
    // edit/receipt edge; the already-computed frame never polls, reads SQL or writes.
    internal void ScheduleSummaryDeferredFrame()
    {
        if (_summaryRetryFrame is null || _summaryFramePosted) return;
        _summaryFramePosted = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() =>
        {
            _summaryFramePosted = false;
            var apply = _summaryRetryFrame;
            _summaryRetryFrame = null;
            try { apply?.Invoke(); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }));
    }

    private Action? CaptureSummaryDisplayIdleRow(SqlWritePreparedCommand command, SummaryProjection baseline)
    {
        // The accepted FIFO record (not a prepared proposal or cell text) owns this
        // optional idle-row completion. Serial proposals have no such proof here.
        if (_scopedCellBurst is not { Running: true, CostTabOwner: not null } burst ||
            !burst.Accepted.Any(item => ReferenceEquals(item.Command, command))) return null;
        var grid = SummaryGrid;
        if (grid?.Items is not System.ComponentModel.IEditableCollectionView { IsEditingItem: true, IsAddingNew: false,
                CurrentEditItem: SummaryRow row } items || row.MemberIds is not [var id] ||
            grid.CurrentCell is not { IsValid: true, Column: { } col } cell || !ReferenceEquals(cell.Item, row)) return null;
        var field = ScopedSummaryIdentityTextField(SummaryColumnKey(col)) ?? ScopedSummaryNumericField(SummaryColumnKey(col));
        if (field is null || !command.Intent.Changes.Any(c => c.Target.Entity == SqlWriteEntity.Position &&
                c.Target.Id == id && c.Target.Field == field)) return null;
        var source = grid.ItemsSource;
        return () =>
        {
            bool Owns() => ReferenceEquals(burst, _scopedCellBurst) && burst.CostTabOwner() &&
                ReferenceEquals(baseline, _summaryAggregateBaseline) && _scopedSummaryInlineEdit is null &&
                !_detached && !_serverConflict && _scopedUnresolved is null && _saveError is null &&
                ReferenceEquals(grid, SummaryGrid) && ReferenceEquals(source, grid.ItemsSource) && grid.CurrentCell.Equals(cell) &&
                ReferenceEquals(grid.Items, items) && (!items.IsEditingItem || ReferenceEquals(items.CurrentEditItem, row)) &&
                GridEditInteraction.EditingCellContent(grid) is null;
            if (items.IsEditingItem && !items.IsAddingNew && Owns()) GridEditInteraction.FinishIdleRowEdit(grid, Owns);
        };
    }

    private bool TryShowSummaryMoneyShape(SummaryProjection result, bool fixedDocument,
        IReadOnlySet<long>? outsideFolded, Func<bool> current, out int shown)
    {
        shown = result.FoldedVisible ?? result.Shown;
        if (SummaryGrid.ItemsSource is not ObservableCollection<SummaryRow> source || !current() ||
            HasGridEdit(SummaryGrid) || GridEditInteraction.EditingCellContent(SummaryGrid) is not null) return false;
        var originals = _summaryConfirmedOrder ?? source.ToList();
        var order = SummaryRowSequence.PreviewOrder(originals, result.Rows, out var sameCohort);
        if (order is null || !sameCohort && !fixedDocument) return false;
        if (!sameCohort && _scopedCellBurst is { } burst)
        {
            // A hidden match still belongs to its folded group, never to the nonmatch tail.
            var pinned = SummaryRowSequence.RetainBurstOwners(originals, order, burst.Accepted.Select(c => c.Id),
                allowOutsideFilter: result.Filtered && _summaryMode == "kp" &&
                    (outsideFolded is not null || result.FoldedVisible is null && result.Rows.Count(r => r.IsPositionRow) == result.Shown),
                provenOutside: outsideFolded);
            if (pinned is null) return false;
            shown += pinned.Value;
        }
        if (source.SequenceEqual(order, ReferenceEqualityComparer.Instance)) return true;
        // A structural observer must not see money belonging to the previous shape.
        ClearSummaryAggregateLabels();
        if (!current() || HasGridEdit(SummaryGrid) || GridEditInteraction.EditingCellContent(SummaryGrid) is not null) return false;
        _summaryConfirmedOrder ??= originals;
        if (!sameCohort) _summaryPreFilterSelection ??= CaptureSummaryView(SummaryGrid);
        _summaryReadOnlyShape = !sameCohort;
        // Never patch raw values on confirmed rows. Reuse the normal selection, viewport
        // and virtualized-grid structural publisher, with original instances on matches.
        SummaryReplaceRows(order, continuePublication: sourceHeld => sourceHeld && current(), orderOnly: true);
        return current() && source.SequenceEqual(order, ReferenceEqualityComparer.Instance);
    }

    private void RestoreSummaryMoneyShape(Func<bool> current)
    {
        if (_summaryConfirmedOrder is not { } originals || !current() ||
            HasGridEdit(SummaryGrid) || GridEditInteraction.EditingCellContent(SummaryGrid) is not null) return;
        if (_summaryPreFilterSelection is { } before && _summaryPendingView is null)
        {
            // Recover a selection filtered away by this request, but never override
            // a user's later choice or move their scroll position back in time.
            var now = CaptureSummaryView(SummaryGrid);
            var remaining = SummaryGrid.Items.OfType<SummaryRow>().Select(SummarySelectionKey).ToHashSet();
            if (now.CurrentKey == (remaining.Contains(before.CurrentKey) ? before.CurrentKey : null) &&
                now.Cells.ToHashSet().SetEquals(before.Cells.Where(c => remaining.Contains(c.Key))))
                _summaryPendingView = now with { Cells = before.Cells, CurrentKey = before.CurrentKey, Column = before.Column };
        }
        SummaryReplaceRows(originals, continuePublication: sourceHeld => sourceHeld && current(), orderOnly: true);
        if (!current() || SummaryGrid.ItemsSource is not ObservableCollection<SummaryRow> source ||
            !source.SequenceEqual(originals, ReferenceEqualityComparer.Instance)) return;
        _summaryConfirmedOrder = null;
        _summaryPreFilterSelection = null;
        _summaryReadOnlyShape = false;
        _summaryDraftShown = null;
    }

    // Scalar labels are independent, but their monetary/group image must describe
    // the same accepted commands. Keep it detached from the editable row and from SQL.
    private readonly Dictionary<SummaryRow, IReadOnlyDictionary<long, CostSummaryRow>> _summaryCombinedPrices =
        new(ReferenceEqualityComparer.Instance);

    private Func<IReadOnlyDictionary<long, CostSummaryRow>?>? PrepareSummaryBurstPrice(ScopedSummaryInlineEdit edit, SqlWritePreparedCommand next)
    {
        var row = edit.Row;
        if (_scopedCellBurst is not { CostTabOwner: not null } burst || _costSummaryData is not { } data ||
            _summaryAggregateBaseline is not { } baseline || !ReferenceEquals(baseline.AmountSnapshot.Data, data) || row.MemberIds is not [var id] ||
            row.PositionId != id || row.Kind != "pos" || row.IsTransport || row.IsFact || row.HasKids ||
            row.SupplierGroupKey is not null) return null;
        var commands = burst.Accepted.Where(i => i.Id == id).Select(i => i.Command).Append(next).ToArray();
        bool HasDraft(SqlWritePreparedCommand command) =>
            _summaryMoneyDrafts.TryGetValue(command.Intent.OperationId, out var draft) && draft.Complete &&
            ReferenceEquals(row, draft.PriceOwner) && ReferenceEquals(draft.Inputs, command.Intent.Changes);
        if (!commands.SkipLast(1).All(HasDraft) ||
            SqlServerCostSummary.ComposeSummaryPriceInputs(SummaryDisplayLookup(data), id, commands.Select(c => c.Intent.Changes)) is not { } joint) return null;
        return () => ReferenceEquals(baseline, _summaryAggregateBaseline) && ScopedSummaryInlineAdmissionCurrent(edit) &&
            CostPricePaintCurrent(burst, "summary", id, commands) && commands.All(HasDraft) &&
            _summaryMoneyDrafts.Values.Count(d => ReferenceEquals(row, d.PriceOwner)) == commands.Length ? joint : null;
    }

    private static SummaryMoneyDraft? FinancialRootSummaryDraft(IReadOnlyCollection<SummaryMoneyDraft> drafts)
    {
        if(drafts.Count is <1 or >SqlWriteQueueMode.MaxPendingCommands || drafts.Any(d=>!d.Complete || d.RootReservation is null))return null;
        var heads=drafts.Where(d=>!drafts.Any(other=>ReferenceEquals(other.RootReservation?.Previous,d.RootReservation))).Take(2).ToArray();
        if(heads is not [var last] || last.RootReservation is not {} latest ||
            FinancialRootDisplayChain(latest) is not {} chain || chain.Length!=drafts.Count ||
            last.RootCombined?.GetValueOrDefault(latest.Position) is null || last.RootDisplay is null)return null;
        return chain.All(token=>drafts.Count(d=>ReferenceEquals(token,d.RootReservation))==1)?last:null;
    }

    // One-use display loan, never a native original or a stored draft. Both
    // consumers must still own the same exact accepted row, data and command.
    internal sealed record SummarySingleWorkDisplay(SummaryRow Owner,CostSummaryData Data,
        IReadOnlyDictionary<long,CostSummaryRow> Rows,CostSummaryRow Post,SqlWritePreparedCommand Writer,
        SummaryRow Display,Func<bool> Current)
    {
        internal SummaryRow? Reuse(SummaryRow owner,CostSummaryData data,
            IReadOnlyDictionary<long,CostSummaryRow> rows,CostSummaryRow post,SqlWritePreparedCommand? writer) =>
            ReferenceEquals(Owner,owner)&&ReferenceEquals(Data,data)&&ReferenceEquals(Rows,rows)&&
            ReferenceEquals(Post,post)&&ReferenceEquals(Writer,writer)&&Current()&&
            ReferenceEquals(owner.OwnMoney,Display)?Display:null;
    }

    internal static SummaryRow FullSummaryMoneyLabel(SummaryRow owner,CostSummaryRow native,
        HashSet<string> marked,decimal? rawCents)
    {
        var display=ToRec(native);
        display.OrdinarySaleCents=rawCents;
        return SummaryRowFromRec(display,marked,owner.IsOdd,owner.IsIndented);
    }

    private SummarySingleWorkDisplay? PrepareSingleSummaryWorkDisplay(ScopedCellBurst burst,ScopedSummaryInlineEdit edit,
        SqlWritePreparedCommand prepared,IReadOnlyDictionary<long,CostSummaryRow> rows,
        IReadOnlyList<SqlWritePreparedCommand> series)
    {
        var row=edit.Row;
        if(!OrdinaryEstimateMoneyOwner ||
            _summaryMode!="kp" || _summarySort!="kp" || _summaryMissingOn ||
            burst is not {CostTabOwner:not null,Arrival:null,SupersededOwnRead:null,CrossNotesJoined:false} ||
            edit.Data is not {} data || _summaryAggregateBaseline is not {} baseline ||
            !ReferenceEquals(baseline.AmountSnapshot.Data,data) ||
            row is not {Kind:"pos",IsTransport:false,IsFact:false,HasKids:false,SupplierGroupKey:null,MemberIds:[var id]} ||
            row.PositionId!=id || edit.MemberIds is not [var member] || member!=id ||
            ScopedSummaryNumericField(edit.Field) is not ("work_cost" or "work_sell") ||
            prepared.Adapter is not SqlPurchasePriceKeyCommand {RequiresOwnedSummaryWorkJournalProof:true,IsIndependentLiteralPrice:true} ||
            !IsDirectCostBurstScalarCommand(prepared,id,ScopedSummaryNumericField(edit.Field)!) ||
            series is not [var only] || !ReferenceEquals(only,prepared) ||
            rows.Count!=1 || !rows.TryGetValue(id,out var post) || post.Id!=id ||
            !post.ProcurementIdentityKnown || post.Fact || post.Kids || post.FactPrice is not null ||
            !SummaryWorkDisplayOwnerCurrent(row,ScopedSummaryNumericField(edit.Field)!,post) ||
            _summaryMoneyDrafts.Values.Any(d=>ReferenceEquals(d.PriceOwner,row)))return null;
        var grid=SummaryGrid;
        var source=grid.ItemsSource;
        var marks=SummaryMissingSelected().ToHashSet(StringComparer.Ordinal);
        bool Current()=>source is not null&&ReferenceEquals(grid,SummaryGrid)&&ReferenceEquals(source,grid.ItemsSource)&&
            ReferenceEquals(burst,_scopedCellBurst)&&ReferenceEquals(burst.Document,_estimate)&&
            ReferenceEquals(burst.Cursor,_scopedCursor)&&ReferenceEquals(data,_costSummaryData)&&
            ReferenceEquals(baseline,_summaryAggregateBaseline)&&ScopedSummaryInlineAdmissionCurrent(edit)&&
            OrdinaryEstimateMoneyOwner&&SummaryWorkDisplayOwnerCurrent(row,ScopedSummaryNumericField(edit.Field)!,post)&&
            !_summaryMissingOn&&_summaryMode=="kp"&&_summarySort=="kp"&&
            marks.SetEquals(SummaryMissingSelected())&&burst.Accepted.Count(a=>a.Id==id)==1&&
            burst.Accepted.Any(a=>a.Id==id&&ReferenceEquals(a.Command,prepared));
        if(!Current())return null;
        var raw=SummaryDisplayRawCents(data,id,post,series,out var required);
        if(required&&raw is null)return null;
        using var mapped=GridEditInteraction.MeasureInputPhase(SummaryGrid,"summary_single_work_map");
        var display=FullSummaryMoneyLabel(row,post,SummaryMoneyDisplay.ActiveMarkKinds(_summaryMissingOn,marks),raw);
        return new(row,data,rows,post,prepared,display,Current);
    }

    private void UpdateSummaryCombinedPrice(SummaryRow owner, CostSummaryData data,
        Func<IReadOnlyDictionary<long, CostSummaryRow>?>? preparedPaint = null,SummarySingleWorkDisplay? sharedDisplay=null)
    {
        var drafts = _summaryMoneyDrafts.Values.Where(d => ReferenceEquals(owner, d.PriceOwner)).ToArray();
        var id = owner.PositionId;
        if(drafts.Any(d=>d.RootReservation is not null))
        {
            // The common reservation prefix already supplied the canonical
            // combined row before SQL. Do not recalculate or count it twice.
            if(FinancialRootSummaryDraft(drafts) is {} latest)
            {
                if(drafts.Length>1)_summaryCombinedPrices[owner]=latest.RootCombined!;
                else _summaryCombinedPrices.Remove(owner);
                owner.SetBurstPriceMoney(latest.RootDisplay);
            }
            else
            {
                _summaryCombinedPrices.Remove(owner);
                owner.SetBurstPriceMoney(owner); // missing/unknown predecessor: authoritative readback only
            }
            return;
        }
        CostSummaryRow? native;
        if (drafts.Length > 1 && drafts.All(d => d.Complete && d.Inputs is not null) &&
            (preparedPaint is null ? SqlServerCostSummary.ComposeSummaryPriceInputs(SummaryDisplayLookup(data), id, drafts.Select(d => d.Inputs!)) : preparedPaint()) is { } joint)
        {
            _summaryCombinedPrices[owner] = joint;
            native = joint[id];
        }
        else
        {
            _summaryCombinedPrices.Remove(owner);
            native = drafts is [{ Complete: true } one] ? one.Rows.GetValueOrDefault(id) : null;
        }
        // Do not fall through to the first scalar’s money as if it represented an
        // invalid/incomplete multi-price series. Native business fields on owner are untouched.
        if(native is null){owner.SetBurstPriceMoney(drafts.Length>0?owner:null);return;}
        if(sharedDisplay is not null && drafts is [{Complete:true,FixedDocument:true,Text:false,RootReservation:null,TextBase:null} sharedDraft] &&
            ReferenceEquals(sharedDraft.Inputs,sharedDisplay.Writer.Intent.Changes) &&
            sharedDisplay.Reuse(owner,data,sharedDraft.Rows,native,sharedDraft.DisplayWriter) is {} display)
        {
            using var reused=GridEditInteraction.MeasureInputPhase(SummaryGrid,"summary_single_work_reuse");
            owner.SetBurstPriceMoney(display);
            return;
        }
        var writers=SummaryDraftWriters(drafts);
        var raw=SummaryDisplayRawCents(data,id,native,writers,out var required);
        if(required && raw is null){owner.SetBurstPriceMoney(owner);return;}
        using var mapped=GridEditInteraction.MeasureInputPhase(SummaryGrid,"summary_combined_money_map");
        owner.SetBurstPriceMoney(FullSummaryMoneyLabel(owner,native,
            SummaryMoneyDisplay.ActiveMarkKinds(_summaryMissingOn,SummaryMissingSelected()),raw));
    }

    // A warm KP prefix owns the first quantity/price but not a Summary draft.
    // Include that actual command when verifying the joint native FLOAT sale;
    // checking the successor alone would hide 3 × 12 behind the old 3 × 10.
    private SqlWritePreparedCommand[] SummaryDraftWriters(SummaryMoneyDraft[] drafts)
    {
        // Preserve the standalone typed root's existing raw-preview path.
        // Its actual command is retained for later exact group promotion,
        // not an additional standalone price calculation.
        var groupLane=_scopedCellBurst?.SummaryGroupLane is not null;
        var writers=drafts.Where(d=>d.RootReservation is null || groupLane).Select(d=>d.DisplayWriter).OfType<SqlWritePreparedCommand>();
        if (_scopedCellBurst is {Arrival:WarmSummaryRoot warm} burst &&
            ExactOpposingPrefix(burst) && ReferenceEquals(burst.Accepted[0],warm.First) &&
            PendingOrConfirmedPrice(warm.First) && drafts.Any(d=>ReferenceEquals(d.DisplayWriter,burst.Accepted[1].Command)))
            writers=writers.Prepend(warm.First.Command);
        return writers.ToArray();
    }

    private static SummaryMoneyDraft PrepareSummaryMoneyDraft(SqlWritePreparedCommand prepared,
        IReadOnlyDictionary<long, CostSummaryRow> rows, SummaryRow? priceOwner = null)
    {
        var linked=prepared.Adapter is SqlFinancialGraphCommand graph && ReferenceEquals(prepared.Intent,graph.Intent)
            ? graph.LinkedParentChanges(rows.Keys.ToArray()):null;
        var complete = SqlServerCostSummary.CompleteSummaryMoneyScope((IReadOnlyList<SqlWriteChange>?)linked??prepared.Intent.Changes, rows, out var fixedDocument);
        var writer = complete && !fixedDocument && (rows.Count == 1 || linked is not null) &&
            prepared.Adapter is (SqlPurchasePriceKeyCommand or SqlFinancialGraphCommand) ? prepared : null;
        return new SummaryMoneyDraft(rows,complete,fixedDocument,PriceOwner:priceOwner,Inputs:prepared.Intent.Changes,RootWriter:writer);
    }

    private Action<PendingCellOutcome>? WithSummaryAggregate(Action<PendingCellOutcome>? cell,
        SqlWritePreparedCommand prepared, IReadOnlyDictionary<long, CostSummaryRow>? rows, SummaryRow? priceOwner = null,
        Func<IReadOnlyDictionary<long, CostSummaryRow>?>? preparedPaint = null,bool deferRefresh=false,SummarySingleWorkDisplay? sharedDisplay=null,int mountedSlot=-1)
    {
        rows ??= new Dictionary<long, CostSummaryRow>();
        var draft=PrepareSummaryMoneyDraft(prepared,rows,priceOwner) with {MountedSlot=mountedSlot};
        if(draft.Complete && rows.Count==1 && _costSummaryData is {} data &&
            _scopedCellBurst is {SupersededOwnRead:{Mode:"summary",Count:1},Accepted:[var text,var number]} mixed &&
            text.Id==number.Id && ReferenceEquals(number.Command,prepared) && OwnCellReceipt(mixed,text) &&
            text.Command.Adapter is SqlEstimateIdentityCommand identity && _scopedEstimateIdentity is {} source &&
            MixedRootNumber("summary",number.Id,number.Field) is {} prior &&
            SqlEstimateIdentityCommand.CanFollowConfirmedTextWithNumber(text.Command,prepared,source,text.Completion.Result.ScopedResult,prior) &&
            ConfirmedSummaryTextDraft(text) is {} label && rows.TryGetValue(number.Id,out var numeric))
        {
            // Same canonical numeric image as an ordinary edit; apply just its
            // own confirmed same-kind label for the shared summary row image.
            var numericImage=data with {Rows=[numeric]};
            draft=draft with {TextBase=label,TextRows=token=>SqlServerCostSummary.PreparedSummaryTextRows(
                numericImage,text.Command.Intent.Changes,identity,token:token)};
        }
        return WithSummaryDraft(cell,prepared,draft,preparedPaint,deferRefresh,sharedDisplay);
    }

    private SummaryMoneyDraft? ConfirmedSummaryTextDraft(ScopedCellInput input) =>
        _summaryAggregateBaseline is {} baseline && ReferenceEquals(baseline.AmountSnapshot.Data,_costSummaryData) &&
        _summaryMoneyDrafts.TryGetValue(input.Command.Intent.OperationId,out var draft) &&
        draft is {Complete:true,Text:true,TextRows:not null,TextBase:null} ? draft:null;

    private SummaryMoneyDraft? ConfirmedSummaryNumberDraft(ScopedCellInput input) =>
        _summaryAggregateBaseline is {} baseline && ReferenceEquals(baseline.AmountSnapshot.Data,_costSummaryData) &&
        _summaryMoneyDrafts.TryGetValue(input.Command.Intent.OperationId,out var draft) && draft is {Complete:true,Text:false,Rows.Count:1} &&
        draft.Rows.ContainsKey(input.Id) && ReferenceEquals(draft.Inputs,input.Command.Intent.Changes) ? draft:null;

    private Action<PendingCellOutcome>? WithSummaryText(Action<PendingCellOutcome>? cell, SqlWritePreparedCommand prepared)
    {
        if (_costSummaryData is not { } data) return cell;
        var identity = prepared.Adapter as SqlEstimateIdentityCommand;
        SqlServerCostSummary.SummarySupplierWitness? vacant = null;
        SqlScopedNumericCell? workQuantity = null;
        SqlFinancialGraphOriginal? company = null;
        if (identity is { IsCostTabRootText: true } && prepared.Intent.Changes is [{ Target.Id: var position }] &&
            _scopedCellBurst is { Running: true, CostTabOwner: not null } burst &&
            burst.Accepted.Any(c => ReferenceEquals(c.Command, prepared)))
        {
            if (SummarySupplierSelectionDocument)
            {
                vacant = _scopedSummarySuppliers?.GetValueOrDefault(position);
                workQuantity = _scopedSummaryNumbers?.Numbers.GetValueOrDefault((position, "qty"));
            }
            else if (identity.RequiresCompanyCostTabLeaf && FinancialBasisCurrent(_scopedSummaryFinancial,_scopedSummaryCursor))
                company = _scopedSummaryFinancial!.Original;
        }
        if(identity is not null && _scopedCellBurst is {SupersededOwnRead:{Mode:"summary",Count:1},Accepted:[var number,var text]} mixed &&
            number.Id==text.Id && ReferenceEquals(text.Command,prepared) && OwnCellReceipt(mixed,number) &&
            _scopedEstimateIdentity is {} source && MixedRootNumber("summary",number.Id,number.Field) is {} prior &&
            SqlEstimateIdentityCommand.CanFollowConfirmedNumberWithText(number.Command,prepared,source,number.Completion.Result.ScopedResult,prior) &&
            ConfirmedSummaryNumberDraft(number) is {} money)
        {
            // The first draft already calculated this native row's money.
            // Apply the canonical text projection to that row only, never
            // overlay two competing full postimages or recalculate the amount.
            var numericImage=data with {Rows=[money.Rows[number.Id]]};
            return WithSummaryDraft(cell,prepared,DeferredSummaryText(token=>SqlServerCostSummary.PreparedSummaryTextRows(
                numericImage,prepared.Intent.Changes,identity,token:token),inputs:[]) with {TextBase=money});
        }
        // The label is already painted. Resolve even an unindexed snapshot on the projection
        // worker; the next independent editor need not wait for a scan or for the SQL receipt.
        return WithSummaryDraft(cell, prepared, DeferredSummaryText(token => SqlServerCostSummary.PreparedSummaryTextRows(
            data, prepared.Intent.Changes, identity, vacant, token, workQuantity,company), inputs: []));
    }

    private Action<PendingCellOutcome>? WithSummaryDraft(Action<PendingCellOutcome>? cell,
        SqlWritePreparedCommand prepared, SummaryMoneyDraft draft, Func<IReadOnlyDictionary<long, CostSummaryRow>?>? preparedPaint = null,bool deferRefresh=false,
        SummarySingleWorkDisplay? sharedDisplay=null,ScopedSummaryInlineEdit? groupEdit=null)
    {
        using var timing=GridEditInteraction.MeasureInputPhase(SummaryGrid,"summary_draft_publish");
        if (_summaryAggregateBaseline is not { } baseline || !ReferenceEquals(baseline.AmountSnapshot.Data, _costSummaryData)) return cell;
        var id = prepared.Intent.OperationId;
        // This draft is produced by displayAccepted, immediately before the
        // actual admitted callback receives its FIFO task. Start its existing
        // worker exactly once there, rather than computing a second group frame.
        var awaitingStandalone=cell is not null && _scopedCellBurst is null && _scopedWritePending &&
            _visibleEstimateMode=="summary" && StandaloneSummaryGroupWriter(prepared);
        // A search-only partial system already owns its selected and full native
        // membership in this exact command. Retain the mounted edit/filter only
        // for leaf labels only. The group lane separately proves admission.
        Func<bool>? filteredCurrent=null;
        if((awaitingStandalone || _scopedCellBurst is {SummaryGroupLane:{ } lane} && lane.Owner()) &&
            groupEdit is {Unfiltered:false,Mode:"kp",Selector:{Kind:"system",SystemId:>0,
            SupplierGroup:null,SupplierMixed:false,IsWork:false,IsFact:false,HasKids:false,IsTransport:false}} edit &&
            _summarySort=="kp" && !_summaryMissingOn && _summarySelectedSystems.Count==0 && !string.IsNullOrWhiteSpace(SummarySearch.Text) &&
            OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && ScopedSummaryInlineAdmissionCurrent(edit) &&
            prepared.Adapter is SqlPurchasePriceKeyCommand group &&
            (group.MatchesOwnedFilteredSummarySystemWorkGroup(edit.Selector.SystemId,edit.MemberIds) ||
                _scopedCellBurst is {SummaryGroupLane:not null} && group.IsOwnedSummarySystemWorkGroup &&
                group.OwnedSummarySystemWorkId==edit.Selector.SystemId && group.MatchesOwnedGroupComposition(edit.MemberIds)))
        {
            var options=CaptureSummaryProjectionOptions();var rows=SummaryGrid.ItemsSource;var filter=_summaryTransportFilterVersion;
            filteredCurrent=()=>OrdinaryEstimateMoneyOwner && _doc.CompanyId is null && filter==_summaryTransportFilterVersion &&
                ReferenceEquals(rows,SummaryGrid.ItemsSource) && ScopedSummaryInlineAdmissionCurrent(edit) &&
                SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(),options);
        }
        var slot=draft.PriceOwner is {} leaf ? SummaryMountedAt(leaf,draft.MountedSlot)?draft.MountedSlot :
            SummaryMountedAt(leaf,_summaryLastMountedSlot)?_summaryLastMountedSlot:-1 : -1;
        if (!_summaryMoneyDrafts.TryAdd(id, draft with { FinishIdleRow = CaptureSummaryDisplayIdleRow(prepared, baseline),AwaitStandaloneGroup=awaitingStandalone,DisplayWriter=prepared,FilteredSystemDisplayCurrent=filteredCurrent,MountedSlot=slot })) return cell;
        if (draft.PriceOwner is { } priceOwner) UpdateSummaryCombinedPrice(priceOwner, baseline.AmountSnapshot.Data, preparedPaint,sharedDisplay);
        if(!deferRefresh && !awaitingStandalone) RefreshSummaryMoneyDrafts(baseline);
        return outcome =>
        {
            try { cell?.Invoke(outcome); }
            finally
            {
                // Publication/revoke drops the whole batch. Unknown commit stays provisional; never replay.
                if (outcome == PendingCellOutcome.Rejected && _summaryMoneyDrafts.Remove(id) &&
                    ReferenceEquals(baseline, _summaryAggregateBaseline))
                {
                    if (draft.PriceOwner is { } owner) UpdateSummaryCombinedPrice(owner, baseline.AmountSnapshot.Data);
                    RefreshSummaryMoneyDrafts(baseline, discardPrevious: true);
                }
                else if (outcome == PendingCellOutcome.Uncertain && _summaryMoneyDrafts.TryGetValue(id, out var uncertain) &&
                    ReferenceEquals(baseline, _summaryAggregateBaseline))
                {
                    _summaryMoneyDrafts[id] = uncertain with { Complete = false };
                    if (uncertain.PriceOwner is { } owner) UpdateSummaryCombinedPrice(owner, baseline.AmountSnapshot.Data);
                    RefreshSummaryMoneyDrafts(baseline, discardPrevious: true);
                }
                else ScheduleSummaryDeferredFrame();
            }
        };
    }

    // The existing sparse purchase and linked/company Summary paths own
    // the same mounted labels. Replace an affected label once, instead of
    // clearing it to the old confirmed amount and immediately notifying it
    // again. Keep the new reference even when its visible fields are equal:
    // exact cross-tab paint witnesses compare the reference, not the text.
    internal static bool PublishSummaryAggregateLabels(ConditionalWeakTable<SummaryRow,SummaryRow> cache,
        ICollection<SummaryRow> painted,IReadOnlyDictionary<SummaryRow,SummaryRow> labels,Func<bool> current,
        Func<SummaryRow,bool>? mounted=null)
    {
        if(!current())return false;
        foreach(var old in painted.ToArray())
        {
            if(!current())return false;
            if(labels.ContainsKey(old))continue;
            if(painted is List<SummaryRow> list)list.RemoveAll(p=>ReferenceEquals(p,old));
            else painted.Remove(old);
            cache.Remove(old);
            old.NotifyAggregateMoney();
        }
        foreach(var (row,label) in labels)
        {
            if(!current() || mounted?.Invoke(row)==false)return false;
            ReplaceSummaryAggregateLabel(cache,painted,row,label);
        }
        return current();
    }

    private static void ReplaceSummaryAggregateLabel(ConditionalWeakTable<SummaryRow,SummaryRow> cache,
        ICollection<SummaryRow> painted,SummaryRow row,SummaryRow label)
    {
        cache.TryGetValue(row,out var previous);
        // A system edit may publish thousands of mounted physical leaf labels.
        // The live reference set tracks each one without a growing linear walk.
        if(painted is HashSet<SummaryRow> set)set.Add(row);
        else if(!painted.Any(p=>ReferenceEquals(p,row)))painted.Add(row);
        if(ReferenceEquals(previous,label))return;
        cache.Remove(row);
        cache.Add(row,label);
        // The same exact projected amounts may arrive first through the
        // sparse editor and then through its background worker. Detached
        // headers have separately cloned MemberIds; reference/record
        // equality does not describe the money actually bound by XAML.
        if(row.IsTotalRow || row.IsSystemHeader && row.SupplierGroupKey is null)
        {
            if(previous is null || !SameAggregateMoneyValues(previous,label))row.NotifyAggregateMoney();
        }
        else if(previous!=label)row.NotifyAggregateMoney();
    }

    // These are exactly the source fields read by ShownMoney's XAML bindings
    // and PreviewTotal{Cost,Sell}Text. Legacy margin text AND all three sign
    // flags derive from raw decimals; do not compare rounded text in their place.
    // The mounted identity, editor originals, and aggregate label references
    // remain untouched by this display comparison.
    private static bool SameAggregateMoneyValues(SummaryRow before,SummaryRow after)=>
        before.MCostText==after.MCostText && before.MSellText==after.MSellText &&
        before.WCostText==after.WCostText && before.WSellText==after.WSellText &&
        before.TotalCostText==after.TotalCostText && before.TotalSellText==after.TotalSellText &&
        before.MatMarginText==after.MatMarginText && before.WorkMarginText==after.WorkMarginText &&
        before.MatMarginNeg==after.MatMarginNeg && before.WorkMarginNeg==after.WorkMarginNeg &&
        before.MatLegacyMargin==after.MatLegacyMargin && before.WorkLegacyMargin==after.WorkLegacyMargin;

    // A group-work leaf label must describe exactly the mounted ordinary
    // physical row, not a merged selector or a newly substituted editor.
    private static bool GroupWorkLeaf(SummaryRow row) =>
        row is {Kind:"pos",PositionId:>0,SystemId:>0,MemberIds:[var id],
            HasKids:false,IsTransport:false,SupplierGroupKey:null} &&
        row.PositionId==id;

    // The projected rows are detached. Join only their affected aggregate labels,
    // or the explicitly proven group-work leaves, to the mounted rows after
    // sorting/filtering; never bind worker rows to editors.
    internal static bool PublishProjectedSummaryGroups(System.Windows.Controls.DataGrid grid,
        ICollection<SummaryRow> painted, IReadOnlyDictionary<string, SummaryRow>? groups, bool showTotal, Func<bool> current,
        IReadOnlySet<long>? groupWorkLeaves=null,IReadOnlyDictionary<SummaryRow,SummaryRow>? heldLabels=null)
    {
        if (!current()) return false;
        var labels = new Dictionary<SummaryRow, SummaryRow>(ReferenceEqualityComparer.Instance);
        var slots = new Dictionary<SummaryRow, int>(ReferenceEqualityComparer.Instance);
        if (groups is { Count: > 0 })
            for (int i = 0; i < grid.Items.Count; i++)
            {
                if (grid.Items[i] is not SummaryRow row) continue;
                if(heldLabels?.TryGetValue(row,out var held)==true)
                {
                    labels[row]=held;slots[row]=i;continue;
                }
                var groupLeaf=groupWorkLeaves?.Contains(row.PositionId)==true && GroupWorkLeaf(row);
                if (!(row.IsSystemHeader || row.IsMerged || row.IsTotalRow && showTotal || groupLeaf) ||
                    !groups.TryGetValue(SummaryRowSequence.Identity(row), out var label)) continue;
                if(groupLeaf && (!GroupWorkLeaf(label) || label.PositionId!=row.PositionId ||
                    label.SystemId!=row.SystemId || label.Name!=row.Name || label.Unit!=row.Unit))continue;
                labels[row] = label;
                slots[row] = i;
            }
        return PublishSummaryAggregateLabels(SummaryAggregateLabels, painted, labels, current,
            row => slots[row] < grid.Items.Count && ReferenceEquals(grid.Items[slots[row]], row));
    }

    // Same-name groups already own their mounted slots in the exact accepted
    // FIFO. Avoid rebuilding every other row's member-ID key on the dispatcher.
    // Fall back to the usual publisher unless ALL worker labels (including
    // earlier queued groups and the footer) match this unchanged mounted shape.
    private bool? PublishExactSameSummaryGroups(DataGrid grid,ScopedCellBurst burst,
        IReadOnlyDictionary<string,SummaryRow>? groups,bool showTotal,Func<bool> current,IReadOnlySet<long>? groupWorkLeaves)
    {
        if(burst.SummaryGroupLane is not {} lane || groups is not {Count:>0} || !current())return null;
        var labels=new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance);
        var slots=new Dictionary<SummaryRow,int>(ReferenceEqualityComparer.Instance);
        var matched=new HashSet<string>(StringComparer.Ordinal);
        foreach(var reservation in lane.Reservations.Take(burst.Accepted.Count))
        {
            var slot=reservation.SummarySlot;
            if(reservation.Key?.Mode!=SqlCostGroupMode.Same || reservation.Row is not SummaryRow row ||
                slot<0 || slot>=grid.Items.Count || !ReferenceEquals(grid.Items[slot],row) ||
                !reservation.MemberIds.AsSpan().SequenceEqual(row.MemberIds) ||
                SummaryGroupKey(row,"same")!=reservation.Key)return null;
            var key=SummaryRowSequence.Identity(row);
            if(!groups.TryGetValue(key,out var label))return null;
            if(!row.IsMerged && !(groupWorkLeaves?.Contains(row.PositionId)==true && GroupWorkLeaf(row) &&
                GroupWorkLeaf(label) && label.PositionId==row.PositionId && label.SystemId==row.SystemId &&
                label.Name==row.Name && label.Unit==row.Unit))return null;
            if(!matched.Add(key))
            {
                if(!labels.ContainsKey(row))return null;
            }
            labels[row]=label;
            slots[row]=slot;
        }
        var totalSlot=grid.Items.Count-1;
        if(totalSlot<0 || grid.Items[totalSlot] is not SummaryRow {IsTotalRow:true} total)return null;
        var totalKey=SummaryRowSequence.Identity(total);
        if(!groups.TryGetValue(totalKey,out var totalLabel) || !matched.Add(totalKey) || matched.Count!=groups.Count)return null;
        if(showTotal) { labels[total]=totalLabel;slots[total]=totalSlot; }
        return PublishSummaryAggregateLabels(SummaryAggregateLabels,_summaryPaintedGroups,labels,current,
            row=>slots[row]<grid.Items.Count && ReferenceEquals(grid.Items[slots[row]],row));
    }

    // Complete, unfiltered KP document order already owns the actual header,
    // footer and ordinary leaf references. Join only the worker's affected
    // labels through that published index; do not scan the virtualized grid.
    // A changed/missing slot or unexpected worker label keeps the old route.
    private bool? PublishExactKpSummaryGroups(DataGrid grid,SummaryProjection baseline,
        IReadOnlyDictionary<string,SummaryRow>? groups,bool showTotal,Func<bool> current,IReadOnlySet<long>? groupWorkLeaves)
    {
        if(!current() || !ScopedSummaryUnfiltered || _summaryMode!="kp" || _summarySort!="kp" ||
            grid.Items.SortDescriptions.Count!=0 || grid.Items.GroupDescriptions?.Count is >0 || grid.Items.Filter is not null ||
            groups is not {Count:>0} || _summaryPublishedKpGroups is not {} published ||
            MountedSummaryHeaders(baseline,grid,published,_summaryViewRestoreGeneration,allowBuild:false) is not {} index ||
            index.Rows.AggregateSlots is not {} slots)return null;
        bool Owner()=>current() && ReferenceEquals(index,MountedSummaryHeaders(baseline,grid,published,
            _summaryViewRestoreGeneration,allowBuild:false));
        bool Mounted(SummaryRow row)=>slots.TryGetValue(row,out var slot) && (uint)slot<(uint)grid.Items.Count &&
            ReferenceEquals(grid.Items[slot],row);
        if(PrepareIndexedKpSummaryLabels(index.Rows,groups,showTotal,groupWorkLeaves,Mounted) is not {} labels || !Owner())return null;
        return PublishSummaryAggregateLabels(SummaryAggregateLabels,_summaryPaintedGroups,labels,Owner,Mounted);
    }

    internal static IReadOnlyDictionary<SummaryRow,SummaryRow>? PrepareIndexedKpSummaryLabels(AddressedSummaryHeaderRefs index,
        IReadOnlyDictionary<string,SummaryRow> groups,bool showTotal,IReadOnlySet<long>? groupWorkLeaves,Func<SummaryRow,bool> mounted)
    {
        var labels=new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance);
        bool total=false;
        foreach(var (key,label) in groups)
        {
            SummaryRow? live;
            if(label.IsTotalRow)
            {
                if(total)return null;
                total=true;live=index.Total;
                if(!live.IsTotalRow)return null;
            }
            else if(label.IsSystemHeader && label.SupplierGroupKey is null)
            {
                live=index.Systems.GetValueOrDefault(label.SystemId);
                if(live is not {IsSystemHeader:true,SupplierGroupKey:null} || live.SystemId!=label.SystemId)return null;
            }
            else if(GroupWorkLeaf(label) && groupWorkLeaves?.Contains(label.PositionId)==true)
            {
                live=index.Positions.GetValueOrDefault(label.PositionId);
                if(live is null || !GroupWorkLeaf(live) || live.PositionId!=label.PositionId || live.SystemId!=label.SystemId ||
                    live.Name!=label.Name || live.Unit!=label.Unit)return null;
            }
            else return null;
            // The worker already keyed the detached label. Prove matching
            // identity fields and exact member order, then generate only the
            // corresponding mounted key (never keys for unrelated rows).
            if(!mounted(live) || live.Kind!=label.Kind || live.SystemId!=label.SystemId || live.SupplierGroupKey!=label.SupplierGroupKey ||
                !live.MemberIds.AsSpan().SequenceEqual(label.MemberIds) || live.MemberIds.Length==0 && live.Name!=label.Name ||
                SummaryRowSequence.Identity(live)!=key)return null;
            if((!label.IsTotalRow || showTotal) && !labels.TryAdd(live,label))return null;
        }
        return total?labels:null;
    }

    private void ClearSummaryAggregateLabels()
    {
        // Detach first, so a reentrant publication cannot clear a later set of labels.
        var painted = _summaryPaintedGroups.ToArray();
        _summaryPaintedGroups.Clear();
        foreach (var row in painted) SummaryAggregateLabels.Remove(row);
        _summaryDisplayMissing = null;
        foreach (var row in painted) row.NotifyAggregateMoney();
    }

    private void ResetSummaryMoneyDrafts()
    {
        ++_summaryDraftGeneration;
        _summaryRetryFrame = null;
        _summaryDraftShown = null;
        _summaryMoneyRequest.Cancel();
        var owners = _summaryMoneyDrafts.Values.Select(d => d.PriceOwner).OfType<SummaryRow>().ToArray();
        _summaryMoneyDrafts.Clear();
        _summaryCombinedPrices.Clear();
        _summaryAggregateBaseline = null;
        _summaryFixedWorkFrame = null;
        _ordinaryWorkFrame = null;
        foreach (var owner in owners) owner.SetBurstPriceMoney(null);
        _summaryConfirmedOrder = null;
        _summaryPreFilterSelection = null;
        ClearSummaryAggregateLabels();
    }

    private bool PaintSummaryTileValues(SummaryProjection result, CostMissingPriceIndex missing, int? matches = null,
        Func<bool>? publicationCurrent = null,ContractTotals? provisionalContract=null)
    {
        return SummaryFillTiles(result.MCost, result.MSell, result.WCost, result.WSell, result.AmountSnapshot.Data,
            result.Amounts, result.Filtered, missing.CountAny(CostMissingPrice.MaterialCost),
            _summaryDraftShown ?? result.FoldedVisible ?? result.Shown, result.AmountSnapshot.Data.Rows.Count,
            matches ?? (result.FoldedVisible.HasValue ? result.Shown : null), publicationCurrent,provisionalContract);
    }

    private void PaintSummaryContractPreview(ContractTotals contract,Func<bool>? publicationCurrent=null)
    {
        if(publicationCurrent?.Invoke()==false || SummaryView is not {} panel) return;
        panel.SummaryTileSellDetail.Text=$"К оплате: {Money.Format(contract.Total)} · предварительно";
        if(publicationCurrent?.Invoke()==false)return;
        panel.SummaryTileSell.ToolTip=$"Предварительно до сверки: к оплате {Money.Format(contract.Total)} ₽, " +
            $"НДС {Money.Format(contract.Vat)} ₽, скидка {Money.Format(contract.DiscountAmount)} ₽, СМР {Money.Format(contract.Smr)} ₽.";
    }

    private void ShowSummaryMissingCaption() => SummaryUpdateMissingCounts(SummaryMissingSelected().Aggregate(
        CostMissingPrice.None, (mask, key) => mask | SummaryFlag(key)));

    // The company reservation path and ordinary addressed work rates use the same
    // certified row/system/document delta. Its native source never becomes a writer.
    private CrossSummarySparse? AdvanceFixedSummaryWork(SummaryProjection baseline,CostSummaryAmounts.Snapshot seed,
        CostMissingPriceIndex missing,DataGrid grid,SummaryProjectionOptions options,Dictionary<long,CrossSummaryHeader> scopes,
        CrossSummarySparse? candidate,SummaryRow row,long id,CostSummaryRow post,bool allowWorkRow=false,long? filteredWorkSystem=null)
    {
        if(!scopes.TryGetValue(row.SystemId,out var scope))
        {
            if(CaptureCrossSummaryHeader(row,options) is not {Delta:not null} captured)return null;
            scopes.Add(row.SystemId,scope=captured);
        }
        if(!CrossSummaryHeaderCurrent(scope,grid))return null;
        var projection=candidate?.Projection ?? (baseline with {AmountSnapshot=seed});
        var data=projection.AmountSnapshot.Data;
        if(!CostRowPreview.TryGetUniqueById(data.Rows,id,SqlServerCostSummary.PreviewRowId,out var original) ||
            original is null || original.SystemId!=post.SystemId || (allowWorkRow ? original.Work!=post.Work : original.Work) || original.Kids || original.Fact ||
            original.Qty!=post.Qty || original.UPrice!=post.UPrice || original.Plan!=post.Plan ||
            original.MCost!=post.MCost || original.MSell!=post.MSell || original.Supplier!=post.Supplier)
            return null;
        var next=data with {Rows=CostRowPreview.MapSelectedById(data.Rows,new HashSet<long>{id},
            SqlServerCostSummary.PreviewRowId,_=>post),Origin=null};
        if(PrepareCrossSummarySparse(projection,next,scope,candidate?.Labels,candidate?.Missing??missing,
            candidate?.Deltas,default,filteredWorkSystem) is not {} advanced)return null;
        return advanced;
    }

    private sealed record OrdinaryWorkFrame(ScopedCellBurst Burst,SummaryProjection Baseline,CostMissingPriceIndex Missing,
        SummaryMoneyDraft[] Prefix,CrossSummarySparse Image,Dictionary<long,CrossSummaryHeader> Scopes,
        long FilterVersion,long? FilteredSystem);
    private OrdinaryWorkFrame? _ordinaryWorkFrame;

    // Ordinary КП: only append the last exact native work-rate draft to an
    // already proved prefix. A retired owner, same-key repeat, another lane,
    // undo or uncertain result goes through canonical reconciliation instead.
    private bool PaintOrdinaryWorkOnEnter(SummaryProjection baseline,DataGrid grid,SummaryProjectionOptions options,Func<bool> current)
    {
        if(!OrdinaryEstimateMoneyOwner ||
            _summaryMode!="kp" || _summarySort!="kp" || _summarySearchDirty || _summaryReadOnlyShape ||
            _summaryConfirmedOrder is not null || _summaryDeferredRows is not null || _summaryLoading || _summaryBusy ||
            _summarySupplierDialogOpen || _summarySearchProjection.IsPending || _summaryProjection.IsPending ||
            _scopedCellBurst is not {CostTabOwner:not null,Arrival:null,SupersededOwnRead:null,CrossNotesJoined:false} burst ||
            burst.Accepted.Count==0 || burst.Accepted.Count!=_summaryMoneyDrafts.Count ||
            !ReferenceEquals(burst.Document,_estimate) || !ReferenceEquals(burst.Cursor,_scopedCursor) ||
            _costSummaryData is not {} data || !ReferenceEquals(_summaryPublishedAmounts,baseline.AmountSnapshot) ||
            SummaryFinancialIndex(baseline,data) is not {Exact:true} seed || !current())return false;
        int n=burst.Accepted.Count;
        var last=burst.Accepted[n-1];var cmd=last.Command;var id=last.Id;
        if(last.Field is not ("work_cost" or "work_sell") || cmd.Adapter is not SqlPurchasePriceKeyCommand
            {RequiresOwnedSummaryWorkJournalProof:true,IsIndependentLiteralPrice:true} ||
            !IsDirectCostBurstScalarCommand(cmd,id,last.Field) ||
            !_summaryMoneyDrafts.TryGetValue(cmd.Intent.OperationId,out var draft) ||
            draft is not {Complete:true,FixedDocument:true,Text:false,RootReservation:null,TextBase:null,PriceOwner:{} row} ||
            !ReferenceEquals(draft.Inputs,cmd.Intent.Changes) || draft.Rows.Count!=1 || !draft.Rows.TryGetValue(id,out var post) ||
            row is not {Kind:"pos",IsTransport:false,IsFact:false,HasKids:false,SupplierGroupKey:null,MemberIds:[var member]} ||
            member!=id || row.PositionId!=id || row.SystemId!=post.SystemId || row.IsWork!=post.Work ||
            !post.ProcurementIdentityKnown || post.Fact || post.Kids || post.FactPrice is not null ||
            !SummaryWorkDisplayOwnerCurrent(row,last.Field,post) || !GridSelectionScope.IsCurrentRow(grid,row))return false;
        var filteredSystem=ScopedSummaryUnfiltered?(long?)null:row.SystemId;
        if(filteredSystem is {} system && CurrentCompanyWorkFilteredGroup(system,options) is null)return false;
        var filterVersion=_summaryTransportFilterVersion;
        var missing=_summaryMissingIndex;var prior=n==1?null:_ordinaryWorkFrame;
        if(n>1 && (prior is null || !ReferenceEquals(prior.Burst,burst) || !ReferenceEquals(prior.Baseline,baseline) ||
            prior.FilterVersion!=filterVersion || prior.FilteredSystem!=filteredSystem ||
            !ReferenceEquals(prior.Missing,missing) || prior.Prefix.Length!=n-1 ||
            !prior.Scopes.Values.All(v=>CrossSummaryHeaderCurrent(v,grid))))return false;
        var prefix=new SummaryMoneyDraft[n];bool sameRow=false;
        for(int i=0;i<n-1;i++)
        {
            var a=burst.Accepted[i];
            if(!_summaryMoneyDrafts.TryGetValue(a.Command.Intent.OperationId,out var held) || !ReferenceEquals(prior!.Prefix[i],held))return false;
            if(a.Id==id)
            {
                if(a.Field==last.Field || sameRow || !ReferenceEquals(held.PriceOwner,row))return false;
                sameRow=true;
            }
            prefix[i]=held;
        }
        if(sameRow)
        {
            if(!_summaryCombinedPrices.TryGetValue(row,out var joint) || joint.Count!=1 || !joint.TryGetValue(id,out post))return false;
        }
        else if(_summaryCombinedPrices.ContainsKey(row))return false;
        prefix[n-1]=draft;
        var scopes=prior is null?new Dictionary<long,CrossSummaryHeader>():new(prior.Scopes);
        if(AdvanceFixedSummaryWork(baseline,seed,missing,grid,options,scopes,prior?.Image,row,id,post,true,filteredSystem) is not {} image)return false;
        bool Owns()=>current() && ReferenceEquals(burst,_scopedCellBurst) && ReferenceEquals(missing,_summaryMissingIndex) &&
            filterVersion==_summaryTransportFilterVersion && (filteredSystem is null || SummaryOptionsStillCurrent(options)) &&
            GridSelectionScope.IsCurrentRow(grid,row) && scopes.Values.All(s=>CrossSummaryHeaderCurrent(s,grid));
        if(!Owns() || !PublishCrossSummaryMoney(image.Projection,image.Missing,image.Labels,null,Owns) || !Owns())return false;
        _ordinaryWorkFrame=new(burst,baseline,missing,prefix,image,scopes,filterVersion,filteredSystem);
        return true;
    }

    // Only the detached overlay and its amount fold may borrow the opening index.
    // The accepted prefix, when present, is a newer financial image and wins.
    internal static CostSummaryData? OverlaySummaryDraftRows(CostSummaryData data, SummaryProjection? opening,
        CostSummaryAmounts.Snapshot? prefix, IReadOnlyList<IReadOnlyDictionary<long,CostSummaryRow>> rows,
        CostMissingPrice mask, out bool sameMembers, out CostSummaryAmounts.Snapshot? basis, CancellationToken token)
    {
        basis = prefix ?? SummaryFinancialIndex(opening, data);
        return SqlServerCostSummary.OverlaySummaryMoney(basis?.Data ?? data, rows, mask, out sameMembers, token);
    }

    // The accepted dynamic group owns the complete original filtered subset.
    // The old displayed fold already sums it; replace only the canonical
    // contributions of actually changed members, preserving full document
    // amounts from the worker. Never use the new filter's fewer/more rows as
    // the total of the held opening shape.
    private static SummaryProjection? HeldMissingSummaryTotals(SummaryProjection baseline,SummaryProjection canonical,
        IReadOnlyList<IReadOnlyDictionary<long,CostSummaryRow>> images,IReadOnlySet<long> touched,CancellationToken token)
    {
        if(!canonical.Filtered || !baseline.AmountSnapshot.Exact || !canonical.AmountSnapshot.Exact)return null;
        var held=canonical with {Rows=[],Filtered=baseline.Filtered,Shown=baseline.Shown,FoldedVisible=baseline.FoldedVisible,
            KpGroups=null,KpMembership=null,HeaderRefs=null};
        // MissingOnly may originally match every row. That held shape still
        // includes the document's other articles: reuse its full canonical fold.
        if(!baseline.Filtered)return held with {MCost=canonical.Amounts.MaterialCost,MSell=canonical.Amounts.MaterialSell,
            WCost=canonical.Amounts.WorkCost,WSell=canonical.Amounts.WorkSell};
        if(SqlServerCostSummary.SelectUniqueSummaryRows(baseline.AmountSnapshot.Data,touched,token) is not {} before)return null;
        var (mc,ms,wc,ws)=(baseline.MCost,baseline.MSell,baseline.WCost,baseline.WSell);
        foreach(var image in images)
            foreach(var (id,after) in image)
            {
                token.ThrowIfCancellationRequested();
                if(!before.TryGetValue(id,out var old) || !CostSummaryAmounts.Fits(old) || !CostSummaryAmounts.Fits(after))return null;
                mc-=old.MCost;mc+=after.MCost;ms-=old.MSell;ms+=after.MSell;
                wc-=old.WCost;wc+=after.WCost;ws-=old.WSell;ws+=after.WSell;
            }
        return held with {MCost=mc,MSell=ms,WCost=wc,WSell=ws};
    }

    // The canonical projection can hide members that just received a price.
    // Reuse its still-matching leaf labels and format ONLY the omitted exact
    // native postimages with the same leaf/marks/raw cents formatter.
    private static IReadOnlyDictionary<long,SummaryRow>? HeldMissingSummaryChildren(CostSummaryData next,
        IReadOnlySet<long> ids,IReadOnlyDictionary<string,SummaryRow> projected,HashSet<string> marks,
        SummaryRawProjection? raw,CancellationToken token)
    {
        var labels=new Dictionary<long,SummaryRow>(ids.Count);
        foreach(var label in projected.Values)
            if(GroupWorkLeaf(label) && ids.Contains(label.PositionId) && !labels.TryAdd(label.PositionId,label))return null;
        var omitted=ids.Where(id=>!labels.ContainsKey(id)).ToHashSet();
        if(omitted.Count!=0)
        {
            if(SqlServerCostSummary.SelectUniqueSummaryRows(next,omitted,token) is not {} native)return null;
            foreach(var (id,post) in native)
            {
                token.ThrowIfCancellationRequested();
                var rec=ToRec(post);
                rec.OrdinarySaleCents=ReferenceEquals(raw?.Target,next)?raw?.AmountFor(post):null;
                var label=SummaryRowFromRec(rec,marks,odd:false,indented:true);
                if(!GroupWorkLeaf(label) || label.PositionId!=id || !labels.TryAdd(id,label))return null;
            }
        }
        return labels.Count==ids.Count?labels:null;
    }

    private IReadOnlyDictionary<SummaryRow,SummaryRow>? HeldMissingSummaryLabels(DataGrid grid,ScopedCellBurst burst,
        SummaryMoneyDraft[] drafts,SummaryProjection? totals,IReadOnlyDictionary<long,SummaryRow>? expanded)
    {
        if(burst.SummaryGroupLane is not {} lane || drafts.Length!=burst.Accepted.Count || drafts.Length>lane.Reservations.Count)return null;
        var labels=new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance);
        for(int i=0;i<drafts.Length;i++)
        {
            var reservation=lane.Reservations[i];
            if(!reservation.SummaryMissingMayChange)continue;
            if(reservation.Row is not SummaryRow row || !reservation.MemberIds.AsSpan().SequenceEqual(row.MemberIds) ||
                !SummaryMountedAt(row,reservation.SummarySlot) || !GroupWorkMatches(reservation,burst.Accepted[i]) ||
                !ReferenceEquals(drafts[i].DisplayWriter,burst.Accepted[i].Command) || drafts[i].GroupLabel is not {} label)return null;
            labels[row]=label;
            if(reservation.SummaryMissingChildren is {} children)
            {
                if(expanded is null || reservation.Key is not {} key ||
                    CaptureHeldSummaryChildren(row,key,reservation.MemberIds,reservation.SummarySlot,children) is null)return null;
                foreach(var child in children)
                {
                    if(!expanded.TryGetValue(child.PositionId,out var post) ||
                        post.SystemId!=child.SystemId || post.Name!=child.Name || post.Unit!=child.Unit ||
                        post.SupplierRaw!=child.SupplierRaw || post.SupplierMixed!=child.SupplierMixed ||
                        post.IsFact!=child.IsFact || post.IsWork!=child.IsWork || post.HasKids!=child.HasKids ||
                        post.QtyText!=child.QtyText || !labels.TryAdd(child,post))return null;
                }
            }
        }
        if(totals is {} held)
        {
            int last=grid.Items.Count-1;
            if(last<0 || grid.Items[last] is not SummaryRow {IsTotalRow:true} footer)return null;
            var total=SetSummaryAmounts(new SummaryRow{Kind="total",Name=footer.Name},held.MCost,held.MSell,held.WCost,held.WSell);
            if(!held.Filtered)
            {
                total.TotalCostText=SumText(held.Amounts.TotalCost);
                total.TotalSellText=SumText(held.Amounts.PositionSell);
            }
            labels[footer]=total;
        }
        return labels;
    }

    // Only the actual complete collapsed system owns this sparse display.
    // All participating real FIFO commands must describe the same mounted
    // selector. Expanded, filtered, linked, mixed-physical or other-system
    // work retains the established canonical full projection.
    private CrossSummaryHeader? CaptureCollapsedSummaryGroupScope(ScopedCellBurst burst,SummaryProjectionOptions options,SummaryMoneyDraft[] drafts)
    {
        if(options.Mode!="kp" || options.Sort!="kp" || options.MissingOnly || !ScopedSummaryUnfiltered ||
            SummaryGrid is not {} grid || grid.Items.SortDescriptions.Count!=0 || grid.Items.GroupDescriptions?.Count is >0 ||
            grid.Items.Filter is not null || burst is not {Arrival:null,SummaryGroupLane:{} lane} || !lane.Owner() ||
            drafts.Length==0 || drafts.Length!=burst.Accepted.Count || drafts.Length>lane.Reservations.Count)return null;
        SummaryRow? header=null;CostGroupKey? owner=null;
        for(int i=0;i<drafts.Length;i++)
        {
            var reservation=lane.Reservations[i];var accepted=burst.Accepted[i];
            if(reservation.Key is not {Mode:SqlCostGroupMode.System,System:>0} key || !CostGroupMaterialField(reservation.Field) ||
                reservation.SummaryMarkup || reservation.SummaryMissingMayChange || reservation.Row is not SummaryRow
                    {IsSystemHeader:true,SupplierGroupKey:null,CollapseMark:"▸",MemberIds:{Length:>1}} row ||
                row.SystemId!=key.System || !options.CollapsedSystems.Contains(row.SystemId) ||
                header is not null && (!ReferenceEquals(header,row) || owner!=key) || !SummaryMountedAt(row,reservation.SummarySlot) ||
                !GroupWorkMatches(reservation,accepted) || !ReferenceEquals(drafts[i].DisplayWriter,accepted.Command) ||
                accepted.Command.Adapter is not SqlPurchasePriceKeyCommand {IsIndependentSummaryMaterialPriceGroup:true} ||
                !reservation.MemberIds.AsSpan().SequenceEqual(row.MemberIds) || reservation.FullMembership is not {} full ||
                full.Length!=reservation.MemberIds.Length || !full.ToHashSet().SetEquals(reservation.MemberIds))return null;
            header=row;owner=key;
        }
        return header is not null?CaptureCrossSummaryHeader(header,options,completeCollapsedSystem:true):null;
    }

    private async void RefreshSummaryMoneyDrafts(SummaryProjection baseline, bool discardPrevious = false)
    {
        // A newly promoted scalar-only prefix already owns its native row
        // image. Until the group's worker supplies its actual ticket, leave
        // that display alone; do not run a mixed projection without a group.
        if(!discardPrevious && !_serverConflict && _scopedCellBurst is {SummaryGroupLane:{CompanyBasis:not null} promoted} prefix &&
            promoted.Owner() && prefix.Accepted.Count>0 && prefix.Accepted.All(a=>a.Command.Adapter is SqlFinancialGraphCommand) &&
            promoted.Reservations.Skip(prefix.Accepted.Count).Any(r=>r.Key is not null))return;
        var version = ++_summaryDraftGeneration;
        _summaryRetryFrame = null;
        using var request = _summaryMoneyRequest.Begin();
        var token = request.Token;
        var data = baseline.AmountSnapshot.Data;
        var grid = SummaryGrid;
        var source = grid?.ItemsSource;
        var visit = _summaryFeedVisit;
        var filter = _summaryTransportFilterVersion;
        var observed = _summaryFeedObserved;
        var estimate = _estimate;
        var owner = _scopedCursor;
        var summaryCursor = _scopedSummaryCursor;
        // A later Summary snapshot may be perfectly usable on its own, but cannot supply
        // a missing contract total using an estimate from an earlier journal window.
        bool SameContractBasis() => estimate is not null && !_doc.IsStage && !_doc.StageRest &&
            !_serverConflict && _scopedUnresolved is null && _saveError is null &&
            _scopedReadNonce is not null && _publishedEstimateRevision == _serverRevision &&
            _summaryRevision == _serverRevision && ReferenceEquals(estimate, _estimate) &&
            ReferenceEquals(owner, _scopedCursor) && ReferenceEquals(owner, _scopedSummaryOwner) &&
            ReferenceEquals(summaryCursor, _scopedSummaryCursor) && summaryCursor is not null &&
            summaryCursor.IsCompletedContinuationOf(owner) && summaryCursor.Version == owner!.Version &&
            (observed is null || observed.IsCompletedContinuationOf(owner) && observed.Version == owner.Version);
        var tab = _acceptedCellTab;
        var native = _scopedSummaryNumbers; var suppliers = _scopedSummarySuppliers;
        var mode = _summaryMode; var session = _scopedSession;
        bool SameSource() => version == _summaryDraftGeneration && !_detached && source is not null &&
            filter == _summaryTransportFilterVersion && ReferenceEquals(grid, SummaryGrid) && ReferenceEquals(source, grid!.ItemsSource) &&
            ReferenceEquals(observed, _summaryFeedObserved) && ReferenceEquals(data, _costSummaryData) &&
            ReferenceEquals(baseline, _summaryAggregateBaseline) && _summaryDeferredRows is null;
        // Only a source-owned display ticket may follow these observed moves.
        // Do not rebase the actual edit/admission visit or let a different tab
        // borrow a pending editor. Keep the existing canonical worker result.
        bool SameAcceptedFrame() => tab is {Mode:"summary",StandaloneCurrent:null} &&
            ReferenceEquals(tab,NavigableCellTab) && ReferenceEquals(tab.Grid,grid) && ReferenceEquals(tab.Rows,source) &&
            ReferenceEquals(tab.Burst.Document,estimate) && ReferenceEquals(tab.Burst.Cursor,owner) &&
            tab.Burst is {Arrival:null} burst && (burst.CostTabOwner is not null || ExactCrossNoteMoneyTail(burst) is not null) &&
            OrdinaryEstimateMoneyOwner && SameSource() && SameContractBasis() &&
            !_summaryLoading && !_summaryBusy && mode==_summaryMode && session==_scopedSession &&
            ReferenceEquals(native,_scopedSummaryNumbers) && ReferenceEquals(suppliers,_scopedSummarySuppliers) &&
            (_scopedFeedCursor ?? owner) is {} seen && seen.Version==owner!.Version && seen.IsCompletedContinuationOf(owner) &&
            (burst.Accepted.Count==_summaryMoneyDrafts.Count && burst.Accepted.All(a=>
                a.Command.Adapter is SqlPurchasePriceKeyCommand && PendingOrConfirmedPrice(a) &&
                _summaryMoneyDrafts.TryGetValue(a.Command.Intent.OperationId,out var own) && own.Complete &&
                ReferenceEquals(own.Inputs,a.Command.Intent.Changes)) ||
                ExactJoinedNoteMoneyInputs(burst) is {} joined && _summaryMoneyDrafts.Count==joined.Length && joined.All(a=>
                    _summaryMoneyDrafts.TryGetValue(a.Command.Intent.OperationId,out var ownJoined) && ownJoined.Complete &&
                    ReferenceEquals(ownJoined.Inputs,a.Command.Intent.Changes)) ||
                ExactCrossNoteMoneyTail(burst) is {} noteMoney && _summaryMoneyDrafts.Count==1 &&
                    _summaryMoneyDrafts.TryGetValue(noteMoney.Intent.OperationId,out var sole) && sole.Complete &&
                    ReferenceEquals(sole.Inputs,noteMoney.Intent.Changes));
        if(_scopedEstimatePollTimer is not null && tab is {BeginOwnMove:null} ownTab && SameAcceptedFrame())
            ownTab.SummaryOriginReturn=ArmAcceptedCostVisits(ownTab,"summary",SameAcceptedFrame,allCostPages:true);
        bool Current() => SameSource() && _visibleEstimateMode == "summary" &&
            (visit == _summaryFeedVisit || tab?.SummaryOriginReturn?.Invoke()==true);
        bool FailedHiddenSource() => discardPrevious && _visibleEstimateMode!="summary" &&
            tab is {Mode:"summary",Navigated:true} && ReferenceEquals(tab.Burst,_scopedCellBurst) &&
            ReferenceEquals(tab.Grid,grid) && ReferenceEquals(tab.Rows,source) &&
            ReferenceEquals(estimate,_estimate) && ReferenceEquals(owner,_scopedCursor) &&
            ReferenceEquals(summaryCursor,_scopedSummaryCursor) && tab.Burst.Nonce==_scopedReadNonce &&
            tab.Burst.Connection==_sqlConnectionString && session==_scopedSession &&
            SameSource() && (_serverConflict || !tab.Burst.Accepted.All(PendingOrConfirmedPrice));

        void RestoreFrame(bool retryOnIdle, bool afterIdle = false)
        {
            bool Owns()=>Current() || FailedHiddenSource();
            if (!Owns()) return;
            RestoreSummaryMoneyShape(Owns);
            if (!Owns()) return;
            ClearSummaryAggregateLabels();
            if (Owns()) PaintSummaryTileValues(baseline, _summaryMissingIndex);
            if (Owns()) ShowSummaryMissingCaption();
            if (!retryOnIdle || !Current() || _summaryConfirmedOrder is null) return;
            _summaryRetryFrame = () => RestoreFrame(true, true);
            if (!afterIdle) ScheduleSummaryDeferredFrame();
        }

        if (!Current()) { if(FailedHiddenSource())RestoreFrame(false);return; }
        SaleCalculation? ready = null;
        try
        {
            // A complete first Same sale group plus independent issued quantity
            // tail owns display-only literal maps even while the worker waits
            // for actual numeric receipts. Never give that partial frame the
            // prepared-series, warm-tab or native readback privileges below.
            if(!discardPrevious && SameContractBasis() &&
                CapturePendingSameMoney(baseline,grid!,()=>Current() && SameContractBasis()) is {} pendingSame)
            {
                var pendingOptions=CaptureSummaryProjectionOptions();
                var pendingCache=CaptureSummaryPreparationCache();
                var pendingRaw=CaptureSummaryRawProjection(data);
                var pending=await Task.Run(()=>PreparePendingSameMoney(pendingSame,baseline,estimate!,
                    pendingOptions,pendingCache,pendingRaw,token),token);
                if(!request.IsCurrent || !pendingSame.Current())return;
                bool Owns()=>pendingSame.Current() && SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(),pendingOptions) &&
                    (pendingRaw is null?CaptureSummaryRawProjection(data) is null:pendingRaw.Same(CaptureSummaryRawProjection(data)));
                if(!Owns())return;
                if(pending is null || pendingSame.Reservations[0].Row is not SummaryRow merged ||
                    grid!.Items.Count==0 || grid.Items[grid.Items.Count-1] is not SummaryRow {IsTotalRow:true} total ||
                    !pending.Groups.TryGetValue(SummaryRowSequence.Identity(merged),out var groupLabel) ||
                    !pending.Groups.TryGetValue(SummaryRowSequence.Identity(total),out var totalLabel))
                {RestoreFrame(retryOnIdle:true);return;}
                var labels=new Dictionary<SummaryRow,SummaryRow>(ReferenceEqualityComparer.Instance){{merged,groupLabel},{total,totalLabel}};
                if(!PublishSummaryAggregateLabels(SummaryAggregateLabels,_summaryPaintedGroups,labels,Owns,
                    row=>ReferenceEquals(row,merged)?SummaryMountedAt(row,pendingSame.Reservations[0].SummarySlot):
                        grid.Items.Count>0 && ReferenceEquals(grid.Items[grid.Items.Count-1],row)))return;
                _summaryDisplayMissing=pending.View.Missing;
                if(PaintSummaryTileValues(pending.View.Result,pending.View.Missing,pending.View.Result.Shown,
                    publicationCurrent:Owns,provisionalContract:pending.Contract) && Owns())
                {
                    PaintSummaryContractPreview(pending.Contract,Owns);
                    if(Owns())ShowSummaryMissingCaption();
                    if(Owns())StartupTrace.LiveMark("live_ui_summary_same_pending_quantity_display");
                }
                return;
            }
            var drafts = _summaryMoneyDrafts.Values.ToArray();
            // The temporary display keys are intentionally not SQL tickets.
            // For a document-affecting dependent root, use the actual prepared
            // FIFO order and only after every displayed scalar owns its command.
            bool financialRootDrafts=drafts.Any(d=>d.RootReservation is not null);
            bool exactFinancialOrder=false;
            // A complete system material group and a distinct actual native
            // scalar share the real accepted FIFO, not the scalar-only basis.
            // Each paint must own its own command/reservation before combining.
            bool exactMixedGroupOrder=financialRootDrafts && _scopedCellBurst is {SummaryGroupLane:{CompanyBasis:{} mixedBasis} mixedLane} mixed &&
                mixedLane.Owner() && mixed.Accepted.Count==drafts.Length && mixed.Accepted.Count<=mixedLane.Reservations.Count &&
                mixed.Accepted.Select((a,i)=>(Input:a,Slot:mixedLane.Reservations[i])).All(pair=>
                    GroupWorkMatches(pair.Slot,pair.Input) && _summaryMoneyDrafts.TryGetValue(pair.Input.Command.Intent.OperationId,out var own) &&
                    ReferenceEquals(own.DisplayWriter,pair.Input.Command) && ReferenceEquals(own.Inputs,pair.Input.Command.Intent.Changes) &&
                    (pair.Slot.FinancialReservation is {} scalar ? ReferenceEquals(own.RootReservation,scalar) &&
                        ReferenceEquals(pair.Slot.FinancialBasis,mixedBasis) && pair.Input.Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} :
                        own.RootReservation is null && pair.Input.Command.Adapter is SqlPurchasePriceKeyCommand {IsCompanyMaterialGroupSparseReadback:true}));
            bool OwnCompanySupplierPair(ScopedCellBurst root,SummaryMoneyDraft draft) =>
                root.FinancialReservations is [var number] && root.Accepted is [_,var next] &&
                CompanyFirstSupplierPairMoneyCurrent(root,number,next) && ScopedCellBurstCurrent(root,"summary") &&
                draft is {Complete:true,Text:false} && ReferenceEquals(draft.RootReservation,number) &&
                ReferenceEquals(draft.DisplayWriter,next.Command) && ReferenceEquals(draft.Inputs,next.Command.Intent.Changes) &&
                ReferenceEquals(_summaryMoneyDrafts.GetValueOrDefault(next.Command.Intent.OperationId),draft);
            var companySupplierRoot=financialRootDrafts && drafts is [var priceDraft] && _scopedCellBurst is {} pair &&
                OwnCompanySupplierPair(pair,priceDraft)?pair:null;
            if(companySupplierRoot is not null)exactFinancialOrder=true;
            else if(financialRootDrafts && _scopedCellBurst is {} root && (exactMixedGroupOrder || root.FinancialRootBasis is not null &&
                root.Accepted.Count==drafts.Length && root.Accepted.All(a=>
                    _summaryMoneyDrafts.TryGetValue(a.Command.Intent.OperationId,out var own) &&
                    own.RootReservation is not null && ReferenceEquals(own.Inputs,a.Command.Intent.Changes))))
            {
                drafts=root.Accepted.Select(a=>_summaryMoneyDrafts[a.Command.Intent.OperationId]).ToArray();
                exactFinancialOrder=true;
            }
            var arrival = _scopedCellBurst?.Arrival as WarmSummaryRoot;
            bool ExactArrival() => arrival is null || tab is not null && ReferenceEquals(tab,NavigableCellTab) &&
                (ReferenceEquals(WarmPaintPrefix(tab,"summary",_scopedCellReadbacks.Count),arrival) ||
                    ReferenceEquals(tab.WarmPairReturn?.First,arrival.Image) && CarriedWarmPair(tab,arrival));
            // A rejected earlier group can leave a later joint draft until
            // the FIFO drains. Never publish that surviving draft by itself:
            // its before-image includes the removed operation.
            var incompleteGroup = _scopedCellBurst is {SummaryGroupLane:{}} group &&
                (_serverConflict || _scopedUnresolved is not null || _saveError is not null ||
                group.Accepted.Count!=drafts.Length || group.Accepted.Any(a=>
                    !_summaryMoneyDrafts.TryGetValue(a.Command.Intent.OperationId,out var own) ||
                    !ReferenceEquals(own.DisplayWriter,a.Command) || !ReferenceEquals(own.Inputs,a.Command.Intent.Changes)));
            var incompleteCompanySupplier=financialRootDrafts && _scopedCellBurst is {CompanyFirstMaterial:not null} && companySupplierRoot is null;
            var cannotProject = drafts.Length == 0 || drafts.Any(d => !d.Complete) || !ExactArrival() || incompleteGroup || incompleteCompanySupplier ||
                financialRootDrafts && drafts.Any(d=>!d.FixedDocument) && !exactFinancialOrder;
            if (discardPrevious || cannotProject)
            {
                RestoreFrame(retryOnIdle: cannotProject);
                if (cannotProject || !Current()) return;
            }
            var options = CaptureSummaryProjectionOptions();
            // The sparse image contains the amounts/labels, not the complete
            // detached warm-tab row projection. Retain the canonical background
            // calculation for a navigable source that may need that second image.
            if(!discardPrevious && _scopedCellBurst is {Accepted.Count:>0} ordinary &&
                ordinary.Accepted[^1].Field is ("work_cost" or "work_sell") && SameContractBasis() &&
                PaintOrdinaryWorkOnEnter(baseline,grid!,options,()=>Current() && SameContractBasis()) && tab is null)return;
            var cache = CaptureSummaryPreparationCache();
            // The common proof revalidated every corresponding native ticket and paint above.
            // Reuse a completed prefix only on its exact last ticket; never wait for an in-flight one.
            var saved=arrival?.Prepared;
            var frozen=saved is {} done && tab is not null && done.Count <= tab.Burst.Accepted.Count &&
                ReferenceEquals(done.Last,tab.Burst.Accepted[done.Count-1]) ? saved : null;
            var prefixAmounts=frozen?.Amounts ?? arrival?.Amounts;
            var financial=arrival is not null ? tab!.Burst.Accepted.Skip(frozen?.Count ?? 1)
                .Select(a=>_summaryMoneyDrafts[a.Command.Intent.OperationId]).ToArray() : drafts;
            var touchedWarm=arrival is not null ? tab!.Burst.Accepted.Select(a=>a.Id).ToArray() : null;
            var opening = SameContractBasis() && ReferenceEquals(cache.Amounts, baseline.AmountSnapshot) ? baseline : null;
            // A confirmed same-root text may replace precisely its own numeric
            // draft's row image. Keep the two original command inputs for
            // contract totals and separate receipts; reject stale draft links.
            var textBases=financial.Where(d=>d.TextBase is not null).Select(d=>d.TextBase!).ToArray();
            if(textBases.Any(b=>!financial.Any(d=>ReferenceEquals(d,b))) || textBases.Distinct(ReferenceEqualityComparer.Instance).Count()!=textBases.Length)
            { RestoreFrame(retryOnIdle:true);return; }
            var singles = financial.Where(d => !textBases.Any(b=>ReferenceEquals(b,d)) &&
                (d.PriceOwner is null || !_summaryCombinedPrices.ContainsKey(d.PriceOwner))).ToArray();
            var combined = _summaryCombinedPrices.Values.ToArray();
            var stableDocument = drafts.All(d => d.FixedDocument);
            var repeatedRoot=financialRootDrafts && drafts.Where(d=>d.RootReservation is not null)
                .GroupBy(d=>(d.RootReservation!.Position,d.RootReservation.Field)).Any(g=>g.Count()>1);
            var rootContract=repeatedRoot && exactFinancialOrder && _scopedCellBurst is {} exactRoot
                ? FinancialRootLiteralContractInputs(exactRoot) : null;
            var projectContract = !stableDocument && SameContractBasis() && drafts.All(d => d.Inputs is not null) &&
                (!repeatedRoot || rootContract is not null);
            // The existing same-kind text draft owns no contractual operand.
            // Its confirmed receipt remains in the FIFO, while the formula
            // calculator sees only the actual numeric command, not a fake
            // second (empty) numeric operation.
            var contractDrafts=financial.Where(d=>d.Inputs is not {Count:0}).ToArray();
            SqlWritePreparedCommand[]? series;
            Func<bool> seriesCurrent;
            var writer = CurrentMoneyWriter(contractDrafts is [var one] ? one.RootWriter : null,summaryCursor);
            var detachedTextOwner=CaptureMixedTextNumberProjection("summary",writer);
            if (arrival is null && projectContract && writer is not null && drafts[0].PriceOwner is { MemberIds: [var id] } &&
                SqlServerCostSummary.LiteralRootPrice(writer) is { Target.Field: "price" } price && price.Target.Id == id)
                drafts[0].EstimateSale = (ready = BeginSaleCalculation(estimate!, id,writer))?.Result;
            var raw=CaptureSummaryRawProjection(data);
            var rawWriters=SummaryDraftWriters(drafts);
            var projectData=prefixAmounts?.Data ?? data;
            var projectDocument=frozen?.Image ?? arrival?.Image ?? estimate;
            EstimateDocument? image = null;
            void Capture(EstimateDocument result) { image = result; ready?.Capture(result); }
            var held = options.Mode == "kp" && options.CollapsedSystems.Count != 0
                ? _scopedCellBurst?.Accepted.Select(c => c.Id).ToHashSet() : null;
            // Only an exact admitted ordinary system work draft owns its
            // affected leaf labels, including an independently proved partial
            // search selector. All other views keep the aggregate-only route.
            var groupWorkContract=_contractId;
            bool ExactGroupDraft(SummaryMoneyDraft candidate) =>
                candidate is {Complete:true,Text:false,DisplayWriter:{} groupWriter} &&
                ReferenceEquals(candidate.Inputs,groupWriter.Intent.Changes) &&
                (groupWriter.Adapter is SqlPurchasePriceKeyCommand command &&
                    (command.IsIndependentSummaryNumericGroup || command.IsIndependentSummaryLaneScalar) &&
                    ReferenceEquals(command.Intent,groupWriter.Intent) || exactMixedGroupOrder && candidate.RootReservation is not null &&
                    groupWriter.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} graph && ReferenceEquals(graph.Intent,groupWriter.Intent));
            var groupWorkDrafts=OrdinaryEstimateMoneyOwner && SameContractBasis() &&
                (options.Mode=="kp" && options.Sort=="kp" && _doc.CompanyId is null &&
                    drafts is [{AwaitStandaloneGroup:true}] && ExactGroupDraft(drafts[0]) &&
                    (ScopedSummaryUnfiltered && drafts[0].DisplayWriter?.Adapter is SqlPurchasePriceKeyCommand {IsOwnedSummarySystemWorkGroup:true} ||
                        drafts[0].FilteredSystemDisplayCurrent?.Invoke()==true) ||
                    _scopedCellBurst is {SummaryGroupLane:{ } groupLane} groupBurst && groupLane.Owner() &&
                    groupBurst.Accepted.Count==drafts.Length &&
                    groupBurst.Accepted.All(a=>GroupWorkAccepted(groupBurst,a) &&
                        _summaryMoneyDrafts.TryGetValue(a.Command.Intent.OperationId,out var own) && ExactGroupDraft(own) &&
                        ReferenceEquals(own.DisplayWriter,a.Command))) ? drafts : Array.Empty<SummaryMoneyDraft>();
            // Actual admitted group commands (including a confirmed prefix)
            // own their native scalar/key operands for the same calculator.
            if(groupWorkDrafts.Length!=0 && _scopedCellBurst is {SummaryGroupLane:{ } acceptedLane} acceptedGroups)
            {
                var heldGroupCommands=acceptedGroups.Accepted.Select(a=>a.Command).ToArray();
                groupWorkDrafts=heldGroupCommands.Select(w=>_summaryMoneyDrafts[w.Intent.OperationId]).ToArray();
                series=heldGroupCommands;
                seriesCurrent=()=>ReferenceEquals(acceptedGroups,_scopedCellBurst) && acceptedLane.Owner() &&
                    acceptedGroups.Accepted.Count==heldGroupCommands.Length && heldGroupCommands.Select((w,i)=>ReferenceEquals(w,acceptedGroups.Accepted[i].Command)).All(x=>x);
            }
            else
                // Exact groups already own the complete native FIFO above.
                // Only other routes need the generic root/formula prefix check.
                series=PendingRootMoneySeries("summary",contractDrafts.Select(d=>d.Inputs!).ToArray(),out seriesCurrent,out _);
            if(companySupplierRoot is {} supplierRoot && drafts is [var pairPrice])
                seriesCurrent=()=>OwnCompanySupplierPair(supplierRoot,pairPrice);
            bool heldMissing=options.MissingOnly && _scopedCellBurst is {SummaryGroupLane:{ } heldLane} &&
                heldLane.Reservations.Any(r=>r.SummaryMissingMayChange) && groupWorkDrafts.Length!=0 &&
                groupWorkDrafts.Length==singles.Length && combined.Length==0;
            var expandedMembers=heldMissing && _scopedCellBurst is {SummaryGroupLane:{ } expandedLane}
                ? expandedLane.Reservations.Take(groupWorkDrafts.Length).Where(r=>r.SummaryMissingChildren is not null)
                    .Select(r=>r.MemberIds).ToArray():null;
            // Capture the current exact mounted group once before entering
            // the worker. No live WPF rows are queried by its calculations.
            var collapsedScope=!discardPrevious && !heldMissing && arrival is null && opening is not null &&
                tab?.Navigated!=true && _scopedCellBurst is {} collapsedBurst && seriesCurrent()
                ? CaptureCollapsedSummaryGroupScope(collapsedBurst,options,groupWorkDrafts):null;
            var originalMissing=_summaryMissingIndex;
            var computed = await Task.Run<(PreparedSummaryProjection? View, Dictionary<string, SummaryRow>? Groups,
                bool SameMembers, ContractTotals? Contract, IReadOnlySet<long>? OutsideFolded,IReadOnlySet<long>? GroupWorkLeaves,
                SummaryProjection? HeldTotals,IReadOnlyDictionary<long,SummaryRow>? HeldChildren,CrossSummarySparse? Sparse)>(() =>
            {
                var rowImages = new List<IReadOnlyDictionary<long, CostSummaryRow>>(combined);
                if(groupWorkDrafts.Length!=0 && groupWorkDrafts.Length==singles.Length && combined.Length==0)
                {
                    var groupDrafts=groupWorkDrafts.Where(d=>d.DisplayWriter?.Adapter is SqlPurchasePriceKeyCommand).ToArray();
                    var byWriter=groupDrafts.ToDictionary(d=>(SqlPurchasePriceKeyCommand)d.DisplayWriter!.Adapter);
                    if(byWriter.Count==0 || SqlPurchasePriceKeyCommand.IndependentSummaryGroupCohorts(groupDrafts.Select(d=>
                        (SqlPurchasePriceKeyCommand)d.DisplayWriter!.Adapter),includeOrdinaryScalar:true,includeOrderedMaterialPrices:true) is not {} cohorts)return default;
                    // The native scalar row is already the canonical typed
                    // postimage. No group projection or second arithmetic.
                    foreach(var scalar in groupWorkDrafts.Where(d=>d.RootReservation is not null))
                    {
                        if(!exactMixedGroupOrder || scalar.RootReservation?.Previous is not null ||
                            scalar.Rows.Count!=1 || !scalar.Rows.ContainsKey(scalar.RootReservation!.Position))return default;
                        rowImages.Add(scalar.Rows);
                    }
                    foreach(var cohort in cohorts)
                    {
                        token.ThrowIfCancellationRequested();
                        var last=byWriter[cohort[^1]];
                        if(cohort.Length==1 && last.GroupCombined is null)rowImages.Add(last.Rows);
                        else if(last.GroupCombined is {} joint && joint.Writers.SequenceEqual(cohort))rowImages.Add(joint.Rows);
                        else return default; // a rejected/retired predecessor cannot survive in another draft's amounts
                    }
                }
                else foreach (var draft in singles)
                {
                    token.ThrowIfCancellationRequested();
                    var rows = draft.TextRows is null ? draft.Rows : draft.TextRows(token);
                    if (rows is null) return default;
                    rowImages.Add(rows);
                }
                var next = OverlaySummaryDraftRows(data, opening, prefixAmounts, rowImages, options.MissingMask,
                    out var sameMembers, out var projectionBasis, token);
                if (next is null) return default;
                ContractTotals? contract=null;
                if(projectContract)
                {
                    if(frozen.HasValue && financial.Length==0) { Capture(projectDocument!); contract=projectDocument!.Totals; }
                    else if(rootContract is not null)
                    {
                        if(rootContract.SelectMany(op=>op).Where(c=>c.Target.Field is "qty" or "price").All(c=>c.Expected.Equals(c.Desired)))
                        { Capture(projectDocument!);contract=projectDocument!.Totals; }
                        else contract=SqlServerCostSummary.PreviewContract(projectDocument!,projectData,rootContract,token,share:Capture);
                    }
                    else contract=SqlServerCostSummary.PreviewContract(projectDocument!,projectData,contractDrafts.Select(d=>d.Inputs!),
                        token,writer,fifo:series,share:Capture,detachedTextOwner:detachedTextOwner);
                }
                if (contract is not null)
                    next = next with { DocumentTotals = contract, SmrContract = contract.Smr, Origin = null };
                // The exact indexed native amount owner and group delta can
                // advance only the touched rows. No hidden leaf/raw-cents
                // formatting and no unrelated system/row template emission.
                if(collapsedScope is {Delta:not null} scope && sameMembers && (stableDocument || contract is not null) &&
                    projectionBasis is {Exact:true} seed && PrepareCrossSummarySparse(baseline with {AmountSnapshot=seed},
                        next,scope,null,originalMissing,null,token) is {} sparse)
                    return (null,null,true,contract,null,null,null,null,sparse);
                var rawDisplay=raw is null?null:SummaryRawForecastProjection(data,next,raw.Publication,raw.Cursor,rawWriters,token,opening);
                // Take the actual aggregate labels as the projection emits them; don't walk
                // its entire formatted position list again after a grouped price change.
                var touched = rowImages.SelectMany(rows => rows.Keys).ToHashSet();
                if(touchedWarm is not null) touched.UnionWith(touchedWarm);
                var groups = new Dictionary<string, SummaryRow>(StringComparer.Ordinal);
                IReadOnlySet<long>? groupWorkLeaves=null;
                if((sameMembers || heldMissing) && groupWorkDrafts.Length>0)
                {
                    var proved=new HashSet<long>();bool exactLeaves=true;
                    foreach(var exact in groupWorkDrafts)
                    {
                        if(exact.DisplayWriter is not {} exactWriter || exact.Rows.Count==0 ||
                            !(exactWriter.Adapter is SqlPurchasePriceKeyCommand groupWork && groupWork.MatchesOwnedGroupComposition(exact.Rows.Keys) &&
                                (!SqlPositionNumericPolicy.RequiresUnsigned(groupWork.Field) || SqlServerCostSummary.UnsignedMaterialOwner(exactWriter,groupWorkContract)) ||
                              exactMixedGroupOrder && exactWriter.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true} &&
                                exact.RootReservation is {} native && exact.Rows.Count==1 && exact.Rows.ContainsKey(native.Position)))
                        {exactLeaves=false;break;}
                        if(!exact.Rows.Values.All(r=>r is {Id:>0,SystemId:>0,Kids:false,
                            ProcurementIdentityKnown:true,ComponentCost:0m})) {exactLeaves=false;break;}
                        proved.UnionWith(exact.Rows.Keys);
                    }
                    if(exactLeaves && proved.SetEquals(touched))groupWorkLeaves=touched;
                }
                var projected = PrepareSummaryProjection(next, options, token,
                    projectionBasis is null ? cache : cache with { Amounts = projectionBasis }, rawSales: rawDisplay, aggregateReady: row =>
                {
                    if (row.IsTotalRow || row.MemberIds.Any(touched.Contains))
                        groups.Add(SummaryRowSequence.Identity(row), row);
                },groupWorkLeaves:groupWorkLeaves);
                var outside = held is { Count: > 0 } && projected.Result.FoldedVisible.HasValue
                    ? SummaryRowSequence.NonmatchingFoldedOwners(projected.Result.Rows, projected.Result.Shown,
                        options.CollapsedSystems, held, token) : null;
                var heldTotals=heldMissing && !sameMembers?HeldMissingSummaryTotals(baseline,projected.Result,rowImages,touched,token):null;
                IReadOnlyDictionary<long,SummaryRow>? heldChildren=null;
                var expandedIds=!sameMembers?expandedMembers?.SelectMany(ids=>ids).ToHashSet():null;
                if(expandedIds is {Count:>0} && (groupWorkLeaves is null || !expandedIds.IsSubsetOf(groupWorkLeaves) ||
                    (heldChildren=HeldMissingSummaryChildren(next,expandedIds,groups,options.MarkKinds,rawDisplay,token)) is null))return default;
                return (View: projected, Groups: groups, SameMembers: sameMembers, Contract: contract, OutsideFolded: outside,
                    GroupWorkLeaves:groupWorkLeaves,HeldTotals:heldTotals,HeldChildren:heldChildren,Sparse:null);
            }, token);
            if (!request.IsCurrent) return;
            ready?.Complete(computed.Contract is not null && SameContractBasis() && ReferenceEquals(data, _costSummaryData));
            if (tab is {Mode:"summary"} && tab.SummaryOriginReturn?.Invoke()==true)
                tab.RestoreSummaryAggregate=()=>Apply(afterIdle:false);
            var acceptedAmounts=computed.Sparse?.Projection.AmountSnapshot??computed.View?.Result.AmountSnapshot;
            if (tab is { Mode: "summary" } && SameContractBasis() && acceptedAmounts is {} viewAmounts &&
                (arrival is not null ? ExactArrival() :
                    tab.Burst.Accepted.Count == drafts.Length && tab.Burst.Accepted.All(a =>
                        drafts.Any(d => ReferenceEquals(d.Inputs, a.Command.Intent.Changes))) ||
                    ExactJoinedNoteMoneyInputs(tab.Burst) is {} joinedFrame && drafts.Length==joinedFrame.Length &&
                        joinedFrame.All(a=>drafts.Count(d=>ReferenceEquals(d.Inputs,a.Command.Intent.Changes))==1) ||
                    ExactCrossNoteMoneyTail(tab.Burst) is {} noteTail && drafts is [var noteDraft] &&
                        ReferenceEquals(noteDraft.Inputs,noteTail.Intent.Changes)))
            {
                // Only a genuinely complete detached frame can be borrowed
                // by the physical-root reverse path. A system header cannot
                // provide that route; retain its actual amount image instead.
                if(tab.Burst.Accepted.Count==1 && computed.View is {} viewForTabs) tab.SummaryPrepared=viewForTabs;
                KeepAcceptedMoney(tab, image, () => version == _summaryDraftGeneration && SameContractBasis() && ExactArrival() &&
                    ReferenceEquals(data, _costSummaryData), viewAmounts);
            }
            Apply(afterIdle: false);
            if(Current() && exactFinancialOrder && computed.SameMembers && acceptedAmounts is {Exact:true} complete &&
                (stableDocument ? estimate?.Totals : computed.Contract) is {} companyContract && seriesCurrent())
                CaptureCompanySummaryTotals(baseline,complete.Amounts,complete.NoCost,companyContract);
            if(Current() && tab is {Mode:"summary",WithdrawSummaryGroup:not null} && computed.SameMembers &&
                acceptedAmounts is {Exact:true} groupAmounts &&
                (stableDocument ? estimate?.Totals : computed.Contract) is {} groupContract && seriesCurrent())
                CaptureStandaloneSummaryTotals(tab,baseline,groupAmounts,groupContract);
            void Apply(bool afterIdle)
            {
                if (!Current() || !SameSummaryProjectionOptions(CaptureSummaryProjectionOptions(), options)) return;
                if(computed.Sparse is {} sparse && collapsedScope is {} scope)
                {
                    bool Owns()=>Current() && SameContractBasis() && seriesCurrent() && SummaryOptionsStillCurrent(options) &&
                        CrossSummaryHeaderCurrent(scope,grid!) && grid!.Items.SortDescriptions.Count==0 &&
                        grid.Items.GroupDescriptions?.Count is not >0 && grid.Items.Filter is null && scope.Header.CollapseMark=="▸" && options.CollapsedSystems.Contains(scope.SystemId) &&
                        ReferenceEquals(originalMissing,_summaryMissingIndex) &&
                        _scopedCellBurst?.SummaryGroupLane?.Reservations.FirstOrDefault() is {} first &&
                        first.MemberIds.AsSpan().SequenceEqual(scope.Header.MemberIds);
                    if(!Owns() || !PublishCrossSummaryMoney(sparse.Projection,sparse.Missing,sparse.Labels,computed.Contract,Owns))
                    {
                        if(Current())RefreshSummaryMoneyDrafts(baseline,discardPrevious:true);
                        return;
                    }
                    if(Owns())StartupTrace.LiveMark("live_ui_summary_group_collapsed_sparse_projection");
                    return;
                }
                if (computed.View is null || companySupplierRoot is not null && !seriesCurrent() ||
                    arrival is not null && (computed.Contract is null || !ExactArrival()) || computed.Contract is not null && (!SameContractBasis() || !seriesCurrent()))
                {
                    RestoreFrame(retryOnIdle: true, afterIdle);
                    return;
                }
                var knownDocument = stableDocument || computed.Contract is not null;
                var textMoved = drafts.Any(d => d.Text);
                bool cohortShown = computed.SameMembers && !textMoved;
                // Keep the opened mounted selection until actual ACK. For
                // affected MissingOnly entries the canonical projection can
                // differ; only the held, independently proved groups may
                // show their old subset, and a later same-group edit is fenced.
                ScopedCellBurst? heldBurst=null;
                if(options.MissingOnly && _scopedCellBurst is {SummaryGroupLane:{ } currentLane} currentBurst &&
                    currentLane.Owner() && currentLane.Reservations.Any(r=>r.SummaryMissingMayChange))
                    heldBurst=currentBurst;
                var holdChanged=heldBurst is not null && !cohortShown;
                if(holdChanged && (!heldMissing || groupWorkDrafts.Length!=heldBurst!.Accepted.Count || !seriesCurrent()))
                {
                    RestoreFrame(retryOnIdle:true,afterIdle);
                    return;
                }
                var keepGroupOrder=(cohortShown || heldBurst is not null) &&
                    _scopedCellBurst is {SummaryGroupLane:{ } ownLane} && ownLane.Owner();
                if (!keepGroupOrder && computed.View is { } view && (textMoved || !computed.SameMembers || _summaryConfirmedOrder is not null ||
                    options.Sort is "cost" or "sell" or "margin" or "pct"))
                {
                    if (afterIdle && HasGridEdit(grid!))
                        foreach (var draft in drafts.Reverse())
                        {
                            if (!Current()) return;
                            draft.FinishIdleRow?.Invoke();
                            if (!HasGridEdit(grid!)) break;
                        }
                    var layoutApplied = TryShowSummaryMoneyShape(view.Result, knownDocument, computed.OutsideFolded, Current, out var shown);
                    cohortShown = layoutApplied || computed.SameMembers && !textMoved && !_summaryReadOnlyShape;
                    if (layoutApplied) _summaryDraftShown = shown;
                    else if (Current())
                    {
                        _summaryRetryFrame = () => Apply(afterIdle: true);
                        if (!afterIdle) ScheduleSummaryDeferredFrame();
                    }
                }
                var heldTotals=holdChanged?computed.HeldTotals:null;
                var heldLabels=holdChanged?HeldMissingSummaryLabels(grid!,heldBurst!,groupWorkDrafts,heldTotals,computed.HeldChildren):null;
                if(holdChanged && heldLabels is null)
                {
                    RestoreFrame(retryOnIdle:true,afterIdle);
                    return;
                }
                var showTotal = heldTotals is not null || computed.View is not null && cohortShown &&
                    (computed.View.Result.Filtered || knownDocument);
                var groupLeaves=groupWorkDrafts.Any(d=>d.FilteredSystemDisplayCurrent?.Invoke()==false)?null:computed.GroupWorkLeaves;
                var indexed=keepGroupOrder && !holdChanged && options.Mode=="same" && _scopedCellBurst is {} sameBurst &&
                    groupWorkDrafts.Length==sameBurst.Accepted.Count && seriesCurrent()
                    ? PublishExactSameSummaryGroups(grid!,sameBurst,computed.Groups,showTotal,Current,groupLeaves):null;
                if(indexed is null && keepGroupOrder && !holdChanged && options.Mode=="kp" && options.Sort=="kp" &&
                    !options.MissingOnly && ScopedSummaryUnfiltered && _scopedCellBurst is {} kpBurst &&
                    groupWorkDrafts.Length==kpBurst.Accepted.Count && seriesCurrent())
                {
                    using var timing=GridEditInteraction.MeasureInputPhase(grid!,"summary_group_projection_indexed");
                    indexed=PublishExactKpSummaryGroups(grid!,baseline,computed.Groups,showTotal,Current,groupLeaves);
                    StartupTrace.LiveMark(indexed==true?"live_ui_summary_group_projection_indexed_path":indexed is null?
                        "live_ui_summary_group_projection_fallback_path":"live_ui_summary_group_projection_indexed_aborted");
                }
                if(indexed is bool published)
                {
                    if(!published)return;
                }
                else
                {
                    using var timing=GridEditInteraction.MeasureInputPhase(grid!,"summary_group_projection_full_path");
                    if(!PublishProjectedSummaryGroups(grid!, _summaryPaintedGroups, computed.Groups, showTotal, Current,groupLeaves,heldLabels))return;
                }
                var missing = _summaryDisplayMissing = computed.View?.Missing ?? _summaryMissingIndex;
                // The held footer sums the actual opening subset. The note
                // uses the canonical new match count, while the full document
                // fields come from its authoritative projected breakdown.
                if(holdChanged)
                {
                    var heldView=heldTotals ?? (baseline.Filtered?baseline with {AmountSnapshot=computed.View!.Result.AmountSnapshot}:baseline);
                    PaintSummaryTileValues(heldView.Filtered || knownDocument?heldView:baseline,missing,computed.View!.Result.Shown,
                        publicationCurrent:Current,provisionalContract:heldTotals is {Filtered:false}?computed.Contract:null);
                }
                else if (showTotal && knownDocument)
                {
                    PaintSummaryTileValues(computed.View!.Result, missing, computed.View.Result.Shown, publicationCurrent: Current);
                    if (Current() && !computed.View.Result.Filtered && computed.Contract is { } contract)
                        PaintSummaryContractPreview(contract, Current);
                }
                else PaintSummaryTileValues(baseline, _summaryMissingIndex, computed.View?.Result.Shown, publicationCurrent: Current);
                if (Current()) ShowSummaryMissingCaption();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex);
            RestoreFrame(retryOnIdle: true);
        }
        finally { ready?.Complete(false); }
    }

    public sealed partial record SummaryRow
    {
        internal void NotifyAggregateMoney()
        {
            // Physical group labels use the same publication/removal as
            // aggregates. Notify their rate columns as well as money.
            if(GroupWorkLeaf(this))NotifyAggregateLeafRates();
            NotifyMoneyPreview();
        }
    }

}
