using System.Collections;
using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Command=GmcSmeta.Core.Db.SqlServerWorkspace.SqlKpApplicationCommand;

namespace GmcSmeta.App.Checks;

// One reviewed unnumbered existing legal card. No first-card creation,
// no protected/grouped legal6 changes, no retry after the actual Save marker.
internal static class RuntimeKpApplicationActualChecks
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812t-kp-application-qa",Database="GmcSmetaPilot_TxMeasure_20261228KpApplicationO",Server="WIN-03810OJ4GLM",Deployment="ed633f028c0c49309a0cae7bc0fa6fb7";
    private static readonly Guid DatabaseGuid=Guid.Parse("541d7bee-5168-4d32-9af0-82cb6d10e6cc"),Epoch=Guid.Parse("3b9ad6b5-49bb-404d-af58-49770fcfab89");
    private const int Source=30072,Owner=1;private const long Legal=1,Company=2;
    private static string Marker=>Path.Combine(Root,"kp-application-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("FINAL_QA_KP_APPLICATION: "+why);}
    private static object? F(object? target,string key)=>target?.GetType().GetField(key,Members)?.GetValue(target)??target?.GetType().GetProperty(key,Members)?.GetValue(target);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"actual button unavailable "+b.Name);((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}
    private static void Click(MenuItem i){Need(i.IsEnabled&&i.IsVisible,"actual menu item unavailable");((IInvokeProvider)new MenuItemAutomationPeer(i).GetPattern(PatternInterface.Invoke)!).Invoke();}
    internal sealed record Native(SqlWriteFeedCursor Cursor,Dictionary<string,object?> SourceRow,object[][] OtherRows,long Audit,long Journal,long Members);
    internal static Native Read(string cs,string nonce,SqlWriteFeedCursor floor,int sourceId=Source,long legalId=Legal,bool includeLegalGraph=false)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
    {
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,floor);
        using var cmd=new SqlCommand("""
            SELECT * FROM dbo.contracts WHERE id=@id;
            SELECT * FROM dbo.contracts WHERE id<>@id ORDER BY id;
            SELECT * FROM dbo.objects ORDER BY id;
            SELECT * FROM dbo.agreements ORDER BY id;
            SELECT * FROM dbo.companies ORDER BY id;
            SELECT * FROM dbo.tags ORDER BY id;
            SELECT * FROM dbo.systems WHERE contract_id=@id OR (@includeLegalGraph=1 AND contract_id IN (SELECT id FROM dbo.contracts WHERE agreement_id=@legal)) ORDER BY id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems s ON p.system_id=s.id WHERE s.contract_id=@id OR (@includeLegalGraph=1 AND s.contract_id IN (SELECT id FROM dbo.contracts WHERE agreement_id=@legal)) ORDER BY p.id;
            SELECT p.* FROM dbo.procurement p JOIN dbo.positions x ON p.position_id=x.id JOIN dbo.systems s ON x.system_id=s.id WHERE s.contract_id=@id OR (@includeLegalGraph=1 AND s.contract_id IN (SELECT id FROM dbo.contracts WHERE agreement_id=@legal)) ORDER BY p.id;
            SELECT * FROM dbo.acts ORDER BY id;
            SELECT [key],[value] FROM dbo.meta WHERE [key]=@ledger;
            SELECT (SELECT COUNT_BIG(*) FROM dbo.change_log),(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations),
              (SELECT COUNT_BIG(*) FROM dbo.contracts WHERE agreement_id=@legal);
            """,conn,tx);
        cmd.Parameters.AddWithValue("@id",(long)sourceId);cmd.Parameters.AddWithValue("@legal",legalId);cmd.Parameters.AddWithValue("@ledger",SqlServerKsExplicitGroups.Key(legalId));cmd.Parameters.AddWithValue("@includeLegalGraph",includeLegalGraph);
        using var cancel=SqlReadCancellation.Register(cmd,ct);using var rd=SqlReadCancellation.ExecuteReader(cmd,ct);
        Need(rd.Read(),"source row absent");var native=new Dictionary<string,object?>(StringComparer.Ordinal);
        for(int i=0;i<rd.FieldCount;i++)native.Add(rd.GetName(i),rd.IsDBNull(i)?null:rd.GetValue(i));
        Need(!rd.Read()&&rd.NextResult(),"ambiguous source/native result");var other=new List<object[]>();
        for(int table=0;table<9;table++)
        {
            while(rd.Read())
            {
                ct.ThrowIfCancellationRequested();var row=new object[rd.FieldCount];Need(rd.GetValues(row)==row.Length,"short preserved native row");other.Add(row);
            }
            Need(rd.NextResult(),"incomplete old native result sets");
        }
        Need(!rd.Read()&&rd.NextResult()&&rd.Read(),"unexpected existing legal group ledger or absent counters");
        var audit=rd.GetInt64(0);var journal=rd.GetInt64(1);var members=rd.GetInt64(2);Need(!rd.Read()&&!rd.NextResult(),"ambiguous native counters");
        return new Native(cursor,native,other.ToArray(),audit,journal,members);
    },CancellationToken.None));
    internal static bool SameValue(object? a,object? b)=>(a,b) switch
    {
        (double x,double y)=>BitConverter.DoubleToInt64Bits(x)==BitConverter.DoubleToInt64Bits(y),
        (float x,float y)=>BitConverter.SingleToInt32Bits(x)==BitConverter.SingleToInt32Bits(y),
        (Array x,Array y)=>StructuralComparisons.StructuralEqualityComparer.Equals(x,y),_=>Equals(a,b)
    };
    internal static bool SameRows(object[][] a,object[][] b)=>a.Length==b.Length&&a.Zip(b).All(pair=>pair.First.Length==pair.Second.Length&&pair.First.Zip(pair.Second).All(fields=>SameValue(fields.First,fields.Second)));
    internal static void Preserve(Native before,Native after,SqlWriteIntent? intent,long memberDelta=1,int sourceId=Source)
    {
        Need(after.Cursor.IsCompletedContinuationOf(before.Cursor)&&after.SourceRow.Count==before.SourceRow.Count&&SameRows(before.OtherRows,after.OtherRows)&&
            after.Journal==before.Journal+(intent is null?0:1)&&after.Audit==before.Audit+(intent is null?0:1)&&after.Members==before.Members+(intent is null?0:memberDelta),"collateral or native counts changed");
        foreach(var field in before.SourceRow)
        {
            Need(after.SourceRow.TryGetValue(field.Key,out var value),"native source field missing");
            var change=intent?.Changes.SingleOrDefault(x=>x.Target.Field==field.Key);
            if(change is null)Need(SameValue(field.Value,value),"unaddressed source field changed: "+field.Key);
            else Need(change.Target.Entity==SqlWriteEntity.Contract&&change.Target.Id==sourceId&&change.Expected.MatchesNative(field.Value)&&change.Desired.MatchesNative(value),"exact addressed native source field differs: "+field.Key);
        }
    }
    internal static void Receipt(string cs,string nonce,SqlWriteIntent intent)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
        using var cmd=new SqlCommand("SELECT operation_id,client_session_id,request_hash,receipt_version,outcome,receipt,generated_identity FROM dbo.gmc_write_operations WHERE operation_id=@op;",conn,tx);
        cmd.Parameters.AddWithValue("@op",intent.OperationId);using var rd=cmd.ExecuteReader();
        Need(rd.Read()&&rd.GetGuid(0)==intent.OperationId&&rd.GetGuid(1)==intent.ClientSessionId&&((byte[])rd.GetValue(2)).SequenceEqual(Convert.FromHexString(intent.RequestFingerprint))&&
            rd.GetInt32(3)==SqlWriteReceiptCodec.Version&&rd.GetByte(4)==1&&!rd.IsDBNull(5)&&rd.IsDBNull(6),"wrong durable in-place own receipt");
        var receipt=SqlWriteReceiptCodec.Decode((byte[])rd.GetValue(5),intent);
        Need(receipt.Changes.SequenceEqual(intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))&&!rd.Read()&&!rd.NextResult(),"durable addressed receipt differs");rd.Close();tx.Commit();
    }
    internal static int Run(string manifestPath)
    {
        Application? app=null;MainWindow? main=null;var oldProfile=EstimateUiSettings.CheckProfileDirectory;string phase="preflight";
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("FINAL_QA_KP_APPLICATION timeout phase="+phase+"; never replay consumed fixture");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(110),Timeout.InfiniteTimeSpan);
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==Server&&
                Path.GetFullPath(manifestPath)==Path.Combine(Root,"approved-target.json")&&!File.Exists(Marker),"exact pristine isolated O required");
            string Text(System.Text.Json.JsonElement x,string name)=>x.GetProperty(name).GetString()??"";
            using var manifest=System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));var targetInfo=manifest.RootElement;
            Need(Text(targetInfo,"Server")==Server&&Text(targetInfo,"Database")==Database&&Guid.Parse(Text(targetInfo,"DatabaseGuid"))==DatabaseGuid&&Text(targetInfo,"EvidenceDirectory")==Root,"wrong O manifest");
            using var install=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Root,"installation-status.json")));var status=install.RootElement;
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==Server&&Text(status,"Database")==Database&&Guid.Parse(Text(status,"DatabaseGuid"))==DatabaseGuid&&
                Text(status,"Deployment")==Deployment&&Guid.Parse(Text(status,"Epoch"))==Epoch&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong runtime install");
            var cs=Text(targetInfo,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,Server,Database,DatabaseGuid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,Deployment,Epoch,CancellationToken.None));var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var source=lease.Documents.Single(d=>d.Id==Source);var obj=lease.Objects.Single(o=>o.Id==Owner);
            Need(nonce==Deployment&&lease.Cursor.ProtocolEpoch==Epoch&&!lease.Cursor.IsPartial&&source is {Kind:"kp",CompanyId:null,Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null,Positions:47,LegalIdentity.AgreementId:null}&&source.ObjectId==Owner&&!obj.Archived&&
                !lease.Documents.Any(d=>d.StageOf==Source||d.BaseContractId==Source),"exact ordinary source owner differs");
            var before=Read(cs,nonce,lease.Cursor);Need(before.Journal==0&&before.Audit==27657&&before.Members==1,"wrong pristine O baseline");
            Command.Form Capture(SqlWriteFeedCursor floor)=>Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>{
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:floor);
                Need(checkpoint.Cursor.IsCompletedContinuationOf(floor)&&checkpoint.EnabledKinds.Contains(Command.FixtureKind),"actual conversion kind not enabled");
                return Command.CaptureFormInSnapshot(conn,tx,checkpoint.Cursor.ProtocolEpoch,source,ct);
            },CancellationToken.None));
            var offer=Capture(before.Cursor);Need(offer.Cards.Count==1&&offer.BasisByCard.Count==1&&offer.BasisByCard.TryGetValue(Legal,out var nativeBasis)&&
                nativeBasis.Selected is {Id:Legal,ObjectId:Owner,Company:Company,Number:"",Date:null}&&nativeBasis.Selected.CompanyVat.MatchesNative(22d),"wrong existing unnumbered legal card");
            Console.WriteLine("FINAL_QA_KP_APPLICATION_BASELINE source=30072 owner=1 existing_legal=1 company=2 positions=47 members=1 journal=0");
            var profile=Path.Combine(Root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));main.InitializeWorkspaceNavigation();main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"O workspace");Need(init.GetAwaiter().GetResult(),"workspace failed");
            main.RetentionOpen(Source);var host=Named<ContentControl>(main,"PageHost");
            bool SourceReady()=>host.Content is EstimateView page&&page.IsLoaded&&page.CanTransferDocument&&F(page,"_materialsPrewarmScheduled") is false&&F(page,"_estimate") is EstimateDocument d&&d.ContractId==Source&&F(main,"CurrentMode") is NavigationMode.Kp;
            Program.PumpUntil(SourceReady,"actual source estimate");var owner=(Guid)F(main,"_kpApplicationSession")!;Need(owner!=Guid.Empty,"actual own session absent");
            bool Idle()=>F(main,"_kpApplicationBusy") is false&&F(main,"_kpApplicationPending") is null;
            const string annex="QA-O1";
            ContractDialogResult? submitted=null;SqlConnection? heldConn=null;SqlTransaction? heldTx=null;
            void Modal(bool submit)
            {
                Program.PumpUntil(SourceReady,"current exact KP activity settled");var page=(EstimateView)host.Content;
                var more=Named<Button>(page,"MoreActionsButton");var menu=CostTabToolbarChecks.OpenMenu(more,()=>Click(more));
                var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"Оформить как приложение к существующему договору…"));
                Need(item.IsEnabled&&menu.IsOpen&&ReferenceEquals(menu.PlacementTarget,more),"actual existing-card conversion action unavailable");
                CostTabToolbarChecks.OpenModal<ContractDialog>(()=>Click(item),dialog=>{
                    Need(ReferenceEquals(dialog.Owner,main)&&Named<TextBlock>(dialog,"ObjectText").Text==obj.Name&&
                        !Named<ComboBox>(dialog,"KindCombo").IsEnabled&&Equals(F(Named<ComboBox>(dialog,"KindCombo").SelectedItem,"Key"),"main")&&
                        !Named<ComboBox>(dialog,"TagCombo").IsEnabled&&Named<FrameworkElement>(dialog,"LegalAgreementPanel").Visibility==Visibility.Visible,"wrong actual in-place application form");
                    var legal=Named<ComboBox>(dialog,"LegalAgreementCombo");Need(legal.SelectedIndex==-1&&legal.Items.Count==1,"existing card must be explicitly selected");
                    legal.SelectedValue=Legal;Need(Equals(legal.SelectedValue,Legal)&&Named<TextBox>(dialog,"NumberBox").IsReadOnly&&Named<TextBox>(dialog,"DateBox").IsReadOnly&&
                        Named<TextBox>(dialog,"NumberBox").Text==""&&Named<TextBox>(dialog,"DateBox").Text==""&&!Named<ComboBox>(dialog,"CompanyCombo").IsEnabled&&dialog.SelectedCompanyId==Company,"existing legal restrictions not applied");
                    Named<TextBox>(dialog,"LegalAnnexNumberBox").Text=annex;
                    Console.WriteLine($"FINAL_QA_KP_APPLICATION_MODAL submit={submit} exact_existing_card=true immutable_requisites=true");
                    if(!submit){Click(CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel));return;}
                    heldConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);heldTx=heldConn.BeginTransaction(IsolationLevel.Serializable);
                    using(var hold=new SqlCommand("SELECT id FROM dbo.contracts WITH(XLOCK,HOLDLOCK) WHERE id=@id AND object_id=@owner AND kind=N'kp' AND locked=0 AND agreement_id IS NULL;",heldConn,heldTx))
                    {hold.Parameters.AddWithValue("@id",(long)Source);hold.Parameters.AddWithValue("@owner",(long)Owner);hold.CommandTimeout=5;Need(SqlInteger.RequireInt64(hold.ExecuteScalar())==Source,"could not hold exact source");}
                    using(var marker=new FileStream(Marker,FileMode.CreateNew,FileAccess.Write,FileShare.None)){var bytes=System.Text.Encoding.UTF8.GetBytes($"source={Source} legal={Legal} session={owner:D} epoch={Epoch:D}");marker.Write(bytes);marker.Flush(true);}
                    // A real button command; inspect accepted actual values after it closes.
                    var save=Named<Button>(dialog,"OkButton");save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,save));submitted=dialog.Result;
                    Need(submitted is {Kind:"main",AgreementId:Legal,CompanyId:Company,BaseContractId:null,CopyFrom:null,Number:"",Date:"",AnnexNumber:annex}&&!dialog.ImportExcelRequested,"wrong actual accepted proposal");
                });
            }
            phase="cancel";Modal(false);Program.PumpUntil(()=>Idle()&&!Application.Current.Windows.OfType<ContractDialog>().Any(w=>w.IsVisible),"actual Cancel and unchanged source");
            Preserve(before,Read(cs,nonce,before.Cursor),null);Need(!File.Exists(Marker),"cancel unexpectedly consumed marker");Console.WriteLine("FINAL_QA_KP_APPLICATION_CANCEL journal=0");
            phase="actual_save";Command? command=null;
            try
            {
                Modal(true);Program.PumpUntil(()=>F(F(main,"_kpApplicationPending"),"Command") is Command,"actual conversion pending before ACK");
                command=(Command)F(F(main,"_kpApplicationPending"),"Command")!;var intent=command.Intent;var value=submitted!;
                var input=new ContractProperties(value.Kind,value.Number,value.Date,value.Name,value.CompanyId,value.BaseContractId,value.VatRate,value.Note,value.Form){AgreementId=value.AgreementId,AnnexNumber=value.AnnexNumber};
                var expected=new Command(nonce,offer.BasisByCard[Legal],input,intent.OperationId,owner).Intent;
                Need(heldTx is not null&&intent.ClientSessionId==owner&&intent.ProtocolEpoch==Epoch&&intent.Kind==Command.FixtureKind&&intent.RequestFingerprint==expected.RequestFingerprint&&
                    F(F(main,"_kpApplicationPending"),"Confirmed") is null&&RuntimeArchivedAttachmentMenuChecks.Journal(cs,nonce)==0,"actual conversion intent/owner differs or premature receipt");
                Console.WriteLine($"FINAL_QA_KP_APPLICATION_SUBMITTED operation={intent.OperationId:D} exact_intent=true");
            }
            finally{try{heldTx?.Rollback();}finally{heldTx?.Dispose();heldConn?.Dispose();}}
            phase="confirmed_reopen";Program.PumpUntil(()=>Idle()&&F(main,"CurrentMode") is NavigationMode.Contracts&&F(main,"_openDocumentId") is int opened&&opened==Source&&host.Content is EstimateView page&&page.CanTransferDocument&&F(page,"_estimate") is EstimateDocument d&&d.ContractId==Source,"actual same ID converted application open");
            Need(command is not null,"actual typed conversion missing");var doc=((IEnumerable<DocRow>)F(main,"_docs")!).Single(x=>x.Id==Source);
            Need(doc is {Kind:"main",CompanyId:Company,Locked:false,Positions:47,LegalIdentity.AgreementId:Legal}&&doc.ObjectId==Owner&&doc.BaseContractId is null&&doc.LegalIdentity?.AnnexNumber==annex&&
                doc.Number==""&&doc.Date==""&&host.Content is EstimateView converted&&!Named<Button>(converted,"UndoButton").IsEnabled&&!Named<Button>(converted,"RedoButton").IsEnabled,"actual converted document display/own history differs");
            var after=Read(cs,nonce,before.Cursor);Preserve(before,after,command!.Intent);Receipt(cs,nonce,command.Intent);
            Need(!File.Exists(guard.ReportPath),"forbidden global meta.rev");main.Close();Need(!main.IsVisible,"clean actual shell close refused");main=null;
            Console.WriteLine("FINAL_QA_KP_APPLICATION_RESULT actual_cancel=true existing_card_selected=true actual_save=true same_id=30072 legal=1 exact_native_receipt=true old_legal_and_other_rows_preserved=true source_positions_preserved=47 journal=1 clean_close=true meta_rev=0 no_invented_undo=true");return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();if(File.Exists(Marker)||main is not null&&(F(main,"_kpApplicationPending") is not null||F(main,"_kpApplicationBusy") is true))Environment.Exit(1);return 1;}
        finally{main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}