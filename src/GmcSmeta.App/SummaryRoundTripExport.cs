using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClosedXML.Excel;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

/// <summary>Build a whole-document editable workbook from a single confirmed
/// financial snapshot. The caller must capture identity and transport within
/// the same revision fence; no database or file writes occur here.</summary>
internal static class SummaryRoundTripExport
{
    internal sealed record Snapshot(SummaryRoundTrip.Identity Identity, string Title,
        CostSummaryData Summary, decimal? TransportCost, decimal TransportAmount);

    private const string MoneyFormat = "#,##0.00;[Red]-#,##0.00;0.00";
    private static readonly XLColor Input = XLColor.FromHtml("#F2F4F6");
    private static readonly XLColor Calc = XLColor.White;
    private static readonly XLColor Band = XLColor.FromHtml("#E5E7EB");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static XLWorkbook Create(Snapshot snapshot, CancellationToken token = default, bool calculationOnly = false)
    {
        token.ThrowIfCancellationRequested();
        var summary = snapshot.Summary;
        var groups = summary.Rows.ToLookup(r => r.SystemId);
        var systems = summary.Systems.Select(s => s.Id).ToHashSet();
        if (systems.Count != summary.Systems.Count ||
            summary.Rows.Select(r => r.Id).Distinct().Count() != summary.Rows.Count ||
            summary.Rows.Any(r => !systems.Contains(r.SystemId)))
            throw new InvalidDataException("Снимок сводной содержит повторные или неизвестные строки.");
        if ((long)summary.Rows.Count + summary.Systems.Count + summary.Extra.Count + 8 >
            SummaryRoundTrip.MaxRows)
            throw new InvalidDataException("Слишком много строк сводной.");
        var transport = summary.Extra.Where(x => x.Kind == "trans").ToArray();
        if (transport.Length != 1 || transport[0].Cost != Money.FromDouble((double)(snapshot.TransportCost ?? 0m)) ||
            transport[0].Sell != Money.FromDouble((double)snapshot.TransportAmount))
            throw new InvalidDataException("Транспорт не соответствует снимку сводной.");

        var book = new XLWorkbook();
        try
        {
            var ws = book.Worksheets.Add(SummaryRoundTrip.Sheet);
            IXLWorksheet? meta = null;
            if (!calculationOnly)
            {
                meta = book.Worksheets.Add(SummaryRoundTrip.Meta);
                Text(meta.Cell(1, 1), SummaryRoundTrip.CompactFormat);
                Text(meta.Cell(1, 2), JsonSerializer.Serialize(new object[]
                    { snapshot.Identity.ContractId, snapshot.Identity.ObjectId, snapshot.Identity.CreatedAt }, JsonOptions));
                Text(meta.Cell(2, 1), "transport");
                Text(meta.Cell(2, 3), JsonSerializer.Serialize(new
                {
                    transport_cost = snapshot.TransportCost, transport_amount = snapshot.TransportAmount
                }, JsonOptions));
                meta.Visibility = XLWorksheetVisibility.VeryHidden;
            }

            ws.Range(1, 1, 1, 20).Merge();
            Text(ws.Cell(1, 1), snapshot.Title);
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Range(2, 1, 2, 5).Merge();
            Text(ws.Cell(2, 1), calculationOnly
                ? "Серые ячейки — правка в Excel. Загрузки обратно в S‑01 нет."
                : "Серые ячейки — ввод. Импорт в исходную смету.");
            foreach (var (first, last, caption) in new[] { (6, 11, "Материалы"), (12, 17, "СМР"), (18, 20, "Итого") })
            {
                var band = ws.Range(2, first, 2, last);
                band.Merge();
                Text(ws.Cell(2, first), caption);
                band.Style.Font.Bold = true;
                band.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                band.Style.Fill.BackgroundColor = Band;
            }
            var widths = new[] { 21, 57, 9, 12, 22, 16, 16, 17, 16, 16, 17, 16, 17, 16, 17, 16, 14, 17, 17, 17 };
            for (var c = 1; c <= SummaryRoundTrip.Headers.Count; c++)
            {
                var cell = ws.Cell(SummaryRoundTrip.HeaderRow, c);
                Text(cell, SummaryRoundTrip.CompactHeaders[c - 1]);
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = XLColor.FromHtml("#253041");
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F0F1F3");
                cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
                cell.Style.Border.BottomBorderColor = XLColor.FromHtml("#BFC5CD");
                cell.Style.Alignment.WrapText = true;
                ws.Column(c).Width = widths[c - 1];
            }
            ws.Row(2).Height = 21;
            ws.Row(3).Height = 32;
            for (var c = 21; c <= 32; c++) ws.Column(c).Hide();
            ws.SheetView.FreezeRows(3);
            var row = 4;
            var metaRow = 3;
            foreach (var system in summary.Systems)
            {
                token.ThrowIfCancellationRequested();
                var entries = groups[system.Id].ToArray();
                if (entries.Length == 0) continue;
                Text(ws.Cell(row, 1), system.Label);
                Text(ws.Cell(row, 21), "system");
                foreach (var (column, letter) in SumColumns)
                    Formula(ws.Cell(row, column), $"SUM({letter}{row + 1}:{letter}{row + entries.Length})");
                Derived(ws, row);
                TotalStyle(ws, row++);
                foreach (var item in entries)
                {
                    token.ThrowIfCancellationRequested();
                    Position(ws, meta, row++, metaRow++, system.Label, item);
                }
            }

            foreach (var extra in summary.Extra)
            {
                token.ThrowIfCancellationRequested();
                Text(ws.Cell(row, 2), extra.Name);
                Text(ws.Cell(row, 21), extra.Kind == "trans" ? "transport" : "extra");
                if (extra.Kind == "trans")
                {
                    Number(ws.Cell(row, 6), snapshot.TransportCost, true);
                    Number(ws.Cell(row, 8), snapshot.TransportAmount, true);
                    Number(ws.Cell(row, 24), snapshot.TransportCost);
                    Number(ws.Cell(row, 25), snapshot.TransportAmount);
                    Number(ws.Cell(row, 28), extra.Cost);
                    Number(ws.Cell(row, 26), extra.Sell);
                    Formula(ws.Cell(row, 9), $"IF(N(F{row})=N(X{row}),AB{row},F{row})");
                    Formula(ws.Cell(row, 10), $"IF(H{row}=Y{row},Z{row},H{row})");
                }
                else if (extra.Kind == "works")
                {
                    Number(ws.Cell(row, 14), extra.Cost);
                    Number(ws.Cell(row, 15), extra.Sell);
                }
                else
                {
                    Number(ws.Cell(row, 9), extra.Cost);
                    Number(ws.Cell(row, 10), extra.Sell);
                }
                Derived(ws, row);
                if (extra.Kind is not ("mat" or "works"))
                {
                    ws.Cell(row, 9).Clear(XLClearOptions.Contents);
                    ws.Cell(row, 10).Clear(XLClearOptions.Contents);
                    if (extra.Kind == "trans")
                    {
                        Formula(ws.Cell(row, 18), $"IF(N(F{row})=N(X{row}),AB{row},F{row})");
                        Formula(ws.Cell(row, 19), $"IF(H{row}=Y{row},Z{row},H{row})");
                    }
                    else
                    {
                        Number(ws.Cell(row, 18), extra.Cost);
                        Number(ws.Cell(row, 19), extra.Sell);
                    }
                }
                row++;
            }
            Text(ws.Cell(row, 2), "ИТОГО по сводной");
            Text(ws.Cell(row, 21), "total");
            foreach (var (column, letter) in SumColumns)
            {
                var range = $"$U$4:$U${row - 1}";
                var amounts = $"{letter}4:{letter}{row - 1}";
                Formula(ws.Cell(row, column), string.Join("+", new[] { "system", "extra", "transport" }
                    .Select(kind => $"SUMIF({range},\"{kind}\",{amounts})")));
            }
            Derived(ws, row);
            foreach (var (column, letter) in new[] { (18, "R"), (19, "S") })
            {
                var range = $"$U$4:$U${row - 1}";
                var values = $"{letter}4:{letter}{row - 1}";
                Formula(ws.Cell(row, column), string.Join("+", new[] { "system", "extra", "transport" }
                    .Select(kind => $"SUMIF({range},\"{kind}\",{values})")));
            }
            TotalStyle(ws, row++);
            Text(ws.Cell(row, 2), "СМР по смете при выгрузке");
            Text(ws.Cell(row, 21), "contract_smr");
            Number(ws.Cell(row, 15), summary.SmrContract);
            token.ThrowIfCancellationRequested();
            // The input contract must accept our own output with no inferred edits.
            if (meta is not null && SummaryRoundTripWorkbook.Read(book).Edits.Count != 0)
                throw new InvalidDataException("Исходные значения не представимы в редактируемом XLSX.");
            token.ThrowIfCancellationRequested();
            return book;
        }
        catch
        {
            book.Dispose();
            throw;
        }
    }

