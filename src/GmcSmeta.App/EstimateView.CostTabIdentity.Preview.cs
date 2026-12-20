using System.Runtime.CompilerServices;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Do not change Name/Unit: they still identify the native row to editing,
    // grouping, search, export and FIFO admission. Only the cell paints this value.
    private static readonly ConditionalWeakTable<object, PendingCellDisplay> IdentityNamePreviews = new();
    private static readonly ConditionalWeakTable<object, PendingCellDisplay> IdentityUnitPreviews = new();
    private sealed record CostTabIdentityPreview(object Row, bool IsName, PendingCellDisplay Display, PendingCellDisplay.Edit Edit)
    {
        internal bool Settled { get; set; }
        internal bool Materials => Row is MaterialsRow;
    }
    private CostTabIdentityPreview? _costTabIdentityPreview;

    private Action<PendingCellOutcome> BeginCostTabIdentityPreview(object row, string field, string text)
    {
        ClearCostTabIdentityPreview(_costTabIdentityPreview);
        var isName = field == "name";
        var slots = isName ? IdentityNamePreviews : IdentityUnitPreviews;
        var display = slots.GetValue(row, static _ => new());
        var pending = _costTabIdentityPreview = new(row, isName, display, display.Begin(text));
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
            if (pending.Row is MaterialsRow materials) materials.NotifyIdentityPreview(pending.IsName);
            else if (pending.Row is SummaryRow summary) summary.NotifyIdentityPreview(pending.IsName);
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }

    public sealed partial class MaterialsRow
    {
        public string PreviewIdentityName => IdentityNamePreviews.TryGetValue(this, out var slot) ? slot.Text ?? Name : Name;
        public string PreviewIdentityUnit => IdentityUnitPreviews.TryGetValue(this, out var slot) ? slot.Text ?? Unit : Unit;

        internal void NotifyIdentityPreview(bool isName)
        {
            PropertyChanged?.Invoke(this, new(isName ? nameof(PreviewIdentityName) : nameof(PreviewIdentityUnit)));
            if (isName) PropertyChanged?.Invoke(this, new(nameof(NameTooltip)));
        }
    }

    public sealed partial record SummaryRow
    {
        public string PreviewIdentityName => IdentityNamePreviews.TryGetValue(this, out var slot) ? slot.Text ?? Name : Name;
        public string PreviewIdentityUnit => IdentityUnitPreviews.TryGetValue(this, out var slot) ? slot.Text ?? Unit : Unit;

        internal void NotifyIdentityPreview(bool isName) => Notify(isName ? nameof(PreviewIdentityName) : nameof(PreviewIdentityUnit));
    }
}
