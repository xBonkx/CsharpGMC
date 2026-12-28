using System.Collections;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Command=GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectArchiveCommand;
using Header=GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectHeaderCommand;
using Proof=GmcSmeta.App.Checks.RuntimeKpApplicationActualChecks;

namespace GmcSmeta.App.Checks;

// A whole-folder marker, not a document or act archive. The selected owner has
// an ordinary KP, a linked MAIN and six signed acts with an explicit KS-3 ledger.
internal static class RuntimeFinalQaWholeObjectArchiveChecks
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812aa-object-archive-qa",Database="GmcSmetaPilot_TxMeasure_20261228WholeObjectArchiveT",Server="WIN-03810OJ4GLM",Deployment="e123e88b63b64bcb975587db9c43e92a";
    private static readonly Guid DatabaseGuid=Guid.Parse("5755bdcc-47bc-4188-ada4-fb2ebf7de224"),Epoch=Guid.Parse("b5aeba59-b54e-46fe-b48d-c7bef309dd78");
    private const int Owner=6,Kp=8,Main=31;private const long Legal=6;
    internal static string ManifestPath=>Path.Combine(Root,"approved-target.json");
    private const string YearRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812ab-archive-year-qa",YearDatabase="GmcSmetaPilot_TxMeasure_20261228ArchiveYearU",YearDeployment="a9e69e5c271c4c779189fc1b3df69640";
    private static readonly Guid YearGuid=Guid.Parse("c481434b-5fab-4d62-9616-f1cf7db283bc"),YearEpoch=Guid.Parse("ba902925-bd6f-4ad5-93ef-3d15c6ab3e0d");
    internal static string YearManifestPath=>Path.Combine(YearRoot,"approved-target.json");
    private const string RenameRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812ac-object-rename-qa",RenameDatabase="GmcSmetaPilot_TxMeasure_20261228ObjectRenameV",RenameDeployment="ea64d8df918a43e5bcc333622191caa2";
    private static readonly Guid RenameGuid=Guid.Parse("a4ce1c53-fcd5-425c-9f19-b42a906580ee"),RenameEpoch=Guid.Parse("56ba8aa8-4f71-4ff9-a6c7-9b9d2d0ff907");
    internal static string RenameManifestPath=>Path.Combine(RenameRoot,"approved-target.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("WHOLE_OBJECT_ARCHIVE: "+why);}
    private static object? F(object? target,string key)=>target?.GetType().GetField(key,Members)?.GetValue(target)??target?.GetType().GetProperty(key,Members)?.GetValue(target);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    private sealed record Journal(Guid Op,Guid Owner,byte[] Hash);
    private sealed record Native(SqlWriteFeedCursor Cursor,Dictionary<string,object?> ObjectRow,object[][] Others,long Audit,long Signed,Journal[] Journal);
    private static Native Read(string cs,string nonce,SqlWriteFeedCursor floor)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>{
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects WHERE id=@owner;
            SELECT * FROM dbo.objects WHERE id<>@owner ORDER BY id;
            SELECT * FROM dbo.contracts ORDER BY id;
            SELECT * FROM dbo.agreements ORDER BY id;
            SELECT * FROM dbo.companies ORDER BY id;
            SELECT * FROM dbo.tags ORDER BY id;
            SELECT s.* FROM dbo.systems s JOIN dbo.contracts c ON c.id=s.contract_id WHERE c.object_id=@owner ORDER BY s.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN dbo.contracts c ON c.id=s.contract_id WHERE c.object_id=@owner ORDER BY p.id;
            SELECT p.* FROM dbo.procurement p JOIN dbo.positions x ON x.id=p.position_id JOIN dbo.systems s ON s.id=x.system_id JOIN dbo.contracts c ON c.id=s.contract_id WHERE c.object_id=@owner ORDER BY p.id;
            SELECT * FROM dbo.acts ORDER BY id;
            SELECT x.* FROM dbo.act_lines x JOIN dbo.acts a ON a.id=x.act_id JOIN dbo.contracts c ON c.id=a.contract_id WHERE c.object_id=@owner ORDER BY x.id;
            SELECT a.* FROM dbo.attachments a JOIN dbo.contracts c ON c.id=a.contract_id WHERE c.object_id=@owner ORDER BY a.id;
            SELECT * FROM dbo.agreement_files WHERE agreement_id=@legal ORDER BY id;
            SELECT * FROM dbo.agreement_migration_links ORDER BY document_id;
            SELECT [key],[value] FROM dbo.meta WHERE [key]=@ledger;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.change_log),(SELECT COUNT_BIG(*) FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id WHERE c.object_id=@owner AND a.signed=1);
            SELECT operation_id,client_session_id,request_hash FROM dbo.gmc_write_operations ORDER BY operation_id;
            """,conn,tx);
        cmd.Parameters.AddWithValue("@owner",(long)Owner);cmd.Parameters.AddWithValue("@legal",Legal);cmd.Parameters.AddWithValue("@ledger",SqlServerKsExplicitGroups.Key(Legal));
        using var cancel=SqlReadCancellation.Register(cmd,ct);using var rd=SqlReadCancellation.ExecuteReader(cmd,ct);
        Need(rd.Read(),"object row absent");var native=new Dictionary<string,object?>(StringComparer.Ordinal);
        for(int i=0;i<rd.FieldCount;i++)native.Add(rd.GetName(i),rd.IsDBNull(i)?null:rd.GetValue(i));
        Need(!rd.Read()&&rd.NextResult(),"ambiguous object row");var other=new List<object[]>();
        for(int table=0;table<14;table++)
        {
            long rows=0;while(rd.Read()){ct.ThrowIfCancellationRequested();var row=new object[rd.FieldCount];Need(rd.GetValues(row)==row.Length,"short native row");other.Add(row);rows++;}
            if(table==13)Need(rows==1,"exact old explicit KS3 ledger absent");
            Need(rd.NextResult(),"missing native result set");
        }
        Need(rd.Read(),"counters absent");long audit=rd.GetInt64(0),signed=rd.GetInt64(1);Need(!rd.Read()&&rd.NextResult(),"journal absent");
        var journal=new List<Journal>();while(rd.Read())journal.Add(new(rd.GetGuid(0),rd.GetGuid(1),(byte[])rd.GetValue(2)));
        Need(!rd.NextResult(),"unexpected native result set");return new Native(cursor,native,other.ToArray(),audit,signed,journal.ToArray());
    },CancellationToken.None));
    private static void Preserve(Native before,Native after,SqlWriteIntent? intent)
    {
        Need(after.Cursor.IsCompletedContinuationOf(before.Cursor)&&Proof.SameRows(before.Others,after.Others)&&after.Signed==6&&
            after.ObjectRow.Count==before.ObjectRow.Count&&after.Audit==before.Audit+(intent is null?0:1)&&after.Journal.Length==before.Journal.Length+(intent is null?0:1)&&
            before.Journal.All(x=>after.Journal.Any(y=>x.Op==y.Op&&x.Owner==y.Owner&&x.Hash.SequenceEqual(y.Hash))),"collateral/ledger/native counts changed");
        foreach(var field in before.ObjectRow)
        {
            Need(after.ObjectRow.TryGetValue(field.Key,out var value),"native object field absent");
            var change=intent?.Changes.SingleOrDefault(x=>x.Target.Field==field.Key);
            if(change is null)Need(Proof.SameValue(field.Value,value),"unaddressed object field changed: "+field.Key);
            else Need(change.Target==new SqlWriteTarget(SqlWriteEntity.Object,Owner,field.Key)&&change.Expected.MatchesNative(field.Value)&&change.Desired.MatchesNative(value),"exact addressed archive field differs");
        }
    }
    internal static int Run(string manifestPath)
    {
        bool yearCase=Path.GetFullPath(manifestPath)==YearManifestPath,renameCase=Path.GetFullPath(manifestPath)==RenameManifestPath;
        var root=renameCase?RenameRoot:yearCase?YearRoot:Root;var database=renameCase?RenameDatabase:yearCase?YearDatabase:Database;var deployment=renameCase?RenameDeployment:yearCase?YearDeployment:Deployment;
        var guid=renameCase?RenameGuid:yearCase?YearGuid:DatabaseGuid;var epoch=renameCase?RenameEpoch:yearCase?YearEpoch:Epoch;
        var markerPath=Path.Combine(root,renameCase?"object-rename-attempt.json":yearCase?"archive-year-attempt.json":"whole-object-archive-attempt.json");
        Application? app=null;MainWindow? main=null;string phase="preflight";var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("WHOLE_OBJECT_ARCHIVE timeout phase="+phase+"; never replay consumed fixture");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(145),Timeout.InfiniteTimeSpan);
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==Server&&Path.GetFullPath(manifestPath)==(renameCase?RenameManifestPath:yearCase?YearManifestPath:ManifestPath)&&!File.Exists(markerPath),"exact pristine isolated T required");
            string Text(JsonElement x,string name)=>x.GetProperty(name).GetString()??"";
            using var manifest=JsonDocument.Parse(File.ReadAllText(manifestPath));var info=manifest.RootElement;
            Need(Text(info,"Server")==Server&&Text(info,"Database")==database&&Guid.Parse(Text(info,"DatabaseGuid"))==guid&&Text(info,"EvidenceDirectory")==root,"wrong T manifest");
            using var install=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"installation-status.json")));var status=install.RootElement;
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==Server&&Text(status,"Database")==database&&Guid.Parse(Text(status,"DatabaseGuid"))==guid&&
                Text(status,"Deployment")==deployment&&Guid.Parse(Text(status,"Epoch"))==epoch&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong T install");
            var cs=Text(info,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,Server,database,guid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,CancellationToken.None));var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var obj=lease.Objects.Single(x=>x.Id==Owner);var docs=lease.Documents.Where(x=>x.ObjectId==Owner).OrderBy(x=>x.Id).ToArray();
            Need(nonce==deployment&&lease.Cursor.ProtocolEpoch==epoch&&!obj.Archived&&docs.Length==2&&docs[0] is {Id:Kp,Kind:"kp",Positions:41,LegalIdentity.AgreementId:null}&&docs[1] is {Id:Main,Kind:"main",Positions:259,LegalIdentity.AgreementId:Legal,LegalIdentity.ActiveCard:true},"exact mixed original folder differs");
            var before=Read(cs,nonce,lease.Cursor);Need(before.Journal.Length==0&&before.Audit==27657&&before.Signed==6&&Equals(before.ObjectRow["archived"],false)&&before.ObjectRow["archived_on"] is null,"wrong pristine native T");
            if(renameCase)
            {
                var renameBasis=Await(Header.CaptureRenameAsync(cs,nonce,Owner,before.Cursor));
                Need(renameBasis.Id==Owner&&renameBasis.Name==obj.Name,"exact existing rename owner not admitted");
            }
            else
            {
                var original=Await(Command.CaptureAsync(cs,nonce,before.Cursor,obj));
                Need(original.Documents.Select(x=>x.Id).Order().SequenceEqual([Kp,Main]),"exact archive preview membership differs");
            }
            Console.WriteLine(renameCase?"OBJECT_RENAME_BASELINE owner=6 kp=8 main=31 legal=6 signed_acts=6 exact_ks3_ledger=true J0":"WHOLE_OBJECT_ARCHIVE_BASELINE owner=6 kp=8 main=31 legal=6 signed_acts=6 exact_ks3_ledger=true J0");
            var profile=Path.Combine(root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            TreeViewItem? watch=null;ContextMenu? opened=null;
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,new RoutedEventHandler((sender,_)=>{if(watch is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watch))opened=menu;}),true);
            main.InitializeWorkspaceNavigation();main.Show();var init=main.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"T actual workspace");Need(init.GetAwaiter().GetResult(),"workspace failed");main.Activate();
            main.RetentionOpen(Kp);var host=Named<ContentControl>(main,"PageHost");var tree=Named<TreeView>(main,"NavigationTree");
            Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&F(p,"_materialsPrewarmScheduled") is false&&F(p,"_estimate") is EstimateDocument d&&d.ContractId==Kp,"actual KP owner page");
            bool Idle()=>F(main,"_objectArchiveBusy") is false&&F(main,"_objectArchivePending") is null&&F(main,"_objectCardTransitionPending") is false&&F(main,"_objectHeaderBusy") is false&&F(main,"_objectHeaderPending") is null&&F(main,"_ownedPageRenameDraft") is null;
            ObjectRow Shown()=>((IEnumerable<ObjectRow>)F(main,"_objects")!).Single(x=>x.Id==Owner);
            TreeViewItem? Node()=>((Dictionary<int,TreeViewItem>)F(main,"_objectNodes")!).GetValueOrDefault(Owner);
            var owner=(Guid)F(main,renameCase?"_objectHeaderSession":"_objectArchiveSession")!;Need(owner!=Guid.Empty,"actual own session absent");
            MenuItem Menu(bool restore,string? caption=null)
            {
                Program.PumpUntil(()=>Idle()&&Node() is { },"actual object node ready");
                var node=Node()!;node.IsSelected=true;node.BringIntoView();tree.UpdateLayout();node.Focus();
                Program.PumpUntil(()=>Idle()&&ReferenceEquals(Node(),node),"actual selected object settled");
                Need(node.Tag is ObjectRow current&&current==Shown()&&current.Archived==restore&&node.IsLoaded&&node.IsVisible&&node.IsEnabled&&ReferenceEquals(ContextMenuTarget.KeyboardTreeNode(tree),node),"actual tree owner differs");
                watch=node;opened=null;
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,null,[node,true,-1d,-1d],null)!;
                Need(ContextMenuTarget.IsKeyboardInvocation(args),"actual keyboard context route required");node.RaiseEvent(args);Need(args.Handled,"actual context event not routed");
                Program.PumpUntil(()=>opened is {IsOpen:true},"actual object menu opened");
                Need(ReferenceEquals(opened!.PlacementTarget,node),"wrong actual menu target");
                var item=opened.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,caption??(restore?"Вернуть в работу":"Архивировать папку…")));Need(item.IsEnabled,"actual object action refused");return item;
            }
            if(renameCase)
            {
                const string next="QA-V1 object";string originalName=obj.Name;
                object[] History(bool undo)=>((IEnumerable)F(main,undo?"_objectHeaderUndo":"_objectHeaderRedo")!).Cast<object>().ToArray();
                void Frame(string name)
                {
                    Program.PumpUntil(()=>Idle()&&Shown().Name==name&&!Shown().Archived&&Node() is {IsLoaded:true,IsVisible:true},"actual renamed object node");
                    var node=Node()!;
                    Need(node.Tag is ObjectRow current&&current==Shown()&&Equals(node.Header,name),"actual object tree title did not publish");
                }
                void Prompt(bool submit)
                {
                    var item=Menu(false,"Переименовать");bool handled=false;
                    CostTabToolbarChecks.OpenModal<PromptDialog>(()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),dialog=>{
                        try
                        {
                            Need(ReferenceEquals(dialog.Owner,main)&&dialog.Title=="Переименовать объект"&&dialog.RawValue==originalName,"wrong exact rename prompt owner/title/original");
                            var box=CostTabToolbarChecks.Walk<TextBox>(dialog).Single();Need(!box.IsReadOnly&&box.IsEnabled&&box.IsVisible,"actual rename field unavailable");box.Text=next;
                            var button=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>submit?b.IsDefault:b.IsCancel);Need(button.IsEnabled&&button.IsVisible,"actual rename action unavailable");
                            if(submit){using var marker=new FileStream(markerPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);JsonSerializer.Serialize(marker,new{database,guid,deployment,epoch,Owner,Session=owner});marker.Flush(true);}
                            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));handled=true;
                        }
                        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);}
                    });
                    Need(handled,"actual rename prompt missing");Program.PumpUntil(Idle,"actual rename prompt settled");
                }
                phase="rename_cancel";Prompt(false);Preserve(before,Read(cs,nonce,before.Cursor),null);
                Need(!File.Exists(markerPath)&&History(true).Length==0&&History(false).Length==0,"rename Cancel created history");Frame(originalName);
                Console.WriteLine("OBJECT_RENAME_CANCEL actual=true journal=0");
                var basis=Await(Header.CaptureRenameAsync(cs,nonce,Owner,(SqlWriteFeedCursor)F(main,"ScopedShellCursor")!));
                Need(basis.Name==originalName&&basis.Id==Owner,"original rename basis altered");
                Native current=before;SqlWriteIntent? previous=null;
                void ConfirmRename(bool forward,long journal)
                {
                    var stack=History(forward);Need(stack.Length==1&&History(!forward).Length==0,"wrong exact object history stack");
                    var entry=stack[0];var cmd=(Header)F(entry,"Command")!;var result=(SqlWriteExecutionResult)F(entry,"Result")!;var intent=cmd.Intent;
                    Need(F(entry,"ObjectId") is int id&&id==Owner&&Equals(F(entry,"Nonce"),nonce)&&intent.ClientSessionId==owner&&intent.ProtocolEpoch==epoch&&intent.Kind==Header.FixtureKind&&
                        intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Object,Owner,"name")&&
                        change.Expected.MatchesNative(forward?originalName:next)&&change.Desired.MatchesNative(forward?next:originalName)&&
                        intent.Expectations.Any(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.Object,Owner,"archived")&&x.Expected.MatchesNative(false)),"wrong exact name-only own intent");
                    if(previous is null)Need(intent.RequestFingerprint==Header.CreateRename(nonce,basis,next,intent.OperationId,owner).Intent.RequestFingerprint,"forward rename differs from exact native basis");
                    else Need(intent.Changes.All(c=>previous.Changes.Any(p=>p.Target==c.Target&&p.Expected.Equals(c.Desired)&&p.Desired.Equals(c.Expected))),"history not exact own inverse");
                    _=SqlWriteReceipt.RequireConfirmed(owner,intent,result);
                    var after=Read(cs,nonce,current.Cursor);Preserve(current,after,intent);
                    var j=after.Journal.Single(x=>current.Journal.All(p=>p.Op!=x.Op));
                    Need(after.Journal.Length==journal&&j.Op==intent.OperationId&&j.Owner==owner&&j.Hash.SequenceEqual(Convert.FromHexString(intent.RequestFingerprint)),"wrong durable own journal");
                    Proof.Receipt(cs,nonce,intent);Frame(forward?next:originalName);current=after;previous=intent;
                    Console.WriteLine($"OBJECT_RENAME_RECEIPT journal={journal} forward={forward} exact_native_name=true");
                }
                void HistoryGesture(bool undo)
                {
                    var item=Menu(false,undo?"Отменить изменение объекта":"Вернуть изменение объекта");item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));
                    Program.PumpUntil(()=>Idle()&&History(!undo).Length==1,"actual object history resolved");
                }
                phase="rename_save";Prompt(true);ConfirmRename(true,1);
                phase="rename_undo";HistoryGesture(true);ConfirmRename(false,2);
                phase="rename_redo";HistoryGesture(false);ConfirmRename(true,3);
                phase="rename_restore";HistoryGesture(true);ConfirmRename(false,4);
                Need(current.ObjectRow.All(p=>Proof.SameValue(p.Value,before.ObjectRow[p.Key]))&&!File.Exists(guard.ReportPath),"exact original object restoration or strict guard failed");
                main.Close();Need(!main.IsVisible,"clean shell refused");main=null;
                Console.WriteLine("OBJECT_RENAME_RESULT actual_cancel=true save_undo_redo_restore=true name_only_receipts=true archived_state_unchanged=true signed_acts_and_ks3_ledger_preserved=true both_documents_all_native_rows_preserved=true journal=4 clean_close=true meta_rev=0");
                return 0;
            }
            void Archive(bool yes)
            {
                var item=Menu(false);var known=Application.Current.Windows.Cast<Window>().ToHashSet();bool seen=false;
                var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
                timer.Tick+=(_,_)=>{
                    try
                    {
                        var windows=Application.Current.Windows.Cast<Window>().Where(w=>!known.Contains(w)&&w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,main)).ToArray();
                        if(windows.Length==0)return;
                        Need(windows.Length==1&&!seen,"unexpected archive modal");var w=windows[0];var body=string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(w).Select(x=>x.Text));
                        Need(w.GetType()==typeof(Window)&&w.Title=="Архивирование папки"&&body.Contains($"Архивировать ВСЮ папку «{obj.Name}»?",StringComparison.Ordinal)&&
                            body.Contains("Будут скрыты из работы все документы (2), включая КП, договоры, ДС и этапы.",StringComparison.Ordinal)&&
                            docs.All(d=>body.Contains("• "+d.NavigationName,StringComparison.Ordinal))&&body.Contains("Ничего не удаляется. Это не архивирование отдельной сметы.",StringComparison.Ordinal),"unknown archive preview; never answer");
                        var buttons=CostTabToolbarChecks.Walk<Button>(w).ToArray();var no=buttons.Single(x=>Equals(x.Content,"Нет"));var accept=buttons.Single(x=>Equals(x.Content,"Да"));
                        Need(no.IsDefault&&!accept.IsDefault&&no.IsEnabled&&accept.IsEnabled,"default No or actual confirmation differs");
                        if(yes){using var marker=new FileStream(markerPath,FileMode.CreateNew,FileAccess.Write,FileShare.None);JsonSerializer.Serialize(marker,new{Database=database,DatabaseGuid=guid,Deployment=deployment,Epoch=epoch,Owner,Session=owner});marker.Flush(true);}
                        seen=true;var b=yes?accept:no;b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
                    }
                    catch(Exception ex){timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);}
                };
                timer.Start();try{item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item));Program.PumpUntil(()=>seen&&Idle(),"actual archive confirm and settle");}finally{timer.Stop();}
                Need(seen,"actual archive dialog missing");
            }
            Command.Basis Capture()=>Await(Command.CaptureAsync(cs,nonce,(SqlWriteFeedCursor)F(main,"ScopedShellCursor")!,Shown()));
            Native Confirm(Native prior,Command.Basis basis,Command.Action action,int? year=null)
            {
                var after=Read(cs,nonce,prior.Cursor);Need(after.Journal.Length==prior.Journal.Length+1,"missing native own journal");
                var j=after.Journal.Single(x=>prior.Journal.All(p=>p.Op!=x.Op));var cmd=new Command(nonce,basis,action,year,j.Op,owner);
                Need(j.Owner==owner&&j.Hash.SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&cmd.Intent.Changes.Count==(action==Command.Action.Year?1:2)&&
                    cmd.Intent.Changes.Select(x=>x.Target.Field).ToHashSet().SetEquals(action==Command.Action.Year?new[]{"archived_on"}:new[]{"archived","archived_on"}),"actual exact object intent differs");
                Preserve(prior,after,cmd.Intent);Proof.Receipt(cs,nonce,cmd.Intent);
                Console.WriteLine($"WHOLE_OBJECT_ARCHIVE_RECEIPT action={action} J={after.Journal.Length} exact_native=true");return after;
            }
            phase="cancel";Archive(false);Preserve(before,Read(cs,nonce,before.Cursor),null);Need(!File.Exists(markerPath)&&!Shown().Archived,"cancel archived object");Console.WriteLine("WHOLE_OBJECT_ARCHIVE_CANCEL J0 default_no=true");
            phase="archive";var ready=Capture();Archive(true);Program.PumpUntil(()=>Idle()&&Shown().Archived,"actual archived owner");
            var archived=Confirm(before,ready,Command.Action.Archive);
            phase="restore";Named<RadioButton>(main,"ArchiveMode").IsChecked=true;Program.PumpUntil(()=>Idle()&&F(main,"CurrentMode") is NavigationMode.Archive&&Node() is {IsVisible:true},"actual archive navigation");
            if(yearCase)
            {
                phase="archive_year_invalid_cancel";var basis=Capture();Need(basis.State.Archived==true&&basis.State.ArchivedOn is not null,"actual archived date absent");
                var originalYear=basis.State.ArchivedOn!.Value.Year;var priorYear=originalYear-1;
                Need(priorYear>=2000&&priorYear>=basis.Today.Year-7&&priorYear<=basis.Today.Year,"exact prior-year chip unavailable");
                void YearDialog(bool submit)
                {
                    var item=Menu(true,"Изменить год в архиве…");bool handled=false;
                    CostTabToolbarChecks.OpenModal<ArchiveYearDialog>(()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)),dialog=>{
                        var box=Named<TextBox>(dialog,"YearBox");var move=Named<Button>(dialog,"MoveButton");var validation=Named<TextBlock>(dialog,"YearValidationMessage");
                        Need(ReferenceEquals(dialog.Owner,main)&&Named<TextBlock>(dialog,"ObjectName").Text==obj.Name&&dialog.Year==originalYear&&box.Text==originalYear.ToString(System.Globalization.CultureInfo.InvariantCulture)&&move.IsEnabled,"wrong actual archive-year modal");
                        box.Text="1999";Need(!move.IsEnabled&&!string.IsNullOrEmpty(validation.Text),"invalid archive year not blocked");
                        if(submit)
                        {
                            var chip=CostTabToolbarChecks.Walk<ToggleButton>(dialog).Single(b=>Equals(b.Tag,priorYear));
                            Need(chip.IsEnabled&&chip.IsVisible,"actual prior year chip unavailable");chip.RaiseEvent(new RoutedEventArgs(ToggleButton.ClickEvent,chip));
                            Need(dialog.Year==priorYear&&box.Text==priorYear.ToString(System.Globalization.CultureInfo.InvariantCulture)&&chip.IsChecked==true&&move.IsEnabled&&validation.Text=="","actual prior-year chip did not select exact value");
                            move.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,move));
                        }
                        else
                        {
                            var cancel=CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel);
                            Need(cancel.IsEnabled&&cancel.IsVisible,"actual year Cancel unavailable");cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,cancel));
                        }
                        handled=true;
                    });
                    Need(handled,"actual archive-year form not visited");Program.PumpUntil(Idle,"actual archive-year form settled");
                }
                YearDialog(false);Preserve(archived,Read(cs,nonce,archived.Cursor),null);
                Need(Shown().Archived&&Shown().ArchivedOn.StartsWith(originalYear.ToString(System.Globalization.CultureInfo.InvariantCulture),StringComparison.Ordinal),"invalid year/Cancel moved the archive");
                Console.WriteLine("ARCHIVE_YEAR_INVALID_CANCEL actual_invalid_disabled=true unchanged_journal=1");
                phase="archive_year_save";var yearBasis=Capture();YearDialog(true);
                Program.PumpUntil(()=>Idle()&&Shown().Archived&&Shown().ArchivedOn.StartsWith(priorYear.ToString(System.Globalization.CultureInfo.InvariantCulture),StringComparison.Ordinal),"actual changed archive year published");
                archived=Confirm(archived,yearBasis,Command.Action.Year,priorYear);
                Need(Equals(archived.ObjectRow["archived"],true)&&Equals(archived.ObjectRow["archived_on"],SqlServerWorkspace.ObjectArchiveDateInYear(basis.State.ArchivedOn!.Value,priorYear))&&archived.Journal.Length==2,"year changed non-date state or wrong date");
                Console.WriteLine($"ARCHIVE_YEAR_CHANGED previous={originalYear} selected={priorYear} exact_native_date_only=true journal=2");
            }
            phase="restore";var archivedBasis=Capture();var restore=Menu(true);restore.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,restore));Program.PumpUntil(()=>Idle()&&!Shown().Archived,"actual restore");
            var restored=Confirm(archived,archivedBasis,Command.Action.Restore);
            Need(restored.ObjectRow.All(p=>Proof.SameValue(p.Value,before.ObjectRow[p.Key]))&&restored.Journal.Length==(yearCase?3:2)&&!File.Exists(guard.ReportPath),"exact original folder restoration or strict guard failed");
            main.Close();Need(!main.IsVisible,"clean shell refused");main=null;
            Console.WriteLine(yearCase?"ARCHIVE_YEAR_RESULT actual_invalid_cancel=true actual_year_move=true exact_date_only_receipt=true archive_setup_restore_exact=true signed_acts_and_ks3_ledger_preserved=true journal=3 clean_close=true meta_rev=0":"WHOLE_OBJECT_ARCHIVE_RESULT actual_default_no=true archive_restore=true exact_two_receipts=true signed_acts_and_ks3_ledger_preserved=true both_documents_all_native_rows_preserved=true journal=2 clean_close=true meta_rev=0 no_fake_undo=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();if(File.Exists(markerPath))Environment.Exit(1);return 1;}
        finally{main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
