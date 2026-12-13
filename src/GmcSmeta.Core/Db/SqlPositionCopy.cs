using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One bounded physical copy for both section and contract lifecycle writers.
/// Caller owns admission, frozen scope, transaction and revision. IDs come only from explicit OUTPUT,
/// including a child whose parent was inserted earlier in the same provider command.</summary>
internal static class SqlPositionCopy
{
    private sealed record Source(long Id, long? Parent, bool Outside, long System, string Extra);
    internal const int BatchSize = 128;

    internal static void Copy(SqlConnection connection, SqlTransaction transaction, long sourceSystem,
        long targetSystem) => CopyCore(connection, transaction, sourceSystem,
            new Dictionary<long, long> { [sourceSystem] = targetSystem }, wholeContract: false, null);

    internal static void CopyContract(SqlConnection connection, SqlTransaction transaction, long sourceContract,
        IReadOnlyDictionary<long, long> systems, Func<string, string> remapExtra) =>
        CopyCore(connection, transaction, sourceContract, systems, wholeContract: true, remapExtra);

    private static void CopyCore(SqlConnection connection, SqlTransaction transaction, long scope,
        IReadOnlyDictionary<long, long> systems, bool wholeContract, Func<string, string>? remapExtra)
    {
        if (!ReferenceEquals(transaction.Connection, connection) || scope <= 0 ||
            systems.Any(pair => pair.Key <= 0 || pair.Value <= 0 || systems.ContainsKey(pair.Value)) ||
            systems.Values.Distinct().Count() != systems.Count)
            throw new InvalidOperationException("Distinct source/target systems in the caller's active transaction required.");
        if (systems.Count == 0) return;
        var rows = new List<Source>();
        using (var read = new SqlCommand("SELECT p.id,p.parent_id,ISNULL(p.out_of_kp,0),p.system_id" +
            (remapExtra is null ? "" : ",p.extra_json") + " FROM dbo.positions p WITH (HOLDLOCK) " +
            (wholeContract
                ? "JOIN dbo.systems sy WITH (HOLDLOCK) ON sy.id=p.system_id WHERE sy.contract_id=@scope ORDER BY sy.[order],sy.id,p.[order],p.id"
                : "WHERE p.system_id=@scope ORDER BY p.[order],p.id"), connection, transaction))
        {
            read.Parameters.Add("@scope", SqlDbType.BigInt).Value = scope;
            using var reader = read.ExecuteReader();
            while (reader.Read()) rows.Add(new(SqlInteger.ReadInt64(reader, 0),
                reader.IsDBNull(1) ? null : SqlInteger.ReadInt64(reader, 1), SqlFlag.Read(reader, 2),
                SqlInteger.ReadInt64(reader, 3), remapExtra is null || reader.IsDBNull(4) ? "" : reader.GetString(4)));
        }
        var roots = rows.Where(row => row.Parent is null).ToDictionary(row => row.Id);
        if (rows.Any(row => !systems.ContainsKey(row.System) || row.Parent is long parent &&
            (!roots.TryGetValue(parent, out var root) || root.System != row.System)))
            throw new DBConcurrencyException("Нарушена структура комплектующих исходной системы.");
        // Contract copy keeps system order and interleaves each root/kit. Section copy
        // keeps its previous roots-then-children order. Both use the same mapping/DML.
        IEnumerable<Source> Order(IEnumerable<Source> group)
        {
            var selected = group.Where(row => row.Parent is null && !row.Outside);
            var children = group.Where(row => row.Parent is long parent && !row.Outside && !roots[parent].Outside);
            if (!wholeContract) return selected.Concat(children);
            var byParent = children.ToLookup(row => row.Parent!.Value);
            return Interleave(selected, byParent);
        }
        // The SQL projection is already ordered by system and row. Walk contiguous
        // groups without materializing another contract-wide GroupBy lookup.
        IEnumerable<Source> Range(int start, int end)
        {
            for (var index = start; index < end; index++) yield return rows[index];
        }
        IEnumerable<Source> Ordered()
        {
            for (var start = 0; start < rows.Count;)
            {
                var end = start + 1;
                while (end < rows.Count && rows[end].System == rows[start].System) end++;
                foreach (var row in Order(Range(start, end))) yield return row;
                start = end;
            }
        }
        var ordered = Ordered();
        var made = new Dictionary<long, long>();
        foreach (var chunk in ordered.Chunk(BatchSize))
            InsertBatch(connection, transaction, systems, chunk, made, remapExtra);
    }

