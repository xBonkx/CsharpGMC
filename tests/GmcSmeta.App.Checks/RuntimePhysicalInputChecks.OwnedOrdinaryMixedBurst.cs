using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    // One normal-speed, one-shot series; no held transaction, admission probes,
    // fabricated completions, retry or SQL waits between real WPF gestures.
    internal static int RunOwnedOrdinaryMixedBurst(string path)
    {
        static void Need(bool ok,string why){if(!ok)throw new InvalidOperationException(why);}
        using var manifest=JsonDocument.Parse(File.ReadAllText(path));
        string S(string key)=>manifest.RootElement.GetProperty(key).GetString()??"";
        var nonce=S("Nonce");var epoch=S("Epoch");var instance=S("Instance");var server=S("ServerIdentity");var database=S("Database");
        Need(S("Status")=="PASS"&&S("FixtureProfile")=="strict-filtered-summary-work-v3"&&
            SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce)&&database=="GmcSmetaPilot_SqlConcur_"+nonce[..12]&&
            Regex.IsMatch(instance,@"\AGmcSqlConcur_[0-9a-f]{8}\z")&&!string.IsNullOrWhiteSpace(server),
            "Only the fresh strict filtered group LocalDB fixture is eligible.");
        var eg=Guid.ParseExact(epoch,"N");var dg=Guid.Parse(S("DatabaseGuid"));
        Need(eg!=Guid.Empty&&epoch==eg.ToString("N")&&dg!=Guid.Empty&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1","Expected explicit isolated desktop and exact identities.");
        var cs=new SqlConnectionStringBuilder{DataSource=@"(localdb)\"+instance,InitialCatalog=database,
            IntegratedSecurity=true,Encrypt=false,Pooling=false,ConnectRetryCount=0,Enlist=false}.ConnectionString;
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        using(var con=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=con.BeginTransaction(IsolationLevel.Snapshot))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(con,tx,nonce);
            var cp=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(con,tx,default);
            var kinds=SqlWriteProtocolAdmission.Fixture32Kinds.Append(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind)
                .Append(SqlSectionCreateCommand.FixtureKind).Append(SqlMaterialSupplierCreateCommand.FixtureKind);
            Need(cp.Cursor.ProtocolEpoch==eg&&!cp.Cursor.IsPartial&&!cp.HistoryLost&&cp.EnabledKinds.SetEquals(kinds)&&
                SqlWriteGeneratedIds.IsFixtureColumnInstalled(con,tx,default),"Unexpected strict native capability set.");
            using var guard=new SqlCommand("SELECT CASE WHEN ("+SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate+") THEN 1 ELSE 0 END",con,tx);
            Need(Equals(guard.ExecuteScalar(),1),"Incomplete native guard coverage.");
            // The profile label alone is not proof of the complete native seek ranges.
            Need(SqlCatalogPurchaseSource.CanSeek(con,tx,default),"Incomplete native catalog purchase seek ranges; provision a fresh fixture, no writes.");
            using var check=new SqlCommand("""
                SELECT COUNT_BIG(*) FROM dbo.contracts c WHERE c.id=1 AND c.number=N'R66 isolated draft 0' AND c.kind=N'kp'
                    AND c.locked=0 AND c.company_id IS NULL AND c.stage_of IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations)
                    AND (SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=c.id)=2500
                    AND (SELECT COUNT(*) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=c.id
                        AND s.name=N'R66 exact rows' AND p.[order] BETWEEN 1 AND 31 AND p.name=N'Row '+CONVERT(nvarchar(16),p.[order])
                        AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.out_of_kp=0 AND p.qty=2 AND p.price=17.5
                        AND p.purchase_price IS NULL AND p.catalog_item_id IS NULL
                        AND NOT EXISTS(SELECT 1 FROM dbo.procurement z WHERE z.position_id=p.id)
                        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines z WHERE z.position_id=p.id)
                        AND NOT EXISTS(SELECT 1 FROM dbo.positions z WHERE z.parent_id=p.id OR z.stage_src=p.id))=31
                    AND @@SERVERNAME=@server AND (SELECT database_guid FROM sys.database_recovery_status WHERE database_id=DB_ID())=@guid
                """,con,tx);
            check.Parameters.Add("@server",SqlDbType.NVarChar,128).Value=server;check.Parameters.Add("@guid",SqlDbType.UniqueIdentifier).Value=dg;
            Need(Equals(check.ExecuteScalar(),1L),"Unexpected fixture identity, owner, roots or journal; no writes.");
            tx.Commit();
        }
        var dir=Path.GetDirectoryName(Path.GetFullPath(path))!;
        using var attempt=new FileStream(Path.Combine(dir,"ordinary-burst-"+nonce+".consumed"),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        attempt.Flush(true);
        var output=Directory.CreateDirectory(Path.Combine(dir,"ordinary-burst-wpf-"+Guid.NewGuid().ToString("N"))).FullName;
        void Set(string key,string value)=>Environment.SetEnvironmentVariable(key,value);
        Set("GMC_SMETA_SQL_CONNECTION",cs);Set("GMC_S01_TAB_NONCE",nonce);Set("GMC_S01_TAB_EPOCH",epoch);
        Set("GMC_S01_TAB_OUTPUT",output);Set("GMC_S01_TAB_ONLY","Estimate");Set("GMC_S01_TAB_DOCUMENT_INDEX","0");
        Set("GMC_S01_STRICT_META_REV","1");Set("GMC_SMETA_NO_UPDATE","1");Set("GMC_SMETA_AUTO_RESTART","0");
        Set("GMC_S01_DIAGNOSTIC_CASE_ID",Guid.NewGuid().ToString("N"));
        var prior=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            EstimateUiSettings.CheckProfileDirectory=output;
            return OwnedS01TabChecks.Run(page=>MeasureOwnedOrdinaryMixedBurst(page,cs,nonce,eg));
        }
        finally{EstimateUiSettings.CheckProfileDirectory=prior;}
    }

    private static void MeasureOwnedOrdinaryMixedBurst(EstimateView page,string cs,string nonce,Guid epoch)
    {
        const int doc=1,count=30;
        void Need(bool ok,string why){if(!ok)throw new InvalidOperationException("ORDINARY_MIXED_BURST "+why+"; no replay");}
        object? State(string n)=>Member(page,n);
        bool Idle()=>!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&!page.NestedCacheAsyncInProgress;
        bool Unsafe()=>State("_scopedUnresolved") is not null||State("_saveError") is not null||State("_serverConflict") is true;
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo)=>
            ((IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)>)State(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
        void Until(Func<bool> done,string name){Program.PumpUntil(()=>Unsafe()||done(),name);Need(!Unsafe(),"refusal or unknown "+name);}
        GridEditInteraction.Install();
        var window=Window.GetWindow(page)??throw new InvalidOperationException("No WPF shell");
        window.Activate();window.UpdateLayout();
        var owner=State("_estimate") as EstimateDocument;var identity=State("_scopedEstimateIdentity") as SqlEstimateIdentityOriginal;
        Need(owner is {ContractId:doc,Locked:false,MoneyFromStages:false}&&identity?.Owner is
            {ContractId:doc,Kind:"kp",Schema32Fixture:true,Locked:false,CompanyId:null,AgreementId:null,BaseContractId:null,StageOf:null}&&
            identity.Nonce==nonce&&identity.Rows.Count==2500&&State("_scopedCursor") is SqlWriteFeedCursor {IsPartial:false} cursor&&
            cursor.ProtocolEpoch==epoch&&History(true).Length==0&&History(false).Length==0,"missing exact mounted owner/basis");
        var session=(Guid)State("_scopedSession")!;Need(session!=Guid.Empty,"no owned session");
        var grid=(DataGrid)page.FindName("EstimateGrid");
        if(page.FindName("PurchaseToggle") is CheckBox {IsEnabled:true,IsVisible:true} toggle)toggle.IsChecked=true;
        window.UpdateLayout();Until(Idle,"ready");
        var requested=new[]{"qty","price","name","unit","note","purchase_price"};
        var columns=grid.Columns.Where(c=>!c.IsReadOnly&&c.Visibility==Visibility.Visible)
            .Select(c=>(Field:RuntimeInputBurstChecks.NativeField("Estimate",c.SortMemberPath),Column:c))
            .Where(x=>x.Field!=null&&requested.Contains(x.Field)).ToDictionary(x=>x.Field!,x=>x.Column);
        var selected=requested.Where(columns.ContainsKey).ToArray();
        Console.WriteLine("ORDINARY_MIXED_PLAN mode=normal no_retry=true rows=2500 requested="+string.Join(",",requested)+
            " visible="+string.Join(",",selected)+" unavailable="+string.Join(",",requested.Except(selected)));
        Need(selected.Length>0,"all target columns unavailable");
        var rows=grid.Items.OfType<EditableEstimateRow>().Where(r=>!r.IsSystem&&!r.IsVirtual&&!r.IsSub&&!r.IsGroup&&!r.IsAreaSummary&&!r.OutOfKp)
            .Where(r=>identity!.Rows.TryGetValue(r.Id,out var n)&&n is {Parent:null,StageSource:null,SourceOwner:null,Outside:not true}&&
                !identity.HasChildren(r.Id)&&r.Name.StartsWith("Row ",StringComparison.Ordinal)).ToDictionary(r=>r.Name,StringComparer.Ordinal);
        var targets=Enumerable.Range(1,count+1).Select(i=>rows["Row "+i.ToString(CultureInfo.InvariantCulture)]).ToArray();
        var ids=targets.Select(r=>(long)r.Id).ToArray();Need(ids.Distinct().Count()==31,"ambiguous fixture roots");
        var before=ReadNative(cs,nonce,doc,ids,includeNotes:true,includeCatalog:true);
        Need(before.Count==31*9&&ClickCommitProcurement(cs,nonce,doc,ids).Length==0,"incomplete native originals or unexpected procurement");
        var samples=Enumerable.Range(0,count).Select(i=>{
            var s=new Sample(new(i+1,selected[i%selected.Length],ids[i],true));
            s.NativeBefore=before[(s.Slot.Id,s.Slot.Field)];s.Input=InputFor(s.Slot,s.NativeBefore,"mixed");return s;
        }).ToArray();
        var source=grid.ItemsSource;int submitted=0,attempted=0;long lastEnter=0,lastReturn=0;
        var afterReturn=new List<double>();
        // Reuse the optional native Enter/first-symbol probe in Gesture and the
        // exclusive dispatcher wait buckets from the physical input harness.
        // Wait application spans have a separate prefix; priority identifies an
        // execution bucket, not the callback or the cause of an unclassified wait.
        bool diagnostic=Environment.GetEnvironmentVariable("GMC_INPUT_PHYSICAL_NATIVE_PHASES")=="1";
        using(var dispatch=diagnostic?new DispatcherWaitPhases(grid.Dispatcher,cpu:true):null)
        {
            if(dispatch is not null)
                foreach(var sample in samples)dispatch.Prepare(sample);
            foreach(var s in samples)
            {
                int i=s.Slot.Index-1;
                using var wait=diagnostic?GridEditInteraction.ObserveInputPhases(grid,
                    (phase,ms)=>s.ColdEditorPhase("wait_"+phase,ms)):null;
                long requestedAt=Stopwatch.GetTimestamp();bool ok=false;
                dispatch?.Begin(s,requestedAt);
                try
                {
                    grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
                    {
                        dispatch?.End();
                        wait?.Dispose(); // Gesture installs its own observer, never nest or carry wait spans into Enter.
                        if(Unsafe()||!ReferenceEquals(source,grid.ItemsSource)){s.Reason="owner_or_unknown_prior";return;}
                        attempted++;long start=Stopwatch.GetTimestamp();s.Attempted=s.Clicked=true;
                        s.QueueMs=Stopwatch.GetElapsedTime(requestedAt,start).TotalMilliseconds;
                        ok=Gesture(grid,targets[i],columns[s.Slot.Field],s,editorReady:()=>{
                            long ready=Stopwatch.GetTimestamp();s.ClickClean=s.VisibleAtInput=true;
                            s.InputMs=Stopwatch.GetElapsedTime(start,ready).TotalMilliseconds;
                            if(lastEnter!=0){s.NextMs=Stopwatch.GetElapsedTime(lastEnter,ready).TotalMilliseconds;
                                afterReturn.Add(Stopwatch.GetElapsedTime(lastReturn,ready).TotalMilliseconds);}
                        },enterStarting:()=>{s.CommitAttempted=true;lastEnter=Stopwatch.GetTimestamp();});
                        lastReturn=Stopwatch.GetTimestamp();
                    }));
                }
                finally{dispatch?.End();}
                if(!ok||Unsafe())break;
                s.Immediate=true;submitted++;
            }
        }
        // No observations of SQL, fixed waits, per-edit logging or test retries
        // artificially separate accepted inputs. Begin post-series evidence now.
        if(diagnostic)Console.WriteLine("ORDINARY_MIXED_PHASES native_diagnostic=true wait_prefix=wait_ inclusive_application_spans=true no_diagnostic_io_between_inputs=true");
        foreach(var s in samples.Take(attempted))
        {
            Log("Estimate",s);
            if(diagnostic)DispatcherWaitPhases.Log("Estimate",s);
        }
        static double Quant(double[] values,double frac)=>values.Length==0?double.NaN:values[(int)Math.Ceiling(values.Length*frac)-1];
        var enter=samples.Where(s=>s.CommitAttempted&&double.IsFinite(s.EnterMs)).Select(s=>s.EnterMs).Order().ToArray();
        var next=samples.Where(s=>double.IsFinite(s.NextMs)).Select(s=>s.NextMs).Order().ToArray();
        var free=afterReturn.Order().ToArray();
        bool budget=enter.Length==count&&next.Length==count-1&&Quant(enter,1)<=Budget&&Quant(next,1)<=Budget;
        Console.WriteLine(FormattableString.Invariant($"ORDINARY_MIXED_LATENCY attempted={attempted} immediate={submitted}/30 enter_n={enter.Length} enter_p95_ms={Quant(enter,.95):F2} enter_max_ms={Quant(enter,1):F2} next_n={next.Length} next_p95_ms={Quant(next,.95):F2} next_max_ms={Quant(next,1):F2} after_return_p95_ms={Quant(free,.95):F2} after_return_max_ms={Quant(free,1):F2} budget_ms={Budget} budget_pass={budget}"));
        Until(Idle,"normal SQL and terminal readback");
        var forwards=History(true);Need(forwards.Length==submitted&&History(false).Length==0,"native history/UI submission count mismatch");
        var seen=new HashSet<Guid>();var catalogs=new Dictionary<long,object?>();
        void VerifyStep((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,Sample s,bool inverse)
        {
            var cmd=step.Command;var res=step.Result;var slot=s.Slot;
            object newValue=slot.Numeric?(object)double.Parse(s.Input,CultureInfo.InvariantCulture):s.Input;
            var target=new SqlWriteTarget(SqlWriteEntity.Position,slot.Id,slot.Field);
            Need(cmd.Intent.ClientSessionId==session&&cmd.Intent.ProtocolEpoch==epoch&&seen.Add(cmd.Intent.OperationId)&&
                cmd.Intent.Changes.Count(c=>c.Target==target&&c.Expected.MatchesNative(inverse?newValue:s.NativeBefore)&&
                    c.Desired.MatchesNative(inverse?s.NativeBefore:newValue))==1,"wrong durable target/session/input");
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
            RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,res);
            using var artifact=new SqlCommand("SELECT generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@id AND client_session_id=@s",conn,tx);
            artifact.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=cmd.Intent.OperationId;
            artifact.Parameters.Add("@s",SqlDbType.UniqueIdentifier).Value=session;
            var stored=artifact.ExecuteScalar();var payload=res.Receipt!.GeneratedIdentity;
            Need(payload is null?stored is DBNull:stored is byte[] bytes&&bytes.SequenceEqual(payload),"receipt artifact mismatch");
            if(cmd.Adapter is SqlEstimateIdentityCommand identityCommand&&slot.Field is ("name" or "unit")&&payload is not null)
            {
                var deltas=identityCommand.DecodeProof(payload,new SqlWriteGeneratedIds.RequestIdentity(cmd.Intent));
                Need(deltas.Count==1&&deltas.ContainsKey(slot.Id),"identity receipt scope");
                var d=deltas[slot.Id];
                if(!inverse)
                {
                    Need(SqlWriteValue.From(d.Before).MatchesNative(before[(slot.Id,"catalog_item_id")]),"catalog original");
                    catalogs.Add(slot.Id,d.After);
                }
                else Need(SqlWriteValue.From(d.After).MatchesNative(before[(slot.Id,"catalog_item_id")]),"catalog inverse");
            }
            tx.Commit();
        }
        bool Native(int prefix)
        {
            var after=ReadNative(cs,nonce,doc,ids,includeNotes:true,includeCatalog:true);
            var active=samples.Take(prefix).ToDictionary(s=>s.Slot.Id);
            return after.Count==before.Count&&before.All(p=>{
                if(!after.TryGetValue(p.Key,out var value))return false;
                object? expect=p.Value;
                if(active.TryGetValue(p.Key.Id,out var s))
                {
                    if(s.Slot.Field==p.Key.Field)expect=s.Slot.Numeric?(object)double.Parse(s.Input,CultureInfo.InvariantCulture):s.Input;
                    else if(p.Key.Field=="catalog_item_id"&&catalogs.TryGetValue(p.Key.Id,out var id))expect=id;
                }
                return SqlWriteValue.From(expect).MatchesNative(value);
            })&&ClickCommitProcurement(cs,nonce,doc,ids).Length==0;
        }
        bool ExactJournal()
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var cmd=new SqlCommand("SELECT operation_id,client_session_id,outcome FROM dbo.gmc_write_operations",conn);
            using var rd=cmd.ExecuteReader();var idsSeen=new HashSet<Guid>();
            while(rd.Read())if(rd.GetGuid(1)!=session||rd.GetByte(2)!=1||!idsSeen.Add(rd.GetGuid(0)))return false;
            return idsSeen.SetEquals(seen);
        }
        for(int i=0;i<forwards.Length;i++)VerifyStep(forwards[i],samples[i],false);
        Need(ExactJournal()&&Native(submitted),"unexpected native values, control row or journal");
        Console.WriteLine($"ORDINARY_MIXED_DURABLE verified={submitted}/30 own_receipts={seen.Count} control_exact=true");
        Need(submitted==count,"first rejection; prefix only, no further gestures");
        for(int i=count-1;i>=0;i--)
        {
            var stack=History(true);
            Need(stack.Length==i+1&&stack[^1].Command.Intent.OperationId==forwards[i].Command.Intent.OperationId&&
                page.FindName("UndoButton") is Button {IsEnabled:true},"own undo not available");
            ((Button)page.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(()=>Idle()&&History(true).Length==i,"own Undo");
            var inverse=History(false);Need(inverse.Length==count-i,"own inverse missing");
            VerifyStep(inverse[^1],samples[i],true);Need(Native(i),"inverse changed a peer");
        }
        Need(seen.Count==60&&ExactJournal()&&Native(0),"final restore/journal");
        Console.WriteLine($"ORDINARY_MIXED_RESTORED undo=30 journal=60 exact_native=true");
        Need(selected.Length==requested.Length&&budget,"requested field or latency criteria incomplete");
        Console.WriteLine("PASS OWNED_ORDINARY_MIXED_BURST doc=1 rows=2500 six_fields=30 own_receipts=30 own_undo=30 next_n=29 no_replay=true");
    }
}
