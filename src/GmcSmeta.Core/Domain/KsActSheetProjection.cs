using System.Globalization;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Pure numbering projection for the SQL-loaded act sheet. Preserve
/// source row order, system order, manual numbering and extra-line anchors.</summary>
public static class KsActSheetProjection
{
    public static (IReadOnlyList<SqlServerActs.ActSheetRow> Rows,
        IReadOnlyDictionary<long, string> RefNumbers, IReadOnlyDictionary<long, string> RefDisplay)
        NumberRows(IReadOnlyList<(long Id, string Name, long Parent)> systemRows,
            IReadOnlyList<SqlServerActs.ActSheetRow> positions, bool numManual, CancellationToken token = default) =>
        NumberCore(systemRows, positions, numManual, token, owned: null);

    // Used only with the unpublished list of an owned Snapshot. ActSheet's SQL orders
    // positions by the same section order/ID as the unique system list. Borrowed rows
    // (including other projections and arbitrary ordering) still use the pure route.
    internal static (IReadOnlyList<SqlServerActs.ActSheetRow> Rows,
        IReadOnlyDictionary<long, string> RefNumbers, IReadOnlyDictionary<long, string> RefDisplay)
        NumberLoadedRows(IReadOnlyList<(long Id, string Name, long Parent)> systems,
            List<SqlServerActs.ActSheetRow> positions, bool manual, CancellationToken token) =>
        NumberCore(systems, positions, manual, token, owned: positions);

