using System.Data.Common;
using System.Text.Json;

namespace GmcSmeta.Core.Domain;

/// <summary>
/// Правила заказчика (тег формы документа) — как db.tag_rules в Python-версии.
/// Хранятся в таблице tags полем rules (JSON), читаются один раз в память.
/// Встроенные: dns (НДС сверху, их КС), r4 (нумерация вручную).
/// </summary>
public sealed class TagRules
{
    private readonly Dictionary<string, HashSet<string>> _rules = new(StringComparer.Ordinal);
    private readonly Dictionary<string,bool?> _roundRows = new(StringComparer.Ordinal);

    public static TagRules Load(DbConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT [key], rules FROM tags";
        using var r = cmd.ExecuteReader();
        return Read(r);
    }

    public static TagRules Load(Microsoft.Data.SqlClient.SqlConnection conn, CancellationToken token,
        Microsoft.Data.SqlClient.SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT [key], rules FROM tags";
        using var cancellation = GmcSmeta.Core.Db.SqlReadCancellation.Register(cmd, token);
        using var reader = GmcSmeta.Core.Db.SqlReadCancellation.ExecuteReader(cmd, token);
        var result = new TagRules();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            result.ReadCurrent(reader);
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    // Object cards need names and exactly the same rule snapshot for both
    // estimate and finance projections. Read both in one SQL Server command.
    internal static TagRules LoadWithNames(Microsoft.Data.SqlClient.SqlConnection conn,
        out Dictionary<string, string> names, CancellationToken token = default,
        Microsoft.Data.SqlClient.SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT [key], rules, name FROM tags";
        using var registration = GmcSmeta.Core.Db.SqlReadCancellation.Register(cmd, token);
        using var reader = GmcSmeta.Core.Db.SqlReadCancellation.ExecuteReader(cmd, token);
        var result = new TagRules();
        names = new Dictionary<string, string>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            result.ReadCurrent(reader);
            var key = reader.IsDBNull(0) ? "" : reader.GetString(0);
            names[key] = reader.IsDBNull(2) ? "" : reader.GetString(2);
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    /// <summary>Читает правила из уже открытого reader'а (батч загрузки сметы).</summary>
    public static TagRules Read(DbDataReader r)
    {
        var result = new TagRules();
        while (r.Read()) result.ReadCurrent(r);
        return result;
    }

    internal static async Task<TagRules> ReadSqlAsync(DbDataReader r, CancellationToken token)
    {
        var result = new TagRules();
        while (await r.ReadAsync(token).ConfigureAwait(false)) result.ReadCurrent(r);
        return result;
    }

    private void ReadCurrent(DbDataReader r)
    {
        var key = r.IsDBNull(0) ? "" : r.GetString(0);
        if (key.Length == 0) return;
        var json = r.IsDBNull(1) ? "" : r.GetString(1);
        var set = new HashSet<string>(StringComparer.Ordinal);
        bool? roundRows=null;
        if (json.Length > 0)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                roundRows=ExplicitRoundRows(doc.RootElement,set);
            }
            catch (System.Text.Json.JsonException)
            {
                // битые правила = нет правил; так же ведёт себя Python-версия
            }
        }
        // Duplicate rows for a form do not prove a rule, even when the last
        // row has valid JSON. Preserve Has()'s historical behaviour for all other paths.
        _roundRows[key]=_rules.ContainsKey(key) ? null : roundRows;
        _rules[key] = set;
    }

    // Unlike Has(), false means that this exact form explicitly supplied false.
    internal bool? ExplicitRoundRows(string form) => string.IsNullOrEmpty(form) ? null : _roundRows.GetValueOrDefault(form);

    internal static bool? ParseExplicitRoundRows(string? rulesJson)
    {
        if (string.IsNullOrWhiteSpace(rulesJson)) return null;
        try { using var doc=JsonDocument.Parse(rulesJson); return ExplicitRoundRows(doc.RootElement); }
        catch (JsonException) { return null; }
    }

    private static bool? ExplicitRoundRows(JsonElement rules,HashSet<string>? enabled=null)
    {
        if (rules.ValueKind!=JsonValueKind.Object) return null;
        bool? exact=null;
        bool ambiguous=false;
        foreach (var p in rules.EnumerateObject())
        {
            if (p.Value.ValueKind==JsonValueKind.True) enabled?.Add(p.Name);
            if (!p.NameEquals("round_rows")) continue;
            if (exact.HasValue || p.Value.ValueKind is not (JsonValueKind.False or JsonValueKind.True)) ambiguous=true;
            else exact=p.Value.GetBoolean();
        }
        return ambiguous ? null : exact;
    }

    /// <summary>Включено ли правило у формы документа («vat_top», «round_rows», «num_manual»…).</summary>
    public bool Has(string form, string rule) =>
        form.Length > 0 && _rules.TryGetValue(form, out var set) && set.Contains(rule);

    internal bool HasOnly(string form, string rule) =>
        _rules.TryGetValue(form, out var set) && set.Count == 1 && set.Contains(rule);
}
