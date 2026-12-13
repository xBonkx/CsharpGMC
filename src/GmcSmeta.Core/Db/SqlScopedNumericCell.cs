using System.Globalization;
using System.Text.Json;

namespace GmcSmeta.Core.Db;

/// <summary>One displayed logical numeric cell. Retains only its own scalar
/// and formula token, never the physical JSON map or unrelated keys.</summary>
public sealed class SqlScopedNumericCell
{
    internal SqlNoteWriteBaseline Identity { get; }
    public long PositionId => Identity.PositionId;
    public long ContractId => Identity.ContractId;
    public SqlPositionNumericField Field { get; }
    public SqlWriteValue Value { get; }
    public SqlWriteValue FormulaEvidence { get; }
    public string InputText => DisplayEvidence(Value, FormulaEvidence);

    internal SqlScopedNumericCell(SqlNoteWriteBaseline identity, SqlPositionNumericField field,
        SqlWriteValue value, SqlWriteValue formula)
    {
        Identity = identity.WithConfirmedValue(SqlWriteValue.From(null));
        Field = field;
        Value = value;
        FormulaEvidence = formula;
    }

    internal static SqlScopedNumericCell From(SqlPurchasePriceOriginal original) =>
        new(original.Identity, original.Field, original.Price, original.FormulaEvidence);

    internal static string DisplayEvidence(SqlWriteValue value, SqlWriteValue? formula)
    {
        if (formula?.Value is string token && JsonSerializer.Deserialize<string>(token) is { } text)
            return text;
        return value.Value is double number ? number.ToString("R", CultureInfo.InvariantCulture) : "";
    }
}
