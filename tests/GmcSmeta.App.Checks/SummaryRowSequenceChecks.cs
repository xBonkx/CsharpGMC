using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App.Checks;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Row = GmcSmeta.App.EstimateView.SummaryRow;

internal static class SummaryRowSequenceChecks
{
    internal static void CheckPendingOrder()
    {
        SummaryPinnedOwnerChecks.Run();
        var a = new Row { PositionId = 1, MemberIds = [1], CostUnitRaw = "7.125" };
        var b = new Row { PositionId = 2, MemberIds = [2] };
        var group = new Row { Kind = "system", SystemId = 4, MemberIds = [1, 2] };
        var total = new Row { Kind = "total", Name = "ИТОГО" };
        Row[] original = [group, a, b, total];
        Row[] sorted = [group with { MemberIds = [2, 1] }, b with { }, a with { CostUnitRaw = "999" }, total with { }];
        var preview = SummaryRowSequence.PreviewOrder(original, sorted, out var same);
        Require(same && preview is not null && ReferenceEquals(preview[0], group) && ReferenceEquals(preview[1], b) &&
            ReferenceEquals(preview[2], a) && ReferenceEquals(preview[3], total) && a.CostUnitRaw == "7.125" &&
            group.MemberIds.SequenceEqual(new long[] {1, 2}), "A pending sort must preserve owners, raw amount and group order.");
        var entered = new Row { PositionId = 3, MemberIds = [3] };
        var newGroup = group with { MemberIds = [2, 3] };
        preview = SummaryRowSequence.PreviewOrder(original, [newGroup, b, entered, total], out same);
        Require(!same && preview is not null && ReferenceEquals(preview[0], newGroup) && ReferenceEquals(preview[1], b) &&
            ReferenceEquals(preview[2], entered) && !preview.Contains(a), "Changed filter/group is a read-only shape.");
        Require(SummaryRowSequence.PreviewOrder(original, [group, b, b, total], out _) is null &&
            SummaryRowSequence.PreviewOrder([group, a, a, total], sorted, out _) is null,
            "Ambiguous owners must not enter a provisional layout.");
    }

