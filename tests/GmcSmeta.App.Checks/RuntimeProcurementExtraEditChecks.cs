using System.Collections;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// 532 / R56.21: ordinary existing priced extra, actual dialog and own history.
internal static class RuntimeProcurementExtraEditChecks
{
    const string Root=@"D:\GMC-S01-Dot-Cache-20261226\procurement-extra-edit-fixture-2812ab";
    const string Database="GmcSmetaPilot_Test_Dot_ProcurementExtraEdit_20261228AB";
    const string Deployment="3380e4d3a8114b1e9485303a3d3d1465";
    static readonly Guid DatabaseId=Guid.Parse("c2bb56f0-e5b2-4ece-b7cc-5074ccd0e599");
    static readonly Guid Epoch=Guid.Parse("5d7b10ba-2faf-4240-bb81-181d7c96d821");
    const int ObjectId=30021,DocumentId=40075,AgreementId=10013;
    const long Target=81367,Procurement=4664,Peer=81366,Section=52992;
    const string OldName="QA priced editable extra AB",NewName="QA edited extra AB",OldUnit="pcs",NewUnit="m";
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("OWNED_EXTRA_EDIT "+message);}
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
    sealed record Native(string Graph,SqlWriteValue[] TargetValues,SqlWriteValue[][] Audit,Journal[] Journal);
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
            SELECT * FROM dbo.shipments WHERE object_id=@obj ORDER BY id;
            SELECT sl.* FROM dbo.shipment_lines sl JOIN dbo.positions p ON p.id=sl.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY sl.id;
            SELECT m.* FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY m.id;
            SELECT * FROM dbo.acts WHERE contract_id=@doc ORDER BY id;
            SELECT name,unit,qty FROM dbo.positions WHERE id=@target AND system_id=@system AND out_of_kp=1 AND parent_id IS NULL;
            SELECT id,entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log WHERE contract_id=@doc ORDER BY id;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=ObjectId;cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=DocumentId;cmd.Parameters.Add("@target",SqlDbType.BigInt).Value=Target;cmd.Parameters.Add("@system",SqlDbType.BigInt).Value=Section;
        using var r=cmd.ExecuteReader();SqlWriteValue[][] Rows(bool skipTargetFields=false){var list=new List<SqlWriteValue[]>();while(r.Read()){var target=skipTargetFields&&r.GetInt64(r.GetOrdinal("id"))==Target;list.Add(Enumerable.Range(0,r.FieldCount).Where(j=>!target||r.GetName(j) is not("name" or "unit" or "qty")).Select(j=>SqlWriteValue.From(r.IsDBNull(j)?null:r.GetValue(j))).ToArray());}return list.ToArray();}
        var graph=SqlWriteFingerprint.ComputeEvidence(w=>{for(var k=0;k<11;k++){var rows=Rows(k==5);w.Write(k);w.Write(rows.Length);foreach(var row in rows){w.Write(row.Length);foreach(var value in row)SqlWriteBinaryCodec.Scalar(w,value);}Need(r.NextResult(),"original result absent");}});
        var targetValues=Rows().Single();Need(r.NextResult(),"audit result absent");var audit=Rows();Need(r.NextResult(),"journal absent");var journal=new List<Journal>();while(r.Read()){Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6),"exact confirmed non-generated receipt required");journal.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5)));}
        Need(!r.NextResult(),"unexpected result");r.Close();tx.Commit();return new(graph,targetValues,audit,journal.ToArray());
    }
    static SqlWriteValue[] Before()=>[SqlWriteValue.From(OldName),SqlWriteValue.From(OldUnit),SqlWriteValue.From(3.5d)];
    static SqlWriteValue[] After()=>[SqlWriteValue.From(NewName),SqlWriteValue.From(NewUnit),SqlWriteValue.From(7.25d)];
    static bool SameJournal(Journal a,Journal b)=>a.Operation==b.Operation&&a.Session==b.Session&&a.Hash.SequenceEqual(b.Hash)&&a.Receipt.SequenceEqual(b.Receipt);
    static Journal Verify(Guid session,object history,Native native,SqlWriteValue[] before,SqlWriteValue[] after)
    {
        var command=Field<SqlWritePreparedCommand>(history,"Command");var result=Field<SqlWriteExecutionResult>(history,"Result");Need(command.Adapter is SqlServerProcurement.OwnedExtraEdit e&&e.PositionId==Target,"wrong own history adapter");var receipt=SqlWriteReceipt.RequireConfirmed(session,command.Intent,result);
        Need(receipt.Changes.Count==3,"exact three field receipt required");var fields=new[]{"name","unit","qty"};for(var i=0;i<fields.Length;i++){var field=receipt.Changes.Single(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,Target,fields[i]));Need(field.Before.Equals(before[i])&&field.After.Equals(after[i]),"wrong exact field before/after");}
        var journal=native.Journal.Single(j=>j.Operation==command.Intent.OperationId);Need(journal.Session==session&&journal.Hash.SequenceEqual(Convert.FromHexString(command.Intent.RequestFingerprint))&&SqlWriteReceiptCodec.Decode(journal.Receipt,command.Intent).Changes.SequenceEqual(receipt.Changes),"exact durable own receipt mismatch");return journal;
    }
    internal static int Run(string manifest)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;Application? app=null;var profile=EstimateUiSettings.CheckProfileDirectory;
        try{
            var cs=ExactConnection(manifest);using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default),"actual runtime admission");Need(lease.Cursor.ProtocolEpoch==Epoch&&lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.Locked&&!d.IsStage&&!d.StageRest),"exact ordinary main owner absent");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);var baseline=Read(cs);Need(baseline.TargetValues.SequenceEqual(Before())&&baseline.Audit.Length==0&&baseline.Journal.Length==0,"fresh exact J0 target required");
            using(var mark=new FileStream(Path.Combine(Root,"wpf-attempt.json"),FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(mark,new{Database,DatabaseId,Deployment,Epoch,Target,StartedUtc=DateTime.UtcNow});
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(Root,"isolated-wpf-profile");Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();
            ProcurementWindow Open(SqlWriteFeedCursor floor)=>new(cs,DocumentId,"QA exact extra edit",Deployment,floor,reportObjectId:ObjectId,scopedReportOwner:()=>lease.Cursor){ShowActivated=true,ShowInTaskbar=false,Width=1366,Height=820};
            var window=Open(lease.Cursor);var pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&Field<bool>(pane,"ScopedBuyReportReady")&&Field<bool>(pane,"CanStartScopedExtraDeletion");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Field<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            SqlServerProcurement.BuyRow Row()=>Basis().Snapshot.Rows.Single(r=>r.PositionId==Target);
            IList History(bool undo)=>Field<IList>(pane,undo?"_scopedBuyUndo":"_scopedBuyRedo");
            bool Shown(bool edited)=>Row() is {OutOfKp:true,ProcurementId:Procurement,CostPrice:17.25m,SystemId:Section}&&Row().Name==(edited?NewName:OldName)&&Row().Unit==(edited?NewUnit:OldUnit)&&Row().Qty==(edited?7.25m:3.5m)&&Basis().Snapshot.Rows.Any(r=>r.PositionId==Peer&&r.CostPrice is null);
            Program.PumpUntil(Ready,"complete procurement snapshot");Need(Shown(false),"exact priced native extra and peer absent");
            var grid=Named<DataGrid>(pane,"BuyGrid");var row=grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==Target);grid.ScrollIntoView(row);grid.UpdateLayout();var column=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&c.IsReadOnly).OrderBy(c=>c.DisplayIndex).First();Need(GridSelectionScope.SelectSingleCell(grid,new DataGridCellInfo(row,column)),"actual selection refused");Program.PumpUntil(()=>Ready()&&!Field<bool>(pane,"_buySelectionQueued")&&GridSelectionScope.Rows(grid).SequenceEqual(new object[]{row}),"current deferred selected extra");
            var more=CostTabToolbarChecks.Walk<Button>(pane).Single(b=>Equals(b.Content,"Ещё"));ContextMenu? menu=null;EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((s,_)=>{if(s is ContextMenu m&&ReferenceEquals(m.PlacementTarget,more))menu=m;}),true);
            MenuItem OpenMenu(string caption){menu=null;Click(more);Program.PumpUntil(()=>menu is {IsOpen:true},"actual procurement More menu");var item=menu!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,caption));Need(item.IsEnabled,"actual command disabled: "+caption);return item;}
            var item=OpenMenu("Изменить докупленное…");RuntimeProcurementExtraCreateChecks.WithExtraModal(window,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),"Редактировать дополнительную закупку",dialog=>{
                var name=Field<TextBox>(dialog,"_name");var unit=Field<TextBox>(dialog,"_unit");var qty=Field<TextBox>(dialog,"_quantity");var cost=Field<TextBox>(dialog,"_cost");
                Need(name.Text==OldName&&unit.Text==OldUnit&&ProcurementDisplay.TryParseNumber(qty.Text,out var oldQty)&&oldQty==3.5m&&!cost.IsEnabled&&ProcurementDisplay.TryParseNumber(cost.Text,out var oldCost)&&oldCost==17.25m,"actual edit defaults/price guard mismatch");
                name.Text=NewName;unit.Text=NewUnit;qty.Text="7,25";
            },deferred:true);menu!.IsOpen=false;
            var session=Field<Guid>(pane,"_scopedBuySession");
            void Settle(int undo,int redo,bool edited,string label){try{Program.PumpUntil(()=>Ready()&&History(true).Count==undo&&History(false).Count==redo&&Shown(edited),label);}catch(TimeoutException){Console.Error.WriteLine($"OWNED_EXTRA_EDIT pending={pane.HasPendingScopedBuyOutcome} history={History(true).Count}/{History(false).Count} footer={Named<TextBlock>(pane,"FooterText").Text}");throw;}}
            Native Check(int j,SqlWriteValue[] values){var n=Read(cs);Need(n.Graph==baseline.Graph&&n.TargetValues.SequenceEqual(values)&&n.Audit.Length==j&&n.Journal.Length==j&&n.Audit.All(a=>a[1].Equals(SqlWriteValue.From("position"))&&a[2].Equals(SqlWriteValue.From(Target))&&a[3].Equals(SqlWriteValue.From("update"))&&a[5].Equals(SqlWriteValue.From((long)DocumentId))),"native collateral or exact update audit mismatch");return n;}
            Settle(1,0,true,"actual extra edit saved");var changed=Check(1,After());var edit=Verify(session,History(true)[0]!,changed,Before(),After());
            item=OpenMenu("Отменить мою правку закупок");item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));menu!.IsOpen=false;Settle(0,1,false,"actual own procurement Undo");var undone=Check(2,Before());var undoReceipt=Verify(session,History(false)[0]!,undone,After(),Before());Need(undone.Journal.Any(j=>SameJournal(j,edit)),"original receipt replaced by undo");
            item=OpenMenu("Повторить мою правку закупок");item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));menu!.IsOpen=false;Settle(1,0,true,"actual own procurement Redo");var redone=Check(3,After());var redoReceipt=Verify(session,History(true)[0]!,redone,Before(),After());Need(redone.Journal.Any(j=>SameJournal(j,edit))&&redone.Journal.Any(j=>SameJournal(j,undoReceipt))&&new[]{edit.Operation,undoReceipt.Operation,redoReceipt.Operation}.Distinct().Count()==3,"own receipt chain changed");
            var floor=Basis().Cursor;window.Close();window=Open(floor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();Program.PumpUntil(Ready,"real reopened procurement snapshot");var terminal=Check(3,After());Need(Shown(true)&&terminal.Journal.All(a=>redone.Journal.Any(b=>SameJournal(a,b)))&&terminal.Audit.Zip(redone.Audit).All(pair=>pair.First.SequenceEqual(pair.Second))&&!File.Exists(guard.ReportPath),"reopen changed graph/receipts or meta.rev used");
            Console.WriteLine($"PASS 532 actual WPF extra edit name/unit/qty + own Undo/Redo J0->3 receipts={edit.Operation},{undoReceipt.Operation},{redoReceipt.Operation}; protected purchase{Procurement}/peer/side facts exact, reopened meta.rev blocks=0");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}finally{EstimateUiSettings.CheckProfileDirectory=profile;app?.Shutdown();}
    }
}