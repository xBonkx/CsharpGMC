using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerCostSummary
{
    /// <summary>Pure projection for an already connection/document-bound published view.
    /// The caller still reads SQL revision before and after, and retains all publication guards.</summary>
    public static CostMaterialsData? TryMaterialsFromPublishedBaseline(CellWriteBaseline? baseline,
        int contractId, string? snapshotRevision, string? observedRevision, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (baseline is null || contractId <= 0 || baseline.ContractId != contractId ||
            !baseline.Snapshot.IsSqlReadback || string.IsNullOrWhiteSpace(snapshotRevision) ||
            !string.Equals(snapshotRevision, observedRevision, StringComparison.Ordinal)) return null;
        return MaterialsSnapshotProjection.TryBuild(baseline, token);
    }
}

internal static class MaterialsSnapshotProjection
{
    // Wire format of ReadCellWriteBaseline's context SELECT. Source guards enforce this contract.
    internal const int TagsContextOrdinal = 1;
    internal const int SuppliersContextOrdinal = 3;
    internal const int ContextFieldCount = 13;
    private sealed class Unsupported : Exception { }
    private static object? Field(Dictionary<string, object?> row, string name) =>
        row.TryGetValue(name, out var value) ? value : throw new Unsupported();
    private static long Id(Dictionary<string, object?> row, string name) => SqlInteger.RequireInt64(Field(row, name));
    private static long? OptionalId(Dictionary<string, object?> row, string name) =>
        Field(row, name) is { } value ? SqlInteger.RequireInt64(value) : null;
    private static string Text(Dictionary<string, object?> row, string name) => Field(row, name) switch
    { null => "", string value => value, _ => throw new Unsupported() };
    private static bool Flag(Dictionary<string, object?> row, string name) =>
        Field(row, name) is { } value && SqlFlag.Require(value);
    private static decimal? Number(Dictionary<string, object?> row, string name)
    {
        var value = Field(row, name);
        if (value is null) return null;
        if (value is not (byte or short or int or long or float or double or decimal)) throw new Unsupported();
        return Money.FromDouble(Convert.ToDouble(value, CultureInfo.InvariantCulture));
    }

    internal static CostMaterialsData? TryBuild(CellWriteBaseline baseline, CancellationToken token)
    {
        try
        {
            var snapshot = baseline.Snapshot;
            if (new[] { "contract", "systems", "positions", "procurement" }.Any(t => !snapshot.TableNames.Contains(t))) return null;
            var contracts = snapshot.Rows("contract");
            if (contracts.Count != 1 || Id(contracts[0], "id") != baseline.ContractId) return null;
            var contract = contracts[0];
            var systemRows = snapshot.Rows("systems").Select(row =>
            {
                token.ThrowIfCancellationRequested();
                if (Id(row, "contract_id") != baseline.ContractId) throw new Unsupported();
                return (Id: Id(row, "id"), Order: OptionalId(row, "order"), Row: row);
            }).OrderBy(s => s.Order).ThenBy(s => s.Id).ToArray();
            var systems = new List<(long Id, string Name, bool IsSub, long? ParentId)>();
            var bySystem = new Dictionary<long, long?>();
            foreach (var s in systemRows)
            {
                token.ThrowIfCancellationRequested();
                if (!bySystem.TryAdd(s.Id, s.Order)) return null;
                var parent = OptionalId(s.Row, "parent_id");
                systems.Add((s.Id, Text(s.Row, "name"), parent is not null, parent));
            }
            var allIds = new HashSet<long>();
            var positions = new List<(long Id, long System, long? SystemOrder, long? Order, Dictionary<string, object?> Row)>();
            foreach (var p in snapshot.Rows("positions"))
            {
                token.ThrowIfCancellationRequested();
                var id = Id(p, "id"); var system = Id(p, "system_id");
                if (!allIds.Add(id) || !bySystem.TryGetValue(system, out var systemOrder)) return null;
                if (!Flag(p, "out_of_kp")) positions.Add((id, system, systemOrder, OptionalId(p, "order"), p));
            }
            var procurement = new Dictionary<long, Dictionary<string, object?>>();
            foreach (var p in snapshot.Rows("procurement"))
            {
                token.ThrowIfCancellationRequested();
                var position = Id(p, "position_id");
                if (!allIds.Contains(position) || !procurement.TryAdd(position, p)) return null;
            }
            using var context = JsonDocument.Parse(baseline.Context);
            var rowRounding = ReadRowRounding(context.RootElement, Text(contract,"form"),token);
            var suppliers = procurement.Count == 0 ? new Dictionary<long, string>() : ReadSuppliers(context.RootElement, token);
            var result = new List<CostMaterialsPosition>(positions.Count);
            foreach (var p in positions.OrderBy(p => p.SystemOrder).ThenBy(p => p.System).ThenBy(p => p.Order).ThenBy(p => p.Id))
            {
                token.ThrowIfCancellationRequested();
                var row = p.Row; var name = Text(row, "name");
                decimal? fact = null; var supplier = ""; object? rawFact = null;
                if (procurement.TryGetValue(p.Id, out var pr))
                {
                    fact = Number(pr, "cost_price"); rawFact = Field(pr,"cost_price");
                    if (OptionalId(pr, "supplier_id") is { } supplierId) supplier = suppliers.GetValueOrDefault(supplierId, "");
                }
                result.Add(new CostMaterialsPosition(p.Id, p.System, OptionalId(row, "parent_id"), name, Text(row, "unit"),
                    Number(row, "qty") ?? 0m, Number(row, "price") ?? 0m, Number(row, "purchase_price"), fact,
                    supplier, Text(row, "cost_color"), Text(row, "cost_note"), EstimateStatistics.IsWorkName(name))
                { IsAreaSummary = Area.IsSummary(Text(row, "extra_json")) }
                    .CaptureNativeSaleInputs(Field(row,"qty"),Field(row,"price"))
                    .CaptureNativeCostInputs(Field(row,"purchase_price"),rawFact,false,null));
            }
            token.ThrowIfCancellationRequested();
            return new CostMaterialsData(systems, result, Number(contract, "transport_amount") ?? 0m,
                Number(contract, "transport_cost"), Flag(contract, "locked"))
                { TransportNoteJson = Text(contract, "transport_note"), NativeRowRounding = rowRounding };
        }
        catch (Exception error) when (error is Unsupported or InvalidCastException or OverflowException or FormatException or JsonException)
        {
            return null; // Unsupported shape: caller executes the original SQL read.
        }
    }