    private static void CheckRawLeafLabels()
    {
        const double low=2.67499951d,high=2.67500049d;
        var a=new CostSummaryRow(1,3,"A","pc",1m,"",0m,2.68m,0m,0m,false,false,true,true,
            null,GmcSmeta.Core.Money.FromDouble(low),null,null,false,null,false,false){ProcurementIdentityKnown=true};
        var b=a with {Id=2,Name="B"};
        var data=new CostSummaryData([(3L,"System",false)],[a,b],[],[],0m) {
            DocumentTotals=new(12,"kp","kp",0m,5.35m,0m,5.35m,5.35m,0m,2) };
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),7,1,1);
        OrdinarySaleEvidence Proof(long id,double price)=>OrdinarySaleEvidence.Capture(12,3,id,false,1d,price)!;
        var lowA=Proof(1,low);var lowB=Proof(2,low);var highA=Proof(1,high);
        var publication=new OrdinarySalePublication<CostSummaryRow>(data,cursor,[(a,lowA),(b,lowB)]);
        var labels=SummarySystemSelection.Labels(data.Systems.Select(s=>(s.Id,s.Label)),data.SystemParents);
        EstimateView.SummaryProjectionInput Input(CostSummaryData image,EstimateView.SummaryRawProjection raw)=>
            new(image,new CostSummarySearchIndex(image.Rows,labels),labels,null,"","kp","kp",false,
                CostMissingPrice.None,new(),new(),new(),RawSales:raw);
        var input=Input(data,new(data,data,cursor,publication));
        var first=EstimateView.BuildSummaryProjection(input,default);
        string Text(decimal amount)=>GmcSmeta.Core.Money.Format(amount);
        Row Leaf(EstimateView.SummaryProjection frame,long id)=>frame.Rows.Single(r=>r.IsPositionRow && r.PositionId==id);
        Require(Leaf(first,1).MSellText==Text(2.67m) && Leaf(first,1).TotalSellText==Text(2.67m) &&
            Leaf(first,2).MSellText==Text(2.67m) && first.MSell==5.36m && data.DocumentTotals.Materials==5.35m,
            "Raw leaf cents must never replace canonical group/contract money.");
        var after=a with { UPrice=GmcSmeta.Core.Money.FromDouble(high) };
        Require(a.UPrice==after.UPrice,"Reviewed raw pair must collapse to the same displayed price.");
        var next=data with {Rows=[after,b]};
        var terminal=new SqlWriteFeedCursor(cursor.ProtocolEpoch,8,1,1);
        var confirmed=new OrdinarySalePublication<CostSummaryRow>(next,terminal,[(after,highA),(b,lowB)]);
        var second=EstimateView.BuildSummaryProjection(Input(next,new(next,next,terminal,confirmed)) with
            {CachedKpGroups=first.KpGroups,CachedKpMembership=first.KpMembership},default);
        Require(Leaf(second,1).MSellText==Text(2.68m) && Leaf(second,2).MSellText==Text(2.67m) &&
            second.MSell==first.MSell && second.AmountSnapshot.Data.DocumentTotals==data.DocumentTotals,
            "An equal decimal postimage must update only the raw leaf label.");
        var stale=EstimateView.BuildSummaryProjection(input with {
            RawSales=new(data,data,terminal,publication),CachedKpGroups=first.KpGroups,CachedKpMembership=first.KpMembership},default);
        Require(Leaf(stale,1).MSellText==Text(2.68m) && Leaf(stale,2).MSellText==Text(2.68m),
            "Wrong cursor cannot inherit raw leaf labels or earlier raw templates.");
        var money=new Dictionary<long,CostSummaryRow>{{1,after},{2,b}};
        Require(EstimateView.PreparedSummaryMoneyLabel(Leaf(first,1),money,highA.Amount)?.MSellText==Text(2.68m) &&
            EstimateView.PreparedSummaryMoneyLabel(first.Rows.Single(r=>r.IsSystemHeader),money,lowA.Amount)?.MSellText==Text(5.36m),
            "The same leaf formatter must not overwrite a group.");

        // Even when the raw leaf differs by a kopeck, a nonzero work subtotal
        // retains the canonical combined sale and both exact legacy margins.
        var withWork=a with {MCost=1.22m,WCost=0.25m,WSell=1.23m};
        var combined=data with {Rows=[withWork,b]};
        var combinedPublication=new OrdinarySalePublication<CostSummaryRow>(combined,cursor,[(withWork,lowA),(b,lowB)]);
        var combinedFrame=EstimateView.BuildSummaryProjection(Input(combined,new(combined,combined,cursor,combinedPublication)),default);
        var leaf=Leaf(combinedFrame,1);
        var combinedMoney=new Dictionary<long,CostSummaryRow>{{1,withWork},{2,b}};
        var pending=EstimateView.PreparedSummaryMoneyLabel(leaf,combinedMoney,lowA.Amount);
        foreach(var label in new[]{leaf,pending})
            Require(label is not null && label.MSellText==Text(2.67m) && label.TotalSellText==Text(3.91m) &&
                label.MatLegacyMargin==1.46m && label.WorkLegacyMargin==0.98m &&
                (label.MatMarginText,label.MatMarginNeg)==(SummaryMoneyDisplay.Margin(1.22m,2.68m).Text,false) &&
                label.WorkMarginText==Text(0.98m),
                "Only the raw material label changes; work, combined sale, and canonical margins remain exact.");
        Require(combinedFrame.MSell==5.36m && combinedFrame.WSell==1.23m,
            "The complete total must not incorporate raw display cents.");
        var noRaw=EstimateView.PreparedSummaryMoneyLabel(leaf,combinedMoney);
        Require(noRaw?.MSellText==Text(2.68m) && noRaw.TotalSellText==Text(3.91m),"Absent raw proof uses the canonical formatter.");
        var zero=EstimateView.PreparedSummaryMoneyLabel(Leaf(first,1),money,0m);
        var negative=EstimateView.PreparedSummaryMoneyLabel(Leaf(first,1),money,-0.01m);
        Require(zero?.MSellText=="" && zero.TotalSellText=="" &&
            negative?.MSellText==Text(-0.01m) && negative.TotalSellText==negative.MSellText,
            "Raw zero remains blank, negative cents retain their sign, and an empty work subtotal shares the label.");
        var merged=new Row {Kind="pos",PositionId=0,MemberIds=[1,2]};
        var mergedLabel=EstimateView.PreparedSummaryMoneyLabel(merged,combinedMoney,lowA.Amount);
        Require(mergedLabel?.MSellText==Text(5.36m) && mergedLabel.TotalSellText==Text(6.59m) &&
            EstimateView.PreparedSummaryMoneyLabel(new Row {Kind="extra",IsTransport=true,MemberIds=[1]},money,lowA.Amount) is null,
            "A merged selector never inherits one leaf's raw cents; transport is not a leaf.");
        Console.WriteLine("SUMMARY_RAW_LEAF shared_format=true mixed_work_canonical=true zero_negative=true merged_transport=true");
    }

    private static void CheckAggregateLabelPublication()
    {
        var group=new Row {Kind="system",SystemId=4,MemberIds=[1,2]};
        var total=new Row {Kind="total"};
        var cache=new System.Runtime.CompilerServices.ConditionalWeakTable<Row,Row>();
        var painted=new List<Row>();
        var labels=new Dictionary<Row,Row>(ReferenceEqualityComparer.Instance);
        var count=0;var exact=true;
        foreach(var row in new[]{group,total})
            row.PropertyChanged+=(sender,e)=>
            {
                if(e.PropertyName!=nameof(Row.ShownMoney))return;
                count++;
                exact&=labels.TryGetValue(row,out var expected) ?
                    cache.TryGetValue(row,out var actual) && ReferenceEquals(actual,expected):
                    !cache.TryGetValue(row,out _);
            };
        for(var i=1;i<=30;i++)
        {
            labels[group]=new Row {WCostText=i.ToString(),TotalCostText=i.ToString()};
            labels[total]=new Row {WCostText=i.ToString(),TotalCostText=i.ToString()};
            Require(EstimateView.PublishSummaryAggregateLabels(cache,painted,labels,()=>true,_=>true),
                "Current aggregate publication refused.");
            Require(exact && count==i*2 && painted.Count==2,"An aggregate subscriber saw an old intermediate label or redundant event.");
        }
        // Equal visible fields still bind the exact new frame reference; no
        // redundant event or stale cross-tab reference may survive.
        labels[group]=labels[group] with {};
        labels[total]=labels[total] with {};
        Require(EstimateView.PublishSummaryAggregateLabels(cache,painted,labels,()=>true,_=>true) &&
            ReferenceEquals(cache.GetValue(group,_=>throw new InvalidOperationException()),labels[group]) &&
            count==60,"Same visible amounts must bind the exact new label without republishing.");
        var before=labels[group];
        labels[group]=new Row {WCostText="999"};
        Require(!EstimateView.PublishSummaryAggregateLabels(cache,painted,labels,()=>false,_=>true) &&
            cache.TryGetValue(group,out var old) && ReferenceEquals(old,before) && count==60,
            "Retired owner changed mounted labels.");
        labels.Remove(group);
        Require(EstimateView.PublishSummaryAggregateLabels(cache,painted,labels,()=>true,_=>true) &&
            exact && count==61 && painted.Count==1 && !cache.TryGetValue(group,out _),
            "Only the removed group may notify on layout retirement.");
        Console.WriteLine("SUMMARY_AGGREGATE_LABEL_EVENTS edits=30 published=60 previous_clear_repaint=118 stale_owner_refused=true");
        CheckEquivalentAggregateOwners();
    }

    private static void CheckEquivalentAggregateOwners()
    {
        var group=new Row {Kind="system",SystemId=7,MemberIds=[1,2]};
        var total=new Row {Kind="total"};
        var merged=new Row {Kind="pos",PositionId=1,MemberIds=[1,2]};
        var supplier=new Row {Kind="system",SupplierGroupKey="supplier",MemberIds=[1,2]};
        var cache=new System.Runtime.CompilerServices.ConditionalWeakTable<Row,Row>();
        var painted=new List<Row>();
        var labels=new Dictionary<Row,Row>(ReferenceEqualityComparer.Instance);
        var counts=new Dictionary<Row,int>(ReferenceEqualityComparer.Instance);
        foreach(var row in new[]{group,total,merged,supplier})
        {
            labels[row]=row with {MemberIds=row.MemberIds.ToArray()};
            counts[row]=0;
            row.PropertyChanged+=(_,ev)=>
            {
                if(ev.PropertyName is not (nameof(Row.ShownMoney) or nameof(Row.PreviewTotalCostText) or nameof(Row.PreviewTotalSellText)))return;
                Require(labels.TryGetValue(row,out var label) && cache.TryGetValue(row,out var current) && ReferenceEquals(current,label),
                    "A money subscriber saw a superseded aggregate reference.");
                counts[row]++;
            };
        }
        bool Publish(Func<bool>? current=null,Func<Row,bool>? mounted=null)=>
            EstimateView.PublishSummaryAggregateLabels(cache,painted,labels,current??(()=>true),mounted??(_=>true));
        Require(Publish() && counts.Values.All(n=>n==3),"Opening aggregate labels did not publish once.");
        foreach(var row in labels.Keys.ToArray())
            labels[row]=labels[row] with {MemberIds=[..labels[row].MemberIds],IsOdd=!labels[row].IsOdd};
        Require(Publish() && counts[group]==3 && counts[total]==3 && counts[merged]==6 && counts[supplier]==6 &&
            labels.All(p=>cache.TryGetValue(p.Key,out var owner)&&ReferenceEquals(owner,p.Value)),
            "Equal money must replace exact header/total label identity without rebinding; other selectors retain their old fallback.");
        var edits=new Action<Row>[]{
            r=>r.MCostText="1",r=>r.MSellText="1",r=>r.WCostText="1",r=>r.WSellText="1",
            r=>r.TotalCostText="1",r=>r.TotalSellText="1",r=>r.MatMarginText="1",r=>r.WorkMarginText="1",
            r=>r.MatMarginNeg=true,r=>r.WorkMarginNeg=true,r=>r.MatLegacyMargin=0.0001m,r=>r.WorkLegacyMargin=0.0001m
        };
        for(int i=0;i<edits.Length;i++)
        {
            var previous=labels[group];var changed=previous with {};
            edits[i](changed);
            if(i>=10)Require(changed.MatLegacyMarginText==previous.MatLegacyMarginText &&
                changed.WorkLegacyMarginText==previous.WorkLegacyMarginText,"Raw-margin test must retain rendered legacy text.");
            labels[group]=changed;
            Require(Publish() && counts[group]==3+(i+1)*3 && counts[total]==3 && counts[merged]==6 && counts[supplier]==6,
                "Distinct money source field suppressed: "+i);
        }
        var retained=labels[group];labels[group]=retained with {WCostText="777"};
        var count=counts[group];
        Require(!Publish(()=>false) && !Publish(mounted:r=>!ReferenceEquals(r,group)) &&
            cache.TryGetValue(group,out var exact)&&ReferenceEquals(exact,retained) && counts[group]==count,
            "Retired owner or changed mounted identity accepted an aggregate label.");
        Console.WriteLine($"SUMMARY_AGGREGATE_SAME_MONEY duplicate_header_total_events=0 changed_fields={edits.Length} raw_margin=true fallback=true exact_replacement=true");
    }

    internal static void Run()
    {
        CheckPendingOrder();
        CheckRawLeafLabels();
        GmcSmeta.App.Checks.SummarySingleWorkDisplayChecks.Run();
        CheckAggregateLabelPublication();
        SummaryFilteredLabelChecks.Run();
        SummaryFinancialIndexChecks.Run();
        var original = Enumerable.Range(1, 25000).Select(i => new Row
        {
            PositionId = i, MemberIds = new long[] { i }, Name = "Позиция",
            QtyText = "1", CostUnitRaw = "15", TotalCostText = "15,00", IsOdd = i % 2 == 0
        }).ToArray();
        var rebuilt = original.Select(r => r with { MemberIds = r.MemberIds.ToArray() }).ToArray();
        Require(SummaryRowSequence.Same(original, rebuilt), "Identical presentation must be reusable.");
        var unchanged = rebuilt[100];
        foreach (var changed in new[]
        {
            unchanged with { MemberIds = new long[] { 777 } },
            unchanged with { TotalCostText = "20,00" },
            unchanged with { CostUnitRaw = "15,001" },
            unchanged with { CostMark = true },
            unchanged with { IsOdd = !unchanged.IsOdd },
            unchanged with { CostUnitTip = "Новая подсказка" },
            unchanged with { CollapseMark = "▸" }
        })
        {
            rebuilt[100] = changed;
            Require(!SummaryRowSequence.Same(original, rebuilt), "A changed field or write target must replace rows.");
        }
        rebuilt[100] = unchanged;
        (rebuilt[0], rebuilt[1]) = (rebuilt[1], rebuilt[0]);
        Require(!SummaryRowSequence.Same(original, rebuilt), "Changed order must replace rows.");
        Require(!SummaryRowSequence.Same(original, rebuilt.Take(100).ToArray()), "Changed count must replace rows.");
        var group = new Row { Kind = "system", SystemId = 1, MemberIds = new long[] { 1, 2 } };
        Require(!SummaryRowSequence.Same(new[] { group }, new[] { group with { MemberIds = new long[] { 2, 1 } } }),
            "Member order must not silently change.");

        var reorderedGroup = group with { MemberIds = new long[] { 2, 1 } };
        var groupedLive = new System.Collections.ObjectModel.ObservableCollection<Row>(new[] { group });
        if (SummaryRowSequence.Patch(groupedLive, new[] { reorderedGroup }, allowStructure: false) ||
            !ReferenceEquals(groupedLive[0], group) || !group.MemberIds.SequenceEqual(reorderedGroup.MemberIds))
            throw new Exception("Stable group identity must still publish the actual member order.");

        // CollectionChanged is synchronous: a callback can end this owner visit.
        // The first mutation is observable, but no stale Move/Insert/Remove may follow it.
        foreach (var target in new[]
        {
            new[] { original[1], original[2], original[0] },
            new[] { original[3], original[4], original[0] },
            new[] { original[0] }
        })
        {
            var callbackRows = new System.Collections.ObjectModel.ObservableCollection<Row>(original.Take(3));
            var patch = SummaryRowSequence.PreparePatch(callbackRows, target);
            var events = 0;
            object itemsSource = callbackRows;
            callbackRows.CollectionChanged += (_, _) =>
            {
                ++events;
                itemsSource = new System.Collections.ObjectModel.ObservableCollection<Row>();
            };
            Require(!patch.ApplyStructure(callbackRows, () => ReferenceEquals(itemsSource, callbackRows)) && events == 1,
                "A synchronous owner loss must stop before the next structural mutation.");
        }

        var wanted = new HashSet<string> { "pos:1", "pos:2" };
        var targets = SummaryRowSequence.RestoreCandidates(original, wanted, "pos:25000");
        Require(targets.Count == 3 && ReferenceEquals(targets["pos:25000"], original[^1]), "Selection/anchor targets lost.");
        var ambiguous = original.Append(original[0]).Append(original[0]);
        targets = SummaryRowSequence.RestoreCandidates(ambiguous, wanted, "pos:25000");
        Require(targets.Count == 2 && !targets.ContainsKey("pos:1"), "Ambiguous target must not restore.");
        Require(SummaryRowSequence.RestoreCandidates(ThrowOnEnumeration(), new HashSet<string>()).Count == 0,
            "No restore keys must skip enumeration.");
        // Regression: a structural patch keeps the original row objects, even
        // though the rebuilt projection has different instances with the same keys.
        var live = new System.Collections.ObjectModel.ObservableCollection<Row>(original.Take(3));
        var replacement = new[] { original[1] with { Name = "Обновлено" }, original[0] with { Name = "Позиция" } };
        var plan = SummaryRowSequence.PreparePatch(live, replacement);
        Require(plan.Structural && live[1].Name == "Позиция", "Preparing a patch must not mutate presentation.");
        plan.ApplyPresentation();
        Require(live.Count == 3 && ReferenceEquals(live[0], original[0]) && live[1].Name == "Обновлено",
            "Presentation must not change live row order or membership.");
        plan.ApplyStructure(live);
        Require(live.Count == 2 && ReferenceEquals(live[0], original[1]), "One plan must update row order.");
        var liveTargets = SummaryRowSequence.RestoreCandidates(live, wanted, "pos:3");
        Require(liveTargets.Count == 2 && ReferenceEquals(liveTargets["pos:2"], live[0]) &&
            ReferenceEquals(liveTargets["pos:1"], live[1]) &&
            !ReferenceEquals(liveTargets["pos:2"], replacement[0]),
            "Selection targets must be the live row instances, not the rebuilt projection.");
        var duplicate = original[2] with { MemberIds = original[2].MemberIds.ToArray() };
        var duplicateLive = new System.Collections.ObjectModel.ObservableCollection<Row>(
            new[] { original[2], duplicate, duplicate with { Name = "Third" } });
        var fresh = original[2] with { Name = "Fresh" };
        Require(SummaryRowSequence.Patch(duplicateLive, new[] { fresh }),
            "Ambiguous old identity must be replaced.");
        Require(ReferenceEquals(duplicateLive[0], fresh), "A third duplicate must not revive an old key.");
        var uniqueLive = new System.Collections.ObjectModel.ObservableCollection<Row>(new[] { original[2] });
        var duplicateNext = new[] { fresh, fresh with { Name = "Duplicate" } };
        Require(SummaryRowSequence.Patch(uniqueLive, duplicateNext) &&
            ReferenceEquals(uniqueLive[0], duplicateNext[0]) && ReferenceEquals(uniqueLive[1], duplicateNext[1]),
            "Ambiguous next identities must not share a live row.");
        CheckPresentationNotifications();
        CheckStableOrderPatch();
        SummaryWideProjectionChecks.Run();
        CheckKpGroupProjection();
        Console.WriteLine("Summary row equivalence, exact restore candidates and KP group reuse OK.");
    }

    private static void CheckPresentationNotifications()
    {
        var row = new Row { PositionId = 1, MemberIds = [1, 2], MatLegacyMargin = 5m };
        var ids = row.MemberIds;
        var notifications = new List<string?>();
        row.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        row.ApplyPresentation(row with { MemberIds = [1, 2] });
        Require(notifications.Count == 0 && ReferenceEquals(ids, row.MemberIds),
            "Equal presentation must not notify or replace member IDs.");
        row.ApplyPresentation(row with { MemberIds = [2, 1], MatLegacyMargin = -2m });
        Require(notifications.Contains(nameof(Row.MemberIds)) &&
            notifications.Contains(nameof(Row.MatLegacyMarginNeg)) &&
            row.MemberIds.SequenceEqual(new long[] { 2, 1 }),
            "Changed write-target order and derived margin must notify.");
        Require(notifications.Distinct().Count() == notifications.Count,
            "Each changed property must notify exactly once.");
    }

    private static void CheckStableOrderPatch()
    {
        var current = Enumerable.Range(1, 2500).Select(i => new Row
        {
            PositionId = i, MemberIds = new long[] { i }, Name = "Позиция", CostUnitRaw = "10"
        }).ToArray();
        var live = new System.Collections.ObjectModel.ObservableCollection<Row>(current);
        var next = current.Select(r => r with { MemberIds = r.MemberIds.ToArray() }).ToArray();
        next[2499] = next[2499] with { CostUnitRaw = "12", TotalCostText = "24" };
        var collectionChanges = 0;
        live.CollectionChanged += (_, _) => collectionChanges++;
        Require(!SummaryRowSequence.Patch(live, next, allowStructure: false),
            "Single edit must not change row structure.");
        Require(collectionChanges == 0 && SummaryRowSequence.Same(live, next) &&
            Enumerable.Range(0, current.Length).All(i => ReferenceEquals(current[i], live[i])),
            "Stable order must preserve every live row and exact presentation.");

        // Even a duplicate at the end must invalidate the stable-order proof;
        // ambiguous rows must not reuse live instances on the fallback.
        var duplicate = current[0] with { Name = "Duplicate" };
        live.Add(duplicate);
        var ambiguous = live.Select(r => r with { MemberIds = r.MemberIds.ToArray() }).ToArray();
        ambiguous[0] = ambiguous[0] with { Name = "First changed" };
        ambiguous[^1] = ambiguous[^1] with { Name = "Last changed" };
        Require(SummaryRowSequence.Patch(live, ambiguous, allowStructure: false) &&
            live[0].Name == "Позиция" && live[^1].Name == "Duplicate",
            "A late duplicate must not cause partial mutation of ambiguous rows.");
        Require(SummaryRowSequence.Patch(live, ambiguous) &&
            ReferenceEquals(live[0], ambiguous[0]) && ReferenceEquals(live[^1], ambiguous[^1]),
            "Duplicate fallback must replace both ambiguous identities.");
    }

    // The exact native-range fixture must exercise the production preparation
    // worker and real SummaryGrid, not merely a detached projection.
    private static void CheckMountedNativePrefix(EstimateView.SummaryProjectionInput input,
        EstimateView.SummaryProjection expected)
    {
        const int visible = 16, budget = visible + 4;
        var oldProfile = TableColumnMenu.TestProfileDirectory;
        var directory = Path.Combine(Path.GetTempPath(), "summary-native-prefix-" + Guid.NewGuid().ToString("N"));
        TableColumnMenu.TestProfileDirectory = directory;
        try
        {
            foreach (var phase in new[] { "complete", "cancel", "replace" })
            {
                var panel = new EstimateSummaryPanel();
                var grid = panel.SummaryGrid;
                grid.RowHeight = 27; // fixed-height viewport, exactly 16 physical rows + four spare
                var window = new Window
                {
                    Width = 1800, Height = 750, Content = panel, ShowActivated = false,
                    ShowInTaskbar = false, Left = -10000, Top = -10000,
                    WindowStartupLocation = WindowStartupLocation.Manual
                };
                using var cancel = new CancellationTokenSource();
                using var releaseWorker = new ManualResetEventSlim(false);
                var undo = new Stack<Action>();
                var retained = false;
                Task<EstimateView.SummaryProjection>? worker = null;
                Task<bool>? binding = null;
                try
                {
                    void Layout()
                    {
                        window.UpdateLayout();
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        window.UpdateLayout();
                    }
                    window.Show();
                    Layout();
                    // Size the real native scroll viewport, not a fictitious row count.
                    for (int attempt = 0; attempt < 5 && OpeningGridRows.MeasuredViewportBudget(grid) != budget; ++attempt)
                    {
                        var viewport = GridViewportOffsets.FindViewport(GridViewportOffsets.FindScrollViewer(grid))
                            ?? throw new InvalidOperationException("Missing actual Summary scroll viewport.");
                        window.Height += visible * grid.RowHeight - .75 - viewport.ActualHeight;
                        Layout();
                    }
                    Require(OpeningGridRows.MeasuredViewportBudget(grid) == budget && grid.ItemsSource is null &&
                        input.Data.Rows.Count == 10043 && expected.Shown == 10043 &&
                        input.Data.Rows is SqlServerCostSummary.OpeningRows owned && owned.IsOwner(input.Data) &&
                        owned.For(1) == (0, 3) && owned.For(2) == (3, 2000) && owned.For(3) == (2003, 8040),
                        "The mounted native first-frame fixture is not the exact 10043-row/16+4 owner.");

                    var offered = new TaskCompletionSource<(Row[] Rows, Row[] Headers)>(TaskCreationOptions.RunContinuationsAsynchronously);
                    // Each real aggregateReady event follows preparation of that
                    // native system's records and complete monetary group.
                    var aggregates = new List<Row>();
                    Row? totalAggregate = null;
                    int callbacks = 0;
                    var dispatcherThread = Environment.CurrentManagedThreadId;
                    var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                    var type = typeof(EstimateView);
                    var optionsType = type.GetNestedType("SummaryProjectionOptions", BindingFlags.NonPublic)!;
                    var ctor = optionsType.GetConstructors(flags).Single(c => c.GetParameters().Length == 9);
                    var options = ctor.Invoke([input.Search, input.Mode, input.Sort, input.MissingOnly,
                        input.MissingMask, input.MarkKinds, input.SystemIds ?? new HashSet<long>(),
                        input.CollapsedSystems, input.CollapsedSuppliers]);
                    var prepare = type.GetMethod("PrepareSummaryProjection", BindingFlags.Static | BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("Missing production Summary preparation.");
                    // Block inside the real firstRows callback. The current native
                    // early path calls this while preparing indices, before its
                    // complete view is returned. No SQL or write witness is simulated.
                    worker = Task.Run(() =>
                    {
                        Action<Row[]> firstRows = rows =>
                        {
                            Require(Environment.CurrentManagedThreadId != dispatcherThread &&
                                Interlocked.Increment(ref callbacks) == 1 && rows.Length == budget,
                                "The native projection must offer one exact first frame on its worker.");
                            var headers = aggregates.ToArray();
                            Require(totalAggregate is null && headers.Select(h => h.SystemId).SequenceEqual(new long[] { 1, 2 }) &&
                                headers.Select(h => h.MemberIds.Length).SequenceEqual(new[] { 3, 2000 }),
                                "The third native aggregate was already prepared before the first frame.");
                            offered.TrySetResult((rows, headers));
                            if (!releaseWorker.Wait(TimeSpan.FromSeconds(45), cancel.Token))
                                throw new TimeoutException("The real first frame did not release its worker.");
                        };
                        Action<Row> aggregateReady = header =>
                        {
                            Require(Environment.CurrentManagedThreadId != dispatcherThread,
                                "Native group aggregation must run on its worker.");
                            if (header.IsSystemHeader)
                            {
                                Require(totalAggregate is null, "A system aggregate arrived after the terminal total.");
                                aggregates.Add(header);
                            }
                            else
                            {
                                // The same production callback publishes ИТОГО
                                // once after all native groups are prepared.
                                Require(header.IsTotalRow && totalAggregate is null &&
                                    aggregates.Select(h => h.SystemId).SequenceEqual(new long[] { 1, 2, 3 }),
                                    "Only the final total may follow all three native group aggregates.");
                                totalAggregate = header;
                            }
                        };
                        object prepared;
                        try
                        {
                            prepared = prepare.Invoke(null, [input.Data, options, cancel.Token, null, firstRows,
                                budget, true, null, true, aggregateReady, null, null])!;
                        }
                        catch (TargetInvocationException ex) when (ex.InnerException is not null)
                        {
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                            throw;
                        }
                        var preparedInput = (EstimateView.SummaryProjectionInput)prepared.GetType()
                            .GetProperty("Input", flags)!.GetValue(prepared)!;
                        Require(ReferenceEquals(preparedInput.Data, input.Data) && preparedInput.SearchIndex is not null,
                            "The completed preparation must own the same native data and its full search index.");
                        return (EstimateView.SummaryProjection)prepared.GetType()
                            .GetProperty("Result", flags)!.GetValue(prepared)!;
                    }, cancel.Token);
                    Program.PumpUntil(() => offered.Task.IsCompleted || worker.IsCompleted, "854 actual native prefix offered");
                    Require(offered.Task.IsCompletedSuccessfully && !worker.IsCompleted,
                        "The complete projection arrived before the passive native first frame.");
                    var (prefix, preparedAtFirstFrame) = offered.Task.GetAwaiter().GetResult();
                    async Task<IReadOnlyList<Row>> Full() => (await worker).Rows;
                    binding = OpeningGridRows.Bind(grid, prefix, () => !cancel.IsCancellationRequested && window.IsVisible,
                        undo, Full, () => retained, static rows => new EstimateGridRowUpdates.BatchRows<Row>(rows),
                        measuredPrefix: budget);
                    Layout();
                    var source = grid.ItemsSource as EstimateGridRowUpdates.BatchRows<Row>
                        ?? throw new InvalidOperationException("Missing the production Summary BatchRows.");
                    var shown = GridViewportOffsets.VisibleItems(grid).OfType<Row>().ToArray();
                    Require(!binding.IsCompleted && !worker.IsCompleted && source.Count == budget &&
                        shown.Length == visible && shown.SequenceEqual(source.Take(visible), ReferenceEqualityComparer.Instance) &&
                        prefix.Zip(source).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                        SummaryRowSequence.Same(source, expected.Rows.Take(budget).ToArray()),
                        "The actual first frame did not retain exactly 16+4 canonical native rows.");
                    IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
                    {
                        if (root is T match) yield return match;
                        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i)
                            foreach (var item in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return item;
                    }
                    DataGridColumn Column(string key) => grid.Columns.Single(c => c.SortMemberPath == key);
                    bool HasText(Row row, string key, string text) => Column(key).GetCellContent(row) is { } content &&
                        Descendants<TextBlock>(content).Any(block => block.Text == text);
                    var groups = shown.Where(r => r.IsSystemHeader).ToArray();
                    var group = groups.First();
                    var position = shown.First(r => r.IsPositionRow);
                    var expectedGroup = expected.Rows.Single(r => r.IsSystemHeader && r.SystemId == group.SystemId);
                    Require(groups.Length == 2 && groups.Zip(preparedAtFirstFrame).All(p => ReferenceEquals(p.First, p.Second)) &&
                        source.All(r => r.SystemId != 3) &&
                        groups.All(g => g.MemberIds.Length > 0 &&
                        g.MemberIds.SequenceEqual(expected.Rows.Single(r => r.IsSystemHeader && r.SystemId == g.SystemId).MemberIds)) &&
                        group.MemberIds.SequenceEqual(expectedGroup.MemberIds) &&
                        HasText(group, "name", group.PreviewIdentityName) &&
                        HasText(position, "name", position.PreviewIdentityName) &&
                        HasText(position, "unit", position.PreviewIdentityUnit) &&
                        HasText(position, "qty", position.PreviewQtyText) &&
                        new[] { "name", "unit", "qty" }.All(key => Descendants<DataGridColumnHeader>(grid)
                            .Any(header => ReferenceEquals(header.Column, Column(key)) && header.IsLoaded && header.IsVisible)),
                        "The realized Summary header, name/unit/quantity bindings or complete group IDs differ.");

                    var cell = new DataGridCellInfo(position, Column("name"));
                    grid.CurrentCell = cell;
                    if (!grid.SelectedCells.Contains(cell)) grid.SelectedCells.Add(cell);
                    int editAttempts = 0;
                    EventHandler<DataGridBeginningEditEventArgs> countEdit = (_, _) => ++editAttempts;
                    grid.BeginningEdit += countEdit;
                    try
                    {
                        Require(!grid.IsReadOnly && !Column("name").IsReadOnly && !grid.BeginEdit() && editAttempts == 1,
                            "A real editor must be refused while the native first frame is passive.");
                    }
                    finally { grid.BeginningEdit -= countEdit; }
                    Console.WriteLine($"854_MOUNTED phase={phase} native={input.Data.Rows.Count} visible={shown.Length} prefix={source.Count} group_ids={string.Join(",", groups.Select(g => g.MemberIds.Length))} worker_held=true real_edit_refused=true prepared_groups={string.Join(",", preparedAtFirstFrame.Select(g => g.SystemId))} deferred_group=3");

                    if (phase == "complete")
                    {
                        releaseWorker.Set();
                        Program.PumpUntil(() => binding.IsCompleted, "854 full native Summary tail");
                        var full = worker.GetAwaiter().GetResult();
                        retained = binding.GetAwaiter().GetResult();
                        Require(retained && callbacks == 1 && ReferenceEquals(grid.ItemsSource, source) &&
                            full.Shown == 10043 && source.Count == full.Rows.Count &&
                            aggregates.Select(h => h.SystemId).SequenceEqual(new long[] { 1, 2, 3 }) &&
                            aggregates.Select(h => h.MemberIds.Length).SequenceEqual(new[] { 3, 2000, 8040 }) &&
                            aggregates.Take(2).Zip(preparedAtFirstFrame).All(p => ReferenceEquals(p.First, p.Second)) &&
                            aggregates.All(h => full.Rows.Any(row => ReferenceEquals(row, h)) &&
                                h.MemberIds.SequenceEqual(expected.Rows.Single(r => r.IsSystemHeader && r.SystemId == h.SystemId).MemberIds)) &&
                            totalAggregate is { IsTotalRow: true } && ReferenceEquals(totalAggregate, full.Rows[^1]) &&
                            source.Count(row => row.IsPositionRow) == 10043 &&
                            source.Zip(full.Rows).All(pair => ReferenceEquals(pair.First, pair.Second)) &&
                            SummaryRowSequence.Same(source, expected.Rows) && grid.SelectedCells.Contains(cell) &&
                            ReferenceEquals(grid.CurrentCell.Item, position),
                            "The final native projection did not retain the first frame and complete exact ordered rows.");
                        Console.WriteLine($"854_COMPLETE phase={phase} mounted={source.Count} native={full.Shown} exact_same_rows=true selection=true callback={callbacks} prepared_groups={string.Join(",", aggregates.Select(g => g.SystemId))} deferred_members={aggregates[2].MemberIds.Length} footer_after_groups=true");
                    }
                    else
                    {
                        var replacement = new EstimateGridRowUpdates.BatchRows<Row>(new[]
                            { new Row { PositionId = 99999, Name = "Independent presentation", MemberIds = [99999] } });
                        if (phase == "replace") grid.ItemsSource = replacement;
                        cancel.Cancel();
                        Program.PumpUntil(() => worker.IsCompleted && binding.IsCompleted, "854 cancel paused worker");
                        Require(worker.IsCanceled && binding.IsCanceled && callbacks == 1 &&
                            aggregates.Count == 2 && totalAggregate is null &&
                            aggregates.Zip(preparedAtFirstFrame).All(p => ReferenceEquals(p.First, p.Second)),
                            "Cancellation did not stop the exact native projection before the third group and pending UI tail.");
                        while (undo.TryPop(out var action)) action();
                        Require(source.Count == budget &&
                            (phase == "replace" ? ReferenceEquals(grid.ItemsSource, replacement) && replacement.Count == 1
                                : grid.ItemsSource is null),
                            "Cancelling a passive native first frame cleared a foreign source or kept its own stale rows.");
                        Console.WriteLine($"854_CANCEL phase={phase} callback={callbacks} same_prefix={source.Count} cleared_own={phase == "cancel"} preserved_foreign={phase == "replace"} prepared_groups={string.Join(",", aggregates.Select(g => g.SystemId))} deferred_group_unprepared=true footer_unprepared=true");
                    }
                }
                finally
                {
                    cancel.Cancel();
                    releaseWorker.Set();
                    if (worker is not null && !worker.IsCompleted)
                        Program.PumpUntil(() => worker.IsCompleted, "854 settle worker");
                    if (binding is not null && !binding.IsCompleted)
                        Program.PumpUntil(() => binding.IsCompleted, "854 settle binding");
                    while (undo.TryPop(out var action)) action();
                    window.Close();
                }
            }
        }
        finally
        {
            TableColumnMenu.TestProfileDirectory = oldProfile;
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        Console.WriteLine("PASS #854 SUMMARY_NATIVE_FIRST_FRAME: actual WPF 10043 native rows, 16+4, real labels/member IDs, third native aggregate deferred, passive edit refusal, exact full tail and cancellation (no SQL; no timing claim).");
    }

    private static void CheckKpGroupProjection()
    {
        CostSummaryRow Make(long id, long system, string name, decimal cost, decimal sell) =>
            new(id, system, name, "шт", 1m, "Поставщик",
                cost, sell, 0m, 0m, false, false, true, true,
                cost, sell, null, null, false, cost, false, false);
        var data = new CostSummaryData(
            new (long Id, string Label, bool IsSub)[] { (1, "П1", false), (2, "П2", false) },
            new[] { Make(1, 1, "А", 1.01m, 2.03m), Make(2, 1, "Б", 3.04m, 5.06m),
                Make(4, 1, "Г", 0.19m, 0.31m), Make(3, 2, "В", 7.07m, 8.09m) },
            new[] { (Name: "Транспорт", Cost: 2m, Sell: 3m, Kind: "trans") },
            Array.Empty<string>(), 0m);
        var labels = SummarySystemSelection.Labels(data.Systems.Select(s => (s.Id, s.Label)), data.SystemParents);
        EstimateView.SummaryProjectionInput Input(CostSummaryData snapshot) => new(snapshot,
            new CostSummarySearchIndex(snapshot.Rows, labels), labels, null, "", "kp", "kp",
            false, CostMissingPrice.None, new(), new(), new());
        EstimateView.SummaryProjection Build(EstimateView.SummaryProjectionInput input) =>
            EstimateView.BuildSummaryProjection(input, System.Threading.CancellationToken.None);
        void Equal(EstimateView.SummaryProjection actual, EstimateView.SummaryProjection expected)
        {
            Require(SummaryRowSequence.Same(actual.Rows, expected.Rows) &&
                actual.MCost == expected.MCost && actual.MSell == expected.MSell &&
                actual.WCost == expected.WCost && actual.WSell == expected.WSell &&
                actual.Shown == expected.Shown && actual.Filtered == expected.Filtered &&
                Equals(actual.Amounts, expected.Amounts), "Cached projection differs from full summary.");
        }
        var original = Build(Input(data));
        var large = Input(data with { Rows = Enumerable.Range(1, 2500)
            .Select(i => Make(i, i <= 3 ? 1 : 2, $"Позиция {i}", i, i + 1)).ToArray() });
        var prefixes = new List<Row[]>();
        foreach (var (count, viewport) in new[] { (2500, 28), (30, 14), (512, 46), (14, 14), (13, 14) })
        {
            var boundary = Input(data with { Rows = large.Data.Rows.Take(count).ToArray() });
            prefixes.Clear();
            var projected = EstimateView.BuildSummaryProjection(boundary, default, prefixes.Add, viewport);
            Equal(projected, Build(boundary));
            Require(prefixes.Count == (count > viewport ? 1 : 0), $"Unexpected first-paint eligibility at {count} rows for a {viewport}-row viewport.");
            if (prefixes.Count == 1)
                Require(prefixes[0].Length == viewport && prefixes[0].Select((row, i) =>
                    ReferenceEquals(row, projected.Rows[i])).All(same => same),
                    "The first viewport must contain the exact (priced) published row objects.");
        }
        prefixes.Clear();
        _ = EstimateView.BuildSummaryProjection(large with { Sort = "name" }, default, prefixes.Add, 28);
        _ = EstimateView.BuildSummaryProjection(large with { Search = "1" }, default, prefixes.Add, 28);
        Require(prefixes.Count == 0, "An alternate sort or active search must not publish the preliminary view.");
        using (var afterFirstRows = new System.Threading.CancellationTokenSource())
        {
            try
            {
                _ = EstimateView.BuildSummaryProjection(large, afterFirstRows.Token, _ => afterFirstRows.Cancel(), 28);
                throw new Exception("First paint must precede completion of the full projection.");
            }
            catch (OperationCanceledException) when (afterFirstRows.IsCancellationRequested) { }
        }
        // The first two native groups fill the first viewport; the final
        // contiguous group must remain unprepared until the worker resumes.
        var rawOpening = Enumerable.Range(1, 10043).Select(i => Make(i, i <= 3 ? 1 : i <= 2003 ? 2 : 3,
            $"Позиция {i}", i, i + 1) with { Qty = i / 3m }).ToList();
        var cold = data with { Rows = rawOpening, Systems = [(8, "Пустой", false), .. data.Systems, (3, "П3", false)],
            SystemParents = new Dictionary<long, long> { [2] = 1, [3] = 1 } };
        cold = SqlServerCostSummary.FinalizePrivateSummaryRows(rawOpening, default, openingBounds: true)!.Attach(cold);
        var coldLabels = SummarySystemSelection.Labels(cold.Systems.Select(s => (s.Id, s.Label)), cold.SystemParents);
        var fullCold = Build(Input(cold) with { Labels = coldLabels });
        var visible = 16;
        var budget = EstimateRowViewIndex.OpeningViewportRowBudget(visible * 27 + 38, chrome: 38);
        var coldInput = Input(cold) with { Labels = coldLabels, SearchIndex = null };
        prefixes.Clear();
        var opened = EstimateView.BuildSummaryProjection(coldInput, default, prefixes.Add, budget);
        Equal(opened, fullCold);
        var coldPrefix = prefixes.Single();
        Require(coldPrefix.Length == visible + 4 &&
            coldPrefix.Select((row, i) => ReferenceEquals(row, opened.Rows[i]) &&
                row.TotalSellText == fullCold.Rows[i].TotalSellText && row.MCostText == fullCold.Rows[i].MCostText &&
                row.MemberIds.SequenceEqual(fullCold.Rows[i].MemberIds)).All(same => same),
            "Native first frame changed priced headers, positions, membership or identity.");
        Require(((SqlServerCostSummary.OpeningRows)cold.Rows).IsOwner(cold) &&
            !((SqlServerCostSummary.OpeningRows)cold.Rows).IsOwner(cold with { }),
            "An equal replacement must not inherit another snapshot's native ranges.");
        CheckMountedNativePrefix(coldInput, fullCold);
        using (var stopBeforeIndices = new System.Threading.CancellationTokenSource())
        {
            try
            {
                EstimateView.RefreshSummaryIndices(cold, null, stopBeforeIndices.Token, _ =>
                    EstimateView.BuildSummaryProjection(coldInput, stopBeforeIndices.Token, rows =>
                    {
                        Require(rows[0].TotalSellText == fullCold.Rows[0].TotalSellText, "Unpriced first group.");
                        stopBeforeIndices.Cancel();
                    }, budget));
                throw new Exception("Abandoned first paint must not complete the full projection.");
            }
            catch (OperationCanceledException) when (stopBeforeIndices.IsCancellationRequested) { }
        }
        var indices = EstimateView.RefreshSummaryIndices(data, null, default);
        Require(ReferenceEquals(indices, EstimateView.RefreshSummaryIndices(data, indices, default)),
            "Same immutable snapshot must reuse all indices.");
        var edited = SqlServerCostSummary.PreviewCell(data, new long[] { 1 }, "m_uprice", "6");
        var refreshed = EstimateView.RefreshSummaryIndices(edited, indices, default);
        var fullIndices = EstimateView.RefreshSummaryIndices(edited, null, default);
        foreach (var query in new[] { "", "А", "Б", "Поставщик" })
        {
            Require(refreshed.Search.Filter(query, null, false, CostMissingPrice.None)
                .SequenceEqual(fullIndices.Search.Filter(query, null, false, CostMissingPrice.None)),
                "Rebased index differs from full search.");
        }
        Require(refreshed.Missing.Count(CostMissingPrice.MaterialCost) == fullIndices.Missing.Count(CostMissingPrice.MaterialCost) &&
            ReferenceEquals(indices.Search.Filter("", null, false, CostMissingPrice.None).First(), data.Rows[0]),
            "Refreshing must preserve old worker snapshot and missing counts.");
        using (var cancellation = new System.Threading.CancellationTokenSource())
        {
            cancellation.Cancel();
            try
            {
                _ = EstimateView.RefreshSummaryIndices(edited, indices, cancellation.Token);
                throw new Exception("Cancelled index refresh completed.");
            }
            catch (OperationCanceledException) { }
        }
        // Explicit all-system selection uses the filter path; empty/whitespace
        // search without system/missing filters must publish the same rows.
        var all = Input(data) with { SystemIds = new() { 1, 2 } };
        Equal(original, Build(all));
        Equal(Build(Input(data) with { Search = " \t " }), Build(all));
        var none = Build(Input(data) with { SystemIds = new() });
        Require(none.Filtered && none.Shown == 0, "Empty system set must still filter.");
        var noFlags = Build(Input(data) with { MissingOnly = true });
        Require(noFlags.Filtered && noFlags.Shown == 0, "Empty missing mask must still filter.");
        // The ordinary name-sorted path is the old group builder; fixture order
        // is already alphabetical in each system.
        Equal(original, Build(Input(data) with { Sort = "name" }));
        var next = SqlServerCostSummary.PreviewCell(data, new long[] { 1 }, "m_uprice", "6");
        var cached = Build(Input(next) with { CachedKpGroups = original.KpGroups });
        var fresh = Build(Input(next));
        Equal(cached, fresh);
        Equal(cached, Build(Input(next) with { Sort = "name" }));
        Require(cached.KpGroups is not null && original.KpGroups is not null &&
            !ReferenceEquals(cached.KpGroups[1], original.KpGroups[1]) &&
            ReferenceEquals(cached.KpGroups[2], original.KpGroups[2]), "Only changed group should rebuild.");
        Require(cached.KpGroups![1].SharedPositionTemplateCount(original.KpGroups![1]) == 2,
            "Two unchanged positions in the changed system must retain detached formatting.");
        var changedMarks = Build(Input(next) with { MarkKinds = new() { "nowcost" }, CachedKpGroups = cached.KpGroups });
        Require(changedMarks.KpGroups![1].SharedPositionTemplateCount(cached.KpGroups[1]) == 0,
            "Changed mark choices must invalidate position templates.");
        Equal(changedMarks, Build(Input(next) with { MarkKinds = new() { "nowcost" } }));
        // Live rows are mutable; cache templates, including their member IDs,
        // must never be exposed to a DataGrid or a subsequent projection.
        var live = cached.Rows.Single(r => r.PositionId == 3);
        live.Name = "changed live";
        live.MemberIds[0] = 999;
        Equal(Build(Input(next) with { CachedKpGroups = cached.KpGroups }), fresh);

        var filtered = Input(next) with { Search = "Б", CachedKpGroups = cached.KpGroups };
        var narrow = Build(filtered);
        Equal(narrow, Build(filtered with { CachedKpGroups = null }));
        Require(narrow.KpGroups![1].SharedPositionTemplateCount(cached.KpGroups[1]) == 1,
            "The remaining position moved to the first display slot; retain its exact detached template.");
        var wide = Build(Input(next) with { CachedKpGroups = narrow.KpGroups });
        Equal(wide, fresh);
        Require(wide.KpGroups![1].SharedPositionTemplateCount(narrow.KpGroups[1]) == 1,
            "Clearing a filter reuses the known position even after earlier hidden positions return.");
        var peerEdit = SqlServerCostSummary.PreviewCell(next, new long[] { 2 }, "m_uprice", "8");
        var peerFiltered = Input(peerEdit) with { Search = "Б", CachedKpGroups = wide.KpGroups };
        var peerChanged = Build(peerFiltered);
        Equal(peerChanged, Build(peerFiltered with { CachedKpGroups = null }));
        Require(peerChanged.KpGroups![1].SharedPositionTemplateCount(wide.KpGroups[1]) == 0,
            "Same ID with another native value cannot inherit its old formatted price.");
        // Collapse of an earlier group changes stripe parity in later groups.
        var collapse = Input(next) with { CollapsedSystems = new() { 1 }, CachedKpGroups = cached.KpGroups };
        var collapsed = Build(collapse);
        Equal(collapsed, Build(collapse with { CachedKpGroups = null }));
        Require(ReferenceEquals(collapsed.KpGroups![2], cached.KpGroups![2]) &&
            collapsed.Rows.Single(r => r.PositionId == 3).IsOdd != fresh.Rows.Single(r => r.PositionId == 3).IsOdd,
            "An unchanged later group must be reused with its updated stripe parity.");
        Require(ReferenceEquals(collapsed.KpGroups[1], cached.KpGroups[1]),
            "Folding an already formatted system must not rebuild its native rows, totals or text.");
        var reopened = Build(Input(next) with { CachedKpGroups = collapsed.KpGroups });
        Equal(reopened, fresh);
        Require(ReferenceEquals(reopened.KpGroups![1], collapsed.KpGroups[1]),
            "Reopening an unchanged folded system must retain the exact cached templates.");
        var coldFold = Build(collapse with { CachedKpGroups = null });
        Require(coldFold.KpGroups![1].TemplateCount == 1,
            "An initially folded system must not eagerly format hidden children.");
        Equal(Build(Input(next) with { CachedKpGroups = coldFold.KpGroups }), fresh);
        var narrowedFold = Build(collapse with { Search = "Б", CachedKpGroups = collapsed.KpGroups });
        Equal(narrowedFold, Build(collapse with { Search = "Б", CachedKpGroups = null }));
        Require(!ReferenceEquals(narrowedFold.KpGroups![1], collapsed.KpGroups[1]),
            "A filtered subset must never reuse the broader group's header or money.");
        foreach (var refresh in new[] { data, next with { Rows = next.Rows.Select(r => r with { }).ToArray() } })
        {
            // Previous price, or same IDs/values fetched in a different owner/snapshot.
            var changed = Build(Input(refresh) with { CachedKpGroups = collapsed.KpGroups });
            Equal(changed, Build(Input(refresh)));
            Require(!ReferenceEquals(changed.KpGroups![1], collapsed.KpGroups[1]),
                "Reopening after a refresh must not resurrect stale money or foreign member templates.");
        }
        try
        {
            _ = EstimateView.BuildSummaryProjection(collapse, new System.Threading.CancellationToken(true));
            throw new Exception("Abandoned fold produced rows.");
        }
        catch (OperationCanceledException) { }
        var marked = Input(next) with { MarkKinds = new() { "nowcost" }, CachedKpGroups = cached.KpGroups };
        Equal(Build(marked), Build(marked with { CachedKpGroups = null }));
        var shortened = next with { Rows = next.Rows.Take(3).ToArray() };
        Equal(Build(Input(shortened) with { CachedKpGroups = cached.KpGroups }), Build(Input(shortened)));
        var appended = next with { Rows = next.Rows.Append(Make(5, 2, "Д", 2m, 4m)).ToArray() };
        Equal(Build(Input(appended) with { CachedKpGroups = cached.KpGroups }), Build(Input(appended)));
        var reordered = next with { Rows = new[] { next.Rows[1], next.Rows[0], next.Rows[2], next.Rows[3] } };
        Equal(Build(Input(reordered) with { CachedKpGroups = cached.KpGroups }), Build(Input(reordered)));
        // Display grouping must not become an alternative financial ledger.
        // Fractional common expenses and the canonical position breakdown
        // remain unchanged across sorting, grouping, collapse and filters.
        var fractional = data with
        {
            Rows = data.Rows.Append(Make(5, 2, "Д", 0.006m, 0.015m)).ToArray(),
            Extra = data.Extra.Concat(new[] { (Name: "Прочее", Cost: 0.004m, Sell: 0m, Kind: "other") }).ToArray()
        };
        var canonical = fractional.Amounts;
        foreach (var mode in new[] { "kp", "same", "sup" })
        {
            var view = Build(Input(fractional) with { Mode = mode, Sort = "cost", CollapsedSystems = new() { 1 } });
            var total = view.Rows.Single(r => r.Kind == "total");
            Require(view.MCost == canonical.MaterialCost && view.MSell == canonical.MaterialSell &&
                view.WCost == canonical.WorkCost && view.WSell == canonical.WorkSell &&
                total.TotalCostText == GmcSmeta.Core.Money.Format(canonical.TotalCost) &&
                total.TotalSellText == GmcSmeta.Core.Money.Format(canonical.PositionSell),
                "Unfiltered grouped summary differs from canonical financial totals.");
        }
        var filteredMoney = Build(Input(fractional) with { SystemIds = new() { 1 } });
        Require(filteredMoney.Filtered && filteredMoney.MCost == fractional.Rows.Where(r => r.SystemId == 1).Sum(r => r.MCost),
            "Canonical document total must not replace the filtered subtotal.");
    }

    private static IEnumerable<Row> ThrowOnEnumeration()
    {
        foreach (var _ in new[] { 0 })
            throw new Exception("Unneeded restore scan.");
        yield break;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
