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
using Command=GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;
using NativeProof=GmcSmeta.App.Checks.RuntimeKpApplicationActualChecks;

namespace GmcSmeta.App.Checks;

// Exact KP number/date P or linked name/note Q, each a separate pristine database.
// Reuse the full native graph/card/receipt comparator, with membership unchanged.
internal static class RuntimeHeaderNumberDateActualChecks
{
    private const string Root=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812u-header-number-date-qa",Database="GmcSmetaPilot_TxMeasure_20261228HeaderNumberDateP",Server="WIN-03810OJ4GLM",Deployment="297ffd6de3dc4795b2e7db0e75028e1b";
    private static readonly Guid DatabaseGuid=Guid.Parse("82a88a7c-7363-41bb-ac4f-4c9777cf0cb1"),Epoch=Guid.Parse("8337df90-f794-45ce-aa18-5a86598fb316");
    private const int Source=30072,Owner=1;
    private const string OldNumber="",OldDate="11.12.2026",NewNumber="QA-P1",NewDate="13.12.2026";
    private const string LinkedRoot=@"D:\GMC-S01-Dot-Cache-20261226\feature-2812v-linked-header-qa",LinkedDatabase="GmcSmetaPilot_TxMeasure_20261228LinkedHeaderQ",LinkedDeployment="70b56780ab8a45478ecd8e14ef24f249";
    private static readonly Guid LinkedGuid=Guid.Parse("e00dba7b-e899-4aac-95dd-d65495c85598"),LinkedEpoch=Guid.Parse("5511600b-bd5d-48ff-84d7-d98a5030ad78");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("HEADER_NUMBER_DATE_ACTUAL: "+why);}
    private static object? F(object? target,string key)=>target?.GetType().GetField(key,Members)?.GetValue(target)??target?.GetType().GetProperty(key,Members)?.GetValue(target);
    private static T Named<T>(FrameworkElement root,string name) where T:class=>root.FindName(name) as T??throw new InvalidOperationException("Missing actual control "+name);
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    private static void Click(Button b){Need(b.IsEnabled&&b.IsVisible,"actual button inaccessible "+b.Name);((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();}

    internal static int Run(string manifestPath,bool linked=false)
    {
        var root=linked?LinkedRoot:Root;var database=linked?LinkedDatabase:Database;var deployment=linked?LinkedDeployment:Deployment;
        var guid=linked?LinkedGuid:DatabaseGuid;var epoch=linked?LinkedEpoch:Epoch;var document=linked?30074:Source;var objectId=linked?20020:Owner;
        var legal=linked?12L:1L;long? agreement=linked?legal:null,company=linked?1L:null;
        var markerPath=Path.Combine(root,linked?"linked-header-attempt.json":"header-number-date-attempt.json");
        var kind=linked?"main":"kp";var positions=linked?6:47;var members=linked?2:1;
        const string newName="QA-Q1",newNote="QA-Q1 note";
        Application? app=null;MainWindow? main=null;var oldProfile=EstimateUiSettings.CheckProfileDirectory;string phase="preflight";
        using var watchdog=new System.Threading.Timer(_=>{Console.Error.WriteLine("HEADER_NUMBER_DATE_ACTUAL timeout phase="+phase+"; never replay consumed fixture");Console.Error.Flush();Environment.Exit(1);},null,TimeSpan.FromSeconds(140),Timeout.InfiniteTimeSpan);
        try
        {
            Need(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")=="1"&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&Environment.MachineName==Server&&
                Path.GetFullPath(manifestPath)==Path.Combine(root,"approved-target.json")&&!File.Exists(markerPath),"exact pristine isolated header fixture required");
            string Text(System.Text.Json.JsonElement x,string name)=>x.GetProperty(name).GetString()??"";
            using var manifest=System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath));var targetInfo=manifest.RootElement;
            Need(Text(targetInfo,"Server")==Server&&Text(targetInfo,"Database")==database&&Guid.Parse(Text(targetInfo,"DatabaseGuid"))==guid&&Text(targetInfo,"EvidenceDirectory")==root,"wrong exact header manifest");
            using var install=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"installation-status.json")));var status=install.RootElement;
            Need(Text(status,"Status")=="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED"&&Text(status,"Server")==Server&&Text(status,"Database")==database&&Guid.Parse(Text(status,"DatabaseGuid"))==guid&&
                Text(status,"Deployment")==deployment&&Guid.Parse(Text(status,"Epoch"))==epoch&&status.GetProperty("ContractVersion").GetInt32()==1&&status.GetProperty("OriginalValuesVerifiedBeforeCommit").GetBoolean(),"wrong exact header runtime install");
            var cs=Text(targetInfo,"ConnectionString");var target=new SqlRuntimeInstallTarget(cs,Server,database,guid);
            using(var check=new SqlConnection(target.ConnectionString)){check.Open();target.RequireIdentity(check);}
            using var lease=Await(SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(cs,deployment,epoch,CancellationToken.None));var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var source=lease.Documents.Single(d=>d.Id==document);
            Need(nonce==deployment&&lease.Cursor.ProtocolEpoch==epoch&&!lease.Cursor.IsPartial&&source is {Locked:false,IsStage:false,StageRest:false,IsKpArchived:false,BaseContractId:null}&&
                source.Kind==kind&&source.CompanyId==company&&source.LegalIdentity?.AgreementId==agreement&&source.Positions==positions&&source.ObjectId==objectId&&
                !lease.Documents.Any(d=>d.StageOf==document||d.BaseContractId==document),"exact header source differs");
            Need(linked?source is {LegalIdentity.ActiveCard:true}&&source.Number.Length==4&&source.Date=="26.11.2026"&&source.Name.Length==4&&
                    lease.Documents.Where(d=>d.LegalIdentity?.AgreementId==legal).Select(d=>d.Id).Order().SequenceEqual([30074,30075]):
                source.Number==OldNumber&&source.Date==OldDate,"exact original header or legal membership differs");
            NativeProof.Native Read(SqlWriteFeedCursor floor)=>NativeProof.Read(cs,nonce,floor,document,legal,includeLegalGraph:linked);
            var before=Read(lease.Cursor);
            Need(before.Journal==0&&before.Audit==27657&&before.Members==members,"wrong pristine baseline");
            var basis=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>{
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:before.Cursor);
                Need(checkpoint.Cursor.IsCompletedContinuationOf(before.Cursor)&&checkpoint.EnabledKinds.Contains(Command.FixtureKind),"header kind unavailable");
                return Command.ReadInSnapshot(conn,tx,document,objectId,epoch,ct,includeCompanies:true,includeNumberAdmission:true,expectedAgreementId:agreement);
            },CancellationToken.None));
            Need(linked? !basis.NumberEligible&&basis.Card is {RowVersion.Length:16} card&&card.Id==legal&&basis.Identity.Number==source.Number&&
                basis.Identity.Date==source.Date&&basis.Identity.CompanyId==company&&basis.Row.Name==source.Name&&basis.Row.Note=="":
                basis.NumberEligible&&basis.Card is null&&basis.Identity.Number==OldNumber&&basis.Identity.Date==OldDate&&basis.Identity.CompanyId is null,"native header owner proof unavailable");
            string oldName=basis.Row.Display.Name,oldNote=basis.Row.Display.Note,oldNumber=basis.Identity.Number,oldDate=basis.Identity.Date;
            Console.WriteLine(linked?"LINKED_HEADER_BASELINE source=30074 owner=20020 legal=12 peer=30075 exact_card=true journal=0":"HEADER_NUMBER_DATE_BASELINE source=30072 owner=1 exact_number_admission=true journal=0");
            var profile=Path.Combine(root,"profile-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=true,ShowInTaskbar=false,Width=1250,Height=850};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",new WpfSettingsStore(Path.Combine(profile,"settings.json")));main.InitializeWorkspaceNavigation();main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);Program.PumpUntil(()=>init.IsCompleted,"exact header workspace");Need(init.GetAwaiter().GetResult(),"workspace failed");
            main.RetentionOpen(document);var host=Named<ContentControl>(main,"PageHost");
            Program.PumpUntil(()=>host.Content is EstimateView p&&p.IsLoaded&&p.CanTransferDocument&&F(p,"_materialsPrewarmScheduled") is false&&F(p,"_estimate") is EstimateDocument d&&d.ContractId==document,"actual header source");
            var page=(EstimateView)host.Content;var owner=(Guid)F(page,"_scopedSession")!;Need(owner!=Guid.Empty,"actual own session absent");
            var edit=Named<Button>(page,"EditTitleButton");var undo=Named<Button>(page,"UndoButton");var redo=Named<Button>(page,"RedoButton");
            bool Failed()=>F(page,"_serverConflict") is true||F(page,"_saveError") is not null||F(page,"_scopedUnresolved") is not null||page.HasCellRecovery;
            bool Ready()=>ReferenceEquals(host.Content,page)&&page.CanTransferDocument&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&F(page,"_scopedContractHeaderOpening") is false&&!Failed()&&
                F(page,"_estimate") is EstimateDocument d&&d.ContractId==document&&F(page,"_scopedSession") is Guid session&&session==owner;
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undoStack=true)=>
                ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)F(page,undoStack?"_scopedUndo":"_scopedRedo")!).ToArray();
            void Wait(string what,Func<bool> until){Program.PumpUntil(()=>Failed()||until(),what);Need(!Failed()&&until(),what+" failed");}
            void Frame(bool forward)
            {
                var number=linked?oldNumber:forward?NewNumber:OldNumber;var date=linked?oldDate:forward?NewDate:OldDate;
                var name=linked&&forward?newName:oldName;
                Need(Ready()&&F(page,"_doc") is DocRow m&&m.Id==document&&m.ObjectId==objectId&&m.Kind==kind&&m.CompanyId==company&&m.LegalIdentity?.AgreementId==agreement&&m.Number==number&&m.Date==date&&m.Name==name&&
                    F(page,"_estimate") is EstimateDocument d&&d.Title.Contains(date,StringComparison.Ordinal)&&(number.Length==0||d.Title.Contains(number,StringComparison.Ordinal))&&
                    (!linked||d.Title.Contains(name,StringComparison.Ordinal))&&Named<TextBlock>(page,"TitleText").Text==EstimateVisualPolicy.HeaderText(d.Title,d.AnnexDisplayTitle,d.ObjectName,d.KindTitle,d.Company).Title,"published header does not match exact native owner");
            }
            void Modal(bool submit)
            {
                Wait("actual header ready",Ready);Frame(false);
                CostTabToolbarChecks.OpenModal<ContractDialog>(()=>Click(edit),dialog=>{
                    Need(ReferenceEquals(dialog.Owner,main)&&dialog.NumberBox.IsReadOnly==linked&&dialog.DateBox.IsReadOnly==linked&&!dialog.KindCombo.IsEnabled&&
                        dialog.NumberBox.Text==oldNumber&&dialog.DateBox.Text==oldDate&&dialog.SelectedCompanyId==company&&
                        (!linked||!dialog.CompanyCombo.IsEnabled&&dialog.VatBox.IsReadOnly&&!dialog.NameBox.IsReadOnly&&!dialog.NoteBox.IsReadOnly&&
                            dialog.NameBox.Text==oldName&&dialog.NoteBox.Text==oldNote),"actual protected or ordinary header form differs");
                    if(linked){dialog.NameBox.Text=newName;dialog.NoteBox.Text=newNote;}
                    else{dialog.NumberBox.Text=NewNumber;dialog.DateBox.Text=NewDate;}
                    if(!submit){Click(CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel));return;}
                    using(var marker=new FileStream(markerPath,FileMode.CreateNew,FileAccess.Write,FileShare.None)){var bytes=System.Text.Encoding.UTF8.GetBytes($"source={document} session={owner:D} epoch={epoch:D}");marker.Write(bytes);marker.Flush(true);}
                    var save=dialog.OkButton;save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,save));
                    Need(dialog.Result is { } result&&result.Kind==kind&&result.CompanyId==company&&
                        (linked?result.Number==oldNumber&&result.Date==oldDate&&result.Name==newName&&result.Note==newNote:result.AgreementId is null&&result.Number==NewNumber&&result.Date==NewDate),"actual submitted form differs");
                });
            }
            phase="cancel";Modal(false);Wait("actual Cancel",Ready);
            NativeProof.Preserve(before,Read(before.Cursor),null,memberDelta:0,sourceId:document);
            Need(!File.Exists(markerPath)&&History().Length==0&&History(false).Length==0,"Cancel changed write history");
            Console.WriteLine("HEADER_NUMBER_DATE_CANCEL journal=0");
            var ids=new HashSet<Guid>();var current=before;
            SqlWriteIntent? previous=null;
            void Confirm(bool forward,long journal)
            {
                var history=History(forward);Need(history.Length==1&&History(!forward).Length==0,"wrong own history stack");
                var step=history[0];var intent=step.Command.Intent;
                Need(step.Command.Adapter is Command {IsKpPhaseChange:false}&&ids.Add(intent.OperationId)&&intent.ClientSessionId==owner&&intent.ProtocolEpoch==epoch&&intent.Kind==Command.FixtureKind&&
                    intent.Changes.Count==2&&intent.Changes.Select(x=>x.Target.Field).ToHashSet().SetEquals(linked?new[]{"name","note"}:new[]{"number","date"})&&
                    intent.Expectations.Any(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.Contract,document,"header_owner"))&&(!linked||intent.Expectations.Any(x=>x.Target==new SqlWriteTarget(SqlWriteEntity.Agreement,legal,"row_version")&&x.Expected.MatchesNative(basis.Card!.RowVersion))),"wrong exact header intent");
                if(previous is not null)Need(intent.Changes.All(c=>previous.Changes.Any(p=>p.Target==c.Target&&p.Expected.Equals(c.Desired)&&p.Desired.Equals(c.Expected))),"history not exact own inverse");
                else
                {
                    var input=new ContractProperties(Kind:kind,Name:linked?newName:oldName,Note:linked?newNote:oldNote,Number:linked?oldNumber:NewNumber,Date:linked?oldDate:NewDate,CompanyId:company,Form:basis.Row.Display.Form){AgreementId=agreement,AnnexNumber=linked?basis.Identity.AnnexNumber:null};
                    var expected=Command.Create(nonce,basis,input,intent.OperationId,owner)!;
                    Need(intent.RequestFingerprint==expected.Intent.RequestFingerprint,"forward request differs from native preimage");
                }
                _=SqlWriteReceipt.RequireConfirmed(owner,intent,step.Result);
                var after=Read(current.Cursor);NativeProof.Preserve(current,after,intent,memberDelta:0,sourceId:document);
                Need(after.Journal==journal,"wrong exact journal count");NativeProof.Receipt(cs,nonce,intent);
                Frame(forward);
                current=after;previous=intent;
                Console.WriteLine($"HEADER_NUMBER_DATE_RECEIPT journal={journal} forward={forward} exact_owner=true");
            }
            phase="save";Modal(true);Wait("actual Save settled",()=>Ready()&&History().Length==1);Confirm(true,1);
            phase="undo";Click(undo);Wait("actual own Undo settled",()=>Ready()&&History(false).Length==1);Confirm(false,2);
            phase="redo";Click(redo);Wait("actual own Redo settled",()=>Ready()&&History().Length==1);Confirm(true,3);
            phase="restore";Click(undo);Wait("actual own restoration settled",()=>Ready()&&History(false).Length==1);Confirm(false,4);
            Need(ids.Count==4&&!File.Exists(guard.ReportPath),"duplicate operation or forbidden meta.rev");
            main.Close();Need(!main.IsVisible,"clean shell close refused");main=null;
            Console.WriteLine(linked?"LINKED_HEADER_RESULT actual_cancel=true save_undo_redo_restore=true exact_name_note=true exact_card_version_receipts=true protected_requisites=true peer_and_all_legal_graph_preserved=true positions=6 journal=4 clean_close=true meta_rev=0":"HEADER_NUMBER_DATE_RESULT actual_cancel=true save_undo_redo_restore=true exact_two_fields=true exact_native_four_receipts=true legal_and_other_rows_preserved=true source_positions_preserved=47 journal=4 clean_close=true meta_rev=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine(ex);Console.Error.Flush();if(File.Exists(markerPath))Environment.Exit(1);return 1;}
        finally{main?.Close();app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;}
    }
}