    private static readonly (int Column, string Letter)[] SumColumns =
        [(9, "I"), (10, "J"), (14, "N"), (15, "O")];

    private static void Position(IXLWorksheet ws, IXLWorksheet? meta, int row, int metaRow,
        string system, CostSummaryRow item)
    {
        var name = item.Name.Trim();
        var unit = item.Unit.Trim();
        var supplier = item.Supplier.Trim();
        if (meta is not null)
        {
            // Reject unsafe IDs before conversion to double, not after possible rounding.
            if (item.Id <= 0 || item.Id > 999_999_999_999_999L ||
                item.SystemId <= 0 || item.SystemId > 999_999_999_999_999L)
                throw new InvalidDataException("ID позиции не представим в Excel.");
            Text(meta.Cell(metaRow, 3), JsonSerializer.Serialize(new
            {
                name, unit, qty = item.Qty, supplier, purchase_price = item.Plan,
                price = item.UPrice, work_cost = item.UWcost, work_sell = item.UWsell
            }, JsonOptions));
            meta.Cell(metaRow, 1).Value = (double)item.Id;
            meta.Cell(metaRow, 2).Value = (double)item.SystemId;
        }
        Text(ws.Cell(row, 1), system);
        Text(ws.Cell(row, 2), name, true);
        Text(ws.Cell(row, 3), unit, true);
        Number(ws.Cell(row, 4), item.Qty, true, "#,##0.######");
        Text(ws.Cell(row, 5), supplier, true);
        Number(ws.Cell(row, 6), item.Plan, true);
        Number(ws.Cell(row, 7), item.FactPrice);
        Number(ws.Cell(row, 8), item.UPrice, true);
        Number(ws.Cell(row, 12), item.UWcost, true);
        Number(ws.Cell(row, 13), item.UWsell, true);
        if (meta is not null) ws.Cell(row, 21).Value = (double)item.Id;
        // U-Z are Python v1; AA-AF hold exact untouched C# financial inputs and totals.
        Number(ws.Cell(row, 22), item.MCost - item.Qty * (item.UCost ?? 0m));
        Number(ws.Cell(row, 23), 0m);
        Number(ws.Cell(row, 24), item.Qty);
        Number(ws.Cell(row, 25), item.UPrice);
        Number(ws.Cell(row, 26), item.MSell);
        Number(ws.Cell(row, 27), item.UCost);
        Number(ws.Cell(row, 28), item.MCost);
        Number(ws.Cell(row, 29), item.UWcost);
        Number(ws.Cell(row, 30), item.WCost);
        Number(ws.Cell(row, 31), item.UWsell);
        Number(ws.Cell(row, 32), item.WSell);
        Formula(ws.Cell(row, 9),
            $"IF(AND(D{row}=X{row},N(IF(ISNUMBER(G{row}),G{row},F{row}))=N(AA{row})),AB{row},ROUND(D{row}*IF(ISNUMBER(G{row}),G{row},F{row})+V{row},2))");
        Formula(ws.Cell(row, 10), SummaryRoundTrip.ClientTotalFormula("price", row), true);
        Formula(ws.Cell(row, 14),
            $"IF(AND(D{row}=X{row},N(L{row})=N(AC{row})),AD{row},ROUND(D{row}*L{row},2))");
        Formula(ws.Cell(row, 15), SummaryRoundTrip.PreservedWorkSellFormula(row), true);
        Formula(ws.Cell(row, 17), $"IF(OR(L{row}=0,NOT(ISNUMBER(M{row}))),\"\",(M{row}-L{row})/L{row})",
            false, "0.00%");
        Derived(ws, row);
    }

