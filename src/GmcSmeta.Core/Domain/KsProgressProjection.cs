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
        IReadOnlyDictionary<long, decimal> issued, bool numManual, CancellationToken token = default) =>
        Summary(acts, systemRows, positions,
            (p, a) => (qtyByAct.GetValueOrDefault((p, a)), sumByAct.GetValueOrDefault((p, a))),
            issued, numManual, token, null);

    internal static SummaryData Summary(IReadOnlyList<ActInfo> acts,
        IReadOnlyList<(long Id, string Name, string Heading, long Parent)> systemRows,
        IReadOnlyList<(long Id, long SystemId, string Num, string Name, string Unit, decimal Qty, decimal Price)> positions,
        Func<long, long, (decimal Qty, decimal Sum)> amount, IReadOnlyDictionary<long, decimal> issued,
        bool numManual, CancellationToken token, IReadOnlySet<long>? withLines)
    {
        token.ThrowIfCancellationRequested();
        var systemById = systemRows.ToDictionary(s => s.Id, s => s);
        // Preserve the SQL ordering inside each system, including for KP numbering.
        var positionsBySystem = positions.ToLookup(p => p.SystemId);

        // «№» — как kp_numbers: даже пустые разделы считаются.
        // Number and project in the same ordered pass, without a second
        // position-sized dictionary.
        var n = 1;
        var rows = new List<SummaryRow>(positions.Count);
        var systemsOut = new List<(SummarySystem, bool)>();
        var shown = new HashSet<long>();
        IReadOnlyDictionary<long, decimal>? zeroColumns = null;
        foreach (var sy in systemRows)
        {
            token.ThrowIfCancellationRequested();
            if (sy.Name != "Без системы")
                n += 1;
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
                var number = numManual ? p.Num : n.ToString(CultureInfo.InvariantCulture);
                n += 1;
                var empty = withLines is not null && !withLines.Contains(p.Id);
                decimal done = 0m, doneSum = 0m;
                IReadOnlyDictionary<long, decimal>? per = empty ? zeroColumns : null;
                if (per is null)
                {
                    var columns = new Dictionary<long, decimal>(acts.Count);
                    foreach (var act in acts)
                    {
                        token.ThrowIfCancellationRequested();
                        var (q, sum) = empty ? default : amount(p.Id, act.Id);
                        columns[act.Id] = q;
                        done += q;
                        doneSum += sum;
                    }
                    per = empty ? zeroColumns = columns.AsReadOnly() : columns;
                }
                var left = p.Qty - done;
                rows.Add(new SummaryRow(p.Id, p.SystemId, number,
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
            decimal signedQty = 0m, draftQty = 0m, signedSum = 0m, draftSum = 0m, amount = 0m;
            decimal? firstPrice = null;
            var mixedPrices = false;
            var numbers = new List<string>(lines.Count);
            var details = new List<(long ActId, string Act, bool Signed, decimal Qty, decimal Price, decimal Amount)>(lines.Count);
            foreach (var line in lines)
            {
                token.ThrowIfCancellationRequested();
                var act = actById.GetValueOrDefault(line.ActId);
                var isSigned = act?.Signed == true;
                var number = act?.Number ?? "";
                if (isSigned)
                {
                    signedQty += line.Qty;
                    signedSum += line.Amount;
                }
                else
                {
                    draftQty += line.Qty;
                    draftSum += line.Amount;
                }
                amount += line.Amount;
                var roundedPrice = decimal.Round(line.Price, 6);
                if (firstPrice is null)
                    firstPrice = roundedPrice;
                else if (firstPrice.Value != roundedPrice)
                    mixedPrices = true;
                numbers.Add(number);
                details.Add((line.ActId, number, isSigned, line.Qty, line.Price, line.Amount));
            }
            result.Add(new ExtraRow(pid, system, name, unit, signedQty, draftQty,
                mixedPrices ? null : firstPrice, amount, signedSum, draftSum, numbers, details));
        }
        token.ThrowIfCancellationRequested();
        return result;
    }
}