    private static JsonDocument ReadContextRows(JsonElement context,int ordinal)
    {
        if (context.ValueKind != JsonValueKind.Array || context.GetArrayLength() != ContextFieldCount ||
            context[ordinal].ValueKind != JsonValueKind.String) throw new Unsupported();
        return JsonDocument.Parse(context[ordinal].GetString()!);
    }

    private static CostMaterialsData.MaterialRowRounding ReadRowRounding(JsonElement context, string form,CancellationToken token)
    {
        using var tags = ReadContextRows(context,TagsContextOrdinal);
        if(tags.RootElement.ValueKind!=JsonValueKind.Array)throw new Unsupported();
        string? Text(JsonElement row,string field) => row.GetProperty(field).ValueKind switch
        { JsonValueKind.Null=>null, JsonValueKind.String=>row.GetProperty(field).GetString(), _=>throw new Unsupported() };
        var result=CostMaterialsData.MaterialRowRounding.Read(form,null,null);
        bool matched=false;
        foreach(var row in tags.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if(row.ValueKind!=JsonValueKind.Object || !row.TryGetProperty("key",out _) || !row.TryGetProperty("rules",out _))
                throw new Unsupported();
            var key=Text(row,"key");
            if(form.Length==0 || key!=form)continue;
            if(matched)return result with {Decision=null};
            var rules=Text(row,"rules");
            result=CostMaterialsData.MaterialRowRounding.Read(form,key,rules,rules?.Length>16000);
            matched=true;
        }
        return result;
    }

    private static Dictionary<long, string> ReadSuppliers(JsonElement context, CancellationToken token)
    {
        using var inner = ReadContextRows(context,SuppliersContextOrdinal);
        if (inner.RootElement.ValueKind != JsonValueKind.Array) throw new Unsupported();
        var result = new Dictionary<long, string>();
        foreach (var row in inner.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || !row.TryGetProperty("name", out var name)) throw new Unsupported();
            var text = name.ValueKind switch { JsonValueKind.Null => "", JsonValueKind.String => name.GetString()!, _ => throw new Unsupported() };
            if (!result.TryAdd(number, text)) throw new Unsupported();
        }
        return result;
    }
}
