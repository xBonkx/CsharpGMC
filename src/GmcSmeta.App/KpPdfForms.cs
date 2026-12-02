using System.Globalization;
using System.IO;
using GmcSmeta.Core.Domain;
using GmcSmeta.Core.Db;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace GmcSmeta.App;

/// <summary>
/// Multi-page КП PDF using the supplied Excel КП blank as the visual reference.
/// Data, totals and legal requisites remain sourced from the same SQL snapshot as XLSX.
/// </summary>
public static class KpPdfForms
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    // The regular six-column form follows БЛАНК КП.xlsx: Times New Roman,
    // 12 pt table text, white header, black grid and the Excel column proportions.
    private static readonly XFont Normal = new("Times New Roman", 12, XFontStyleEx.Regular);
    private static readonly XFont Bold = new("Times New Roman", 12, XFontStyleEx.Bold);
    private static readonly XFont Italic = new("Times New Roman", 12, XFontStyleEx.Italic);
    private static readonly XFont BoldItalic = new("Times New Roman", 12, XFontStyleEx.BoldItalic);
    private static readonly XFont Header = new("Arial", 10, XFontStyleEx.Bold);
    private static readonly XFont Title = new("Calibri", 14, XFontStyleEx.Bold);
    private static readonly XFont Subtitle = new("Calibri", 11, XFontStyleEx.Regular);
    private static readonly XFont Signature = new("Arial", 10, XFontStyleEx.Regular);

    private static readonly XPen GridPen = new(XColors.Black, .5);
    private static readonly XBrush ChildSystemFill =
        new XSolidBrush(XColor.FromArgb(232, 245, 252));
    private static readonly XBrush SubPositionFill =
        new XSolidBrush(XColor.FromArgb(243, 244, 246));

    public static byte[] Create(EstimateDocument document, DocRow header,
        bool internalPrices = false, bool positional = false, bool vatLine = false,
        SqlServerKpRequisites.Values? requisites = null, bool manualNumbering = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(header);
        if (document.ContractId != header.Id)
            throw new InvalidOperationException("Не совпадает документ в экспорте.");
        if (internalPrices && positional)
            throw new ArgumentException("Нельзя объединить две несовместимые формы.");

        var landscape = internalPrices || positional;
        var widths = positional ? new[] { 34d, 309d, 59d, 65d, 68d, 75d, 70d, 82d }
            : internalPrices ? new[] { 32d, 285d, 45d, 55d, 62d, 70d, 62d, 70d, 80d }
            : new[] { 34d, 264d, 41d, 46d, 74d, 85d };
        var heads = positional
            ? new[] { "Поз.", "Наименование и техническая характеристика", "Ед. изм.",
                "Коли-чество", "Мат./ед.", "Мат. всего", "Раб./ед.", "Раб. всего" }
            : internalPrices
                ? new[] { "Поз.", "Наименование и техническая характеристика", "Ед. изм.",
                    "Коли-чество", "Закуп/ед.", "Закуп всего", "Розн./ед.", "Розн. всего", "Маржа" }
                : new[] { "Поз.", "Наименование и техническая характеристика",
                    "Ед. изм.", "Коли-чество", "Цена", "Всего" };
        var totalCol = positional ? 5 : internalPrices ? 7 : 5;
        var pageWidth = landscape ? 842d : 595d;
        var pageHeight = landscape ? 595d : 842d;
        var left = landscape ? 40d : 14d;
        var bottom = landscape ? 535d : 814d;
        const double top = 33d;
        const double tableHeaderHeight = 31.5d;
        const double bodyLineHeight = 15.75d;
        const double totalRowHeight = 21d;
        const double signatureHeight = 55d;

        using var pdf = new PdfDocument();
        pdf.Info.Title = header.Title;
        pdf.Info.Subject = "КП / смета — GMC-Смета";

        XGraphics? gfx = null;
        XImage? logo = null;
        MemoryStream? logoStream = null;
        var pageNumber = 0;
        var y = 0d;
        var tableWidth = widths.Sum();
        var titleWidth = widths.Take(Math.Min(4, widths.Length)).Sum();

        if (requisites?.CompanyLogo is { Length: > 16 } logoBytes)
        {
            try
            {
                logoStream = new MemoryStream(logoBytes, 0, logoBytes.Length,
                    writable: false, publiclyVisible: true);
                logo = XImage.FromStream(logoStream);
            }
            catch (Exception)
            {
                logo?.Dispose();
                logoStream?.Dispose();
                logo = null;
                logoStream = null;
            }
        }

        List<string> Wrap(string value, double width, XFont font)
        {
            var output = new List<string>();
            foreach (var part in (value ?? "").Replace("\r", "").Split('\n'))
            {
                var pending = "";
                foreach (var word in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var next = pending.Length == 0 ? word : pending + " " + word;
                    if (gfx!.MeasureString(next, font).Width <= width)
                    {
                        pending = next;
                        continue;
                    }

                    if (pending.Length > 0)
                    {
                        output.Add(pending);
                        pending = "";
                    }

                    foreach (var character in word)
                    {
                        var candidate = pending + character;
                        if (pending.Length > 0 &&
                            gfx.MeasureString(candidate, font).Width > width)
                        {
                            output.Add(pending);
                            pending = character.ToString();
                        }
                        else
                        {
                            pending = candidate;
                        }
                    }
                }
                output.Add(pending);
            }

            return output.Count > 0 ? output : new List<string> { "" };
        }

        void DrawText(string value, XFont font, XRect rect, XStringFormat format,
            double lineHeight = bodyLineHeight)
        {
            if (string.IsNullOrEmpty(value)) return;
            var lines = Wrap(value, Math.Max(1, rect.Width), font);
            var blockHeight = lines.Count * lineHeight;
            var startY = rect.Y + Math.Max(0, (rect.Height - blockHeight) / 2);
            for (var line = 0; line < lines.Count; line++)
            {
                gfx!.DrawString(lines[line], font, XBrushes.Black,
                    new XRect(rect.X, startY + line * lineHeight, rect.Width, lineHeight),
                    format);
            }
        }

        void DrawCell(string value, double x, double width, double height,
            XFont font, XStringFormat format, XBrush? fill = null)
        {
            if (fill is not null)
                gfx!.DrawRectangle(fill, x, y, width, height);
            gfx!.DrawRectangle(GridPen, x, y, width, height);
            DrawText(value, font,
                new XRect(x + 3, y + 1, Math.Max(1, width - 6), Math.Max(1, height - 2)),
                format);
        }

        void DrawGrid(IReadOnlyList<string> values, double height,
            bool strong = false, XBrush? fill = null, bool italic = false,
            bool systemRow = false, bool headerRow = false)
        {
            var x = left;
            var font = strong ? Bold : italic ? Italic : Normal;
            if (strong && italic) font = BoldItalic;

            for (var column = 0; column < widths.Length; column++)
            {
                var format = column == 1 && !systemRow && !headerRow
                    ? XStringFormats.CenterLeft
                    : XStringFormats.Center;
                DrawCell(values[column], x, widths[column], height, font, format, fill);
                x += widths[column];
            }
            y += height;
        }

        void DrawTableHeader()
        {
            DrawGrid(heads, tableHeaderHeight, strong: true, headerRow: true);
        }

        void DrawFirstPageHeader()
        {
            y = top;
            if (logo is not null)
            {
                const double logoHeight = 78d;
                var naturalWidth = logoHeight * logo.PixelWidth / Math.Max(1d, logo.PixelHeight);
                var maxWidth = widths.Take(Math.Min(2, widths.Length)).Sum() - 6;
                gfx!.DrawImage(logo, left, y, Math.Min(naturalWidth, maxWidth), logoHeight);
            }

            if (requisites is { CompanyHeader.Count: > 0 })
            {
                var headerX = left + widths.Take(Math.Min(3, widths.Length)).Sum();
                var headerWidth = widths.Skip(Math.Min(3, widths.Length)).Sum();
                foreach (var line in requisites.CompanyHeader)
                {
                    DrawText(line, Header,
                        new XRect(headerX, y, headerWidth, 15),
                        XStringFormats.CenterRight, 12.5);
                    y += 15;
                }
            }

            if (logo is not null)
                y = Math.Max(y, top + 78);

            var title = SqlServerKpRequisites.PrintTitle(
                header.Kind, header.Number, header.Date, requisites);
            gfx!.DrawString(title, Title, XBrushes.Black,
                new XRect(left, y, titleWidth, 24), XStringFormats.Center);
            y += 24;

            if (header.Kind == "dop" && requisites?.BaseContractNumber.Length > 0)
            {
                var baseContract = "к Договору подряда № " + requisites.BaseContractNumber +
                    (requisites.BaseContractDate.Length > 0
                        ? " от " + requisites.BaseContractDate + " г." : "");
                DrawText(baseContract, Subtitle,
                    new XRect(left, y, titleWidth, 18), XStringFormats.Center, 14);
                y += 18;
            }

            var objectTitle = document.ObjectName +
                (header.Name.Length > 0 ? " — " + header.Name : "");
            DrawText(objectTitle, Subtitle,
                new XRect(left, y, titleWidth, 23), XStringFormats.Center, 14);
            y += 23;

            // Match KpExcelForms.WriteTitle: the legacy document company is printed
            // only when there are no separate legal requisites/header lines.
            if (document.Company.Length > 0 && requisites is null)
            {
                DrawText(document.Company, Subtitle,
                    new XRect(left, y, tableWidth, 15), XStringFormats.CenterRight, 14);
                y += 15;
            }

            // The supplied blank has one empty row between the title block and table.
            y += 15;
            DrawTableHeader();
        }

        void NewPage()
        {
            gfx?.Dispose();
            var page = pdf.AddPage();
            page.Width = pageWidth;
            page.Height = pageHeight;
            gfx = XGraphics.FromPdfPage(page);
            pageNumber++;

            if (pageNumber == 1)
            {
                DrawFirstPageHeader();
            }
            else
            {
                // Excel repeats only the table's column-header row on later pages.
                y = top;
                DrawTableHeader();
            }
        }

        double BodyHeight(IReadOnlyList<string> values, bool italic)
        {
            var font = italic ? Italic : Normal;
            var lines = Wrap(values[1], widths[1] - 8, font).Count;
            return Math.Min(94.5d, Math.Max(bodyLineHeight, lines * bodyLineHeight));
        }

        void Add(IReadOnlyList<string> cells, bool strong = false,
            XBrush? fill = null, bool italic = false, bool systemRow = false)
        {
            var height = systemRow ? 23d : BodyHeight(cells, italic);
            if (y + height > bottom)
                NewPage();
            DrawGrid(cells, height, strong, fill, italic, systemRow);
        }

        void DrawTotalRow(IReadOnlyList<string> values, bool strong)
        {
            var font = strong ? Bold : Normal;
            var labelEnd = internalPrices ? 3 : 4;
            var x = left;

            DrawCell(values[0], x, widths[0], totalRowHeight, font, XStringFormats.Center);
            x += widths[0];

            var labelWidth = widths.Skip(1).Take(labelEnd).Sum();
            DrawCell(values[1], x, labelWidth, totalRowHeight, font, XStringFormats.CenterRight);
            x += labelWidth;

            for (var column = labelEnd + 1; column < widths.Length; column++)
            {
                DrawCell(values[column], x, widths[column], totalRowHeight, font,
                    XStringFormats.CenterRight);
                x += widths[column];
            }

            y += totalRowHeight;
        }

        var areaRoots = document.Rows.Where(x => x.IsAreaSummary).Select(x => x.Id).ToHashSet();
        var excludedParents = document.Rows.Where(x => !x.IsSystem && x.OutOfKp)
            .Select(x => x.Id).ToHashSet();
        var skippedSystems = KpExcelForms.HiddenSystems(document.Rows, areaRoots, excludedParents);
        var number = 1;
        decimal printedPurchaseTotal = 0m;
        decimal printedMaterialTotal = 0m;

        NewPage();

        foreach (var row in document.Rows)
        {
            if (row.IsSystem)
            {
                if (row.Name == "Без системы" || skippedSystems.Contains(row.SystemId))
                    continue;

                var systemCells = new string[widths.Length];
                systemCells[0] = !positional && manualNumbering ? row.Num : number.ToString();
                number++;
                systemCells[1] = row.Name;
                if (!positional)
                {
                    for (var column = 2; column < systemCells.Length; column++)
                        systemCells[column] = "*";
                }

                Add(systemCells, strong: true,
                    fill: row.ParentSystemId.HasValue ? ChildSystemFill : null,
                    systemRow: true);
                continue;
            }

            if (row.OutOfKp || (row.ParentPositionId.HasValue &&
                (areaRoots.Contains(row.ParentPositionId.Value) ||
                 excludedParents.Contains(row.ParentPositionId.Value))))
                continue;

            var cells = new string[widths.Length];
            cells[0] = !positional && manualNumbering
                ? row.Num : row.IsSub ? "" : number.ToString();
            if (!row.IsSub || manualNumbering)
            {
                if (!manualNumbering || positional)
                    number++;
            }
            cells[1] = row.Name;
            cells[2] = row.Unit;
            cells[3] = Quantity(row.Qty);

            if (!row.IsSub)
            {
                printedMaterialTotal += row.Qty * row.Price;
                if (positional)
                {
                    cells[4] = Amount(row.Price);
                    cells[5] = Amount(row.Qty * row.Price);
                    cells[6] = Amount(row.WorkPrice ?? 0m);
                    cells[7] = Amount(row.Qty * (row.WorkPrice ?? 0m));
                }
                else if (internalPrices)
                {
                    if (row.PurchasePrice.HasValue)
                        printedPurchaseTotal += row.Qty * row.PurchasePrice.Value;
                    cells[4] = row.PurchasePrice.HasValue ? Amount(row.PurchasePrice.Value) : "";
                    cells[5] = row.PurchasePrice.HasValue ? Amount(row.Qty * row.PurchasePrice.Value) : "";
                    cells[6] = Amount(row.Price);
                    cells[7] = Amount(row.Qty * row.Price);
                    cells[8] = row.PurchasePrice.HasValue
                        ? Amount(row.Qty * (row.Price - row.PurchasePrice.Value)) : "";
                }
                else
                {
                    cells[4] = Amount(row.Price);
                    cells[5] = Amount(row.Qty * row.Price);
                }
            }

            Add(cells, fill: row.IsSub ? SubPositionFill : null, italic: row.IsSub);
        }

        // Reserve the entire totals/signature block before drawing it. This prevents
        // a nearly empty signature-only page at the end of an otherwise complete КП.
        var totalRows = 1 + (document.Totals.Transport != 0m ? 1 : 0) +
            (document.Totals.Pnr != 0m ? 1 : 0) + 1;
        if (document.VatTop)
            totalRows += 3;
        else
        {
            totalRows += 1;
            if (document.Totals.DiscountPercent != 0m)
                totalRows += 2;
            if (vatLine)
                totalRows += 1;
        }
        if (y + totalRows * totalRowHeight + signatureHeight > bottom)
            NewPage();

        void Total(string name, decimal? material, decimal? work = null, bool bold = true,
            decimal? purchase = null, decimal? margin = null)
        {
            var values = new string[widths.Length];
            values[0] = number++.ToString(CultureInfo.InvariantCulture);
            values[1] = name;
            if (material.HasValue) values[totalCol] = Amount(material.Value);
            if (positional && work.HasValue) values[7] = Amount(work.Value);
            if (internalPrices && purchase.HasValue) values[5] = Amount(purchase.Value);
            if (internalPrices && margin.HasValue) values[8] = Amount(margin.Value);
            DrawTotalRow(values, bold);
        }

        // Python export_pdf.py prints three monetary subtotals for internal KP:
        // known purchase costs, full retail, and retail minus known purchase.
        // Missing purchase prices remain blank and are not treated as zero.
        Total(positional ? "ИТОГО материалы" : "ИТОГО ЗА МАТЕРИАЛ:",
            internalPrices ? printedMaterialTotal : document.Totals.Materials,
            positional ? document.Totals.Smr : null, true,
            purchase: internalPrices ? printedPurchaseTotal : null,
            margin: internalPrices ? printedMaterialTotal - printedPurchaseTotal : null);

        if (document.Totals.Transport != 0m)
            Total("ТРАНСПОРТНЫЕ РАСХОДЫ:", document.Totals.Transport);
        if (document.Totals.Pnr != 0m)
            Total("ПУСКО-НАЛАДОЧНЫЕ РАБОТЫ:", document.Totals.Pnr);
        Total("СМР:", document.Totals.Smr);

        if (document.VatTop)
        {
            Total("ИТОГО без НДС:", document.Totals.Net);
            Total("НДС " + Rate(document.VatRate) + "%:", document.Totals.Vat, bold: false);
            Total("ИТОГО с НДС:", document.Totals.Total, bold: true);
        }
        else
        {
            var totals = document.Totals;
            Total("ИТОГО, с учетом НДС " + Rate(document.VatRate) + "%:",
                totals.Total + totals.DiscountAmount, bold: true);
            if (totals.DiscountPercent != 0m)
            {
                Total("Скидка " + totals.DiscountPercent.ToString("0.################", Ru) + "%:",
                    -totals.DiscountAmount, bold: false);
                Total("ИТОГО С УЧЁТОМ СКИДКИ:", totals.Total, bold: true);
            }
            if (vatLine)
                Total("в т.ч. НДС " + Rate(document.VatRate) + "%:",
                    document.Totals.Vat, bold: false);
        }

        y += 14;
        gfx!.DrawString("Подрядчик: _____________________ " +
            string.Join(" ", new[] { requisites?.CompanySignerPost,
                requisites?.CompanyName ?? document.Company, requisites?.CompanySignerName }
                .Where(x => !string.IsNullOrWhiteSpace(x))),
            Signature, XBrushes.Black,
            new XRect(left, y, tableWidth, 14), XStringFormats.CenterLeft);
        y += 24;
        gfx.DrawString("Заказчик: _____________________ " +
            string.Join(" ", new[] { requisites?.CustomerPost, requisites?.Customer,
                requisites?.CustomerName }.Where(x => !string.IsNullOrWhiteSpace(x))),
            Signature, XBrushes.Black,
            new XRect(left, y, tableWidth, 14), XStringFormats.CenterLeft);

        gfx.Dispose();
        using var stream = new MemoryStream();
        pdf.Save(stream, false);
        logo?.Dispose();
        logoStream?.Dispose();
        return stream.ToArray();
    }

    private static string Amount(decimal value) => value.ToString("#,##0.00", Ru) + " ₽";
    private static string Quantity(decimal value) => value.ToString("0.###", Ru);
    private static string Rate(decimal value) => value.ToString("0.##", Ru);
}
