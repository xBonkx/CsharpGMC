using System.Data;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

public enum SqlProcurementField { FactCost, Note, OrderRef, InvoiceRef, DueDate, Stage, Supplier, Replacement, Responsible, DirectToSite, PaidDate }

/// <summary>Existing-row procurement editing rules, including exact supplier and stage/source transitions.
/// Creation, deletion, directory changes and movements remain separate domain operations.</summary>
internal static class SqlProcurementFieldPolicy
{
    internal static bool IsScreenDetail(SqlProcurementField field) =>
        field is SqlProcurementField.Replacement or SqlProcurementField.Responsible or SqlProcurementField.DirectToSite or SqlProcurementField.PaidDate;

    internal static string Column(SqlProcurementField field) => field switch
    {
        SqlProcurementField.FactCost => "cost_price",
        SqlProcurementField.Note => "note",
        SqlProcurementField.OrderRef => "order_ref",
        SqlProcurementField.InvoiceRef => "invoice_ref",
        SqlProcurementField.DueDate => "due_date",
        SqlProcurementField.PaidDate => "paid_date",
        SqlProcurementField.Stage => "stage",
        SqlProcurementField.Supplier => "supplier_id",
        SqlProcurementField.Replacement => "replacement",
        SqlProcurementField.Responsible => "responsible",
        SqlProcurementField.DirectToSite => "direct_to_site",
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal static (SqlDbType Type, int Size, string SqlType) Storage(SqlProcurementField field) => field switch
    {
        SqlProcurementField.FactCost => (SqlDbType.Float, 0, "float"),
        SqlProcurementField.Note or SqlProcurementField.Replacement => (SqlDbType.NVarChar, -1, "nvarchar(max)"),
        SqlProcurementField.Responsible => (SqlDbType.NVarChar, 128, "nvarchar(128)"),
        SqlProcurementField.DirectToSite => (SqlDbType.Bit, 0, "bit"),
        SqlProcurementField.OrderRef or SqlProcurementField.InvoiceRef => (SqlDbType.NVarChar, 128, "nvarchar(128)"),
        SqlProcurementField.DueDate or SqlProcurementField.PaidDate => (SqlDbType.Date, 0, "date"),
        SqlProcurementField.Stage => (SqlDbType.NVarChar, 16, "nvarchar(16)"),
        SqlProcurementField.Supplier => (SqlDbType.BigInt, 0, "bigint"),
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal static string? CompanionColumn(SqlProcurementField field) => field switch
    {
        SqlProcurementField.OrderRef => "stage",
        SqlProcurementField.Stage or SqlProcurementField.Supplier => "source",
        _ => null
    };
    internal static bool HasCompanion(SqlProcurementField field) => CompanionColumn(field) is not null;
    // Canonical intent sorts by column name: source precedes stage and supplier_id.
    internal static bool CompanionFirst(SqlProcurementField field) => field is SqlProcurementField.Stage or SqlProcurementField.Supplier;
    internal static int CompanionSize(SqlProcurementField field) => field == SqlProcurementField.OrderRef ? 16 : 8;

    internal static SqlWriteValue DesiredCompanion(SqlProcurementField field, SqlWriteValue before,
        SqlWriteValue desired, string? supplierName = null)
    {
        if (field == SqlProcurementField.OrderRef) return DesiredStage(before, desired);
        if (before.Value is not string source) throw new InvalidDataException("SQL-native procurement source required.");
        return field switch
        {
            SqlProcurementField.Stage => SqlWriteValue.From(desired.Value is "shop_queued" or "shop_work" ? "shop" : source),
            SqlProcurementField.Supplier => SqlWriteValue.From(desired.Value is null ? source :
                (supplierName ?? throw new ArgumentNullException(nameof(supplierName))).Trim()
                    .StartsWith("цех", StringComparison.OrdinalIgnoreCase) ? "shop" : "buy"),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
    }
    internal static string Kind(SqlProcurementField field, bool history = false) =>
        "procurement_" + Column(field) + (history ? "_history" : "");

    // The editor may normalize line endings, and Prepare trims user input.
    // Neither normalization authorizes writing a field the user did not edit.
    internal static bool HasChangedScreenInput(SqlProcurementField field, SqlWriteValue original,
        string publishedInput, string input, DateTime inputDay) =>
        !string.Equals(publishedInput, input, StringComparison.Ordinal) &&
        !original.Equals(Prepare(field, input, inputDay));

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
            case SqlProcurementField.PaidDate:
                if (!ProcurementDisplay.TryParseDue(input, inputDay, out var due))
                    throw new ArgumentException("Некорректная дата поставки.", nameof(input));
                // SQL date has no CLR time zone or Kind. Freeze the day and
                // normalize it before fingerprinting or comparing actual OUTPUT.
                return SqlWriteValue.From(due is DateTime date ? DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified) : null);
            case SqlProcurementField.OrderRef:
            case SqlProcurementField.InvoiceRef:
                if (input.Length > 128) throw new ArgumentException("Номер не должен превышать 128 символов.", nameof(input));
                return SqlWriteValue.From(input);
            case SqlProcurementField.Stage:
                if (input == "none") input = "";
                if (input is not ("" or "plan" or "ordered" or "shop_queued" or "shop_work" or "invoice" or "paid" or "fact" or "skip"))
                    throw new ArgumentException("Неизвестный этап закупки.", nameof(input));
                return SqlWriteValue.From(input);
            case SqlProcurementField.Supplier:
                throw new ArgumentException("Select an exact existing supplier identity, not free text.", nameof(field));
            case SqlProcurementField.DirectToSite:
                return input switch
                {
                    "0" => SqlWriteValue.From(false),
                    "1" => SqlWriteValue.From(true),
                    _ => throw new ArgumentException("Точное значение признака поставки требуется.", nameof(input))
                };
            case SqlProcurementField.Responsible:
                if (input.Length > 128) throw new ArgumentException("Ответственный: не более 128 символов.", nameof(input));
                return SqlWriteValue.From(input);
            case SqlProcurementField.Note:
            case SqlProcurementField.Replacement:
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
