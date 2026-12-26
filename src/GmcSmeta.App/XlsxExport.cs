using System.IO;
using System.Windows;
using ClosedXML.Excel;
using GmcSmeta.Core;

namespace GmcSmeta.App;

/// <summary>
/// Общий xlsx-экспорт (этап 9): диалог сохранения, книга с одним листом,
/// после сохранения файл открывается. Все выгрузки окна идут через него.
/// </summary>
public static class XlsxExport
{
    /// <summary>Existing one-sheet export (unchanged API).</summary>
    public static bool Save(Window? owner, string suggestedName, Action<IXLWorksheet> fill) =>
        SaveWorkbook(owner, suggestedName,
            workbook => fill(workbook.Worksheets.Add("Лист1")));

    /// <summary>
    /// Save a complete multi-sheet workbook for a KS-2 + KS-3 package.
    /// One file with individual acts and a combined KS-3 sheet.
    /// </summary>
    public static bool SaveWorkbook(Window? owner, string suggestedName,
        Action<XLWorkbook> fill, bool autoFit = true) =>
        SaveCore(owner, suggestedName, () => CreateFilledWorkbook(fill), autoFit, "В книге не создан ни один лист.");

    /// <summary>Save a preformatted workbook, including embedded customer XLSX templates.</summary>
    public static bool SaveCreatedWorkbook(Window? owner, string suggestedName,
        Func<XLWorkbook> create) =>
        SaveCore(owner, suggestedName, create, autoFit: false, "В книге нет листов.");

    private static XLWorkbook CreateFilledWorkbook(Action<XLWorkbook> fill)
    {
        var workbook = new XLWorkbook();
        try
        {
            fill(workbook);
            return workbook;
        }
        catch
        {
            workbook.Dispose();
            throw;
        }
    }

    private static bool SaveCore(Window? owner, string suggestedName, Func<XLWorkbook> create,
        bool autoFit, string emptyMessage)
    {
        var destination = ContractDocumentSave.Destination(owner, "Сохранить в Excel",
            "Excel (*.xlsx)|*.xlsx", ".xlsx", SanitizeFileName(suggestedName));
        if (destination is null) return false;
        try
        {
            PublishWorkbook(destination, create, autoFit, emptyMessage);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "Экспорт", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(destination)
            { UseShellExecute = true });
        }
        catch
        {
            // The saved workbook is valid even if no Excel viewer is installed.
        }
        return true;
    }

    private static void PublishWorkbook(string destination, Func<XLWorkbook> create, bool autoFit, string emptyMessage)
    {
        // Publish only to the exact approved XLSX path, before creating a
        // workbook or a staged sibling. Do not repair a different extension.
        if (!string.Equals(Path.GetExtension(destination), ".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Выберите имя файла с расширением .xlsx. Книга не сохранена.");
        using var workbook = create();
        if (workbook.Worksheets.Count == 0)
            throw new InvalidOperationException(emptyMessage);
        if (autoFit)
            foreach (var sheet in workbook.Worksheets)
                sheet.Columns().AdjustToContents(
                    1, Math.Min(sheet.LastRowUsed()?.RowNumber() ?? 1, 200));
        ExportFilePublication.Write(destination, stream => workbook.SaveAs(stream));
    }

    internal static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, ' ');
        while (name.Contains("  ")) name = name.Replace("  ", " ");
        return name.Trim();
    }

    /// <summary>Заголовок таблицы: жирный, серый фон, перенос.</summary>
    public static void Header(IXLWorksheet sheet, int row, IEnumerable<string> cells)
    {
        var i = 1;
        foreach (var text in cells)
        {
            var cell = sheet.Cell(row, i);
            cell.Value = text;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E2E8F0");
            cell.Style.Alignment.WrapText = true;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            i++;
        }
    }
}