    private static void Derived(IXLWorksheet ws, int row)
    {
        Formula(ws.Cell(row, 11), $"IF(AND(I{row}=0,J{row}<>0),\"\",J{row}-I{row})");
        Formula(ws.Cell(row, 16), $"IF(AND(N{row}=0,O{row}<>0),\"\",O{row}-N{row})");
        Formula(ws.Cell(row, 18), $"I{row}+N{row}");
        Formula(ws.Cell(row, 19), $"J{row}+O{row}");
        Formula(ws.Cell(row, 20), $"S{row}-R{row}");
    }

    private static void TotalStyle(IXLWorksheet ws, int row)
    {
        var range = ws.Range(row, 1, row, 20);
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = Band;
        range.Style.Border.TopBorder = XLBorderStyleValues.Thin;
        range.Style.Border.TopBorderColor = XLColor.FromHtml("#BFC5CD");
    }

    private static void Text(IXLCell cell, string text, bool editable = false)
    {
        // ClosedXML value assignment is literal even if it starts with '='.
        cell.Value = text;
        if (editable) cell.Style.Fill.BackgroundColor = Input;
    }

    private static void Number(IXLCell cell, decimal? value, bool editable = false, string format = MoneyFormat)
    {
        if (value is decimal n) cell.Value = (double)n;
        cell.Style.NumberFormat.Format = format;
        cell.Style.Fill.BackgroundColor = editable ? Input : Calc;
    }

    private static void Formula(IXLCell cell, string formula, bool editable = false, string format = MoneyFormat)
    {
        cell.FormulaA1 = formula;
        cell.Style.NumberFormat.Format = format;
        cell.Style.Fill.BackgroundColor = editable ? Input : Calc;
    }
}
