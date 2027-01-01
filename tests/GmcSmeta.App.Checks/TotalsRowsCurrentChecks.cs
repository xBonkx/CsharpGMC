using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

/// <summary>The bound Totals rows are kept while a read reproduces them and rebound otherwise. No SQL.</summary>
internal static class TotalsRowsCurrentChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        A1358FocusWitness.VerifyAdmission();
        using var strictProfile=A1358FocusWitness.EnterPrivateProfile();
        var connection = A1358FocusWitness.OfflineConnection();
        var page = new EstimateView(new SqlConnection(connection),
            new DocRow(1, 1, "kp", "КП", "", "", "", "", false, 0, 0, 0, 0), connection);
        var type = typeof(EstimateView);
        var data = type.GetField("_costTotalsData", Private)!;
        var held = type.GetField("_totalsShownData", Private)!;
        var show = type.GetMethod("TotalsShow", Private)!;
        var current = type.GetMethod("TotalsRowsCurrent", Private)!;
        // Every call is a fresh read: the same figures in a new line buffer.
        CostTotalsData Read(decimal work = 80m, int noCost = 2) => SqlServerCostTotals.ProjectTotals(
            new CostSummaryAmounts(80m, 0m, work, 0m, 15m, 12m, 100m, 50m),
            null, noCost, true, false, true, 100m, 7m, 1500m, 40m, 10m, 0m, 300m);
        void Publish(CostTotalsData figures, Func<bool>? publicationCurrent = null)
        {
            data.SetValue(page, figures);
            show.Invoke(page, [true, publicationCurrent]);
        }
        bool Current(CostTotalsData figures) => (bool)current.Invoke(page, [figures])!;

        type.GetMethod("EnsureTotalsView", Private)!.Invoke(page, null);
        Publish(Read());
        var grid = (DataGrid)((EstimateTotalsPanel)((Border)page.FindName("TotalsPanel")).Child).FindName("TotalsGrid");
        var source = (ObservableCollection<EstimateView.TotalsRow>)grid.ItemsSource;
        var rows = source.ToArray();
        Require(rows.Length == 10 && ReferenceEquals(held.GetValue(page), data.GetValue(page)),
            "The first read must bind the canonical rows and record their figures");
        Require(Current(Read()) && Current(Read(work: 80.00m)), "An equal read must keep the bound rows");
        foreach (var changed in new[]
        {
            Read(work: 81m), Read(noCost: 1), Read() with { VatTop = false }, Read() with { SmrEditable = false },
            Read() with
            {
                Lines = Read().Lines.Select((line, index) => index == 4 ? line with { Name = "Расходка" } : line).ToArray()
            }
        })
            Require(!Current(changed), "Changed figures must rebind");

        var last = rows[^1];
        source.RemoveAt(source.Count - 1);
        Require(!Current(Read()), "A missing row must rebind");
        source.Add(last);

        // A stale article input on a live row must be rebound as well.
        var row = typeof(EstimateView.TotalsRow);
        var editable = rows.First(item => item.CostEditable);
        row.GetProperty("CostEditable")!.SetValue(editable, false);
        Require(!Current(Read()), "A stale article flag must rebind");
        row.GetProperty("CostEditable")!.SetValue(editable, true);
        row.GetProperty("CostRaw")!.SetValue(editable, "999");
        Require(!Current(Read()), "A stale stored cost must rebind");
        Publish(Read());
        Require(source.SequenceEqual(rows) && ReferenceEquals(held.GetValue(page), data.GetValue(page)) && Current(Read()),
            "A complete bind must patch the same row instances back");

        Publish(Read(work: 81m), () => false);
        Require(held.GetValue(page) is null && !Current(Read()), "An interrupted bind leaves no reusable figures");
        Require(rows[1].CostText == Money.Format(80m), "An interrupted bind must not touch the rows");
        Publish(Read());
        Require(Current(Read()), "The next complete bind restores the reusable figures");
        var builder = type.GetMethod("BuildTotalsRows", Private)!;
        CheckPendingFigures(figures =>
        {
            var (cost, sell) = figures.ArticleSubtotals();
            return (List<EstimateView.TotalsRow>)builder.Invoke(page, [figures, cost, sell, null, null])!;
        });
        TotalsOpeningChecks.Run();
        Console.WriteLine("PASS Totals rows: an equal read keeps the bound rows; changed figures, stale article " +
            "inputs and an interrupted bind rebind them; no SQL");
    }

    internal static void CheckPendingFigures(Func<CostTotalsData, List<EstimateView.TotalsRow>> build)
    {
        var before = new CostTotalsData([new("pnr", "ПНР", 60m, 100m, true, true)],
            0, true, 20m, 20m, 108m, false, false) { DiscountPercent = 10m };
        var live = build(before);
        var originalInput = live[0].SellRaw;
        var next = build(before.PreviewLine("pnr", "sell", 50m));
        foreach (var (row, projection) in live.Zip(next)) row.SetPendingFigures(projection);
        Require(live[0].SellText == Money.Format(100m) && live[0].SellRaw == originalInput,
            "Preview must not replace the input used for editing");
        Require(live[0].SellDisplay == Money.Format(50m) && live[0].MarginNeg && live[1].MarginNeg &&
            live[1].MarginText == next[1].MarginText && live[1].PctText == next[1].PctText &&
            live[2].SellDisplay == Money.Format(10m) && live[3].SellDisplay == Money.Format(54m),
            "The typed article, subtotal, margin, VAT and discounted payable must change together");
        for (var i = 0; i < live.Count; i++) live[i].ClearPendingFigures(next[i]);
        Require(!live[1].MarginNeg && live[2].SellDisplay == Money.Format(20m) && live[3].SellDisplay == Money.Format(108m),
            "Rejected or uncertain edits must not leave the projected totals on screen");
        var newer = build(before.PreviewLine("pnr", "cost", 0m))[0];
        var article = live[0];
        article.SetPendingFigures(next[0]);
        article.SetPendingFigures(newer);
        article.ClearPendingFigures(next[0]);
        Require(article.CostDisplay == newer.CostText && article.CostText == Money.Format(60m),
            "An old completion cannot clear a newer preview or overwrite the native amount");
        var readback = build(before.PreviewLine("pnr", "sell", 140m))[0];
        article.ApplyPresentation(readback);
        article.ClearPendingFigures(newer);
        Require(article.SellDisplay == Money.Format(140m) && article.MarginText == readback.MarginText &&
            !article.MarginNeg && article.PctText == readback.PctText, "Settlement must reveal the newest confirmed row");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
