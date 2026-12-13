using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One read of each changed plain position; shared formula value across selected numeric originals.</summary>
internal static class SqlPositionFeedProjection
{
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

    internal sealed record Result(IReadOnlyList<SqlNoteWriteBaseline> Notes, IReadOnlyList<SqlPurchasePriceOriginal> Numbers);
    internal static Result Read(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<(long Id, SqlPositionFeedFields Fields)> targets, CancellationToken token = default)
    {
        var notes = new List<SqlNoteWriteBaseline>();
        var numbers = new List<SqlPurchasePriceOriginal>();
        long bytes = 0;
        _ = SqlPlainPositionRead.ReadProjection(conn, tx,
            targets.Select(t => (contractId, t.Id, t.Fields)).ToArray(), Project, token);
        return new(notes.AsReadOnly(), numbers.AsReadOnly());

        bool Project(SqlDataReader reader, long contract, long position)
        {
            var fields = (SqlPositionFeedFields)reader.GetInt32(16);
            Budget(reader, 6);
            Budget(reader, 15);
            var identity = new SqlNoteWriteBaseline(reader, contract, position);
            if ((fields & SqlPositionFeedFields.Note) != 0) notes.Add(identity);
            if ((fields & SqlPositionFeedFields.Numeric) == 0) return true;
            // Do not keep a potentially large note in the numeric command/history.
            identity = identity.WithConfirmedValue(SqlWriteValue.From(null));
            var map = SqlWriteValue.From(reader.IsDBNull(15) ? null : reader.GetString(15));
            foreach (var (group, field, ordinal) in NumericFields)
                if ((fields & group) != 0)
                    numbers.Add(new(identity, SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal)),
                        SqlPositionNumericPolicy.HasFormula(field) ? map : SqlWriteValue.From(null), field));
            return true;
        }

        void Budget(SqlDataReader reader, int ordinal)
        {
            var length = reader.IsDBNull(ordinal) ? 0 : reader.GetChars(ordinal, 0, null, 0, 0);
            if (length > SqlWriteBinaryCodec.MaxTextLength ||
                length * 2 > SqlWriteBinaryCodec.MaxPayloadBytes - bytes)
                throw new SqlWriteDependencyException("Position projection text budget exceeded.");
            bytes += length * 2;
        }
    }
}
