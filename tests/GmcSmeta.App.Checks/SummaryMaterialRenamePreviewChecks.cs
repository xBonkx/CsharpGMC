using System.Data;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

using Row = GmcSmeta.App.EstimateView.SummaryRow;

namespace GmcSmeta.App.Checks;

internal static class SummaryMaterialRenamePreviewChecks
{
    internal static void Run()
    {
        const string nonce = "abcdef0123456789abcdef0123456789", oldName = "Монтаж щита", newName = "Коробка";
        var epoch = Guid.NewGuid();
        var owner = new SqlSectionIdentity(12, 14, epoch, "kp", "kp", null, null, null, "", null, null, null, false, true);
        static SqlWriteValue V(object? value) => SqlWriteValue.From(value);
        var native = new SqlEstimateIdentityOriginal.Row(1, 8, null, null, false, V(oldName), V("шт"),
            V(77L), V(2d), V(null), V(null), V(null));
        var original = new SqlEstimateIdentityOriginal(nonce, owner, [native]);
        var command = SqlEstimateIdentityCommand.CreateCostTabRootText(original, 1, "name", newName, Guid.NewGuid(), Guid.NewGuid());

        SqlScopedNumericCell Quantity(long id = 1, long catalog = 77, double amount = 2,
            string unit = "шт", Guid? generation = null, long contract = 12, string form = "kp", long obj = 14)
        {
            using var table = new DataTable();
            object[] values = [generation ?? epoch, 8L, obj, oldName, unit, catalog, "", "КП", "Раздел", form];
            foreach (var value in values) table.Columns.Add("c" + table.Columns.Count, value.GetType());
            table.Rows.Add(values);
            using var reader = table.CreateDataReader();
            reader.Read();
            var identity = new SqlNoteWriteBaseline(reader, contract, id, schema32Fixture: true);
            return new(identity, SqlPositionNumericField.Quantity, V(amount), V(null));
        }
        var quantity = Quantity();
        bool Allowed(SqlEstimateIdentityOriginal doc, SqlScopedNumericCell? q) =>
            SqlServerCostSummary.MatchesSummaryWorkRenameSource(doc, q, 1, 8, oldName, "шт");
        var linked = new SqlEstimateIdentityOriginal(nonce, owner, [native, native with { Id = 2, Parent = 1 }]);
        if (!Allowed(original, quantity) || Allowed(original, null) || Allowed(linked, quantity) ||
            Allowed(new(nonce, owner with { Locked = true }, [native]), quantity) ||
            Allowed(new(nonce, owner, [native with { StageSource = 2 }]), quantity))
            throw new Exception("Work rename requires an unlocked, independent, matching native leaf.");

        var root = new CostSummaryRow(1, 8, oldName, "шт", 2m, "", 4m, 10m, 6m, 8m,
            false, false, false, false, 2m, 5m, 3m, 4m, false, 2m, false, true) { ProcurementIdentityKnown = true };
        var data = new CostSummaryData([(8, "Раздел", false)],
            [root, root with { Id = 2, Name = "Монтаж узла" }, root with { Id = 3, Name = "Ящик", Work = false }], [], [], 24m)
        {
            Origin = new(12, "server", "fixture", "fixture", false),
            DocumentTotals = new(12, "kp", "kp", 0m, 30m, 24m, 54m, 54m, 0m, 3)
        };
        IReadOnlyDictionary<long, CostSummaryRow>? Image(CostSummaryData source, SqlScopedNumericCell? q) =>
            SqlServerCostSummary.PreparedSummaryTextRows(source, command.Intent.Changes, command, workQuantity: q);
        foreach (var stale in new[] { Quantity(2), Quantity(catalog: 78), Quantity(amount: 3), Quantity(unit: "м"),
            Quantity(generation: Guid.NewGuid()), Quantity(contract: 13), Quantity(form: "r4"), Quantity(obj: 16) })
            if (Allowed(original, stale) || Image(data, stale) is not null)
                throw new Exception("Foreign or stale work quantity was used as identity evidence.");
        if (Image(data, null) is not null || Image(data with { Rows = [root, root] }, quantity) is not null ||
            Image(data with { Rows = [root with { NativeProcurementId = 99 }] }, quantity) is not null ||
            Image(data with { Rows = [root with { Kids = true }] }, quantity) is not null ||
            Image(data with { Rows = [root with { ProcurementIdentityKnown = false }] }, quantity) is not null)
            throw new Exception("Incomplete or ambiguous work row acquired a material postimage.");

        var image = Image(data, quantity)!;
        var next = SqlServerCostSummary.OverlaySummaryMoney(data, [image], CostMissingPrice.None, out _, default)!;
        EstimateView.SummaryProjection View(CostSummaryData source, string search)
        {
            var labels = new Dictionary<long, string> { [8] = "Раздел" };
            return EstimateView.BuildSummaryProjection(new(source, new CostSummarySearchIndex(source.Rows, labels), labels,
                null, search, "kp", "name", false, CostMissingPrice.None, new(), new(), new()), default);
        }
        var before = View(data, "монтаж"); var after = View(next, "монтаж");
        var order = SummaryRowSequence.PreviewOrder(before.Rows, after.Rows, out var same);
        if (image[1] != (root with { Name = newName, Work = false }) || !root.Work || root.Name != oldName ||
            next.Amounts != data.Amounts || !ReferenceEquals(next.DocumentTotals, data.DocumentTotals) ||
            before.Shown != 2 || after.Shown != 1 || after.MSell != 10m || after.WSell != 8m ||
            View(next, "").Rows.First(r => r.IsPositionRow).PositionId != 1 ||
            same || order is null || SummaryRowSequence.RetainBurstOwners(before.Rows, order, [1L, 2L], true) != 1 ||
            !before.Rows.Where(r => r.IsPositionRow).All(r => order.Any(p => ReferenceEquals(r, p))))
            throw new Exception("Reverse rename lost the exact order, matching sums, queue owners or original.");
        RunFilteredCompleteGroup();
        MountedReverse(data);
    }

