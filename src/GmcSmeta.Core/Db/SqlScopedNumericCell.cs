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
        if (identity.EstimateScalarOnly ||
            identity.ParentId is not null && !identity.ComponentNumeric ||
            identity.ComponentNumeric && field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.ManualArea))
            throw new ArgumentException("A restricted text original cannot authorize a numeric cell.");
        Identity = identity.WithConfirmedValue(SqlWriteValue.From(null));
        Field = field;
        Value = value;
        FormulaEvidence = formula;
    }

    internal static SqlScopedNumericCell From(SqlPurchasePriceOriginal original) =>
        new(original.Identity, original.Field, original.Price, original.FormulaEvidence);

    // One parse per coherent row, even when all four formula fields are
    // visible. Do not retain the map or any unselected keys in the output.
    internal static SqlScopedNumericCell[] FromProjection(IReadOnlyList<SqlPurchasePriceOriginal> originals,
        CancellationToken token)
    {
        var cells = new List<SqlScopedNumericCell>(originals.Count);
        foreach (var row in originals.GroupBy(o => o.PositionId))
        {
            token.ThrowIfCancellationRequested();
            var fields = row.Where(o => SqlPositionNumericPolicy.HasFormula(o.Field)).ToArray();
            IReadOnlyDictionary<string, SqlWriteValue>? keys = null;
            if (fields.Length != 0)
            {
                var map = fields[0].Formulas;
                if (fields.Any(o => !ReferenceEquals(o.Formulas, map) && !o.Formulas.Equals(map)))
                    throw new InvalidDataException("Inconsistent formula evidence in coherent projection.");
                keys = SqlFormulaKeyEvidence.ReadSelected(map, fields.Select(o => SqlPositionNumericPolicy.Column(o.Field)));
            }
            foreach (var original in row)
                cells.Add(new(original.Identity, original.Field, original.Price,
                    SqlPositionNumericPolicy.HasFormula(original.Field)
                        ? keys![SqlPositionNumericPolicy.Column(original.Field)] : SqlWriteValue.From(null)));
        }
        token.ThrowIfCancellationRequested();
        return cells.ToArray();
    }

    internal static string DisplayEvidence(SqlWriteValue value, SqlWriteValue? formula)
    {
        if (formula?.Value is string token && JsonSerializer.Deserialize<string>(token) is { } text)
            return text;
        return value.Value is double number ? number.ToString("R", CultureInfo.InvariantCulture) : "";
    }
}
