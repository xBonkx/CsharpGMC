using System.Data.Common;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

public static partial class Totals
{
    // One entry per known system/contract, not per position. SQL order is
    // system_id, order, id; each contract's work sum therefore follows the
    // same sequence as the old nested loops over systems ordered by id.
    private sealed class SqlSums
    {
        internal readonly Dictionary<int, decimal> MaterialBySystem = new();
        internal readonly Dictionary<int, decimal> WorkByContract = new();
    }

    private static SqlSums ReadSqlSums(DbDataReader reader, TagRules rules,
        IReadOnlyList<ContractRow> contracts, IReadOnlyDictionary<int, List<SystemRow>> systems,
        CancellationToken token = default, ClientCapture? clientCapture = null)
    {
        var ownership = new Dictionary<int, (int ContractId, bool RoundRows)>();
        foreach (var contract in contracts)
        {
            if (!systems.TryGetValue(contract.Id, out var sections)) continue;
            var roundRows = rules.Has(contract.Form, "round_rows");
            foreach (var section in sections)
                ownership.Add(section.Id, (contract.Id, roundRows));
        }

        var sums = new SqlSums();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var systemId = SqlInteger.ReadInt32(reader, 0);
            if (!ownership.TryGetValue(systemId, out var owner)) continue;
            var rawQty=reader.GetValue(1); var rawPrice=reader.GetValue(2); var rawWork=reader.GetValue(3);
            var qty = Dec(rawQty);
            var price = Dec(rawPrice);
            var workPrice = Dec(rawWork);
            var (material, work) = PositionContribution(qty, price, workPrice, owner.RoundRows);
            if (clientCapture is not null)
                clientCapture.Add(new ClientRow(SqlInteger.ReadInt64(reader, 4), systemId, qty, price, workPrice)
                    { Native=NativeClientValues.Read(rawQty,rawPrice,rawWork) }, material, work);
            sums.MaterialBySystem[systemId] = sums.MaterialBySystem.GetValueOrDefault(systemId) + material;
            // Do not sum work by system first: the original decimal work
            // accumulator was contract-wide, including signed quantities.
            sums.WorkByContract[owner.ContractId] = sums.WorkByContract.GetValueOrDefault(owner.ContractId) + work;
        }
        return sums;
    }

    private static IReadOnlyList<ContractTotals> FinishSqlSums(TagRules rules,
        IReadOnlyList<ContractRow> contracts, IReadOnlyDictionary<int, List<SystemRow>> systems,
        SqlSums sums, IReadOnlyDictionary<int, int> counts, ClientCapture? clientCapture = null)
    {
        var result = new List<ContractTotals>(contracts.Count);
        foreach (var contract in contracts)
        {
            decimal materials = 0m;
            decimal systemsSmr = 0m;
            if (systems.TryGetValue(contract.Id, out var sections))
                foreach (var section in sections)
                {
                    systemsSmr += section.SmrAmount;
                    materials += sums.MaterialBySystem.GetValueOrDefault(section.Id);
                }
            var vatTop = rules.Has(contract.Form, "vat_top");
            var work = sums.WorkByContract.GetValueOrDefault(contract.Id);
            var count = counts.GetValueOrDefault(contract.Id);
            var canonical = FinishContract(contract, vatTop, materials, work, systemsSmr, count);
            result.Add(canonical);
            if (clientCapture is not null)
                clientCapture.Finish(new TotalsContract(contract.Id, contract.Kind, contract.Form,
                    contract.VatRate, contract.SmrMode, contract.SmrAmount, contract.SmrPercent,
                    contract.Transport, contract.Pnr, contract.DiscountPercent),
                    rules.Has(contract.Form, "round_rows"), vatTop, systemsSmr, count, materials, work, canonical);
        }
        return result;
    }
}
