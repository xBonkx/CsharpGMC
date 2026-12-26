using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// The A -> B -> A route is distinct from eviction: the original exact
// displayed native snapshot must survive a real cache hit, not a reread.
internal static class RuntimeScopedCacheHitChecks
{
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("SCOPED_CACHE_HIT: "+why);}
    private static readonly FieldInfo Estimate=typeof(EstimateView).GetField("_estimate",BindingFlags.Instance|BindingFlags.NonPublic)!;
    private sealed record TraceCounts(int RevisionHits,int Publications,int NativeOpenings);
    private static TraceCounts ReadTrace()
    {
        var path=Directory.GetFiles(RuntimeScopedCacheEvictionChecks.HitTraceDirectory,$"startup-{Environment.ProcessId}-*.csv").Single();
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
        using var reader=new StreamReader(stream);
        Need(reader.ReadLine()=="Utc,ProcessId,Phase,ElapsedMs,MonotonicTicks,Frequency","unexpected actual trace format");
        int hits=0,publishes=0,opens=0;
        while(reader.ReadLine() is string line)
        {
            var fields=line.Split(',');
            if(fields.Length!=6||fields[1]!=Environment.ProcessId.ToString())continue;
            switch(fields[2])
            {
                case "estimate_tab_revision_hit":hits++;break;
                case "estimate_publish_begin":publishes++;break;
                case "estimate_opening_native_read_complete":opens++;break;
            }
        }
        return new(hits,publishes,opens);
    }

    internal static int Run(MainWindow window,ContentControl host,string cs,string nonce,
        RuntimeScopedCacheEvictionChecks.Native baseline)
    {
        Need(StartupTrace.Enabled&&baseline.Journal==0&&baseline.Documents.Length==5&&
            baseline.Documents[0].Id==39&&baseline.Documents[1].Id==7,
            "exact new trace-enabled cache fixture required");
        var first=baseline.Documents[0];var second=baseline.Documents[1];
        var status=(TextBlock)window.FindName("StatusText");
        bool Ready(EstimateView view,DocRow expected)=>ReferenceEquals(host.Content,view)&&view.IsLoaded&&view.IsEnabled&&
            view.ScopedNonce==nonce&&view.ScopedCursor is {} cursor&&cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&
            view.MatchesDocumentMetadata(expected)&&window.IsCurrentEstimatePage(expected.Id,expected.ObjectId,view)&&
            view.CacheRowWeight>0&&view.CanTransferDocument;
        EstimateView Open(DocRow doc)
        {
            var watch=Stopwatch.StartNew();
            window.RetentionOpen(doc.Id);
            try
            {
                Program.PumpUntil(()=>host.Content is EstimateView view&&Ready(view,doc),
                    "native clean current owner "+doc.Id);
            }
            finally
            {
                Console.WriteLine($"SCOPED_CACHE_HIT_OPEN doc={doc.Id} elapsed_ms={watch.Elapsed.TotalMilliseconds:F3} status=<{status.Text}>");
            }
            return (EstimateView)host.Content;
        }
        var a=Open(first);
        var grid=(DataGrid)a.FindName("EstimateGrid");
        var column=grid.Columns.Single(c=>c.SortMemberPath=="qty");
        var target=grid.Items.OfType<EditableEstimateRow>().First(r=>!r.IsSystem&&!r.IsSub&&!r.IsVirtual&&!r.IsAreaSummary);
        grid.ScrollIntoView(target,column);grid.UpdateLayout();
        var cell=ScopedEnterHarness.VisibleCell(grid,target,column);
        Need(cell is not null,"actual cached target row not realized");
        GridEditingChecks.Click(cell!,1);
        Need(!cell!.IsEditing&&ReferenceEquals(grid.CurrentCell.Item,target)&&ReferenceEquals(grid.SelectedItem,target)&&
            ReferenceEquals(grid.CurrentCell.Column,column)&&!a.HasUnsettledCacheWrites,
            "single click must only select the actual native row");
        var source=grid.ItemsSource;
        var rows=grid.Items.OfType<EditableEstimateRow>().ToArray();
        var dto=(EstimateDocument)Estimate.GetValue(a)!;
        var priorCursor=a.ScopedCursor;
        Need(source is not null&&rows.Length>0&&dto.ContractId==first.Id&&priorCursor is not null,"initial native source absent");
        var b=Open(second);
        Need(!ReferenceEquals(a,b)&&window.RetentionContains(a)&&window.RetentionContains(b)&&!a.IsLoaded&&
            window.RetentionCacheState() is {Entries:2,OverBudget:false},
            "A should be detached but retained under actual two-view cache");
        var before=ReadTrace();
        Need(before.Publications>=2&&before.NativeOpenings>=2,"actual A/B opening trace incomplete");
        Console.WriteLine($"SCOPED_CACHE_HIT_BEFORE hits={before.RevisionHits} full_publications={before.Publications} native_openings={before.NativeOpenings} rows={rows.Length}");
        var attach=Stopwatch.StartNew();
        window.RetentionOpen(first.Id); // direct normal B -> A navigation
        bool readStarted=a.CacheReadOrWriteInProgress;
        TraceCounts? observed=null;
        try
        {
            Program.PumpUntil(()=>
            {
                readStarted|=a.CacheReadOrWriteInProgress;
                if(host.Content is not EstimateView mounted||!Ready(mounted,first))return false;
                observed=ReadTrace();
                return readStarted||observed.RevisionHits>before.RevisionHits||observed.Publications>before.Publications||
                    !ReferenceEquals(mounted,a)||!ReferenceEquals(Estimate.GetValue(a),dto);
            },"actual cached A read/probe settles");
        }
        finally
        {
            observed=ReadTrace();
            Console.WriteLine($"SCOPED_CACHE_HIT_AFTER elapsed_ms={attach.Elapsed.TotalMilliseconds:F3} read_started={readStarted} "+
                $"revision_hits={observed.RevisionHits-before.RevisionHits} full_publications={observed.Publications-before.Publications} "+
                $"native_openings={observed.NativeOpenings-before.NativeOpenings} view_same={ReferenceEquals(host.Content,a)} "+
                $"dto_same={ReferenceEquals(Estimate.GetValue(a),dto)} source_same={ReferenceEquals(grid.ItemsSource,source)} "+
                $"row_same={grid.Items.OfType<EditableEstimateRow>().SequenceEqual(rows,ReferenceEqualityComparer.Instance)} "+
                $"selection_same={ReferenceEquals(grid.SelectedItem,target)&&ReferenceEquals(grid.CurrentCell.Item,target)&&ReferenceEquals(grid.CurrentCell.Column,column)} "+
                $"status=<{status.Text}>");
        }
        Need(observed is not null&&observed.RevisionHits==before.RevisionHits+1&&observed.Publications==before.Publications&&
            observed.NativeOpenings==before.NativeOpenings,"same-checkpoint cache did not use exactly one no-row revision hit");
        Need(ReferenceEquals(host.Content,a)&&Ready(a,first)&&ReferenceEquals(Estimate.GetValue(a),dto)&&
            ReferenceEquals(a.ScopedCursor,priorCursor)&&ReferenceEquals(grid.ItemsSource,source)&&
            grid.Items.OfType<EditableEstimateRow>().SequenceEqual(rows,ReferenceEqualityComparer.Instance),
            "authoritative cache hit replaced native DTO/source/row objects");
        Need(ReferenceEquals(grid.SelectedItem,target)&&ReferenceEquals(grid.CurrentCell.Item,target)&&
            ReferenceEquals(grid.CurrentCell.Column,column)&&!a.HasUnsettledCacheWrites,
            "cached selection was not retained");
        window.RetentionClose();
        Program.PumpUntil(()=>host.Content is null&&window.RetentionCacheState() is {Entries:2,Settled:true,OverBudget:false},
            "both exact cached views clean detached");
        Need(window.RetentionContains(a)&&window.RetentionContains(b),"retained views were unnecessarily evicted");
        var final=RuntimeScopedCacheEvictionChecks.Read(cs,nonce);
        Need(final.Journal==0&&final.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&
            final.Documents.SequenceEqual(baseline.Documents),"read-only cache hit changed native metadata/checkpoint/journal");
        Console.WriteLine("SCOPED_CACHE_HIT PASS: actual A->B->A, same view, DTO, row source and selection; exact no-row native checkpoint hit, no full publication, journal0. Trace-only, not user latency or retained-byte claim.");
        return 0;
    }
}
