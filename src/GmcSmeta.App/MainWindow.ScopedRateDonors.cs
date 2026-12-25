using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    internal IReadOnlyDictionary<int, DocRow> CaptureScopedRateDonors(DocRow target, EstimateView page, bool allowOtherObjects = false, bool systemCopy = false)
    {
        if (!ScopedRateTargetCurrent(target, page, systemCopy)) return new Dictionary<int, DocRow>();
        var active = allowOtherObjects ? _objects.Where(o => !o.Archived).Select(o => o.Id).ToHashSet() : null;
        return _docs.Where(d => d.Id != target.Id && (d.ObjectId == target.ObjectId || active?.Contains(d.ObjectId) == true) &&
                SqlServerRateTransfer.IsOwnedOrdinaryRateKp(d) && DocumentLocallyCurrent(d) && CanStartDocumentMutation(d))
            .OrderByDescending(d => d.Order).ThenByDescending(d => d.Id).ToDictionary(d => d.Id);
    }

    private bool ScopedRateTargetCurrent(DocRow target, EstimateView page, bool systemCopy) =>
        ScopedShellNonce is not null && CurrentMode != NavigationMode.Archive &&
        SqlServerRateTransfer.IsOwnedOrdinaryRateKp(systemCopy ? target with { StageOf = null } : target) && !target.Locked &&
        IsCurrentEstimatePage(target.Id, target.ObjectId, page) && DocumentLocallyCurrent(target) &&
        _objects.Any(o => o.Id == target.ObjectId && !o.Archived);

    internal bool ScopedRateDonorCurrent(DocRow target, DocRow donor, EstimateView page, bool allowOtherObjects = false, bool systemCopy = false) =>
        ScopedRateTargetCurrent(target, page, systemCopy) &&
        donor.Id != target.Id && (donor.ObjectId == target.ObjectId ||
            allowOtherObjects && _objects.Any(o => o.Id == donor.ObjectId && !o.Archived)) &&
        SqlServerRateTransfer.IsOwnedOrdinaryRateKp(donor) && DocumentLocallyCurrent(donor) && CanStartDocumentMutation(donor);
}
