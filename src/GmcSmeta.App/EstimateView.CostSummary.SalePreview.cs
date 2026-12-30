using System.Runtime.CompilerServices;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class EstimateView
{
    private sealed record SummarySalePreviewOwner(List<Action<PendingCellOutcome>> Cells);
    private SummarySalePreviewOwner? _summarySalePreviewOwner;

    // The WPF template binds the confirmed raw value. A repeat opens its
    // exact latest reserved input; an opening formula is shown only when
    // every member owns the same validated native logical key.
    private string? SummaryGroupRepeatLiteral(SummaryRow row,string column)
    {
        if(column is ("w_ucost" or "w_usell") && ScopedSummaryNumericField(column) is {} rate &&
            SummaryGroupKey(row,_summaryMode) is {} selector && _scopedCellBurst is {SummaryGroupLane:{} own} burst &&
            own.Owner() && SummaryGroupFilterStable(rate))
        {
            var previous=own.Reservations.Where(r=>r.Key==selector).ToArray();
            var latestWork=previous.LastOrDefault(r=>r.Field==rate);
            if(latestWork is not null && (SerialWorkCohort(burst,previous,selector,row.MemberIds,row,rate) ||
                TentativeCompleteSystemWorkCohort(burst,previous,selector,row.MemberIds,row,rate)) &&
                ReferenceEquals(latestWork.Originals,_scopedSummaryNumbers))
                return CostGroupMaterialEditorLiteral(rate,latestWork.Input);
        }
        if(column is not ("m_uprice" or "m_ucost") || ScopedSummaryNumericField(column) is not {} field ||
            SummaryGroupKey(row,_summaryMode) is not {} key || _scopedSummaryNumbers is not {} originals)return null;
        if(_scopedCellBurst?.SummaryGroupLane is {} lane &&
            lane.Reservations.LastOrDefault(r=>r.Key==key && r.Field==field) is {} prior)
        {
            if(!lane.Owner() || !prior.OrderedMaterialRate || prior.SummaryMarkup || !ReferenceEquals(prior.Row,row) ||
                !ReferenceEquals(prior.Originals,originals) || !prior.MemberIds.SequenceEqual(row.MemberIds))return null;
            return CostGroupMaterialEditorLiteral(field,prior.Input);
        }
        var members=row.MemberIds;
        if(members.Length==0 || !originals.Numbers.TryGetValue((members[0],field),out var first) ||
            first.FormulaEvidence.Value is not string || !SummaryGroupWorkAvailable(row,column))return null;
        bool proved=members.Length==1 ? SqlPurchasePriceKeyCommand.IsOrderedSummaryMaterialOriginal(first) :
            _summaryGroupNative.TryGetValue(originals,out var proof) && proof.Key==key && proof.Field==field &&
            ReferenceEquals(proof.Data,_costSummaryData) && proof.OrderedMaterialKeys && members.AsSpan().SequenceEqual(proof.Members);
        if(!proved)return null;
        var groupFormula=new UniformMaterialGroupFormula();
        foreach(var id in members)
        {
            if(!originals.Numbers.TryGetValue((id,field),out var cell))return null;
            groupFormula.Add(cell.Value,cell.FormulaEvidence);
        }
        return groupFormula.Text;
    }

    private Action<PendingCellOutcome>? BeginScopedSummarySalePreview(ScopedSummaryInlineEdit edit, string input)
    {
        var row = edit.Row;
        if (!IsScopedSummaryRate(edit.Field) || row.Kind is not ("pos" or "system") || row.IsTransport ||
            edit.MemberIds.Length == 0 ||
            row.Kind == "pos" && edit.Mode == "kp" && (edit.MemberIds is not [var id] || id <= 0 || id != row.PositionId) ||
            !ScopedSummaryInlineAdmissionCurrent(edit)) return null;

        var planning=edit.Field is "w_ucost" or "w_usell";
        decimal? value;
        var problem=planning ? SqlServerCostSummary.ValidatePlanningInput(input,out _,out value) :
            SqlServerDatabase.ValidateCellInput(ScopedSummaryNumericField(edit.Field)!,input,out _,out _,out value);
        if(problem is not null)return null;
        var text=row.Kind=="system" ? SummaryGroupRateText(value) : value is decimal rate ? Money.Format(rate) : "";
        // Only the entered rate while its immutable native group is prepared.
        // Leave sibling previews alone; a replacement or rejection consumes
        // this exact field token, never money or another group's input.
        bool materialGroup=edit.IsComplexGroup && !planning && (edit.Mode=="same" && row.Kind=="pos" ||
            edit.Mode=="kp" && row.Kind=="system" && row.SystemId>0) &&
            edit.NumericOriginals is {} originals && ScopedSummaryNumericField(edit.Field) is {} field &&
            // Admission already checked every native cell. Compare the private
            // copy after reentrant callbacks, never trust the live array alone.
            (_summaryGroupNative.TryGetValue(originals,out var proof) &&
                ReferenceEquals(proof.Data,edit.Data) && proof.Contract==edit.Contract &&
                proof.Epoch==edit.Cursor.ProtocolEpoch && proof.Field==field &&
                proof.Key==SummaryGroupKey(row,edit.Mode) && edit.MemberIds.AsSpan().SequenceEqual(proof.Members) ||
             edit.MemberIds.All(id=>originals.Numbers.TryGetValue((id,field),out var native) &&
                native.Identity.ProtocolEpoch==edit.Cursor.ProtocolEpoch && native.ContractId==edit.Contract));
        return edit.IsComplexGroup ? planning || materialGroup ? row.BeginSalePricePreview(text,edit.Field) : null :
            BeginSummaryDisplay(edit,edit.Field,text);
    }

    private Action<PendingCellOutcome>? BeginAdmittedSummarySingleRate(ScopedSummaryInlineEdit edit,
        EstimateGroups.PreparedRateFrame? rates,IReadOnlyDictionary<long,CostSummaryRow> money,SqlWritePreparedCommand prepared)
    {
        if(edit.IsComplexGroup || !ScopedSummaryInlineAdmissionCurrent(edit) ||
            PreparedSummarySingleRateText(edit.Row,edit.MemberIds,edit.Field,rates,money) is not {} text)return null;
        return BeginSummaryDisplay(edit,edit.Field,text,money,prepared);
    }

    // Both the rate and dependent money are decoded from the SAME actual
    // prepared intent. No empty/mismatched proof can retain tentative text.
    internal static string? PreparedSummarySingleRateText(SummaryRow row,IReadOnlyList<long> members,string column,
        EstimateGroups.PreparedRateFrame? rates,IReadOnlyDictionary<long,CostSummaryRow> money)
    {
        if(row.Kind!="pos" || row.IsTransport || members is not [var id] || id<=0 || row.PositionId!=id ||
            row.MemberIds is not [var selected] || selected!=id || rates is not {IsUniform:true} || rates.Rates.Count!=1 ||
            !rates.Rates.TryGetValue(id,out var rate) || money.Count!=1 || !money.TryGetValue(id,out var post) ||
            post.Id!=id || post.SystemId!=row.SystemId || post.Name!=row.Name || post.Unit!=row.Unit ||
            post.Work!=row.IsWork || post.Fact!=row.IsFact || post.Kids!=row.HasKids)return null;
        var matches=column switch
        {
            "m_uprice"=>post.UPrice==(rate??0m),"m_ucost"=>post.Plan==rate,
            "w_ucost"=>post.UWcost==rate,"w_usell"=>post.UWsell==rate,_=>false
        };
        if(!matches)return null;
        var display=column=="m_ucost" && post.Fact ? post.UCost : rate;
        return display is decimal exact ? Money.Format(exact) : "";
    }

    private Action<PendingCellOutcome>? BeginAdmittedSummaryGroupRate(ScopedSummaryInlineEdit edit,
        EstimateGroups.PreparedRateFrame? rates, SummaryRow? preparedMoney,ScopedCellBurst? burst=null,SqlWritePreparedCommand? prepared=null)
    {
        if (!edit.IsComplexGroup || rates is null || rates.Rates.Count != edit.MemberIds.Length ||
            !ScopedSummaryInlineAdmissionCurrent(edit)) return null;
        var text = edit.Row.Kind == "system" ? SummaryGroupRateText(rates.Uniform) :
            SummaryMoneyDisplay.Unit(rates.Uniform, !rates.IsUniform, false).Text;
        // The worker has already summed exactly the frozen group. A missing-price
        // filter can change its membership, so only paint the rate in that view.
        var label = _summaryMissingOn ? null : preparedMoney;
        var column=edit.Field=="markup"?"w_usell":edit.Field;
        var markup = edit.Field=="markup" && edit.Row.Kind=="pos"
            ? SummaryMarkupText(edit.Row.MarkupUnitCost,rates.Uniform)
            : edit.Row.IsMerged && edit.Field is ("w_ucost" or "w_usell") ? label?.MarkupText : null;
        // A later input can already own this slot while A's preparation still
        // runs. A remains a real FIFO draft, but must not overwrite B's text
        // (or acquire a completion token that could remove B's forecast).
        Func<bool> Superseded=static ()=>false;
        if(burst is not null)
        {
            if(prepared is null || burst.SummaryGroupLane is not {} active || burst.Accepted.Count<1 ||
                burst.Accepted.Count>active.Reservations.Count ||
                !ReferenceEquals(burst.Accepted[^1].Command,prepared) ||
                active.Reservations[burst.Accepted.Count-1] is not {} own ||
                !ReferenceEquals(own.Prepared,prepared) || !ReferenceEquals(own.Row,edit.Row) ||
                own.Field!=ScopedSummaryNumericField(edit.Field))return null;
            var count=burst.Accepted.Count;
            Superseded=()=>active.Reservations.Skip(count).Any(next=>
                ReferenceEquals(next.Row,edit.Row) && next.Field==own.Field);
        }
        // The burst uses its existing aggregate label for the whole group.
        // Do not retain a second joint-money image on B's per-field slot:
        // A's unknown/refused receipt must withdraw it even after B replaced A.
        Action<PendingCellOutcome> Begin(SummaryRow row)=>Superseded() ? static _=>{} :
            row.BeginSalePricePreview(text,column,markup,
                money:burst is not null || label is null?null:new Lazy<SummaryRow?>(()=>label));
        if(burst is null)return BeginSummaryDisplay([edit.Row],Begin,()=>ScopedSummaryInlineAdmissionCurrent(edit));
        if(burst.SummaryGroupLane is not { } lane || !lane.Owner())return null;
        if(burst.SummaryPrices is not { } token)
        {
            if(BeginSummaryDisplay([edit.Row],Begin,()=>lane.Owner()&&ScopedSummaryInlineAdmissionCurrent(edit)) is null ||
                _summarySalePreviewOwner is not {Cells.Count:1} first)return null;
            burst.SummaryPrices=first;return first.Cells[0];
        }
        if(!ReferenceEquals(token,_summarySalePreviewOwner))return null;
        var complete=Begin(edit.Row);
        if(!ReferenceEquals(token,_summarySalePreviewOwner)||!lane.Owner()||!ScopedSummaryInlineAdmissionCurrent(edit))
        {complete(PendingCellOutcome.Rejected);return null;}
        token.Cells.Add(complete);return complete;
    }

    private Action<PendingCellOutcome>? BeginSummaryTransportDisplay(ScopedSummaryInlineEdit edit,
        SqlWritePreparedCommand prepared)
    {
        if (edit.TransportFilterVersion != _summaryTransportFilterVersion || edit.Articles is not { } articles ||
            articles.ContractId != edit.Contract || edit.Data is not { } data ||
            ScopedSummaryTransportArticle(edit.Field) is not { } article ||
            prepared.Intent.Changes.FirstOrDefault(c => c.Target == articles.Target(article)) is not { } change ||
            !change.Expected.Equals(articles.Value(article))) return null;
        var cost = article == SqlTotalsArticle.TransportCost;
        if (PreparedSummaryTransportText(edit.Row, data.Extra, cost, change) is not { } text) return null;
        var complete = BeginSummaryDisplay(edit, cost ? "t_cost" : "t_sell", text);
        if (complete is not null && _summarySalePreviewOwner is { } token)
            PaintSummaryTransportAggregate(edit, prepared, change, token);
        return complete;
    }

    // The existing scalar label owns the exact admitted transport writer. Its
    // same token can paint the total and tiles from the prepared native article;
    // no new queue, SQL, position calculation or authoritative source mutation.
    private void PaintSummaryTransportAggregate(ScopedSummaryInlineEdit edit, SqlWritePreparedCommand prepared,
        SqlWriteChange change, SummarySalePreviewOwner token)
    {
        if (prepared.Adapter is not SqlTotalsArticleCommand || !ScopedSummaryInlineAdmissionCurrent(edit) ||
            !edit.Unfiltered || !ScopedSummaryUnfiltered || _summaryMoneyDrafts.Count != 0 || _summaryPaintedGroups.Count != 0 ||
            _summaryAggregateBaseline is not { Filtered: false } baseline ||
            !ReferenceEquals(baseline.AmountSnapshot, _summaryPublishedAmounts) ||
            !ReferenceEquals(baseline.AmountSnapshot.Data, edit.Data) ||
            edit.Articles is not { } articles || SummaryGrid is not { } grid || grid.ItemsSource is not { } source ||
            grid.Items.Count == 0 || grid.Items[grid.Items.Count - 1] is not SummaryRow { IsTotalRow: true } total ||
            SummaryAggregateLabels.TryGetValue(total, out _) || _estimate is not { } document) return;
        var amount = baseline.AmountSnapshot;
        if (SqlServerCostSummary.PreviewOwnedTransport(amount, edit.Contract, articles.Value(SqlTotalsArticle.TransportCost),
            articles.Value(SqlTotalsArticle.TransportAmount), change) is not { } next) return;
        var a = next.Amounts;
        var label = SetSummaryAmounts(new(), a.MaterialCost, a.MaterialSell, a.WorkCost, a.WorkSell);
        label.TotalCostText = SumText(a.TotalCost); label.TotalSellText = SumText(a.PositionSell);
        var projected = baseline with { AmountSnapshot = next, MCost = a.MaterialCost, MSell = a.MaterialSell, WCost = a.WorkCost, WSell = a.WorkSell };
        var generation = _summaryDraftGeneration; var viewGeneration = _summaryViewRestoreGeneration;
        var session = _scopedSession;
        var missing = _summaryMissingIndex; var view = SummaryView; var options = CaptureSummaryProjectionOptions();
        bool SameDisplay() => !_detached && edit.Visit == _summaryFeedVisit && edit.LoadVersion == _summaryLoadVersion &&
            edit.Nonce == _scopedReadNonce && session == _scopedSession && edit.Connection == _sqlConnectionString && edit.Contract == _contractId &&
            edit.TransportFilterVersion == _summaryTransportFilterVersion && SummaryOptionsStillCurrent(options) &&
            generation == _summaryDraftGeneration && viewGeneration == _summaryViewRestoreGeneration &&
            ReferenceEquals(edit.Cursor, _scopedSummaryCursor) && ReferenceEquals(edit.Owner, _scopedCursor) &&
            (ReferenceEquals(edit.Observed, _summaryFeedObserved) || _summaryFeedObserved is { } observed &&
                observed.Version == edit.Observed.Version && observed.IsCompletedContinuationOf(edit.Observed)) &&
            ReferenceEquals(document, _estimate) && ReferenceEquals(edit.Articles, _scopedSummaryArticles) &&
            ReferenceEquals(edit.Data, _costSummaryData) && ReferenceEquals(baseline, _summaryAggregateBaseline) &&
            ReferenceEquals(amount, _summaryPublishedAmounts) && ReferenceEquals(missing, _summaryMissingIndex) &&
            ReferenceEquals(view, SummaryView) && ReferenceEquals(grid, SummaryGrid) && ReferenceEquals(source, grid.ItemsSource) &&
            grid.Items.Count > 0 && ReferenceEquals(total, grid.Items[grid.Items.Count - 1]) && _summaryMoneyDrafts.Count == 0;
        bool Current() => ReferenceEquals(token, _summarySalePreviewOwner) && SameDisplay();
        // ClearSummarySalePreview detaches its token BEFORE invoking Rejected.
        // A later token, new source or new label must never be repainted by it.
        bool RestoreCurrent() => (_summarySalePreviewOwner is null || ReferenceEquals(token, _summarySalePreviewOwner)) && SameDisplay();
        void Restore()
        {
            if (!RestoreCurrent() || _summaryPaintedGroups.Count != 1 || !_summaryPaintedGroups.Contains(total) ||
                !SummaryAggregateLabels.TryGetValue(total, out var shown) || !ReferenceEquals(shown, label)) return;
            if (PublishSummaryAggregateLabels(SummaryAggregateLabels, _summaryPaintedGroups,
                new Dictionary<SummaryRow, SummaryRow>(ReferenceEqualityComparer.Instance), RestoreCurrent) && RestoreCurrent())
                PaintSummaryTileValues(baseline, missing, publicationCurrent: RestoreCurrent);
        }
        if (!Current()) return;
        token.Cells.Add(outcome => { if (outcome != PendingCellOutcome.Confirmed) Restore(); });
        var labels = new Dictionary<SummaryRow, SummaryRow>(ReferenceEqualityComparer.Instance) { [total] = label };
        if (!PublishSummaryAggregateLabels(SummaryAggregateLabels, _summaryPaintedGroups, labels, Current)) { Restore(); return; }
        // Canonical payable is optional. Only the exact native client header
        // and matching VAT rule permit projecting it before confirmation.
        ContractTotals? payable = null;
        if (edit.Data!.DocumentTotals == document.Totals && _summaryClientHeader is { } client &&
            ReferenceEquals(client.Data, edit.Data) && ReferenceEquals(client.Cursor, edit.Cursor) && client.Nonce == edit.Nonce &&
            client.Basis.Document == document.Totals && _scopedSummaryTotalsRules is { } rules &&
            rules.Has(document.Form, "vat_top") == document.VatTop)
            try
            {
                payable = GmcSmeta.Core.Domain.Totals.WithClientArticles(document.Totals, document.VatTop,
                    next.Data.Extra.Single(e => e.Kind == "trans").Sell, document.Totals.Pnr);
            }
            catch (OverflowException) { /* Exact article figures remain useful without a payable forecast. */ }
        if (!PaintSummaryTileValues(projected, missing, publicationCurrent: Current, provisionalContract: payable)) { Restore(); return; }
        if (payable is { } exact && Current()) PaintSummaryContractPreview(exact, Current);
    }

    internal static string? PreparedSummaryTransportText(SummaryRow row,
        IReadOnlyList<(string Name, decimal Cost, decimal Sell, string Kind)> extras, bool cost, SqlWriteChange change)
    {
        if (row is not { Kind: "extra", IsTransport: true } ||
            change.Expected.Value is not (null or double) || change.Desired.Value is not (null or double) ||
            extras.Where(e => e.Kind == "trans").Take(2).ToArray() is not [var visible] ||
            visible.Name != row.Name) return null;
        try
        {
            var before = change.Expected.Value is double old ? Money.FromDouble(old) : 0m;
            if ((cost ? visible.Cost : visible.Sell) != before ||
                (cost ? row.TotalCostText : row.TotalSellText) != SumText(before)) return null;
            return SumText(change.Desired.Value is double next ? Money.FromDouble(next) : 0m);
        }
        catch (OverflowException) { return null; } // Display conversion never vetoes the writer.
    }

    private Action<PendingCellOutcome>? BeginSummaryDisplay(ScopedSummaryInlineEdit edit, string field, string text,
        IReadOnlyDictionary<long, CostSummaryRow>? money = null,SqlWritePreparedCommand? prepared=null,IReadOnlyList<SqlWritePreparedCommand>? series=null) =>
        BeginSummaryDisplay([edit.Row], row => row.BeginSalePricePreview(text, field,
            money: SummaryMoneyForDisplaySeries(row,money,series??(prepared is null?[]:[prepared]))), () => ScopedSummaryInlineAdmissionCurrent(edit));

    private Action<PendingCellOutcome>? BeginSummaryDisplay(SummaryRow[] rows, string field, string text, Func<bool> current) =>
        BeginSummaryDisplay(rows, row => row.BeginSalePricePreview(text, field), current);

    private Action<PendingCellOutcome>? BeginSummaryDisplay(SummaryRow[] rows,
        Func<SummaryRow, Action<PendingCellOutcome>> begin, Func<bool> current)
    {
        if (rows.Length == 0 || !current()) return null;
        var visit = _summaryFeedVisit;
        var source = SummaryGrid.ItemsSource;
        if (_summarySalePreviewOwner is { } previous)
        {
            ClearSummarySalePreview(previous);
            if (_summarySalePreviewOwner is not null || !current() || !ReferenceEquals(source, SummaryGrid.ItemsSource)) return null;
        }
        var token = _summarySalePreviewOwner = new(new(rows.Length));
        bool Owns() => ReferenceEquals(_summarySalePreviewOwner, token) && visit == _summaryFeedVisit &&
            ReferenceEquals(source, SummaryGrid.ItemsSource);
        try
        {
            foreach (var row in rows)
            {
                var complete = begin(row);
                if (!Owns()) // A synchronous binding callback may have replaced this publication.
                {
                    complete(PendingCellOutcome.Rejected);
                    ClearSummarySalePreview(token);
                    return null;
                }
                token.Cells.Add(complete);
            }
        }
        catch
        {
            // Retire only the exact partial display, never a newer owner.
            ClearSummarySalePreview(token);
            throw;
        }
        return outcome =>
        {
            if (outcome == PendingCellOutcome.Rejected) ClearSummarySalePreview(token);
            else if (Owns()) foreach (var complete in token.Cells) complete(outcome);
        };
    }

    private void ClearSummarySalePreview(SummarySalePreviewOwner? pending)
    {
        if (pending is null || !ReferenceEquals(pending, _summarySalePreviewOwner)) return;
        _summarySalePreviewOwner = null;
        foreach (var complete in pending.Cells) complete(PendingCellOutcome.Rejected);
    }

    // A group in a missing-price filter can change membership after this edit.
    // Do not display a recalculated header for a set that may no longer be the group.
    // Raw source and admitted native operation, never formatted editor text.
    // The caller already owns the actual accepted display slot.
    private decimal? SummaryDisplayRawCents(CostSummaryData? data,long id,CostSummaryRow post,
        IReadOnlyList<SqlWritePreparedCommand> prepared,out bool rawRequired)
    {
        rawRequired=false;
        if(data is null || CaptureSummaryRawProjection(data) is not {} raw ||
            !CostRowPreview.TryGetUniqueById(SummaryDisplayLookup(data).Rows,id,SqlServerCostSummary.PreviewRowId,out var before) ||
            before is null || raw.Publication.For(data,raw.Cursor,before) is not {} initial)return null;
        rawRequired=true;
        if(post.Id!=id || post.SystemId!=before.SystemId || post.Name!=before.Name || post.Unit!=before.Unit ||
            post.Work || post.Kids || post.Fact || !post.ProcurementIdentityKnown || post.NativeProcurementId is not null)return null;
        var sale=prepared.Where(p=>p.Intent.Changes.Any(c=>c.Target.Entity==SqlWriteEntity.Position &&
            c.Target.Id==id && c.Target.Field is "qty" or "price")).ToArray();
        if(sale.Length==0)
            return prepared.Count!=0 && before.Qty==post.Qty && before.UPrice==post.UPrice?initial.Amount:null;
        return raw.Publication.Forecast(data,raw.Cursor,before,sale) is {} next &&
            post.Qty==Money.FromDouble(next.NativeQty) && post.UPrice==Money.FromDouble(next.NativePrice)
            ? next.Amount:null;
    }

    private string? SummaryExpectedSaleText(CostSummaryData? data,long id,CostSummaryRow post,params SqlWritePreparedCommand[] prepared)
    {
        var cents=SummaryDisplayRawCents(data,id,post,prepared,out var required);
        return cents is decimal exact?SumText(exact):required?null:SumText(post.MSell);
    }

    private Lazy<SummaryRow?>? SummaryMoneyForDisplay(SummaryRow row,IReadOnlyDictionary<long,CostSummaryRow>? rows,
        SqlWritePreparedCommand? prepared=null)=>SummaryMoneyForDisplaySeries(row,rows,prepared is null?[]:[prepared]);

    private Lazy<SummaryRow?>? SummaryMoneyForDisplaySeries(SummaryRow row,IReadOnlyDictionary<long,CostSummaryRow>? rows,
        IReadOnlyList<SqlWritePreparedCommand> prepared)
    {
        if(rows is null || rows.Count==0 || _summaryMissingOn && (row.Kind=="system" || row.MemberIds.Length!=1))return null;
        decimal? rawCents=null;
        if(row.Kind=="pos" && row.MemberIds is [var id] && row.PositionId==id && rows.TryGetValue(id,out var post))
        {
            rawCents=SummaryDisplayRawCents(_costSummaryData,id,post,prepared,out var required);
            if(required && rawCents is null)return null; // no guessed raw leaf label
        }
        return new(()=>PreparedSummaryMoneyLabel(row,rows,rawCents));
    }

    internal static SummaryRow? PreparedSummaryMoneyLabel(SummaryRow row, IReadOnlyDictionary<long, CostSummaryRow> images,decimal? rawCents=null)
        => PreparedSummaryMoneyLabel(row.Kind,row.PositionId,row.IsTransport,row.MemberIds,images,rawCents);

    private static SummaryRow? PreparedSummaryMoneyLabel(string kind, long positionId, bool transport, long[] members,
        IReadOnlyDictionary<long, CostSummaryRow> images, decimal? rawCents = null)
    {
        if (kind is not ("pos" or "system") || transport || members.Length == 0 ||
            kind == "pos" && members is [var id] && positionId != id) return null;
        try
        {
            decimal mCost = 0, mSell = 0, wCost = 0, wSell = 0;
            var merged = kind == "pos" && members.Length > 1;
            var cost = new SummaryGroupAccumulator.UniformPrice();
            var sell = new SummaryGroupAccumulator.UniformPrice();
            foreach (var member in members)
            {
                if (!images.TryGetValue(member, out var next) || next.Id != member) return null;
                mCost += next.MCost; mSell += next.MSell; wCost += next.WCost; wSell += next.WSell;
                if (merged) { cost.Add(next.UWcost,false); sell.Add(next.UWsell,false); }
            }
            var label=SetSummaryAmounts(new(),mCost,mSell,wCost,wSell,kind=="pos" && members.Length==1?rawCents:null);
            if (merged) label.MarkupText=SummaryMarkupText(cost.Value,sell.Value);
            return label;
        }
        catch (OverflowException) { return null; }
    }

    // One binding source for the financial columns; no mutable Pending values on the row.
    // The small non-record wrapper also avoids recursive record equality / ToString on its owner.
    private static readonly ConditionalWeakTable<PendingCellDisplay.Edit, Lazy<SummaryRow?>> SummaryQuantityMoney = new();
    public readonly struct SummaryMoneySource(SummaryRow value) { public SummaryRow Value { get; } = value; }

    public sealed partial record SummaryRow
    {
        // Keep transient labels out of record equality, the clipboard, and
        // raw editor bindings. A display row is not a monetary data source.
        private static readonly ConditionalWeakTable<SummaryRow, PriceSlots> SalePreviews = new();
        private sealed class PriceSlots : Dictionary<string, PreviewField>
        {
            internal SummaryRow? Burst;
        }
        private sealed record PreviewField(PendingCellDisplay Display, string? Markup, bool? Marked, Lazy<SummaryRow?>? Money);
        private PriceSlots? Prices => SalePreviews.TryGetValue(this, out var fields) ? fields : null;
        private static readonly ConditionalWeakTable<SummaryRow, SummaryRow> LinkedMoney = new();
        private SummaryRow? SharedMoney => LinkedMoney.TryGetValue(this,out var next)?next:null;
        private bool UnknownPrice => Prices?.Values.Any(slot => slot.Display.Current is not null && !slot.Display.HasForecast) == true;
        private SummaryRow? VisibleBurst => UnknownPrice ? null : SharedMoney ?? Prices?.Burst;
        private SummaryRow? AggregateLeafRates => !UnknownPrice && GroupWorkLeaf(this) &&
            SummaryAggregateLabels.TryGetValue(this,out var label) && GroupWorkLeaf(label) ? label:null;
        internal bool OwnsCrossFinancialMoney(SummaryRow next)=>ReferenceEquals(SharedMoney,next);
        internal void LinkMoney(SummaryRow? next)
        {
            LinkedMoney.Remove(this);
            if (next is not null) LinkedMoney.Add(this, next);
            NotifyIdentityPreview(nameof(PreviewQtyText));
            NotifyBurstColumns();
        }
        internal PendingCellDisplay.Edit? DisplayedPrice(bool sale) => Prices?.GetValueOrDefault(sale ? "m_uprice" : "m_ucost")?.Display.Current;
        internal bool OwnsSalePaint(PendingCellDisplay.Edit edit,bool confirmed) =>
            Prices?.GetValueOrDefault("m_uprice")?.Display.OwnsPaint(edit,confirmed)==true;
        private string PreviewText(string field, string fallback) => Prices?.GetValueOrDefault(field)?.Display.ForecastText ?? fallback;
        internal decimal? MarkupUnitCost { get; init; }
        public string PreviewMarkupText => VisibleBurst?.MarkupText ??
            Prices?.Values.LastOrDefault(k => k.Display.HasForecast && k.Markup is not null)?.Markup ??
            AggregateLeafRates?.MarkupText ?? MarkupText;
        public string PreviewSupplierText => PreviewText("supplier", SupplierText);
        // Inspect the retained originating token's own projection independently of the
        // read-only linked return frame. The link can never supply an editor original.
        internal SummaryRow OwnMoney => UnknownPrice ? this : Prices?.Burst is {} joint ? joint :
            SummaryAggregateLabels.TryGetValue(this, out var group) ? group :
            QuantityPreviews.TryGetValue(this, out var qty) && qty.Current is { } edit &&
            SummaryQuantityMoney.TryGetValue(edit, out var amounts) ? amounts.Value ?? this :
            Prices?.Values.FirstOrDefault(k => k.Display.HasForecast && k.Money is not null)?.Money?.Value ?? this;
        public SummaryMoneySource ShownMoney => new(UnknownPrice ? this : SharedMoney ?? OwnMoney);
        public string PreviewTotalCostText => PreviewText("t_cost", ShownMoney.Value.TotalCostText);
        public string PreviewTotalSellText => PreviewText("t_sell", ShownMoney.Value.TotalSellText);
        private bool PreviewUnitMark(string field, bool fallback) => Prices?.GetValueOrDefault(field) is { } slot && slot.Display.HasForecast
            ? slot.Marked ?? fallback : fallback;
        internal void SetBurstPriceMoney(SummaryRow? exact)
        {
            // A quantity-only financial prefix also owns a joint image. Keep
            // it in the existing row slots so a refused/unknown predecessor
            // can mask a newer quantity projection until true readback.
            var fields=Prices;
            if(fields is null)
            {
                if(exact is null)return;
                fields=SalePreviews.GetValue(this,static _=>new());
            }
            if(ReferenceEquals(fields.Burst,exact))return;
            fields.Burst = exact;
            NotifyIdentityPreview(nameof(PreviewQtyText));
            NotifyBurstColumns();
        }

        private void NotifyBurstColumns()
        {
            foreach (var column in new[] { "m_ucost", "m_uprice", "w_ucost", "w_usell" }) NotifySalePricePreview(column);
            NotifyMoneyPreview();
        }

        public bool PreviewCostMark => VisibleBurst?.CostMark ?? PreviewUnitMark("m_ucost", AggregateLeafRates?.CostMark ?? CostMark);
        public bool PreviewPriceMark => VisibleBurst?.PriceMark ?? PreviewUnitMark("m_uprice", AggregateLeafRates?.PriceMark ?? PriceMark);
        public bool PreviewWorkCostMark => VisibleBurst?.WorkCostMark ?? PreviewUnitMark("w_ucost", AggregateLeafRates?.WorkCostMark ?? WorkCostMark);
        public bool PreviewWorkSellMark => VisibleBurst?.WorkSellMark ?? PreviewUnitMark("w_usell", AggregateLeafRates?.WorkSellMark ?? WorkSellMark);
        public string PreviewCostText => HistoryInputText(this,"purchase_price") ?? VisibleBurst?.CostUnitText ?? PreviewText("m_ucost", AggregateLeafRates?.CostUnitText ?? CostUnitText);
        public string PreviewWorkCostText => VisibleBurst?.WorkCostText ?? PreviewText("w_ucost", AggregateLeafRates?.WorkCostText ?? WorkCostText);
        public string PreviewWorkSellText => VisibleBurst?.WorkSellText ?? PreviewText("w_usell", AggregateLeafRates?.WorkSellText ?? WorkSellText);
        public string PreviewSalePriceText => HistoryInputText(this,"price") ?? VisibleBurst?.PriceUnitText ?? PreviewText("m_uprice", AggregateLeafRates?.PriceUnitText ?? PriceUnitText);

        internal Action<PendingCellOutcome> BeginSalePricePreview(string text, string field = "m_uprice", string? markup = null, bool? marked = null,
            Lazy<SummaryRow?>? money = null)
        {
            var fields = SalePreviews.GetValue(this, static _ => new());
            var previous = fields.GetValueOrDefault(field);
            var slot = previous?.Display ?? new PendingCellDisplay();
            fields[field] = new(slot, markup, marked, money);
            var edit = slot.Begin(text);
            NotifySalePricePreview(field);
            if (money is not null || previous?.Money is not null) NotifyMoneyPreview();
            return outcome =>
            {
                if (!slot.Complete(edit, outcome) || outcome == PendingCellOutcome.Confirmed) return;
                if (outcome == PendingCellOutcome.Rejected) fields.Remove(field);
                NotifySalePricePreview(field);
                if (money is not null || outcome == PendingCellOutcome.Uncertain) NotifyBurstColumns();
            };
        }

        internal void ClearSalePricePreview()
        {
            if (Prices is not { } fields) return;
            var prior = fields.ToArray();
            fields.Clear();
            fields.Burst = null;
            foreach (var (field, entry) in prior)
                if (entry.Display.Clear()) NotifySalePricePreview(field);
            NotifyMoneyPreview();
        }

        private void NotifyMoneyPreview()
        {
            try { Notify(nameof(ShownMoney)); Notify(nameof(PreviewTotalCostText)); Notify(nameof(PreviewTotalSellText)); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }

        private void NotifyAggregateLeafRates()
        {
            try
            {
                Notify(nameof(PreviewCostMark)); Notify(nameof(PreviewPriceMark));
                Notify(nameof(PreviewCostText)); Notify(nameof(PreviewSalePriceText));
                Notify(nameof(PreviewWorkCostMark)); Notify(nameof(PreviewWorkSellMark));
                Notify(nameof(PreviewWorkCostText)); Notify(nameof(PreviewWorkSellText));
                Notify(nameof(PreviewMarkupText));
            }
            catch(Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }

        private void NotifySalePricePreview(string field)
        {
            try
            {
                if (field == "m_ucost") Notify(nameof(PreviewCostMark));
                if (field == "m_uprice") Notify(nameof(PreviewPriceMark));
                if (field == "w_ucost") Notify(nameof(PreviewWorkCostMark));
                if (field == "w_usell") Notify(nameof(PreviewWorkSellMark));
                if (field is "w_usell" or "w_ucost") Notify(nameof(PreviewMarkupText));
                Notify(field switch
                {
                    "supplier" => nameof(PreviewSupplierText), "t_cost" => nameof(PreviewTotalCostText),
                    "t_sell" => nameof(PreviewTotalSellText), "m_ucost" => nameof(PreviewCostText),
                    "w_ucost" => nameof(PreviewWorkCostText), "w_usell" => nameof(PreviewWorkSellText),
                    _ => nameof(PreviewSalePriceText)
                });
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }
}
