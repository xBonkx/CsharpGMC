using System.Collections;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// R32.01 bounded ordinary workshop request; synthetic unique supplier AD.
internal static class RuntimeProcurementShopRequestChecks
{
    const string Root=@"D:\GMC-S01-Dot-Cache-20261226\procurement-shop-fixture-2812ad";
    const string Database="GmcSmetaPilot_Test_Dot_ProcurementShop_20261228AD";
    const string Deployment="9bee1041a7d848398500080a026152bf";
    static readonly Guid DatabaseId=Guid.Parse("370a463e-300e-475f-b166-aca21deb1d25");
    static readonly Guid Epoch=Guid.Parse("24d90f44-23de-4387-b213-8362d1f33576");
    const int ObjectId=30021,DocumentId=40075,AgreementId=10013;
    const long First=81363,Second=81364,FirstProc=4662,SecondProc=4663,Peer=81362,Shop=52;
    const string Request="QA-AD",Order="цех QA-AD";
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("OWNED_SHOP_REQUEST "+message);}
    static object? Member(object target,string key)=>target.GetType().GetField(key,Members)?.GetValue(target)??target.GetType().GetProperty(key,Members)?.GetValue(target);
    static T Field<T>(object target,string key)=>(T)(Member(target,key)??throw new InvalidOperationException("Missing "+key));
    static T Named<T>(FrameworkElement owner,string key) where T:class=>owner.FindName(key) as T??throw new InvalidOperationException("Missing "+key);
    static T Wait<T>(Task<T> task,string label){Program.PumpUntil(()=>task.IsCompleted,label);return task.GetAwaiter().GetResult();}
    static void Click(Button b){Need(b.IsEnabled&&b.IsVisible&&b.IsLoaded,"button unavailable");b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));}
    static string ExactConnection(string manifest)
    {
        Need(Path.GetFullPath(manifest)==Path.Combine(Root,"approved-target.json")&&Environment.MachineName=="WIN-03810OJ4GLM"&&
            Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            !File.Exists(Path.Combine(Root,"wpf-attempt.json")),"private exact fresh fixture required");
        using var t=JsonDocument.Parse(File.ReadAllText(manifest));
        using var i=JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"runtime-evidence","installation-status.json")));
        string Text(JsonDocument d,string k)=>d.RootElement.GetProperty(k).GetString()??"";
        Need(Text(t,"Database")==Database&&Text(t,"Server")==Environment.MachineName&&Guid.Parse(Text(t,"DatabaseGuid"))==DatabaseId&&
            Text(i,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(i,"Database")==Database&&Guid.Parse(Text(i,"DatabaseGuid"))==DatabaseId&&
            Text(i,"Deployment")==Deployment&&Guid.Parse(Text(i,"Epoch"))==Epoch&&i.RootElement.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"installation identity mismatch");
        var cs=Text(t,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,Environment.MachineName,Database,DatabaseId);
        using var conn=new SqlConnection(target.ConnectionString);conn.Open();target.RequireIdentity(conn);return cs;
    }
    sealed record Journal(Guid Operation,Guid Session,byte[] Hash,byte[] Receipt);
    sealed record Native(string Graph,SqlWriteValue[][] Selected,SqlWriteValue[][] Audit,Journal[] Journal);
    static Native Read(string cs)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,Deployment);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,Deployment);
        using(var owner=new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql,conn,tx)){owner.Parameters.Add("@id",SqlDbType.BigInt).Value=DocumentId;using var reader=owner.ExecuteReader();var identity=SqlSectionIdentity.ReadOwned(reader,DocumentId,default);Need(!reader.NextResult()&&identity.ObjectId==ObjectId&&identity.AgreementId==AgreementId&&identity.Kind=="main"&&identity.ProtocolEpoch==Epoch&&!identity.Locked&&identity.StageOf is null,"exact legal owner witness absent");}
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects WHERE id=@obj;
            SELECT * FROM dbo.contracts WHERE id=@doc;
            SELECT id,object_id,number,agreement_date,company_id,contractor_full,contractor_post,contractor_name,subject,works_start,works_end,customer_full,customer_address,cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,archived,created_utc,CONVERT(varchar(16),row_version,2) FROM dbo.agreements WHERE object_id=@obj ORDER BY id;
            SELECT * FROM dbo.agreement_migration_links WHERE document_id=@doc ORDER BY document_id;
            SELECT * FROM dbo.systems WHERE contract_id=@doc ORDER BY id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY pr.id;
            SELECT * FROM dbo.suppliers ORDER BY id;
            SELECT * FROM dbo.shipments WHERE object_id=@obj ORDER BY id;
            SELECT sl.* FROM dbo.shipment_lines sl JOIN dbo.positions p ON p.id=sl.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY sl.id;
            SELECT m.* FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY m.id;
            SELECT * FROM dbo.acts WHERE contract_id=@doc ORDER BY id;
            SELECT id,position_id,supplier_id,source,stage,order_ref,updated_at,updated_by FROM dbo.procurement WHERE id IN(@pa,@pb) ORDER BY id;
            SELECT id,entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log WHERE entity=N'procurement' AND entity_id IN(@a,@b) ORDER BY id;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=ObjectId;cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=DocumentId;cmd.Parameters.Add("@pa",SqlDbType.BigInt).Value=FirstProc;cmd.Parameters.Add("@pb",SqlDbType.BigInt).Value=SecondProc;cmd.Parameters.Add("@a",SqlDbType.BigInt).Value=First;cmd.Parameters.Add("@b",SqlDbType.BigInt).Value=Second;
        using var r=cmd.ExecuteReader();SqlWriteValue[][] Rows(bool skipSelectedFields=false){var list=new List<SqlWriteValue[]>();while(r.Read()){var selected=skipSelectedFields&&(r.GetInt64(r.GetOrdinal("id")) is FirstProc or SecondProc);list.Add(Enumerable.Range(0,r.FieldCount).Where(j=>!selected||r.GetName(j) is not("supplier_id" or "source" or "stage" or "order_ref" or "updated_at" or "updated_by")).Select(j=>SqlWriteValue.From(r.IsDBNull(j)?null:r.GetValue(j))).ToArray());}return list.ToArray();}
        var graph=SqlWriteFingerprint.ComputeEvidence(w=>{for(var k=0;k<12;k++){var rows=Rows(k==6);w.Write(k);w.Write(rows.Length);foreach(var row in rows){w.Write(row.Length);foreach(var value in row)SqlWriteBinaryCodec.Scalar(w,value);}Need(r.NextResult(),"original result absent");}});
        var selected=Rows();Need(r.NextResult(),"audit result absent");var audit=Rows();Need(r.NextResult(),"journal absent");var journal=new List<Journal>();while(r.Read()){Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6),"exact confirmed non-generated receipt required");journal.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5)));}
        Need(!r.NextResult(),"unexpected result");r.Close();tx.Commit();return new(graph,selected,audit,journal.ToArray());
    }
    static SqlWriteValue[] Before(long id)=>[SqlWriteValue.From(id),SqlWriteValue.From(id==FirstProc?First:Second),SqlWriteValue.From(null),SqlWriteValue.From("buy"),SqlWriteValue.From(id==FirstProc?"paid":"invoice"),SqlWriteValue.From(id==FirstProc?"peer-order":"qa-c-order")];
    static SqlWriteValue[] After(long id)=>[SqlWriteValue.From(id),SqlWriteValue.From(id==FirstProc?First:Second),SqlWriteValue.From(Shop),SqlWriteValue.From("shop"),SqlWriteValue.From("shop_queued"),SqlWriteValue.From(Order)];
    static bool SameJournal(Journal a,Journal b)=>a.Operation==b.Operation&&a.Session==b.Session&&a.Hash.SequenceEqual(b.Hash)&&a.Receipt.SequenceEqual(b.Receipt);
    static Journal Verify(Guid session,object history,Native native,bool undo)
    {
        var command=Field<SqlWritePreparedCommand>(history,"Command");var result=Field<SqlWriteExecutionResult>(history,"Result");Need(command.Adapter is SqlMixedCellWriteCommand&&command.Intent.AtomicGroupId is Guid group&&group!=Guid.Empty,"wrong atomic own order adapter");var receipt=SqlWriteReceipt.RequireConfirmed(session,command.Intent,result);
        Need(receipt.Changes.Count==8,"exact eight field receipt required");var fields=new[]{"supplier_id","source","stage","order_ref"};foreach(var id in new[]{FirstProc,SecondProc}){var before=undo?After(id):Before(id);var after=undo?Before(id):After(id);for(var i=0;i<fields.Length;i++){var field=receipt.Changes.Single(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Procurement,id,fields[i]));Need(field.Before.Equals(before[i+2])&&field.After.Equals(after[i+2]),"wrong exact field before/after");}}
        var journal=native.Journal.Single(j=>j.Operation==command.Intent.OperationId);Need(journal.Session==session&&journal.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint))&&SqlWriteReceiptCodec.Decode(journal.Receipt,command.Intent).Changes.SequenceEqual(receipt.Changes),"exact durable own receipt mismatch");return journal;
    }
    static void Fill(Window owner,Action activate)
    {
        var baseline=Application.Current.Windows.Cast<Window>().ToHashSet();bool answered=false;Exception? failure=null;
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("exact workshop prompt timeout; no replay");Environment.Exit(3);},null,TimeSpan.FromSeconds(35),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>{var fresh=Application.Current.Windows.Cast<Window>().Where(w=>!baseline.Contains(w)&&w.IsLoaded&&w.IsVisible).ToArray();if(fresh.Length==0)return;try{
            Need(fresh.Length==1&&fresh[0] is PromptDialog&&ReferenceEquals(fresh[0].Owner,owner)&&fresh[0].Title=="Заявка в цех"&&CostTabToolbarChecks.Walk<TextBlock>(fresh[0]).Any(t=>t.Text=="Отдать в цех 2 позиций. Номер заявки (можно пусто):"),"unexpected workshop prompt; no answer");
            var prompt=(PromptDialog)fresh[0];var input=Field<TextBox>(prompt,"Box");var save=CostTabToolbarChecks.Walk<Button>(prompt).Single(b=>Equals(b.Content,"Сохранить"));Need(input.Text==""&&input.IsEnabled&&!input.IsReadOnly&&!save.IsDefault,"group workshop prompt default mismatch");input.Text=Request;Need(prompt.Value==Request,"actual request not editable");timer.Stop();answered=true;Click(save);
        }catch(Exception ex){failure=ex;timer.Stop();if(fresh.Length==1&&fresh[0] is PromptDialog p&&ReferenceEquals(p.Owner,owner))p.DialogResult=false;else Environment.Exit(3);}};
        timer.Start();try{activate();}finally{timer.Stop();}if(failure is not null)throw new InvalidOperationException("workshop prompt failed",failure);Need(answered,"actual workshop Save absent");
    }
    internal static int Run(string manifest)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;Application? app=null;var profile=EstimateUiSettings.CheckProfileDirectory;
        try{
            var cs=ExactConnection(manifest);using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default),"actual runtime admission");Need(lease.Cursor.ProtocolEpoch==Epoch&&lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.Locked&&!d.IsStage&&!d.StageRest),"exact ordinary main owner absent");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);var baseline=Read(cs);Need(baseline.Selected.Length==2&&baseline.Selected[0].Take(6).SequenceEqual(Before(FirstProc))&&baseline.Selected[1].Take(6).SequenceEqual(Before(SecondProc))&&baseline.Audit.Length==0&&baseline.Journal.Length==0,"fresh exact J0 targets required");
            using(var mark=new FileStream(Path.Combine(Root,"wpf-attempt.json"),FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(mark,new{Database,DatabaseId,Deployment,Epoch,First,Second,StartedUtc=DateTime.UtcNow});
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(Root,"isolated-wpf-profile");Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();
            ProcurementWindow Open(SqlWriteFeedCursor floor)=>new(cs,DocumentId,"QA exact shop request",Deployment,floor,reportObjectId:ObjectId,scopedReportOwner:()=>lease.Cursor){ShowActivated=true,ShowInTaskbar=false,Width=1366,Height=820};
            var window=Open(lease.Cursor);var pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&Field<bool>(pane,"ScopedBuyReportReady")&&Field<bool>(pane,"CanStartScopedExtraDeletion");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Field<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            SqlServerProcurement.BuyRow Row(long id)=>Basis().Snapshot.Rows.Single(r=>r.PositionId==id);
            IList History(bool undo)=>Field<IList>(pane,undo?"_scopedBuyUndo":"_scopedBuyRedo");
            bool Shown(bool edited)=>new[]{First,Second}.All(id=>Row(id).Source==(edited?"shop":"buy")&&Row(id).Stage==(edited?"shop_queued":id==First?"paid":"invoice")&&Row(id).Supplier==(edited?"Цех":null)&&Row(id).OrderRef==(edited?Order:id==First?"peer-order":"qa-c-order"))&&Row(Peer).Stage=="ordered";
            Program.PumpUntil(Ready,"complete procurement snapshot");Need(Shown(false)&&SqlSupplierChoice.TryResolveDirectoryName(Basis().Suppliers,"Цех",out var supplier)&&supplier is {Id:Shop,Name:"Цех"},"exact unique canonical workshop or original rows absent");
            var grid=Named<DataGrid>(pane,"BuyGrid");var selected=new[]{First,Second}.Select(id=>grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==id)).ToArray();Need(Math.Abs(grid.Items.IndexOf(selected[0])-grid.Items.IndexOf(selected[1]))>1,"actual selected rows must be nonadjacent");grid.ScrollIntoView(selected[0]);grid.UpdateLayout();Need(GridSelectionScope.SelectRows(grid,selected),"actual multiple selection refused");Program.PumpUntil(()=>Ready()&&!Field<bool>(pane,"_buySelectionQueued")&&GridSelectionScope.Rows(grid).OfType<ProcurementPreviewRow>().Select(r=>r.PositionId).ToHashSet().SetEquals([First,Second]),"exact deferred selected workshop rows");
            var status=Named<Button>(pane,"ProcurementStatusButton");var more=CostTabToolbarChecks.Walk<Button>(pane).Single(b=>Equals(b.Content,"Ещё"));ContextMenu? menu=null;EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((s,_)=>{if(s is ContextMenu m&&(ReferenceEquals(m.PlacementTarget,status)||ReferenceEquals(m.PlacementTarget,more)))menu=m;}),true);
            MenuItem OpenMenu(Button b,string caption){menu=null;Click(b);Program.PumpUntil(()=>menu is {IsOpen:true},"actual procurement menu");var item=menu!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,caption));Need(item.IsEnabled,"actual command disabled: "+caption);return item;}
            var item=OpenMenu(status,"Отдать в цех…");Fill(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)));menu!.IsOpen=false;var session=Field<Guid>(pane,"_scopedBuySession");
            void Settle(int undo,int redo,bool edited,string label){try{Program.PumpUntil(()=>Ready()&&History(true).Count==undo&&History(false).Count==redo&&Shown(edited),label);}catch(TimeoutException){Console.Error.WriteLine($"OWNED_SHOP_REQUEST pending={pane.HasPendingScopedBuyOutcome} history={History(true).Count}/{History(false).Count} footer={Named<TextBlock>(pane,"FooterText").Text}");throw;}}
            Native Check(int j,bool edited){var n=Read(cs);Need(n.Graph==baseline.Graph&&n.Selected.Length==2&&n.Selected[0].Take(6).SequenceEqual(edited?After(FirstProc):Before(FirstProc))&&n.Selected[1].Take(6).SequenceEqual(edited?After(SecondProc):Before(SecondProc))&&n.Selected.All(a=>a[6].Value is DateTime&&a[7].Value is string)&&n.Audit.Length==4*j&&n.Journal.Length==j&&n.Audit.All(a=>a[1].Equals(SqlWriteValue.From("procurement"))&&(a[2].Equals(SqlWriteValue.From(First))||a[2].Equals(SqlWriteValue.From(Second)))&&a[3].Equals(SqlWriteValue.From("update"))),"native other fields, selected workshop facts or exact audit mismatch");return n;}
            Settle(1,0,true,"actual two-row shop order saved");var changed=Check(1,true);var edit=Verify(session,History(true)[0]!,changed,false);
            item=OpenMenu(more,"Отменить мою правку закупок");item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));menu!.IsOpen=false;Settle(0,1,false,"actual own procurement Undo");var undone=Check(2,false);var undoReceipt=Verify(session,History(false)[0]!,undone,true);Need(undone.Journal.Any(j=>SameJournal(j,edit)),"original receipt replaced by undo");
            item=OpenMenu(more,"Повторить мою правку закупок");item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));menu!.IsOpen=false;Settle(1,0,true,"actual own procurement Redo");var redone=Check(3,true);var redoReceipt=Verify(session,History(true)[0]!,redone,false);Need(redone.Journal.Any(j=>SameJournal(j,edit))&&redone.Journal.Any(j=>SameJournal(j,undoReceipt))&&new[]{edit.Operation,undoReceipt.Operation,redoReceipt.Operation}.Distinct().Count()==3,"own receipt chain changed");
            var floor=Basis().Cursor;window.Close();window=Open(floor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();Program.PumpUntil(Ready,"real reopened procurement snapshot");var terminal=Check(3,true);Need(Shown(true)&&terminal.Journal.All(a=>redone.Journal.Any(b=>SameJournal(a,b)))&&terminal.Audit.Zip(redone.Audit).All(pair=>pair.First.SequenceEqual(pair.Second))&&!File.Exists(guard.ReportPath),"reopen changed graph/receipts or meta.rev used");
            Console.WriteLine($"PASS R32.01 bounded ordinary actual WPF workshop two nonadjacent rows {First},{Second} supplier={Shop}, exact stage/source/order, own Undo/Redo J0->3 receipts={edit.Operation},{undoReceipt.Operation},{redoReceipt.Operation}; other fields invoice/paid/due, supplier directory, peer/graph/reopen exact meta.rev blocks=0");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}finally{EstimateUiSettings.CheckProfileDirectory=profile;app?.Shutdown();}
    }
}