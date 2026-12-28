using System.Collections;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using CreateCommand=GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectCreateCommand;

namespace GmcSmeta.App.Checks;

// One fresh, pinned full-server backup copy. Actual ordinary toolbar and dialog;
// never replay an operation, never create folders/files, never invent a delete/Undo.
internal static class RuntimeFinalQaObjectCreateChecks
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812m-object-create-qa";
    private const string Database="GmcSmetaPilot_TxMeasure_20261228ObjectCreateK",Server="WIN-03810OJ4GLM";
    private const string Deployment="ff336e50823540e48bb77ba0a98ceb8c";
    private static readonly Guid DatabaseGuid=Guid.Parse("0fb50ae7-9f30-4efa-9fdb-dcdd06f0f81a"),Epoch=Guid.Parse("f2f5be0f-18b9-4bf8-bece-18307e8bbca3");
    private const int GeneratedId=30021;
    internal static string ManifestPath=>Path.Combine(Root,"approved-target.json");
    private static string Marker=>Path.Combine(Root,"object-create-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_OBJECT_CREATE: "+why);}
    private static T F<T>(object target,string field)=>RuntimeArchivedAttachmentMenuChecks.Field<T>(target,field);
    private static T P<T>(object target,string property)=>(T)target.GetType().GetProperty(property,Members)!.GetValue(target)!;
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"actual button unavailable");((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}

    private sealed record Native(SqlWriteFeedCursor Cursor,object[][] Objects,object[][] Contracts,object[][] Agreements,object[][] Tags,
        string Tag,ObjectProperties? Created,long Audit,long Journal);
    private static Native Read(string cs,string nonce,SqlWriteFeedCursor floor)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
    {
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.objects ORDER BY id;
            SELECT * FROM dbo.contracts ORDER BY id;
            SELECT * FROM dbo.agreements ORDER BY id;
            SELECT * FROM dbo.tags ORDER BY id;
            SELECT [key] FROM dbo.tags WHERE id=1;
            SELECT name,customer,address,folder,note,form FROM dbo.objects WHERE id=@created AND archived=0 AND archived_on IS NULL;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.change_log),(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations);
            """,conn,tx);
        cmd.Parameters.Add("@created",SqlDbType.BigInt).Value=GeneratedId;
        using var cancel=SqlReadCancellation.Register(cmd,ct);using var rd=SqlReadCancellation.ExecuteReader(cmd,ct);
        object[][] Rows(){var rows=new List<object[]>();while(rd.Read()){ct.ThrowIfCancellationRequested();var row=new object[rd.FieldCount];Need(rd.GetValues(row)==row.Length,"short native row");rows.Add(row);}Need(rd.NextResult(),"missing native result");return rows.ToArray();}
        var objects=Rows();var contracts=Rows();var agreements=Rows();var tags=Rows();
        Need(rd.Read()&&!rd.IsDBNull(0),"known exact tag absent");var tag=rd.GetString(0);Need(!rd.Read()&&rd.NextResult(),"ambiguous native tag");
        ObjectProperties? newRow=rd.Read()?new(rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.GetString(3),rd.GetString(4),rd.GetString(5)):null;
        Need(!rd.Read()&&rd.NextResult()&&rd.Read(),"ambiguous native created card/audit");
        var audit=rd.GetInt64(0);var journal=rd.GetInt64(1);Need(!rd.Read()&&!rd.NextResult(),"unexpected native result");
        return new Native(cursor,objects,contracts,agreements,tags,tag,newRow,audit,journal);
    },CancellationToken.None));
    private static bool SameValue(object a,object b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),_=>Equals(a,b)
    };
    private static bool SameRows(object[][] a,object[][] b)=>a.Length==b.Length&&a.Zip(b).All(p=>p.First.Length==p.Second.Length&&p.First.Zip(p.Second).All(x=>SameValue(x.First,x.Second)));
    private static void Preserve(Native before,Native after,bool created,ObjectProperties? expected)
    {
        Need(after.Cursor.IsCompletedContinuationOf(before.Cursor)&&after.Created==expected&&after.Tag==before.Tag&&
            after.Objects.Length==before.Objects.Length+(created?1:0)&&
            SameRows(before.Objects,after.Objects.Take(before.Objects.Length).ToArray())&&SameRows(before.Contracts,after.Contracts)&&
            SameRows(before.Agreements,after.Agreements)&&SameRows(before.Tags,after.Tags)&&
            after.Audit==before.Audit+(created?1:0)&&after.Journal==(created?1:0),"native object/document/legal/tag postimage differs");
    }
    private static void CheckReceipt(string cs,string nonce,SqlWriteIntent intent)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("""
            SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity
            FROM dbo.gmc_write_operations WHERE operation_id=@operation;
            """,conn,tx);cmd.Parameters.Add("@operation",SqlDbType.UniqueIdentifier).Value=intent.OperationId;
        using var rd=cmd.ExecuteReader();Need(rd.Read()&&rd.GetGuid(0)==intent.OperationId&&rd.GetGuid(1)==intent.ClientSessionId&&
            ((byte[])rd.GetValue(2)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&rd.GetInt32(3)==SqlWriteReceiptCodec.Version&&rd.GetByte(4)==1&&!rd.IsDBNull(5)&&!rd.IsDBNull(6),"exact durable own generated receipt absent");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])rd.GetValue(5),intent);var change=intent.Changes.Single();
        Need(receipt.Changes.Count==1&&receipt.Changes[0].Target==change.Target&&receipt.Changes[0].Before.Equals(change.Expected)&&receipt.Changes[0].After.Equals(change.Desired)&&
            SqlWriteGeneratedIds.Decode((byte[])rd.GetValue(6),intent,nonce,1).Single()==GeneratedId,"generated receipt payload/native ID differs");
        Need(!rd.Read()&&!rd.NextResult(),"ambiguous receipt");rd.Close();tx.Commit();
    }

    internal static int Run(string manifestPath)
    {
        Application? app=null;MainWindow? shell=null;var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
                Environment.MachineName==Server&&Path.GetFullPath(manifestPath)==ManifestPath&&!File.Exists(Marker),"exact fresh K fixture required");
            string Text(System.Text.Json.JsonElement x,string name)=>x.GetProperty(name).GetString()??"";
            using var manifest=System.Text.Json.JsonDocument.Parse(File.ReadAllText(ManifestPath));var targetInfo=manifest.RootElement;
            Need(Text(targetInfo,"Database")==Database&&Text(targetInfo,"Server")==Server&&Guid.Parse(Text(targetInfo,"DatabaseGuid"))==DatabaseGuid&&Text(targetInfo,"EvidenceDirectory")==Root,"wrong approved fixture");
            using var install=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"installation-status.json")));var status=install.RootElement;
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Database")==Database&&Text(status,"Server")==Server&&Guid.Parse(Text(status,"DatabaseGuid"))==DatabaseGuid&&
                Text(status,"Deployment")==Deployment&&Guid.Parse(Text(status,"Epoch"))==Epoch&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong runtime installation");
            var cs=Text(targetInfo,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,Server,Database,DatabaseGuid);
            using(var verify=new SqlConnection(target.ConnectionString)){verify.Open();target.RequireIdentity(verify);}
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,CancellationToken.None));
            var nonce=lease.Nonce;using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            Need(nonce==Deployment&&lease.Cursor.ProtocolEpoch==Epoch&&!lease.Cursor.IsPartial,"owned startup mismatch");
            var before=Read(cs,nonce,lease.Cursor);
            Need(before.Journal==0&&before.Audit==27657&&before.Objects.Length==24&&before.Contracts.Length==53&&before.Agreements.Length==13&&before.Tags.Length==3&&before.Created is null&&before.Tag.Length>0,"exact pristine native K baseline differs");
            var basis=Await(CreateCommand.CaptureAsync(cs,nonce,before.Cursor));Need(basis.Tags.Any(t=>t.Key==before.Tag)&&basis.Cursor.IsSameCompletedCheckpoint(before.Cursor),"mandatory typed create capability unavailable");
            Console.WriteLine("FINAL_QA_OBJECT_CREATE_BASELINE objects=24 contracts=53 agreements=13 tags=3 journal=0");
            var profile=Path.Combine(Root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();shell=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(shell,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            shell.InitializeWorkspaceNavigation();shell.Show();var init=shell.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"object create workspace");Need(init.GetAwaiter().GetResult(),"workspace failed");
            Need(P<NavigationMode>(shell,"CurrentMode")==NavigationMode.Contracts,"fresh ordinary contracts mode required");
            var button=Named<Button>(shell,"NewObjectButton");
            bool Idle()=>!F<bool>(shell,"_objectCreateBusy")&&F<object?>(shell,"_objectCreatePending") is null;
            var candidate=new ObjectProperties("QA object "+Guid.NewGuid().ToString("N"),"QA customer","QA address","","QA note",before.Tag);
            void Modal(bool submit)
            {
                CostTabToolbarChecks.OpenModal<ObjectDialog>(()=>Click(button),dialog=>{
                    Need(ReferenceEquals(dialog.Owner,shell)&&dialog.IsLoaded&&dialog.IsVisible,"unexpected create dialog");
                    var name=Named<TextBox>(dialog,"NameInput");var tag=Named<ComboBox>(dialog,"TagInput");
                    Need(name.Text==""&&tag.Items.OfType<ObjectTag>().Any(t=>t.Key==candidate.Form),"actual blank new object/tag list differs");
                    Console.WriteLine($"FINAL_QA_OBJECT_CREATE_MODAL submit={submit} actual_owner=true blank_name=true exact_tag=true");
                    if(!submit){name.Text=candidate.Name;Click(CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel));return;}
                    name.Text=candidate.Name;Named<TextBox>(dialog,"CustomerInput").Text=candidate.Customer;Named<TextBox>(dialog,"AddressInput").Text=candidate.Address;
                    Named<TextBox>(dialog,"NoteInput").Text=candidate.Note;tag.SelectedValue=candidate.Form;
                    Need(Named<TextBox>(dialog,"FolderInput").Text==""&&Equals(tag.SelectedValue,candidate.Form),"new object form failed/browse forbidden");
                    using(var mark=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){var bytes=Encoding.UTF8.GetBytes($"object={GeneratedId} epoch={Epoch:D}");mark.Write(bytes);mark.Flush(true);}
                    Click(Named<Button>(dialog,"SaveButton"));
                });
            }
            using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("FINAL_QA_OBJECT_CREATE timeout; never replay consumed fixture");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(105),Timeout.InfiniteTimeSpan);
            Modal(false);Program.PumpUntil(()=>Idle()&&!Application.Current.Windows.OfType<ObjectDialog>().Any(w=>w.IsVisible),"actual Cancel command and clean quiescence");Preserve(before,Read(cs,nonce,before.Cursor),false,null);
            Console.WriteLine("FINAL_QA_OBJECT_CREATE_CANCEL actual_button_command=true modal_closed=true journal=0");
            Need(!File.Exists(Marker),"cancel unexpectedly consumed write marker");
            Modal(true);Program.PumpUntil(()=>F<object?>(shell,"_objectCreatePending") is not null,"actual typed create pending capture");
            var pending=F<object>(shell,"_objectCreatePending");var command=P<CreateCommand>(pending,"Command");var intent=command.Intent;
            Need(command.FixtureNonce==nonce&&intent.ClientSessionId==F<Guid>(shell,"_objectCreateSession")&&intent.ProtocolEpoch==Epoch&&intent.Kind==CreateCommand.FixtureKind&&
                intent.Changes.Single().Target==new SqlWriteTarget(SqlWriteEntity.Object,1,"object_creation"),"wrong typed object create operation");
            Console.WriteLine($"FINAL_QA_OBJECT_CREATE_SUBMITTED operation={intent.OperationId:D}");
            Program.PumpUntil(()=>Idle()&&F<ObjectRow?>(shell,"_selectedObject") is {Id:GeneratedId},"confirmed generated selected card");
            var selected=F<ObjectRow>(shell,"_selectedObject");Need(selected.Name==candidate.Name&&selected.Customer==candidate.Customer&&selected.Address==candidate.Address&&!selected.Archived&&
                F<List<ObjectRow>>(shell,"_objects").Single(o=>o.Id==GeneratedId)==selected&&F<List<DocRow>>(shell,"_docs").All(d=>d.ObjectId!=GeneratedId),"actual card/list publication differs");
            var after=Read(cs,nonce,before.Cursor);Preserve(before,after,true,candidate);CheckReceipt(cs,nonce,intent);
            Need(!File.Exists(guard.ReportPath),"forbidden global meta.rev");shell.Close();Need(!shell.IsVisible,"clean actual shell close refused");
            Console.WriteLine("FINAL_QA_OBJECT_CREATE_RESULT cancel=true actual_toolbar_save=true generated_identity=true native_selected_card=true original_objects_contracts_agreements_tags_unchanged=true durable_receipts=1 journal=0->1 clean_close=true meta_rev=0 no_external_file_or_message=true no_invented_undo=true");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();if(File.Exists(Marker))Environment.Exit(1);return 1;}
        finally{if(shell is {IsVisible:true})RuntimeArchivedAttachmentMenuChecks.CloseShell(shell);app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}