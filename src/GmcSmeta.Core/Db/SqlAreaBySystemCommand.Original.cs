using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlAreaBySystemCommand
{
    internal sealed record Inspection(SqlSectionIdentity Identity, CellWriteBaseline Image);

    internal sealed class Original
    {
        internal SqlSectionIdentity Identity { get; }
        internal CellWriteBaseline Image { get; }
        internal string Title => (string)Image.Snapshot.Rows("contract").Single()["name"]!;
        internal IReadOnlyList<AreaCollapsePlan.Group> Groups { get; }

        internal static Original Capture(SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token)
        {
            if (tx.IsolationLevel != IsolationLevel.Snapshot)
                throw new InvalidOperationException("Свёртка м² использует точный снимок показанного КП.");
            var inspected = ReadOwned(conn, tx, contractId, token);
            return new Original(inspected.Identity, inspected.Image);
        }

        internal Original(SqlSectionIdentity identity, CellWriteBaseline image)
        {
            var doc = image.Snapshot.Rows("contract").Single();
            if (identity.Kind != "kp" || identity.StageOf is not null || identity.AgreementId is not null ||
                identity.BaseContractId is not null || !identity.Schema32Fixture || identity.Locked ||
                image.ContractId != identity.ContractId || doc["m2_mode"] is not "")
                throw new SqlWriteDependencyException("В S-01 пока допускается первое сворачивание м² обычного КП.");
            Identity = identity;
            Image = image;
            var rows = image.Snapshot.Rows("positions");
            var systems = image.Snapshot.Rows("systems").ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
            if (rows.Count > AreaCollapsePlan.MaxPositions || systems.Count > AreaCollapsePlan.MaxPositions)
                throw new SqlWriteDependencyException("Состав КП превышает допустимый размер свёртки м².");
            var parents = rows.Where(row => row["parent_id"] is not null)
                .Select(row => SqlInteger.RequireInt64(row["parent_id"])).ToHashSet();
            var roots = new List<AreaCollapsePlan.Position>(rows.Count);
            foreach (var row in rows)
            {
                var json = (string?)row["extra_json"];
                // Grouping changes the visible root order. Positional formula
                // references and pre-existing groups require a remap.
                if (row["formulas"] is not (null or "" or "{}") ||
                    Area.IsSummary(json) || AreaCollapsePlan.OriginalLocation(json) is not null)
                    throw new SqlWriteDependencyException("Формулы или готовые группы м² пока не поддерживаются в этой операции S-01.");
                var id = SqlInteger.RequireInt64(row["id"]);
                var system = SqlInteger.RequireInt64(row["system_id"]);
                if (row["parent_id"] is not null) continue;
                roots.Add(new(id, system, (string)systems[system]["name"]!, (string)row["name"]!, (string)row["unit"]!,
                    Decimal(row["qty"]), Decimal(row["price"]), NullableDecimal(row["purchase_price"]),
                    (double?)row["area_manual"], checked((int)SqlInteger.RequireInt64(row["order"])), json ?? "",
                    SqlFlag.Require(row["out_of_kp"]), parents.Contains(id), HasDependencies: false));
            }
            Groups = Array.AsReadOnly(AreaCollapsePlan.Build(roots, whole: false).Groups.ToArray());
            if (Groups.Count == 0) throw new SqlWriteDependencyException("В этом КП нет строк для сворачивания по системам.");
            var byId = roots.ToDictionary(row => row.Id);
            foreach (var child in Groups.SelectMany(group => group.Rows))
                _ = AreaCollapsePlan.CollapsedMetadata(byId[child.Id].ExtraJson, child.SystemId, child.Order);
        }

        private static decimal Decimal(object? raw) => Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
        private static decimal? NullableDecimal(object? raw) => raw is null ? null : Decimal(raw);

        // Project the known SQL insert and move, independent of whatever a
        // trigger (including a journal trigger) might leave in the database.
        internal CellWriteBaseline ProjectCollapsed(IReadOnlyList<long> summaries)
        {
            if (summaries.Count != Groups.Count || summaries.Any(id => id is <= 0 or > int.MaxValue) ||
                summaries.Distinct().Count() != summaries.Count)
                throw new InvalidDataException("Нет полного состава сводных строк м².");
            var rows = Image.Snapshot.Rows("positions").ToDictionary(row => SqlInteger.RequireInt64(row["id"]));
            var next = rows.Values.GroupBy(r => SqlInteger.RequireInt64(r["system_id"]))
                .ToDictionary(g => g.Key, g => checked(g.Max(r => (int)r["order"]!) + 1));
            for (var index = 0; index < summaries.Count; index++)
            {
                var id = summaries[index];
                var group = Groups[index];
                var system = group.OriginalSystemId!.Value;
                var values = AreaCollapsePlan.SumSourceRows(group.Rows.Select(child => rows[child.Id]).Select(row =>
                    new AreaCollapsePlan.SummaryComponent((string)row["name"]!, (string)row["unit"]!,
                        Decimal(row["qty"]), Decimal(row["price"]), NullableDecimal(row["purchase_price"]),
                        (double?)row["area_manual"])).ToArray());
                var order = next[system];
                next[system] = checked(order + 1);
                var projected = SqlServerDatabase.ProjectAreaSummary(id, system, order, group, values);
                var schema = rows[group.Rows[0].Id].Keys;
                if (schema.Count != projected.Count || !schema.All(projected.ContainsKey))
                    throw new SqlWriteDependencyException("Нет точной схемы строки для свёртки м².");
                if (!rows.TryAdd(id, schema.ToDictionary(key => key, key => projected[key], StringComparer.Ordinal)))
                    throw new InvalidDataException("ID сводной строки совпал с исходной позицией.");
                foreach (var child in group.Rows)
                {
                    if (child.SystemId != system) throw new InvalidDataException("Свёртка затрагивает чужую систему.");
                    var native = rows[child.Id];
                    rows[child.Id] = new(native, StringComparer.Ordinal)
                    {
                        ["parent_id"] = id,
                        ["extra_json"] = AreaCollapsePlan.CollapsedMetadata((string?)native["extra_json"], system, child.Order),
                    };
                }
            }
            var basis = Image.Snapshot;
            var tables = basis.TableNames.ToDictionary(key => key, key => basis.Rows(key).ToList());
            tables["positions"] = rows.OrderBy(r => r.Key).Select(r => r.Value).ToList();
            tables["contract"] = [new(basis.Rows("contract").Single(), StringComparer.Ordinal) { ["m2_mode"] = "sys" }];
            return new(new UndoSnapshot(Image.ContractId, tables), Image.Context);
        }

        internal static bool MatchesImage(CellWriteBaseline expected, CellWriteBaseline actual)
        {
            if (!expected.MatchesDocument(actual)) return false;
            var observedRows = actual.Snapshot.Rows("positions");
            var expectedRows = expected.Snapshot.Rows("positions");
            for (var index = 0; index < expectedRows.Count; index++)
                foreach (var column in expectedRows[index])
                    if (!SqlWriteValue.From(column.Value).MatchesNative(observedRows[index][column.Key])) return false;
            return true;
        }

        internal static Inspection ReadOwned(SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token)
        {
            var identity = SqlSectionOrderOriginal.ReadOwnedIdentity(conn, tx, contractId, token);
            if (identity.Kind != "kp" || identity.StageOf is not null || identity.BaseContractId is not null ||
                identity.AgreementId is not null || identity.Locked || !identity.Schema32Fixture)
                throw new SqlWriteDependencyException("Свёртка м² S-01 доступна только в обычном неподписанном КП.");
            var write = tx.IsolationLevel == IsolationLevel.ReadCommitted;
            var sql = write ? ExternalReferencesSql : ExternalReferencesSql.Replace(" WITH (HOLDLOCK)", "", StringComparison.Ordinal);
            using var linked = new SqlCommand(sql, conn, tx);
            linked.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            using (SqlReadCancellation.Register(linked, token))
                if (SqlFlag.Require(SqlReadCancellation.Scalar(linked, token)))
                    throw new SqlWriteDependencyException("У КП есть связанные акты, этапы, закупки, движения или чужие строки.");
            var image = SqlServerDatabase.ReadCellWriteBaseline(conn, tx, checked((int)contractId), token)
                ?? throw new SqlWriteDependencyException("Не прочитан точный состав КП для м².");
            return new Inspection(identity, image);
        }

        internal const string ExternalReferencesSql = """
            SELECT CONVERT(bit, CASE WHEN EXISTS(
              SELECT 1 FROM dbo.contracts WITH (HOLDLOCK) WHERE stage_of=@contract OR base_contract_id=@contract)
            OR EXISTS(SELECT 1 FROM dbo.acts WITH (HOLDLOCK) WHERE contract_id=@contract)
            OR EXISTS(
              SELECT 1 FROM dbo.positions p WITH (HOLDLOCK) JOIN dbo.systems sy WITH (HOLDLOCK) ON sy.id=p.system_id
              WHERE sy.contract_id=@contract AND
                (p.stage_src IS NOT NULL
                 OR EXISTS(SELECT 1 FROM dbo.positions x WITH (HOLDLOCK) WHERE x.stage_src=p.id OR (x.parent_id=p.id AND x.system_id<>p.system_id))
                 OR EXISTS(SELECT 1 FROM dbo.act_lines a WITH (HOLDLOCK) WHERE a.position_id=p.id)
                 OR EXISTS(SELECT 1 FROM dbo.procurement q WITH (HOLDLOCK) WHERE q.position_id=p.id)
                 OR EXISTS(SELECT 1 FROM dbo.movements m WITH (HOLDLOCK) WHERE m.position_id=p.id)
                 OR EXISTS(SELECT 1 FROM dbo.shipment_lines s WITH (HOLDLOCK) WHERE s.position_id=p.id)))
            THEN 1 ELSE 0 END);
            """;
    }
}
