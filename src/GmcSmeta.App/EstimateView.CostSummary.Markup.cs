using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Preserve the frozen selector as a separate witness; only a native SQL
    // NULL belongs in the fill command. A formatted zero is not empty.
    private static IEnumerable<long> EmptySummaryWorkSellTargets(SqlFinancialGraphOriginal original,
        IEnumerable<long> ids) => ids.Where(id =>
        original.Graph.Cells[new(SqlWriteEntity.Position, id, "work_sell")].Value is null);

    // Both planning scalars were captured by the ordinary native work reader.
    // Linked/act roots lack this admission; keep their graph route. A company
    // root may carry its own exact native owner instead of a NULL company.
    private bool OrdinarySummaryMarkupPairsReady(IReadOnlyCollection<long> ids,ScopedCells? originals) =>
        OrdinaryEstimateMoneyOwner &&
        _scopedSummaryCursor is {IsPartial:false} cursor && originals is not null &&
        _summaryFeedKinds?.Contains(SqlPurchasePriceKeyCommand.FixtureKind)==true &&
        ids.Count is >=1 and <=SqlPurchasePriceKeyCommand.MaxOwnedPositions && SummaryMarkupPairsAll(ids,id=>
            originals.Numbers.TryGetValue((id,"work_sell"),out var sell) &&
            originals.Numbers.TryGetValue((id,"work_cost"),out var cost) &&
            sell.ContractId==_contractId && sell.Identity.ObjectId==_objectId && sell.Identity.ProtocolEpoch==cursor.ProtocolEpoch &&
            sell.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} &&
            (_doc.CompanyId is null ? sell.Identity.NumericOwner is null : sell.Identity.NumericOwner is {} owner &&
                owner.CompanyId==_doc.CompanyId && SqlNoteWriteBaseline.IsIndependentNumericOwner(owner)) &&
            SqlPlainPositionRead.SameIdentity(sell.Identity,cost.Identity));

    // The mounted row/member and bulk-selection paths supply arrays or plain
    // lists. Their captured IDs and the published number map do not change
    // while this synchronous predicate runs. Leave unknown collection and
    // enumerator implementations on the original two-pass contract.
    internal static bool SummaryMarkupPairsAll(IReadOnlyCollection<long> ids,Func<long,bool> ready) =>
        ids is long[] || ids.GetType()==typeof(List<long>)
            ? UniqueSummaryMarkupMembers(ids,ids.Count,ready)
            : ids.Distinct().Count()==ids.Count && ids.All(ready);

    internal static bool UniqueSummaryMarkupMembers(IEnumerable<long> ids,int count,Func<long,bool> ready)
    {
        HashSet<long>? seen=count<=1 ? null : new(count);
        var visited=0;
        foreach(var id in ids)
            if(++visited>count || seen is not null && !seen.Add(id) || !ready(id))return false;
        return visited==count;
    }

    private static (SqlScopedNumericCell Sell,SqlScopedNumericCell Cost)[] SummaryNativeMarkupPairs(
        ScopedCells originals,IEnumerable<long> ids) => ids.Select(id=>
            (originals.Numbers[(id,"work_sell")],originals.Numbers[(id,"work_cost")])).ToArray();

    private static bool IsScopedSummaryGroupRate(string column) => IsScopedSummaryRate(column) || column=="markup";

    // The automatic FIFO can display a markup only when its typed writer
    // retained the exact native cost for every reserved member. It cannot
    // compose with another price in the same selector (including a cost).
    private static bool ExactSummaryMarkupReservation(CostGroupReservation reservation, SqlPurchasePriceKeyCommand number)
    {
        if(number.HasMarkupCostDependency!=reservation.SummaryMarkup)return false;
        if(!reservation.SummaryMarkup)return true;
        var costs=number.Intent.Expectations.Where(e=>e.Target.Entity==SqlWriteEntity.Position &&
            e.Target.Field=="work_cost").ToDictionary(e=>e.Target.Id,e=>e.Expected);
        return costs.Count==reservation.MemberIds.Length && reservation.MemberIds.All(id=>
            reservation.Originals.Numbers.TryGetValue((id,"work_cost"),out var original) &&
            costs.TryGetValue(id,out var expected) && expected.Equals(original.Value));
    }

    private const int SummaryMarkupEnterLimit=32;
    private sealed record SummaryMarkupOpening(SqlWriteValue Cost,IReadOnlyDictionary<SqlWriteValue,long> DistinctSell);
    private sealed record OpenedSummaryGroupMarkupFrame(string Text,SqlWriteChange[]? Changes=null,
        EstimateGroups.PreparedRateFrame? Rates=null,IReadOnlyDictionary<long,CostSummaryRow>? Money=null,SummaryRow? Label=null);

    private Action<PendingCellOutcome>? BeginEnteredSummaryGroupMarkup(ScopedSummaryInlineEdit edit,string input,
        SummaryRateInput plan,SummaryMarkupOpening? opening,CostSummaryData lookup,bool prepareMoney,
        Action<OpenedSummaryGroupMarkupFrame?> retain)
    {
        if(SummaryMarkupInput.Parse(input) is not decimal percent || !ScopedSummaryInlineAdmissionCurrent(edit))return null;
        OpenedSummaryGroupMarkupFrame? forecast=null;
        try {forecast=OpenedSummaryGroupMarkup(edit.Row,plan,opening,lookup,percent,prepareMoney);}
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        retain(forecast);
        return BeginEnteredSummaryMarkup(edit.Row,percent,forecast?.Text,
            forecast?.Label is {} label?new Lazy<SummaryRow?>(()=>label):null);
    }

    private static Action<PendingCellOutcome> BeginEnteredSummaryMarkup(SummaryRow row,decimal percent,string? sell=null,
        Lazy<SummaryRow?>? money=null) =>
        row.BeginSalePricePreview(sell??row.WorkSellText,"w_usell",markup:NumberText.QtyText(percent),money:money);

    // Every raw pair is represented exactly by the already validated native
    // opening. No representative is borrowed from a mixed or missing cost.
    private static OpenedSummaryGroupMarkupFrame? OpenedSummaryGroupMarkup(SummaryRow row,SummaryRateInput plan,
        SummaryMarkupOpening? opening,CostSummaryData lookup,decimal percent,bool prepareMoney)
    {
        var ids=plan.MemberIds;
        if(row.Kind is not ("system" or "pos") || row.IsTransport || row.HasKids || ids.Length==0 ||
            plan.Column!="markup" || plan.Kind!=row.Kind)return null;
        if(opening is null && ids is [var sole] &&
            plan.Originals.Numbers.TryGetValue((sole,"work_cost"),out var singleCost) &&
            plan.Originals.Numbers.TryGetValue((sole,"work_sell"),out var singleSell) &&
            singleCost.Field==SqlPositionNumericField.WorkCost && singleSell.Field==SqlPositionNumericField.WorkSell &&
            singleCost.FormulaEvidence.Value is null && singleSell.FormulaEvidence.Value is null &&
            SqlPlainPositionRead.SameIdentity(singleCost.Identity,singleSell.Identity))
            opening=new(singleCost.Value,new Dictionary<SqlWriteValue,long>{{singleSell.Value,sole}});
        if(opening is not {Cost.Value:double raw} || raw<=0d || Convert.ToDecimal(raw)<=0m ||
            opening.DistinctSell.Count is <1 or >SummaryMarkupEnterLimit)return null;
        var representatives=opening.DistinctSell.Select(p=>new SqlWriteChange(new(SqlWriteEntity.Position,p.Value,"work_sell"),
            p.Key,SqlPositionNumericPolicy.PrepareMarkup(p.Key,opening.Cost,percent))).ToArray();
        if(EstimateGroups.PreparedRates(representatives.Select(c=>c.Target.Id).ToArray(),"work_sell",representatives) is not
            {IsUniform:true,Uniform:decimal rate})return null;
        var text=row.Kind=="system"?SummaryGroupRateText(rate):SummaryMoneyDisplay.Unit(rate,false,false).Text;
        var rateOnly=new OpenedSummaryGroupMarkupFrame(text);
        // Only a small indexed selection can show all dependent amounts
        // without blocking the next editor. The existing worker owns larger,
        // filtered or already-composed groups and every actual SQL command.
        if(!prepareMoney || ids.Length>SummaryMarkupEnterLimit ||
            !CostRowPreview.HasMatchingIndex(lookup.Rows,SqlServerCostSummary.PreviewRowId))return rateOnly;
        var after=representatives.ToDictionary(c=>c.Expected,c=>c.Desired);
        var changes=new List<SqlWriteChange>(ids.Length);
        var selected=new List<CostSummaryRow>(ids.Length);
        foreach(var id in ids.Order())
        {
            if(!plan.Originals.Numbers.TryGetValue((id,"work_sell"),out var sell) ||
                !after.TryGetValue(sell.Value,out var next) ||
                !CostRowPreview.TryGetUniqueById(lookup.Rows,id,SqlServerCostSummary.PreviewRowId,out var source) ||
                source is not {Kids:false} || source.NativeCostValues?.MatchesBefore("work_cost",opening.Cost)!=true ||
                source.NativeCostValues?.MatchesBefore("work_sell",sell.Value)!=true)return rateOnly;
            changes.Add(new(new(SqlWriteEntity.Position,id,"work_sell"),sell.Value,next));
            selected.Add(source);
        }
        var vector=changes.ToArray();
        var rates=EstimateGroups.PreparedRates(ids,"work_sell",vector);
        var money=SqlServerCostSummary.PreparedMoneyRows(lookup with {Rows=selected},ids,vector);
        if(rates is not {IsUniform:true,Uniform:decimal confirmed} || confirmed!=rate || money.Count!=ids.Length ||
            PreparedSummaryMoneyLabel(row,money) is not {} label)return rateOnly;
        return new(text,vector,rates,money,label);
    }

    // Only the already captured ordinary physical pair can show a derived
    // rate before preparation. No supplier, document scan or new arithmetic.
    private static string? OpenedSummaryMarkupSell(ScopedSummaryInlineEdit edit,SummaryRateInput? plan,decimal percent)
    {
        if(plan is not {Mode:"kp",Kind:"pos",Column:"markup",MemberIds:[var id]} ||
            edit.Row is not {Kind:"pos",IsTransport:false,MemberIds:[var displayed]} row || displayed!=id || row.PositionId!=id ||
            !plan.Originals.Numbers.TryGetValue((id,"work_sell"),out var sell) ||
            !plan.Originals.Numbers.TryGetValue((id,"work_cost"),out var cost) ||
            sell.Field!=SqlPositionNumericField.WorkSell || cost.Field!=SqlPositionNumericField.WorkCost ||
            !SqlPlainPositionRead.SameIdentity(sell.Identity,cost.Identity))return null;
        try
        {
            static decimal? Rate(SqlWriteValue value)=>value.Value is double raw ? Money.FromDouble(raw):null;
            if(sell.Value.Value is not (null or double) || cost.Value.Value is not (null or double) ||
                row.MarkupUnitCost!=Rate(cost.Value) || row.WorkCostRaw!=SummaryMoneyDisplay.Unit(Rate(cost.Value),false,false).Raw ||
                row.WorkSellRaw!=SummaryMoneyDisplay.Unit(Rate(sell.Value),false,false).Raw)return null;
            var desired=SqlPositionNumericPolicy.PrepareMarkup(sell.Value,cost.Value,percent);
            return SummaryMoneyDisplay.Unit(Rate(desired),false,false).Text;
        }
        catch(Exception ex) when(ex is ArgumentException or OverflowException or FormatException or InvalidOperationException)
        {return null;} // Optional entered preview must not veto the actual native writer.
    }

    private static bool ExplicitSummaryMarkupRows(IEnumerable<SummaryRow> rows)=>rows.All(row=>
        row.Kind=="pos" && row.MemberIds is [var id] && id==row.PositionId);

    private static bool OrdinarySummaryMarkupRow(SummaryRow row,string mode)=>!row.IsTransport &&
        (row.Kind=="pos" && (mode=="same" || row.MemberIds is [var id] && id==row.PositionId) ||
         mode=="kp" && row.Kind=="system" && row.SystemId>0 && row.SupplierGroupKey is null);

    // Markup owns work_cost/work_sell in the financial snapshot, not the
    // supplier's purchase/invoice. The direct-row proof also fences name/unit,
    // stages and exact system ownership for every selected row.
    private bool ScopedSummaryFillEmptyMarkupScope(IReadOnlyList<SummaryRow> selection, int positionCount,
        SqlFinancialGraphOriginal original) => _summaryMode == "kp" &&
        _doc is { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } &&
        _estimate is { Locked: false, MoneyFromStages: false } &&
        selection.Count > 0 && selection.Count == positionCount &&
        _summaryFeedKinds?.Contains(SqlFinancialGraphCommand.FixtureKind) == true &&
        selection.All(row => row is { Kind: "pos", HasKids: false, IsTransport: false,
                SupplierMixed: false, SupplierGroupKey: null } &&
            row.MemberIds is [var id] && id == row.PositionId &&
            SqlFinancialGraphCommand.TryGetSummaryWorkClearEvidence(original,
                new(id, row.SystemId, row.Name, row.Unit), "work_sell", out _));

    private MenuItem? CreateScopedSummarySupplierMarkupMenuItem(SummaryRow[] selection, SummaryRow hit,
        Func<bool> menuOwnerCurrent)
    {
        if (_summaryMode != "sup" || selection.Length != 1 || !ReferenceEquals(selection[0], hit) ||
            !IsScopedSummarySupplierMarkup(hit, "markup") ||
            _scopedReadNonce is not { } nonce || _scopedSummaryCursor is not { IsPartial: false } cursor ||
            _scopedCursor is not { IsPartial: false } owner || _summaryFeedObserved is not { IsPartial: false } observed ||
            !observed.IsCompletedContinuationOf(cursor) || Window.GetWindow(this) is not { } window ||
            SummaryGrid.Columns.FirstOrDefault(c => SummaryColumnKey(c) == "markup") is not { } column ||
            CaptureSummaryEdit(hit, column, nonce, cursor, owner, observed) is not { } edit) return null;
        var filter = _summaryTransportFilterVersion;
        bool Current() => menuOwnerCurrent() && filter == _summaryTransportFilterVersion &&
            window.IsLoaded && window.IsVisible && ReferenceEquals(window, Window.GetWindow(this)) &&
            !HasGridEdit(SummaryGrid) && ContextMenuTarget.MenuScopeCurrent(SummaryGrid, selection, hit) &&
            ScopedSummaryInlineAdmissionCurrent(edit);
        bool Ready() => !_scopedWritePending && Current() && SummaryCellAllowed(hit, "markup");
        if (!Ready()) return null;
        var item = new MenuItem { Header = "Наценка на СМР…" };
        item.Click += async (_, _) =>
        {
            if (!Ready()) return;
            var dialog = new SummaryMarkupDialog($"«{hit.Name}»: позиций в текущем виде — {edit.MemberIds.Length}. " +
                "Розница СМР за единицу будет пересчитана от закупа СМР.") { Owner = window };
            if (dialog.ShowDialog() != true || !Ready()) return;
            await SubmitSupplierSummaryMarkupInputAsync(edit, dialog.Percent.ToString(CultureInfo.InvariantCulture), Current);
        };
        return item;
    }

    private async Task SubmitSupplierSummaryMarkupInputAsync(ScopedSummaryInlineEdit edit, string input,
        Func<bool>? selectionCurrent = null)
    {
        var session = _scopedSession;
        var recovery = _cellRecovery.Begin(edit.MemberIds, "markup", input, edit.RecoveryLabel);
        bool Current() => session == _scopedSession && selectionCurrent?.Invoke() != false &&
            ScopedSummaryInlineAdmissionCurrent(edit);
        var handedOff = false;
        try
        {
            if (!Current() || !IsScopedSummarySupplierMarkup(edit.Row, edit.Field) ||
                edit.Data is null || edit.Selector.SupplierGroup is not { Length: > 0 })
                throw new SqlWriteDependencyException("Недоступен точный состав группы поставщика для наценки.");
            var plan = SummaryRatePlan(edit);
            var percent = SummaryMarkupInput.Parse(input) ?? throw new ArgumentException("Недопустимая наценка.");
            await PrepareAndSubmitSummaryMarkupAsync(edit,input,percent,edit.RecoveryLabel,Current,
                ()=>PrepareScopedSummaryRateCommand(plan,input,session),()=>handedOff=true,plan);
        }
        catch (Exception ex)
        {
            if (!handedOff)
            {
                _cellRecovery.RecordFailure(recovery, false, ex.Message);
                AttachSaveCloseGuard();
                ScheduleCellRecoveryReport();
            }
            if (Current()) SetStatus(ex.Message, true);
        }
    }

    // Both inline routes use one exact native preparation and the same
    // admitted display/finalization. Only their existing selector differs.
    private async Task PrepareAndSubmitSummaryMarkupAsync(ScopedSummaryInlineEdit edit,string input,decimal percent,
        string caption,Func<bool> current,Func<SqlWritePreparedCommand> prepare,Action handedOff,SummaryRateInput? plan)
    {
        var ids=edit.MemberIds.ToArray();
        CostSummaryData? lookup=null;
        string? enteredSell=null;
        try
        {
            lookup=edit.Data is {} data?SummaryDisplayLookup(data):null;
            enteredSell=OpenedSummaryMarkupSell(edit,plan,percent);
        }
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);} // Optional display setup cannot veto the write.
        Action<PendingCellOutcome>? entered=null;
        SummaryMarkupDisplayFrame? display=null;
        void RetireEntered()
        {
            NotifyPendingCellOutcome(entered,PendingCellOutcome.Rejected);
            entered=null;
        }
        try
        {
            await RunScopedPalettePreparationAsync(()=>
            {
                var prepared=prepare();
                display=PrepareSummaryMarkupDisplay(prepared,ids,lookup);
                return prepared;
            },current,prepared=>
            {
                // Keep the entered token until the actual prepared display
                // replaces it at FIFO admission; rejected preparation clears it.
                handedOff();
                return SubmitPreparedSummaryMarkupAsync(prepared,ids,caption,input,current,edit.Row,
                    preparedDisplay:display,retireEntered:RetireEntered);
            },progress:null,beforePreparation:()=>
            {
                try { entered=BeginSummaryDisplay([edit.Row],row=>BeginEnteredSummaryMarkup(row,percent,enteredSell),current); }
                catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
            });
        }
        finally {RetireEntered();}
    }

    private sealed record SummaryMarkupDisplayFrame(SqlWritePreparedCommand Writer,IReadOnlyDictionary<long,decimal?> Prices,
        IReadOnlyDictionary<long,CostSummaryRow> Money);

    private static SummaryMarkupDisplayFrame PrepareSummaryMarkupDisplay(SqlWritePreparedCommand prepared,long[] ids,CostSummaryData? data)
    {
        var prices=new Dictionary<long,decimal?>();
        IReadOnlyDictionary<long,CostSummaryRow> money=new Dictionary<long,CostSummaryRow>();
        try
        {
            bool graph=prepared.Adapter is SqlFinancialGraphCommand;
            var selected=ids.ToHashSet();
            // The graph omits native no-op members. A partial actual postimage
            // may paint an independent selected leaf, never an incomplete group.
            var rateIds=graph?prepared.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Position &&
                c.Target.Field=="work_sell" && selected.Contains(c.Target.Id)).Select(c=>c.Target.Id).ToArray():ids;
            var rates=EstimateGroups.PreparedRates(rateIds,"work_sell",prepared.Intent.Changes,financialGraph:graph);
            if(rates is null)return new(prepared,prices,money);
            prices=new(rates.Rates);
            if(data is not null)money=SqlServerCostSummary.PreparedMoneyRows(data,ids,prepared.Intent.Changes);
        }
        catch(Exception ex)
        {
            // An optional projection cannot veto a valid command or trigger
            // the same expensive work again on the Dispatcher.
            System.Diagnostics.Trace.WriteLine(ex);
        }
        return new(prepared,prices,money);
    }

    private Task SubmitPreparedSummaryMarkupAsync(SqlWritePreparedCommand prepared, long[] ids, string caption,
        string input, Func<bool> current, SummaryRow? hit = null, Func<bool>? displayCurrent = null,
        SummaryMarkupDisplayFrame? preparedDisplay = null,Action? retireEntered=null)
    {
        Action<PendingCellOutcome>? pending = null;
        return SubmitScopedCellAsync(prepared, ids, caption, "markup", input, ownerBeforeAdmission: current,
            cellOutcome: outcome => NotifyPendingCellOutcome(pending, outcome), displayAccepted: () =>
            {
                try
                {
                    if (!current() || displayCurrent?.Invoke() == false) return;
                    // The older bulk caller can still supply its direct command.
                    // Inline preparation always supplies its actual frame.
                    var display=preparedDisplay ?? PrepareSummaryMarkupDisplay(prepared,ids,
                        _costSummaryData is {} data?SummaryDisplayLookup(data):null);
                    if(!ReferenceEquals(display.Writer,prepared) || display.Prices.Count==0)return;
                    IEnumerable<SummaryRow> candidates = hit is { Kind: "pos" } or {Kind:"system",CollapseMark:"▸"} ? [hit] : SummaryGrid.Items.OfType<SummaryRow>();
                    var labels = new Dictionary<SummaryRow, (string Sell, string? Markup)>(ReferenceEqualityComparer.Instance);
                    foreach (var row in candidates)
                        if (PreparedSummaryMarkupLabel(row, display.Prices) is { } label) labels[row] = label;
                    pending = BeginSummaryDisplay(labels.Keys.ToArray(), row =>
                        row.BeginSalePricePreview(labels[row].Sell, "w_usell", labels[row].Markup, marked: false,
                            money: SummaryMoneyForDisplay(row, display.Money, prepared)),
                        () => current() && displayCurrent?.Invoke() != false);
                    pending = WithSummaryAggregate(pending, prepared, display.Money);
                }
                finally{retireEntered?.Invoke();}
            });
    }

    internal static (string Sell, string? Markup)? PreparedSummaryMarkupLabel(SummaryRow row,
        IReadOnlyDictionary<long, decimal?> prices)
    {
        if (row.IsTransport || row.Kind is not ("pos" or "system") || row.MemberIds.Length == 0 ||
            row.Kind == "pos" && row.MemberIds is [var sole] && row.PositionId != sole) return null;
        var uniform = new SummaryGroupAccumulator.UniformPrice();
        foreach (var id in row.MemberIds)
        {
            // A partial selection cannot predict the aggregate. A native NULL on a position
            // may show a filter-specific missing marker; leave that unchanged until readback.
            if (!prices.TryGetValue(id, out var value) || row.Kind == "pos" && value is null) return null;
            uniform.Add(value, false);
        }
        if (row.Kind == "system") return (SummaryGroupRateText(uniform.Value), null);
        return (SummaryMoneyDisplay.Unit(uniform.Value, !uniform.IsUniform, false).Text,
            SummaryMarkupText(row.MarkupUnitCost, uniform.Value));
    }

    // Both entry points recalculate work_sell from work_cost. They do not
    // maintain a second percentage field or silently transfer totals to the estimate.
    private Task QueueSummaryMarkupAsync(List<long> ids, decimal percent, string input, string revision)
    {
        if (_estimate?.Locked != false)
        {
            SetStatus("Смета подписана и заблокирована.", true);
            return Task.CompletedTask;
        }
        var targets = ids.Distinct().ToArray();
        var selected = targets.ToHashSet();
        return QueueSummaryEditAsync(revision,
            data => SqlServerCostSummary.PreviewSmrMarkup(data, selected, percent), async (expected, baseline) =>
            {
                return await Task.Run(() => ScopedCostBatch(() => SqlServerCostSummary.ApplySmrMarkupWithRevision(
                    _sqlConnectionString, _contractId, targets, percent, expected, baseline), expected,
                    result => $"Наценка СМР: изменено {result.Changed}, пропущено {result.Skipped}."));
            }, _cellRecovery.Begin(targets, "work_sell", input, "Наценка СМР"));
    }
}
