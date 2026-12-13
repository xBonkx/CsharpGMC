using System.Collections.Immutable;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

public static partial class Totals
{
    internal readonly record struct ClientRow(long Id, int SystemId, decimal Qty, decimal Price, decimal WorkPrice);

    // Optional evidence collected during the existing ordered SQL totals scan.
    // No second query or raw position snapshot; bounded to the financial view.
    internal sealed class ClientCapture
    {
        private readonly Dictionary<long, ClientRow> rows = new();
        private bool valid = true;
        internal ClientBasis? Basis { get; private set; }

        internal void Add(ClientRow row)
        {
            if (!valid) return;
            if (rows.Count >= SqlFeedSnapshot.MaxLargeRows || row.Id <= 0 || !rows.TryAdd(row.Id, row))
            {
                valid = false;
                rows.Clear();
            }
        }

        internal void Finish(TotalsContract contract, bool roundRows, bool vatTop, decimal systemsSmr,
            int count, ContractTotals canonical)
        {
            Basis = valid ? ClientBasis.TryCreate(contract, roundRows, vatTop, systemsSmr, count,
                rows.Values, canonical) : null;
            rows.Clear();
        }
    }

    /// <summary>Exact unrounded client contributions and immutable source values.
    /// Use only with a complete admitted journal window and unchanged contract,
    /// system/tag context. No permission to write or publish on its own.</summary>
    internal sealed class ClientBasis
    {
        private readonly TotalsContract contract;
        private readonly bool roundRows, vatTop;
        private readonly decimal systemsSmr, materials, work;
        private readonly ImmutableDictionary<long, ClientRow> rows;
        internal ContractTotals Document { get; }

        private ClientBasis(TotalsContract contract, bool roundRows, bool vatTop, decimal systemsSmr,
            decimal materials, decimal work, ImmutableDictionary<long, ClientRow> rows, ContractTotals document)
        {
            this.contract = contract; this.roundRows = roundRows; this.vatTop = vatTop;
            this.systemsSmr = systemsSmr; this.materials = materials; this.work = work;
            this.rows = rows; Document = document;
        }

        private static bool TryContribution(ClientRow row, bool roundRows, out decimal material, out decimal work)
        {
            material = work = 0m;
            try
            {
                // Both paths use the canonical row arithmetic before the
                // exact-sum proof. A failed proof never changes rounding rules.
                AccumulatePosition(ref material, ref work, row.Qty, row.Price, row.WorkPrice, roundRows);
                return ExactDecimalSum.Fits(material) && ExactDecimalSum.Fits(work);
            }
            catch (OverflowException) { return false; }
        }

        private static ContractTotals Finish(TotalsContract c, bool vatTop, decimal materials, decimal work,
            decimal systemsSmr, int count) => FinishContract(new ContractRow
        {
            Id = c.Id, Kind = c.Kind, Form = c.Form, VatRate = c.VatRate,
            SmrMode = c.SmrMode, SmrAmount = c.SmrAmount, SmrPercent = c.SmrPercent,
            Transport = c.Transport, Pnr = c.Pnr, DiscountPercent = c.DiscountPercent
        }, vatTop, materials, work, systemsSmr, count);

        internal static ClientBasis? TryCreate(TotalsContract contract, bool roundRows, bool vatTop,
            decimal systemsSmr, int count, IEnumerable<ClientRow> source, ContractTotals canonical)
        {
            var rows = ImmutableDictionary.CreateBuilder<long, ClientRow>();
            decimal materials = 0m, work = 0m;
            foreach (var row in source)
            {
                if (rows.Count >= SqlFeedSnapshot.MaxLargeRows || row.Id <= 0 ||
                    rows.ContainsKey(row.Id) || !TryContribution(row, roundRows, out var m, out var w))
                    return null;
                rows.Add(row.Id, row);
                materials += m; work += w;
            }
            if (count < rows.Count) return null;
            try
            {
                if (Finish(contract, vatTop, materials, work, systemsSmr, count) != canonical)
                    return null;
                return new(contract, roundRows, vatTop, systemsSmr, materials, work, rows.ToImmutable(), canonical);
            }
            catch (OverflowException) { return null; }
        }

        internal bool MatchesRoots(IReadOnlySet<long> ids) => ids.Count == rows.Count && ids.All(rows.ContainsKey);

        internal bool MatchesDisplayed(IReadOnlyList<CostSummaryRow> displayed) =>
            displayed.Count == rows.Count && displayed.All(row => rows.TryGetValue(row.Id, out var value) &&
                value.SystemId == row.SystemId && value.Qty == row.Qty && value.Price == row.UPrice);

        internal bool MatchesChanges(IReadOnlyDictionary<long, SqlPositionFeedFields> fields,
            IReadOnlyDictionary<long, ClientRow> observed, CancellationToken token)
        {
            if (fields.Count != observed.Count || fields.Count > SqlNoteWriteBaseline.MaxRefreshPositions) return false;
            foreach (var pair in observed)
            {
                token.ThrowIfCancellationRequested();
                var row = pair.Value;
                if (row.Id != pair.Key || !rows.TryGetValue(row.Id, out var old) ||
                    !fields.TryGetValue(row.Id, out var mask) || row.SystemId != old.SystemId ||
                    ((mask & SqlPositionFeedFields.Quantity) == 0 && row.Qty != old.Qty) ||
                    ((mask & SqlPositionFeedFields.SalePrice) == 0 && row.Price != old.Price) ||
                    ((mask & SqlPositionFeedFields.WorkPrice) == 0 && row.WorkPrice != old.WorkPrice))
                    return false;
            }
            return true;
        }

        internal ClientBasis? TryAdvance(IReadOnlyDictionary<long, SqlPositionFeedFields> fields,
            IReadOnlyDictionary<long, ClientRow> observed, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!MatchesChanges(fields, observed, token)) return null;
            var nextRows = rows.ToBuilder();
            var m = materials; var w = work;
            foreach (var pair in observed)
            {
                token.ThrowIfCancellationRequested();
                var row = pair.Value;
                var old = rows[row.Id];
                if (!TryContribution(old, roundRows, out var oldM, out var oldW) ||
                    !TryContribution(row, roundRows, out var newM, out var newW))
                    return null;
                m -= oldM; m += newM; w -= oldW; w += newW;
                if (row != old) nextRows[row.Id] = row;
            }
            try
            {
                var document = Finish(contract, vatTop, m, w, systemsSmr, Document.Positions);
                return new(contract, roundRows, vatTop, systemsSmr, m, w, nextRows.ToImmutable(),
                    document == Document ? Document : document);
            }
            catch (OverflowException) { return null; }
        }
    }
}
