using System.Data;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public enum SqlProcurementField { FactCost, Note, OrderRef, InvoiceRef, DueDate }

/// <summary>Existing-row procurement editing rules. Supplier, source/stage
/// commands, creation, deletion and movements are separate domain operations.</summary>
internal static class SqlProcurementFieldPolicy
{
    internal static string Column(SqlProcurementField field) => field switch
    {
        SqlProcurementField.FactCost => "cost_price",
        SqlProcurementField.Note => "note",
        SqlProcurementField.OrderRef => "order_ref",
        SqlProcurementField.InvoiceRef => "invoice_ref",
        SqlProcurementField.DueDate => "due_date",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal static (SqlDbType Type, int Size, string SqlType) Storage(SqlProcurementField field) => field switch
    {
        SqlProcurementField.FactCost => (SqlDbType.Float, 0, "float"),
        SqlProcurementField.Note => (SqlDbType.NVarChar, -1, "nvarchar(max)"),
        SqlProcurementField.OrderRef or SqlProcurementField.InvoiceRef => (SqlDbType.NVarChar, 128, "nvarchar(128)"),
        SqlProcurementField.DueDate => (SqlDbType.Date, 0, "date"),
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal static bool HasStage(SqlProcurementField field) => field == SqlProcurementField.OrderRef;
    internal static string Kind(SqlProcurementField field, bool history = false) =>
        "procurement_" + Column(field) + (history ? "_history" : "");

    internal static SqlWriteValue Prepare(SqlProcurementField field, string input, DateTime inputDay)
    {
        ArgumentNullException.ThrowIfNull(input);
        input = input.Trim();
        switch (field)
        {
            case SqlProcurementField.FactCost:
                if (input.Length == 0) return SqlWriteValue.From(null);
                if (!ProcurementDisplay.TryParseNumber(input, out var cost))
                    throw new ArgumentException("Недопустимая закупочная цена.", nameof(input));
                return SqlWriteValue.From((double)cost);
            case SqlProcurementField.DueDate:
                if (!ProcurementDisplay.TryParseDue(input, inputDay, out var due))
                    throw new ArgumentException("Некорректная дата поставки.", nameof(input));
                // SQL date has no CLR time zone or Kind. Freeze the day and
                // normalize it before fingerprinting or comparing actual OUTPUT.
                return SqlWriteValue.From(due is DateTime date ? DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified) : null);
            case SqlProcurementField.OrderRef:
            case SqlProcurementField.InvoiceRef:
                if (input.Length > 128) throw new ArgumentException("Номер не должен превышать 128 символов.", nameof(input));
                return SqlWriteValue.From(input);
            case SqlProcurementField.Note:
                if (input.Length > SqlWriteBinaryCodec.MaxTextLength)
                    throw new ArgumentException("Примечание превышает допустимый размер.", nameof(input));
                return SqlWriteValue.From(input);
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
    }

    internal static SqlWriteValue DesiredStage(SqlWriteValue before, SqlWriteValue order)
    {
        if (before.Value is not string stage || order.Value is not string input)
            throw new InvalidDataException("SQL-native order/stage values required.");
        return SqlWriteValue.From(SqlServerProcurement.InlineChange.StageForOrder(input, stage) ?? stage);
    }
}
