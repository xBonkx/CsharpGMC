using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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

// A real mounted company KP. Hold only the first actual row, in a read-only
// transaction, to distinguish a fast pending handoff from an accidental fast ACK.
internal static class RuntimeMaterialsSameQuantityChecks
{
    internal const string Flag="GMC_INPUT_MATERIALS_SAME_QTY";
    private const int Doc=20066;
    private const string Db="GmcSmetaPilot_Test_Dot_MaterialsSameQty_20261228";
    internal const string Manifest="GMC_MATERIALS_SAME_QTY_MANIFEST";
    private sealed record Fixture(string Database,string DataSource,Guid DatabaseGuid,string Deployment,Guid Epoch)
    {
        internal string Marker=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "GMC_S01_Dot_20261225","materials-same-qty-"+DatabaseGuid.ToString("N")+".consumed");
    }
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static object? M(object? o,string name)=>o?.GetType().GetField(name,Members)?.GetValue(o)??o?.GetType().GetProperty(name,Members)?.GetValue(o);
    private static void Need(bool ok,string text){if(!ok)throw new InvalidOperationException("MATERIALS_SAME_QTY: "+text);}
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??"";
    private static Fixture ReadManifest(string connection,int document)
    {
        var builder=new SqlConnectionStringBuilder(connection);
        var parts=Env(Manifest).Split('|');
        var allowed=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"GMC_INPUT_DISPOSABLE_COPY","GMC_INPUT_DATABASE_GUID",Flag};
        Need(parts.Length==5&&document==Doc&&Env("GMC_COST_DOCUMENT")=="20066"&&
            Env(Flag)=="1"&&Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            !Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(n=>n.StartsWith("GMC_INPUT_",StringComparison.OrdinalIgnoreCase)&&
                !allowed.Contains(n)&&Env(n)!=""),"only a clean explicit Same quantity fixture selector");
        if(!Guid.TryParse(parts[2],out var guid)||guid==Guid.Empty||
            !Guid.TryParse(parts[4],out var epoch)||epoch==Guid.Empty)
            throw new InvalidOperationException("MATERIALS_SAME_QTY missing fresh manifest GUID/epoch");
        var fixture=new Fixture(parts[0],parts[1],guid,parts[3],epoch);
        Need((fixture.Database==Db||fixture.Database==Db+"A"||fixture.Database==Db+"B")&&
            fixture.Database==builder.InitialCatalog&&fixture.DataSource.Length>0&&fixture.DataSource==builder.DataSource&&
            fixture.Deployment.Length==32&&fixture.Deployment.All(Uri.IsHexDigit)&&fixture.Deployment==Env("GMC_COST_DEPLOYMENT")&&
            Guid.TryParse(Env("GMC_INPUT_DATABASE_GUID"),out var expectedGuid)&&expectedGuid==fixture.DatabaseGuid&&
            Guid.TryParse(Env("GMC_COST_EPOCH"),out var expectedEpoch)&&expectedEpoch==fixture.Epoch&&
            !File.Exists(fixture.Marker),"only the dedicated unused GUID/epoch/deployment-pinned disposable TVINS copy");
        return fixture;
    }

    // Called before SQL or mounting by RuntimeInputBurstChecks.
    internal static void RequireTarget(string database,int document)
    {
        var fixture=ReadManifest(Env("GMC_SMETA_SQL_CONNECTION"),document);
        Need(fixture.Database==database,"early target and manifest differ");
    }


    internal static int Run(EstimateView page,string connection,string nonce,int document)
    {
        var fixture=ReadManifest(connection,document);
        Need(SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&SqlRuntimeAdmission.Active,"not an official active startup lease");
        var clock=Stopwatch.StartNew();
        object? S(string name)=>M(page,name);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Failed()=>S("_serverConflict") is true||S("_saveError") is not null||S("_scopedUnresolved") is not null||page.HasCellRecovery;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(string stack="_scopedUndo")=>
            S(stack) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h?h.ToArray():[];
        SqlLinkedFinancialGraph.Snapshot Graph()
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            var g=SqlLinkedFinancialGraph.Read(c,tx,Doc);tx.Commit();return g;
        }
        long Journal()
        {
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
            using var q=new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations",c,tx);
            var count=(long)q.ExecuteScalar()!;tx.Commit();return count;
        }
        // Recheck the actual native identity after the official launcher admits
        // the connection. A same-named restore or an expired manifest cannot write.
        SqlFinancialGraphOriginal opening;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
        {
            using var check=new SqlCommand("""
                SELECT CONVERT(bit,CASE WHEN DB_NAME()=@database AND EXISTS(
                    SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                    AND EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
                        WHERE r.id=1 AND r.deployment_id=@deployment AND p.epoch=@epoch) THEN 1 ELSE 0 END);
                """,c,tx);
            check.Parameters.Add("@database",SqlDbType.NVarChar,128).Value=fixture.Database;
            check.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=fixture.DatabaseGuid;
            check.Parameters.Add("@deployment",SqlDbType.NVarChar,32).Value=fixture.Deployment;
            check.Parameters.Add("@epoch",SqlDbType.UniqueIdentifier).Value=fixture.Epoch;
            Need(check.ExecuteScalar() is true,"actual SQL identity differs");
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(c,tx,default);
            opening=SqlFinancialGraphOriginal.Capture(c,tx,Doc,nonce,estimateCells:true);
            Need(checkpoint.Cursor is {IsPartial:false,Version:0}&&checkpoint.Cursor.ProtocolEpoch==fixture.Epoch&&!checkpoint.HistoryLost&&
                opening.Identity is {ContractId:Doc,ObjectId:10016,Kind:"kp",CompanyId:2,StageOf:null,Locked:false,BaseContractId:null,AgreementId:null}&&
                opening.Identity.ProtocolEpoch==fixture.Epoch&&!opening.Graph.HasOtherContract&&
                S("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(checkpoint.Cursor),
                "ordinary TVINS owner/checkpoint mismatch");
            tx.Commit();
        }
        Need(Idle()&&!Failed()&&History().Length==0&&History("_scopedRedo").Length==0&&Journal()==0,"fresh model, journal and history required");
        var session=(Guid)S("_scopedSession")!;
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Program.PumpUntil(()=>Idle()&&S("_materialsData") is CostMaterialsData,"open Materials");
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=(DataGrid)panel.FindName("MaterialsGrid");
        var grouping=(Button)panel.FindName("MaterialsGroupingButton");
        Need(grouping.IsLoaded&&grouping.IsVisible&&grouping.IsEnabled&&Equals(S("_materialsMode"),"kp")&&
            Equals(S("_materialsSort"),"kp")&&Equals(S("_visibleEstimateMode"),"materials")&&
            ((TextBox)panel.FindName("MaterialsSearch")).Text=="","actual Materials toolbar and fresh default view required");
        IEnumerable<T> Walk<T>(DependencyObject root) where T:DependencyObject
        {
            if(root is T target)yield return target;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                foreach(var child in Walk<T>(VisualTreeHelper.GetChild(root,i)))yield return child;
        }
        grouping.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var menu=PresentationSource.CurrentSources.OfType<PresentationSource>()
            .Where(s=>s.RootVisual is not Window and not null).SelectMany(s=>Walk<ContextMenu>(s.RootVisual))
            .Single(m=>m.IsOpen&&ReferenceEquals(m.PlacementTarget,grouping));
        try
        {
            var choice=menu.Items.OfType<MenuItem>().Single(i=>i.IsEnabled&&i.IsCheckable&&Equals(i.Header,"Одинаковые вместе"));
            choice.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        finally{menu.IsOpen=false;}
        Program.PumpUntil(()=>Failed()||Idle()&&Equals(S("_materialsMode"),"same")&&
            grid.Items.OfType<EstimateView.MaterialsRow>().Any(r=>r.IsGroup&&r.MemberIds.Length>=2),"mounted complete Same groups");
        Need(!Failed()&&Journal()==0&&History().Length==0,"routed grouping changed owner/data");
        var before=Graph();
        var data=(CostMaterialsData)S("_materialsData")!;
        var f=M(S("_scopedMaterialsFinancial"),"Original") as SqlFinancialGraphOriginal;
        var series=M(S("_scopedMaterialsFinancial"),"FinancialRoots") as SqlFinancialGraphCommand.FinancialRootSeries;
        Need(f is not null&&SqlNoteWriteBaseline.IsIndependentNumericOwner(f.Identity)&&f.Identity==opening.Identity&&
            !f.EstimateCells&&series is not null&&SqlLinkedFinancialGraph.Same(before,opening.Graph)&&
            S("_scopedMaterialsCursor") is SqlWriteFeedCursor cursor&&S("_scopedCursor") is SqlWriteFeedCursor parent&&
            cursor.IsSameCompletedCheckpoint(parent)&&cursor.ProtocolEpoch==fixture.Epoch&&
            ReferenceEquals(parent,S("_scopedIdentityCursor")),"expected ordinary company TVINS native financial role");
        var groups=data.Positions.Where(p=>p.ParentId is null).ToLookup(p=>MaterialsMerge.IdentityKey(p.Name,p.Unit));
        var physical=grid.Items.OfType<EstimateView.MaterialsRow>()
            .Where(r=>r is {Parent:null,IsGroup:false,IsSystemHeader:false,IsSub:false,HasChildren:false,
                Source:{ParentId:null,Work:false,IsAreaSummary:false,Fact:null} p}&&
                p.Id==r.PositionId&&groups[MaterialsMerge.IdentityKey(p.Name,p.Unit)].Count()==1&&
                !data.Positions.Any(child=>child.ParentId==p.Id)&&series!.CanReserve(f!,p.Id,"qty")&&series.CanReserve(f!,p.Id,"price")&&
                before.Cells[new(SqlWriteEntity.Position,p.Id,"qty")].Value is double q&&q>=0&&q<=100000&&q==Math.Truncate(q)&&
                before.Cells[new(SqlWriteEntity.Position,p.Id,"price")].Value is double price&&price>=0&&price<10000000&&
                SqlFormulaKeyEvidence.Read(before.Cells[new(SqlWriteEntity.Position,p.Id,"formulas")],"qty").Value is null&&
                SqlFormulaKeyEvidence.Read(before.Cells[new(SqlWriteEntity.Position,p.Id,"formulas")],"price").Value is null)
            .Take(2).ToArray();
        Need(physical.Length==2&&physical[0].PositionId!=physical[1].PositionId,"two distinct exact ordinary singleton roots not exercised");
        // Consume once after native/visible preflight and before any edit.
        // Never delete this marker on failure or after inverse; baseline and
        // fixed candidates require distinct fresh fixture GUIDs.
        Directory.CreateDirectory(Path.GetDirectoryName(fixture.Marker)!);
        using(var marker=new FileStream(fixture.Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            System.Text.Json.JsonSerializer.Serialize(marker,new{fixture.Database,fixture.DatabaseGuid,fixture.Deployment,fixture.Epoch,
                Document=Doc,Session=session,Positions=physical.Select(p=>p.PositionId).ToArray(),StartedUtc=DateTime.UtcNow});
            marker.Flush(true);
        }
        var qtyCol=grid.Columns.Single(c=>Equals(c.Header,"\u041a\u043e\u043b-\u0432\u043e"));
        var saleCol=grid.Columns.Single(c=>Equals(c.Header,"\u0426\u0435\u043d\u0430 \u043a\u043b\u0438\u0435\u043d\u0442\u0443"));
        var virtualRow=grid.Items.OfType<EstimateView.MaterialsRow>().First(r=>r.IsGroup&&r.MemberIds.Length>=2);
        Need(ScopedEnterHarness.Begin(grid,virtualRow,qtyCol) is null,"aggregate quantity must remain derived");
        var ids=physical.Select(r=>r.PositionId).ToArray();
        var targets=new[]{new SqlWriteTarget(SqlWriteEntity.Position,ids[0],"qty"),new SqlWriteTarget(SqlWriteEntity.Position,ids[1],"price")};
        var raw=new[]{before.Cells[targets[0]],before.Cells[targets[1]]};
        var desired=new[]{(int)(double)raw[0].Value!+1,(int)(double)raw[1].Value!+2};
        var changes=targets.Select((t,i)=>new SqlWriteChange(t,raw[i],SqlWriteValue.From((double)desired[i]))).ToArray();
        var expected=before.ProjectCells(changes);
        var started=new double[2];var enterMs=new double[2];double nextReady;
        using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce))
        using(var tx=c.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            try
            {
                using var hold=new SqlCommand("SELECT id FROM dbo.positions WITH (UPDLOCK,HOLDLOCK,ROWLOCK,FORCESEEK) WHERE id=@id AND system_id=@sys AND parent_id IS NULL AND stage_src IS NULL",c,tx){CommandTimeout=3};
                hold.Parameters.Add("@id",SqlDbType.BigInt).Value=ids[0];hold.Parameters.Add("@sys",SqlDbType.BigInt).Value=physical[0].SystemId;
                Need(Convert.ToInt64(hold.ExecuteScalar())==ids[0],"exact first row lock");
                for(int i=0;i<2;i++)
                {
                    var editor=ScopedEnterHarness.Begin(grid,physical[i],i==0?qtyCol:saleCol,(_,_)=>{});
                    Need(editor is {IsReadOnly:false,IsEnabled:true},"actual "+targets[i].Field+" editor refused at "+i);
                    if(i==1){nextReady=clock.Elapsed.TotalMilliseconds-started[0];Console.WriteLine($"MATERIALS_SAME_QTY enter_A_to_editor_B_ms={nextReady:F2}");}
                    editor!.Text=desired[i].ToString(CultureInfo.InvariantCulture);
                    started[i]=clock.Elapsed.TotalMilliseconds;ScopedEnterHarness.Enter(grid);enterMs[i]=clock.Elapsed.TotalMilliseconds-started[i];
                }
                using var inspect=new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id=@@SPID AND session_id<>@@SPID AND database_id=DB_ID()",c,tx){CommandTimeout=2};
                bool blocked=false;var wait=Stopwatch.StartNew();
                Program.PumpUntil(()=>Failed()||(blocked=Convert.ToInt32(inspect.ExecuteScalar())>0)||wait.ElapsedMilliseconds>3000,"actual A blocked on its native row");
                var reservations=M(S("_scopedCellBurst"),"FinancialReservations") as IEnumerable<SqlFinancialGraphCommand.FinancialRootSeries.Reservation>;
                Need(blocked&&!Failed()&&reservations is not null&&reservations.Select(r=>(r.Position,r.Field)).SequenceEqual(targets.Select(t=>(t.Id,t.Field)))&&
                    M(S("_scopedCellBurst"),"GroupLane") is null&&History().Length==0&&Journal()==0&&
                    physical[0].PreviewQtyText==NumberText.QtyText(desired[0]),"both physical inputs, quantity paint and empty SQL journal before releasing A");
                Console.WriteLine("MATERIALS_SAME_QTY actual_sql_wait=true accepted=2 journal=0");
            }
            finally{tx.Rollback();}
        }
        Program.PumpUntil(()=>Failed()||Idle()&&History().Length==2,"two actual SQL receipts");
        Need(!Failed()&&SqlLinkedFinancialGraph.Same(expected,Graph())&&Journal()==2,"postimage or session differs");
        var seen=new HashSet<Guid>();
        void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) h,int i,bool inverse)
        {
            var change=changes[i];var intent=h.Command.Intent;var receipt=h.Result.Receipt;
            // Addressed literal roots retain the exact raw formula map as a
            // no-op CAS witness, in both the forward receipt and the inverse.
            // Compare against the pre-write native graph, not the writer's
            // reported intent, in canonical target order (formulas first).
            var formula=new SqlWriteTarget(SqlWriteEntity.Position,change.Target.Id,"formulas");
            var rawMap=before.Cells[formula];
            SqlWriteAppliedChange[] exact=[new(formula,rawMap,rawMap),
                new(change.Target,inverse?change.Desired:change.Expected,inverse?change.Expected:change.Desired)];
            Need(seen.Add(intent.OperationId)&&intent.AtomicGroupId is null&&SqlWriteReceipt.IsConfirmed(session,intent,h.Result)&&
                receipt is not null&&receipt.Changes.SequenceEqual(exact),"exact scalar and raw formula witness own receipt");
            using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var q=new SqlCommand("SELECT receipt FROM dbo.gmc_write_operations WHERE client_session_id=@s AND operation_id=@o AND outcome=1 AND request_hash=@h",c);
            q.Parameters.AddWithValue("@s",session);q.Parameters.AddWithValue("@o",intent.OperationId);q.Parameters.AddWithValue("@h",Convert.FromHexString(intent.RequestFingerprint));
            Need(q.ExecuteScalar() is byte[] bytes&&SqlWriteReceiptCodec.Decode(bytes,intent).Changes.SequenceEqual(receipt!.Changes),"durable receipt");
        }
        var actual=History();for(int i=0;i<2;i++){Need(actual[i].Command.Adapter is SqlFinancialGraphCommand {IsAddressedFinancialRoot:true},"actual independent scalar writer");Verify(actual[i],i,false);}
        for(int i=1;i>=0;i--)
        {
            if(GridEditInteraction.EditingCellContent(grid)!=null){Need(grid.CancelEdit(DataGridEditingUnit.Cell),"cancel only untouched next editor");}
            var undo=(Button)page.FindName("UndoButton");Need(undo.IsEnabled,"actual own Undo unavailable");undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>Failed()||Idle()&&History().Length==i,"own Undo");
            Need(!Failed()&&History("_scopedRedo").Length==2-i&&Journal()==4-i,"own inverse not settled");Verify(History("_scopedRedo")[^1],i,true);
            Need(SqlLinkedFinancialGraph.Same(i==0?before:before.ProjectCell(changes[0]),Graph()),"own inverse full graph differs");
        }
        Console.WriteLine($"PASS MATERIALS_SAME_QTY actual routed A/B before native ACK, durable receipts=4, own Undo=2, original graph restored; Enter_A_ms={enterMs[0]:F2} Enter_B_ms={enterMs[1]:F2}");
        return 0;
    }
}
