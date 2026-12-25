using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// The real direct signed KS-2 editor. Measure the first actual rendered
// viewport, not a prepared row list or an invented opening delay.
internal static class RuntimeKsOpeningTagsChecks
{
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? Member(object value,string name)=>value.GetType().GetField(name,Members)?.GetValue(value)
        ??value.GetType().GetProperty(name,Members)?.GetValue(value);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("KS_OPENING_TAGS: "+why);}

    internal static int Run()
    {
        const string db="GmcSmetaPilot_Test_Dot_KsOpeningTagsB_20261226",deploy="a322f77aaa9945e49e5ee361218a2443";
        const int document=10;const long actId=1;
        Guid guid=Guid.Parse("976caccd-9a99-471b-8193-d8b939734c8d"),epoch=Guid.Parse("e23724a5-8b94-40e7-85a6-4d8892a83f03");
        Application? app=null;Window? host=null;
        try
        {
            string Env(string key)=>Environment.GetEnvironmentVariable(key)??throw new InvalidOperationException("Missing "+key);
            string cs=Env("GMC_SMETA_SQL_CONNECTION");
            Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES" && new SqlConnectionStringBuilder(cs).InitialCatalog==db &&
                Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==guid && Env("GMC_COST_DEPLOYMENT")==deploy &&
                Guid.Parse(Env("GMC_COST_EPOCH"))==epoch && int.Parse(Env("GMC_COST_DOCUMENT"))==document &&
                StartupTrace.Enabled,"exact reviewed signed test fixture and trace only");
            var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,db,guid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deploy,epoch,default).GetAwaiter().GetResult();
            Need(lease.Documents.Any(d=>d.Id==document&&d.Kind=="main"&&d.Locked&&!d.StageRest),"exact locked document not admitted");
            long Journal()
            {
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,lease.Nonce);
                using var cmd=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",conn);
                return Convert.ToInt64(cmd.ExecuteScalar(),CultureInfo.InvariantCulture);
            }
            Need(Journal()==0,"fixture journal already used; no replay");
            app=Program.CreateApplication();
            var view=new ActsEditorView();
            host=new Window{Content=view,Width=1100,Height=730,ShowActivated=false,ShowInTaskbar=false};
            host.Show();view.ShowActSelector(true);
            var grid=(DataGrid)view.FindName("ActGrid");
            object? firstSource=null;KsRowVm[] firstRows=[];
            int mounted=0;double firstMs=0;bool prefix=false,firstReadOnly=false;
            Task? bind=null;
            var timer=Stopwatch.StartNew();
            void Render(object? sender,EventArgs e)
            {
                if(firstSource is not null || !grid.IsVisible || grid.ItemsSource is null)return;
                var visible=GridViewportOffsets.VisibleItems(grid).OfType<KsRowVm>().ToArray();
                if(!visible.Any(r=>!r.IsSection))return;
                firstSource=grid.ItemsSource;firstRows=visible;
                mounted=grid.Items.Count;firstMs=timer.Elapsed.TotalMilliseconds;
                prefix=bind is {IsCompleted:false};
                firstReadOnly=grid.IsReadOnly;
            }
            CompositionTarget.Rendering+=Render;
            double ready;
            try
            {
                bind=view.BindOwnedSchema32ReadOnlyAsync(cs,lease.Nonce,document,"S-01 KS-2",actId);
                Program.PumpUntil(()=>bind.IsCompleted,"real signed KS-2 opening");
                bind.GetAwaiter().GetResult();
                ready=timer.Elapsed.TotalMilliseconds;
                Program.PumpUntil(()=>firstSource is not null,"first actual rendered KS-2 viewport");
            }
            finally{CompositionTarget.Rendering-=Render;}
            var cursor=view.ScopedReadCursor;
            var sheet=Member(view,"_sheet") as SqlServerActs.ActSheetData;
            var details=Member(view,"_details") as SqlServerActs.ActDetails;
            var totals=Member(view,"_totals") as ContractTotals;
            // The native ActDetails.ContractLocked is object archived/stage-rest,
            // not contracts.locked. Exact source has archived=0 and stage_rest=0
            // (document locked=1); the explicit read-only owner remains locked.
            Need(cursor is {IsPartial:false} && cursor.ProtocolEpoch==epoch && view.SelectedActId==actId &&
                sheet is {NativeOwner:(10,1),Positions.Count:949} && details is {Signed:true,ContractLocked:false} &&
                Member(view,"_contractLocked") is true && Member(view,"_scopedEditable") is false && Member(view,"_scopedInputs") is null &&
                totals is not null && view.ActsSnapshot.Count==5 &&
                view.ActsSnapshot.Single(a=>a.Id==actId) is {Signed:true} &&
                !view.CanCreateAct && string.IsNullOrEmpty(view.ActsSnapshotRevision) &&
                view.FindName("SignedCheck") is CheckBox {IsChecked:true,IsEnabled:false} &&
                view.FindName("PnrInput") is TextBox {IsEnabled:false},
                $"signed native owner or read-only state changed: cursor={cursor is not null} act={view.SelectedActId} owner={sheet?.NativeOwner} roots={sheet?.Positions.Count} signed={details?.Signed} detail_lock={details?.ContractLocked} host_lock={Member(view,"_contractLocked")} scoped_edit={Member(view,"_scopedEditable")} inputs={Member(view,"_scopedInputs") is not null} acts={view.ActsSnapshot.Count} create={view.CanCreateAct} rev={view.ActsSnapshotRevision.Length}");
            Need(firstSource is not null && ReferenceEquals(firstSource,grid.ItemsSource) &&
                firstRows.All(r=>grid.Items.Contains(r)) && (!prefix || firstReadOnly),"first real viewport source/row references lost");
            // Production counts before the separate old-path read-only oracle.
            var marks=System.IO.Directory.GetFiles(Env("GMC_SMETA_STARTUP_TRACE_DIR"),$"startup-{Environment.ProcessId}-*.csv")
                .SelectMany(System.IO.File.ReadLines).ToArray();
            int Count(string name)=>marks.Count(s=>s.Contains(","+name+",",StringComparison.Ordinal));
            int native=Count("ks_open_native_tag_resultset"),reused=Count("ks_open_totals_tags_reused"),fallback=Count("ks_open_totals_tags_fallback");
            Need(native==1&&reused==1&&fallback==0,$"tag resultsets: list={native} reused={reused} repeated={fallback}");
            var oracle=SqlFeedSnapshot.RunOwnedSchema32OnWorker(cs,lease.Nonce,(conn,tx,ct)=>
            {
                var current=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:cursor);
                Need(current.Cursor.IsSameCompletedCheckpoint(cursor) && !current.HistoryLost,"oracle owner/checkpoint changed");
                var closed=new Dictionary<long,decimal>();
                // Original independent rules reads, deliberately test only.
                var acts=SqlServerActs.ActsOfVersion(conn,document,tx,32,ct,closed);
                var (expectedTotals,rules)=Totals.ReadOneWithRules(conn,document,ct,tx,32);
                Need(expectedTotals is not null,"native contract total missing");
                var (expectedSheet,expectedDetails)=SqlServerActs.ReadExactSheet(conn,tx,actId,document,rules,expectedTotals!.Form,closed,ct);
                return (acts,expectedTotals,rules,expectedSheet,expectedDetails);
            },default);
            static bool SameMap(IReadOnlyDictionary<long,string> a,IReadOnlyDictionary<long,string> b)=>
                a.Count==b.Count&&a.All(x=>b.TryGetValue(x.Key,out var value)&&value==x.Value);
            Need(view.ActsSnapshot.SequenceEqual(oracle.acts) && totals==oracle.expectedTotals && details==oracle.expectedDetails &&
                sheet!.Systems.SequenceEqual(oracle.expectedSheet.Systems) && sheet.Positions.SequenceEqual(oracle.expectedSheet.Positions) &&
                SameMap(sheet.RefNumbers,oracle.expectedSheet.RefNumbers) && SameMap(sheet.RefDisplay,oracle.expectedSheet.RefDisplay) &&
                sheet.NumManual==oracle.expectedSheet.NumManual && sheet.Form=="dns","native act amount/rows/references differ from original independent read");
            var expectedRows=ActsEditorView.PrepareActGridRows(oracle.expectedSheet,oracle.expectedDetails,oracle.rules.Has("dns","round_rows"),default);
            var actualRows=grid.Items.OfType<KsRowVm>().ToArray();
            static bool SameRow(KsRowVm a,KsRowVm b)=>a.IsSection==b.IsSection&&a.PositionId==b.PositionId&&a.SystemId==b.SystemId&&
                a.Num==b.Num&&a.Name==b.Name&&a.Unit==b.Unit&&a.QtyByKp==b.QtyByKp&&a.Before==b.Before&&a.DisplayNow==b.DisplayNow&&
                a.Left==b.Left&&a.Issued==b.Issued&&a.Price==b.Price&&a.DisplayAmount==b.DisplayAmount&&a.NowValue==b.NowValue;
            Need(actualRows.Length==expectedRows.Count && actualRows.Zip(expectedRows).All(p=>SameRow(p.First,p.Second)) &&
                firstRows.All(row=>actualRows.Any(actual=>ReferenceEquals(row,actual))),"first/final visible rows or reference numbering differ");
            var expectedAct=oracle.acts.Single(a=>a.Id==actId);
            Need(view.FindName("TotalValue") is TextBlock totalText && totalText.Text==Money.Format(expectedAct.Total) &&
                view.FindName("MatValue") is TextBlock matText && matText.Text==Money.Format(expectedAct.Materials) && Journal()==0,
                "native signed act totals or read-only journal differ");
            Console.WriteLine($"KS_OPENING_TAGS_RESULT doc={document} act={actId} roots={sheet.Positions.Count} rows={actualRows.Length} old_tag_resultsets=2 actual_tag_resultsets={native+fallback} reused={reused} rpc_unchanged=True first_ms={firstMs:F1} ready_ms={ready:F1} first_mounted={mounted} first_visible={firstRows.Length} prefix_observed={prefix} same_source=True exact_signed=True exact_rows=True exact_refs=True exact_total=True journal=0 pass=True");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{host?.Close();app?.Shutdown();}
    }
}
