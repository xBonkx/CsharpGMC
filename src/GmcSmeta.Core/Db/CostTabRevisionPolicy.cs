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

    public sealed record ConfirmedSnapshot<T>(T Data, CellWriteBaseline Baseline, string Revision, bool Independent);

    // One readback fence for all cost tabs. Call on the existing SQL worker
    // with the same connection for all three readers. No writes or revision
    // substitution for pending edits; no projection publication here.
    public static ConfirmedSnapshot<T>? ReadConfirmedSnapshot<T>(int contractId, string expected,
        CellWriteBaseline? committed, UndoSnapshot? writtenSince, Func<string?> readRevision,
        Func<T> readData, Func<CellWriteBaseline?> readBaseline,
        Func<CellWriteBaseline, string, (bool Success, T Data)>? projectCommitted = null)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var head = readRevision();
            if (string.IsNullOrWhiteSpace(head) || (head != expected && committed is null)) break;
            var reuse = CanReuseCommittedBaseline(contractId, expected, head, committed);
            // An audited pure projection may consume the actual SQL receipt
            // only while its revision is still current. Never use a hybrid
            // queue baseline or skip the second revision read.
            var projected = reuse && committed is not null && committed.Snapshot.IsSqlReadback && projectCommitted is not null
                ? projectCommitted(committed, head) : default;
            var data = projected.Success ? projected.Data : readData();
            var baseline = reuse ? committed : readBaseline();
            if (head != readRevision()) continue;
            var unchanged = head == expected || committed?.MatchesDocument(baseline) == true;
            if (baseline is null || baseline.ContractId != contractId || (!unchanged &&
                committed?.AcceptsIndependentReadback(writtenSince, baseline) != true)) break;
            return new(data, baseline, head, !unchanged);
        }
        return null;
    }

    // A fully published parent estimate can supply the same immutable
    // comparison image to a cost tab, but never a hybrid queue baseline.
    // The caller must capture it before starting the worker and keep the
    // existing SQL revision fence around the financial projection.
    public static bool CanReusePublishedBaseline(int contractId, string expected,
        string published, string baselineRevision, CellWriteBaseline? baseline, bool forced, bool settled) =>
        settled && !forced && baseline is not null && baseline.ContractId == contractId &&
        !string.IsNullOrWhiteSpace(expected) && expected == published && expected == baselineRevision;

    public static bool CanPublish(string expected, string current, string observed, int pendingWrites) =>
        pendingWrites == 0 && !string.IsNullOrWhiteSpace(expected) && expected == current && expected == observed;

    public static bool NeedsParentReadback(string expected, string current, string observed, int pendingWrites) =>
        pendingWrites == 0 && expected == current && !string.IsNullOrWhiteSpace(observed) && observed != current;
}