    // Same exact local worker and mounted FIFO used by the ordinary Summary.
    // The test owns a deliberately nonexistent transport and refuses the
    // real prepared command; it does not invent a successful catalog receipt.
    private static void MountedReverse(CostSummaryData data)
    {
        const int contract = 12, obj = 14, system = 8;
        const string oldName = "Монтаж щита", renamed = "Коробка",
            otherName = "Монтаж узла", otherInput = "Монтаж узла новый";
        static void Need(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("#811 mounted: " + detail);
        }
        GridEditInteraction.Install();
        var roots = data.Rows.Select(r => new EstimateRow(RowKind.Position, 1, (int)r.Id, (int)r.Id, false,
            r.Id.ToString(), r.Name, r.Unit, r.Qty, r.UPrice, r.MSell, r.UCost, false, "")
            { SystemId = (int)r.SystemId, WorkPrice = r.UWsell }).ToArray();
        var doc = new EstimateDocument(contract, "КП", "КП", "", "", "kp", 0m, false, false, "", 1,
            roots.Length, roots, roots, data.DocumentTotals!)
            { RoundRows = true, SmrMode = "sum", Statistics = new(30m, 24m, 0m) };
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
                V((long)r.Id + 100), V(2d), V(null), V(null), V(null))).ToArray()) { EstimateCells = true };
        var panel = EstimateView.EnsureSummaryView((Border)page.FindName("SummaryPanel"), page);
        h.Set("_estimate", null);
        page.RetentionCostMode("summary");
        h.WaitMountedCostGrid(panel.SummaryGrid);
        h.Set("_estimate", doc);
        var grid = panel.SummaryGrid;
        var numbers = new Dictionary<(long,string), SqlScopedNumericCell>();
        foreach (var r in roots)
            foreach (var (field, val) in new (string,double?)[] {
                ("qty",2d), ("price",5d), ("purchase_price",2d), ("work_price",4d), ("area_manual",null) })
                numbers.Add((r.Id, field), ScopedEnterHarness.Number(h.Cursor, contract, obj, r, field, val, form:"kp"));
        Need(SqlServerCostSummary.MatchesSummaryWorkRenameSource(native, numbers[(1,"qty")], 1, system, oldName, "шт") &&
            SqlServerCostSummary.MatchesSummaryWorkRenameSource(native, numbers[(2,"qty")], 2, system, otherName, "шт"),
            "native quantity and identity witness do not match the two work roots");
        var factory = typeof(EstimateView).GetNestedType("ScopedCells", BindingFlags.NonPublic)!
            .GetConstructors(flags).Single(c => c.GetParameters().Length == 3);
        var cells = factory.Invoke([new Dictionary<long,SqlNoteWriteBaseline>(), numbers,
            new Dictionary<(long,string),SqlNoteWriteBaseline>()]);
        h.Set("_scopedCells", cells);
        h.Set("_scopedSummaryNumbers", cells);
        h.Set("_scopedEstimateIdentity", native);
        h.Set("_scopedIdentityCursor", h.Cursor);
        h.Set("_scopedStructureIdentity", owner);
        h.Set("_scopedSummarySuppliers", roots.ToDictionary(r => (long)r.Id, r =>
            new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null, system, obj, r.Name, r.Unit, "kp", (long)r.Id + 100)));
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
        panel.SummarySearch.Text = "монтаж";
        ScopedEnterHarness.Wait(() => (string?)h.Get("_summarySort") == "name" &&
            Positions().SequenceEqual([2L,1L]) && ConfirmedNote() && Tiles(8m,20m,12m,16m),
            "#811 actual sorted work filter");
        var source = grid.ItemsSource;
        var a = Rows().Single(r => r.PositionId == 1);
        var b = Rows().Single(r => r.PositionId == 2);
        var column = grid.Columns.Single(c => c.SortMemberPath == "name");
        Need(source is not null && a.IsWork && b.IsWork && ReferenceEquals(h.Get("_costSummaryData"), data) &&
            h.Submitted.Length == 0, "sorted opening does not own the original two work rows");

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
            ScopedEnterHarness.Wait(() => !GridEditInteraction.HasLayoutBlockingEdit(grid), "#811 retire actual Enter editor");
        }
        bool PendingFrame() => ReferenceEquals(grid.ItemsSource, source) &&
            Rows().Count(r => r.Kind == "pending") == 1 && Rows().Length >= 3 &&
            Rows()[^3].Kind == "pending" && ReferenceEquals(Rows()[^2], a) && Rows()[^1].IsTotalRow &&
            ReferenceEquals(Rows().SingleOrDefault(r => r.IsPositionRow && r.PositionId == 2), b) &&
            Positions().SequenceEqual([2L,1L]) &&
            Rows().Where(r => r.IsSystemHeader).ToArray() is [var header] && header.MemberIds.SequenceEqual([2L]) &&
            PendingNote() && Tiles(4m,10m,6m,8m);
        EnterName(a, renamed);
        ScopedEnterHarness.Wait(() => h.Submitted.Length == 1 && a.PreviewIdentityName == renamed && PendingFrame(),
            "#811 actual reverse rename, active filter and pinned owner");
        var first = h.Submitted.Single();
        Need(first.Adapter is SqlEstimateIdentityCommand { IsCostTabRootText: true } &&
            first.Intent.Changes is [{ Target.Id: 1, Target.Field: "name" } change] &&
            Equals(change.Expected.Value, oldName) && Equals(change.Desired.Value, renamed) &&
            first.Intent.ClientSessionId == h.Session && first.Intent.ProtocolEpoch == h.Cursor.ProtocolEpoch,
            "first native command targets another work identity");
        // Verify the same production classification function against the
        // actual admitted command and its witnessed quantity, not a second
        // invented edit or a replacement of the confirmed mounted row.
        var image = SqlServerCostSummary.PreparedSummaryTextRows(data, first.Intent.Changes,
            (SqlEstimateIdentityCommand)first.Adapter, workQuantity:numbers[(1,"qty")]);
        var old = data.Rows.Single(r => r.Id == 1);
        Need(image is { Count: 1 } && image.TryGetValue(1, out var material) &&
            material == (old with { Name = renamed, Work = false }) && old.Work && old.Name == oldName &&
            data.Rows.Single(r => r.Id == 1) == old && ReferenceEquals(data.DocumentTotals, doc.Totals),
            "actual native command did not classify exactly its original work row as a material");
        Console.WriteLine("#811_MOUNTED_PENDING full_matches=1 visible=2 sorted_owner=true exact_qty_catalog=true reverse_role=true money=true");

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
                Console.WriteLine($"#811_NEXT_OWNER burst={sameBurst} accepted={accepted.Length} first_ref={firstRef} typed={typed} target={target} before={before} desired={desired} session={session} epoch={cursor} submitted={h.Submitted.Length} preview={preview} shape={shape} failures={failureCount} positions={string.Join(",", Positions())} pending={Rows().Count(r => r.Kind == "pending")} note={panel.SummaryNote.Text}");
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
            "#811 bounded next exact typed FIFO and latest projection");
        Need(ExactNext(report:true),
            "next real typed input did not own exactly its separate work while the first command was held");

        h.RejectNext(false);
        var ledger = (CellEditRecoveryLedger)h.Get("_cellRecovery")!;
        ScopedEnterHarness.Wait(() => h.Get("_scopedWritePending") is false &&
            h.Submitted.Length == 1 && ledger.Count == 2 && !Rows().Any(r => r.Kind == "pending") &&
            Positions().SequenceEqual([2L,1L]) && ConfirmedNote() && Tiles(8m,20m,12m,16m),
            "#811 actual refusal restored the sorted work filter without dispatching B");
        var failures = ledger.Snapshot();
        Need(failures.Length == 2 && failures.All(f => !f.UnknownCommit && f.Edit.Field == "name") &&
            failures[0].Edit.PositionIds.SequenceEqual([1L]) && failures[0].Edit.Input == renamed &&
            failures[1].Edit.PositionIds.SequenceEqual([2L]) && failures[1].Edit.Input == otherInput &&
            a.PreviewIdentityName == oldName && b.PreviewIdentityName == otherName && a.IsWork && b.IsWork &&
            ReferenceEquals(grid.ItemsSource, source) && ReferenceEquals(Rows().Single(r => r.PositionId == 1), a) &&
            ReferenceEquals(Rows().Single(r => r.PositionId == 2), b) &&
            ReferenceEquals(h.Get("_costSummaryData"), data) && data.Rows.Single(r => r.Id == 1) == old,
            "refused reverse classification or queued text remained confirmed or replayed");
        ledger.Acknowledge(failures); // Only this synthetic fixture's captured recovery.
        Console.WriteLine("PASS #811 MOUNTED_WORK_TO_MATERIAL exact_qty_identity=true sorted_filter=true reverse_role=true next_typed_owner=true refusal=true submitted=1 no_replay=true sql=NONE");
    }

    private static void RunFilteredCompleteGroup()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var owner = new SqlSectionIdentity(12, 14, Guid.NewGuid(), "kp", "kp", null, null, null, "", null, null, null, false, true);
        static SqlWriteValue V(object? value) => SqlWriteValue.From(value);
        var root = new SqlEstimateIdentityOriginal.Row(1, 8, null, null, false, V("Кран"), V("шт"),
            V(77L), V(2d), V(null), V(null), V(null));
        var native = new[]{root, root with {Id=2,System=9}, root with {Id=3,System=10},
            root with {Id=4,Name=V("Отвод"),Catalog=V(78L)}, root with {Id=5,Unit=V("м"),Catalog=V(79L)}};
        var original = new SqlEstimateIdentityOriginal(nonce,owner,native);
        CostSummaryRow Display(SqlEstimateIdentityOriginal.Row row) => new(row.Id,row.System,(string)row.Name.Value!,
            (string)row.Unit.Value!,2m,"",4m,10m,2m,6m,false,false,false,false,2m,5m,1m,3m,false,2m,false,false)
            {ProcurementIdentityKnown=true};
        var data=new CostSummaryData([(8,"Первая",false),(9,"Вторая",false),(10,"Третья",false)],
            native.Select(Display).ToArray(),[],[],0m) {Origin=new(12,"server","fixture","fixture",false)};
        var labels=new Dictionary<long,string>{{8,"Первая"},{9,"Вторая"},{10,"Третья"}};
        EstimateView.SummaryProjection View(CostSummaryData source,string query,HashSet<long>? systems=null,string sort="name") =>
            EstimateView.BuildSummaryProjection(new(source,new CostSummarySearchIndex(source.Rows,labels),labels,systems,
                query,"same",sort,false,CostMissingPrice.None,new(),new(),new()),default);
        EstimateView.SummaryRow Group(EstimateView.SummaryProjection view) =>
            view.Rows.Single(row=>row.IsMerged && row.Name=="Кран" && row.Unit=="шт");
        foreach(var sort in new[]{"name","sell"})
        {
            var filtered=View(data,"кран",sort:sort);
            var complete=Group(filtered);
            var partial=Group(View(data,"кран",new(){8,9},sort));
            if(!filtered.Filtered || filtered.Shown!=4 || !complete.MemberIds.Order().SequenceEqual(new long[]{1,2,3}) ||
                !partial.MemberIds.Order().SequenceEqual(new long[]{1,2}) ||
                !SqlEstimateIdentityCommand.SupportsSummaryGroupText(original,data,complete.MemberIds,complete.Name,complete.Unit,"name") ||
                SqlEstimateIdentityCommand.SupportsSummaryGroupText(original,data,partial.MemberIds,partial.Name,partial.Unit,"name"))
                throw new Exception("A filtered complete group lost its exact native member proof or a partial group acquired it.");
            foreach(var (field,value) in new[]{("name","Отвод"),("unit","м")})
            {
                var command=SqlEstimateIdentityCommand.CreateSummaryGroupText(original,data,complete.MemberIds,
                    complete.Name,complete.Unit,field,value,Guid.NewGuid(),Guid.NewGuid());
                var image=SqlServerCostSummary.PreparedSummaryTextRows(data,command.Intent.Changes,command)!;
                var next=SqlServerCostSummary.OverlaySummaryMoney(data,[image],CostMissingPrice.None,out _,default)!;
                var after=View(next,"кран",sort:sort);
                var actual=field=="name" ? View(next,"").Rows.Single(row=>row.IsMerged && row.Name=="Отвод") :
                    after.Rows.Single(row=>row.IsMerged && row.Name=="Кран" && row.Unit=="м");
                var expected=field=="name"?new long[]{1,2,3,4}:new long[]{1,2,3,5};
                if(!command.Intent.Changes.Select(c=>c.Target.Id).Order().SequenceEqual(new long[]{1,2,3}) ||
                    !image.Keys.Order().SequenceEqual(new long[]{1,2,3}) || !actual.MemberIds.Order().SequenceEqual(expected) ||
                    after.Shown!=(field=="name"?1:4) || !ReferenceEquals(next.Rows[3],data.Rows[3]) ||
                    !ReferenceEquals(next.Rows[4],data.Rows[4]) || View(data,"").Amounts!=View(next,"").Amounts)
                    throw new Exception("Filtered group identity did not reproject exact peers, search membership or native amounts.");
            }
        }
    }

}
