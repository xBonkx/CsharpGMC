using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App.Checks;

internal static class SummaryFoldedFilterOwnerChecks
{
    internal static void Run()
    {
        var row = new CostSummaryRow(1, 10, "Мат А", "м", 2m, "", 4m, 10m, 2m, 6m,
            false, false, false, false, 2m, 5m, 1m, 3m, false, 2m, false, false);
        var data = new CostSummaryData([(10, "Первый", false), (20, "Второй", false)],
            [row, row with { Id = 2, Name = "Мат Б" }, row with { Id = 3, SystemId = 20, Name = "Мат В" },
                row with { Id = 4, SystemId = 20, Name = "Мат Г" }, row with { Id = 5, Name = "Кран" }], [], [], 30m);
        var image = SqlServerCostSummary.PreparedSummaryTextRows(data, [new(new(SqlWriteEntity.Position, 1, "name"),
            SqlWriteValue.From("Мат А"), SqlWriteValue.From("Деталь"))])!;
        var draft = SqlServerCostSummary.OverlaySummaryMoney(data, [image], CostMissingPrice.None, out _, default)!;
        var labels = new Dictionary<long, string> { [10] = "Первый", [20] = "Второй" };
        var folded = new HashSet<long> { 20 };
        var held = new HashSet<long> { 1, 2, 3 };

        EstimateView.SummaryProjection View(CostSummaryData snapshot, string sort, HashSet<long> closed) =>
            EstimateView.BuildSummaryProjection(new(snapshot, new CostSummarySearchIndex(snapshot.Rows, labels), labels,
                null, "мат", "kp", sort, false, CostMissingPrice.None, new(), closed, new()), default);

        foreach (var sort in new[] { "kp", "name" })
        {
            var before = View(data, sort, folded);
            var after = View(draft, sort, folded);
            var outside = SummaryRowSequence.NonmatchingFoldedOwners(after.Rows, after.Shown, folded, held, default);
            var layout = SummaryRowSequence.PreviewOrder(before.Rows, after.Rows, out var same);
            if (before.FoldedVisible != 2 || before.Shown != 4 || after.FoldedVisible != 1 || after.Shown != 3 ||
                (after.MCost, after.MSell, after.WCost, after.WSell) != (12m, 30m, 6m, 18m) ||
                outside is null || !outside.SetEquals([1L]) || same || layout is null ||
                SummaryRowSequence.RetainBurstOwners(before.Rows, layout, [1L, 2L], true, outside) != 1 ||
                layout.Count(r => r.IsPositionRow) != after.FoldedVisible + 1 ||
                !ReferenceEquals(layout[^2], before.Rows.Single(r => r.PositionId == 1)) ||
                !ReferenceEquals(layout.Single(r => r.PositionId == 2), before.Rows.Single(r => r.PositionId == 2)) ||
                layout[^3].Kind != "pending" || !layout[^1].IsTotalRow)
                throw new Exception("Folded matches, filtered money or original FIFO owner lost during rename.");

            // A real match now hidden under a header is not a nonmatch. An absent new owner not in
            // this worker snapshot must not be pinned either. Both refusals leave the frame intact.
            var expanded = View(data, sort, []);
            var other = SummaryRowSequence.PreviewOrder(expanded.Rows, after.Rows, out _)!;
            var saved = other.ToArray();
            if (SummaryRowSequence.RetainBurstOwners(expanded.Rows, other, [1L, 3L], true, outside) is not null ||
                SummaryRowSequence.RetainBurstOwners(expanded.Rows, other, [1L], true, new HashSet<long>()) is not null ||
                !other.SequenceEqual(saved, ReferenceEqualityComparer.Instance))
                throw new Exception("Hidden, unproven or unobserved FIFO owner was pinned.");

            var duplicate = after.Rows.Select(r => r.IsSystemHeader && r.SystemId == 20
                ? r with { MemberIds = [3, 3] } : r).ToList();
            var wrongLeaf = after.Rows.Select(r => r.IsPositionRow ? r with { SystemId = 20 } : r).ToList();
            if (SummaryRowSequence.NonmatchingFoldedOwners(duplicate, after.Shown, folded, held, default) is not null ||
                SummaryRowSequence.NonmatchingFoldedOwners(wrongLeaf, after.Shown, folded, held, default) is not null ||
                SummaryRowSequence.NonmatchingFoldedOwners(after.Rows, after.Shown + 1, folded, held, default) is not null)
                throw new Exception("Duplicate, misplaced or missing native matches established an absence proof.");
        }
        Mounted(data);
    }

