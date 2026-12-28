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

// R31.02: exact native deletion of one genuinely unpriced extra.
// Actual No then Yes; the protected priced peer and all unrelated facts remain.
internal static class RuntimeProcurementExtraDeleteChecks
{
    sealed record Fixture(string Root,string Database,string Deployment,Guid DatabaseId,Guid Epoch,bool Mass);
    static readonly Fixture Single=new(@"D:\GMC-S01-Dot-Cache-20261226\procurement-extra-delete-fixture-2812w","GmcSmetaPilot_Test_Dot_ProcurementExtraDelete_20261228W","fbddee7f18d941e48ce37c2b4343186c",Guid.Parse("a6ab1071-28ae-45eb-a758-39accd4ea9a1"),Guid.Parse("e54ee3db-1730-4572-86e5-812533668c82"),false);
    static readonly Fixture Mass=new(@"D:\GMC-S01-Dot-Cache-20261226\procurement-extra-delete-fixture-2812x","GmcSmetaPilot_Test_Dot_ProcurementExtraDelete_20261228X","825899b8d2964d2c825c32142fa92f17",Guid.Parse("82607e8b-a2f0-4716-b749-f7de921bf282"),Guid.Parse("5c98e16e-d72c-4818-b795-21e365f80d4c"),true);
    static Fixture FixtureForRun=Single;
    static string Root=>FixtureForRun.Root;static string Database=>FixtureForRun.Database;static string Deployment=>FixtureForRun.Deployment;
    static Guid DatabaseId=>FixtureForRun.DatabaseId;static Guid Epoch=>FixtureForRun.Epoch;
    const int ObjectId=30021,DocumentId=40075,AgreementId=10013;
    const long Free=81366,Protected=81367,FreeProcurement=4663,ProtectedProcurement=4664,Section=52991,SecondSection=52992,SecondFree=81368,SecondProcurement=4665;
    static long[] Targets=>FixtureForRun.Mass ? [Free,SecondFree] : [Free];
    static string Name(long id)=>id==Free?"QA exact free extra "+(FixtureForRun.Mass?"X":"W"):id==SecondFree&&FixtureForRun.Mass?"QA second free extra X":throw new InvalidOperationException("Unexpected exact extra ID");
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("OWNED_EXTRA_DELETE "+message);}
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
    sealed record Order(long Position,long System,int Value);
    sealed record Native(string Survivors,Order[] Orders,SqlWriteValue[][] Removed,SqlWriteValue[][] Purchase,SqlWriteValue[][] Audit,Journal[] Journal,bool DependenciesAbsent);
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
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id NOT IN(@free,@free2) ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id NOT IN(@free,@free2) ORDER BY pr.id;
            SELECT * FROM dbo.shipments WHERE object_id=@obj ORDER BY id;
            SELECT sl.* FROM dbo.shipment_lines sl JOIN dbo.positions p ON p.id=sl.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY sl.id;
            SELECT m.* FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY m.id;
            SELECT * FROM dbo.acts WHERE contract_id=@doc ORDER BY id;
            SELECT p.id,p.system_id,p.[order] FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY p.id;
            SELECT * FROM dbo.positions WHERE id IN(@free,@free2) ORDER BY id;
            SELECT * FROM dbo.procurement WHERE position_id IN(@free,@free2) OR id IN(@proc,@proc2) ORDER BY id;
            SELECT id,entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log WHERE contract_id=@doc ORDER BY id;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations ORDER BY operation_id;
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.positions WHERE parent_id IN(@free,@free2) OR stage_src IN(@free,@free2)) OR EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id IN(@free,@free2)) OR EXISTS(SELECT 1 FROM dbo.movements WHERE position_id IN(@free,@free2)) OR EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id IN(@free,@free2)) THEN 0 ELSE 1 END;
            """,conn,tx);cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=ObjectId;cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=DocumentId;cmd.Parameters.Add("@free",SqlDbType.BigInt).Value=Free;cmd.Parameters.Add("@proc",SqlDbType.BigInt).Value=FreeProcurement;cmd.Parameters.Add("@free2",SqlDbType.BigInt).Value=FixtureForRun.Mass?SecondFree:-1L;cmd.Parameters.Add("@proc2",SqlDbType.BigInt).Value=FixtureForRun.Mass?SecondProcurement:-1L;
        using var r=cmd.ExecuteReader();SqlWriteValue[][] Rows(bool skipOrder=false){var list=new List<SqlWriteValue[]>();while(r.Read())list.Add(Enumerable.Range(0,r.FieldCount).Where(j=>!skipOrder||r.GetName(j)!="order").Select(j=>SqlWriteValue.From(r.IsDBNull(j)?null:r.GetValue(j))).ToArray());return list.ToArray();}
        var survivors=SqlWriteFingerprint.ComputeEvidence(w=>{for(var k=0;k<11;k++){var rows=Rows(k==5);w.Write(k);w.Write(rows.Length);foreach(var row in rows){w.Write(row.Length);foreach(var value in row)SqlWriteBinaryCodec.Scalar(w,value);}Need(r.NextResult(),"original result absent");}});
        var orders=new List<Order>();while(r.Read())orders.Add(new(r.GetInt64(0),r.GetInt64(1),r.GetInt32(2)));Need(r.NextResult(),"target row result absent");var removed=Rows();Need(r.NextResult(),"target procurement absent");var purchase=Rows();Need(r.NextResult(),"audit result absent");var audit=Rows();Need(r.NextResult(),"journal absent");
        var journal=new List<Journal>();while(r.Read()){Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6),"exact confirmed non-generated deletion receipt required");journal.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5)));}
        Need(r.NextResult()&&r.Read(),"dependency result absent");var absent=r.GetInt32(0)==1;Need(!r.Read()&&!r.NextResult(),"unexpected result");r.Close();tx.Commit();return new(survivors,orders.ToArray(),removed,purchase,audit,journal.ToArray(),absent);
    }
    static bool RowsEqual(SqlWriteValue[][] a,SqlWriteValue[][] b)=>a.Length==b.Length&&a.Zip(b).All(pair=>pair.First.SequenceEqual(pair.Second));
    internal static int Run(string manifest)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;Application? app=null;var profile=EstimateUiSettings.CheckProfileDirectory;
        try{
            FixtureForRun=new[]{Single,Mass}.Single(f=>Path.GetFullPath(manifest)==Path.Combine(f.Root,"approved-target.json"));
            var cs=ExactConnection(manifest);using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default),"actual runtime admission");Need(lease.Cursor.ProtocolEpoch==Epoch&&lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.Locked&&!d.IsStage&&!d.StageRest),"exact ordinary main owner absent");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);var baseline=Read(cs);var targets=Targets;var count=targets.Length;
            Need(baseline.Removed.Length==count&&baseline.Purchase.Length==count&&baseline.Audit.Length==0&&baseline.Journal.Length==0&&baseline.DependenciesAbsent&&baseline.Orders.Length==5+count&&baseline.Orders.Any(r=>r.Position==Free&&r.System==Section&&r.Value==5)&&(!FixtureForRun.Mass||baseline.Orders.Any(r=>r.Position==SecondFree&&r.System==SecondSection&&r.Value==3)),"fresh exact J0 targets required");
            using(var mark=new FileStream(Path.Combine(Root,"wpf-attempt.json"),FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(mark,new{Database,DatabaseId,Deployment,Epoch,Targets=targets,StartedUtc=DateTime.UtcNow});
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(Root,"isolated-wpf-profile");Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();
            ProcurementWindow Open(SqlWriteFeedCursor floor)=>new(cs,DocumentId,"QA exact extra deletion",Deployment,floor,reportObjectId:ObjectId,scopedReportOwner:()=>lease.Cursor){ShowActivated=true,ShowInTaskbar=false,Width=1366,Height=820};
            var window=Open(lease.Cursor);var pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&Field<bool>(pane,"ScopedBuyReportReady")&&Field<bool>(pane,"CanStartScopedExtraDeletion");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Field<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            Program.PumpUntil(Ready,"complete procurement snapshot");Need(Basis().Snapshot.Rows.Single(r=>r.PositionId==Free) is {OutOfKp:true,ProcurementId:FreeProcurement,CostPrice:null}&&Basis().Snapshot.Rows.Single(r=>r.PositionId==Protected) is {OutOfKp:true,ProcurementId:ProtectedProcurement,CostPrice:17.25m}&&(!FixtureForRun.Mass||Basis().Snapshot.Rows.Single(r=>r.PositionId==SecondFree) is {OutOfKp:true,ProcurementId:SecondProcurement,CostPrice:null}),"exact free/protected displayed rows absent");
            var grid=Named<DataGrid>(pane,"BuyGrid");long[] Selection()=>GridSelectionScope.Rows(grid).OfType<ProcurementPreviewRow>().Select(r=>r.PositionId).ToArray();
            void Select(long[] ids)
            {
                var rows=ids.Select(id=>grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==id)).ToArray();grid.ScrollIntoView(rows[0]);grid.UpdateLayout();
                var column=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&c.IsReadOnly).OrderBy(c=>c.DisplayIndex).First();
                Need(rows.Length==1?GridSelectionScope.SelectSingleCell(grid,new DataGridCellInfo(rows[0],column)):GridSelectionScope.SelectRows(grid,rows),"actual selection refused");
                Program.PumpUntil(()=>Ready()&&!Field<bool>(pane,"_buySelectionQueued")&&Selection().Length==ids.Length&&Selection().ToHashSet().SetEquals(ids),"current deferred selected extras");
            }
            var more=CostTabToolbarChecks.Walk<Button>(pane).Single(b=>Equals(b.Content,"Ещё"));ContextMenu? menu=null;EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((s,_)=>{if(s is ContextMenu m&&ReferenceEquals(m.PlacementTarget,more))menu=m;}),true);
            MenuItem OpenDelete(){menu=null;Click(more);Program.PumpUntil(()=>menu is {IsOpen:true},"actual procurement More menu");var item=menu!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Удалить докупленное…"));Need(item.IsEnabled,"actual delete command disabled");return item;}
            void ProveJ0(string scenario){var no=Read(cs);Need(no.Survivors==baseline.Survivors&&no.Orders.SequenceEqual(baseline.Orders)&&RowsEqual(no.Removed,baseline.Removed)&&RowsEqual(no.Purchase,baseline.Purchase)&&no.Journal.Length==0&&no.Audit.Length==0&&no.DependenciesAbsent,scenario+" mutated native data");Console.WriteLine("OWNED_EXTRA_DELETE "+scenario+" J0; native unchanged");}
            if(FixtureForRun.Mass)
            {
                Select([Free,Protected]);var blocked=OpenDelete();RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window,()=>blocked.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,blocked)),"Удаление докупленного",$"Удаление отменено для всей группы.\n#{Protected} QA protected priced extra X: Есть вручную назначенная цена; удаление запрещено.",deferred:true,warning:true);menu!.IsOpen=false;Program.PumpUntil(Ready,"actual protected group refusal leaves current input ready");ProveJ0("actual mixed protected group refusal");
            }
            Select(targets);string Body()=>$"Удалить {count} дополнительных закупок одним действием?\n\n"+string.Join("\n",Selection().Select(id=>$"#{id} {Name(id)}"))+"\n\nПри изменении исходных данных весь пакет будет отклонён. Отмена удаления не предусмотрена.";
            var item=OpenDelete();RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),"Удаление докупленного",Body(),answerYes:false,deferred:true);menu!.IsOpen=false;Program.PumpUntil(Ready,"actual cancel leaves current input ready");ProveJ0("actual No");
            item=OpenDelete();RuntimeOwnedShipmentRemovalChecks.ConfirmAction(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),"Удаление докупленного",Body(),answerYes:true,deferred:true);menu!.IsOpen=false;
            var session=Field<Guid>(pane,"_scopedBuySession");SqlWritePreparedCommand? command=null;
            try{Program.PumpUntil(()=>{var pending=Member(pane,"_pendingScopedBuy");if(pending is not null)command=Field<SqlWritePreparedCommand>(pending,"Command");return Ready()&&Basis().ConfirmedExtraDeletion is {NativeAbsent:true};},"actual extra deletion confirmed/readback");}catch(TimeoutException){Console.Error.WriteLine($"OWNED_EXTRA_DELETE pending={pane.HasPendingScopedBuyOutcome} footer={Named<TextBlock>(pane,"FooterText").Text}");throw;}
            var after=Read(cs);var affected=baseline.Orders.Where(x=>targets.Contains(x.Position)).Select(x=>x.System).ToHashSet();var expected=baseline.Orders.Where(x=>!targets.Contains(x.Position)).Select(x=>affected.Contains(x.System)?x with{Value=baseline.Orders.Where(y=>y.System==x.System&&!targets.Contains(y.Position)).OrderBy(y=>y.Value).ThenBy(y=>y.Position).TakeWhile(y=>y.Position!=x.Position).Count()}:x).ToArray();
            Need(command?.Adapter is SqlServerProcurement.OwnedExtraDelete&&after.Survivors==baseline.Survivors&&after.Orders.SequenceEqual(expected)&&after.Removed.Length==0&&after.Purchase.Length==0&&after.Audit.Length==count&&after.Journal.Length==1&&after.DependenciesAbsent,"native graph/order/target exact absence failed");
            var intent=command!.Intent;var journal=after.Journal.Single();Need(journal.Operation==intent.OperationId&&journal.Session==session&&journal.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),"own durable receipt identity mismatch");var receipt=SqlWriteReceiptCodec.Decode(journal.Receipt,intent);
            Need(receipt.Changes.Count==count+1&&targets.All(id=>receipt.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,"extra_delete")&&c.After.Value is null))&&receipt.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Contract,DocumentId,"extra_delete_order")),"exact deletion/order receipt mismatch");
            Need(targets.All(id=>after.Audit.Any(a=>a[1].Equals(SqlWriteValue.From("position"))&&a[2].Equals(SqlWriteValue.From(id))&&a[3].Equals(SqlWriteValue.From("delete"))&&a[5].Equals(SqlWriteValue.From((long)DocumentId)))),"native audit mismatch");
            Need(Basis().ConfirmedExtraDeletion==(intent.OperationId,true)&&!Basis().Snapshot.Rows.Any(r=>targets.Contains(r.PositionId))&&!grid.Items.OfType<ProcurementPreviewRow>().Any(r=>targets.Contains(r.PositionId))&&Basis().Snapshot.Rows.Any(r=>r.PositionId==Protected&&r.ProcurementId==ProtectedProcurement)&&Field<System.Collections.IList>(pane,"_scopedBuyUndo").Count==0&&Field<System.Collections.IList>(pane,"_scopedBuyRedo").Count==0,"authoritative list/irreversible history mismatch");
            var floor=Basis().Cursor;window.Close();window=Open(floor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();Program.PumpUntil(Ready,"real reopened procurement snapshot");var terminal=Read(cs);
            Need(terminal.Survivors==after.Survivors&&terminal.Orders.SequenceEqual(expected)&&terminal.Removed.Length==0&&terminal.Purchase.Length==0&&terminal.DependenciesAbsent&&RowsEqual(terminal.Audit,after.Audit)&&terminal.Journal.Single().Operation==journal.Operation&&terminal.Journal.Single().Receipt.SequenceEqual(journal.Receipt)&&!Basis().Snapshot.Rows.Any(r=>targets.Contains(r.PositionId))&&Basis().Snapshot.Rows.Any(r=>r.PositionId==Protected)&&!File.Exists(guard.ReportPath),"reopen changed graph/receipt or meta.rev used");
            Console.WriteLine($"PASS {(FixtureForRun.Mass?"R31.21 mass":"R31.02 single")} actual WPF extra delete No J0 then Yes J1 positions={string.Join(",",targets)} procurement={FreeProcurement}{(FixtureForRun.Mass?","+SecondProcurement:"")} receipt={journal.Operation}; exact targets/dependencies absent, protected priced peer={Protected}, local survivor renumber/graph/reopen meta.rev blocks=0; no inverse intended");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}finally{EstimateUiSettings.CheckProfileDirectory=profile;app?.Shutdown();}
    }
}