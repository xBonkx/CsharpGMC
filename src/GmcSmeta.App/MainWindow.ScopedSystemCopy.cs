using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class MainWindow
{
    internal DocRow[] ScopedSystemCopyDestinations(DocRow source, EstimateView page) =>
        CaptureScopedRateDonors(source,page,allowOtherObjects:true,systemCopy:true).Values.Where(d => !d.Locked && CanStartDocumentMutation(d)).ToArray();

    internal bool ScopedSystemCopyDestinationCurrent(DocRow source, EstimateView page, DocRow target) =>
        ScopedShellNonce == page.ScopedNonce && ScopedRateDonorCurrent(source,target,page,allowOtherObjects:true,systemCopy:true) && !target.Locked &&
        CanStartDocumentMutation(target);

    internal bool ScopedSystemCopyHistoryTargetCurrent(DocRow source, EstimateView page, SqlSystemCopyCommand copy) =>
        _docs.FirstOrDefault(d => d.Id == copy.OtherContract) is { } target &&
        copy.OwnsHistoryDestination(source.Id,source.ObjectId,target.Id,target.ObjectId) &&
        ScopedSystemCopyDestinationCurrent(source,page,target);
}