    private static IEnumerable<Source> Interleave(IEnumerable<Source> roots, ILookup<long, Source> children)
    {
        foreach (var root in roots)
        {
            yield return root;
            foreach (var child in children[root.Id]) yield return child;
        }
    }

    private static void InsertBatch(SqlConnection connection, SqlTransaction transaction, IReadOnlyDictionary<long, long> systems,
        IReadOnlyList<Source> rows, Dictionary<long, long> made, Func<string, string>? remapExtra)
    {
        using var command = new SqlCommand { Connection = connection, Transaction = transaction };
        var sql = new StringBuilder("SET NOCOUNT ON; DECLARE @made TABLE(src bigint PRIMARY KEY,dst bigint NOT NULL UNIQUE);");
        var expected = new HashSet<long>();
        var earlier = new HashSet<long>();
        var systemParameters = new Dictionary<long, (string Source, string Target)>();
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            if (!expected.Add(row.Id) || made.ContainsKey(row.Id)) throw new DBConcurrencyException("Повтор исходной позиции при копировании.");
            var suffix = index.ToString(CultureInfo.InvariantCulture);
            var source = "@id" + suffix;
            // A pair is immutable within this batch and may be reused by all
            // rows of that source system. Cross-system batches still bind exact IDs.
            if (!systemParameters.TryGetValue(row.System, out var bound))
            {
                bound = ("@sourceSystem" + suffix, "@targetSystem" + suffix);
                command.Parameters.Add(bound.Source, SqlDbType.BigInt).Value = row.System;
                command.Parameters.Add(bound.Target, SqlDbType.BigInt).Value = systems[row.System];
                systemParameters.Add(row.System, bound);
            }
            var (sourceSystem, targetSystem) = bound;
            command.Parameters.Add(source, SqlDbType.BigInt).Value = row.Id;
            var parent = "NULL";
            var parentPredicate = "p.parent_id IS NULL";
            if (row.Parent is long parentId)
            {
                var oldParent = "@oldParent" + suffix;
                command.Parameters.Add(oldParent, SqlDbType.BigInt).Value = parentId;
                parentPredicate = "p.parent_id=" + oldParent;
                if (made.TryGetValue(parentId, out var mapped))
                {
                    parent = "@parent" + suffix;
                    command.Parameters.Add(parent, SqlDbType.BigInt).Value = mapped;
                }
                else if (earlier.Contains(parentId))
                {
                    sql.Append("IF NOT EXISTS(SELECT 1 FROM @made WHERE src=").Append(oldParent)
                        .Append(") THROW 51007,'Missing exact copied parent',1;");
                    parent = "(SELECT dst FROM @made WHERE src=" + oldParent + ")";
                }
                else throw new DBConcurrencyException("Родитель не скопирован перед комплектующим.");
            }
            var extra = "p.extra_json";
            if (remapExtra is not null)
            {
                extra = "@extra" + suffix;
                command.Parameters.Add(extra, SqlDbType.NVarChar, -1).Value = remapExtra(row.Extra);
            }
            sql.Append($"""
                INSERT dbo.positions(system_id,parent_id,catalog_item_id,num,basis,name,unit,qty,price,
                  purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,area_manual,
                  work_price,cost_note,cost_color,work_sell,work_cost)
                OUTPUT {source},inserted.id INTO @made(src,dst)
                SELECT {targetSystem},{parent},p.catalog_item_id,p.num,p.basis,p.name,p.unit,p.qty,p.price,
                  p.purchase_price,p.note,{extra},p.source_row,p.[order],0,p.formulas,p.area_manual,
                  p.work_price,p.cost_note,p.cost_color,p.work_sell,p.work_cost
                FROM dbo.positions p WHERE p.id={source} AND p.system_id={sourceSystem} AND ISNULL(p.out_of_kp,0)=0
                  AND {parentPredicate};
                IF @@ROWCOUNT<>1 THROW 51007,'Source position changed during copy',1;
                """);
            earlier.Add(row.Id);
        }
        sql.Append("SELECT src,dst FROM @made;");
        command.CommandText = sql.ToString();
        using var result = command.ExecuteReader();
        while (result.Read())
        {
            var source = SqlInteger.ReadInt64(result, 0);
            var target = SqlInteger.ReadInt64(result, 1);
            if (!expected.Remove(source) || target <= 0 || !made.TryAdd(source, target))
                throw new DBConcurrencyException("Неоднозначный результат копирования позиции.");
        }
        if (result.NextResult() || expected.Count != 0)
            throw new DBConcurrencyException("Не все исходные позиции скопированы.");
    }
}
