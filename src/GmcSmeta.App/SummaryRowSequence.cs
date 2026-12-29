using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App;

/// <summary>Presentation equivalence and exact, unambiguous restore targets.
/// Member IDs are also write targets: sequence equality is intentional.</summary>
internal static class SummaryRowSequence
{
    internal static bool Same(IReadOnlyList<Row> current, IReadOnlyList<Row> next)
    {
        if (current.Count != next.Count) return false;
        for (var i = 0; i < current.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            if (!SameRow(a, b)) return false;
        }
        return true;
    }

    private static bool SameRow(Row a, Row b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (!a.MemberIds.AsSpan().SequenceEqual(b.MemberIds)) return false;
        // Record equality checks all stored presentation fields. Normalize
        // the array reference only after proving the actual write-target order.
        return a.MemberIds == b.MemberIds ? a == b : (a with { MemberIds = b.MemberIds }) == b;
    }

    internal static string Identity(Row row) =>
        GmcSmeta.Core.Domain.SummarySystemSelection.RowKey(row.Kind, row.SystemId, row.SupplierGroupKey, row.MemberIds)
            + (row.MemberIds.Length == 0 ? "|" + row.Name : "");

    // A provisional sort reuses the actual confirmed row objects (including editor and
    // pending tokens). A changed filter may introduce rows only in a read-only frame.
    // Reject ambiguous keys rather than choosing an arbitrary write/selection owner.
    internal static List<Row>? PreviewOrder(IReadOnlyList<Row> confirmed, IReadOnlyList<Row> projected,
        out bool sameCohort)
    {
        sameCohort = false;
        var originals = new Dictionary<string, Row>(confirmed.Count, StringComparer.Ordinal);
        foreach (var row in confirmed)
            if (!originals.TryAdd(Identity(row), row)) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var order = new List<Row>(projected.Count);
        var additions = false;
        foreach (var row in projected)
        {
            var key = Identity(row);
            if (!seen.Add(key)) return null;
            if (originals.TryGetValue(key, out var original))
            {
                // Sorted group keys identify a cohort; the exact member order is also
                // used by writers. Retain the confirmed object and its original order.
                order.Add(original);
            }
            else { additions = true; order.Add(row); }
        }
        sameCohort = !additions && order.Count == confirmed.Count;
        return order;
    }

    // A folded КП header retains the native IDs of *all* its filtered members.
    // Prove the detached tree on the worker, not by inspecting the live selection:
    // each expanded leaf appears in its own group and every match is accounted for once.
    internal static IReadOnlySet<long>? NonmatchingFoldedOwners(IReadOnlyList<Row> rows, int matches,
        IReadOnlySet<long> folded, IReadOnlySet<long> held, CancellationToken token)
    {
        if (rows.Count == 0 || !rows[^1].IsTotalRow) return null;
        var members = new HashSet<long>();
        var sections = new HashSet<long>();
        var outside = held.ToHashSet();
        for (var i = 0; i < rows.Count - 1;)
        {
            var header = rows[i++];
            if (!header.IsSystemHeader || header.SupplierGroupKey is not null || header.SystemId <= 0 ||
                header.MemberIds.Length == 0 || !sections.Add(header.SystemId)) return null;
            var hidden = folded.Contains(header.SystemId);
            foreach (var id in header.MemberIds)
            {
                token.ThrowIfCancellationRequested();
                if (id <= 0 || !members.Add(id)) return null;
                outside.Remove(id);
                if (hidden) continue;
                if (i >= rows.Count - 1 || rows[i++] is not { IsPositionRow: true, MemberIds: [var member] } leaf ||
                    member != id || leaf.PositionId != id || leaf.SystemId != header.SystemId) return null;
            }
        }
        return members.Count == matches ? outside : null;
    }

    // The FIFO keeps exact row references, not just IDs. A proven nonmatch in
    // a КП view stays outside the matching groups until readback.
    // No speculative row replaces a command owner, even transiently.
    internal static int? RetainBurstOwners(IReadOnlyList<Row> original, List<Row> order,
        IEnumerable<long> held, bool allowOutsideFilter, IReadOnlySet<long>? provenOutside = null)
    {
        var ids = held.ToHashSet();
        if (ids.Count == 0) return 0;
        var owners = new Dictionary<long, Row>();
        foreach (var row in original)
            if (row.Kind == "pos" && row.MemberIds is [var id] && ids.Contains(id) &&
                (id <= 0 || id != row.PositionId || !owners.TryAdd(id, row))) return null;
        if (owners.Count != ids.Count) return null;

        var present = new HashSet<long>();
        foreach (var row in order)
            if (row.Kind == "pos")
                foreach (var id in row.MemberIds)
                    if (owners.TryGetValue(id, out var owner) &&
                        (!ReferenceEquals(row, owner) || !present.Add(id))) return null;
        if (present.Count == owners.Count) return 0;
        if (!allowOutsideFilter || order.Count == 0 || !order[^1].IsTotalRow) return null;

        // This label has no IDs, no selection key and no write route. The
        // filtered totals therefore never imply that these positions matched.
        var pinned = owners.Where(pair => !present.Contains(pair.Key)).Select(pair => pair.Value).ToList();
        if (provenOutside is not null && pinned.Any(row => !provenOutside.Contains(row.PositionId))) return null;
        var tail = order.Count - 1;
        order.Insert(tail, new Row { Kind = "pending", Name = "Вне фильтра до сверки" });
        order.InsertRange(tail + 1, pinned);
        return pinned.Count;
    }

