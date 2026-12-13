namespace GmcSmeta.App;

public partial class MainWindow
{
    // Pending views are pinned by the existing cache eviction policy. An accepted write belongs
    // to that exact view, not whichever document is now selected in the shell.
    internal bool OwnsAcceptedCostWrite(EstimateView page, int contract, int objectId) =>
        SqlWritesEnabled && !_startupClosed &&
        _estimateCache.TryGetValue(contract, out var owned) && ReferenceEquals(owned, page) &&
        _objects.Any(o => o.Id == objectId && !o.Archived) &&
        _docs.Any(d => d.Id == contract && d.ObjectId == objectId && !d.StageRest && !d.IsKpArchived);
}
