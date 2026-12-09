using System.Globalization;
using System.IO;
using ClosedXML.Excel;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>
/// The owner's original blank form supplies geometry and styles. Monetary
/// formulas remain those of KsExcelForms; inserting the header updates their
/// cross-sheet references through ClosedXML. Contains no customer defaults.
/// </summary>
public static class KsStandardFormLayout
{
    public static void ApplyExisting(XLWorkbook book) => Apply(book,
        book.Worksheets.Where(w => w.Name.StartsWith("кс-2", StringComparison.OrdinalIgnoreCase))
            .Select(w => w.Name).ToArray(),
        book.Worksheets.Single(w => w.Name.StartsWith("кс-3", StringComparison.OrdinalIgnoreCase)).Name);

    internal static void Apply(XLWorkbook book, IEnumerable<string> actNames, string summaryName,
        SqlServerKsPrintData.Package? package = null)
    {
        using var stream = typeof(KsStandardFormLayout).Assembly.GetManifestResourceStream(
            "GmcSmeta.App.Templates.ks_standard_template.xlsx")
            ?? throw new InvalidDataException("Не найден исходный бланк КС.");
        using var template = new XLWorkbook(stream);
        var names = actNames.ToArray();
        for (var index = 0; index < names.Length; index++)
        {
            var act = package?.Report.Acts[index];
            Act(book.Worksheet(names[index]), template.Worksheet(1),
                package is not null && act is not null
                    ? KsLegalRequisites.ForActSupplements(package, act) : null);
        }
        Summary(book.Worksheet(summaryName), template.Worksheet(2), package?.Report.Deductions);
    }

    private static Dictionary<string, XLCellValue> Capture(IXLWorksheet ws, params string[] addresses) =>
        addresses.ToDictionary(a => a, a => ws.Cell(a).Value);

    private static void Copy(IXLWorksheet source, string range, IXLWorksheet target, string address)
    {
        var destination = target.Cell(address);
        var original = source.Range(range);
        target.Range(destination.Address.RowNumber, destination.Address.ColumnNumber,
            destination.Address.RowNumber + original.RowCount() - 1,
            destination.Address.ColumnNumber + original.ColumnCount() - 1).Unmerge();
        original.CopyTo(destination);
        for (var i = 0; i < original.RowCount(); i++)
            target.Row(destination.Address.RowNumber + i).Height =
                source.Row(original.RangeAddress.FirstAddress.RowNumber + i).Height;
    }

    private static void Columns(IXLWorksheet source, IXLWorksheet target, int count)
    {
        for (var i = 1; i <= count; i++) target.Column(i).Width = source.Column(i).Width;
        target.ShowGridLines = false;
    }

