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
        var connection = "Data Source=.;Initial Catalog=GmcSmeta_TotalsRows;Integrated Security=true;TrustServerCertificate=true";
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
        Console.WriteLine("PASS Totals rows: an equal read keeps the bound rows; changed figures, stale article " +
            "inputs and an interrupted bind rebind them; no SQL");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