    // Ordinary cell edits leave the row identities in the same order. Prove
    // uniqueness on both sides before changing any live row. In this case
    // there is no need for two identity maps, a target array or move probes.
    private static bool HasStableOrder(IReadOnlyList<Row> current, IReadOnlyList<Row> next)
    {
        if (current.Count != next.Count) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < next.Count; i++)
        {
            var a = current[i];
            var b = next[i];
            var key = Identity(a);
            // Equal raw identity inputs cannot produce different canonical keys.
            // Keep canonical comparison for reordered members and other aliases.
            var sameInputs = ReferenceEquals(a, b) ||
                a.Kind == b.Kind && a.SystemId == b.SystemId && a.SupplierGroupKey == b.SupplierGroupKey &&
                b.MemberIds is not null && a.MemberIds.AsSpan().SequenceEqual(b.MemberIds) &&
                (a.MemberIds.Length != 0 || a.Name == b.Name);
            if ((!sameInputs && key != Identity(b)) || !seen.Add(key)) return false;
        }
        return true;
    }

    // Prepare once, without touching live rows. The caller can capture the
    // selection before changing structure, or skip that work on stable edits.
    internal sealed class PatchPlan
    {
        private readonly IReadOnlyList<Row> _target, _next;
        internal bool Structural { get; }

        internal PatchPlan(IReadOnlyList<Row> target, IReadOnlyList<Row> next, bool structural)
        {
            _target = target;
            _next = next;
            Structural = structural;
        }

        internal bool ApplyPresentation(Func<bool>? continuePublication = null,Action<Row>? beforeChanged=null)
        {
            for (var i = 0; i < _next.Count; i++)
                if (!SameRow(_target[i], _next[i]))
                {
                    if (continuePublication?.Invoke() == false) return false;
                    beforeChanged?.Invoke(_target[i]);
                    _target[i].ApplyPresentation(_next[i]);
                }
            return continuePublication?.Invoke() != false;
        }

        internal bool ApplyStructure(System.Collections.ObjectModel.ObservableCollection<Row> current, Func<bool>? continuePublication = null)
        {
            if (!Structural) return true;
            for (var i = 0; i < _target.Count; i++)
            {
                if (i < current.Count && ReferenceEquals(current[i], _target[i])) continue;
                var found = -1;
                for (var j = i + 1; j < current.Count; j++)
                    if (ReferenceEquals(current[j], _target[i])) { found = j; break; }
                if (continuePublication?.Invoke() == false) return false;
                if (found >= 0) current.Move(found, i); else current.Insert(i, _target[i]);
            }
            while (current.Count > _target.Count)
            {
                if (continuePublication?.Invoke() == false) return false;
                current.RemoveAt(current.Count - 1);
            }
            return continuePublication?.Invoke() != false;
        }
    }

    internal static PatchPlan PreparePatch(IReadOnlyList<Row> current, IReadOnlyList<Row> next)
    {
        if (HasStableOrder(current, next)) return new(current, next, false);
        // Compute identity once per row on the structural fallback (group keys sort and join member IDs).
        // Null means ambiguous, including a third duplicate; never reuse it.
        var matches = GridRestoreIdentity.MatchUniqueRows(current, next, Identity, StringComparer.Ordinal);
        var target = new Row[next.Count];
        for (var i = 0; i < target.Length; i++)
            target[i] = matches[i] ?? next[i];
        var structural = current.Count != target.Length;
        for (var i = 0; !structural && i < target.Length; i++)
            structural = !ReferenceEquals(current[i], target[i]);
        return new(target, next, structural);
    }

    internal static bool Patch(System.Collections.ObjectModel.ObservableCollection<Row> current,
        IReadOnlyList<Row> next, bool allowStructure = true)
    {
        var plan = PreparePatch(current, next);
        plan.ApplyPresentation();
        if (allowStructure) plan.ApplyStructure(current);
        return plan.Structural;
    }

    internal static Dictionary<string, Row> RestoreCandidates(IEnumerable<Row> rows,
        IReadOnlySet<string> selected, params string?[] anchors)
    {
        var wanted = new HashSet<string>(selected, StringComparer.Ordinal);
        foreach (var key in anchors)
            if (key is not null) wanted.Add(key);
        return GridRestoreIdentity.FindUnique(rows, wanted, row =>
            SummarySystemSelection.RowKey(row.Kind, row.SystemId, row.SupplierGroupKey, row.MemberIds)!);
    }
}
