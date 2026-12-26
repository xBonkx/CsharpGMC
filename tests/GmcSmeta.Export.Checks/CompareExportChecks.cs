using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using ClosedXML.Excel;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class CompareExportChecks
{
    internal static void Run()
    {
        var before = Doc("КП до",
            Sys(1, "В1"), Pos(10, 1, "Решётка", 5m, 50m),
            Sys(2, "=1+1"), Pos(11, 2, "Текстовая система", 1m, 20m),
            Sys(3, "Стабильная"), Pos(12, 3, "Клапан", 1m, 30m),
            Pos(13, 3, "Труба", 2m, 10m), Pos(14, 3, "Убрана", 1m, 12m));
        var after = Doc("КП после",
            Sys(4, "В2"), Pos(20, 4, "Решётка", 5m, 50m),
            Sys(5, "В3"), Pos(21, 5, "Текстовая система", 1m, 20m),
            Sys(6, "Стабильная"), Pos(22, 6, "Клапан", 1m, 30m),
            Pos(23, 6, "Труба", 3m, 11m), Pos(24, 6, "Добавлена", 2m, 7m));
        var result = DocumentCompare.CompareDocuments(before, after);
        Require(result.ChangedCount == 3 && result.Added == 1 && result.Removed == 1 && result.Same == 1,
            "Unexpected comparison fixture.");
        var moved = result.Rows.Single(r => r.Name == "Решётка");
        Require(moved.Changed.SequenceEqual(new[]{"sys"}) && moved.SysWas == "В1" && moved.Sys == "В2" &&
            moved.QtyA == moved.QtyB && moved.PriceA == moved.PriceB && moved.Diff == 0m,
            "Expected authoritative move without monetary difference.");
        var displayed = CompareDisplayProjection.Build(result);
        Require(displayed.AllRows.Any(row => row.Sys == "В2" && row.Name.Contains("(было в В1)")),
            "Ordinary comparison no longer displays the old system.");

        string path = Path.Combine(Path.GetTempPath(), $"gmc-compare-export-{Guid.NewGuid():N}.xlsx");
        try
        {
            // Call the exact existing comparison renderer used by Export_Click,
            // not a duplicate implementation of its private projection.
            var renderer = typeof(CompareDialog).GetMethod("FillComparisonSheet", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Comparison workbook renderer unavailable.");
            using (var workbook = new XLWorkbook())
            {
                var sheet = workbook.Worksheets.Add("Лист1");
                renderer.Invoke(null, new object[] {sheet, result, CancellationToken.None});
                sheet.Columns().AdjustToContents(1, Math.Min(sheet.LastRowUsed()?.RowNumber() ?? 1, 200));
                ExportFilePublication.Write(path, stream => workbook.SaveAs(stream));
            }

            using var reopened = new XLWorkbook(path);
            var ws = reopened.Worksheet(1);
            Require(ws.Cell("A1").GetString() == "Было: КП до" && ws.Cell("A2").GetString() == "Стало: КП после",
                "Comparison document headers changed.");
            string[] headings = ["Система", "Наименование", "Ед.", "Кол-во было", "Кол-во стало",
                "Цена было", "Цена стало", "Сумма было", "Сумма стало", "Разница", "Что", "Было в системе"];
            Require(headings.SequenceEqual(Enumerable.Range(1, headings.Length).Select(c => ws.Cell(4,c).GetString())),
                "Existing headers or appended old system column changed.");
            int row = 5, moveCount = 0;
            foreach (var r in result.Rows)
            {
                Require(ws.Cell(row,1).GetString() == r.Sys && ws.Cell(row,2).GetString() == r.Name &&
                    ws.Cell(row,3).GetString() == r.Unit, "Current system/name/unit changed.");
                CheckNumber(ws.Cell(row,4), r.QtyA); CheckNumber(ws.Cell(row,5), r.QtyB);
                CheckNumber(ws.Cell(row,6), r.PriceA); CheckNumber(ws.Cell(row,7), r.PriceB);
                CheckNumber(ws.Cell(row,8), r.QtyA is null ? null : r.SumA);
                CheckNumber(ws.Cell(row,9), r.QtyB is null ? null : r.SumB);
                CheckNumber(ws.Cell(row,10), r.Diff == 0m ? null : r.Diff);
                Require(ws.Cell(row,11).GetString() == (r.Kind switch
                {
                    "added" => "добавлено", "removed" => "убрано", "changed" => "изменено", _ => ""
                }), "Existing row category changed.");
                var provenance = ws.Cell(row,12);
                if (r.Changed.Contains("sys"))
                {
                    moveCount++;
                    Require(provenance.DataType == XLDataType.Text && provenance.GetString() == r.SysWas &&
                        !provenance.HasFormula, "Old system text missing, transformed or became formula.");
                }
                else Require(provenance.GetString() == "" && !provenance.HasFormula, "Unproven move was exported.");
                row++;
            }
            Require(moveCount == 2, "Expected exactly two old system values.");
            row++; // existing separator
            foreach (var (label, a, b) in new[] {("Материалы", result.MatA, result.MatB),
                ("СМР", result.SmrA, result.SmrB), ("ИТОГО с НДС", result.TotalA, result.TotalB)})
            {
                Require(ws.Cell(row,2).GetString() == label && ws.Cell(row,12).GetString() == "", "Footer changed.");
                CheckNumber(ws.Cell(row,8), a); CheckNumber(ws.Cell(row,9), b); CheckNumber(ws.Cell(row,10), b-a);
                row++;
            }
            Require(!ws.CellsUsed().Any(c => c.HasFormula), "Report text was interpreted as a spreadsheet formula.");
            Console.WriteLine("PASS comparison XLSX: two exact old system witnesses, raw names and existing data/totals unchanged");
        }
        finally { File.Delete(path); }
    }

    private static EstimateRow Pos(int id, int systemId, string name, decimal qty, decimal price) =>
        new(RowKind.Position, 1, id, id, false, "", name, "шт", qty, price,
            qty * price, null, false, "") { SystemId = systemId };

    private static EstimateRow Sys(int id, string name) =>
        new(RowKind.System, 0, 0, 0, false, "", name, "", 0m, 0m, 0m, null, false, "") { SystemId = id };

    private static EstimateDocument Doc(string title, params EstimateRow[] rows)
    {
        var mat = rows.Where(r => !r.IsSystem).Sum(r => r.Qty * r.Price);
        return new EstimateDocument(1, title, "", "", "", "", 22m, false, false, "", 0, 0,
            rows.ToImmutableList(), rows.ToImmutableList(),
            new ContractTotals(1, "kp", "", 22m, mat, 0m, mat, mat, 0m, rows.Length))
        { Statistics = new EstimateStatistics(mat, 0m, 0) };
    }

    private static void CheckNumber(IXLCell cell, decimal? expected) =>
        Require(expected is null ? cell.GetString() == "" : cell.GetDouble() == (double)expected,
            "Existing numeric or blank cell changed: " + cell.Address);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
