using System.IO;
using System.Reflection;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;

internal static class DirectorExportChecks
{
    internal static void Run()
    {
        const string incompleteWarning = "Закупочная цена известна только для 80% суммы материалов — маржа посчитана по этой части.\n" +
            "Затраты на монтаж не внесены — маржа на монтаже не посчитана.\nУчебный договор и приложение № 2.";
        DirectorPreviewRow[] rows =
        [
            new()
            {
                Object = "⚠ Объект А", Total = "1 000,00", Closed = "100,00  ·  10%", Margin = "80,00  ·  20%",
                Coverage = "80%", SmrMargin = "не внесено", OutCost = "—", Earned = "50,00", Progress = "25%", Late = "2",
                WarningTip = incompleteWarning, Incomplete = true, IncompleteCoverage = true
            },
            new()
            {
                Object = "Объект Б   (КП)", Total = "250,00", Closed = "—", Margin = "—", Coverage = "—",
                SmrMargin = "—", OutCost = "—", Earned = "0,00", Progress = "—", Late = "—",
                WarningTip = "Показаны цифры последнего КП.", KpOnly = true
            },
            new()
            {
                Object = "Объект В", Total = "320,00", Closed = "320,00  ·  100%", Margin = "25,00  ·  5%",
                Coverage = "100%", SmrMargin = "10,00", OutCost = "—", Earned = "35,00", Progress = "100%", Late = "—"
            },
            new()
            {
                Object = "Учебный текстовый контекст", Total = "10,00", Closed = "0,00", Margin = "—", Coverage = "—",
                SmrMargin = "—", OutCost = "—", Earned = "0,00", Progress = "0%", Late = "—",
                WarningTip = "=1+1"
            }
        ];
        string path = Path.Combine(Path.GetTempPath(), $"gmc-director-export-{Guid.NewGuid():N}.xlsx");
        try
        {
            // Call the exact existing CreateWorkbook used by Director export,
            // not a duplicate projection or a recreated calculation.
            var renderer = typeof(DirectorView).GetMethod("CreateWorkbook", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new InvalidOperationException("Director workbook renderer unavailable.");
            using (var workbook = (XLWorkbook)(renderer.Invoke(null, new object[] {rows, CancellationToken.None})
                ?? throw new InvalidOperationException("Director workbook was not created.")))
                ExportFilePublication.Write(path, stream => workbook.SaveAs(stream));
            using var reopened = new XLWorkbook(path);
            Require(reopened.Worksheets.Count == 1, "Director workbook changed sheet count.");
            var sheet = reopened.Worksheet(1);
            Require(sheet.Name == "Лист1", "Director worksheet changed.");
            string[] headings = ["Объект", "Договор, ₽", "Сдано по КС", "Маржа: материалы", "Закуп известен",
                "Маржа: монтаж", "Докуплено вне сметы", "Заработано", "Выдано на объект",
                "Просрочено поставок", "Примечания к данным"];
            Require(headings.SequenceEqual(Enumerable.Range(1, headings.Length).Select(c => sheet.Cell(1,c).GetString())),
                "Director headers changed or notes not appended.");
            for (int i = 0; i < rows.Length; i++)
            {
                var r = rows[i];
                string[] expected = [r.Object,r.Total,r.Closed,r.Margin,r.Coverage,r.SmrMargin,r.OutCost,r.Earned,r.Progress,r.Late,r.WarningTip];
                Require(expected.SequenceEqual(Enumerable.Range(1, expected.Length).Select(c => sheet.Cell(i+2,c).GetString())),
                    "Captured display strings or warning lost at row " + (i+2));
                Require(!sheet.Cell(i+2,11).HasFormula, "Warning text became a formula.");
            }
            Require(sheet.Cell("K2").Style.Alignment.WrapText && sheet.Cell("K3").Style.Alignment.WrapText &&
                sheet.Column(11).Width > 0 && sheet.Column(11).Width <= 71,
                "Warning column is not wrapped and bounded.");
            Require(sheet.Cell("K5").DataType == XLDataType.Text && sheet.Cell("K5").GetString() == "=1+1" &&
                !sheet.CellsUsed().Any(c => c.HasFormula), "Literal context was interpreted as formula.");
            Console.WriteLine("PASS Director XLSX: exact captured context/incompleteness/KP-only notes, old display strings and literal text unchanged");
        }
        finally { File.Delete(path); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
