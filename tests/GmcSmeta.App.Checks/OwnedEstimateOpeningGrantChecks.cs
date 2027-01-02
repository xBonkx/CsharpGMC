using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Observes a single, real read-only WPF opening of an explicitly owned
// LocalDB fixture. Run each document in a separate process, with the
// external DMV observer already ready. No fabricated rows, timings, SQL
// delegate, artificial wait, edits, updater, alternate catalog or DML.
internal static class OwnedEstimateOpeningGrantChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string message)
    { if(!condition)throw new InvalidOperationException(message); }
    private static object? Field(EstimateView page,string name)=>
        (typeof(EstimateView).GetField(name,Members)??throw new InvalidOperationException("Missing expected opening field.")).GetValue(page);
    internal sealed record Fixture(string Connection,string Nonce,Guid Epoch,string Server,Guid DatabaseGuid);
    internal sealed record Proof(SqlWriteFeedCursor Cursor,long JournalRows);
    private sealed record Frame(DateTime Utc,double Milliseconds,int VisibleRows,int SampleRealizedRows);
    private sealed record ReadyFrame(Frame Frame,int PhysicalRows,int NativeViewModelRows,int VisibleRows,int VisibleRoots);

    internal static Fixture ReadManifest(string path,bool sectionHistory=false)
    {
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));
        var root=manifest.RootElement;
        string Read(string name)=>root.GetProperty(name).GetString()??"";
        var instance=Read("Instance");var nonce=Read("Nonce");var epochText=Read("Epoch");
        var database=Read("Database");var server=Read("ServerIdentity");
        var databaseGuid=Guid.Parse(Read("DatabaseGuid"));
        var epoch=Guid.ParseExact(epochText,"N");
        Need(Read("Status")=="PASS" && (sectionHistory ? Read("FixtureProfile") is "SECTION_HISTORY_300" or "SECTION_HISTORY_10000" : Read("FixtureProfile") is ("strict-full-v2" or
            "strict-filtered-summary-work-v3" or "strict-pnr-quantity-v1" or "strict-expense-clear-v1" or
            "strict-percent-root-v1" or "strict-pos-root-v1" or "strict-systems-root-v1")) &&
            Regex.IsMatch(instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z",RegexOptions.CultureInvariant) &&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) && database=="GmcSmetaPilot_SqlConcur_"+nonce[..12] &&
            epoch!=Guid.Empty && epoch.ToString("N")==epochText && databaseGuid!=Guid.Empty &&
            !string.IsNullOrWhiteSpace(server),"Exact strict opening manifest required.");
        // The only transport is the explicit nonce-owned LOCAL instance.
        // Never accept raw connection strings from the manifest/environment.
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\"+instance,InitialCatalog=database,
            IntegratedSecurity=true,Encrypt=false,Pooling=false,Enlist=false,ConnectRetryCount=0}.ConnectionString;
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        return new(cs,nonce,epoch,server,databaseGuid);
    }

    // Only identity, current tracking generation and receipt count, outside
    // the measured interval. Do not warm the document native SELECT first.
    internal static Proof ReadProof(Fixture f)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(f.Connection,f.Nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,f.Nonce);
        using var cmd=new SqlCommand("""
            SELECT CONVERT(nvarchar(128),@@SERVERNAME),rs.database_guid,p.epoch,
                CHANGE_TRACKING_CURRENT_VERSION(),ct.begin_version,ct.object_id,
                (SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations)
            FROM dbo.gmc_write_protocol p
            JOIN sys.change_tracking_tables ct ON ct.object_id=p.journal_table_object_id AND ct.begin_version=p.journal_tracking_begin_version
            JOIN sys.database_recovery_status rs ON rs.database_id=DB_ID()
            WHERE p.id=1 AND p.protocol_version=2 AND ct.object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U');
            """,conn,tx){CommandTimeout=10};
        Proof actual;
        using(var reader=cmd.ExecuteReader())
        {
            Need(reader.Read() && reader.GetString(0)==f.Server && reader.GetGuid(1)==f.DatabaseGuid &&
                reader.GetGuid(2)==f.Epoch && !reader.IsDBNull(3),"Owned opening fixture identity or tracking changed.");
            actual=new(new SqlWriteFeedCursor(reader.GetGuid(2),reader.GetInt64(3),reader.GetInt64(4),reader.GetInt32(5)),reader.GetInt64(6));
            Need(!reader.Read()&&!reader.NextResult(),"Ambiguous exact fixture identity.");
        }
        tx.Commit(); // closes read-only Snapshot
        return actual;
    }

    private static bool ExactOwner(DocRow doc)=>doc is {Kind:"kp",Locked:false,IsStage:false,StageRest:false,
        IsKpArchived:false,BaseContractId:null,CompanyId:null or >0,
        LegalIdentity:{AgreementId:null,ActiveCard:false,AnnexNumber:""}} && doc.Id>0 && doc.ObjectId>0 && doc.Positions>0;

    // Sample only the leading viewport containers, never scroll, force
    // layout or generate a row. A real visible data row is required.
    private static (int Realized,bool HasPosition) SampleContainers(DataGrid grid)
    {
        int count=0;bool position=false;
        for(var i=0;i<Math.Min(64,grid.Items.Count);i++)
            if(grid.ItemContainerGenerator.ContainerFromIndex(i) is DataGridRow {IsVisible:true,ActualHeight:>0} mounted &&
                mounted.DataContext is EditableEstimateRow row && !row.IsVirtual && !row.IsPendingInsert)
            {
                count++;
                position|=!row.IsSystem && !row.IsGroup;
            }
        return (count,position);
    }

    private static bool NativeReadyGate(EstimateView page,DocRow doc,SqlWriteFeedCursor floor) =>
        page.MatchesDocumentMetadata(doc) && page.CanReuseCacheRevision(page.ServerRevision) &&
        Field(page,"_serverConflict") is false && Field(page,"_scopedUnresolved") is null &&
        Field(page,"_initialEstimateOpening") is null && Field(page,"_estimateProjectionPublishing") is false &&
        Field(page,"_scopedCursor") is SqlWriteFeedCursor cursor && cursor.IsSameCompletedCheckpoint(floor) &&
        Field(page,"_scopedFeedCursor") is SqlWriteFeedCursor observed && observed.IsSameCompletedCheckpoint(cursor);

    private static ReadyFrame NativeReady(EstimateView page,DataGrid grid,DocRow owner,Frame frame)
    {
        var document=Field(page,"_estimate") as EstimateDocument??throw new InvalidOperationException("No authoritative estimate.");
        var rows=Field(page,"_rows") as List<EditableEstimateRow>??throw new InvalidOperationException("No authoritative row view.");
        var positions=document.NativePositionOrders??throw new InvalidOperationException("No native position identity map.");
        Need(document.ContractId==owner.Id && !document.Locked && document.Totals.Id==owner.Id &&
            document.Totals.Positions==owner.Positions && positions.Count==owner.Positions &&
            document.NativeSectionOrders is {Count:>0} && document.PositionsInOrder.Count==document.Positions &&
            document.PositionsInOrder.All(r=>positions.ContainsKey(r.Id)),"Complete native position/owner snapshot missing.");
        Need(rows.Count==document.Rows.Count &&
            rows.Zip(document.Rows,(r,s)=>ReferenceEquals(r.Source,s)).All(same=>same),
            "Final full estimate source did not contain the exact immutable rows.");
        var source=rows.ToHashSet(ReferenceEqualityComparer.Instance);
        var visible=grid.Items.OfType<EditableEstimateRow>().ToArray();
        Need(visible.Length>0 && visible.All(r=>source.Contains(r) && !r.IsVirtual && !r.IsPendingInsert && !r.IsGroup),
            "Grid still owns a prefix or detached/generated row.");
        var expectedRoots=document.Rows.Where(r=>!r.IsSystem&&!r.IsSub).Select(r=>r.Id).ToHashSet();
        var visibleRoots=visible.Where(r=>!r.IsSystem&&!r.IsSub).Select(r=>r.Id).ToArray();
        Need(visibleRoots.Length==expectedRoots.Count && expectedRoots.SetEquals(visibleRoots),
            "Final grid did not contain every physical root. No forced expansion or retry.");
        return new(frame,positions.Count,rows.Count,visible.Length,visibleRoots.Length);
    }

    internal static int Run(string manifestPath,string documentText,string expectedJournalText,string expectedCheckpointText)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;
        var stage="manifest";
        Application? app=null;MainWindow? window=null;
        SqlStrictMetaRevGuard? guard=null;Fixture? target=null;Proof? before=null;
        Exception? uiError=null;bool failed=false,unchanged=false;
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES","Explicit disposable read-only opening required.");
            var validId=int.TryParse(documentText,NumberStyles.None,CultureInfo.InvariantCulture,out var id)&&id>0;
            var validJournal=long.TryParse(expectedJournalText,NumberStyles.None,CultureInfo.InvariantCulture,out var expectedJournal)&&expectedJournal>=0;
            var validCheckpoint=long.TryParse(expectedCheckpointText,NumberStyles.None,CultureInfo.InvariantCulture,out var expectedCheckpoint)&&expectedCheckpoint>=0;
            Need(validId && validJournal && validCheckpoint,"Exact document, journal count and checkpoint required.");
            target=ReadManifest(manifestPath);
            Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION",target.Connection);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            Environment.SetEnvironmentVariable(SqlStrictMetaRevGuard.Switch,"1");
            Environment.SetEnvironmentVariable("GMC_S01_DIAGNOSTIC_CASE_ID",Guid.NewGuid().ToString("N"));
            guard=SqlStrictMetaRevGuard.BeginOwned(target.Connection,target.Nonce);
            stage="identity";
            before=ReadProof(target);
            Need(before.JournalRows==expectedJournal && before.Cursor.Version==expectedCheckpoint,
                "Expected journal/checkpoint differs from exact fixture.");
            Console.WriteLine($"OWNED_OPENING_IDENTITY pid={Environment.ProcessId} checkpoint={before.Cursor.Version} journal={before.JournalRows} tracking_begin={before.Cursor.TrackingStartVersion} journal_table={before.Cursor.JournalTableObjectId}");
            stage="startup_lease";
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForLaunchAsync(target.Connection,target.Nonce,target.Epoch,timeout.Token)
                .GetAwaiter().GetResult();
            Need(lease.Cursor.IsSameCompletedCheckpoint(before.Cursor),"Startup lease checkpoint changed.");
            var doc=lease.Documents.Single(d=>d.Id==id);
            Need(ExactOwner(doc) && lease.Objects.Single(o=>o.Id==doc.ObjectId).Archived==false,
                "The explicit document is not a current standalone unsigned KP.");
            IsolatedProfile.ConfigureOwnedProcess(lease);
            EstimateUiSettings.CheckProfileDirectory=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),
                "gmc-owned-opening-grant-"+Guid.NewGuid().ToString("N"))).FullName;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app=Program.CreateApplication();
            app.DispatcherUnhandledException+=(_,e)=>{uiError=e.Exception;e.Handled=true;};
            GridEditInteraction.Install();
            stage="workspace";
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Width=1440,Height=900};
            window.InitializeWorkspaceNavigation();window.Show();
            var init=window.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted||uiError is not null,"owned opening workspace");
            Need(uiError is null && init.GetAwaiter().GetResult(),"Workspace startup did not complete.");
            var host=(ContentControl)window.FindName("PageHost");
            Need(host.Content is not EstimateView,"Unexpected preopened estimate. A fresh process is required.");

            Frame? first=null;ReadyFrame? ready=null;Exception? captureError=null;
            var watch=new Stopwatch();
            EventHandler render=(_,_) =>
            {
                if(ready is not null || captureError is not null || !watch.IsRunning)return;
                try
                {
                    if(host.Content is not EstimateView page || !page.MatchesDocumentIdentity(doc) ||
                        !page.IsLoaded || !page.IsVisible || !page.IsEnabled ||
                        page.FindName("EstimateTablePanel") is not FrameworkElement {IsVisible:true} ||
                        page.FindName("EstimateGrid") is not DataGrid {IsVisible:true,ActualHeight:>0} grid)return;
                    var mounted=SampleContainers(grid);
                    if(!mounted.HasPosition)return;
                    var frame=new Frame(DateTime.UtcNow,watch.Elapsed.TotalMilliseconds,grid.Items.Count,mounted.Realized);
                    first??=frame;
                    if(!NativeReadyGate(page,doc,lease.Cursor))return;
                    ready=NativeReady(page,grid,doc,frame);
                }
                catch(Exception ex){captureError=ex;}
            };
            stage="opening";
            CompositionTarget.Rendering+=render;
            try
            {
                Console.WriteLine($"OWNED_OPENING_REQUEST doc={id} expected_physical={doc.Positions} utc={DateTime.UtcNow:O}");
                watch.Start();
                window.RetentionOpen(id);
                Program.PumpUntil(()=>ready is not null || captureError is not null || uiError is not null ||
                    host.Content is EstimateView failedPage && !failedPage.CacheReadOrWriteInProgress && Field(failedPage,"_saveError") is not null,
                    "real owned estimate first row render and native ready render");
                if(captureError is not null)throw new InvalidOperationException("Native full-grid evidence refused.",captureError);
                Need(uiError is null && first is not null && ready is not null,"Real native opening did not settle.");
            }
            finally
            {
                watch.Stop();CompositionTarget.Rendering-=render;
                // Preserve genuine first-frame evidence even on native timeout.
                if(first is {} firstFrame)Console.WriteLine($"OWNED_OPENING_FIRST_RENDER doc={id} elapsed_ms={firstFrame.Milliseconds:F1} utc={firstFrame.Utc:O} visible_items={firstFrame.VisibleRows} realized_sample={firstFrame.SampleRealizedRows}");
                if(ready is {} readyFrame)Console.WriteLine($"OWNED_OPENING_NATIVE_READY doc={id} elapsed_ms={readyFrame.Frame.Milliseconds:F1} utc={readyFrame.Frame.Utc:O} physical_rows={readyFrame.PhysicalRows} full_view_models={readyFrame.NativeViewModelRows} visible_rows={readyFrame.VisibleRows} visible_roots={readyFrame.VisibleRoots} same_owner=true same_checkpoint=true");
            }
            stage="detach";
            window.RetentionClose();
            Program.PumpUntil(()=>host.Content is null,"owned opening detached");
        }
        catch(Exception ex)
        {
            failed=true;
            // Do not dump raw SQL/provider messages, position data or paths.
            SqlException? sql=null;
            for(Exception? error=ex;error is not null;error=error.InnerException)if(error is SqlException se){sql=se;break;}
            Console.Error.WriteLine($"OWNED_OPENING_FAILED stage={stage} type={ex.GetType().Name} sql_number={sql?.Number.ToString(CultureInfo.InvariantCulture)??"none"}");
        }
        finally
        {
            try{window?.Close();app?.Shutdown();}
            catch(Exception){failed=true;Console.Error.WriteLine("OWNED_OPENING_FAILED stage=window_close");}
            if(before is not null && target is not null)
            {
                try
                {
                    var after=ReadProof(target);
                    unchanged=after.JournalRows==before.JournalRows && after.Cursor.IsSameCompletedCheckpoint(before.Cursor);
                    Console.WriteLine($"OWNED_OPENING_FINAL journal_before={before.JournalRows} journal_after={after.JournalRows} checkpoint_before={before.Cursor.Version} checkpoint_after={after.Cursor.Version} unchanged={unchanged}");
                }
                catch(Exception){failed=true;Console.Error.WriteLine("OWNED_OPENING_FAILED stage=final_identity");}
            }
            if(guard is not null)
            {
                if(File.Exists(guard.ReportPath)){failed=true;Console.Error.WriteLine("OWNED_OPENING_FAILED strict_guard_blocked=true");}
                guard.Dispose();
            }
            EstimateUiSettings.CheckProfileDirectory=oldProfile;
        }
        return failed||!unchanged?1:0;
    }
}
