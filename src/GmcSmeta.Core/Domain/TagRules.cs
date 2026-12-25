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
    internal enum RoundRowsRule { Absent, Disabled, Enabled, Malformed }
    // Keep proven state separate from the historical effective rule. E.g. a
    // duplicate true property still enabled rounding before it proved a rule.
    internal readonly record struct RoundRowsDecision(RoundRowsRule Rule, bool Effective)
    {
        internal bool? Explicit => Rule switch
        {
            RoundRowsRule.Disabled => false, RoundRowsRule.Enabled => true, _ => null
        };
    }
    private readonly Dictionary<string,RoundRowsDecision> _roundRows = new(StringComparer.Ordinal);
    // Exact row/NULL/absence evidence for retained document projections; a
    // duplicate key is not a certified rule snapshot even when flags agree.
    internal readonly record struct FormEvidence(bool Present,string? Raw);
    private readonly Dictionary<string,FormEvidence?> _formEvidence=new(StringComparer.Ordinal);
    internal FormEvidence? ExactForm(string form) => _formEvidence.TryGetValue(form,out var evidence) ? evidence : new FormEvidence(false,null);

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
        CaptureNativeRow(key,r.IsDBNull(1) ? null : r.GetString(1));
    }

    // Same native row decoder when a sibling read already owns these actual
    // key/NULL/JSON values. Do not equate its domain rule policy with Has().
    internal void CaptureNativeRow(string? key,string? json)
    {
        if(string.IsNullOrEmpty(key))return;
        _formEvidence[key]=_rules.ContainsKey(key) ? null : new FormEvidence(true,json);
        var set = new HashSet<string>(StringComparer.Ordinal);
        var roundRows=ParseRoundRows(json,set);
        // Duplicate rows for a form do not prove a rule, even when the last
        // row has valid JSON. Preserve Has()'s historical behaviour.
        _roundRows[key]=_rules.ContainsKey(key) ? roundRows with { Rule=RoundRowsRule.Malformed } : roundRows;
        _rules[key] = set;
    }

    internal RoundRowsDecision RowRounding(string form) => string.IsNullOrEmpty(form) ? default : _roundRows.GetValueOrDefault(form);
    internal bool? ExplicitRoundRows(string form) => RowRounding(form).Explicit;

    internal static RoundRowsDecision ParseRoundRows(string? rulesJson,HashSet<string>? enabled=null)
    {
        if (string.IsNullOrEmpty(rulesJson)) return default;
        try
        {
            using var doc=JsonDocument.Parse(rulesJson);
            if (doc.RootElement.ValueKind!=JsonValueKind.Object) return new(RoundRowsRule.Malformed,false);
            var rule=RoundRowsRule.Absent;
            bool effective=false;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind==JsonValueKind.True) enabled?.Add(p.Name);
                if (!p.NameEquals("round_rows")) continue;
                if (p.Value.ValueKind==JsonValueKind.True) effective=true;
                rule=rule!=RoundRowsRule.Absent ? RoundRowsRule.Malformed : p.Value.ValueKind switch
                {
                    JsonValueKind.False => RoundRowsRule.Disabled,
                    JsonValueKind.True => RoundRowsRule.Enabled,
                    _ => RoundRowsRule.Malformed
                };
            }
            return new(rule,effective);
        }
        catch (JsonException) { return new(RoundRowsRule.Malformed,false); }
    }

    /// <summary>Включено ли правило у формы документа («vat_top», «round_rows», «num_manual»…).</summary>
    public bool Has(string form, string rule) =>
        rule=="round_rows" ? RowRounding(form).Effective :
        form.Length > 0 && _rules.TryGetValue(form, out var set) && set.Contains(rule);

    internal bool HasOnly(string form, string rule) =>
        _rules.TryGetValue(form, out var set) && set.Count == 1 && set.Contains(rule);
}
