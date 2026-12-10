namespace GmcSmeta.Core.Db;

public static class CostTabRevisionPolicy
{
    public static bool CanReuse(string expected, string cached, string observed, bool forced) =>
        !forced && !string.IsNullOrWhiteSpace(expected) && expected == cached && expected == observed;

    // Only the transaction's committed full image, never the hybrid queue
    // comparison baseline. The caller must fence the financial read with
    // both before/after revision reads; a changed revision needs full CAS.
    public static bool CanReuseCommittedBaseline(int contractId, string expected, string observed,
        CellWriteBaseline? committed) =>
        committed is not null && committed.ContractId == contractId &&
        !string.IsNullOrWhiteSpace(expected) && expected == observed;

    public static bool CanPublish(string expected, string current, string observed, int pendingWrites) =>
        pendingWrites == 0 && !string.IsNullOrWhiteSpace(expected) && expected == current && expected == observed;

    public static bool NeedsParentReadback(string expected, string current, string observed, int pendingWrites) =>
        pendingWrites == 0 && expected == current && !string.IsNullOrWhiteSpace(observed) && observed != current;
}
