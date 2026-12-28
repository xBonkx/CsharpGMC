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

// R31.01 / 643: actual no-selection extra purchase. SQL-equivalent section
// names, smaller ID is deliberately later in display order. One gesture only.
internal static class RuntimeProcurementExtraCreateChecks
{
    sealed record Fixture(string Root,string Database,string Deployment,Guid DatabaseId,Guid Epoch,bool NewSection,long? SelectedPosition=null,bool Stale=false);
    static readonly Fixture Existing=new(@"D:\GMC-S01-Dot-Cache-20261226\procurement-extra-create-fixture-2812v","GmcSmetaPilot_Test_Dot_ProcurementExtraCreate_20261228V","617b5e8f3d48417b9f188f8103dde18e",Guid.Parse("da3882b3-2888-46ce-803d-7849009cf013"),Guid.Parse("afa962a5-7847-497b-80c2-c993df1f7075"),false);
    static readonly Fixture New=new(@"D:\GMC-S01-Dot-Cache-20261226\procurement-extra-create-fixture-2812y","GmcSmetaPilot_Test_Dot_ProcurementExtraCreate_20261228Y","2f49f7cff6614b8eb5366e6462b85076",Guid.Parse("11969557-1eaf-44d1-974d-24efef6ad515"),Guid.Parse("e6e946e6-5791-4ae2-8435-52d05db24388"),true);
    static readonly Fixture Explicit=new(@"D:\GMC-S01-Dot-Cache-20261226\procurement-extra-create-fixture-2812z","GmcSmetaPilot_Test_Dot_ProcurementExtraCreate_20261228Z","76199d08be7a4479805e38b22c43e804",Guid.Parse("b39fc0fb-d81d-4283-b594-4d884180323f"),Guid.Parse("76b429d0-1f10-472a-a704-bb3d0638137d"),false,81363);
    static readonly Fixture Stale=new(@"D:\GMC-S01-Dot-Cache-20261226\procurement-extra-create-fixture-2812aa","GmcSmetaPilot_Test_Dot_ProcurementExtraCreate_20261228AA","658ef68a3f704eee8568ef0d85126027",Guid.Parse("6056ee4b-0534-473c-8752-b9f5dcf47740"),Guid.Parse("b07b9af4-fd41-4424-b4ec-6e737745717b"),false,null,true);
    static Fixture FixtureForRun=Existing;
    static string Root=>FixtureForRun.Root;static string Database=>FixtureForRun.Database;static string Deployment=>FixtureForRun.Deployment;
    static Guid DatabaseId=>FixtureForRun.DatabaseId;static Guid Epoch=>FixtureForRun.Epoch;
    const int ObjectId=30021,DocumentId=40075,AgreementId=10013;const long Winner=52991,Peer=52992;
    static string Name=>"QA bounded extra purchase "+(FixtureForRun.Stale?"AA":FixtureForRun.NewSection?"Y":FixtureForRun.SelectedPosition is not null?"Z":"V");const string Unit="pcs";
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    static void Need(bool condition,string message){if(!condition)throw new InvalidOperationException("OWNED_EXTRA_CREATE "+message);}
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
    sealed record Journal(Guid Operation,Guid Session,byte[] Hash,byte[] Receipt,byte[] Generated);
    sealed record Native(string Original,SqlWriteValue[][] SystemNames,SqlWriteValue[][] CreatedSystems,SqlWriteValue[][] Created,SqlWriteValue[][] Purchases,SqlWriteValue[][] Audit,Journal[] Journal);
    static Native Read(string cs)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,Deployment);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,Deployment);
        Need(SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn,tx,default),"protected generated identity storage absent");
        // Same complete owner guard as the actual extra adapter. Check the
        // synthetic legal relationship before consuming the WPF attempt.
        using(var owner=new SqlCommand(SqlSectionOrderOriginal.OwnedIdentitySql,conn,tx))
        {
            owner.Parameters.Add("@id",SqlDbType.BigInt).Value=DocumentId;
            using var reader=owner.ExecuteReader();var identity=SqlSectionIdentity.ReadOwned(reader,DocumentId,default);
            Need(!reader.NextResult()&&identity.ObjectId==ObjectId&&identity.AgreementId==AgreementId&&
                identity.Kind=="main"&&identity.ProtocolEpoch==Epoch&&!identity.Locked&&identity.StageOf is null,"exact legal owner witness absent");
        }
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects WHERE id=@obj;
            SELECT * FROM dbo.contracts WHERE id=@doc;
            SELECT id,object_id,number,agreement_date,company_id,contractor_full,contractor_post,contractor_name,subject,
                works_start,works_end,customer_full,customer_address,cust_org,cust_post,cust_name,second_role,second_org,second_post,
                second_name,work_title,archived,created_utc,CONVERT(varchar(16),row_version,2) FROM dbo.agreements WHERE object_id=@obj ORDER BY id;
            SELECT * FROM dbo.agreement_migration_links WHERE document_id=@doc ORDER BY document_id;
            SELECT id,contract_id,CASE WHEN @stale=1 AND id=52991 THEN N'' ELSE name END AS name,[order],parent_id,smr_amount,stage_sys_src,heading,source_num FROM dbo.systems WHERE contract_id=@doc AND id<=52992 ORDER BY id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id<=81365 ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id<=81365 ORDER BY pr.id;
            SELECT * FROM dbo.shipments WHERE object_id=@obj ORDER BY id;
            SELECT sl.* FROM dbo.shipment_lines sl JOIN dbo.positions p ON p.id=sl.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY sl.id;
            SELECT m.* FROM dbo.movements m JOIN dbo.positions p ON p.id=m.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc ORDER BY m.id;
            SELECT * FROM dbo.acts WHERE contract_id=@doc ORDER BY id;
            SELECT id,name FROM dbo.systems WHERE contract_id=@doc AND id<=52992 ORDER BY id;
            SELECT id,contract_id,parent_id,name,[order],smr_amount,heading,source_num,stage_sys_src FROM dbo.systems WHERE contract_id=@doc AND id>52992 ORDER BY id;
            SELECT p.id,p.system_id,p.name,p.unit,p.qty,p.price,p.purchase_price,CONVERT(bit,p.out_of_kp),p.[order],p.parent_id,p.stage_src,p.catalog_item_id
              FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id>81365 ORDER BY p.id;
            SELECT pr.id,pr.position_id,pr.cost_price,pr.buy_name,pr.source,pr.supplier_id,pr.updated_at,pr.updated_by
              FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.id>81365 ORDER BY pr.id;
            SELECT id,entity,entity_id,action,details,contract_id,object_id FROM dbo.change_log WHERE contract_id=@doc ORDER BY id;
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);
        cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=ObjectId;cmd.Parameters.Add("@doc",SqlDbType.BigInt).Value=DocumentId;cmd.Parameters.Add("@stale",SqlDbType.Bit).Value=FixtureForRun.Stale;
        using var r=cmd.ExecuteReader();SqlWriteValue[][] Rows(){var list=new List<SqlWriteValue[]>();while(r.Read())list.Add(Enumerable.Range(0,r.FieldCount).Select(j=>SqlWriteValue.From(r.IsDBNull(j)?null:r.GetValue(j))).ToArray());return list.ToArray();}
        var original=SqlWriteFingerprint.ComputeEvidence(w=>{for(var k=0;k<11;k++){var rows=Rows();w.Write(k);w.Write(rows.Length);foreach(var row in rows){w.Write(row.Length);foreach(var value in row)SqlWriteBinaryCodec.Scalar(w,value);}Need(r.NextResult(),"original result absent");}});
        var systemNames=Rows();Need(r.NextResult(),"created systems result absent");var createdSystems=Rows();Need(r.NextResult(),"created position result absent");var created=Rows();Need(r.NextResult(),"created procurement result absent");var purchases=Rows();Need(r.NextResult(),"audit result absent");var audit=Rows();Need(r.NextResult(),"journal absent");
        var journal=new List<Journal>();while(r.Read()){Need(r.GetInt32(3)==SqlWriteReceiptCodec.Version&&r.GetByte(4)==1&&!r.IsDBNull(5)&&r.IsDBNull(6)==FixtureForRun.Stale,"exact confirmed receipt kind required");journal.Add(new(r.GetGuid(0),r.GetGuid(1),(byte[])r.GetValue(2),(byte[])r.GetValue(5),r.IsDBNull(6)?Array.Empty<byte>():(byte[])r.GetValue(6)));}
        Need(!r.NextResult(),"unexpected result");r.Close();tx.Commit();return new(original,systemNames,createdSystems,created,purchases,audit,journal.ToArray());
    }
    static void Fill(Window owner,Action activate,Action? beforeSave=null)=>WithExtraModal(owner,activate,"Добавить докупленное (вне КП)",dialog=>{
        Field<TextBox>(dialog,"_name").Text=Name;Field<TextBox>(dialog,"_unit").Text=Unit;Field<TextBox>(dialog,"_quantity").Text="2,5";Field<TextBox>(dialog,"_cost").Text="17,25";
    },beforeSave:beforeSave);
    internal static void WithExtraModal(Window owner,Action activate,string title,Action<ProcurementExtraDialog> prepare,bool deferred=false,Action? beforeSave=null)
    {
        bool accepted=false;Exception? failure=null;var before=Application.Current.Windows.Cast<Window>().ToHashSet();
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("exact extra modal timeout; never retry");Environment.Exit(3);},null,TimeSpan.FromSeconds(35),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>{var fresh=Application.Current.Windows.Cast<Window>().Where(w=>!before.Contains(w)&&w.IsLoaded&&w.IsVisible).ToArray();if(fresh.Length==0)return;
            try{Need(fresh.Length==1&&fresh[0] is ProcurementExtraDialog&&ReferenceEquals(fresh[0].Owner,owner)&&fresh[0].Title==title,"unexpected modal, no answer");
                var dialog=(ProcurementExtraDialog)fresh[0];timer.Stop();prepare(dialog);beforeSave?.Invoke();Need(dialog.IsVisible&&ReferenceEquals(dialog.Owner,owner),"same own modal must still be held");accepted=true;Click(CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>Equals(b.Content,"Сохранить")));}
            catch(Exception ex){failure=ex;timer.Stop();if(fresh.Length==1&&fresh[0] is ProcurementExtraDialog w&&ReferenceEquals(w.Owner,owner))w.DialogResult=false;else Environment.Exit(3);}};
        timer.Start();try{activate();if(deferred)Program.PumpUntil(()=>accepted||failure is not null,"actual deferred extra modal");}finally{timer.Stop();}if(failure is not null)throw new InvalidOperationException("actual extra dialog failed",failure);Need(accepted,"actual save not clicked");
    }
    internal static int Run(string manifest)
    {
        Console.OutputEncoding=System.Text.Encoding.UTF8;Application? app=null;var profile=EstimateUiSettings.CheckProfileDirectory;
        try{
            FixtureForRun=new[]{Existing,New,Explicit,Stale}.Single(f=>Path.GetFullPath(manifest)==Path.Combine(f.Root,"approved-target.json"));
            var cs=ExactConnection(manifest);using var lease=Wait(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,default),"actual runtime admission");
            Need(lease.Cursor.ProtocolEpoch==Epoch&&lease.Documents.Any(d=>d.Id==DocumentId&&d.ObjectId==ObjectId&&d.Kind=="main"&&!d.Locked&&!d.IsStage&&!d.StageRest),"exact ordinary main owner absent");
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,Deployment);var baseline=Read(cs);Need(baseline.CreatedSystems.Length==0&&baseline.Created.Length==0&&baseline.Purchases.Length==0&&baseline.Audit.Length==0&&baseline.Journal.Length==0,"fresh J0 required");
            using(var mark=new FileStream(Path.Combine(Root,"wpf-attempt.json"),FileMode.CreateNew,FileAccess.Write))JsonSerializer.Serialize(mark,new{Database,DatabaseId,Deployment,Epoch,StartedUtc=DateTime.UtcNow});
            EstimateUiSettings.CheckProfileDirectory=Path.Combine(Root,"isolated-wpf-profile");Directory.CreateDirectory(EstimateUiSettings.CheckProfileDirectory);
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");app=Program.CreateApplication();GridEditInteraction.Install();
            ProcurementWindow Open(SqlWriteFeedCursor floor)=>new(cs,DocumentId,"QA exact extra purchase",Deployment,floor,reportObjectId:ObjectId,scopedReportOwner:()=>lease.Cursor){ShowActivated=true,ShowInTaskbar=false,Width=1366,Height=820};
            var window=Open(lease.Cursor);var pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();
            bool Ready()=>pane.IsLoaded&&pane.IsVisible&&pane.IsEnabled&&!pane.HasPendingScopedBuyOutcome&&Field<bool>(pane,"ScopedBuyReportReady")&&Field<bool>(pane,"CanStartScopedExtraDeletion");
            SqlServerProcurement.ScopedBuySnapshot Basis()=>Field<SqlServerProcurement.ScopedBuySnapshot>(pane,"_scopedBuySnapshot");
            Program.PumpUntil(Ready,"complete procurement snapshot");Need(Basis().Snapshot.DefaultExtraSystemId==(FixtureForRun.NewSection?(long?)null:Winner)&&Basis().Snapshot.Systems.Count==2&&Basis().Snapshot.Systems.Single(s=>s.Id==Winner).Order>Basis().Snapshot.Systems.Single(s=>s.Id==Peer).Order,"SQL default winner/display order mismatch");
            var grid=Named<DataGrid>(pane,"BuyGrid");
            if(FixtureForRun.SelectedPosition is long selected)
            {
                Need(Basis().Snapshot.Rows.Single(r=>r.PositionId==selected) is {SystemId:Peer,ProcurementId:4662,PositionOrder:2,OutOfKp:false},"exact selected existing section evidence absent");
                var target=grid.Items.OfType<ProcurementPreviewRow>().Single(r=>r.PositionId==selected);
                grid.ScrollIntoView(target);grid.UpdateLayout();var column=grid.Columns.Where(c=>c.Visibility==Visibility.Visible&&c.IsReadOnly).OrderBy(c=>c.DisplayIndex).First();
                Need(GridSelectionScope.SelectSingleCell(grid,new DataGridCellInfo(target,column)),"actual selected peer cell refused");
                Program.PumpUntil(()=>Ready()&&!Field<bool>(pane,"_buySelectionQueued")&&GridSelectionScope.Rows(grid).SequenceEqual(new object[]{target}),"actual peer section selection");
            }
            else {grid.UnselectAllCells();grid.UnselectAll();Program.PumpUntil(()=>Ready()&&!GridSelectionScope.HasSelection(grid)&&!Field<bool>(pane,"_buySelectionQueued"),"actual clear selection");}
            var more=CostTabToolbarChecks.Walk<Button>(pane).Single(b=>Equals(b.Content,"Ещё"));ContextMenu? menu=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((s,_)=>{if(s is ContextMenu m&&ReferenceEquals(m.PlacementTarget,more))menu=m;}),true);
            Click(more);Program.PumpUntil(()=>menu is {IsOpen:true},"actual procurement More menu");var add=menu!.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,"Докупили (нет в смете)…"));Need(add.IsEnabled,"actual extra command disabled");
            if(FixtureForRun.Stale)
            {
                // A genuinely independent peer, not a local field overwrite or
                // raw DML. Capture the old native section before the user modal.
                const string renamed="QA former default renamed by peer AA";
                var original=Wait(SqlSectionRenameOriginal.CaptureOwnedSchema32Async(cs,Deployment,DocumentId,Winner),"exact peer section original");
                var peerSession=Guid.NewGuid();var peer=SqlSectionRenameCommand.CreateOwnedSchema32(Deployment,original,Guid.NewGuid(),peerSession,renamed);
                var prepared=SqlWriteExecutor.Prepare(peer.Intent,peer);var ownerSession=Field<Guid>(pane,"_scopedBuySession");Need(peerSession!=ownerSession&&original.Name=="Вне КП ","wrong peer or old exact default");
                SqlWriteReceipt? peerReceipt=null;
                Fill(window,()=>add.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,add)),()=>
                {
                    var result=Wait(Task.Run(()=>SqlWriteExecutor.ExecutePrepared(cs,prepared)),"independent peer rename while actual modal held");
                    peerReceipt=SqlWriteReceipt.RequireConfirmed(peerSession,peer.Intent,result);
                    Need(peerReceipt.Changes.Count==1&&peerReceipt.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.System,Winner,"name")&&peerReceipt.Changes[0].Before.Equals(SqlWriteValue.From("Вне КП "))&&peerReceipt.Changes[0].After.Equals(SqlWriteValue.From(renamed)),"peer rename receipt mismatch");
                    Console.WriteLine($"OWNED_EXTRA_CREATE actual modal held; distinct peer rename confirmed receipt={peer.Intent.OperationId}");
                });menu.IsOpen=false;
                var footer=Named<TextBlock>(pane,"FooterText");
                try{Program.PumpUntil(()=>!pane.HasPendingScopedBuyOutcome&&!Field<bool>(pane,"_batchBusy")&&(footer.Text=="Данные или выбор изменились. Повторите ввод."||footer.Text=="Создание не отправлено: Выбранный раздел изменился. Обновите закупки."||footer.Text=="Данные или выбор изменились. Создание не отправлено."),"actual stale extra Save refused");}
                catch(TimeoutException){Console.Error.WriteLine($"OWNED_EXTRA_CREATE stale pending={pane.HasPendingScopedBuyOutcome} footer={footer.Text}");throw;}
                var afterPeer=Read(cs);Need(peerReceipt is not null&&afterPeer.Original==baseline.Original&&afterPeer.CreatedSystems.Length==0&&afterPeer.Created.Length==0&&afterPeer.Purchases.Length==0&&afterPeer.Audit.Length==1&&afterPeer.Journal.Length==1,"stale save mutated business graph or produced extra receipt");
                var peerJournal=afterPeer.Journal.Single();Need(peerJournal.Operation==peer.Intent.OperationId&&peerJournal.Session==peerSession&&peerJournal.Hash.SequenceEqual(Convert.FromHexString(peer.Intent.RequestFingerprint))&&peerJournal.Generated.Length==0&&SqlWriteReceiptCodec.Decode(peerJournal.Receipt,peer.Intent).Changes.SequenceEqual(peerReceipt!.Changes),"exact durable independent peer receipt mismatch");
                var audit=afterPeer.Audit.Single();Need(audit[1].Equals(SqlWriteValue.From("system"))&&audit[2].Equals(SqlWriteValue.From(Winner))&&audit[3].Equals(SqlWriteValue.From("rename"))&&audit[4].Equals(SqlWriteValue.From($"«Вне КП » → «{renamed}»; op={peer.Intent.OperationId:N}"))&&audit[5].Equals(SqlWriteValue.From((long)DocumentId))&&audit[6].Equals(SqlWriteValue.From((long)ObjectId)),"native peer audit mismatch");
                Need(baseline.SystemNames.Length==2&&baseline.SystemNames[0].SequenceEqual(new[]{SqlWriteValue.From(Winner),SqlWriteValue.From("Вне КП ")})&&afterPeer.SystemNames.Length==2&&afterPeer.SystemNames[0].SequenceEqual(new[]{SqlWriteValue.From(Winner),SqlWriteValue.From(renamed)})&&afterPeer.SystemNames[1].SequenceEqual(baseline.SystemNames[1]),"only intended peer section name may change");
                var renewed=Basis().Cursor;window.Close();window=Open(renewed);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();Program.PumpUntil(Ready,"reopened authoritative new default");var terminalPeer=Read(cs);
                Need(Basis().Snapshot.DefaultExtraSystemId==Peer&&Basis().Snapshot.Systems.Count==2&&terminalPeer.Original==afterPeer.Original&&terminalPeer.CreatedSystems.Length==0&&terminalPeer.Created.Length==0&&terminalPeer.Purchases.Length==0&&terminalPeer.SystemNames.Zip(afterPeer.SystemNames).All(pair=>pair.First.SequenceEqual(pair.Second))&&terminalPeer.Audit.Single().SequenceEqual(audit)&&terminalPeer.Journal.Single().Operation==peerJournal.Operation&&terminalPeer.Journal.Single().Receipt.SequenceEqual(peerJournal.Receipt)&&!File.Exists(guard.ReportPath),"fresh default/reopen or forbidden SQL mismatch");
                Console.WriteLine($"PASS 643 actual WPF stale default modal Save refused; peer rename winner={Winner} now default={Peer}, only peer receipt={peerJournal.Operation} J0->1; no new system/position/procurement, exact graph/reopen meta.rev blocks=0");return 0;
            }
            Fill(window,()=>add.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,add)));menu.IsOpen=false;
            var session=Field<Guid>(pane,"_scopedBuySession");SqlWritePreparedCommand? command=null;
            try{Program.PumpUntil(()=>{var pending=Member(pane,"_pendingScopedBuy");if(pending is not null)command=Field<SqlWritePreparedCommand>(pending,"Command");return Ready()&&Basis().ConfirmedExtraCreation is {PositionId:>0};},"actual extra creation confirmed/readback");}
            catch(TimeoutException){Console.Error.WriteLine($"OWNED_EXTRA_CREATE pending={pane.HasPendingScopedBuyOutcome} footer={Named<TextBlock>(pane,"FooterText").Text}");throw;}
            var after=Read(cs);Need(command?.Adapter is SqlServerProcurement.OwnedExtraCreate&&after.Original==baseline.Original&&after.CreatedSystems.Length==(FixtureForRun.NewSection?1:0)&&after.Created.Length==1&&after.Purchases.Length==1&&after.Audit.Length==1&&after.Journal.Length==1,"native graph/command mismatch");
            var intent=command!.Intent;var journal=after.Journal.Single();Need(journal.Operation==intent.OperationId&&journal.Session==session&&journal.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),"own durable receipt identity mismatch");
            var receipt=SqlWriteReceiptCodec.Decode(journal.Receipt,intent);Need(receipt.Changes.Count==1&&receipt.Changes[0].Target==new SqlWriteTarget(SqlWriteEntity.Contract,DocumentId,"extra_create"),"wrong receipt change");
            var ids=SqlServerProcurement.ExtraGeneratedIdentity.Decode(journal.Generated,intent,Deployment);var row=after.Created.Single();var cost=after.Purchases.Single();
            if(FixtureForRun.NewSection)
            {
                Need(ids.SystemId>Peer&&after.CreatedSystems.Single().SequenceEqual(new[]{SqlWriteValue.From(ids.SystemId),SqlWriteValue.From((long)DocumentId),SqlWriteValue.From(null),SqlWriteValue.From("Вне КП"),SqlWriteValue.From(10),SqlWriteValue.From(null),SqlWriteValue.From(""),SqlWriteValue.From(""),SqlWriteValue.From(null)})&&
                    Basis().Snapshot.DefaultExtraSystemId==ids.SystemId&&Basis().Snapshot.Systems.Count==3,"exact generated new section native/readback mismatch");
            }
            else Need(ids.SystemId==(FixtureForRun.SelectedPosition is not null?Peer:Winner)&&Basis().Snapshot.DefaultExtraSystemId==Winner&&Basis().Snapshot.Systems.Count==2,"existing selected/default section changed");
            Need(row.SequenceEqual(new[]{SqlWriteValue.From(ids.PositionId),SqlWriteValue.From(ids.SystemId),SqlWriteValue.From(Name),SqlWriteValue.From(Unit),SqlWriteValue.From(2.5d),SqlWriteValue.From(0d),SqlWriteValue.From(null),SqlWriteValue.From(true),SqlWriteValue.From(FixtureForRun.NewSection?0:FixtureForRun.SelectedPosition is not null?3:5),SqlWriteValue.From(null),SqlWriteValue.From(null),SqlWriteValue.From(null)})&&
                cost[0].Equals(SqlWriteValue.From(ids.ProcurementId))&&cost[1].Equals(SqlWriteValue.From(ids.PositionId))&&cost[2].Equals(SqlWriteValue.From(17.25d))&&cost[3].Equals(SqlWriteValue.From(Name))&&cost[4].Equals(SqlWriteValue.From("buy"))&&cost[5].Value is null&&cost[6].Value is DateTime&&cost[7].Value is string,"generated native position/cost/default section mismatch");
            Need(Basis().ConfirmedExtraCreation==(intent.OperationId,ids.PositionId)&&Basis().Snapshot.Rows.Single(r=>r.PositionId==ids.PositionId).OutOfKp&&grid.Items.OfType<ProcurementPreviewRow>().Any(r=>r.PositionId==ids.PositionId),"real readback did not expose created row");
            var floor=Basis().Cursor;window.Close();window=Open(floor);pane=(ProcurementPane)Named<ContentControl>(window,"InlinePaneHost").Content;window.Show();Program.PumpUntil(Ready,"real reopened procurement snapshot");var terminal=Read(cs);
            Need(terminal.Original==after.Original&&terminal.CreatedSystems.Length==after.CreatedSystems.Length&&terminal.CreatedSystems.Zip(after.CreatedSystems).All(pair=>pair.First.SequenceEqual(pair.Second))&&terminal.Created.Single().SequenceEqual(row)&&terminal.Purchases.Single().SequenceEqual(cost)&&terminal.Audit.Single().SequenceEqual(after.Audit.Single())&&terminal.Journal.Single().Operation==journal.Operation&&terminal.Journal.Single().Receipt.SequenceEqual(journal.Receipt)&&terminal.Journal.Single().Generated.SequenceEqual(journal.Generated)&&Basis().Snapshot.Rows.Single(r=>r.PositionId==ids.PositionId).OutOfKp&&!File.Exists(guard.ReportPath),"reopen changed graph/receipt or meta.rev used");
            Console.WriteLine($"PASS 643 bounded actual WPF {(FixtureForRun.SelectedPosition is not null?"explicit selected existing section":FixtureForRun.NewSection?"no-selection new system":"no-selection SQL-equivalent existing default")} system={ids.SystemId} peer={Peer}, created position={ids.PositionId} procurement={ids.ProcurementId} receipt={journal.Operation} J0->1 exact native graph/peer/reopen meta.rev blocks=0");return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}finally{EstimateUiSettings.CheckProfileDirectory=profile;app?.Shutdown();}
    }
}
