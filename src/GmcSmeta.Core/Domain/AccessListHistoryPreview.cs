using System.Text.Json;

namespace GmcSmeta.Core.Domain;

internal static class AccessListHistoryPreview
{
    internal sealed record Row(string Kind, string Name, string Detail);
    internal sealed record Selection(IReadOnlyList<long> People, IReadOnlyList<long> Cars,
        string? Intro, bool HasCompany, long? CompanyId)
    {
        // Missing historical IDs are not empty selections. Keep the existing
        // local draft unless the entire previous selection can be restored.
        internal MissingSelection Missing(IEnumerable<long> people, IEnumerable<long> cars, IEnumerable<long> companies)
        {
            var availablePeople = people.ToHashSet(); var availableCars = cars.ToHashSet();
            return new(People.Where(id => !availablePeople.Contains(id)).ToArray(),
                Cars.Where(id => !availableCars.Contains(id)).ToArray(),
                HasCompany && CompanyId is long companyId && !companies.Contains(companyId) ? companyId : null);
        }
    }
    internal sealed record MissingSelection(IReadOnlyList<long> People, IReadOnlyList<long> Cars, long? Company)
    {
        internal bool Any => People.Count != 0 || Cars.Count != 0 || Company is not null;
    }
    private sealed record Parsed(IReadOnlyList<Row> Rows, Selection? Selection);

    internal static IReadOnlyList<Row> Read(string payload) => Parse(payload, selection: false).Rows;
    internal static Selection ReadSelection(string payload,bool requireReviewedDeleteShape=false) =>
        Parse(payload,selection:true,requireReviewedDeleteShape).Selection!;

    private static Parsed Parse(string payload, bool selection,bool requireReviewedDeleteShape=false)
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
            if(requireReviewedDeleteShape)AccessDirectoryDeleteHistoryShape.RequireList(json.RootElement);
            var rows = new List<Row>();
            IReadOnlyList<long> Add(string group, string label, string name, string detail)
            {
                var items = Field(json.RootElement, group);
                if (items.ValueKind != JsonValueKind.Array) throw Bad();
                var ids = new HashSet<long>();
                var ordered = new List<long>();
                foreach (var item in items.EnumerateArray())
                {
                    var key = Field(item,"Id");
                    if (key.ValueKind != JsonValueKind.Number || !key.TryGetInt64(out var id) || id <= 0 || !ids.Add(id)) throw Bad();
                    rows.Add(new(label, Text(item,name), Text(item,detail)));
                    if (selection) ordered.Add(id);
                }
                return ordered.AsReadOnly();
            }
            var people = Add("People", "Сотрудник", "Fio", "Post");
            if (rows.Count == 0) throw Bad(); // Actual issuance requires at least one employee.
            var cars = Add("Cars", "Автомобиль", "Model", "Plate");
            if (!selection) return new(rows, null);
            // Legacy omitted metadata preserves the current draft. Explicit
            // null CompanyId is a real choice, not a missing or invalid ID.
            var introField = Field(json.RootElement, "Intro");
            string? intro = introField.ValueKind switch
            {
                JsonValueKind.Undefined => null,
                JsonValueKind.String => introField.GetString(),
                _ => throw Bad()
            };
            var companyField = Field(json.RootElement, "CompanyId");
            long? company = companyField.ValueKind switch
            {
                JsonValueKind.Undefined or JsonValueKind.Null => null,
                JsonValueKind.Number when companyField.TryGetInt64(out var id) && id > 0 => id,
                _ => throw Bad()
            };
            return new(rows, new(people, cars, intro, companyField.ValueKind != JsonValueKind.Undefined, company));
        }
        catch (JsonException) { throw Bad(); }
    }
}
