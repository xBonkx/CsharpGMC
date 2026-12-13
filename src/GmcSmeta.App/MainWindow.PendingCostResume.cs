using GmcSmeta.Core;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    private bool TryResumePendingCostQueue(DocRow doc, EstimateView cached)
    {
        if (!cached.MatchesDocumentMetadata(doc) ||
            !cached.TryPreparePendingCostResume(this, _sqlConnectionString!)) return false;
        _selectedObject = null;
        _openDocumentId = doc.Id;
        cached.IsEnabled = true;
        ShowPage(cached);
        _estimateCacheOrder.Remove(doc.Id);
        _estimateCacheOrder.AddFirst(doc.Id);
        SynchronizeNavigation(doc);
        StartupTrace.Mark("estimate_cache_resume_owned_cost_queue");
        SetEstimateStatus($"{doc.Title} · сохранение в фоне…", false);
        return true;
    }
}
