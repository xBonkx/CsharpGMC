using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Domain;

/// <summary>Only the fields needed by an object card; never an editable estimate snapshot.</summary>
public sealed record EstimateCardData(string Company, string Form, decimal VatRate, bool VatTop,
    int Systems, int Positions, ContractTotals Totals, EstimateStatistics Statistics)
{
    internal readonly record struct SearchPosition(int Id, string System, string Name, decimal Quantity, string Unit);
    internal SearchPosition[]? SearchPositions { get; init; }

    public static EstimateCardData FromEstimate(EstimateDocument estimate) =>
        new(estimate.Company, estimate.Form, estimate.VatRate, estimate.VatTop,
            estimate.Systems, estimate.Positions, estimate.Totals, estimate.Statistics);
}

public static partial class EstimateReader
{
    // Bound the number of documents buffered at once. The existing financial
    // calculation keeps its decimal arithmetic and original per-document order.
    private const int CardBatchSize = 32;

    public static IReadOnlyDictionary<int, EstimateCardData> LoadCardsSql(
        SqlConnection conn, IEnumerable<int> contractIds) =>
        LoadCardsSql(conn, contractIds, null);

    internal static IReadOnlyDictionary<int, EstimateCardData> LoadCardsSql(
        SqlConnection conn, IEnumerable<int> contractIds, TagRules? knownRules, CancellationToken token = default,
        SqlTransaction? transaction = null, int? rehearsalSchema = null, IReadOnlySet<int>? searchable = null)
    {
        token.ThrowIfCancellationRequested();
        if (transaction is not null && (!ReferenceEquals(transaction.Connection, conn) || rehearsalSchema is null))
            throw new InvalidOperationException("Transaction-bound cards require an explicitly validated schema.");
        var ids = contractIds.Distinct().OrderBy(id => id).ToArray();
        if (ids.Any(id => id <= 0)) throw new ArgumentOutOfRangeException(nameof(contractIds));
        var result = new Dictionary<int, EstimateCardData>(ids.Length);
        foreach (var batch in ids.Chunk(CardBatchSize))
        {
            token.ThrowIfCancellationRequested();
            ReadCardBatch(conn, batch, result, knownRules, token, transaction, rehearsalSchema, searchable);
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static void ReadCardBatch(SqlConnection conn, int[] ids,
        Dictionary<int, EstimateCardData> result, TagRules? knownRules, CancellationToken token,
        SqlTransaction? transaction, int? rehearsalSchema, IReadOnlySet<int>? searchable)
    {
        token.ThrowIfCancellationRequested();
        var searchBatch = searchable is not null && ids.Any(searchable.Contains);
        var scope = new ContractReadScope(ids);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = WithDiscountColumn(conn,
            HeadSql.Replace("c.id = @id", scope.Predicate("c.id"), StringComparison.Ordinal) +
            (knownRules is null ? "SELECT [key], rules FROM tags;" : "") +
            "SELECT id, parent_id, smr_amount, contract_id" + (searchBatch ? ",name" : "") + " FROM systems WHERE " +
            scope.Predicate("contract_id") + " ORDER BY [order], id;" +
            "SELECT p.id, p.system_id, p.parent_id, p.name, p.qty, p.price, p.out_of_kp, p.work_price, sy.contract_id" + (searchBatch ? ",p.unit " : " ") +
            "FROM positions p JOIN systems sy ON sy.id = p.system_id WHERE " +
            scope.Predicate("sy.contract_id") + " ORDER BY p.[order], p.id;",
            rehearsalSchema is int version ? version >= 29 : null);
        scope.Bind(cmd);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var heads = new Dictionary<int, Head>(ids.Length);
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var head = ReadHeadCurrent(reader);
            heads.Add(head.ContractId, head);
        }
        foreach (var id in ids)
            if (!heads.ContainsKey(id)) throw new InvalidOperationException($"нет документа {id}");

        void Next()
        {
            token.ThrowIfCancellationRequested();
            var next = reader.NextResult();
            token.ThrowIfCancellationRequested();
            if (!next)
                throw new InvalidOperationException("Неполный пакет карточек SQL Server.");
        }

        var rules = knownRules;
        if (rules is null)
        {
            Next();
            rules = TagRules.Read(reader);
        }
        Next();
        var systems = ids.ToDictionary(id => id, _ => new List<SystemRow>());
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            systems[SqlInteger.ReadInt32(reader, 3)].Add(new SystemRow
            {
                Id = SqlInteger.ReadInt32(reader, 0),
                ParentId = reader.IsDBNull(1) ? null : SqlInteger.ReadInt32(reader, 1),
                Name = searchBatch ? Str(reader, 4) : "",
                SmrAmount = Dec(reader, 2)
            });
        }

        Next();
        var positions = ids.ToDictionary(id => id, _ => new List<PositionRow>());
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            positions[SqlInteger.ReadInt32(reader, 8)].Add(new PositionRow
            {
                Id = SqlInteger.ReadInt32(reader, 0),
                SystemId = SqlInteger.ReadInt32(reader, 1),
                ParentId = reader.IsDBNull(2) ? null : SqlInteger.ReadInt32(reader, 2),
                Name = Str(reader, 3),
                Unit = searchBatch ? Str(reader, 9) : "",
                Qty = Dec(reader, 4),
                Price = Dec(reader, 5),
                OutOfKp = !reader.IsDBNull(6) && Convert.ToBoolean(reader.GetValue(6)),
                WorkPrice = reader.IsDBNull(7) ? null : Dec(reader, 7)
            });
        }
        token.ThrowIfCancellationRequested();
        reader.Close();

        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            var head = heads[id];
            var ss = systems[id];
            var pp = positions[id];
            var totals = CalculateTotals(head, rules, ss, pp);

            // Match BuildDocument: only root systems and their immediate
            // subsystems, and only top positions and their immediate children.
            // Financial totals and work rows still cover ALL source rows.
            var roots = ss.Where(s => s.ParentId is null).Select(s => s.Id).ToHashSet();
            var visible = ss.Where(s => s.ParentId is null || roots.Contains(s.ParentId.Value))
                .Select(s => s.Id).ToHashSet();
            var top = pp.Where(p => p.ParentId is null && visible.Contains(p.SystemId))
                .Select(p => (p.SystemId, p.Id)).ToHashSet();
            bool VisiblePosition(PositionRow p) => p.ParentId is int parent
                ? top.Contains((p.SystemId, parent)) : visible.Contains(p.SystemId);
            EstimateCardData.SearchPosition[]? search = null;
            if (searchable?.Contains(id) == true)
            {
                var names = ss.ToDictionary(s => s.Id, s => s.Name);
                foreach (var system in ss)
                    if (system.ParentId is int parent && roots.Contains(parent))
                        names[system.Id] = names[parent] + " / " + system.Name;
                search = pp.Where(VisiblePosition).Select(p => new EstimateCardData.SearchPosition(
                    p.Id, names[p.SystemId], p.Name, p.Qty, p.Unit)).ToArray();
            }
            var count = search?.Length ?? pp.Count(VisiblePosition);
            result.Add(id, new EstimateCardData(head.Company, head.Form, head.VatRate,
                rules.Has(head.Form, "vat_top"), visible.Count, count, totals, Statistics(totals, pp)) { SearchPositions = search });
        }
    }
}
