using System.Runtime.CompilerServices;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // The editor, grouping, export and FIFO keep the original snapshot; only the cell paints the pending value.
    private static readonly ConditionalWeakTable<object, PendingCellDisplay> IdentityNamePreviews = new();
    private static readonly ConditionalWeakTable<object, PendingCellDisplay> IdentityUnitPreviews = new();
    private static readonly ConditionalWeakTable<object, PendingCellDisplay> QuantityPreviews = new();
    private sealed record CostTabIdentityPreview(object Row, string DisplayProperty, PendingCellDisplay Display, PendingCellDisplay.Edit Edit)
    {
        internal bool Settled { get; set; }
        internal bool Materials => Row is MaterialsRow;
    }
    // A display belongs to exactly one row reference and field. A late outcome
    // may settle its token, never the next edit or a second visible row.
    private readonly Dictionary<PendingCellDisplay, CostTabIdentityPreview> _costTabPreviews = new();

    private Action<PendingCellOutcome> BeginCostTabIdentityPreview(object row, string field, string text, Lazy<SummaryRow?>? summaryMoney = null)
    {
        var (slots, property) = field switch
        {
            "name" => (IdentityNamePreviews, nameof(MaterialsRow.PreviewIdentityName)),
            "unit" => (IdentityUnitPreviews, nameof(MaterialsRow.PreviewIdentityUnit)),
            "qty" => (QuantityPreviews, nameof(MaterialsRow.PreviewQtyText)),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
        var display = slots.GetValue(row, static _ => new());
        var pending = _costTabPreviews[display] = new(row, property, display, display.Begin(text));
        if (summaryMoney is not null) SummaryQuantityMoney.Add(pending.Edit, summaryMoney);
        NotifyCostTabIdentityPreview(pending);
        return outcome =>
        {
            if (!_costTabPreviews.TryGetValue(display, out var current) || !ReferenceEquals(current, pending)) return;
            if (outcome == PendingCellOutcome.Rejected) ClearCostTabIdentityPreview(pending);
            else pending.Settled = display.Complete(pending.Edit, outcome);
        };
    }

    private CostTabIdentityPreview[]? CaptureCostTabIdentityReadback(bool materials) =>
        _costTabPreviews.Count != 0 && !_scopedWritePending && _scopedUnresolved is null && Volatile.Read(ref _pendingWrites) == 0
            ? _costTabPreviews.Values.Where(p => p.Settled && p.Materials == materials).ToArray() : null;

    private void ClearCostTabIdentityPreviewForTab(bool? materials = null) =>
        ClearCostTabIdentityPreview(_costTabPreviews.Values.Where(p => materials is null || p.Materials == materials).ToArray());

    private void ClearCostTabIdentityPreview(CostTabIdentityPreview[]? captured)
    {
        if (captured is not null) foreach (var pending in captured) ClearCostTabIdentityPreview(pending);
    }

    private void ClearCostTabIdentityPreview(CostTabIdentityPreview pending)
    {
        if (!_costTabPreviews.TryGetValue(pending.Display, out var current) || !ReferenceEquals(current, pending)) return;
        _costTabPreviews.Remove(pending.Display);
        if (pending.Display.Complete(pending.Edit, PendingCellOutcome.Rejected))
            NotifyCostTabIdentityPreview(pending);
    }

    private static void NotifyCostTabIdentityPreview(CostTabIdentityPreview pending)
    {
        try
        {
            if (pending.Row is MaterialsRow materials) materials.NotifyIdentityPreview(pending.DisplayProperty);
            else if (pending.Row is SummaryRow summary) summary.NotifyIdentityPreview(pending.DisplayProperty);
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }

    public sealed partial class MaterialsRow
    {
        public string PreviewQtyText => HistoryInputText(this,"qty") ?? (QuantityPreviews.TryGetValue(this, out var slot) ? slot.Text : null) ?? _linkedMoney?.QtyText ?? QtyText;
        public string PreviewIdentityName => IdentityNamePreviews.TryGetValue(this, out var slot) ? slot.Text ?? Name : Name;
        public string PreviewIdentityUnit => IdentityUnitPreviews.TryGetValue(this, out var slot) ? slot.Text ?? Unit : Unit;

        internal void NotifyIdentityPreview(string property)
        {
            PropertyChanged?.Invoke(this, new(property));
            if (property == nameof(PreviewIdentityName)) PropertyChanged?.Invoke(this, new(nameof(NameTooltip)));
        }
    }

    public sealed partial record SummaryRow
    {
        public string PreviewQtyText => HistoryInputText(this,"qty") ?? (QuantityPreviews.TryGetValue(this, out var slot) ? slot.Text : null) ?? VisibleBurst?.QtyText ?? QtyText;
        public string PreviewIdentityName => IdentityNamePreviews.TryGetValue(this, out var slot) ? slot.Text ?? Name : Name;
        public string PreviewIdentityUnit => IdentityUnitPreviews.TryGetValue(this, out var slot) ? slot.Text ?? Unit : Unit;

        internal void NotifyIdentityPreview(string property)
        {
            Notify(property);
            if (property == nameof(PreviewQtyText)) NotifyMoneyPreview();
        }
    }
}
