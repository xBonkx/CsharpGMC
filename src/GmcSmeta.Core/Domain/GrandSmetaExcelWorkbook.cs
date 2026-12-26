using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ExcelDataReader;

namespace GmcSmeta.Core.Domain;

/// <summary>Shared, bounded cached-value transport. No formula evaluation or writable file handle.</summary>
internal static class GrandSmetaExcelWorkbook
{
    private const int MaxBytes = 16 * 1024 * 1024;
    internal const int MaxRows = 100_000;
    internal const int MaxSheets = 128;

    static GrandSmetaExcelWorkbook() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal static IExcelDataReader Open(string path, CancellationToken ct, out string sourceSha256)
    {
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (stream.Length is <= 0 or > MaxBytes)
                throw new InvalidDataException("Недопустимый размер файла КС.");
            ct.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".xls" or ".xlsx"))
                throw new NotSupportedException("Ожидается КС в формате XLS или XLSX.");
            // Hash the same bounded read-only handle used to decode the book, not a separately reopened pathname.
            sourceSha256 = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            ct.ThrowIfCancellationRequested();
            stream.Position = 0;
            return extension == ".xls" ? ExcelReaderFactory.CreateBinaryReader(stream)
                : ExcelReaderFactory.CreateOpenXmlReader(stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal static bool Visible(IExcelDataReader book) =>
        string.Equals(book.VisibleState, "visible", StringComparison.OrdinalIgnoreCase);

    internal static GrandSmetaExcelCell Cell(IExcelDataReader book, int i)
    {
        if (i >= book.FieldCount) return new("", null);
        var value = book.GetValue(i);
        var raw = value switch
        {
            null => book.GetCellError(i) is null ? "" : "#ERROR!",
            double n => n.ToString("R", CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
        };
        return new(raw, value);
    }
}

internal readonly record struct GrandSmetaExcelCell(string Raw, object? Value)
{
    internal bool IsForm(string code) =>
        Raw.Trim() == code || Value is double d && int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && d == n;
}
