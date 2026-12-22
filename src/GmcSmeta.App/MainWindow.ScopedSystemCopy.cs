using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    internal DocRow[] ScopedSystemCopyDestinations(DocRow source, EstimateView page) =>
        CaptureScopedRateDonors(source,page).Values.Where(d => !d.Locked && CanStartDocumentMutation(d)).ToArray();

    internal bool ScopedSystemCopyDestinationCurrent(DocRow source, EstimateView page, DocRow target) =>
        ScopedShellNonce == page.ScopedNonce && ScopedRateDonorCurrent(source,target,page) && !target.Locked &&
        CanStartDocumentMutation(target);

    internal bool ScopedSystemCopyHistoryTargetCurrent(DocRow source, EstimateView page, long target) =>
        _docs.FirstOrDefault(d => d.Id == target) is { } doc && ScopedSystemCopyDestinationCurrent(source,page,doc);
}
