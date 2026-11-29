using System.Globalization;
using static GmcSmeta.Core.Db.SqlServerActs;

namespace GmcSmeta.Core.Domain;

/// <summary>Read-only projection of already scoped SQL rows. Keeps summary
/// numbering, signed/draft classification and decimal rounding independent
/// of the SQL connection and transaction lifecycle.</summary>
public static class KsProgressProjection
{
    public static SummaryData Summary(IReadOnlyList<ActInfo> acts,
        IReadOnlyList<(long Id, string Name, string Heading, long Parent)> systemRows,
        IReadOnlyList<(long Id, long SystemId, string Num, string Name, string Unit, decimal Qty, decimal Price)> positions,
        IReadOnlyDictionary<(long Pid, long ActId), decimal> qtyByAct,
        IReadOnlyDictionary<(long Pid, long ActId), decimal> sumByAct,
        IReadOnlyDictionary<long, decimal> issued, bool numManual, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var systemById = systemRows.ToDictionary(s => s.Id, s => s);
        // Preserve the SQL ordering inside each system, including for KP numbering.
        var positionsBySystem = positions.ToLookup(p => p.SystemId);

        // «№» — как kp_numbers: разделы считаются тоже
        var kp = new Dictionary<long, string>();
        var n = 1;
        foreach (var sy in systemRows)
        {
            token.ThrowIfCancellationRequested();
            if (sy.Name != "Без системы")
                n += 1;
            foreach (var p in positionsBySystem[sy.Id])
            {
                kp[p.Id] = numManual ? p.Num : n.ToString(CultureInfo.InvariantCulture);
                n += 1;
            }
        }

        var rows = new List<SummaryRow>();
        var systemsOut = new List<(SummarySystem, bool)>();
        var shown = new HashSet<long>();
        foreach (var sy in systemRows)
        {
            token.ThrowIfCancellationRequested();
            var mine = positionsBySystem[sy.Id];
            if (!mine.Any())
                continue;
            if (sy.Parent != 0 && !shown.Contains(sy.Parent))
            {
                shown.Add(sy.Parent);
                var parent = systemById.GetValueOrDefault(sy.Parent);
                systemsOut.Add((new SummarySystem(sy.Parent,
                    parent.Heading != "" ? parent.Heading : parent.Name, false, 0), true));
            }
            if (sy.Parent == 0)
                shown.Add(sy.Id);
            systemsOut.Add((new SummarySystem(sy.Id, sy.Name, sy.Parent != 0, sy.Parent), false));
            foreach (var p in mine)
            {
                token.ThrowIfCancellationRequested();
                var per = new Dictionary<long, decimal>();
                decimal done = 0m, doneSum = 0m;
                foreach (var act in acts)
                {
                    token.ThrowIfCancellationRequested();
                    var q = qtyByAct.GetValueOrDefault((p.Id, act.Id));
                    per[act.Id] = q;
                    done += q;
                    doneSum += sumByAct.GetValueOrDefault((p.Id, act.Id));
                }
                var left = p.Qty - done;
                rows.Add(new SummaryRow(p.Id, p.SystemId, kp.GetValueOrDefault(p.Id, ""),
                    p.Name, p.Unit, p.Qty, p.Price, done, decimal.Round(doneSum, 2), left,
                    decimal.Round(left * p.Price, 2), issued.GetValueOrDefault(p.Id), per));
            }
        }
        token.ThrowIfCancellationRequested();
        return new SummaryData(acts, systemsOut, rows);
    }

    public static IReadOnlyList<ExtraRow> Extras(IReadOnlyDictionary<long, ActInfo> actById,
        IReadOnlyDictionary<long, List<(long ActId, decimal Qty, decimal Price, decimal Amount)>> groups,
        IReadOnlyDictionary<long, (string System, string Name, string Unit)> meta,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var result = new List<ExtraRow>();
        foreach (var (pid, lines) in groups)
        {
            token.ThrowIfCancellationRequested();
            var (system, name, unit) = meta.GetValueOrDefault(pid, ("", "", ""));
            var signed = lines.Where(l => actById.GetValueOrDefault(l.ActId)?.Signed == true).ToList();
            var draft = lines.Where(l => actById.GetValueOrDefault(l.ActId)?.Signed != true).ToList();
            var prices = lines.Select(l => decimal.Round(l.Price, 6)).Distinct().ToList();
            result.Add(new ExtraRow(pid, system, name, unit,
                signed.Sum(l => l.Qty), draft.Sum(l => l.Qty),
                prices.Count == 1 ? prices[0] : null,
                lines.Sum(l => l.Amount),
                signed.Sum(l => l.Amount), draft.Sum(l => l.Amount),
                lines.Select(l => actById.GetValueOrDefault(l.ActId)?.Number ?? "").ToList(),
                lines.Select(l => (l.ActId, actById.GetValueOrDefault(l.ActId)?.Number ?? "",
                    actById.GetValueOrDefault(l.ActId)?.Signed == true, l.Qty, l.Price, l.Amount)).ToList()));
        }
        token.ThrowIfCancellationRequested();
        return result;
    }
}