    // The local projection and WPF editor use the actual owned FIFO. Only
    // the immutable opening and the held/refused transport are synthetic;
    // no accepted edit obtains a fabricated successful native receipt.
    private static void Mounted(CostSummaryData original)
    {
        const int contract = 41, obj = 14;
        static void Need(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("#817 mounted: " + detail);
        }
        GridEditInteraction.Install();
        var roots = original.Rows.Select(r => new EstimateRow(RowKind.Position, 1, (int)r.Id, (int)r.Id, false,
            r.Id.ToString(), r.Name, r.Unit, r.Qty, r.UPrice, r.MSell, r.UCost, false, "")
            { SystemId = (int)r.SystemId }).ToArray();
        int n = roots.Length;
        var sale = original.Rows.Sum(r => r.MSell);
        var doc = new EstimateDocument(contract, "КП", "КП", "", "", "", 0m, false, false, "", 1, n, roots, roots,
            new(contract, "kp", "", 0m, sale, original.SmrContract, sale + original.SmrContract,
                sale + original.SmrContract, 0m, n))
            { RoundRows = true, SmrMode = "sum", Statistics = new(sale, 0m, 0m) };
        var data = original with
        {
            Rows = original.Rows.Select(r => r with { ProcurementIdentityKnown = true }).ToArray(),
            DocumentTotals = doc.Totals
        };
        using var h = new ScopedEnterHarness(doc);
        var page = h.Page;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object? Call(string method, params object?[] args) =>
            typeof(EstimateView).GetMethod(method, flags)!.Invoke(page, args);
        object? Member(object value, string name) =>
            value.GetType().GetField(name, flags)?.GetValue(value) ?? value.GetType().GetProperty(name, flags)?.GetValue(value);
        static SqlWriteValue V(object? v) => SqlWriteValue.From(v);
        var owner = new SqlSectionIdentity(contract, obj, h.Cursor.ProtocolEpoch, "", "kp", null,
            null, null, "", null, null, null, false, true);
        var identity = new SqlEstimateIdentityOriginal(h.Nonce, owner, roots.Select(r =>
            new SqlEstimateIdentityOriginal.Row(r.Id, r.SystemId, null, null, false, V(r.Name), V(r.Unit), V(null),
                V(2d), V(null), V(null), V(null))).ToArray()) { EstimateCells = true };
        var panel = EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"), page);
        h.Set("_estimate", null);
        page.RetentionCostMode("summary");
        h.WaitMountedCostGrid(panel.SummaryGrid);
        h.Set("_estimate", doc);
        var grid = panel.SummaryGrid;
        var numbers = new Dictionary<(long,string), SqlScopedNumericCell>();
        foreach (var r in roots)
            foreach (var (field, val) in new (string,double?)[] {
                ("qty",2d), ("price",5d), ("purchase_price",2d), ("work_price",null), ("area_manual",null) })
                numbers.Add((r.Id, field), ScopedEnterHarness.Number(h.Cursor, contract, obj, r, field, val, noCatalog:true));
        var cellsFactory = typeof(EstimateView).GetNestedType("ScopedCells", BindingFlags.NonPublic)!
            .GetConstructors(flags).Single(c => c.GetParameters().Length == 3);
        var cells = cellsFactory.Invoke([new Dictionary<long,SqlNoteWriteBaseline>(), numbers,
            new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        h.Set("_scopedCells", cells);
        h.Set("_scopedSummaryNumbers", cells);
        h.Set("_scopedEstimateIdentity", identity);
        h.Set("_scopedIdentityCursor", h.Cursor);
        h.Set("_scopedStructureIdentity", owner);
        h.Set("_scopedSummarySuppliers", roots.ToDictionary(r => (long)r.Id, r =>
            new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, r.SystemId, obj, r.Name, r.Unit, "", null)));
        h.Set("_summaryMode", "kp");
        h.Set("_summarySort", "kp");
        h.Set("_costSummaryData", data);
        foreach (var key in new[] { "_scopedSummaryOwner", "_scopedSummaryCursor", "_summaryFeedObserved", "_summaryFeedBasis" })
            h.Set(key, h.Cursor);
        h.Set("_summaryFeedKinds", h.Get("_scopedFeedKinds"));
        h.Set("_summaryRevision", h.Get("_serverRevision"));
        Call("SummaryRebuild", false, null);
        h.Window.Activate();
        h.Window.UpdateLayout();

        Row[] Rows() => grid.Items.OfType<Row>().ToArray();
        long[] Positions() => Rows().Where(r => r.IsPositionRow).Select(r => r.PositionId).Order().ToArray();
        Row Header(long id) => Rows().Single(r => r.IsSystemHeader && r.SystemId == id);
        bool Folded() => Rows().Any(r => r.IsSystemHeader && r.SystemId == 20 && r.CollapseMark == "▸" &&
            r.MemberIds.SequenceEqual([3L,4L])) && !Positions().Any(id => id is 3 or 4);
        bool Tiles(decimal mc, decimal ms, decimal wc, decimal ws) =>
            panel.SummaryTileMatValue.Text == Money.Format(ms) &&
            panel.SummaryTileWorkValue.Text == Money.Format(ws) &&
            panel.SummaryTileCostValue.Text == Money.Format(mc + wc) &&
            panel.SummaryTileSellValue.Text == Money.Format(ms + ws);
        bool Note(int matched, int visible) => panel.SummaryNote.Text ==
            $"Под фильтр подходит: {matched} поз. из {n}; сейчас в таблице: {visible}.";
        var name = grid.Columns.Single(c => c.SortMemberPath == "name");
        panel.SummarySearch.Text = "Мат";
        ScopedEnterHarness.Wait(() => Positions().SequenceEqual([1L,2L,3L,4L]), "#817 real filter");
        var toFold = Header(20);
        grid.ScrollIntoView(toFold, name);
        h.Window.UpdateLayout();
        var headerCell = ScopedEnterHarness.VisibleCell(grid, toFold, name);
        Need(headerCell is not null, "fold header is not physically realized");
        var arrow = CostTabToolbarChecks.Walk<Button>(headerCell!).Single(b => b.IsVisible &&
            ReferenceEquals(b.DataContext, toFold) && System.Windows.Automation.AutomationProperties.GetName(b) ==
                "Свернуть или развернуть систему");
        CostTabToolbarChecks.Click(arrow);
        ScopedEnterHarness.Wait(() => Folded() && Positions().SequenceEqual([1L,2L]) &&
            Note(4,2) && Tiles(16m,40m,8m,24m), "#817 actual folded filtered totals");
        var source = grid.ItemsSource;
        var a = Rows().Single(r => r.PositionId == 1);
        var b = Rows().Single(r => r.PositionId == 2);
        Need(source is not null && ReferenceEquals(h.Get("_costSummaryData"), data) && h.Submitted.Length == 0,
            "filtered folded baseline lost its exact source");

        void EnterName(Row row, string input)
        {
            grid.ScrollIntoView(row, name);
            h.Window.UpdateLayout();
            Need(ScopedEnterHarness.VisibleCell(grid, row, name) is not null, "exact name cell not physically visible");
            var editor = ScopedEnterHarness.Begin(grid, row, name);
            Need(editor is not null && ReferenceEquals(grid.CurrentCell.Item, row) &&
                ReferenceEquals(grid.CurrentCell.Column, name), "actual name editor refused");
            editor!.Text = input;
            ScopedEnterHarness.Enter(grid);
            h.Window.UpdateLayout();
            ScopedEnterHarness.Wait(() => !GridEditInteraction.HasLayoutBlockingEdit(grid), "#817 retire actual Enter editor");
        }

        bool Pinned() => ReferenceEquals(grid.ItemsSource, source) && Folded() &&
            Rows().Count(r => r.Kind == "pending") == 1 && Rows().Length >= 3 &&
            Rows()[^3].Kind == "pending" && ReferenceEquals(Rows()[^2], a) && Rows()[^1].IsTotalRow &&
            ReferenceEquals(Rows().SingleOrDefault(r => r.IsPositionRow && r.PositionId == 2), b) &&
            Positions().SequenceEqual([1L,2L]) && !Header(10).MemberIds.Contains(1L);
        EnterName(a, "Деталь");
        ScopedEnterHarness.Wait(() => h.Submitted.Length == 1 && Pinned() &&
            a.PreviewIdentityName == "Деталь" && Note(3,2) && Tiles(12m,30m,6m,18m),
            "#817 held rename, actual pinned owner and filtered sums");
        var first = h.Submitted.Single();
        Need(first.Adapter is SqlEstimateIdentityCommand { IsCostTabRootText: true } &&
            first.Intent.Changes is [{ Target.Id: 1, Target.Field: "name" } change] &&
            Equals(change.Expected.Value, "Мат А") && Equals(change.Desired.Value, "Деталь") &&
            first.Intent.ClientSessionId == h.Session && first.Intent.ProtocolEpoch == h.Cursor.ProtocolEpoch,
            "first native command targets another owner");
        Console.WriteLine("#817_MOUNTED_PENDING full_matches=3 visible=2 hidden_members=3,4 owner_ref=true money=true");

        EnterName(b, "Мат Б новая");
        var burst = h.Get("_scopedCellBurst");
        Need(burst is not null, "next input did not remain in the owned FIFO");
        var accepted = ((System.Collections.IEnumerable)Member(burst!, "Accepted")!).Cast<object>().ToArray();
        Need(accepted.Length == 2 && Member(accepted[0], "Command") is SqlWritePreparedCommand firstAccepted &&
            ReferenceEquals(firstAccepted, first) && Member(accepted[1], "Command") is SqlWritePreparedCommand next &&
            next.Adapter is SqlEstimateIdentityCommand { IsCostTabRootText: true } &&
            next.Intent.Changes is [{ Target.Id: 2, Target.Field: "name" } second] &&
            Equals(second.Expected.Value, "Мат Б") && Equals(second.Desired.Value, "Мат Б новая") &&
            next.Intent.ClientSessionId == h.Session && next.Intent.ProtocolEpoch == h.Cursor.ProtocolEpoch &&
            h.Submitted.Length == 1 && b.PreviewIdentityName == "Мат Б новая" && Pinned(),
            "next real input did not retain the exact separate typed owner while A was held");

        h.RejectNext(false);
        var ledger = (CellEditRecoveryLedger)h.Get("_cellRecovery")!;
        ScopedEnterHarness.Wait(() => h.Get("_scopedWritePending") is false &&
            h.Submitted.Length == 1 && ledger.Count == 2 && !Rows().Any(r => r.Kind == "pending") &&
            Folded() && Positions().SequenceEqual([1L,2L]) && Note(4,2) && Tiles(16m,40m,8m,24m),
            "#817 actual refusal restored filter shape without dispatching B");
        var failures = ledger.Snapshot();
        Need(failures.Length == 2 && failures.All(f => !f.UnknownCommit && f.Edit.Field == "name") &&
            failures[0].Edit.PositionIds.SequenceEqual([1L]) && failures[0].Edit.Input == "Деталь" &&
            failures[1].Edit.PositionIds.SequenceEqual([2L]) && failures[1].Edit.Input == "Мат Б новая" &&
            a.PreviewIdentityName == "Мат А" && b.PreviewIdentityName == "Мат Б" &&
            ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(Rows().Single(r => r.PositionId == 1), a) &&
            ReferenceEquals(Rows().Single(r => r.PositionId == 2), b) &&
            ReferenceEquals(h.Get("_costSummaryData"), data),
            "refused owner/queued draft was lost, replayed or shown as confirmed");
        ledger.Acknowledge(failures); // Only this synthetic test's captured recovery.
        Console.WriteLine("PASS #817 MOUNTED_FOLDED_FILTER_OWNER first_ref=true next_typed_owner=true hidden_matches=true exact_sums=true refusal=true submitted=1 no_replay=true sql=NONE");
    }
}
