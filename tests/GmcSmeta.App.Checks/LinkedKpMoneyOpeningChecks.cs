using System.Collections.Specialized;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A real, realized EstimateGrid and footer with controlled canonical DTOs.
// This measures projection work, NOT SQL, startup latency or physical input.
internal static class LinkedKpMoneyOpeningChecks
{
    // Different test process, profile and WPF tree: never change the Materials
    // prewarm fixture's footer geometry, viewport anchor or dispatcher timing.
    internal static void Run()
    {
        bool a1318 = Environment.GetEnvironmentVariable("GMC_A1318_KP_OPENING") == "1";
        if (a1318 && (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION"))))
            throw new InvalidOperationException("A1318 requires private desktop and no SQL target.");
        A1358FocusWitness.VerifyAdmission();
        using var strictProfile=A1358FocusWitness.EnterPrivateProfile();
        var profile=Path.Combine(Path.GetTempPath(),"gmc-linked-kp-opening-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        EstimateUiSettings.CheckProfileDirectory=profile;
        var previousTableProfile=TableColumnMenu.TestProfileDirectory;
        if (a1318) TableColumnMenu.TestProfileDirectory=profile;
        var window=new Window
        {
            Width=1280, Height=800, ShowActivated=false, ShowInTaskbar=false,
            Left=-10000, Top=-10000, WindowStartupLocation=WindowStartupLocation.Manual
        };
        try
        {
            var connection = A1358FocusWitness.OfflineConnection();
            var page=new EstimateView(new SqlConnection(connection),
                new DocRow(1,1,"kp","KP","","","","",false,0,0,0,0),connection);
            window.Content=page;
            window.Show();
            window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (a1318)
                KpCheckedOpeningChecks.RunMounted(page);
            else Run(page);
        }
        finally
        {
            window.Close();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
            if (a1318) TableColumnMenu.TestProfileDirectory=previousTableProfile;
            Directory.Delete(profile,recursive:true);
        }
    }

    private static void Run(EstimateView page)
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var grid=(DataGrid)page.FindName("EstimateGrid");
        var meta=(DocRow)typeof(EstimateView).GetField("_doc",members)!.GetValue(page)!;
        long visit=Convert.ToInt64(typeof(EstimateView).GetField("_scopedEstimateVisit",members)!.GetValue(page));
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),12,1,8);
        var original=SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(page.Dispatcher));
        try
        {
            foreach(var scenario in new[]{"sum","pos","percent","systems","stale","wrong-stage","no-cursor"})
            {
                string mode=scenario is "stale" or "wrong-stage" or "no-cursor" ? "sum":scenario;
                bool fallback=scenario is "wrong-stage" or "no-cursor";
                var raw=Enumerable.Range(1,2601).Select(i=>new EstimateRow(RowKind.Position,1,i-1,i,false,
                    i.ToString(),"P"+i,"m",2m,12.31m,24.62m,null,false,""){ SystemId=1,WorkPrice=3.91m }).ToArray();
                var totals=Totals.CalculateOne(new TagRules(),new TotalsContract(meta.Id,"kp","",22m,mode,303m,7.5m,13m,5m,0),
                    [new TotalsSystem(1,606m)], raw.Select(r=>new TotalsPosition(1,r.Qty,r.Price,r.WorkPrice!.Value,false,false)).ToArray(),raw.Length);
                var doc=new EstimateDocument(meta.Id,"P","KP","","","",22,false,false,"",1,raw.Length,raw,raw,totals)
                    { SmrMode=mode, MoneyFromStages=true, Statistics=new(totals.Materials,totals.Smr,0m) };
                var expected=EstimateView.FormatEstimateMoneyLabels(doc,false);
                var budget=OpeningGridRows.MeasuredViewportBudget(grid);
                Need(grid.IsVisible && budget>4 && budget<80,"missing actual viewport");
                int constructed=0;
                OrdinarySaleEvidence? Format(EstimateRow row){Interlocked.Increment(ref constructed);return null;}
                var entries=EstimateRowViewIndex.PrepareInitialViewport(raw,new HashSet<int>(),new HashSet<int>(),true,budget,default);
                var prefix=new EstimateRowViewIndex.OpeningPrefix(raw,entries,false,Format);
                var before=Labels();var editorBefore=Editors();
                var held=new TaskCompletionSource<IReadOnlyList<EditableEstimateRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
                bool current=true;
                var actualCursor=scenario=="no-cursor"?null:cursor;
                var opening=page.ShowInitialEstimateViewportAsync(7,doc,actualCursor,prefix.Rows,()=>current,()=>current,()=>held.Task,
                    measuredPrefix:budget,moneyOwner:scenario=="wrong-stage"?meta with {StageOf=999}:meta);
                grid.UpdateLayout();
                var source=grid.ItemsSource as EstimateGridRowUpdates.BatchRows<EditableEstimateRow>;
                Need(source is not null && grid.IsReadOnly && constructed==budget && editorBefore.SequenceEqual(Editors()),
                    "prefix formatted hidden rows or touched editors");
                var visible=GridViewportOffsets.VisibleItems(grid).OfType<EditableEstimateRow>().Count();
                Need(visible>0 && source!.Count>=visible && source.Count<=visible+4 &&
                    source.SequenceEqual(prefix.Rows.Take(source.Count),ReferenceEqualityComparer.Instance),"wrong realized first viewport");
                var cache=page.OpeningMoneyForPublication(7,visit,doc,actualCursor);
                Need(fallback ? cache is null && before.SequenceEqual(Labels()) :
                    cache==expected && Labels()[0]==expected.Materials && Labels()[1]==expected.Total && Labels()[2]==expected.Vat &&
                    Labels()[3].StartsWith(expected.Caption+" (") && Labels()[4].StartsWith(expected.Compact+" ("),
                    "missing exact read-only amounts/loading status or preview beyond scope");
                Need(page.OpeningMoneyForPublication(7,visit,doc with {},actualCursor) is null &&
                    page.OpeningMoneyForPublication(8,visit,doc,actualCursor) is null &&
                    page.OpeningMoneyForPublication(7,visit+1,doc,actualCursor) is null &&
                    page.OpeningMoneyForPublication(7,visit,doc,new SqlWriteFeedCursor(cursor.ProtocolEpoch,12,1,8)) is null,
                    "foreign image, request, visit or cursor reused cached labels");
                var focus = scenario=="sum" ? A1358FocusWitness.Capture(grid, source![4],
                    grid.Columns.Single(c=>c.SortMemberPath=="name"), "KP") : null;
                focus?.ArmA1359("checked-opening",true);
                int initialCount=source!.Count, resets=0;
                source.CollectionChanged+=(_,e)=>{if(e.Action==NotifyCollectionChangedAction.Reset)resets++;};
                if(scenario=="stale")current=false;
                var worker=Task.Run(()=>
                {
                    var all=EstimateRowViewIndex.PrepareUnpublished(raw,false,default,prefix,Format);
                    return EstimateRowViewIndex.PrepareInitialProjection(all,raw,[],[],true,default,prefix).Visible;
                });
                Program.PumpUntil(()=>worker.IsCompleted,"linked opening projection");
                held.SetResult(worker.GetAwaiter().GetResult());
                Program.PumpUntil(()=>opening.IsCompleted,"linked opening tail");
                opening.GetAwaiter().GetResult();
                Need(constructed==raw.Length && resets==0,"duplicated row formatting or collection reset");
                if(current)
                {
                    Need(ReferenceEquals(grid.ItemsSource,source) && source.Count==raw.Length,"native tail lost grid/rows");
                    if(!fallback)
                    {
                        Need(ReferenceEquals(cache,page.OpeningMoneyForPublication(7,visit,doc,cursor)),"lost exact formatted frame");
                        typeof(EstimateView).GetMethod("PublishEstimateMoney",members)!.Invoke(page,
                            [doc,false,false,false,cache]);
                        Need(Labels().SequenceEqual(new[]{expected.Materials,expected.Total,expected.Vat,expected.Caption,expected.Compact}),
                            "terminal amounts differ or left loading status");
                    }
                    page.CompleteInitialEstimateViewport(7,doc,actualCursor);
                    focus?.Retained("opening-tail");
                    if (A1359ViewportWitness.Enabled && scenario=="sum")
                    {
                        // Exercise the real KP publication helpers on the now
                        // complete, actual grid. No native original/SQL is changed.
                        var heldRow=(EditableEstimateRow)grid.CurrentCell.Item;
                        var nameColumn=grid.CurrentCell.Column;
                        string? Key(object item)=>(item as EditableEstimateRow)?.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var sparse=A1359ViewportWitness.Arm(grid,heldRow,nameColumn,"KP","sparse-identity",false)!;
                        var next=source.ToArray();
                        var index=Array.FindIndex(next,r=>ReferenceEquals(r,heldRow));
                        Need(index>0,"A1359 KP actual selected root missing");
                        var rebuilt=new EditableEstimateRow(heldRow.Source with {});
                        next[index]=rebuilt;
                        Need(EstimateGridRowUpdates.TryReplace(grid,next,out var attempted) && attempted,
                            "A1359 KP sparse native-row projection refused");
                        sparse.Verify(rebuilt,"sparse-identity",sameSource:true,identity:Key);
                        var structural=A1359ViewportWitness.Arm(grid,rebuilt,nameColumn,"KP","structural-identity",false)!;
                        var reduced=next.Where((r,i)=>i!=index-1).ToArray();
                        Need(EstimateGridRowUpdates.TryRemove(grid,reduced,out attempted) && attempted,
                            "A1359 KP structural projection refused");
                        structural.Verify(rebuilt,"structural-identity",sameSource:true,identity:Key);
                        Need(source.SequenceEqual(reduced,ReferenceEqualityComparer.Instance),
                            "A1359 KP structural path fabricated or duplicated a row");
                    }
                    grid.ItemsSource=null;
                }
                else Need(grid.ItemsSource is null && before.SequenceEqual(Labels()) && source.Count==initialCount,
                    "obsolete owner published a late frame or retained money");
                Console.WriteLine($"LINKED_KP_MONEY_OPENING mode={scenario} visible={visible} prefix={initialCount} source_rows={raw.Length} constructed={constructed} resets={resets} fallback={fallback} stale={!current}");
                grid.UpdateLayout();
            }
        }
        finally {SynchronizationContext.SetSynchronizationContext(original);}
        string[] Labels()=>new[]{"MaterialsText","TotalText","VatText","TotalCaption","TotalsSummary"}
            .Select(name=>((TextBlock)page.FindName(name)).Text).ToArray();
        string[] Editors()=>new[]{"TransportEdit","PnrEdit","SmrEdit"}.Select(name=>((TextBox)page.FindName(name)).Text).ToArray();
        static void Need(bool ok,string message){if(!ok)throw new InvalidOperationException("Linked KP money opening: "+message);}
    }
}
