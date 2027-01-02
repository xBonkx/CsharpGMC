using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App.Checks;

internal static class SummaryWorkRenamePreviewChecks
{
    internal static void Run()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var owner = new SqlSectionIdentity(12, 14, Guid.NewGuid(), "kp", "kp", null, null, null,
            "", null, null, null, false, true);
        static SqlWriteValue V(object? v) => SqlWriteValue.From(v);
        var native = new SqlEstimateIdentityOriginal.Row(1, 8, null, null, false, V("Труба Б"), V("м"),
            V(77L), V(2d), V(null), V(null), V(null));
        var original = new SqlEstimateIdentityOriginal(nonce, owner, [native, native with { Id = 2, Name = V("Труба А") }]);
        var first = SqlEstimateIdentityCommand.CreateCostTabRootText(original, 1, "name", " Монтаж трубы ", Guid.NewGuid(), Guid.NewGuid());
        var second = SqlEstimateIdentityCommand.CreateCostTabRootText(original, 2, "name", "Труба Я", Guid.NewGuid(), first.Intent.ClientSessionId);
        var witness = new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, 8, 14, "Труба Б", "м", "kp", 77);
        var row = new CostSummaryRow(1, 8, "Труба Б", "м", 2m, "", 4m, 10m, 2m, 6m,
            false, false, false, false, 2m, 5m, 1m, 3m, false, 2m, false, false) { ProcurementIdentityKnown = true };
        var data = new CostSummaryData([(8, "Раздел", false)],
            [row, row with { Id = 2, Name = "Труба А" }, row with { Id = 3, Name = "Кран" }], [], [], 18m)
        {
            Origin = new(12, "server", "fixture", "fixture", false),
            DocumentTotals = new(12, "kp", "kp", 0m, 30m, 18m, 48m, 48m, 0m, 3)
        };
        var changes = first.Intent.Changes;
        var image = SqlServerCostSummary.PreparedSummaryTextRows(data, changes, first, witness)!;
        var independent = SqlServerCostSummary.PreparedSummaryTextRows(data, second.Intent.Changes)!;
        var projected = SqlServerCostSummary.OverlaySummaryMoney(data, [image, independent], CostMissingPrice.None, out _, default)!;
        if (image[1] != (row with { Name = "Монтаж трубы", Work = true }) || data.Rows[0] != row ||
            !ReferenceEquals(data.DocumentTotals, projected.DocumentTotals) || projected.Amounts != data.Amounts)
            throw new Exception("Work rename reclassified money, lost a native field or changed the confirmed source.");

        EstimateView.SummaryProjection View(CostSummaryData snapshot, string search)
        {
            var labels = new Dictionary<long, string> { [8] = "Раздел" };
            return EstimateView.BuildSummaryProjection(new(snapshot, new CostSummarySearchIndex(snapshot.Rows, labels), labels,
                null, search, "kp", "name", false, CostMissingPrice.None, new(), new(), new()), default);
        }
        var sorted = View(projected, "").Rows.Where(r => r.IsPositionRow).Select(r => r.PositionId);
        var before = View(data, "труба");
        var after = View(projected, "труба");
        var layout = SummaryRowSequence.PreviewOrder(before.Rows, after.Rows, out var same);
        if (!sorted.SequenceEqual(new long[] {3, 1, 2}) || same || layout is null || before.Shown != 2 || after.Shown != 1 ||
            after.MSell != 10m || after.WSell != 6m || View(projected, "монтаж").Shown != 1 ||
            SummaryRowSequence.RetainBurstOwners(before.Rows, layout, [1L, 2L], true) != 1 ||
            !before.Rows.Where(r => r.IsPositionRow).All(ownerRow => layout.Any(r => ReferenceEquals(r, ownerRow))) ||
            !layout[^2].IsPositionRow || layout[^2].Name != row.Name || layout.Count(r => r.IsPositionRow) != 2)
            throw new Exception("Work rename lost order, independent FIFO owner or the exact filtered count/amounts.");

        foreach (var opaque in new[] { data with { Rows = [row, row] }, data with { Rows = [row with { FactPrice = 0m }] },
            data with { Rows = [row with { Kids = true }] }, data with { Rows = [row with { NativeProcurementId = 4 }] },
            data with { Rows = [row with { ProcurementIdentityKnown = false }] }, data with { DocumentTotals = null },
            data with { Origin = data.Origin! with { ContractId = 13 } } })
            if (SqlServerCostSummary.PreparedSummaryTextRows(opaque, changes, first, witness) is not null)
                throw new Exception("Incomplete Summary source supplied a work-transition postimage.");
        if (SqlServerCostSummary.PreparedSummaryTextRows(data, changes) is not null ||
            SqlServerCostSummary.PreparedSummaryTextRows(data, changes, second, witness) is not null ||
            SqlServerCostSummary.PreparedSummaryTextRows(data, changes, first, witness with { CatalogId = 78 }) is not null ||
            SqlServerCostSummary.PreparedSummaryTextRows(data, changes, first, witness with { SystemId = 9 }) is not null ||
            SqlServerCostSummary.PreparedSummaryTextRows(data, changes, first, witness with { Unit = "шт" }) is not null)
            throw new Exception("Opaque, unrelated or stale identity acquired a work-transition preview.");
        MountedForward(data, changeFilter:false);
        MountedForward(data, changeFilter:true);
    }

    // Same exact local worker and mounted FIFO used by the ordinary Summary.
    // The test owns a deliberately nonexistent transport and refuses the
    // real prepared command; it does not invent a successful catalog receipt.
    private static void MountedForward(CostSummaryData data, bool changeFilter)
    {
        const int contract = 12, obj = 14, system = 8;
        const string oldName = "Труба Б", renamed = "Монтаж трубы",
            otherName = "Труба А", otherInput = "Труба А новая";
        static void Need(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("#805 mounted: " + detail);
        }
        GridEditInteraction.Install();
        var roots = data.Rows.Select(r => new EstimateRow(RowKind.Position, 1, (int)r.Id, (int)r.Id, false,
            r.Id.ToString(), r.Name, r.Unit, r.Qty, r.UPrice, r.MSell, r.UCost, false, "")
            { SystemId = (int)r.SystemId, WorkPrice = r.UWsell }).ToArray();
        var doc = new EstimateDocument(contract, "КП", "КП", "", "", "kp", 0m, false, false, "", 1,
            roots.Length, roots, roots, data.DocumentTotals!)
            { RoundRows = true, SmrMode = "sum", Statistics = new(30m, 18m, 0m) };
        using var h = new ScopedEnterHarness(doc);
        var page = h.Page;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        object? Call(string method, params object?[] args) =>
            typeof(EstimateView).GetMethod(method, flags)!.Invoke(page, args);
        object? Member(object value, string name) =>
            value.GetType().GetField(name, flags)?.GetValue(value) ?? value.GetType().GetProperty(name, flags)?.GetValue(value);
        static SqlWriteValue V(object? v) => SqlWriteValue.From(v);
        var owner = new SqlSectionIdentity(contract, obj, h.Cursor.ProtocolEpoch, "kp", "kp", null,
            null, null, "", null, null, null, false, true);
        var native = new SqlEstimateIdentityOriginal(h.Nonce, owner, roots.Select(r =>
            new SqlEstimateIdentityOriginal.Row(r.Id, system, null, null, false, V(r.Name), V(r.Unit),
                V((long)r.Id + 100), V((double)r.Qty), V(null), V(null), V(null))).ToArray()) { EstimateCells = true };
        var panel = EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"), page);
        h.Set("_estimate", null);
        page.RetentionCostMode("summary");
        h.WaitMountedCostGrid(panel.SummaryGrid);
        h.Set("_estimate", doc);
        var grid = panel.SummaryGrid;
        var numbers = new Dictionary<(long,string), SqlScopedNumericCell>();
        foreach (var r in roots)
            foreach (var (field, val) in new (string,double?)[] {
                ("qty",(double)r.Qty), ("price",(double)r.Price), ("purchase_price",(double?)data.Rows.Single(x => x.Id == r.Id).UCost), ("work_price",(double?)r.WorkPrice), ("area_manual",null) })
                numbers.Add((r.Id, field), ScopedEnterHarness.Number(h.Cursor, contract, obj, r, field, val, form:"kp"));
        var factory = typeof(EstimateView).GetNestedType("ScopedCells", BindingFlags.NonPublic)!
            .GetConstructors(flags).Single(c => c.GetParameters().Length == 3);
        var cells = factory.Invoke([new Dictionary<long,SqlNoteWriteBaseline>(), numbers,
            new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        h.Set("_scopedCells", cells);
        h.Set("_scopedSummaryNumbers", cells);
        h.Set("_scopedEstimateIdentity", native);
        h.Set("_scopedIdentityCursor", h.Cursor);
        h.Set("_scopedStructureIdentity", owner);
        var suppliers = roots.ToDictionary(r => (long)r.Id, r =>
            new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, system, obj, r.Name, r.Unit, "kp", (long)r.Id + 100));
        h.Set("_scopedSummarySuppliers", suppliers);
        Need(roots.All(r => suppliers[r.Id] is { IsProcurementAbsent:true, NativeInvoiceFact:null,
                SupplierId:null, SupplierName:null, Source:"", Form:"kp" } vacant &&
            vacant.CatalogId == (long)r.Id + 100 && vacant.ObjectId == obj && vacant.SystemId == system &&
            vacant.PositionName == r.Name && vacant.Unit == r.Unit &&
            data.Rows.Single(x => x.Id == r.Id) is { ProcurementIdentityKnown:true,
                NativeProcurementId:null, Fact:false, Kids:false, Work:false } &&
            numbers[(r.Id,"qty")].Value.Value is double q && q == (double)r.Qty),
            "native quantity and vacant procurement witnesses must agree with the material roots");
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
        long[] Positions() => Rows().Where(r => r.IsPositionRow).Select(r => r.PositionId).ToArray();
        bool Tiles(decimal mc, decimal ms, decimal wc, decimal ws) =>
            panel.SummaryTileMatValue.Text == Money.Format(ms) &&
            panel.SummaryTileWorkValue.Text == Money.Format(ws) &&
            panel.SummaryTileCostValue.Text == Money.Format(mc + wc) &&
            panel.SummaryTileSellValue.Text == Money.Format(ms + ws);
        bool ConfirmedNote() => panel.SummaryNote.Text ==
            "Показано по фильтру: 2 поз. из 3; транспорт и прочие затраты не входят.";
        bool PendingNote() => panel.SummaryNote.Text ==
            "Под фильтр подходит: 1 поз. из 3; сейчас в таблице: 2.";
        CostTabToolbarChecks.Choose(panel.SummarySortButton, "По названию");
        panel.SummarySearch.Text = "труба";
        ScopedEnterHarness.Wait(() => (string?)h.Get("_summarySort") == "name" &&
            Positions().SequenceEqual([2L,1L]) && ConfirmedNote() && Tiles(8m,20m,4m,12m),
            "#805 actual sorted material filter");
        var source = grid.ItemsSource;
        var a = Rows().Single(r => r.PositionId == 1);
        var b = Rows().Single(r => r.PositionId == 2);
        var column = grid.Columns.Single(c => c.SortMemberPath == "name");
        Need(source is not null && !a.IsWork && !b.IsWork && ReferenceEquals(h.Get("_costSummaryData"), data) &&
            h.Submitted.Length == 0, "sorted opening does not own the original two material rows");

        void EnterName(Row row, string input)
        {
            grid.ScrollIntoView(row, column);
            h.Window.UpdateLayout();
            Need(ScopedEnterHarness.VisibleCell(grid, row, column) is not null, "exact name cell not physically visible");
            var editor = ScopedEnterHarness.Begin(grid, row, column);
            Need(editor is not null && ReferenceEquals(grid.CurrentCell.Item, row) &&
                ReferenceEquals(grid.CurrentCell.Column, column), "actual typed name editor refused");
            editor!.Text = input;
            ScopedEnterHarness.Enter(grid);
            h.Window.UpdateLayout();
            ScopedEnterHarness.Wait(() => !GridEditInteraction.HasLayoutBlockingEdit(grid), "#805 retire actual Enter editor");
        }
        bool PendingFrame() => ReferenceEquals(grid.ItemsSource, source) &&
            Rows().Count(r => r.Kind == "pending") == 1 && Rows().Length >= 3 &&
            Rows()[^3].Kind == "pending" && ReferenceEquals(Rows()[^2], a) && Rows()[^1].IsTotalRow &&
            ReferenceEquals(Rows().SingleOrDefault(r => r.IsPositionRow && r.PositionId == 2), b) &&
            Positions().SequenceEqual([2L,1L]) &&
            Rows().Where(r => r.IsSystemHeader).ToArray() is [var header] && header.MemberIds.SequenceEqual([2L]) &&
            PendingNote() && Tiles(4m,10m,2m,6m);
        EnterName(a, renamed);
        ScopedEnterHarness.Wait(() => h.Submitted.Length == 1 && a.PreviewIdentityName == renamed && PendingFrame(),
            "#805 actual forward rename, active filter and pinned owner");
        var first = h.Submitted.Single();
        Need(first.Adapter is SqlEstimateIdentityCommand { IsCostTabRootText: true } &&
            first.Intent.Changes is [{ Target.Id: 1, Target.Field: "name" } change] &&
            Equals(change.Expected.Value, oldName) && Equals(change.Desired.Value, renamed) &&
            first.Intent.ClientSessionId == h.Session && first.Intent.ProtocolEpoch == h.Cursor.ProtocolEpoch,
            "first native command targets another material identity");
        // Verify the same production classification function against the
        // actual admitted command and its vacant supplier witness, not a second
        // invented edit or a replacement of the confirmed mounted row.
        var image = SqlServerCostSummary.PreparedSummaryTextRows(data, first.Intent.Changes,
            (SqlEstimateIdentityCommand)first.Adapter, vacant:suppliers[1]);
        var old = data.Rows.Single(r => r.Id == 1);
        Need(image is { Count: 1 } && image.TryGetValue(1, out var work) &&
            work == (old with { Name = renamed, Work = true }) && !old.Work && old.Name == oldName &&
            data.Rows.Single(r => r.Id == 1) == old && ReferenceEquals(data.DocumentTotals, doc.Totals),
            "actual native command did not classify exactly its original material row as work");
        Console.WriteLine("#805_MOUNTED_PENDING full_matches=1 visible=2 sorted_owner=true exact_qty_catalog_vacant=true forward_role=true money=true");

        EnterName(b, otherInput);
        var burst = h.Get("_scopedCellBurst");
        Need(burst is not null, "next independent input lost the owned FIFO");
        bool ExactNext(bool report = false)
        {
            var accepted = ((System.Collections.IEnumerable)Member(burst!, "Accepted")!).Cast<object>().ToArray();
            var firstAccepted = accepted.Length > 0 ? Member(accepted[0], "Command") as SqlWritePreparedCommand : null;
            var next = accepted.Length > 1 ? Member(accepted[1], "Command") as SqlWritePreparedCommand : null;
            bool sameBurst = ReferenceEquals(h.Get("_scopedCellBurst"), burst);
            bool firstRef = ReferenceEquals(firstAccepted, first);
            bool typed = next?.Adapter is SqlEstimateIdentityCommand { IsCostTabRootText: true };
            bool target = next?.Intent.Changes is [{ Target.Id: 2, Target.Field: "name" }];
            bool before = next?.Intent.Changes is [var prior] && Equals(prior.Expected.Value, otherName);
            bool desired = next?.Intent.Changes is [var change] && Equals(change.Desired.Value, otherInput);
            bool session = next?.Intent.ClientSessionId == h.Session;
            bool cursor = next?.Intent.ProtocolEpoch == h.Cursor.ProtocolEpoch;
            bool dispatched = h.Submitted.Length == 1;
            bool preview = b.PreviewIdentityName == otherInput;
            bool shape = PendingFrame();
            int failureCount = ((CellEditRecoveryLedger)h.Get("_cellRecovery")!).Count;
            if (report)
                Console.WriteLine($"#805_NEXT_OWNER burst={sameBurst} accepted={accepted.Length} first_ref={firstRef} typed={typed} target={target} before={before} desired={desired} session={session} epoch={cursor} submitted={h.Submitted.Length} preview={preview} shape={shape} failures={failureCount} positions={string.Join(",", Positions())} pending={Rows().Count(r => r.Kind == "pending")} note={panel.SummaryNote.Text}");
            return sameBurst && accepted.Length == 2 && firstRef && typed && target && before && desired &&
                session && cursor && dispatched && preview && shape && failureCount == 0;
        }
        // Enter retires its editor before the next detached Summary worker
        // necessarily publishes the newest frame. Require all exact typed
        // FIFO and mounted projection witnesses together; never advance A
        // or infer success from the typed text while this worker settles.
        _ = ExactNext(report:true);
        var nextDeadline = System.Diagnostics.Stopwatch.StartNew();
        Program.PumpUntil(() => ExactNext() || nextDeadline.Elapsed >= TimeSpan.FromSeconds(8),
            "#805 bounded next exact typed FIFO and latest projection");
        Need(ExactNext(report:true),
            "next real typed input did not own exactly its separate material while the first command was held");

        // A real search change revokes the old projection ticket. Its two
        // typed commands still belong to their original FIFO, not to the
        // unrelated "Кран" row and not to a newly published projection.
        if (changeFilter)
        {
            panel.SummarySearch.Text = "кран";
            ScopedEnterHarness.Wait(() => Positions().SequenceEqual([3L]) &&
                panel.SummaryNote.Text == "Показано по фильтру: 1 поз. из 3; транспорт и прочие затраты не входят." &&
                Tiles(4m,10m,2m,6m) && !Rows().Any(r => r.Kind == "pending"),
                "#805 actual unrelated filter replaces old pending projection");
            var changedSource = grid.ItemsSource;
            var c = Rows().Single(r => r.PositionId == 3);
            Need(!ReferenceEquals(changedSource, source) && c.PreviewIdentityName == "Кран" &&
                !c.IsWork && h.Submitted.Length == 1 && ReferenceEquals(h.Submitted[0], first),
                "context switch adopted an old owner or replayed a command");
            h.RejectNext(false);
            var changedLedger = (CellEditRecoveryLedger)h.Get("_cellRecovery")!;
            ScopedEnterHarness.Wait(() => h.Get("_scopedWritePending") is false &&
                changedLedger.Count == 2, "#805 collect refusal in changed context");
            var changedFailures = changedLedger.Snapshot();
            Need(changedFailures.Length == 2 && changedFailures.All(f => !f.UnknownCommit && f.Edit.Field == "name") &&
                changedFailures[0].Edit.PositionIds.SequenceEqual([1L]) && changedFailures[0].Edit.Input == renamed &&
                changedFailures[1].Edit.PositionIds.SequenceEqual([2L]) && changedFailures[1].Edit.Input == otherInput &&
                Positions().SequenceEqual([3L]) && ReferenceEquals(grid.ItemsSource, changedSource) &&
                ReferenceEquals(Rows().Single(r => r.PositionId == 3), c) && c.PreviewIdentityName == "Кран" &&
                !Rows().Any(r => r.Kind == "pending") && Tiles(4m,10m,2m,6m) &&
                ReferenceEquals(h.Get("_costSummaryData"), data) && h.Submitted.Length == 1,
                "old rejected worker repainted an unrelated search context or lost native recovery");
            panel.SummarySearch.Text = "труба";
            ScopedEnterHarness.Wait(() => Positions().SequenceEqual([2L,1L]) && ConfirmedNote() &&
                Tiles(8m,20m,4m,12m) && !Rows().Any(r => r.Kind == "pending"),
                "#805 return to old material filter without stale preview");
            Need(Rows().Single(r => r.PositionId == 1).PreviewIdentityName == oldName &&
                Rows().Single(r => r.PositionId == 2).PreviewIdentityName == otherName &&
                Rows().Where(r => r.IsPositionRow).All(r => !r.IsWork) && h.Submitted.Length == 1 &&
                ReferenceEquals(h.Get("_costSummaryData"), data),
                "context return resurrected the failed work classification or queued text");
            changedLedger.Acknowledge(changedFailures);
            Console.WriteLine("PASS #805 CONTEXT_CHANGE actual_filter=true old_owner_refusal=true unrelated_row_unchanged=true return_original=true no_replay=true sql=NONE");
            return;
        }
        h.RejectNext(false);
        var ledger = (CellEditRecoveryLedger)h.Get("_cellRecovery")!;
        ScopedEnterHarness.Wait(() => h.Get("_scopedWritePending") is false &&
            h.Submitted.Length == 1 && ledger.Count == 2 && !Rows().Any(r => r.Kind == "pending") &&
            Positions().SequenceEqual([2L,1L]) && ConfirmedNote() && Tiles(8m,20m,4m,12m),
            "#805 actual refusal restored the sorted material filter without dispatching B");
        var failures = ledger.Snapshot();
        Need(failures.Length == 2 && failures.All(f => !f.UnknownCommit && f.Edit.Field == "name") &&
            failures[0].Edit.PositionIds.SequenceEqual([1L]) && failures[0].Edit.Input == renamed &&
            failures[1].Edit.PositionIds.SequenceEqual([2L]) && failures[1].Edit.Input == otherInput &&
            a.PreviewIdentityName == oldName && b.PreviewIdentityName == otherName && !a.IsWork && !b.IsWork &&
            ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(Rows().Single(r => r.PositionId == 1), a) &&
            ReferenceEquals(Rows().Single(r => r.PositionId == 2), b) &&
            ReferenceEquals(h.Get("_costSummaryData"), data) && data.Rows.Single(r => r.Id == 1) == old,
            "refused forward classification or queued text remained confirmed or replayed");
        ledger.Acknowledge(failures); // Only this synthetic fixture's captured recovery.
        Console.WriteLine("PASS #805 MOUNTED_MATERIAL_TO_WORK exact_qty_catalog_vacant=true sorted_filter=true forward_role=true next_typed_owner=true refusal=true submitted=1 no_replay=true sql=NONE");
    }

}
