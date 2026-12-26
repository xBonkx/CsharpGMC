using System.Data;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// A finite native S-01 read-only cache-eviction check. This does not replace
// the full retention campaign or attribute process heap bytes to a view.
internal static class RuntimeScopedCacheEvictionChecks
{
    internal const string Flag="GMC_INPUT_SCOPED_CACHE_EVICTION_ONLY";
    internal const string HitFlag="GMC_INPUT_SCOPED_CACHE_HIT_ONLY";
    private static bool EvictionRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private static bool HitRequested=>Environment.GetEnvironmentVariable(HitFlag)=="1";
    internal static bool RunRequested=>EvictionRequested||HitRequested;
    private sealed record Fixture(string Database,string Deployment,Guid DatabaseGuid,Guid Epoch,string Attempt,bool Hit);
    private static readonly Fixture FixtureEvictionA=new("GmcSmetaPilot_Test_Dot_ScopedCacheEvict_20261227A",
        "b5dd3aa9db5d44afbd85fab444cb8935",Guid.Parse("d253cd3f-7cb7-4ef1-9548-51c41ffbf798"),
        Guid.Parse("c277f09a-1fa6-4cb1-b7d3-f7d4888c8a76"),"scopedCacheEvictA-attempt.json",false);
    private static readonly Fixture FixtureHitA=new("GmcSmetaPilot_Test_Dot_ScopedCacheHit_20261227A",
        "f8367efcc6ac4fb89fb9b18e34fa0eb8",Guid.Parse("8a4f3f61-44cc-4e64-94f9-5a23419f7cde"),
        Guid.Parse("5b34174d-a127-498f-8830-f05f494d4d9c"),"scopedCacheHitA-attempt.json",true);
    private static Fixture? _fixture;
    private static Fixture CurrentFixture=>_fixture??throw new InvalidOperationException("Exact scoped cache fixture not selected");
    private static string Database=>CurrentFixture.Database;
    private static string Deployment=>CurrentFixture.Deployment;
    private static Guid DatabaseGuid=>CurrentFixture.DatabaseGuid;
    private static Guid Epoch=>CurrentFixture.Epoch;
    internal static string HitTraceDirectory=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","scopedCacheHitA-trace");
    private static readonly (int Id,int ObjectId,int Positions)[] Documents=
        [(39,13,16),(7,3,18),(6,3,30),(8,6,41),(24,1,47)];
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225",CurrentFixture.Attempt);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("SCOPED_CACHE_EVICTION: "+why);}
    internal static void RequireTarget(string catalog,Guid databaseGuid,string deployment,Guid epoch,int document)
    {
        var selected=new[]{FixtureEvictionA,FixtureHitA}.SingleOrDefault(f=>f.Database==catalog&&f.DatabaseGuid==databaseGuid&&
            f.Deployment==deployment&&f.Epoch==epoch)
            ??throw new InvalidOperationException("Exact reviewed scoped cache fixture required");
        Need(RunRequested&&EvictionRequested!=HitRequested&&selected.Hit==HitRequested&&
            Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&document==Documents[0].Id&&
            (_fixture is null||ReferenceEquals(_fixture,selected)),
            "exact fresh reviewed read-only cache fixture required; do not replay");
        if(selected.Hit)
            Need(StartupTrace.Enabled&&Path.GetFullPath(Environment.GetEnvironmentVariable("GMC_SMETA_STARTUP_TRACE_DIR")!)==HitTraceDirectory,
                "exact private cache-hit trace directory required");
        _fixture=selected;
        Need(!File.Exists(AttemptPath),"scoped cache fixture attempt already consumed; never replay");
    }
    internal sealed record Native(SqlWriteFeedCursor Cursor,DocRow[] Documents,long Journal);
    internal static Native Read(string cs,string nonce)
    {
        SqlRuntimeAdmission.RequireEpoch(Epoch);
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",DatabaseGuid);
            Need(verify.ExecuteScalar() is true,"wrong native test identity");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default);
        Need(cursor.ProtocolEpoch==Epoch&&!cursor.IsPartial,"invalid native checkpoint");
        var metadata=new List<DocRow>(Documents.Length);
        foreach(var d in Documents)
        {
            using var proof=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
                    WHERE c.id=@doc AND c.object_id=@owner AND c.company_id=2 AND c.kind=N'kp' AND c.locked=0
                    AND c.stage_of IS NULL AND c.stage_rest=0 AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                    AND (c.annex_number IS NULL OR DATALENGTH(c.annex_number)=0) AND o.archived=0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),@doc) AND [value] IS NOT NULL)
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE stage_of=@doc)
                    AND NOT EXISTS(SELECT 1 FROM dbo.acts WHERE contract_id=@doc)
                    AND (SELECT COUNT_BIG(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc)=@rows
                    THEN 1 ELSE 0 END);
                """,conn,tx);
            proof.Parameters.AddWithValue("@doc",d.Id);proof.Parameters.AddWithValue("@owner",d.ObjectId);
            proof.Parameters.AddWithValue("@rows",d.Positions);
            Need(proof.ExecuteScalar() is true,"exact native ordinary document/row identity changed: "+d.Id);
            var row=Workspace.ReadDocumentMetadata(conn,d.Id,default,tx)??throw new InvalidOperationException("native metadata absent");
            Need(row.Id==d.Id&&row.ObjectId==d.ObjectId&&row.CompanyId==2&&row.Kind=="kp"&&
                row.StageOf is null&&!row.StageRest&&!row.Locked&&!row.IsKpArchived&&row.BaseContractId is null,
                "unexpected native metadata");metadata.Add(row);
        }
        using var journal=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn,tx);
        long count=(long)journal.ExecuteScalar()!;
        tx.Commit();return new(cursor,metadata.ToArray(),count);
    }
    private static bool Cached(MainWindow window,WeakReference<EstimateView> weak)=>
        weak.TryGetTarget(out var view)&&window.RetentionContains(view);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SameTarget(WeakReference<EstimateView> a,WeakReference<EstimateView> b)=>
        a.TryGetTarget(out var old)&&b.TryGetTarget(out var current)&&ReferenceEquals(old,current);

    // Keep no strong references to evicted UI objects in the caller's frame.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<EstimateView> Visit(MainWindow window,ContentControl host,DocRow expected,
        SqlWriteFeedCursor checkpoint,string nonce,int expectedEntries)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var status=(TextBlock)window.FindName("StatusText");
        Need(host.Content is null,"previous view not detached before navigation");
        window.RetentionOpen(expected.Id);
        try
        {
            Program.PumpUntil(()=>host.Content is EstimateView view&&view.IsLoaded&&view.IsEnabled&&
                view.ScopedNonce==nonce&&view.ScopedCursor is {} cursor&&cursor.IsSameCompletedCheckpoint(checkpoint)&&
                view.MatchesDocumentMetadata(expected)&&window.IsCurrentEstimatePage(expected.Id,expected.ObjectId,view)&&
                view.CacheRowWeight>0&&view.CanTransferDocument,"native clean owner and completed checkpoint "+expected.Id);
        }
        finally
        {
            Console.WriteLine($"SCOPED_CACHE_OPEN doc={expected.Id} elapsed_ms={clock.Elapsed.TotalMilliseconds:F3} status=<{status.Text}>");
        }
        var opened=(EstimateView)host.Content;
        Need(window.RetentionContains(opened),"current normal view is not in the existing cache");
        var weak=new WeakReference<EstimateView>(opened);
        window.RetentionClose();
        try
        {
            Program.PumpUntil(()=>host.Content is null&&window.RetentionCacheState() is {Settled:true,OverBudget:false},
                "native clean detach and cache budget "+expected.Id);
        }
        finally
        {
            var cache=window.RetentionCacheState();
            Console.WriteLine($"SCOPED_CACHE_CLOSE doc={expected.Id} entries={cache.Entries} weight={cache.Weight} "+
                $"settled={cache.Settled} over_budget={cache.OverBudget} status=<{status.Text}>");
        }
        var state=window.RetentionCacheState();
        Need(host.Content is null&&state.Entries==expectedEntries&&state.Settled&&!state.OverBudget&&
            !EstimateCachePolicy.IsOverBudget(state.Entries,state.Weight),"normal detached cache budget differs");
        return weak;
    }

    private static void CollectDiagnosticEndpoint()
    {
        // Equal full-GC endpoints only for this isolated test, never a
        // production cache policy or per-navigation timing operation.
        GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
    }

    internal static int Run(MainWindow window,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        var baseline=Read(cs,nonce);
        Need(baseline.Journal==0&&baseline.Documents.Length==5&&EstimateCachePolicy.MaxViews==3,
            "fixture not pristine or cache policy changed");
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,document,StartedUtc=DateTime.UtcNow});
        var host=(ContentControl)window.FindName("PageHost");
        Need(host.Content is null&&window.RetentionCacheState() is {Entries:0,Settled:true,OverBudget:false},
            "read-only cache check must start before any estimate is opened");
        if(CurrentFixture.Hit)
            return RuntimeScopedCacheHitChecks.Run(window,host,cs,nonce,baseline);
        CollectDiagnosticEndpoint();var before=StartupTrace.CaptureMemory();
        var seen=new List<WeakReference<EstimateView>>();
        for(int i=0;i<baseline.Documents.Length;i++)
        {
            var weak=Visit(window,host,baseline.Documents[i],baseline.Cursor,nonce,Math.Min(i+1,EstimateCachePolicy.MaxViews));
            Need(!seen.Any(old=>SameTarget(old,weak)),"different document reused the same editor identity");
            seen.Add(weak);
        }
        Need(seen.Take(2).All(w=>!Cached(window,w))&&seen.Skip(2).All(w=>Cached(window,w)),
            "existing LRU did not evict first two and retain last three");
        Console.WriteLine("SCOPED_CACHE_EVICTION first_two_evicted=true last_three_cached=true");
        var reopened=Visit(window,host,baseline.Documents[0],baseline.Cursor,nonce,EstimateCachePolicy.MaxViews);
        Need(seen.All(w=>!SameTarget(w,reopened))&&seen.Take(3).All(w=>!Cached(window,w))&&
            seen.Skip(3).All(w=>Cached(window,w))&&Cached(window,reopened),"evicted document did not reopen as new view under LRU");
        seen.Add(reopened);
        CollectDiagnosticEndpoint();var after=StartupTrace.CaptureMemory();
        int evicted=seen.Count(w=>!Cached(window,w));
        int evictedAlive=seen.Count(w=>!Cached(window,w)&&w.TryGetTarget(out _));
        Need(evicted==3&&evictedAlive<=evicted,"cache identity counts disagree");
        var final=Read(cs,nonce);
        Need(final.Journal==0&&final.Cursor.IsSameCompletedCheckpoint(baseline.Cursor)&&
            final.Documents.SequenceEqual(baseline.Documents),"read-only native checkpoint/metadata/journal changed");
        Console.WriteLine($"SCOPED_CACHE_EVIDENCE observed={seen.Count} evicted={evicted} evicted_still_alive={evictedAlive} "+
            $"managed_baseline={before.ManagedLiveBytes} managed_after={after.ManagedLiveBytes} "+
            $"managed_process_wide_delta={after.ManagedLiveBytes-before.ManagedLiveBytes} "+
            $"alloc_delta={after.AllocatedBytes-before.AllocatedBytes} gc_pause_delta_ms={after.GcPauseMs-before.GcPauseMs:F3} "+
            "scope=process-wide-full-gc-endpoints no_retained_byte_or_leak_claim=true");
        Console.WriteLine("SCOPED_CACHE_EVICTION PASS: actual five ordinary native views, first two evicted, evicted reopen new identity, last-three policy and exact native checkpoint/journal0; full retention campaign separate.");
        return 0;
    }
}
