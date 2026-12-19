using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    // Bound to the exact forward selection and unsigned acts whose smr_amount
    // the positional projection can own. No full-graph equality is needed to
    // identify independent unselected rows.
    private SummaryMarkupHistory? summaryMarkup { get; init; }
    internal bool IsSummaryMarkupHistory => summaryMarkup is not null;

    private sealed record SummaryMarkupHistory(long[] Selected, long[] Updated, long[] Acts);

    internal sealed record SummaryHistoryBasis(SqlFinancialGraphOriginal Original);

    // Call while capturing the displayed Snapshot/FIFO owner. Do not adopt a
    // newer unshown basis between confirmation and queue admission.
    internal SummaryHistoryBasis ReadSummaryMarkupHistoryBasis(SqlConnection conn, SqlTransaction tx, string nonce)
    {
        RequireSummaryMarkupSnapshot(conn, tx);
        var current = SqlFinancialGraphOriginal.Capture(conn, tx, original.Identity.ContractId, nonce);
        RequireSummaryMarkupOwner(current);
        return new(current);
    }

    internal SqlFinancialGraphCommand CreateSummaryMarkupHistoryInverse(Guid session,
        SqlWriteExecutionResult result, Guid operation, SummaryHistoryBasis current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var spec = RequireSummaryMarkupOwner(current.Original);
        RequireSummaryMarkupSpec(spec);
        var reverse = SqlWriteUndoStep.FromConfirmed(session, Intent, result).CreateInverse(operation, Kind);
        var fresh = current.Original;
        if (reverse.Changes.Count == 0) throw SummaryHistoryConflict();
        var selected = spec.Selected.ToHashSet();
        var acts = spec.Acts.ToHashSet();

        foreach (var change in reverse.Changes)
        {
            var cell = change.Target;
            if (!IsSummaryHistoryTarget(selected, acts, cell) ||
                !fresh.Graph.Cells.TryGetValue(cell, out var applied) || !applied.Equals(change.Expected) ||
                !expected.Cells.TryGetValue(cell, out var post) || !post.Equals(change.Expected) ||
                !original.Graph.Cells.TryGetValue(cell, out var pre) || !pre.Equals(change.Desired))
                throw SummaryHistoryConflict();
        }

        RequireSummaryMarkupDependencies(fresh, spec);

        var cells = fresh.Graph.Cells.ToDictionary(p => p.Key, p => p.Value);
        // Restore only the exact physical receipt delta, never today's derived
        // result, and keep independent unselected changes in the current basis.
        foreach (var change in reverse.Changes) cells[change.Target] = change.Desired;
        var target = new SqlLinkedFinancialGraph.Snapshot(fresh.Graph.OwnerId, cells);
        return new(fresh, target, operation, session, null, inverse: true, externalGuard: externalGuard,
            extraDependencies: extraDependencies, witnesses: reverse.Changes, numberedMainPrice: numberedMainPrice)
            { summaryMarkup = spec };
    }

    // The exact receipt targets must match the command target and the current
    // publication Snapshot. Independent unselected position drift is allowed;
    // selected rows and their real calculation dependencies stay guarded.
    internal bool MatchesSummaryMarkupHistoryReadback(SqlConnection conn, SqlTransaction tx,
        SqlFinancialGraphOriginal current, SqlWriteReceipt receipt)
    {
        RequireSummaryMarkupSnapshot(conn, tx);
        return MatchesSummaryMarkupHistoryEvidence(current, receipt);
    }

    internal bool MatchesSummaryMarkupHistoryEvidence(SqlFinancialGraphOriginal current, SqlWriteReceipt receipt)
    {
        if (summaryMarkup is not { } spec ||
            receipt.OperationId != Intent.OperationId || receipt.ClientSessionId != Intent.ClientSessionId ||
            receipt.RequestFingerprint != Intent.RequestFingerprint ||
            receipt.Changes.Count != Intent.Changes.Count)
            return false;
        try
        {
            RequireSummaryMarkupSpec(spec);
            _ = RequireSummaryMarkupOwner(current);
            RequireSummaryMarkupDependencies(current, spec);
            var selected = spec.Selected.ToHashSet();
            var acts = spec.Acts.ToHashSet();
            for (var i = 0; i < receipt.Changes.Count; i++)
            {
                var applied = receipt.Changes[i];
                if (applied.Target != Intent.Changes[i].Target ||
                    !IsSummaryHistoryTarget(selected, acts, applied.Target) ||
                    !expected.Cells.TryGetValue(applied.Target, out var intended) ||
                    !intended.Equals(applied.After) ||
                    !current.Graph.Cells.TryGetValue(applied.Target, out var actual) ||
                    !actual.Equals(applied.After))
                    return false;
            }
            return true;
        }
        catch (SqlWriteDependencyException) { return false; }
    }

    private static bool IsSummaryHistoryTarget(IReadOnlySet<long> selected, IReadOnlySet<long> acts,
        SqlWriteTarget cell) =>
        cell.Entity switch
        {
            SqlWriteEntity.Position when cell.Field == "work_sell" => selected.Contains(cell.Id),
            SqlWriteEntity.Act when cell.Field == "smr_amount" => acts.Contains(cell.Id),
            _ => false
        };

    private SummaryMarkupHistory RequireSummaryMarkupOwner(SqlFinancialGraphOriginal current)
    {
        if (summaryMarkup is not { } spec || current.FixtureNonce != FixtureNonce ||
            original.FixtureNonce != FixtureNonce || current.Identity != original.Identity ||
            current.Graph.OwnerId != original.Identity.ContractId || original.Identity.Locked)
            throw SummaryHistoryConflict();
        return spec;
    }

    private static void RequireSummaryMarkupSpec(SummaryMarkupHistory spec)
    {
        var selected = spec.Selected.ToHashSet();
        if (spec.Selected.Length is < 1 or > WorkPriceBatchPolicy.MaxBatchRows ||
            selected.Count != spec.Selected.Length || selected.Any(id => id <= 0) ||
            spec.Updated.Any(id => !selected.Contains(id)) ||
            spec.Updated.Distinct().Count() != spec.Updated.Length ||
            spec.Acts.Any(id => id <= 0) || spec.Acts.Distinct().Count() != spec.Acts.Length)
            throw SummaryHistoryConflict();
    }

    private void RequireSummaryMarkupDependencies(SqlFinancialGraphOriginal fresh, SummaryMarkupHistory spec)
    {
        var owner = original.Identity.ContractId;
        var expectedGraph = expected;
        var current = fresh.Graph;
        if (expectedGraph.OwnerId != current.OwnerId ||
            expectedGraph.Cells.Count != current.Cells.Count ||
            expectedGraph.Cells.Keys.Any(key => !current.Cells.ContainsKey(key)))
            throw SummaryHistoryConflict();

        var selected = spec.Selected.ToHashSet();
        var updated = spec.Updated.ToHashSet();
        var acts = spec.Acts.ToHashSet();
        var required = new HashSet<SqlWriteTarget>();
        var lineIds = new HashSet<long>();
        void RequireKnown(SqlWriteTarget target)
        {
            if (!expectedGraph.Cells.ContainsKey(target) || !current.Cells.ContainsKey(target))
                throw SummaryHistoryConflict();
            required.Add(target);
        }

        RequireKnown(new(SqlWriteEntity.Contract, owner, "smr_mode"));
        foreach (var key in expectedGraph.Cells.Keys)
        {
            if (key.Entity == SqlWriteEntity.Position && selected.Contains(key.Id))
                required.Add(key);
            else if (key.Entity == SqlWriteEntity.Act && acts.Contains(key.Id))
                required.Add(key);
            else if (key.Entity == SqlWriteEntity.ActLine && key.Field == "act_id")
                lineIds.Add(key.Id);
        }
        foreach (var id in spec.Selected)
        {
            var system = new SqlWriteTarget(SqlWriteEntity.Position, id, "system_id");
            RequireKnown(system);
            if (expectedGraph.Cells[system].Value is not long systemId || systemId <= 0)
                throw SummaryHistoryConflict();
            var contract = new SqlWriteTarget(SqlWriteEntity.System, systemId, "contract_id");
            RequireKnown(contract);
            if (!expectedGraph.Cells[contract].MatchesNative(owner)) throw SummaryHistoryConflict();
        }
        var positional = expectedGraph.Cells[new(SqlWriteEntity.Contract, owner, "smr_mode")].MatchesNative("pos");
        if (!positional && spec.Acts.Length != 0) throw SummaryHistoryConflict();
        if (positional)
        {
            foreach (var act in spec.Acts)
            {
                var signed = new SqlWriteTarget(SqlWriteEntity.Act, act, "signed");
                var contract = new SqlWriteTarget(SqlWriteEntity.Act, act, "contract_id");
                RequireKnown(signed); RequireKnown(contract);
                if (!expectedGraph.Cells[signed].MatchesNative(false) ||
                    !expectedGraph.Cells[contract].MatchesNative(owner))
                    throw SummaryHistoryConflict();
            }
            var requiredLines = new HashSet<long>();
            foreach (var line in lineIds)
            {
                var actCell = expectedGraph.Cells[new(SqlWriteEntity.ActLine, line, "act_id")];
                if (actCell.Value is not long act) throw SummaryHistoryConflict();
                // Only lines summed into an owned recalculated act are a
                // calculation dependency; signed/foreign acts are not updated.
                if (acts.Contains(act)) requiredLines.Add(line);
            }
            if (requiredLines.Count != 0)
                foreach (var key in expectedGraph.Cells.Keys)
                    if (key.Entity == SqlWriteEntity.ActLine && requiredLines.Contains(key.Id))
                        required.Add(key);
        }

        // The same unsigned own acts must still be exactly the calculation set
        // of the changed positions in "pos" mode.
        var currentActs = new SortedSet<long>();
        if (positional && updated.Count != 0)
        {
            foreach (var line in current.Cells.Keys)
            {
                if (line.Entity != SqlWriteEntity.ActLine || line.Field != "act_id") continue;
                var posCell = new SqlWriteTarget(SqlWriteEntity.ActLine, line.Id, "position_id");
                var actCell = new SqlWriteTarget(SqlWriteEntity.ActLine, line.Id, "act_id");
                if (!current.Cells.TryGetValue(posCell, out var pos) || pos.Value is not long position ||
                    !updated.Contains(position) ||
                    !current.Cells.TryGetValue(actCell, out var rawAct) || rawAct.Value is not long act)
                    continue;
                if (!current.Cells.TryGetValue(new(SqlWriteEntity.Act, act, "signed"), out var signed) ||
                    !signed.MatchesNative(false) ||
                    !current.Cells.TryGetValue(new(SqlWriteEntity.Act, act, "contract_id"), out var contract) ||
                    !contract.MatchesNative(owner))
                    continue;
                currentActs.Add(act);
            }
        }
        if (!currentActs.SequenceEqual(spec.Acts)) throw SummaryHistoryConflict();

        IReadOnlyList<SqlWriteChange> drift;
        try { drift = SqlLinkedFinancialGraph.Changes(expectedGraph, current); }
        catch (SqlWriteDependencyException) { throw SummaryHistoryConflict(); }
        foreach (var change in drift)
        {
            if (required.Contains(change.Target)) throw SummaryHistoryConflict();
            if (!positional || change.Target.Entity != SqlWriteEntity.ActLine) continue;
            long? OldValue(string field) => expectedGraph.Cells.TryGetValue(
                new(SqlWriteEntity.ActLine, change.Target.Id, field), out var value) && value.Value is long id ? id : null;
            long? NewValue(string field) => current.Cells.TryGetValue(
                new(SqlWriteEntity.ActLine, change.Target.Id, field), out var value) && value.Value is long id ? id : null;
            if (RelevantSummaryActLine(OldValue("act_id"), acts) ||
                RelevantSummaryActLine(NewValue("act_id"), acts))
                throw SummaryHistoryConflict();
        }
    }

    private static bool RelevantSummaryActLine(long? act, IReadOnlySet<long> acts) =>
        act is long actId && acts.Contains(actId);

    private static void RequireSummaryMarkupSnapshot(SqlConnection conn, SqlTransaction tx)
    {
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("История наценки СМР требует снимок Сводной.");
    }

    private static SqlWriteDependencyException SummaryHistoryConflict() =>
        new("Нельзя отменить наценку СМР: изменились её финансовые зависимости.");
}
