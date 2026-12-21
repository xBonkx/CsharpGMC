using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal sealed partial class SqlFinancialGraphCommand
{
    internal static bool SupportsEstimatePriceDiscount(SqlFinancialGraphOriginal o)
    {
        if (!o.EstimateCells || o.Identity is not { Locked: false, Schema32Fixture: true } ||
            o.Graph.OwnerId != o.Identity.ContractId) return false;
        var contract = SqlWriteEntity.Contract;
        return o.Graph.Cells.TryGetValue(new(contract, o.Identity.ContractId, "object_id"), out var target) &&
            target.MatchesNative(o.Identity.ObjectId) &&
            o.Graph.Cells.ContainsKey(new(contract, o.Identity.ContractId, "smr_mode")) &&
            o.Graph.Cells.ContainsKey(new(contract, o.Identity.ContractId, "smr_amount")) &&
            o.Graph.Cells.ContainsKey(new(contract, o.Identity.ContractId, "name"));
    }

    internal static SqlFinancialGraphCommand CreateEstimatePriceDiscount(SqlFinancialGraphOriginal o,
        decimal percent, bool smr, bool wholeRubles, Guid operation, Guid session)
    {
        if (!SupportsEstimatePriceDiscount(o))
            throw new SqlWriteDependencyException("Скидка на расценки недоступна для этого документа.");
        if (percent == 0m || percent >= 100m)
            throw new ArgumentException("Скидка должна быть от 0 до 100%.", nameof(percent));
        var owner = o.Identity.ContractId;
        var objectId = o.Identity.ObjectId;
        var before = o.Graph;
        var k = (double)(1m - percent / 100m);
        var digits = wholeRubles ? 0 : 2;
        SqlWriteValue Cell(SqlWriteEntity entity, long id, string field) =>
            before.Cells.TryGetValue(new(entity, id, field), out var value)
                ? value : throw new SqlWriteDependencyException("Неполный финансовый граф сметы.");
        var positions = before.Cells.Keys
            .Where(key => key.Entity == SqlWriteEntity.Position && key.Field == "system_id")
            .Select(key => key.Id).Distinct().Order().ToArray();
        var systemIds = before.Cells.Keys
            .Where(key => key.Entity == SqlWriteEntity.System && key.Field == "contract_id" &&
                Equals(before.Cells[key].Value, owner))
            .Select(key => key.Id).Order().ToArray();
        bool Own(long position)
        {
            var system = Cell(SqlWriteEntity.Position, position, "system_id");
            return system.Value is long id && before.Cells.TryGetValue(
                new(SqlWriteEntity.System, id, "contract_id"), out var contract) &&
                Equals(contract.Value, owner);
        }
        bool TopLevel(long position) => Own(position) &&
            Cell(SqlWriteEntity.Position, position, "parent_id").Value is null &&
            Cell(SqlWriteEntity.Position, position, "out_of_kp").Value is false;
        var cells = before.Cells.ToDictionary(pair => pair.Key, pair => pair.Value);
        void Set(SqlWriteEntity entity, long id, string field, SqlWriteValue value) =>
            cells[new(entity, id, field)] = value;
        void ClearFormula(string field)
        {
            foreach (var position in positions)
            {
                if (!TopLevel(position)) continue;
                var current = cells[new(SqlWriteEntity.Position, position, "formulas")];
                var raw = current.Value;
                if (raw is not (null or string)) throw new SqlWriteDependencyException("Некорректные формулы строки сметы.");
                var json = raw as string ?? "";
                if (!json.Contains("\"" + field + "\"", StringComparison.Ordinal)) continue;
                string next;
                try
                {
                    if (JsonNode.Parse(json) is not JsonObject node || !node.Remove(field)) continue;
                    next = node.Count == 0 ? "" : node.ToJsonString();
                }
                catch (JsonException) { continue; }
                Set(SqlWriteEntity.Position, position, "formulas",
                    SqlWriteValue.From(next.Length == 0 ? null : next));
            }
        }

        foreach (var position in positions)
        {
            if (!TopLevel(position)) continue;
            var price = Cell(SqlWriteEntity.Position, position, "price");
            if (price.Value is not double value || value == 0d) continue;
            Set(SqlWriteEntity.Position, position, "price",
                SqlWriteValue.From(SqlEstimatePriceDiscount.Scale(value, k, digits)));
        }
        ClearFormula("price");

        var modeValue = Cell(SqlWriteEntity.Contract, owner, "smr_mode").Value;
        var smrMode = modeValue switch
        {
            null => "sum",
            string text => text,
            _ => throw new SqlWriteDependencyException("Некорректный режим СМР документа.")
        };
        if (smr && smrMode == "pos")
        {
            foreach (var position in positions)
            {
                if (!TopLevel(position)) continue;
                var work = Cell(SqlWriteEntity.Position, position, "work_price");
                if (work.Value is not double value || value == 0d) continue;
                Set(SqlWriteEntity.Position, position, "work_price",
                    SqlWriteValue.From(SqlEstimatePriceDiscount.Scale(value, k, digits)));
            }
            ClearFormula("work_price");
        }
        if (smr && smrMode == "systems")
        {
            foreach (var system in systemIds)
            {
                var amount = Cell(SqlWriteEntity.System, system, "smr_amount");
                if (amount.Value is not double value || value == 0d) continue;
                Set(SqlWriteEntity.System, system, "smr_amount",
                    SqlWriteValue.From(SqlEstimatePriceDiscount.Scale(value, k, digits)));
            }
        }
        else if (smr && smrMode != "percent")
        {
            var amount = Cell(SqlWriteEntity.Contract, owner, "smr_amount");
            if (amount.Value is double value && value != 0d)
                Set(SqlWriteEntity.Contract, owner, "smr_amount",
                    SqlWriteValue.From(SqlEstimatePriceDiscount.Scale(value, k, 2)));
        }

        var expected = new SqlLinkedFinancialGraph.Snapshot(owner, cells);
        SqlWriteChange[]? witnesses = null;
        if (SqlLinkedFinancialGraph.Changes(before, expected).Count == 0)
        {
            var target = new SqlWriteTarget(SqlWriteEntity.Contract, owner, "smr_mode");
            witnesses = [new(target, before.Cells[target], before.Cells[target])];
        }
        var title = Cell(SqlWriteEntity.Contract, owner, "name").Value switch
        {
            null => "",
            string text => text,
            _ => throw new SqlWriteDependencyException("Некорректное имя документа.")
        };
        void Guard(SqlConnection conn, SqlTransaction tx)
        {
            EstimateMutationScope.RequireDocument(conn, tx, owner, allowLocked: false);
            using var cmd = new SqlCommand(
                "SELECT discount_percent FROM dbo.contracts WITH (UPDLOCK,HOLDLOCK) WHERE id=@id", conn, tx);
            cmd.Parameters.Add("@id", System.Data.SqlDbType.BigInt).Value = owner;
            var raw = cmd.ExecuteScalar();
            if (raw is null or DBNull) throw new SqlWriteDependencyException("Документ не найден.");
            if (Convert.ToDouble(raw, CultureInfo.InvariantCulture) != 0d)
                throw new SqlWriteDependencyException("Сначала снимите итоговую скидку, чтобы не применить две скидки.");
        }
        return new(o, expected, operation, session,
            (conn, tx, _) => SqlEstimatePriceDiscount.ApplyCore(conn, tx, owner, objectId, title, smrMode,
                percent, smr, wholeRubles),
            externalGuard: Guard, witnesses: witnesses);
    }
}
