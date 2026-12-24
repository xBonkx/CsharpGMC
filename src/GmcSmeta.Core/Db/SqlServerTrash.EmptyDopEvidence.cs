using System.Text.Json;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerTrash
{
    internal const string EmptyDopMarker = "empty_legal_dop";
    internal sealed record EmptyDopEvidence(long OldId, long ObjectId, long AgreementId, long ParentMainId,
        long CompanyId, string Number, string AnnexNumber, long Order, Guid OperationId, Guid ClientSessionId);

    private static readonly string[] EmptyDopSections =
    [
        "systems", "positions", "procurement", "movements", "acts", "act_lines", "shipment_lines",
        "smr_costs", "attachments", "spec_revisions", "contract_links", "price_links"
    ];

    // Only the canonical DumpContracts groups can be restored. All their empty
    // witnesses are required, not inferred from missing fields.
    private static JsonElement RequireEmptyDopSnapshotRow(JsonElement snapshot, bool versioned)
    {
        var root = ExactDopFields(snapshot);
        if (root.Count != EmptyDopSections.Length + (versioned ? 2 : 1) || EmptyDopSections.Any(section =>
            !root.TryGetValue(section, out var rows) || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 0))
            throw InvalidEmptyDop();
        var contracts = root.GetValueOrDefault("contracts");
        if (contracts.ValueKind != JsonValueKind.Array || contracts.GetArrayLength() != 1)
            throw InvalidEmptyDop();
        return contracts[0];
    }

    internal static EmptyDopEvidence RequireEmptyDopEnvelope(JsonElement envelope)
    {
        var row = ExactDopFields(RequireEmptyDopSnapshotRow(envelope, versioned: true));
        var marker = ExactDopFields(envelope.TryGetProperty(EmptyDopMarker, out var value) ? value : default);
        if (marker.Count != 10 || Key(marker, "protocol") != 1)
            throw InvalidEmptyDop();
        var evidence = new EmptyDopEvidence(Key(marker, "document_id"), Key(marker, "object_id"),
            Key(marker, "agreement_id"), Key(marker, "parent_main_id"), Key(marker, "company_id"),
            Text(marker, "number"), Text(marker, "annex_number"), Key(row, "order"),
            Id(marker, "operation_id"), Id(marker, "client_session_id"));
        if (evidence.OldId == evidence.ParentMainId || evidence.OldId > int.MaxValue ||
            evidence.ParentMainId > int.MaxValue || evidence.ObjectId > int.MaxValue ||
            evidence.Number.Length > 64 || evidence.AnnexNumber.Length != 0 ||
            row.Values.Any(field => field.ValueKind is JsonValueKind.Array or JsonValueKind.Object) ||
            Key(row, "id") != evidence.OldId || Key(row, "object_id") != evidence.ObjectId ||
            Key(row, "agreement_id") != evidence.AgreementId || Key(row, "base_contract_id") != evidence.ParentMainId ||
            Key(row, "company_id") != evidence.CompanyId || Text(row, "kind") != "dop" ||
            Text(row, "number") != evidence.Number || Text(row, "annex_number") != evidence.AnnexNumber ||
            row.GetValueOrDefault("locked").ValueKind != JsonValueKind.False ||
            row.GetValueOrDefault("stage_rest").ValueKind != JsonValueKind.False ||
            row.GetValueOrDefault("stage_of").ValueKind != JsonValueKind.Null ||
            row.GetValueOrDefault("stage_no").ValueKind != JsonValueKind.Null)
            throw InvalidEmptyDop();
        return evidence;

        static Guid Id(Dictionary<string, JsonElement> fields, string name)
        {
            var text = Text(fields, name);
            if (!Guid.TryParseExact(text, "N", out var id) || id == Guid.Empty || id.ToString("N") != text)
                throw InvalidEmptyDop();
            return id;
        }

        static long Key(Dictionary<string, JsonElement> fields, string name) =>
            fields.TryGetValue(name, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetInt64(out var id) && id > 0 ? id : throw InvalidEmptyDop();

        static string Text(Dictionary<string, JsonElement> fields, string name) =>
            fields.TryGetValue(name, out var field) && field.ValueKind == JsonValueKind.String &&
            field.GetString() is string text ? text : throw InvalidEmptyDop();
    }

    // Empty rows alone do not prove zero contribution to the ordinary
    // legal/KS overview. When retained DS have acts or a signed estimate,
    // admit only a neutral ordinary header at its original native VAT, not a second
    // financial algorithm or a normalized/rounded total. Apply the same
    // witness to the stored envelope before restoration.
    internal static void RequireNeutralEmptyDop(JsonElement envelope, long vatRateBits)
    {
        var row = ExactDopFields(RequireEmptyDopSnapshotRow(envelope, versioned: true));
        bool Empty(string key) => row.GetValueOrDefault(key) is { ValueKind: JsonValueKind.Null } ||
            row.GetValueOrDefault(key) is { ValueKind: JsonValueKind.String } text && text.GetString() == "";
        bool Zero(string key) => row.GetValueOrDefault(key) is { ValueKind: JsonValueKind.Null } ||
            row.GetValueOrDefault(key) is { ValueKind: JsonValueKind.Number } number &&
            number.TryGetDouble(out var value) && value == 0d;
        bool Text(string key, string expected) => row.GetValueOrDefault(key) is { ValueKind: JsonValueKind.String } field &&
            field.GetString() == expected;
        var vat = row.GetValueOrDefault("vat_rate");
        if (vat.ValueKind != JsonValueKind.Number || !vat.TryGetDouble(out var rate) ||
            !double.IsFinite(rate) || BitConverter.DoubleToInt64Bits(rate) != vatRateBits ||
            !Text("form", "") || !Text("smr_mode", "sum") ||
            !Empty("m2_mode") || !Empty("ks_site_part") || !Empty("transport_note") ||
            new[] { "declared_material", "declared_total", "stage_sum" }.Any(key =>
                row.GetValueOrDefault(key).ValueKind != JsonValueKind.Null) ||
            new[] { "smr_percent", "smr_amount", "transport_amount", "pnr_amount", "discount_percent",
                "transport_cost", "pnr_cost", "consumables_cost", "other_cost", "reserve_cost" }.Any(key => !Zero(key)))
            throw new SqlWriteDependencyException("ДС с суммами или особой формой нельзя переносить отдельно от существующих КС или подписанной сметы.");
    }

    private static Dictionary<string, JsonElement> ExactDopFields(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw InvalidEmptyDop();
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in value.EnumerateObject())
        {
            // Native SQL column lookup ignores case so even differently cased
            // duplicates cannot witness two distinct fields.
            if (!unique.Add(field.Name)) throw InvalidEmptyDop();
            fields.Add(field.Name, field.Value);
        }
        return fields;
    }

    // The only permitted row difference is its newly generated PK. Read back
    // in native JSON through DumpContracts, as used to write the trash payload.
    internal static void RequireRestoredEmptyDopRows(JsonElement expected, JsonElement current, long restoredId)
    {
        var evidence = RequireEmptyDopEnvelope(expected);
        var before = ExactDopFields(RequireEmptyDopSnapshotRow(expected, versioned: true));
        var after = ExactDopFields(RequireEmptyDopSnapshotRow(current, versioned: false));
        var id = after.GetValueOrDefault("id");
        if (restoredId is <= 0 or > int.MaxValue || restoredId == evidence.OldId || restoredId == evidence.ParentMainId ||
            before.Count != after.Count || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var observed) ||
            observed != restoredId || before.Any(field => field.Key != "id" &&
                (!after.TryGetValue(field.Key, out var actual) || actual.ValueKind != field.Value.ValueKind ||
                 (actual.ValueKind == JsonValueKind.String
                     ? actual.GetString() != field.Value.GetString()
                     : actual.GetRawText() != field.Value.GetRawText()))))
            throw InvalidEmptyDop();
    }

    private static InvalidDataException InvalidEmptyDop() =>
        new("Корзина не подтверждает пустое допсоглашение и его исходное основание.");
}
