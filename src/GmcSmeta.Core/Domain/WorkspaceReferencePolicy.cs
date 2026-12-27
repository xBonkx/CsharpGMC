using System.Text.Json;
using System.Text.RegularExpressions;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Pure reference input and key preparation. Database uniqueness,
/// dependency protection and revision checks remain in the SQL writer.</summary>
public static class WorkspaceReferencePolicy
{
    private static readonly string[] RuleKeys =
        ["vat_top", "num_manual", "basis", "ks_dns", "ds_per_act", "round_rows"];

    public static string NormalizeRules(string? json)
    {
        Dictionary<string, bool> parsed;
        try { parsed = JsonSerializer.Deserialize<Dictionary<string, bool>>(json ?? "{}") ?? []; }
        catch (JsonException ex) { throw new ArgumentException("Неверный JSON правил тега.", ex); }
        if (parsed.Keys.Any(key => !RuleKeys.Contains(key, StringComparer.Ordinal)))
            throw new ArgumentException("Неизвестное правило тега.");
        return JsonSerializer.Serialize(RuleKeys.ToDictionary(x => x, x => parsed.GetValueOrDefault(x)));
    }

    public static string TagKey(string name)
    {
        var value = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), "[^a-zа-я0-9]+", "_").Trim('_');
        return value.Length == 0 ? "tag" : value[..Math.Min(24, value.Length)];
    }

    public static void ValidateCompany(SqlServerWorkspaceNavigation.CompanyEntry c)
    {
        if (string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 255)
            throw new ArgumentException("Название организации обязательно (до 255 символов).");
        if (c.InnKpp.Length > 255 || c.Phone.Length > 255 || c.Email.Length > 255 ||
            c.SignerName.Length > 128 || c.SignerPost.Length > 128)
            throw new ArgumentException("Слишком длинное поле реквизитов.");
        if (c.VatRate is < 0 or > 100)
            throw new ArgumentException("НДС должен быть в диапазоне от 0 до 100 %.");
        if (c.Logo is { Length: > 5_000_000 })
            throw new ArgumentException("Размер логотипа не должен превышать 5 МБ.");
    }

    public static bool HasValidTagText(string name, string note) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 120 && note.Length <= 16000;

    public static string PrepareTag(SqlServerWorkspaceNavigation.TagEntry tag)
    {
        if (!HasValidTagText(tag.Name, tag.Note))
            throw new ArgumentException("Название тега обязательно (до 120 символов); примечание — до 16000.");
        return NormalizeRules(tag.Rules);
    }

    public static string CollisionKey(string basis, int n)
    {
        var suffix = "_" + n;
        return basis[..Math.Min(basis.Length, 32 - suffix.Length)] + suffix;
    }
}
