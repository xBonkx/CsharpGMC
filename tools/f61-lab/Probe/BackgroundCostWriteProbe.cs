using System.ComponentModel;
using System.Data.Common;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

internal static partial class Probe
{
    static int BackgroundCostWriteProbe(FrameworkElement page,DataGrid grid,Window host,string output,string tab,DirectoryInfo root,int document)
    {
        if(Environment.GetEnvironmentVariable("GMC_RETAINED_WRITE_FIXTURE")!="1")throw new Exception("Dedicated retained write fixture required");
        var statePath=Path.Combine(root.FullName,"Manual","retained-write-fixture.json");
        var state=JsonNode.Parse(File.ReadAllText(statePath))!.AsObject();
        var role=Environment.GetEnvironmentVariable("GMC_F61_TWO_CLIENT_ROLE");var twoClient=role is "a" or "b";
        var shared=Environment.GetEnvironmentVariable("GMC_F61_TWO_CLIENT_DIR");
        if(twoClient && (shared is null || !Path.GetFullPath(shared).StartsWith(root.FullName+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
            state["JobToken"]?.GetValue<string>()!=Environment.GetEnvironmentVariable("GMC_F61_TWO_CLIENT_JOB")))throw new Exception("Two-client job scope rejected");
        var burst=Environment.GetEnvironmentVariable("GMC_F61_BURST_COUNT")=="30";
        var baselineDiagnostic=Environment.GetEnvironmentVariable("GMC_F61_BURST_BASELINE_DIAGNOSTIC")=="1";
        var liveDrain=burst && Environment.GetEnvironmentVariable("GMC_F61_LIVE_BURST_DRAIN")=="1";
        var inputs=Enumerable.Range(0,burst?30:2).Select(i=>(role=="b"?510m:410m)+i).ToArray();
        var inputMs=new List<double>();var inputExecutionMs=new List<double>();var inputWaitMs=new List<double>();
        var accepted=0;bool pendingReturnEnabled=false;double? returnMs=null;var resumeGuardChecks=new List<string>();
        var receiptInputs=0;var originalRevision=Get(page,"_serverRevision");
        var cs=Environment.GetEnvironmentVariable("GMC_MATERIAL_UNDO_CONNECTION")!;
        var sql=Assembly.Load("Microsoft.Data.SqlClient");var core=Assembly.Load("GmcSmeta.Core");
        DbConnection Connect(){var c=(DbConnection)Activator.CreateInstance(sql.GetType("Microsoft.Data.SqlClient.SqlConnection")!,cs)!;c.Open();return c;}
        object? Call(object target,string method,params object?[] args)=>target.GetType().GetMethods(All)
            .Single(m=>m.Name==method && m.GetParameters().Length==args.Length).Invoke(target,args);
        void Set(string field,object? value)=>page.GetType().GetField(field,All)!.SetValue(page,value);
        void Require(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS: "+message);}
        void Pump(Func<bool> done,string message)
        {
            var watch=Stopwatch.StartNew();while(!done())
            {
                if(watch.Elapsed.TotalSeconds>(burst?120:55))throw new TimeoutException(message);
                var frame=new DispatcherFrame();var tick=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(10)};
                tick.Tick+=(_,_)=>{tick.Stop();frame.Continue=false;};tick.Start();Dispatcher.PushFrame(frame);
            }
        }
        void PumpFor(int ms){var watch=Stopwatch.StartNew();Pump(()=>watch.ElapsedMilliseconds>=ms,"dispatcher interval");}
        void Signal(string stage){if(twoClient)File.WriteAllText(Path.Combine(shared!,role+"-"+stage),"ready");}
        void Peer(string stage){if(twoClient)Pump(()=>File.Exists(Path.Combine(shared!,(role=="a"?"b":"a")+"-"+stage)),"peer "+stage);}
        T Await<T>(Task<T> task,string message){Pump(()=>task.IsCompleted,message);return task.GetAwaiter().GetResult();}
        TextBox? Editor(DependencyObject node)
        {
            if(node is TextBox box)return box;
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(Editor(VisualTreeHelper.GetChild(node,i)) is {} result)return result;
            return null;
        }
        object[] Rows()=>grid.Items.Cast<object>().Where(row=>Convert.ToInt64(Get(row,"PositionId")??0)>0).Take(inputs.Length).ToArray();
        var rows=Rows();Require(rows.Length==inputs.Length,"BACKGROUND editable positions available");
        var ids=rows.Select(row=>Convert.ToInt64(Get(row,"PositionId"))).ToArray();
        var column=grid.Columns.Single(c=>tab=="materials" ? c.Header?.ToString()=="Закуп за ед." : Convert.ToString(Call(page,"SummaryColumnKey",c))=="m_ucost");
        bool Commit(object row,string text)
        {
            grid.SelectedCells.Clear();grid.SelectedCells.Add(new DataGridCellInfo(row,column));grid.CurrentCell=new DataGridCellInfo(row,column);
            grid.ScrollIntoView(row,column);grid.UpdateLayout();grid.Focus();
            if(!grid.BeginEdit())return false;
            (Editor(column.GetCellContent(row))??throw new Exception("Cell editor missing")).Text=text;
            // Exercise the real cell-ending path; do not make the test finish the row for production.
            return grid.CommitEdit(DataGridEditingUnit.Cell,true);
        }
        bool MeasuredCommit(int index)
        {
            var posted=Stopwatch.GetTimestamp();long started=0,ended=0;bool done=false,ok=false;Exception? failure=null;
            page.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
            {
                started=Stopwatch.GetTimestamp();
                try{ok=Commit(Rows()[index],inputs[index].ToString());}catch(Exception error){failure=error;}
                finally{ended=Stopwatch.GetTimestamp();done=true;}
            }));
            Pump(()=>done,"dispatcher input admission");
            inputMs.Add(Stopwatch.GetElapsedTime(posted,ended).TotalMilliseconds);
            inputExecutionMs.Add(Stopwatch.GetElapsedTime(started,ended).TotalMilliseconds);
            inputWaitMs.Add(Stopwatch.GetElapsedTime(posted,started).TotalMilliseconds);
            if(failure is not null)throw failure;
            return ok;
        }
        string Snapshot()
        {
            using var c=Connect();var method=core.GetType("GmcSmeta.Core.Db.SqlServerUndo")!.GetMethods(All).Single(m=>m.Name=="Snapshot");
            var args=method.GetParameters().Select(p=>p.HasDefaultValue?p.DefaultValue:null).ToArray();args[0]=c;args[1]=null;args[2]=document;
            return (string)Get(method.Invoke(null,args),"Canonical")!;
        }
        decimal?[] ReadValues()
        {
            using var c=Connect();using var cmd=c.CreateCommand();
            cmd.CommandText="SELECT p.purchase_price FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id IN("+string.Join(",",ids.Select((_,i)=>"@p"+i))+") ORDER BY p.id";
            var doc=cmd.CreateParameter();doc.ParameterName="@doc";doc.Value=document;cmd.Parameters.Add(doc);
            for(var i=0;i<ids.Length;i++){var p=cmd.CreateParameter();p.ParameterName="@p"+i;p.Value=ids[i];cmd.Parameters.Add(p);}
            using var r=cmd.ExecuteReader();var result=new List<decimal?>();while(r.Read())result.Add(r.IsDBNull(0)?null:Convert.ToDecimal(r.GetValue(0)));return result.ToArray();
        }
        using(var verify=Connect())Require(state["Role"]!.GetValue<string>()=="Write" && verify.Database==state["Database"]!.GetValue<string>() &&
            state["Dirty"]!.GetValue<bool>()==twoClient,"BACKGROUND write fixture metadata");
        var before=Await(Task.Run(Snapshot),"before snapshot");var original=Await(Task.Run(ReadValues),"before target values");
        Require(original.Length==inputs.Length,"BACKGROUND target values available");
        if(!twoClient){state["Dirty"]=true;state["LastTab"]=tab;state["LastTargets"]=JsonSerializer.SerializeToNode(ids);
        state["ValuesBefore"]=JsonSerializer.SerializeToNode(original);state["TestInputs"]=JsonSerializer.SerializeToNode(new[]{410m,411m});
        File.WriteAllText(statePath,state.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));}
        Signal("ready");Peer("ready");
        Set("_lastPresentedCellRecovery",long.MaxValue);
        (DbConnection Connection,DbTransaction Transaction)? blocker=twoClient ? null : Await(Task.Run(()=>
        {
            var c=Connect();var tx=c.BeginTransaction();using var cmd=c.CreateCommand();cmd.Transaction=tx;
            cmd.CommandText="SELECT [value] FROM dbo.meta WITH(UPDLOCK,HOLDLOCK) WHERE [key]=N'rev'";cmd.ExecuteScalar();return (Connection:c,Transaction:tx);
        }),"take real SQL writer lock");
        bool released=false;var ticks=0;var phase="input";var pulseLast=Stopwatch.GetTimestamp();double maxInputGap=0;
        var pulses=new List<object>();var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>{ticks++;var now=Stopwatch.GetTimestamp();var gap=Stopwatch.GetElapsedTime(pulseLast,now).TotalMilliseconds;
            if(phase=="input")maxInputGap=Math.Max(maxInputGap,gap);pulses.Add(new{Phase=phase,StartedTimestamp=pulseLast,FinishedTimestamp=now,GapMs=gap});pulseLast=now;};timer.Start();
        try
        {
            var initialCount=burst?(liveDrain?15:29):2;
            for(var i=0;i<initialCount;i++)
            {
                var ok=MeasuredCommit(i);
                if(!ok)break;accepted++;
            }
            Require(accepted==initialCount,"BACKGROUND initial real cell series accepted");
            Pump(()=>Convert.ToInt32(Get(page,"_pendingWrites"))==1,"queue pending");PumpFor(150);
            phase="navigation";
            var second=accepted>=2;var secondMs=inputMs[1];
            var notYetWritten=Await(Task.Run(ReadValues),"target values while locked").SequenceEqual(original);
            var close=new CancelEventArgs();Call(page,"SaveHost_Closing",host,close);
            var other=tab=="materials"?"summary":"materials";
            ((RadioButton)page.FindName(other=="summary"?"SummaryModeTab":"MaterialsModeTab")).IsChecked=true;
            var immediate=Equals(Get(page,"_visibleEstimateMode"),other);
            if(burst)
            {
                ((RadioButton)page.FindName(tab=="materials"?"MaterialsModeTab":"SummaryModeTab")).IsChecked=true;
                if(!baselineDiagnostic)
                {
                    void Denied(string label,object? owner,string connection)
                    {
                        var denied=!Equals(Call(page,"TryPreparePendingCostResume",owner,connection),true);
                        Set("_pendingCostResumeOnAttach",false);
                        Require(denied,"BURST resume guard "+label);resumeGuardChecks.Add(label);
                    }
                    foreach(var mutation in new[]{("_serverConflict",(object)true),("_saveAwaitingReadback",(object)true),
                        ("_saveError",(object)"probe-unconfirmed"),("_pendingWrites",(object)2),
                        (tab=="materials"?"_materialsRevision":"_summaryRevision",(object)"probe-stale")})
                    {
                        var value=Get(page,mutation.Item1);Set(mutation.Item1,mutation.Item2);
                        try{Denied(mutation.Item1,host,cs);}finally{Set(mutation.Item1,value);}
                    }
                    Denied("connection",host,cs+";Application Name=other");Denied("owner",null,cs);
                    var metadata=Get(page,"_doc")!;var changed=typeof(object).GetMethod("MemberwiseClone",All)!.Invoke(metadata,null)!;
                    changed.GetType().GetProperty("Title")!.SetValue(changed,"probe-other-metadata");
                    Require(!Equals(Call(host,"TryResumePendingCostQueue",changed,page),true),"BURST changed metadata keeps normal validation");
                    resumeGuardChecks.Add("metadata");
                }
            }
            Call(host,"RetentionOpen",document==1?2:1);PumpFor(150);
            var left=!ReferenceEquals((host.FindName("PageHost") as ContentControl)?.Content,page);
            var pinned=Equals(Call(host,"RetentionContains",page),true);
            var allow=(bool)Call(page,"AcceptedCostWriteCurrent",document,cs,host.GetType().GetProperty("Undo",All)!.GetValue(null))!;
            if(burst)
            {
                var watch=Stopwatch.StartNew();Call(host,"RetentionOpen",document);
                Pump(()=>ReferenceEquals((host.FindName("PageHost") as ContentControl)?.Content,page) && page.IsLoaded,"return cached page while SQL held");
                returnMs=watch.Elapsed.TotalMilliseconds;
                pendingReturnEnabled=page.IsEnabled && Convert.ToInt32(Get(page,"_pendingWrites"))==1;
                if(pendingReturnEnabled)
                {
                    ((RadioButton)page.FindName(tab=="materials"?"MaterialsModeTab":"SummaryModeTab")).IsChecked=true;
                    phase="input";var ok=MeasuredCommit(accepted);phase="navigation";
                    if(ok)accepted++;
                }
                Console.WriteLine("BURST_PENDING_RETURN "+JsonSerializer.Serialize(new{document,accepted,pendingReturnEnabled,returnMs}));
            }
            Signal("queued");Peer("queued");
            phase="writing";
            if(blocker is {} owned){var release=Task.Run(()=>{owned.Transaction.Rollback();return true;});Await(release,"release real SQL writer lock");released=true;}
            if(liveDrain)
            {
                Pump(()=>File.Exists(Path.Combine(shared!,"release-lock")),"coordinator releases SQL for live input");
                phase="input";
                while(accepted<30)
                {
                    if(!Equals(Get(page,"_serverRevision"),originalRevision))receiptInputs++;
                    if(!MeasuredCommit(accepted))break;accepted++;PumpFor(30);
                }
                phase="writing";
            }
            Pump(()=>Convert.ToInt32(Get(page,"_pendingWrites"))==0,"accepted writes finish off-screen");
            var saved=Await(Task.Run(ReadValues),"verify saved SQL values");
            var expected=original.ToArray();for(var i=0;i<accepted;i++)expected[i]=inputs[i];
            Require(saved.SequenceEqual(expected) && Get(page,"_saveError") is null,"BACKGROUND all accepted values saved");
            Require(Convert.ToInt32(Get(Get(page,"_cellRecovery"),"Count"))==0,"BACKGROUND no false failed-input recovery");
            Signal("saved");Peer("saved");if(twoClient && role=="b")Peer("restored");
            Call(host,"RetentionOpen",document);FrameworkElement? returned=null;
            Pump(()=>
            {
                returned=(host.FindName("PageHost") as ContentControl)?.Content as FrameworkElement;
                return returned?.GetType().Name=="EstimateView" && returned.IsEnabled && Convert.ToInt32(Get(returned,"_contractId"))==document &&
                    Get(returned,"_estimate") is not null && Equals(Get(returned,"_refreshing"),false);
            },"return to saved document");
            ((RadioButton)returned!.FindName(tab=="materials"?"MaterialsModeTab":"SummaryModeTab")).IsChecked=true;
            bool Ready()=>Equals(Get(returned,"_refreshing"),false) && Convert.ToInt32(Get(returned,"_pendingWrites"))==0 &&
                Equals(Get(returned,tab=="materials"?"MaterialsSnapshotReady":"SummarySnapshotReady"),true);
            Pump(Ready,"returned cost projection");
            var undo=host.GetType().GetProperty("Undo",All)!.GetValue(null)!;
            phase="undo";
            for(var i=0;i<accepted;i++)
            {
                Require(Equals(Call(undo,"CanUndo",document),true),"BACKGROUND accepted own write has Undo");
                ((Button)returned.FindName("UndoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(Ready,"Undo receipt and readback");
            }
            Require(Await(Task.Run(ReadValues),"verify original values").SequenceEqual(original),"BACKGROUND Undo restores both target values");
            Require(Await(Task.Run(Snapshot),"after snapshot")==before,"BACKGROUND complete owned document snapshot restored");
            Signal("restored");Peer("restored");
            var closeState=new {GuardAttached=Get(page,"_saveClosingHost") is not null,
                Pending=Get(page,"_pendingWrites"),Conflict=Get(page,"_serverConflict"),Awaiting=Get(page,"_saveAwaitingReadback"),
                Error=Get(page,"_saveError"),Recovery=Get(Get(page,"_cellRecovery"),"Count")};
            Console.WriteLine("BACKGROUND_CLOSE_STATE "+JsonSerializer.Serialize(closeState));
            File.WriteAllText(Path.Combine(output,"close-state.json"),JsonSerializer.Serialize(closeState));
            var finalClose=new CancelEventArgs();
            if(closeState.GuardAttached)
            {
                Require(Equals(closeState.Conflict,false) && Equals(closeState.Awaiting,false) && closeState.Error is null &&
                    Convert.ToInt32(closeState.Pending)==0 && Convert.ToInt32(closeState.Recovery)==0,"BACKGROUND no modal-producing stale close state");
                Call(page,"SaveHost_Closing",host,finalClose);
            }
            Require(!finalClose.Cancel,"BACKGROUND no false close warning after confirmation");
            if(!twoClient){state["Dirty"]=false;state["DataRestored"]=true;File.WriteAllText(statePath,state.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));}
            Require(second && immediate && left && pinned && allow && close.Cancel && notYetWritten && ticks>=3,"BACKGROUND second input, tab/document navigation and app-close guard");
            if(burst && !baselineDiagnostic)Require(pendingReturnEnabled && accepted==30,"BURST pending return and complete input series accepted");
            if(liveDrain)Require(receiptInputs>0,"BURST further input overlaps confirmed SQL receipts");
            var result=new {Tab=tab,Document=document,Role=role,TwoClientProcesses=twoClient,ActualSqlLock=true,ActualDataGridEdits=accepted,SecondInputMs=secondMs,
                Burst=burst,BaselineDiagnostic=baselineDiagnostic,PendingReturnEnabled=pendingReturnEnabled,PendingReturnMs=returnMs,InputMs=inputMs,
                LiveDrain=liveDrain,InputsAfterOwnReceiptObserved=receiptInputs,
                InputExecutionMs=inputExecutionMs,InputWaitMs=inputWaitMs,MaxInputPulseGapMs=maxInputGap,
                ResumeGuardChecks=resumeGuardChecks,
                InputLatencyStatus=inputMs.Max()<=100 && maxInputGap<=250 ? "WITHIN_DIAGNOSTIC_LIMITS" : "NEEDS_ATTENTION",
                TabSwitchedImmediately=immediate,DocumentLeaveAllowed=left,PendingViewRetained=pinned,
                BackgroundValuesConfirmed=true,UndoRestored=true,SnapshotRestored=true,ApplicationCloseBlockedWhilePending=close.Cancel,
                ApplicationCloseAllowedAfterConfirmation=!finalClose.Cancel,DispatcherTicks=ticks,DatabaseRetained=true};
            File.WriteAllText(Path.Combine(output,"background-cost-write.json"),JsonSerializer.Serialize(result));
            File.WriteAllText(Path.Combine(output,"work-pulses.json"),JsonSerializer.Serialize(pulses));
            Console.WriteLine("BACKGROUND_COST "+JsonSerializer.Serialize(result));Console.WriteLine("PASS: BACKGROUND_COST_PROBE_COMPLETE");return 0;
        }
        finally
        {
            timer.Stop();if(blocker is {} owned){if(!released)owned.Transaction.Rollback();owned.Transaction.Dispose();owned.Connection.Dispose();}
            Call(page,"DetachSaveCloseGuard",true);
        }
    }
}
