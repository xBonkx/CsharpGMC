using System.Data;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Fresh disposable test copy only. Create the tiny independent ordinary
// family before runtime installation; never seed a deletion receipt. The
// source deletion uses the real typed adapter, then the actual shell menu
// and owned TrashWindow perform the irreversible Forget operation.
internal static class RuntimeStageForgetUiChecks
{
    private const string Database="GmcSmetaPilot_Test_Dot_StageForgetUI_20261226";
    private static readonly Guid DatabaseId=Guid.Parse("e28388be-a2e6-4f9e-817d-33267d1b4ceb");
    private const string Number="S01-STAGE-FORGET-QA",ParentName="S01 QA Stage Forget Parent",RemoveName="S01 QA Stage Forget A",KeepName="S01 QA Stage Forget B";
    private const long Owner=12,Company=2;
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static string Env(string name)=>Environment.GetEnvironmentVariable(name)??throw new InvalidOperationException("Missing "+name);
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("STAGE_FORGET_UI: "+why);}
    private static SqlRuntimeInstallTarget Target()
    {
        Need(Env("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Guid.Parse(Env("GMC_INPUT_DATABASE_GUID"))==DatabaseId,"exact disposable copy required");
        var target=new SqlRuntimeInstallTarget(Env("GMC_SMETA_SQL_CONNECTION"),Environment.MachineName,Database,DatabaseId);
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();target.RequireIdentity(conn);return target;
    }
    private static long Int(SqlDataReader reader,int ordinal)=>Convert.ToInt64(reader.GetValue(ordinal),System.Globalization.CultureInfo.InvariantCulture);
    internal static int Seed()
    {
        try
        {
            var target=Target();using var conn=new SqlConnection(target.ConnectionString);conn.Open();
            using var tx=conn.BeginTransaction(IsolationLevel.Serializable);target.RequireIdentity(conn,tx);
            using(var check=new SqlCommand("""
                SELECT CASE WHEN OBJECT_ID(N'dbo.gmc_write_adapters',N'U') IS NULL AND OBJECT_ID(N'dbo.gmc_write_operations',N'U') IS NULL
                    AND (SELECT COUNT_BIG(*) FROM dbo.trash)=39
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts WITH(HOLDLOCK) WHERE number=@number)
                    AND EXISTS(SELECT 1 FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id WHERE c.id=38 AND c.object_id=12
                        AND c.company_id=2 AND c.kind=N'kp' AND c.agreement_id IS NULL AND c.stage_of IS NULL AND c.locked=0 AND o.archived=0 AND o.form=N'')
                    THEN 1 ELSE 0 END;
                """,conn,tx))
            {check.Parameters.AddWithValue("@number",Number);Need(Convert.ToInt32(check.ExecuteScalar())==1,"fresh pre-runtime fixture required; do not reseed");}
            long Add(string name,long? parent,int? stageNo,int quantity)
            {
                using var head=new SqlCommand("""
                    INSERT dbo.contracts(object_id,kind,name,number,[date],vat_rate,smr_amount,transport_amount,source_file,source_sheet,[order],created_at,
                        company_id,smr_mode,smr_percent,note,stage_of,stage_no,m2_mode,pnr_amount,locked,locked_by,stage_rest,form,kp_phase,ks_site_part,discount_percent,annex_number)
                    VALUES(12,N'kp',@name,@number,N'26.12.2026',22,0,0,N'',N'',(SELECT COALESCE(MAX([order]),0)+1 FROM dbo.contracts WHERE object_id=12),
                        SYSDATETIME(),2,N'sum',0,N'',@parent,@stage,N'',0,0,N'',0,N'',N'volumes',N'',0,N'');
                    SELECT CONVERT(bigint,SCOPE_IDENTITY());
                    """,conn,tx);
                head.Parameters.AddWithValue("@name",name);head.Parameters.AddWithValue("@number",Number);
                head.Parameters.Add("@parent",SqlDbType.BigInt).Value=(object?)parent??DBNull.Value;
                head.Parameters.Add("@stage",SqlDbType.BigInt).Value=(object?)stageNo??DBNull.Value;
                long id=Convert.ToInt64(head.ExecuteScalar());Need(id>0,"generated synthetic root missing");
                using var body=new SqlCommand("""
                    INSERT dbo.systems(contract_id,name,[order],parent_id,smr_amount,stage_sys_src,heading,source_num)
                    VALUES(@id,N'S01 QA independent section',1,NULL,0,NULL,N'',N'');
                    DECLARE @system bigint=CONVERT(bigint,SCOPE_IDENTITY());
                    INSERT dbo.positions(system_id,parent_id,catalog_item_id,num,name,unit,qty,price,purchase_price,note,extra_json,source_row,[order],out_of_kp,formulas,stage_src,area_manual,work_price,work_sell,work_cost)
                    VALUES(@system,NULL,NULL,N'1',N'S01 QA independent row',N'шт',@qty,10,NULL,N'',N'{}',NULL,1,0,N'{}',NULL,NULL,NULL,NULL,NULL);
                    SELECT CONVERT(bigint,SCOPE_IDENTITY());
                    """,conn,tx);
                body.Parameters.AddWithValue("@id",id);body.Parameters.AddWithValue("@qty",(double)quantity);
                Need(Convert.ToInt64(body.ExecuteScalar())>0,"generated synthetic position missing");return id;
            }
            var parent=Add(ParentName,null,null,3);var remove=Add(RemoveName,parent,1,1);var keep=Add(KeepName,parent,2,2);
            tx.Commit();Console.WriteLine($"STAGE_FORGET_SEED parent={parent} remove={remove} keep={keep} independent_positive=true no_seed_journal=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
    private sealed record NativeRow(long Id,long System,long Position,long? Parent,long? No,string Name,double Quantity);
    private static NativeRow[] ReadFamily(string cs,string nonce)
    {
        using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("""
            SELECT c.id,s.id,p.id,c.stage_of,c.stage_no,c.name,p.qty
            FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id JOIN dbo.systems s ON s.contract_id=c.id JOIN dbo.positions p ON p.system_id=s.id
            WHERE c.number=@number AND c.object_id=12 AND c.company_id=2 AND c.kind=N'kp' AND c.form=N'' AND c.smr_mode=N'sum'
                AND c.locked=0 AND c.stage_rest=0 AND c.stage_sum IS NULL AND c.agreement_id IS NULL AND c.base_contract_id IS NULL AND o.archived=0
                AND c.smr_amount=0 AND c.transport_amount=0 AND c.pnr_amount=0 AND c.discount_percent=0 AND c.vat_rate=22
                AND s.parent_id IS NULL AND s.stage_sys_src IS NULL AND p.parent_id IS NULL AND p.stage_src IS NULL AND p.catalog_item_id IS NULL
                AND p.qty>0 AND p.price=10 AND p.out_of_kp=0 AND p.area_manual IS NULL AND p.formulas=N'{}' AND p.extra_json=N'{}'
                AND (SELECT COUNT(*) FROM dbo.systems z WHERE z.contract_id=c.id)=1
                AND (SELECT COUNT(*) FROM dbo.positions z WHERE z.system_id=s.id)=1
                AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id)
            ORDER BY c.stage_no;
            """,c);cmd.Parameters.AddWithValue("@number",Number);using var r=cmd.ExecuteReader();var list=new List<NativeRow>();
        while(r.Read())list.Add(new(Int(r,0),Int(r,1),Int(r,2),r.IsDBNull(3)?null:Int(r,3),r.IsDBNull(4)?null:Int(r,4),r.GetString(5),r.GetDouble(6)));
        return list.ToArray();
    }
    // Test-only native comparison of the live tables and every other trash
    // row, excluding exactly the three removed synthetic identities and our
    // target trash ID, never returning copied private values in test output.
    private static string[] Retained(string cs,string nonce,NativeRow removed,long trash)
    {
        using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=c.BeginTransaction(IsolationLevel.Snapshot);
        var tables=new (string,string)[]{("contracts","id<>@contract"),("systems","id<>@system"),("positions","id<>@position"),
            ("acts","1=1"),("act_lines","1=1"),("objects","1=1"),("agreements","1=1"),("companies","1=1"),("trash","id<>@trash")};
        var result=new List<string>();foreach(var (table,filter) in tables)
        {
            using var cmd=new SqlCommand($"SELECT CONVERT(varchar(64),HASHBYTES('SHA2_256',(SELECT * FROM dbo.[{table}] WHERE {filter} ORDER BY id FOR JSON PATH,INCLUDE_NULL_VALUES)),2);",c,tx);
            cmd.Parameters.AddWithValue("@contract",removed.Id);cmd.Parameters.AddWithValue("@system",removed.System);
            cmd.Parameters.AddWithValue("@position",removed.Position);cmd.Parameters.AddWithValue("@trash",trash);
            var digest=cmd.ExecuteScalar();Need(digest is string {Length:64},"native retained table fingerprint missing: "+table);result.Add((string)digest!);
        }
        tx.Commit();return result.ToArray();
    }
    private static long Count(string cs,string nonce,string sql)
    {using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand(sql,c);return Convert.ToInt64(cmd.ExecuteScalar());}
    private static object? Member(object? value,string name)=>value?.GetType().GetField(name,Members)?.GetValue(value)??value?.GetType().GetProperty(name,Members)?.GetValue(value);
    private static T Wait<T>(Task<T> task,string label){Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {if(root is T value)yield return value;for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return child;}
    private static void Click(Button button){Need(button.IsEnabled&&button.IsVisible,"actual button unavailable: "+button.Name);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
    private static long ReadTrashId(string cs,string nonce,SqlStageDeleteCommand deletion,NativeRow removed)
    {
        using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("""
            SELECT details FROM dbo.change_log WHERE entity=N'contract' AND entity_id=@id AND contract_id=@id AND object_id IS NULL AND action=N'delete' AND CHARINDEX(@marker,details)>0;
            """,c);string marker=$" | S1:{deletion.Intent.OperationId:N}:trash:";cmd.Parameters.AddWithValue("@id",removed.Id);cmd.Parameters.AddWithValue("@marker",marker);
        using var r=cmd.ExecuteReader();Need(r.Read(),"actual deletion audit absent");string detail=r.GetString(0);int offset=detail.LastIndexOf(marker,StringComparison.Ordinal);
        Need(offset>=0&&long.TryParse(detail.AsSpan(offset+marker.Length),out _)&&!r.Read(),"ambiguous exact deletion audit");return long.Parse(detail.AsSpan(offset+marker.Length));
    }
    private sealed record Journal(Guid Operation,Guid Session,byte[] Fingerprint,int Version,byte Outcome,byte[] Receipt);
    private static Journal ForgetJournal(string cs,string nonce,Guid deletion)
    {
        using var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var cmd=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE operation_id<>@deletion;
            """,c);cmd.Parameters.AddWithValue("@deletion",deletion);using var r=cmd.ExecuteReader();Need(r.Read(),"actual Forget journal absent");
        var j=new Journal(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),r.GetInt32(3),r.GetByte(4),(byte[])r.GetValue(5));Need(!r.Read(),"extra journal operation");return j;
    }
    internal static int Run()
    {
        Application? app=null;MainWindow? window=null;
        try
        {
            Console.OutputEncoding=System.Text.Encoding.UTF8; // preserve real prompt quotes in QA diagnostics only
            var target=Target();string cs=target.ConnectionString,deployment=Env("GMC_COST_DEPLOYMENT");Guid epoch=Guid.Parse(Env("GMC_COST_EPOCH"));
            Need(Guid.TryParseExact(deployment,"N",out _)&&epoch!=Guid.Empty,"actual installed exact deployment/epoch required");
            using var lease=SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,default).GetAwaiter().GetResult();
            string nonce=lease.Nonce;
            if(Environment.GetEnvironmentVariable("GMC_INPUT_STAGE_FORGET_CONTINUE")!="1")
            {
                Need(Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==0,"fixture already used; no replay");
                var initialFamily=ReadFamily(cs,nonce);Need(initialFamily.Length==3&&initialFamily[0].Name==ParentName&&initialFamily[1].Name==RemoveName&&initialFamily[2].Name==KeepName&&
                    initialFamily[0].Parent is null&&initialFamily[0].No is null&&initialFamily[1].Parent==initialFamily[0].Id&&initialFamily[2].Parent==initialFamily[0].Id&&initialFamily[1].No==1&&initialFamily[2].No==2&&
                    initialFamily.Select(r=>r.Quantity).SequenceEqual(new[]{3d,1d,2d}),"exact positive ordinary independent family missing");
                var initialParent=initialFamily[0];var initialRemoved=initialFamily[1];var initialSibling=initialFamily[2];
                var initialRetained=Retained(cs,nonce,initialRemoved,0);var initialTrash=Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.trash;");
                var original=SqlStageDeleteCommand.CaptureOwnedSchema32Async(cs,nonce,initialParent.Id,initialRemoved.Id).GetAwaiter().GetResult();
                Need(original.Proof.Systems==1&&original.Proof.Positions==1&&original.Context.Group.AgreementId is null&&
                    original.Context.Group.Members.Select(m=>m.Id).Order().SequenceEqual(new[]{initialRemoved.Id,initialSibling.Id}.Order())&&
                    !original.Context.Financial.Money.HasProtectedDocuments&&original.Context.Financial.Money.Stages.All(s=>!s.Rest&&!s.Locked&&s.Target.Value is null),"native source deletion refused; no DML");
                Guid initialDeleteSession=Guid.NewGuid();var delete=SqlStageDeleteCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),initialDeleteSession);
                Need(delete.Intent.Changes.Count==3,"source deletion would recompute live parent money; refused");
                var result=SqlWriteExecutor.ExecutePrepared(cs,SqlWriteExecutor.Prepare(delete.Intent,delete));
                if(result.State==SqlWriteExecutionState.Unconfirmed)result=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,delete.Intent); // never resend
                var deleteReceipt=SqlWriteReceipt.RequireConfirmed(initialDeleteSession,delete.Intent,result);
                using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
                {var actual=delete.ReadReceiptValues(c,tx,default);Need(deleteReceipt.Changes.Count==3&&deleteReceipt.Changes.All(ch=>actual.TryGetValue(ch.Target,out var value)&&value.Equals(ch.After)),"exact native source deletion receipt mismatch");tx.Commit();}
                long initialTrashId=ReadTrashId(cs,nonce,delete,initialRemoved);
                Need(ReadFamily(cs,nonce).SequenceEqual(new[]{initialParent,initialSibling})&&Retained(cs,nonce,initialRemoved,initialTrashId).SequenceEqual(initialRetained)&&
                    Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==1&&Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.trash;")==initialTrash+1,"actual delete did not preserve all other native rows");
                Console.WriteLine($"STAGE_FORGET_DELETE native_api=true operation={delete.Intent.OperationId:D} trash={initialTrashId} retained_exact=true");Console.Out.Flush();
                // One BeginLaunch per process: never start the next runtime
                // lease in this same process and never re-submit the deletion.
                return 0;
            }
            // Exactly the known committed source attempt from the first
            // process, not a replay or a guessed deletion/fixture identity.
            Guid deleteOperation=Guid.Parse("ef166013-b4b1-48cd-ad1c-9cf6d0110365"),deleteSession=Guid.Parse("9bc2063f-b48d-45df-aa44-a9f5de3f0553");
            const long trashId=54,oldId=40076;
            Need(Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==1&&Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.trash;")==40,
                "exact known source journal/trash required; do not replay");
            var family=ReadFamily(cs,nonce);
            Need(family.Length==2&&family[0].Id==40075&&family[0].Name==ParentName&&family[0].Parent is null&&family[0].Quantity==3d&&
                family[1].Id==40077&&family[1].Name==KeepName&&family[1].Parent==40075&&family[1].No==2&&family[1].Quantity==2d,
                "exact retained parent/ordinary sibling native image missing");
            var parent=family[0];var sibling=family[1];NativeRow removed;SqlServerTrash.StageForgetBasis sourceProof;
            using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
            {
                using var record=SqlServerTrash.ReadStageRestoreRecord(c,tx,trashId);
                sourceProof=SqlServerTrash.ReadStageForget(c,tx,record,epoch,false,default);
                var shape=SqlServerTrash.RequireStageForgetEnvelope(sourceProof.Envelope);
                Need(sourceProof.DeleteOperation==deleteOperation&&sourceProof.DeleteSession==deleteSession&&
                    shape.OldId==oldId&&shape.Parent==parent.Id&&shape.ObjectId==Owner&&shape.CompanyId==Company&&shape.HasNonzeroQuantity&&
                    shape.Systems.Length==1&&shape.Positions.Length==1&&record.Entry.Rows==1&&sourceProof.Stage.Snapshot.OldId==oldId&&
                    sourceProof.Deletion.BeforeMembership==SqlStageDeleteCommand.MembershipIds(new[]{oldId,sibling.Id})&&
                    sourceProof.Deletion.AfterMembership==SqlStageDeleteCommand.MembershipIds(new[]{sibling.Id})&&!sourceProof.Deletion.RecomputedParent,
                    "known native source receipt or historical membership changed; refuse Forget");
                removed=new(oldId,shape.Systems[0],shape.Positions[0],parent.Id,1,RemoveName,1d);tx.Commit();
            }
            var retained=Retained(cs,nonce,removed,trashId);const long beforeTrash=39;
            Need(!lease.Documents.Any(d=>d.Id==oldId)&&lease.Documents.Any(d=>d.Id==parent.Id)&&lease.Documents.Any(d=>d.Id==sibling.Id),"new real shell owner stale after source deletion");
            Console.WriteLine($"STAGE_FORGET_CONTINUE exact_source={deleteOperation:D} trash={trashId} durable_membership_verified=true no_replay=true");Console.Out.Flush();
            app=Program.CreateApplication();GridEditInteraction.Install();
            window=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            window.InitializeWorkspaceNavigation();window.Show();Need(Wait(window.InitializeWorkspaceAsync(offerRetry:false),"actual runtime workspace"),"workspace startup failed");
            var owner=window;var host=(ContentControl)owner.FindName("PageHost");var menu=(MenuItem)owner.FindName("MainMenuItem");
            var item=menu.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Корзина (удалённые карточки и документы)…"));
            Need(host.Content is not EstimateView&&item.IsEnabled&&Equals(Member(owner,"ScopedShellNonce"),nonce),"actual shell trash route unavailable");
            Guid shellSession=(Guid)Member(owner,"_shellTrashSession")!;
            SqlTrashForgetCommand.Original? selected=null;Guid? targetAttempt=null;
            void ObserveTargetPending()
            {
                // Observe the actual shell's immutable native dispatch, never
                // synthesize a replacement operation. Its ID correlates the
                // separately captured database-filtered SQL error evidence.
                if(Member(owner,"_shellTrashPending") is not {} pending ||
                    Member(pending,"Command") is not SqlWritePreparedCommand {Adapter:SqlTrashForgetCommand} command)return;
                var intent=command.Intent;
                Need(intent.ClientSessionId==shellSession&&intent.Changes.Count==1&&intent.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Trash,trashId,"snapshot"),
                    "actual pending target identity differs from exact Forget selection");
                if(targetAttempt is not null){Need(targetAttempt==intent.OperationId,"unexpected second target attempt");return;}
                targetAttempt=intent.OperationId;
                Console.WriteLine($"STAGE_FORGET_TARGET_ADMITTED operation={targetAttempt:D} session={shellSession:D} fingerprint={intent.RequestFingerprint}");Console.Out.Flush();
            }
            Console.WriteLine($"STAGE_FORGET_SHELL_READY page={host.Content?.GetType().Name??"none"} menu_enabled={item.IsEnabled} nonce_current={Equals(Member(owner,"ScopedShellNonce"),nonce)}");Console.Out.Flush();
            // Exact themed WPF prompts owned by our own test window, never
            // answer other dialogs. First decline actual confirmation to prove
            // no mutation; then accept exact same selected native entry.
            void Dialog(bool accept,bool reopen=false)
            {
                TrashWindow? trash=null;bool clicked=false,answered=false,finished=false;Exception? failure=null;
                string mode=reopen?"reopen":accept?"accept":"cancel",lastState="not dispatched";
                void Trace(string phase,string detail="")
                {
                    string text=$"STAGE_FORGET_UI_PHASE mode={mode} phase={phase} {detail}";
                    if(text==lastState)return;lastState=text;Console.WriteLine(text);Console.Out.Flush();
                }
                string ShellState()=> $"busy={Member(owner,"_shellTrashBusy")} pending={Member(owner,"_shellTrashPending") is not null} status={((TextBlock)owner.FindName("StatusText")).Text}";
                string OwnWindows()=>string.Join(" | ",Application.Current.Windows.OfType<Window>()
                    .Where(w=>w.IsVisible&&(ReferenceEquals(w.Owner,owner)||trash is not null&&ReferenceEquals(w.Owner,trash)))
                    .Select(w=>$"{w.GetType().Name}:{w.Title}:loaded={w.IsLoaded}"));
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                // The worker never inspects WPF or other processes; only log a
                // last state already captured on this test's dispatcher. Exit
                // this exact disposable test process if any unexpected modal
                // remains. Do not answer an unrelated warning or retry writes.
                using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("STAGE_FORGET_UI modal watchdog; no retry or unrelated dialog dismissed; last="+lastState);Environment.Exit(1);},null,TimeSpan.FromSeconds(60),Timeout.InfiniteTimeSpan);
                timer.Tick+=(_,_)=>
                {
                    try
                    {
                        ObserveTargetPending();
                        trash??=Application.Current.Windows.OfType<TrashWindow>().SingleOrDefault(w=>ReferenceEquals(w.Owner,owner)&&w.IsVisible);
                        if(trash is null){Trace("await_trash",ShellState()+" owned="+OwnWindows());return;}
                        var grid=(DataGrid)trash.FindName("TrashGrid");var button=(Button)trash.FindName("ForgetButton");
                        if(!clicked)
                        {
                            var loading=Member(trash,"_loadCancellation") is not null;
                            var floor=Member(trash,"_scopedDisplayedCursor") is SqlWriteFeedCursor displayed?displayed:null;
                            Trace("actual_trash",$"loaded={trash.IsLoaded} owner_exact={ReferenceEquals(trash.Owner,owner)} grid={grid.Items.Count} loading={loading} cursor={floor is not null} partial={floor?.IsPartial} enabled={button.IsEnabled} owned={OwnWindows()}");
                            if(!trash.IsLoaded||loading||floor is null||floor.IsPartial)return;
                            var row=grid.Items.Cast<object>().SingleOrDefault(r=>Member(r,"Entry") is SqlServerTrash.TrashEntry entry&&entry.Id==trashId);
                            if(reopen){Need(row is null,"forgotten entry still in actual reopened list");clicked=true;answered=true;Trace("reopened_absence",$"grid={grid.Items.Count}");trash.Close();return;}
                            var entry=Member(row,"Entry") as SqlServerTrash.TrashEntry;
                            Trace("exact_candidate",$"found={entry is not null} id={entry?.Id} parent={entry?.StageOf} rows={entry?.Rows} candidate={entry?.StageForgetCandidate}");
                            Need(row is not null&&entry is {StageForgetCandidate:true,Rows:1}&&entry.StageOf==parent.Id,"actual native trash row not supported");
                            grid.SelectedItem=row;grid.ScrollIntoView(row);grid.UpdateLayout();Need(button.IsEnabled&&ReferenceEquals(grid.SelectedItem,row),"real Forget button disabled or selection differs");
                            clicked=true;Trace("forget_button_selected",$"id={entry.Id} enabled={button.IsEnabled} visible={button.IsVisible}");
                            // Run the actual routed click independently of the
                            // diagnostic ticker: a synchronous nested modal
                            // must never suspend the ticker that answers it.
                            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>
                            {
                                try{Trace("forget_button_dispatched");Click(button);}catch(Exception ex){failure=ex;}
                            }));return;
                        }
                        if(!answered&&!reopen)
                        {
                            var owned=Application.Current.Windows.OfType<Window>().Where(w=>ReferenceEquals(w.Owner,trash)&&w.IsVisible).ToArray();
                            var prompt=owned.SingleOrDefault(w=>w.Title=="Удалить навсегда");
                            if(prompt is null)
                            {
                                string diagnostic=string.Join(" | ",owned.Select(w=>$"{w.Title}: {string.Join(" / ",Visuals<TextBlock>(w).Select(t=>t.Text))}"));
                                Trace("await_exact_prompt",$"loading={Member(trash,"_loadCancellation") is not null} selected={(Member(grid.SelectedItem,"Entry") as SqlServerTrash.TrashEntry)?.Id} owned={diagnostic}");return;
                            }
                            var displayedRow=grid.SelectedItem;
                            var entry=(SqlServerTrash.TrashEntry)Member(displayedRow,"Entry")!;
                            var title=Member(displayedRow,"Title") as string;
                            var objectName=Member(displayedRow,"ObjectName") as string;
                            var rows=Member(displayedRow,"RowsText") as string;
                            Need(entry.Id==trashId&&entry.StageOf==parent.Id&&entry.Rows==1&&title==entry.Title&&objectName==entry.ObjectName&&rows=="1",
                                "actual immutable display row does not match the exact native entry");
                            string message=$"Удалить навсегда «{title}»?\nКарточка: {objectName}. Позиций: {rows}.\n"+
                                "Неподписанный этап уже удалён. Исходное КП и его этапы не изменятся. Снимок будет удалён без возможности возврата. Связанные архивы и файлы проверяются на сервере. При изменении исходных данных операция будет отклонена.";
                            var promptText=Visuals<TextBlock>(prompt).Select(t=>t.Text).ToArray();
                            if(!prompt.IsLoaded)return;
                            // WPF's rendered TextBlock may expose CRLF instead
                            // of the LF literals in the production builder.
                            // Match every other character exactly (incl. quotes,
                            // selected native document title and owner text).
                            bool exact=promptText.Any(t=>string.Equals(t.Replace("\r\n","\n",StringComparison.Ordinal),message,StringComparison.Ordinal));
                            Trace("actual_owned_prompt",$"title={prompt.Title} exact={exact} text={string.Join(" / ",promptText)}");
                            if(!exact)Console.WriteLine("STAGE_FORGET_EXPECTED_PROMPT_JSON "+System.Text.Json.JsonSerializer.Serialize(message));
                            Need(entry.Id==trashId&&exact,"wrong irreversible confirmation; not answered");
                            var yes=Visuals<Button>(prompt).Single(b=>Equals(b.Content,"Да"));var no=Visuals<Button>(prompt).Single(b=>Equals(b.Content,"Нет"));
                            Need(!yes.IsDefault&&no.IsDefault,"irreversible confirmation must default to No");answered=true;Trace("answer_exact_prompt",$"yes={accept} default_no={no.IsDefault}");Click(accept?yes:no);return;
                        }
                        if(answered&&!accept&&!reopen&&trash.IsVisible&&Member(trash,"_loadCancellation") is null){Trace("close_after_decline");trash.Close();return;}
                        if(answered&&!trash.IsVisible)
                        {
                            if(accept&&!reopen)selected=trash.ScopedForgetSelection;finished=true;Trace("dialog_closed",$"accepted={selected is not null} {ShellState()}");timer.Stop();
                        }
                    }
                    catch(Exception ex){failure=ex;Trace("diagnostic_error",ex.ToString()+" owned="+OwnWindows());timer.Stop();if(trash is {IsVisible:true}&&Application.Current.Windows.OfType<Window>().All(w=>!ReferenceEquals(w.Owner,trash)||!w.IsVisible))trash.Close();}
                };
                // Open the existing real menu item rather than sending a routed
                // event to a detached invisible item; its automation provider
                // invokes the production Click handler, not a private command.
                menu.IsSubmenuOpen=true;owner.UpdateLayout();Program.PumpUntil(()=>item.IsVisible&&item.IsEnabled,"actual Trash menu opened");
                var invoker=new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke) as IInvokeProvider;
                Need(invoker is not null,"actual Trash menu has no Invoke pattern");
                timer.Start();try{Trace("menu_dispatched",ShellState());invoker!.Invoke();Program.PumpUntil(()=>finished||failure is not null,"actual shell TrashWindow modal");}
                finally{timer.Stop();}
                if(failure is not null)throw new InvalidOperationException("actual owned trash dialog failed",failure);
                Need(finished&&answered&&clicked,"actual trash gesture incomplete");
                Program.PumpUntil(()=>{ObserveTargetPending();return Member(owner,"_shellTrashBusy") is false&&Member(owner,"_shellTrashPending") is null;},"actual shell FIFO settled");Trace("shell_settled",ShellState());
            }
            Dialog(false);
            Need(Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==1&&Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.trash;")==beforeTrash+1&&
                Retained(cs,nonce,removed,trashId).SequenceEqual(retained),"No confirmation changed native data");
            Dialog(true);
            Need(selected is {Stage:{ } witness}&&selected.Entry.Id==trashId&&witness.DeleteOperation==deleteOperation&&witness.DeleteSession==deleteSession&&
                witness.RequestHash==sourceProof.RequestHash&&witness.NativeDigest==sourceProof.NativeDigest&&witness.FamilyDigest==sourceProof.FamilyDigest&&witness.Deletion.BeforeMembership==SqlStageDeleteCommand.MembershipIds(new[]{removed.Id,sibling.Id})&&
                witness.Deletion.AfterMembership==SqlStageDeleteCommand.MembershipIds(new[]{sibling.Id})&&!witness.Deletion.RecomputedParent,
                "actual accepted selection lacks exact original native deletion/membership witness");
            if(Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==1)
            {
                Need(ReadFamily(cs,nonce).SequenceEqual(new[]{parent,sibling})&&Retained(cs,nonce,removed,trashId).SequenceEqual(retained)&&
                    Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.trash;")==beforeTrash+1&&
                    Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.trash WHERE id=54;")==1,"missing target receipt with changed current image; no retry");
                Console.Error.WriteLine($"STAGE_FORGET_TARGET_NO_RECEIPT operation={targetAttempt} exact_retained_unchanged=true source_journal_only=true trash54_present=true no_retry=true shell_status={((TextBlock)owner.FindName("StatusText")).Text}");
                return 1; // failure evidence, never report Code Done or repeat this operation
            }
            var journal=ForgetJournal(cs,nonce,deleteOperation);
            Need(targetAttempt is null||targetAttempt==journal.Operation,"actual shell target operation differs from journal");
            var forget=SqlTrashForgetCommand.CreateOwnedSchema32(nonce,selected!,journal.Operation,journal.Session);
            Need(journal.Session==shellSession&&journal.Outcome==1&&journal.Version==SqlWriteReceiptCodec.Version&&journal.Fingerprint.SequenceEqual(Convert.FromHexString(forget.Intent.RequestFingerprint)),"exact actual shell journal fingerprint/session mismatch");
            var receipt=SqlWriteReceiptCodec.Decode(journal.Receipt,forget.Intent);Need(receipt.Changes.Count==1&&receipt.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Trash,trashId,"snapshot")&&
                receipt.Changes[0].Before.MatchesNative(selected!.Digest)&&receipt.Changes[0].After.MatchesNative(null),"not an exact trash-only terminal receipt");
            using(var c=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))using(var tx=c.BeginTransaction(IsolationLevel.Snapshot))
            {var actual=forget.ReadReceiptValues(c,tx,default);Need(actual.Count==1&&actual[receipt.Changes[0].Target].MatchesNative(null),"immutable exact native Forget audit missing");tx.Commit();}
            Need(ReadFamily(cs,nonce).SequenceEqual(new[]{parent,sibling})&&Retained(cs,nonce,removed,trashId).SequenceEqual(retained)&&Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.trash;")==beforeTrash&&
                Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==2,"Forget changed live family or other trash");
            Dialog(false,reopen:true);
            Need(Count(cs,nonce,"SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;")==2&&Retained(cs,nonce,removed,trashId).SequenceEqual(retained),"reopen touched native data");
            window.Close();window=null;Console.WriteLine("STAGE_FORGET_UI_RESULT source_delete_api=true routed_forget=true default_no_cancel=true exact_original_membership=true native_receipt_trash_only=true immutable_audit=true retained_native_exact=true reopened_entry_absent=true operations=2 irreversible_no_undo=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{if(window is {IsVisible:true}&&Member(window,"_shellTrashPending") is null&&Member(window,"_shellTrashBusy") is false)window.Close();app?.Shutdown();}
    }
}
