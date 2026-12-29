using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class EstimateView
{
    // Only the already-admitted native price prefix may overlap an independent
    // document copy. Match its actual prepared scopes, not guessed row IDs.
    internal bool CanAdmitIndependentShellCopy(SqlWritePreparedCommand copy) =>
        CanTransferDocument || CanKeepMountedDuringIndependentKpTrash && CanStartIndependentShellReceipt &&
        _scopedCellBurst is { Running: true, Accepted.Count: > 0 } burst &&
        CanRetainIndependentShellReceipt(burst) &&
        burst.Accepted.All(input => !input.Command.DomainScope.ConflictsWith(copy.DomainScope));
}