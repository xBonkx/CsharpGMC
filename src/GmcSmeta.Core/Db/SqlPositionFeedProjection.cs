using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One read of each changed plain position; shared formula value across selected numeric originals.</summary>
internal static class SqlPositionFeedProjection
{
    // Signed Summary may edit internal cost only. Ordinary unsigned Summary
    // also has quantity and sale originals, not estimate work_price or notes.
    internal const SqlPositionFeedFields SummaryPrivateCostFields =
        SqlPositionFeedFields.PurchasePrice | SqlPositionFeedFields.WorkCost;
    internal const SqlPositionFeedFields SummaryDraftFields = SummaryPrivateCostFields |
        SqlPositionFeedFields.Quantity | SqlPositionFeedFields.SalePrice | SqlPositionFeedFields.WorkSell;

    private static readonly (SqlPositionFeedFields Group, SqlPositionNumericField Field, int Ordinal)[] NumericFields =
    [
        (SqlPositionFeedFields.PurchasePrice, SqlPositionNumericField.PurchasePrice, 11),
        (SqlPositionFeedFields.Quantity, SqlPositionNumericField.Quantity, 12),
        (SqlPositionFeedFields.SalePrice, SqlPositionNumericField.SalePrice, 13),
        (SqlPositionFeedFields.WorkPrice, SqlPositionNumericField.WorkPrice, 14),
        (SqlPositionFeedFields.WorkCost, SqlPositionNumericField.WorkCost, 17),
        (SqlPositionFeedFields.WorkSell, SqlPositionNumericField.WorkSell, 18)
    ];

    internal static IReadOnlyList<SqlPositionFeedFields> FieldGroups { get; } =
        Array.AsReadOnly(new[] { SqlPositionFeedFields.Note }.Concat(NumericFields.Select(f => f.Group)).ToArray());

    internal static SqlPositionFeedFields GroupFor(string field) => field switch
    {
        "note" => SqlPositionFeedFields.Note,
        // An identity change invalidates every group/field projection for this row.
        "name" or "unit" => SqlPositionFeedFields.All,
        "purchase_price" or "formula_purchase_price" => SqlPositionFeedFields.PurchasePrice,
        "qty" or "formula_qty" => SqlPositionFeedFields.Quantity,
        "price" or "formula_price" => SqlPositionFeedFields.SalePrice,
        "work_price" or "formula_work_price" => SqlPositionFeedFields.WorkPrice,
        // A raw-map notification cannot prove which keys changed.
        "work_cost" => SqlPositionFeedFields.WorkCost,
        "work_sell" => SqlPositionFeedFields.WorkSell,
        "formulas" => SqlPositionFeedFields.FormulaNumeric,
        _ => 0
    };

    internal sealed record Result(IReadOnlyList<SqlNoteWriteBaseline> Notes, IReadOnlyList<SqlPurchasePriceOriginal> Numbers)
    {
        internal IReadOnlyList<SqlNoteWriteBaseline> AdditionalText { get; init; } = [];
    }
    internal static Result Read(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<(long Id, SqlPositionFeedFields Fields)> targets, CancellationToken token = default, SqlFeedProjectionBudget? budget = null,
        bool schema32Fixture = false, bool includeEstimateFields = false, bool includeCostNote = false,
        IReadOnlySet<long>? manualAreaIds = null, bool allowOwnedSummaryIneligible = false)
    {
        var notes = new List<SqlNoteWriteBaseline>();
        var numbers = new List<SqlPurchasePriceOriginal>();
        var additionalText = new List<SqlNoteWriteBaseline>();
        var textBudget = budget ?? new SqlFeedProjectionBudget();
        _ = SqlPlainPositionRead.ReadProjection(conn, tx,
            targets.Select(t => (contractId, t.Id, t.Fields)).ToArray(), Project, token,
            schema32Fixture, includeEstimateFields, includeCostNote, manualAreaIds, allowOwnedSummaryIneligible);
        return new(notes.AsReadOnly(), numbers.AsReadOnly()) { AdditionalText = additionalText.AsReadOnly() };

        bool Project(SqlDataReader reader, long contract, long position)
        {
            var mask = reader.GetInt32(16);
            var fields = (SqlPositionFeedFields)(mask & ~SqlPlainPositionRead.ManualAreaProjectionMask);
            textBudget.ChargeIdentity(reader);
            textBudget.Charge(reader, 6);
            textBudget.Charge(reader, 15);
            var identity = new SqlNoteWriteBaseline(reader, contract, position, schema32Fixture);
            if ((fields & SqlPositionFeedFields.Note) != 0) notes.Add(identity);
            if ((fields & SqlPositionFeedFields.Numeric) == 0 && !includeEstimateFields && !includeCostNote) return true;
            // Do not keep a potentially large note in the numeric command/history.
            identity = identity.WithConfirmedValue(SqlWriteValue.From(null));
            var map = SqlWriteValue.From(reader.IsDBNull(15) ? null : reader.GetString(15));
            foreach (var (group, field, ordinal) in NumericFields)
                if ((fields & group) != 0)
                    numbers.Add(new(identity, SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal)),
                        SqlPositionNumericPolicy.HasFormula(field) ? map : SqlWriteValue.From(null), field));
            if ((mask & SqlPlainPositionRead.ManualAreaProjectionMask) != 0 ||
                includeEstimateFields && SqlPurchasePriceOriginal.IsPlainManualArea(reader, 20, textBudget))
                numbers.Add(new(identity, SqlWriteValue.From(reader.IsDBNull(19) ? null : reader.GetDouble(19)),
                    SqlWriteValue.From(null), SqlPositionNumericField.ManualArea));
            if (includeEstimateFields)
            {
                additionalText.Add(identity.WithProjectedIdentityText("name"));
                additionalText.Add(identity.WithProjectedIdentityText("unit"));
                textBudget.Charge(reader, 21);
                additionalText.Add(identity.WithProjectedText(reader, "cost_color", 21));
                if (SqlPlainPositionRead.BasisAllowed(reader, 23, textBudget))
                {
                    textBudget.Charge(reader, 22);
                    additionalText.Add(identity.WithProjectedText(reader, "basis", 22));
                }
            }
            if (includeCostNote)
            {
                var ordinal = includeEstimateFields ? 24 : 19;
                textBudget.Charge(reader, ordinal);
                additionalText.Add(identity.WithProjectedText(reader, "cost_note", ordinal));
                if (!includeEstimateFields)
                {
                    textBudget.Charge(reader, ordinal + 1);
                    additionalText.Add(identity.WithProjectedText(reader, "cost_color", ordinal + 1));
                }
            }
            return true;
        }
    }
}