    private static (IReadOnlyList<SqlServerActs.ActSheetRow> Rows,
        IReadOnlyDictionary<long, string> RefNumbers, IReadOnlyDictionary<long, string> RefDisplay)
        NumberCore(IReadOnlyList<(long Id, string Name, long Parent)> systemRows,
            IReadOnlyList<SqlServerActs.ActSheetRow> positions, bool numManual, CancellationToken token,
            List<SqlServerActs.ActSheetRow>? owned)
    {
        token.ThrowIfCancellationRequested();
        var positionsBySystem = owned is null ? positions.ToLookup(p => p.SystemId) : null;
        var next = 0;
        var kpNumbers = new Dictionary<long, int>();
        var extras = new Dictionary<long, (SqlServerActs.ActSheetRow? Anchor, int Suffix)>();
        SqlServerActs.ActSheetRow? anchor = null;
        var num = 1;
        var suffix = 0;
        // Walk system order once. Remember the anchor row, not a provisional number:
        // repeated native position IDs retain their final KP number, as in the two-pass projection.
        void Register(SqlServerActs.ActSheetRow p)
        {
            token.ThrowIfCancellationRequested();
            if (!p.OutOfKp)
            {
                kpNumbers[p.PositionId] = num++;
                anchor = p;
                suffix = 0;
            }
            else if (p.LineId is not null) extras[p.PositionId] = (anchor, ++suffix);
        }

        foreach (var sy in systemRows)
        {
            token.ThrowIfCancellationRequested();
            if (sy.Name != "Без системы") num++;
            if (positionsBySystem is not null)
                foreach (var p in positionsBySystem[sy.Id]) Register(p);
            else
                while (next < positions.Count && positions[next].SystemId == sy.Id) Register(positions[next++]);
        }
        // Unmatched/noncontiguous sections: nothing has been changed in the source yet.
        if (owned is not null && next != positions.Count) return NumberRows(systemRows, positions, numManual, token);

        string AnchorText(SqlServerActs.ActSheetRow p) =>
            numManual && p.NumText.Trim() is { Length: > 0 } manual ? manual :
                kpNumbers.GetValueOrDefault(p.PositionId).ToString(CultureInfo.InvariantCulture);

        // Output stays in source order. The ordinary automatic display and its K-reference
        // share one formatted string. Manual display deliberately retains its original spelling.
        var refNumbers = new Dictionary<long, string>();
        var rows = owned ?? new List<SqlServerActs.ActSheetRow>(positions.Count);
        SqlServerActs.ActSheetRow? lastAnchor = null;
        var lastAnchorText = "";
        for (var i = 0; i < positions.Count; ++i)
        {
            token.ThrowIfCancellationRequested();
            var p = positions[i];
            string text;
            if (p.OutOfKp)
            {
                text = "";
                if (extras.TryGetValue(p.PositionId, out var extra))
                {
                    if (!ReferenceEquals(lastAnchor, extra.Anchor))
                    {
                        lastAnchor = extra.Anchor;
                        lastAnchorText = lastAnchor is null ? "" : AnchorText(lastAnchor);
                    }
                    text = $"{lastAnchorText}.{extra.Suffix}";
                }
            }
            else
            {
                var number = AnchorText(p);
                refNumbers[p.PositionId] = numManual ? number.Replace(',', '.') : number;
                text = numManual ? p.NumText : number;
            }
            var row = string.Equals(p.NumText, text, StringComparison.Ordinal) ? p : p with { NumText = text };
            if (owned is null) rows.Add(row);
            else if (!ReferenceEquals(p, row)) rows[i] = row;
        }

        // A completely matched owned stream has a distinct positive automatic number per
        // position ID (repeated IDs retain the same final number). Thus every such reference
        // is displayable; share one read-only index rather than counting and copying it.
        if (owned is not null && !numManual && (long)positions.Count + systemRows.Count < int.MaxValue)
        {
            token.ThrowIfCancellationRequested();
            var shared = refNumbers.AsReadOnly();
            return (rows, shared, shared);
        }
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var v in refNumbers.Values)
            counts[v] = counts.GetValueOrDefault(v) + 1;
        var refDisplay = new Dictionary<long, string>();
        foreach (var (pid, v) in refNumbers)
        {
            token.ThrowIfCancellationRequested();
            // The automatic case only contains invariant Int32 strings; no regex per row.
            if (counts[v] == 1 && (numManual
                ? System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d+(\.\d+)*$")
                : char.IsAsciiDigit(v[0])))
                refDisplay[pid] = v;
        }
        token.ThrowIfCancellationRequested();
        return (rows, refNumbers, refDisplay);
    }

    public sealed record SectionDisplay(long SystemId, string Label, bool IsSub,
        decimal Material, decimal Work, decimal Transport, bool Unallocated = false)
    {
        public decimal Amount => Material + Work + Transport;
        public bool InAct => Work != 0m || Transport != 0m;
        public string Name => Unallocated
            ? $"Без привязки к разделу · СМР {Money.Format(Work)} · тр. {Money.Format(Transport)}"
            : Label + (InAct ? $"   ·   СМР {Money.Format(Work)}   ·   тр. {Money.Format(Transport)}" : "");
    }

    /// <summary>Retain ancestors of visible sections without adding unrelated
    /// siblings. The visited set also bounds malformed cyclic parent links.</summary>
    public static HashSet<long> IncludeSectionAncestors(
        IReadOnlyList<SqlServerActs.ActSheetSystem> systems, IEnumerable<long> direct)
    {
        var parents = systems.ToDictionary(s => s.SystemId, s => s.ParentId);
        var visible = new HashSet<long>();
        foreach (var id in direct)
        {
            var next = id;
            while (visible.Add(next) && next != 0 &&
                parents.TryGetValue(next, out var parent) && parent > 0)
                next = parent;
        }
        return visible;
    }

    // Owned by one projection only. Index ranges while calculating the section amounts that
    // must precede the passive viewport. SQL normally supplies one contiguous band per system;
    // a borrowed/reshuffled sheet falls back to stable grouping of this same row source.
    internal sealed class SectionRows
    {
        private readonly IReadOnlyList<SqlServerActs.ActSheetRow> _rows;
        private readonly Dictionary<long, (int Start, int Count, decimal Amount)> _bands = [];
        private bool _interleaved;
        private ILookup<long, SqlServerActs.ActSheetRow>? _fallback;
        internal SectionRows(IReadOnlyList<SqlServerActs.ActSheetRow> rows, bool roundRows, CancellationToken token)
        {
            _rows = rows;
            for (var i = 0; i < rows.Count;)
            {
                var start = i;
                var row = rows[i];
                var system = row.SystemId;
                if (_bands.TryGetValue(system, out var band)) _interleaved = true;
                else band.Start = start;
                do
                {
                    token.ThrowIfCancellationRequested();
                    if (row.LineId is not null)
                        band.Amount += decimal.Round(row.LineQty * row.LinePrice, 2,
                            roundRows ? MidpointRounding.AwayFromZero : MidpointRounding.ToEven);
                } while (++i < rows.Count && (row = rows[i]).SystemId == system);
                band.Count += i - start;
                _bands[system] = band;
            }
        }

        internal bool Has(long system) => _bands.ContainsKey(system);
        internal decimal Amount(long system) => _bands.GetValueOrDefault(system).Amount;
        internal IEnumerable<SqlServerActs.ActSheetRow> For(long system, CancellationToken token)
        {
            if (!_bands.TryGetValue(system, out var band)) yield break;
            if (_interleaved)
            {
                _fallback ??= _rows.ToLookup(p => { token.ThrowIfCancellationRequested(); return p.SystemId; });
                foreach (var row in _fallback[system]) yield return row;
            }
            else
                for (var i = band.Start; i < band.Start + band.Count; i++) yield return _rows[i];
        }
    }

    internal static KsActAllocation.SectionAmounts? ManualSectionAmounts(SqlServerActs.ActSheetData sheet,
        SqlServerActs.ActDetails? details, bool positional, bool roundRows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (details is null || string.IsNullOrEmpty(details.SectionAmountsJson)) return null;

        // Explicit non-positional allocations come from JSON, including the empty
        // map. Only positional SMR consumes the act's native line operands.
        IReadOnlyList<KsActAllocation.Line> lines = Array.Empty<KsActAllocation.Line>();
        if (positional)
        {
            var active = new List<KsActAllocation.Line>();
            foreach (var row in sheet.Positions)
            {
                token.ThrowIfCancellationRequested();
                if (row.LineId is not null)
                    active.Add(new(row.SystemId, row.LineQty, row.LinePrice, row.LineWorkPrice));
            }
            lines = active;
        }
        var systems = new HashSet<long>();
        foreach (var system in sheet.Systems)
        {
            token.ThrowIfCancellationRequested();
            systems.Add(system.SystemId);
        }
        var result = KsActAllocation.Resolve(lines, systems, details.Smr, details.Transport,
            positional, details.SmrBySystem, details.SectionAmountsJson, roundRows);
        token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Same section presentation for opening and quantity readback.
    /// Include manual allocations and negative material amounts, never alter SQL totals.</summary>
    public static IReadOnlyList<SectionDisplay> Sections(SqlServerActs.ActSheetData sheet,
        KsActAllocation.SectionAmounts? manual, bool perPosition, bool roundRows) =>
        Sections(sheet, manual, perPosition, roundRows, out _, default);

    internal static IReadOnlyList<SectionDisplay> Sections(SqlServerActs.ActSheetData sheet,
        KsActAllocation.SectionAmounts? manual, bool perPosition, bool roundRows, out SectionRows rows, CancellationToken token)
    {
        var index = rows = new SectionRows(sheet.Positions, roundRows, token);
        var included = IncludeSectionAncestors(sheet.Systems, sheet.Systems
            .Where(s => index.Has(s.SystemId) ||
                (!perPosition && (manual?.Smr.GetValueOrDefault(s.SystemId) ?? 0m) != 0m) ||
                (manual?.Transport.GetValueOrDefault(s.SystemId) ?? 0m) != 0m)
            .Select(s => s.SystemId));
        var result = new List<SectionDisplay>(sheet.Systems.Count);
        foreach (var system in sheet.Systems)
        {
            var work = perPosition ? 0m : manual?.Smr.GetValueOrDefault(system.SystemId) ?? 0m;
            var transport = manual?.Transport.GetValueOrDefault(system.SystemId) ?? 0m;
            if (!included.Contains(system.SystemId)) continue;
            result.Add(new SectionDisplay(system.SystemId, system.Label, system.IsSub,
                index.Amount(system.SystemId), work, transport));
        }
        if (manual is not null)
        {
            var work = perPosition ? 0m : manual.Smr.GetValueOrDefault(0);
            var transport = manual.Transport.GetValueOrDefault(0);
            if (work != 0m || transport != 0m)
                result.Add(new SectionDisplay(0, "", false, 0m, work, transport, true));
        }
        return result;
    }

    /// <summary>Mutable quantity fields can be patched in place only while
    /// row membership, numbering and the other original presentation fields agree.</summary>
    public static bool SameRowLayout(SqlServerActs.ActSheetData previous, SqlServerActs.ActSheetData next)
    {
        if (previous.Form != next.Form || previous.NumManual != next.NumManual ||
            previous.Positions.Count != next.Positions.Count || !previous.Systems.SequenceEqual(next.Systems))
            return false;
        for (var i = 0; i < next.Positions.Count; i++)
        {
            var a = previous.Positions[i];
            var b = next.Positions[i];
            if (!SamePositionLayout(a, b)) return false;
        }
        return true;
    }

    private static bool SamePositionLayout(SqlServerActs.ActSheetRow a, SqlServerActs.ActSheetRow b) =>
        a.PositionId == b.PositionId && a.SystemId == b.SystemId && a.NumText == b.NumText &&
        a.Name == b.Name && a.Unit == b.Unit && a.QtyByKp == b.QtyByKp &&
        a.OutOfKp == b.OutOfKp && a.WorkCode == b.WorkCode;

    /// <summary>Null requires a full grid rebuild. Otherwise only changed
    /// authoritative rows, the edited row (even for a no-op save), and formulas
    /// affected by a changed reference map need presentation work.</summary>
    public static IReadOnlyDictionary<long, SqlServerActs.ActSheetRow>? QuantityPatch(
        SqlServerActs.ActSheetData? previous, SqlServerActs.ActSheetData next, long editedPositionId)
    {
        if (previous is null || previous.Form != next.Form || previous.NumManual != next.NumManual ||
            previous.Positions.Count != next.Positions.Count || !previous.Systems.SequenceEqual(next.Systems))
            return null;

        var sameReferences = ReferenceEquals(previous.RefDisplay, next.RefDisplay) ||
            (previous.RefDisplay.Count == next.RefDisplay.Count &&
             previous.RefDisplay.All(pair => next.RefDisplay.TryGetValue(pair.Key, out var value) &&
                string.Equals(pair.Value, value, StringComparison.Ordinal)));
        var changed = new Dictionary<long, SqlServerActs.ActSheetRow>();
        for (var i = 0; i < next.Positions.Count; i++)
        {
            var a = previous.Positions[i];
            var b = next.Positions[i];
            if (!SamePositionLayout(a, b)) return null;
            if (b.PositionId == editedPositionId || a != b ||
                (!sameReferences && !string.IsNullOrEmpty(b.LineFormula)))
                changed.Add(b.PositionId, b);
        }
        return changed;
    }

}
