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
        ids.Count is >=1 and <=SqlPurchasePriceKeyCommand.MaxOwnedPositions && ids.Distinct().Count()==ids.Count && ids.All(id=>
            originals.Numbers.TryGetValue((id,"work_sell"),out var sell) &&
            originals.Numbers.TryGetValue((id,"work_cost"),out var cost) &&
            sell.ContractId==_contractId && sell.Identity.ObjectId==_objectId && sell.Identity.ProtocolEpoch==cursor.ProtocolEpoch &&
            sell.Identity is {Schema32Fixture:true,ParentId:null,StageSourceId:null,ComponentNumeric:false} &&
            (_doc.CompanyId is null ? sell.Identity.NumericOwner is null : sell.Identity.NumericOwner is {} owner &&
                owner.CompanyId==_doc.CompanyId && SqlNoteWriteBaseline.IsIndependentNumericOwner(owner)) &&
            SqlPlainPositionRead.SameIdentity(sell.Identity,cost.Identity));

    private static (SqlScopedNumericCell Sell,SqlScopedNumericCell Cost)[] SummaryNativeMarkupPairs(
        ScopedCells originals,IEnumerable<long> ids) => ids.Select(id=>
            (originals.Numbers[(id,"work_sell")],originals.Numbers[(id,"work_cost")])).ToArray();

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
            try
            {
                var input = dialog.Percent.ToString(CultureInfo.InvariantCulture);
                var prepared = PrepareScopedSummarySupplierMarkup(edit, input);
                await SubmitPreparedSummaryMarkupAsync(edit, prepared, input, Current);
            }
            catch (Exception ex) { if (Current()) SetStatus(ex.Message, true); }
        };
        return item;
    }

    private Task SubmitPreparedSummaryMarkupAsync(ScopedSummaryInlineEdit edit, SqlWritePreparedCommand prepared,
        string input, Func<bool> current) =>
        SubmitPreparedSummaryMarkupAsync(prepared, edit.MemberIds, edit.Row.Name, input, current, edit.Row);

    private Task SubmitPreparedSummaryMarkupAsync(SqlWritePreparedCommand prepared, long[] ids, string caption,
        string input, Func<bool> current, SummaryRow? hit = null, Func<bool>? displayCurrent = null)
    {
        Action<PendingCellOutcome>? pending = null;
        return SubmitScopedCellAsync(prepared, ids, caption, "markup", input, ownerBeforeAdmission: current,
            cellOutcome: outcome => NotifyPendingCellOutcome(pending, outcome), displayAccepted: () =>
            {
                if (!current()) return;
                if (displayCurrent?.Invoke() == false) return;
                var members = ids.ToHashSet();
                var prices = prepared.Intent.Changes.Where(c => c.Target.Entity == SqlWriteEntity.Position &&
                    c.Target.Field == "work_sell" && members.Contains(c.Target.Id) && c.Desired.Value is null or double)
                    .ToDictionary(c => c.Target.Id, c => c.Desired.Value is double value ? Money.FromDouble(value) : (decimal?)null);
                if (prices.Count == 0) return;
                var money = _costSummaryData is { } data ? SqlServerCostSummary.PreparedMoneyRows(SummaryDisplayLookup(data), ids, prepared.Intent.Changes) : null;
                IEnumerable<SummaryRow> candidates = hit is { Kind: "pos" } ? [hit] : SummaryGrid.Items.OfType<SummaryRow>();
                var labels = new Dictionary<SummaryRow, (string Sell, string? Markup)>(ReferenceEqualityComparer.Instance);
                foreach (var row in candidates)
                    if (PreparedSummaryMarkupLabel(row, prices) is { } label) labels[row] = label;
                pending = BeginSummaryDisplay(labels.Keys.ToArray(), row =>
                    row.BeginSalePricePreview(labels[row].Sell, "w_usell", labels[row].Markup, marked: false, money: SummaryMoneyForDisplay(row, money, prepared)),
                    () => current() && displayCurrent?.Invoke() != false);
                pending = WithSummaryAggregate(pending, prepared, money);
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