    private static void DateParts(IXLWorksheet ws, XLCellValue value, string day, string month, string year)
    {
        foreach (var address in new[] { day, month, year }) ws.Cell(address).Clear(XLClearOptions.Contents);
        if (value.IsBlank || string.IsNullOrWhiteSpace(value.ToString())) return;
        if (!DateTime.TryParseExact(value.ToString(), new[] { "dd.MM.yyyy", "yyyy-MM-dd" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) &&
            !DateTime.TryParse(value.ToString(), CultureInfo.GetCultureInfo("ru-RU"), DateTimeStyles.None, out date))
        {
            ws.Cell(day).Value = value; // Preserve an existing free-text date verbatim.
            return;
        }
        ws.Cell(day).Value = date.Day;
        ws.Cell(month).Value = date.Month;
        ws.Cell(year).Value = date.Year;
        ws.Cell(day).Style.NumberFormat.Format = "00";
        ws.Cell(month).Style.NumberFormat.Format = "00";
        ws.Cell(year).Style.NumberFormat.Format = "0";
    }

    private static void Print(IXLWorksheet ws, IXLWorksheet source, int end, int columns)
    {
        ws.PageSetup.PrintAreas.Clear();
        ws.PageSetup.PrintAreas.Add(1, 1, end, columns);
        // PageSetup writes the OOXML built-in _xlnm.Print_Area. Adding its
        // localized Excel name as a custom name causes a name-conflict dialog.
        ws.PageSetup.PageOrientation = source.PageSetup.PageOrientation;
        ws.PageSetup.PaperSize = XLPaperSize.A4Paper;
        // One page across, unlimited pages down. The legacy KS2 stores both
        // scale=81 and fitToPage; ClosedXML imports its Scale as zero. Feeding
        // that zero to AdjustTo would leave the amount column on another page.
        ws.PageSetup.FitToPages(1, 0);
        var margins = source.PageSetup.Margins;
        ws.PageSetup.Margins.Left = margins.Left;
        ws.PageSetup.Margins.Right = margins.Right;
        ws.PageSetup.Margins.Top = margins.Top;
        ws.PageSetup.Margins.Bottom = margins.Bottom;
        ws.PageSetup.Margins.Header = margins.Header;
        ws.PageSetup.Margins.Footer = margins.Footer;
    }

    private static void Clear(IXLWorksheet ws, int from, int to, int columns)
    {
        var range = ws.Range(from, 1, to, columns);
        range.Unmerge();
        range.Clear();
    }

    private static void Act(IXLWorksheet ws, IXLWorksheet source,
        IReadOnlyList<KsLegalRequisites.Supplement>? supplements)
    {
        var header = Capture(ws, "A6", "A7", "A8", "F11", "F12", "A15",
            "E17", "F17", "G17", "H17");
        if (supplements is null)
        {
            var match = System.Text.RegularExpressions.Regex.Match(header["A15"].ToString(),
                @"^Дополнительное соглашение: №(?<number>\S+) от (?<date>\d{2}\.\d{2}\.\d{4})$");
            if (match.Success) supplements = new[]
                { new KsLegalRequisites.Supplement(match.Groups["number"].Value, match.Groups["date"].Value) };
        }
        var signatures = ws.Column(2).CellsUsed().Where(c => c.GetString().EndsWith(':'))
            .Where(c => c.Address.RowNumber > 23)
            .Select(c => (Caption: c.GetString(), Text: ws.Cell(c.Address.RowNumber + 1, 2).Value)).ToArray();
        var signStart = ws.Column(2).CellsUsed().First(c => c.GetString() == "Сдал:").Address.RowNumber;
        var end = ws.LastRowUsed()!.RowNumber();
        ws.Row(24).InsertRowsAbove(8);
        end += 8;
        signStart += 8;
        Columns(source, ws, 8);
        Copy(source, "A1:H31", ws, "A1");
        ws.Cell("F23").Value = "Дата составления";
        ws.Cell("G5").Value = "0322005";
        foreach (var a in new[] { "A6", "A7", "A8", "F11" }) ws.Cell(a).Value = header[a];
        DateParts(ws, header["F12"], "F12", "G12", "H12");
        ws.Range("C13:H20").Clear(XLClearOptions.Contents);
        var usedSupplementRows = 0;
        if (supplements is not null)
        {
            // Up to four DS fit the original form. Longer lists are kept in
            // one wrapped field rather than lost or allowed to overlap dates.
            usedSupplementRows = Math.Min(4, supplements.Count) * 2;
            for (var i = 0; i < Math.Min(4, supplements.Count); i++)
            {
                var row = 13 + i * 2;
                ws.Cell(row, 3).Value = "Дополнительное соглашение";
                ws.Cell(row, 5).Value = "номер";
                ws.Cell(row, 6).Value = supplements[i].Number;
                ws.Cell(row + 1, 5).Value = "дата";
                DateParts(ws, supplements[i].Date, "F" + (row + 1), "G" + (row + 1), "H" + (row + 1));
            }
            if (supplements.Count > 4 || supplements.Any(s => s.FreeText is not null))
            {
                ws.Range("C13:H20").Clear(XLClearOptions.Contents);
                ws.Range("C13:H20").Unmerge();
                ws.Range("C13:H14").Merge().Value = string.Join("\n", supplements.Select(s => s.Label));
                ws.Cell("C13").Style.Alignment.WrapText = true;
                ws.Row(13).Height = Math.Max(ws.Row(13).Height, supplements.Count * 18);
                usedSupplementRows = 2;
            }
        }
        else if (!string.IsNullOrWhiteSpace(header["A15"].ToString()))
        {
            ws.Range("C13:H20").Unmerge();
            ws.Range("C13:H14").Merge().Value = header["A15"];
            ws.Cell("C13").Style.Alignment.WrapText = true;
            ws.Row(13).Height = Math.Max(ws.Row(13).Height, 30);
            usedSupplementRows = 2;
        }
        // Keep formula addresses, repeat-header rows and KS3 references stable.
        // Hidden template rows consume no space in Excel or its printed output.
        for (var row = 13; row <= 20; row++)
        {
            if (row < 13 + usedSupplementRows) ws.Row(row).Unhide();
            else ws.Row(row).Hide();
        }
        // Supplements are already printed in the legal header (rows 13–20).
        // Keep the original blank line before the table, not a second source label.
        ws.Cell("A28").Clear(XLClearOptions.Contents);
        foreach (var (before, after) in new[] { ("E17", "E25"), ("F17", "F25"), ("G17", "G25"), ("H17", "H25") })
            ws.Cell(after).Value = header[before];
        ws.Range("F25:H25").Style.NumberFormat.Format = "dd.mm.yyyy";
        var body = ws.Range(32, 1, signStart - 3, 8);
        body.Style.Font.FontName = "Times New Roman";
        body.Style.Font.FontSize = 10;
        body.Style.Fill.BackgroundColor = XLColor.NoColor;
        for (var row = 32; row < signStart - 2; row++)
        {
            if (ws.Row(row).Height <= 24) ws.Row(row).Height = 18.75;
            // Center serial numbers including sections/SMR/transport.
            if (ws.Cell(row, 1).DataType == XLDataType.Number)
                CenterBodyCell(ws.Cell(row, 1));
            // Only detail rows have a numeric quantity in F. Do not touch
            // merged subtotal labels, prices, amounts or signature cells.
            var quantity = ws.Cell(row, 6);
            if (quantity.DataType != XLDataType.Number) continue;
            var description = ws.Cell(row, 3).GetString();
            if (description.Length > 60 || description.Contains('\n'))
                ws.Row(row).ClearHeight(); // Let Excel fit the wrapped name at the final column width.
            foreach (var column in new[] { 2, 5, 6 })
                CenterBodyCell(ws.Cell(row, column));
            // ApplyExisting also accepts workbooks from the previous exporter.
            // Replace the legacy format without changing the existing value.
            if (quantity.Style.NumberFormat.Format == "#,##0.###")
                quantity.Style.NumberFormat.Format =
                    KsExcelForms.QuantityNumberFormat((decimal)quantity.GetDouble());
        }
        Clear(ws, signStart - 2, end + 3, 8);
        var sign = signStart;
        foreach (var entry in signatures.OrderBy(s => s.Caption == "Принял:" ? 0 : s.Caption == "Сдал:" ? 2 : 1))
        {
            WriteSignature(ws, sign, 1, 8, entry.Caption, entry.Text.ToString());
            sign += 3;
        }
        Print(ws, source, sign, 8);
        // Keep the original table heading on the first printed page only.
    }

    private static void WriteSignature(IXLWorksheet ws, int row, int firstColumn, int lastColumn,
        string caption, string text)
    {
        // Use one physical signing line per party; discard template borders,
        // underlined font and any duplicate placeholder runs from old exports.
        var range = ws.Range(row, firstColumn, row, lastColumn);
        range.Unmerge();
        range.Clear();
        range.Merge();
        var seen = false;
        text = System.Text.RegularExpressions.Regex.Replace(text, @"_{2,}", _ =>
        {
            if (seen) return "";
            seen = true;
            return "____________";
        });
        text = System.Text.RegularExpressions.Regex.Replace(text.Trim(), @"\s+", " ");
        if (!seen) text = (text + " ____________").Trim();
        var label = caption == "Принял:" ? "Заказчик" :
            caption == "Сдал:" ? "Подрядчик" : caption.TrimEnd(':');
        var cell = range.FirstCell();
        cell.Value = label + " - " + text;
        range.Style.Font.FontName = "Times New Roman";
        range.Style.Font.FontSize = 10;
        range.Style.Font.Bold = true;
        range.Style.Font.Underline = XLFontUnderlineValues.None;
        range.Style.Border.OutsideBorder = XLBorderStyleValues.None;
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Alignment.WrapText = true;
        ws.Row(row).Height = 32;
    }

    private static void CenterBodyCell(IXLCell cell)
    {
        cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
    }

    private static void Summary(IXLWorksheet ws, IXLWorksheet source, GmcSmeta.Core.Domain.Ks3Deductions? deductions)
    {
        var header = Capture(ws, "A7", "A8", "A9", "G12", "G13", "A15",
            "C18", "D18", "F18", "G18", "B25", "B26");
        var signatures = ws.Column(2).CellsUsed().Where(c => c.Address.RowNumber > 29 &&
                c.GetString().EndsWith(':'))
            .Select(c => (Caption: c.GetString(), Text: ws.Cell(c.Address.RowNumber + 1, 2).Value)).ToArray();
        var end = ws.LastRowUsed()!.RowNumber();
        Columns(source, ws, 9);
        Copy(source, "A1:I24", ws, "A1");
        // The sanitized template is missing the first half of this static caption.
        ws.Cell("D16").Value = "Дата";
        ws.Cell("D17").Value = "составления";
        ws.Cell("G5").Value = "0322001";
        foreach (var a in new[] { "A7", "A8", "A9", "G12", "C18", "D18", "F18", "G18" })
            ws.Cell(a).Value = header[a];
        DateParts(ws, header["G13"], "G13", "H13", "I13");
        ws.Range("D18").Style.NumberFormat.Format = "dd.mm.yyyy";
        ws.Range("F18:I18").Style.NumberFormat.Format = "dd.mm.yyyy";
        if (!string.IsNullOrWhiteSpace(header["A15"].ToString()))
        {
            ws.Range("A15:I15").Unmerge().Merge().Value = header["A15"];
            ws.Cell("A15").Style.Alignment.WrapText = true;
            ws.Row(15).Height = 26;
            ws.Row(15).Unhide();
        }
        else
        {
            ws.Range("A15:I15").Clear(XLClearOptions.Contents);
            ws.Row(15).Hide();
        }
        // Keep raw output cells and financial formula addresses, including G29.
        // Only the template styles/merges are copied over the financial values.
        foreach (var (from, to) in new[] { (25, 25), (26, 26), (28, 27), (29, 28), (30, 29) })
        {
            var values = Enumerable.Range(1, 9).Select(i => ws.Cell(to, i).Value).ToArray();
            var formulas = Enumerable.Range(1, 9).Select(i => ws.Cell(to, i).FormulaA1).ToArray();
            Copy(source, "A" + from + ":I" + from, ws, "A" + to);
            ws.Range(to, 1, to, 9).Clear(XLClearOptions.Contents);
            for (var i = 0; i < 9; i++)
                if (formulas[i].Length != 0) ws.Cell(to, i + 1).FormulaA1 = formulas[i];
                else ws.Cell(to, i + 1).Value = values[i];
        }
        foreach (var row in new[] { 25, 26 })
        {
            ws.Cell(row, 2).Value = header["B" + row];
            ws.Range(row, 4, row, 9).Style.NumberFormat.Format = "#,##0.00";
        }
        foreach (var (row, label) in new[] { (27, "Итого"), (28, "Сумма НДС"), (29, "Всего с учетом НДС") })
        {
            ws.Cell(row, 1).Value = label;
            ws.Cell(row, 7).Style.NumberFormat.Format = "#,##0.00";
        }
        Clear(ws, 30, Math.Max(42, end), 9);
        var sign = 31 + (deductions is { IsEmpty: false }
            ? KsCustomerForms.WriteDeductionsRows(ws, 29, deductions) : 0);
        foreach (var entry in signatures)
        {
            WriteSignature(ws, sign, 2, 9, entry.Caption, entry.Text.ToString());
            sign += 3;
        }
        Print(ws, source, sign - 1, 9);
        ws.PageSetup.PageOrientation = XLPageOrientation.Portrait;
        ws.PageSetup.FitToPages(1, 1);
    }
}
