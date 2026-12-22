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
    private CostTabIdentityPreview? _costTabIdentityPreview;

    private Action<PendingCellOutcome> BeginCostTabIdentityPreview(object row, string field, string text)
    {
        ClearCostTabIdentityPreview(_costTabIdentityPreview);
        var (slots, property) = field switch
        {
            "name" => (IdentityNamePreviews, nameof(MaterialsRow.PreviewIdentityName)),
            "unit" => (IdentityUnitPreviews, nameof(MaterialsRow.PreviewIdentityUnit)),
            "qty" => (QuantityPreviews, nameof(MaterialsRow.PreviewQtyText)),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
        var display = slots.GetValue(row, static _ => new());
        var pending = _costTabIdentityPreview = new(row, property, display, display.Begin(text));
        NotifyCostTabIdentityPreview(pending);
        return outcome =>
        {
            if (!ReferenceEquals(_costTabIdentityPreview, pending)) return;
            if (outcome == PendingCellOutcome.Rejected) ClearCostTabIdentityPreview(pending);
            else pending.Settled = display.Complete(pending.Edit, outcome);
        };
    }

    private CostTabIdentityPreview? CaptureCostTabIdentityReadback(bool materials) =>
        _costTabIdentityPreview is { Settled: true } pending && pending.Materials == materials &&
        !_scopedWritePending && _scopedUnresolved is null && Volatile.Read(ref _pendingWrites) == 0 ? pending : null;

    private void ClearCostTabIdentityPreviewForTab(bool materials)
    {
        if (_costTabIdentityPreview is { } pending && pending.Materials == materials)
            ClearCostTabIdentityPreview(pending);
    }

    private void ClearCostTabIdentityPreview(CostTabIdentityPreview? pending)
    {
        if (pending is null || !ReferenceEquals(_costTabIdentityPreview, pending)) return;
        _costTabIdentityPreview = null;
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
        public string PreviewQtyText => QuantityPreviews.TryGetValue(this, out var slot) ? slot.Text ?? QtyText : QtyText;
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
        public string PreviewQtyText => QuantityPreviews.TryGetValue(this, out var slot) ? slot.Text ?? QtyText : QtyText;
        public string PreviewIdentityName => IdentityNamePreviews.TryGetValue(this, out var slot) ? slot.Text ?? Name : Name;
        public string PreviewIdentityUnit => IdentityUnitPreviews.TryGetValue(this, out var slot) ? slot.Text ?? Unit : Unit;

        internal void NotifyIdentityPreview(string property) => Notify(property);
    }
}
