using System.Text.Json;

namespace GmcSmeta.Core.Domain;

internal static class AccessListHistoryPreview
{
    internal sealed record Row(string Kind, string Name, string Detail);
    internal static IReadOnlyList<Row> Read(string payload)
    {
        static InvalidDataException Bad() => new("Формат сохранённого состава не распознан. Запись истории не изменялась.");
        static JsonElement Field(JsonElement obj, string key)
        {
            if (obj.ValueKind != JsonValueKind.Object) throw Bad();
            JsonElement value = default;
            foreach (var p in obj.EnumerateObject())
                if (p.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    if (value.ValueKind != JsonValueKind.Undefined) throw Bad();
                    value = p.Value;
                }
            return value;
        }
        static string Text(JsonElement item, string key) => Field(item,key) is { ValueKind: JsonValueKind.String } text
            ? text.GetString()! : throw Bad();
        try
        {
            using var json = JsonDocument.Parse(payload);
            var rows = new List<Row>();
            void Add(string group, string label, string name, string detail)
            {
                var items = Field(json.RootElement, group);
                if (items.ValueKind != JsonValueKind.Array) throw Bad();
                var ids = new HashSet<long>();
                foreach (var item in items.EnumerateArray())
                {
                    var key = Field(item,"Id");
                    if (key.ValueKind != JsonValueKind.Number || !key.TryGetInt64(out var id) || id <= 0 || !ids.Add(id)) throw Bad();
                    rows.Add(new(label, Text(item,name), Text(item,detail)));
                }
            }
            Add("People", "Сотрудник", "Fio", "Post");
            if (rows.Count == 0) throw Bad(); // Actual issuance requires at least one employee.
            Add("Cars", "Автомобиль", "Model", "Plate");
            return rows;
        }
        catch (JsonException) { throw Bad(); }
    }
}
