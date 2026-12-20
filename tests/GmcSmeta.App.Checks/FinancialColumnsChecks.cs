using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using ClosedXML.Excel;

internal static class FinancialColumnsChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        var cs = Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION")
            ?? throw new Exception("Explicit test SQL connection required.");
        SqlServerWorkspace.RequirePilotDatabase(cs);
        using var conn = SqlServerDatabase.Open(cs);
        var doc = Workspace.Documents(conn).Single(d => d.Number == "ДЕМО-КП-1");
        var before = SqlServerDatabase.Revision(conn);
        var snapshot = CostFinancialSnapshot.ReadTotals(conn, doc.Id);
        var amounts = snapshot.Summary.Amounts;
        var lines = snapshot.Totals.Lines;
        Require(snapshot.Totals.ArticleSubtotals() == (amounts.TotalCost, amounts.DocumentSell),
            "Canonical shared article subtotal mismatch");
        Require(amounts.TotalCost == lines.Sum(l => l.Cost ?? 0m), "Total cost mismatch");
        Require(amounts.DocumentSell == lines.Sum(l => l.Sell ?? 0m), "Total sale mismatch");
        Require(amounts.MaterialCost == lines.Single(l => l.Key == "mat").Cost, "Material cost mismatch");
        Require(amounts.WorkCost == lines.Single(l => l.Key == "smr").Cost, "SMR cost mismatch");
        foreach (var row in snapshot.Summary.Rows)
            Require(row.MSell == decimal.Round(row.Qty * row.UPrice, 2), "Suppressed material price: " + row.Id);
        Console.WriteLine($"SQL cost={amounts.TotalCost}; sale={amounts.DocumentSell}; margin={amounts.Margin}");
        Console.WriteLine($"Materials cost={amounts.MaterialCost}; sale={amounts.DocumentMaterialSell}; SMR cost={amounts.WorkCost}; sale={amounts.DocumentWorkSell}");

        var page = new EstimateView(conn, doc, cs);
        var window = new Window { Content = page, Width = 1450, Height = 950, ShowInTaskbar = false };
        window.Show();
        try
        {
            bool Ready(string property) => (bool)typeof(EstimateView).GetProperty(property, Private)!.GetValue(page)!;
            // Reopen both real tabs, including warm return from Totals. The panel
            // must still show the same exact amounts, not just keep the old tab's footer.
            for (var visit = 0; visit < 2; visit++)
            {
                ((RadioButton)page.FindName("SummaryModeTab")).IsChecked = true;
                Program.PumpUntil(() => Ready("SummarySnapshotReady"), "financial summary load");
                var summary = (EstimateSummaryPanel)((Border)page.FindName("SummaryPanel")).Child;
                string Text(string name) => ((TextBlock)summary.FindName(name)).Text;
                Require(summary.IsVisible, "Expected the embedded Summary to be visible");
                Require(Text("SummaryTileCostValue") == Money.Format(amounts.TotalCost), "Visible cost tile mismatch");
                Require(Text("SummaryTileSellValue") == Money.Format(amounts.DocumentSell), "Visible sale tile mismatch");
                Require(((Border)summary.FindName("SummaryTileSell")).ToolTip is string saleTooltip &&
                    saleTooltip.EndsWith("Общая маржа: " + Money.Format(amounts.Margin), StringComparison.Ordinal),
                    "Visible document margin mismatch");
                Require(Text("SummaryTileMatMarginValue") == Money.Format(amounts.MaterialMargin), "Visible material margin mismatch");
                Require(Text("SummaryTileWorkMarginValue") == Money.Format(amounts.WorkMargin), "Visible SMR margin mismatch");
                var rows = ((DataGrid)summary.FindName("SummaryGrid")).Items.OfType<EstimateView.SummaryRow>().ToArray();
                Require(rows.Single(r => r.IsTransport).MCostText == "", "Transport leaked into material column");
                var installation = rows.First(r => r.Kind == "pos" && r.Name == "Монтаж вентиляционной системы" && r.QtyRaw == "3,75");
                Require(installation.MSellText == Money.Format(461.25m), "Visible installation material amount missing");
                if (visit == 0)
                {
                    using var displayed = SummaryDisplayedExcel.Create(rows, CancellationToken.None);
                    Require(displayed.Worksheet(1).Cell(Array.IndexOf(rows, installation) + 2, 7).GetDouble() == 461.25,
                        "Displayed Excel lost installation price");
                }

                ((RadioButton)page.FindName("TotalsModeTab")).IsChecked = true;
                Program.PumpUntil(() => Ready("TotalsSnapshotReady"), "financial totals load");
                var totals = (EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child;
                Require(totals.IsVisible && !summary.IsVisible, "Expected the embedded Totals to replace Summary");
                Require(((TextBlock)totals.FindName("TotalsTileCostValue")).Text == Text("SummaryTileCostValue"), "Visible cost tabs mismatch");
                var subtotal = ((DataGrid)totals.FindName("TotalsGrid")).Items.OfType<EstimateView.TotalsRow>()
                    .Single(row => row.Kind == "total");
                Require(subtotal.CostText == Money.Format(amounts.TotalCost), "Visible article cost mismatch");
                Require(subtotal.SellText == Money.Format(amounts.DocumentSell), "Visible article sale mismatch");
                Require(((TextBlock)totals.FindName("TotalsTileSellValue")).Text ==
                    Money.Format(snapshot.Totals.VatTop ? snapshot.Totals.Total : amounts.DocumentSell),
                    "Visible payable/subtotal tile mismatch");
            }
            Console.WriteLine("PASS WPF: summary/totals cost, sale and margins after tab switches; installation row; displayed Excel.");
        }
        finally { window.Close(); }

        var export = SqlServerSummaryExcel.Capture(cs, doc.Id, before);
        using var book = SummaryRoundTripExport.Create(new(export.Document.Identity, export.Document.Title,
            export.Summary, export.Document.TransportCost, export.Document.TransportAmount));
        using var stream = new System.IO.MemoryStream();
        book.SaveAs(stream);
        stream.Position = 0;
        using var reopened = new XLWorkbook(stream);
        Require(SummaryRoundTripWorkbook.Read(reopened).Edits.Count == 0, "Untouched workbook changes inputs");
        var ws = reopened.Worksheet(SummaryRoundTrip.Sheet);
        var totalRow = ws.RowsUsed().Single(r => r.Cell(21).GetString() == "total").RowNumber();
        Require(Money.Format((decimal)ws.Cell(totalRow, 18).GetDouble()) == Money.Format(amounts.TotalCost), "Editable Excel cost mismatch");
        Require(Money.Format((decimal)ws.Cell(totalRow, 19).GetDouble()) == Money.Format(amounts.PositionSell), "Editable Excel sale mismatch");
        Require(before == SqlServerDatabase.Revision(conn), "Read-only check changed database revision");
        Console.WriteLine("PASS editable Excel save/reopen, round-trip and totals; database revision unchanged.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
