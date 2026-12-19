using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    internal IReadOnlyDictionary<int, DocRow> CaptureScopedRateDonors(DocRow target, EstimateView page)
    {
        if (!ScopedRateTargetCurrent(target, page)) return new Dictionary<int, DocRow>();
        return _docs.Where(d => d.Id != target.Id && d.ObjectId == target.ObjectId &&
                SqlServerRateTransfer.IsOwnedOrdinaryRateKp(d))
            .OrderByDescending(d => d.Order).ThenByDescending(d => d.Id).ToDictionary(d => d.Id);
    }

    private bool ScopedRateTargetCurrent(DocRow target, EstimateView page) =>
        ScopedShellNonce is not null && CurrentMode != NavigationMode.Archive &&
        SqlServerRateTransfer.IsOwnedOrdinaryRateKp(target) && !target.Locked &&
        IsCurrentEstimatePage(target.Id, target.ObjectId, page) && DocumentLocallyCurrent(target) &&
        _objects.Any(o => o.Id == target.ObjectId && !o.Archived);

    internal bool ScopedRateDonorCurrent(DocRow target, DocRow donor, EstimateView page) =>
        ScopedRateTargetCurrent(target, page) &&
        donor.Id != target.Id && donor.ObjectId == target.ObjectId &&
        SqlServerRateTransfer.IsOwnedOrdinaryRateKp(donor) && DocumentLocallyCurrent(donor);
}
