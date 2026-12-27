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
    // Extra Summary group admission must not replace the current scalar/graph editor.
    internal bool GroupMaterialPriceOnly { get; init; }

    internal SqlScopedNumericCell(SqlNoteWriteBaseline identity, SqlPositionNumericField field,
        SqlWriteValue value, SqlWriteValue formula)
    {
        if (identity.EstimateScalarOnly || identity.NumericOwner is not null && field is not (SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell or
            SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice) ||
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

    // A formatted value can identify the visible representation, never the saved value.
    // The counterpart must still prove the same typed original, including formula and owner.
    internal string? ExactEditorLiteral(SqlScopedNumericCell? counterpart, string? shown, Func<decimal,string> display)
    {
        if (Field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) ||
            counterpart is null || counterpart.Field!=Field || !FormulaEvidence.Equals(counterpart.FormulaEvidence) ||
            !Value.Equals(counterpart.Value) || !SqlPlainPositionRead.SameIdentity(Identity,counterpart.Identity)) return null;
        return ExactLiteral(Value,FormulaEvidence,shown,display);
    }

    // The company editors already own the same native financial graph/identity
    // as КП, not a second numeric-writer admission. Compare the raw pair, map
    // and identity, never the projected decimal amount. No whole-graph scan.
    internal static string? ExactCompanyEditorLiteral(SqlFinancialGraphOriginal cost,SqlFinancialGraphOriginal parent,
        SqlEstimateIdentityOriginal identity,long position,long system,SqlPositionNumericField field,string? shown,Func<decimal,string> display)
    {
        var owner=parent.Identity;
        if(field is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.SalePrice) ||
            !parent.EstimateCells || cost.EstimateCells || !identity.EstimateCells || parent.SummaryLink is not null || cost.SummaryLink is not null ||
            cost.Identity!=owner || identity.Owner!=owner || cost.FixtureNonce!=parent.FixtureNonce || identity.Nonce!=parent.FixtureNonce ||
            !SqlFinancialGraphCommand.MaterialsPlanOwner(owner) || owner.Form is not ("" or "kp") ||
            cost.Graph.OwnerId!=owner.ContractId || parent.Graph.OwnerId!=owner.ContractId ||
            cost.IndependentCompanyQuantities?.Contains(position)!=true || parent.IndependentCompanyQuantities?.Contains(position)!=true ||
            !identity.Rows.TryGetValue(position,out var row) || identity.HasChildren(position) ||
            row is not { Parent:null, StageSource:null, Outside:false } || row.System!=system ||
            !Both(new(SqlWriteEntity.System,system,"contract_id"),SqlWriteValue.From(owner.ContractId)) ||
            !Native("system_id",SqlWriteValue.From(system)) || !Native("parent_id",SqlWriteValue.From(null)) ||
            !Native("stage_src",SqlWriteValue.From(null)) || !Native("out_of_kp",SqlWriteValue.From(false)) ||
            !Native("name",row.Name) || !Native("unit",row.Unit) || !Native("qty",row.Quantity) || !Native("formulas",row.Formulas) ||
            !parent.Graph.Cells.TryGetValue(new(SqlWriteEntity.Position,position,"price"),out var sale) || !Native("price",sale)) return null;
        try
        {
            var formula=SqlFormulaKeyEvidence.Read(row.Formulas,SqlPositionNumericPolicy.Column(field));
            return ExactLiteral(field==SqlPositionNumericField.Quantity ? row.Quantity : sale,formula,shown,display);
        }
        catch(InvalidDataException) { return null; }

        bool Native(string column,SqlWriteValue value)=>Both(new(SqlWriteEntity.Position,position,column),value);
        bool Both(SqlWriteTarget target,SqlWriteValue value)=>
            parent.Graph.Cells.TryGetValue(target,out var prior) && prior.Equals(value) &&
            cost.Graph.Cells.TryGetValue(target,out var displayed) && displayed.Equals(value);
    }

    private static string? ExactLiteral(SqlWriteValue value,SqlWriteValue formula,string? shown,Func<decimal,string> display)
    {
        if(formula.Value is not null || value.Value is not double raw || !(raw>0 && raw<=(double)NumberText.MaxNumber) ||
            shown is null || display(Money.FromDouble(raw))!=shown) return null;
        var literal=DisplayEvidence(value,formula);
        return NumberText.Parse(literal) is not null && !NumberText.SamePlainLiteral(literal,shown) ? literal : null;
    }

    internal static string DisplayEvidence(SqlWriteValue value, SqlWriteValue? formula)
    {
        if (formula?.Value is string token && JsonSerializer.Deserialize<string>(token) is { } text)
            return text;
        return value.Value is double number ? number.ToString("R", CultureInfo.InvariantCulture) : "";
    }
}
