using System.Data;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Command = GmcSmeta.Core.Db.SqlServerWorkspace.SqlContractHeaderCommand;

namespace GmcSmeta.App.Checks;

// CTX-023: actual Actions -> Properties. Doc24 has a native incoming base
// edge and must remain read-only for number; independent doc39 permits it.
internal static class RuntimeKpNumberMenuChecks
{
    internal const string Flag="GMC_INPUT_KP_NUMBER_MENU_ONLY";
    internal static bool RunRequested=>Environment.GetEnvironmentVariable(Flag)=="1";
    private const string Database="GmcSmetaPilot_Test_Dot_KpNumberMenu_20261227A",
        Deployment="1c5f19b9c85a4ae98aaa8aa293ae7d46",NewNumber="QA-NUM-24-A";
    private static readonly Guid DatabaseGuid=Guid.Parse("05913cb5-8007-46e3-baa9-e35cc8060e16"),
        Epoch=Guid.Parse("369c28fe-d75e-4ee8-9c5e-10445f50b329");
    private const int Negative=24,Positive=39;
    private static readonly (int Id,int ObjectId,int Positions,bool Eligible,long Incoming,string Phase)[] Documents=
        [(Negative,1,47,false,1,""),(Positive,13,16,true,0,"prices")];
    private static string AttemptPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "GMC_S01_Dot_20261225","kpNumberMenuA-attempt.json");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    private static void Need(bool condition,string why){if(!condition)throw new InvalidOperationException("KP_NUMBER_MENU: "+why);}
    internal static void RequireTarget(string catalog,Guid guid,string deployment,Guid epoch,int document)
    {
        Need(RunRequested&&Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")=="YES"&&
            catalog==Database&&guid==DatabaseGuid&&deployment==Deployment&&epoch==Epoch&&document==Negative&&!File.Exists(AttemptPath),
            "exact fresh reviewed two-document number fixture required; never replay");
    }
    private static void Click(Button button)
    {
        Need(button.IsVisible&&button.IsEnabled,"actual button inaccessible "+button.Name);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
    }
    private static object? F(object o,string name)=>o.GetType().GetField(name,Members)?.GetValue(o)??o.GetType().GetProperty(name,Members)?.GetValue(o);

    internal static int Run(MainWindow main,string cs,string nonce,int document)
    {
        RequireTarget(new SqlConnectionStringBuilder(cs).InitialCatalog,Guid.Parse(Environment.GetEnvironmentVariable("GMC_INPUT_DATABASE_GUID")!),
            Environment.GetEnvironmentVariable("GMC_COST_DEPLOYMENT")!,Guid.Parse(Environment.GetEnvironmentVariable("GMC_COST_EPOCH")!),document);
        RuntimeKpPhaseMenuChecks.Native Read(int i)=>
            RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,includeNumberAdmission:true,
                document:Documents[i].Id,objectId:Documents[i].ObjectId,positions:Documents[i].Positions);
        var baselines=new[]{Read(0),Read(1)};
        using(var marker=new FileStream(AttemptPath,FileMode.CreateNew,FileAccess.Write))
            JsonSerializer.Serialize(marker,new{Database,DatabaseGuid,Deployment,Epoch,Negative,Positive,StartedUtc=DateTime.UtcNow});
        for(int i=0;i<Documents.Length;i++)
        {
            var n=baselines[i];var target=Documents[i];
            Need(n.Journal==0&&n.Basis.NumberEligible==target.Eligible&&n.IncomingBase==target.Incoming&&
                n.Basis.Controls!.StageNo.Value is null&&n.Basis.Controls.KpPhase==target.Phase&&
                n.Basis.Identity.Number==""&&n.Basis.Identity.NativeNumber==""&&n.Metadata.Number==""&&
                n.Cursor.IsSameCompletedCheckpoint(baselines[0].Cursor),
                "exact reviewed number admission, incoming edge or NONNULL empty original differs for "+target.Id);
            Console.WriteLine($"KP_NUMBER_BASIS doc={target.Id} eligible={n.Basis.NumberEligible} incoming_base={n.IncomingBase} "+
                "native_null=false native_length=0 stage_no_null=true journal0");
        }
        var host=(ContentControl)main.FindName("PageHost");
        EstimateView Open(int i)
        {
            var expected=baselines[i].Metadata;
            main.RetentionOpen(expected.Id);
            Program.PumpUntil(()=>host.Content is EstimateView view&&view.IsLoaded&&view.MatchesDocumentIdentity(expected)&&
                !view.CacheReadOrWriteInProgress&&!view.HasUnsettledCacheWrites&&view.CacheRowWeight>0,"exact user document "+expected.Id);
            var view=(EstimateView)host.Content;
            Need(main.IsCurrentEstimatePage(expected.Id,expected.ObjectId,view)&&view.ScopedNonce==nonce,"wrong mounted owner");
            return view;
        }
        void CheckDocument(int i,EstimateView page)
        {
            var target=Documents[i];var baseline=baselines[i];var eligible=target.Eligible;
            object? M(string name)=>F(page,name);
            var session=(Guid)M("_scopedSession")!;
            var button=(Button)page.FindName("MoreActionsButton");
            var title=(TextBlock)page.FindName("TitleText");
            bool Current()=>main.IsCurrentEstimatePage(target.Id,target.ObjectId,page)&&Equals(M("_scopedReadNonce"),nonce)&&
                Equals(M("_scopedSession"),session)&&Equals(M("_visibleEstimateMode"),"estimate");
            bool Failed()=>M("_serverConflict") is true||M("_saveError") is not null||M("_scopedUnresolved") is not null||page.HasCellRecovery;
            bool Guard()=>M("_estimate") is EstimateDocument snapshot&&
                typeof(EstimateView).GetMethod("CanStartScopedContractHeader",Members)!.Invoke(page,[snapshot]) is true;
            bool Ready()=>Current()&&!page.CacheReadOrWriteInProgress&&!page.HasUnsettledCacheWrites&&
                M("_scopedContractHeaderOpening") is false&&!Failed()&&Guard();
            (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History(bool undo=true)=>
                ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)M(undo?"_scopedUndo":"_scopedRedo")!).ToArray();
            void Wait(string phase,Func<bool> until)
            {
                try { Program.PumpUntil(()=>Failed()||until(),phase); }
                finally
                {
                    if(Failed()||!until())Console.WriteLine($"KP_NUMBER_WAIT doc={target.Id} phase={phase} current={Current()} guard={Guard()} "+
                        $"transfer={page.CanTransferDocument} opening={M("_scopedContractHeaderOpening")} busy={page.CacheReadOrWriteInProgress} "+
                        $"unsettled={page.HasUnsettledCacheWrites} recovery={page.HasCellRecovery} status=<{((TextBlock)main.FindName("StatusText")).Text}>");
                }
                Need(!Failed()&&until(),phase+" failed; no replay");
            }
            void Frame(string? raw,long journal)
            {
                var a=Read(i);
                string display=raw??"";
                var expectedIdentity=baseline.Basis.Identity with {Number=display,NativeNumber=raw};
                var expectedRow=baseline.Basis.Row with {Display=baseline.Basis.Row.Display with {Number=display}};
                var expectedMetadata=baseline.Metadata with {Number=display,Title=AgreementPresentation.FormatDocumentTitle(
                    baseline.Metadata.KindTitle,display,baseline.Metadata.Date,baseline.Metadata.Name)};
                Need(a.Journal==journal&&a.Basis.NumberEligible==eligible&&a.IncomingBase==target.Incoming&&
                    a.Basis.Identity.SameNative(expectedIdentity)&&a.Basis.Controls==baseline.Basis.Controls&&a.Basis.Row==expectedRow&&
                    a.Metadata==expectedMetadata&&SqlLinkedFinancialGraph.Same(baseline.Graph,a.Graph),
                    "native number, collateral, relation or financial graph differs");
                Need(Current()&&M("_estimate") is EstimateDocument d&&d.ContractId==target.Id&&d.Title==a.Basis.Row.Display.Title&&
                    title.Text==EstimateVisualPolicy.HeaderText(d.Title,d.AnnexDisplayTitle,d.ObjectName,d.KindTitle,d.Company).Title&&
                    M("_doc") is DocRow m&&m.Id==target.Id&&m.Number==display&&
                    M("_scopedCursor") is SqlWriteFeedCursor floor&&floor.IsSameCompletedCheckpoint(a.Cursor),
                    "visible number/title/owner/checkpoint differs");
                Console.WriteLine($"KP_NUMBER_FRAME doc={target.Id} journal={journal} native_null={raw is null} native_length={raw?.Length} "+
                    $"graph_cells={a.Graph.Cells.Count} title_exact=true eligible={eligible}");
            }
            void Modal(string displayed,string? next,bool cancel)
            {
                Need(Ready()&&button.IsVisible&&button.IsEnabled,"actual Actions menu guard not ready");
                var snapshot=M("_estimate");var doc=M("_doc");var floor=M("_scopedCursor");var visit=M("_scopedEstimateVisit");
                var menu=CostTabToolbarChecks.OpenMenu(button,()=>Click(button));
                var item=menu.Items.OfType<MenuItem>().Single(x=>x.Header is string caption&&
                    caption.StartsWith("Свойства:",StringComparison.Ordinal));
                Need(menu.IsOpen&&item.IsEnabled&&ReferenceEquals(menu.PlacementTarget,button)&&Current(),"actual Properties item disabled or owner differs");
                bool opened=false;Exception? error=null;
                CostTabToolbarChecks.OpenModal<ContractDialog>(()=>
                {
                    ((IInvokeProvider)new MenuItemAutomationPeer(item).GetPattern(PatternInterface.Invoke)!).Invoke();
                },dialog=>
                {
                    try
                    {
                        Need(dialog.Owner==main&&Current()&&ReferenceEquals(snapshot,M("_estimate"))&&ReferenceEquals(doc,M("_doc"))&&
                            ReferenceEquals(floor,M("_scopedCursor"))&&Equals(visit,M("_scopedEstimateVisit"))&&
                            M("_scopedContractHeaderOpening") is true&&dialog.NumberBox.Text==displayed&&
                            dialog.NumberBox.IsReadOnly==!eligible&&dialog.NumberBox.IsEnabled&&
                            dialog.NameBox.Text==baseline.Basis.Row.Display.Name&&dialog.NoteBox.Text==baseline.Basis.Row.Display.Note&&
                            dialog.SelectedCompanyId==baseline.Basis.Identity.CompanyId,
                            "actual number field admission or modal owner/native contents differs");
                        if(next is not null)
                        {
                            Need(eligible,"never modify read-only number field");
                            dialog.NumberBox.Text=next;
                        }
                        opened=true;
                        Click(cancel?CostTabToolbarChecks.Walk<Button>(dialog).Single(b=>b.IsCancel):dialog.OkButton);
                    }
                    catch(Exception ex){error=ex;dialog.DialogResult=false;}
                });
                Need(opened&&error is null,"actual number Properties dialog failed: "+error?.Message);
            }
            Wait("current ordinary KP header",Ready);Frame("",0);
            Need(History().Length==0&&History(false).Length==0,"history not fresh");
            Modal("",eligible?NewNumber:null,cancel:true);
            Wait("number draft cancelled",Ready);Frame("",0);
            Modal("",null,cancel:false);
            Wait("unchanged number Save",Ready);Frame("",0);
            Need(History().Length==0&&History(false).Length==0,"no-op created own history");
            Console.WriteLine($"KP_NUMBER_MENU doc={target.Id} actual_actions_properties=true readonly={!eligible} cancel_no_write=true same_no_write=true");
            if(!eligible)
            {
                Wait("native negative document can be left",()=>Ready()&&page.CanTransferDocument);
                return;
            }
            var operations=new HashSet<Guid>();
            void Verify((SqlWritePreparedCommand Command,SqlWriteExecutionResult Result) step,string before,string after)
            {
                var cmd=step.Command;
                Need(cmd.Adapter is Command {IsKpPhaseChange:false}&&operations.Add(cmd.Intent.OperationId)&&
                    cmd.Intent.Changes is [var change]&&change.Target==new SqlWriteTarget(SqlWriteEntity.Contract,target.Id,"number")&&
                    change.Expected.MatchesNative(before)&&change.Desired.MatchesNative(after),"wrong number intent/owner");
                var receipt=SqlWriteReceipt.RequireConfirmed(session,cmd.Intent,step.Result);
                using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
                using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
                SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
                RuntimeInlineGroupedStageChecks.VerifyJournal(conn,tx,session,cmd.Intent,step.Result);
                var basis=Command.ReadInSnapshot(conn,tx,target.Id,target.ObjectId,Epoch,default,includeNumberAdmission:true);
                Need(((Command)cmd.Adapter).MatchesReadback(basis,receipt)&&basis.Identity.NativeNumber==after&&basis.NumberEligible,
                    "native number receipt/readback mismatch");
                tx.Commit();
                Console.WriteLine($"KP_NUMBER_RECEIPT doc={target.Id} operation={cmd.Intent.OperationId:D} native_before_length={before.Length} "+
                    $"native_after_length={after.Length} native=true");
            }
            Modal("",NewNumber,cancel:false);
            Wait("number Save authoritative",()=>Ready()&&History().Length==1&&M("_doc") is DocRow m&&m.Number==NewNumber);
            Frame(NewNumber,1);Verify(History()[^1],"",NewNumber);
            var undo=(Button)page.FindName("UndoButton");
            Wait("own number Undo naturally available",()=>Ready()&&page.CanTransferDocument&&undo.IsVisible&&undo.IsEnabled);
            Click(undo);
            Wait("number own Undo authoritative",()=>Ready()&&History().Length==0&&History(false).Length==1&&
                M("_doc") is DocRow m&&m.Number=="");
            Frame("",2);Verify(History(false)[^1],NewNumber,"");
            Need(operations.Count==2,"wrong history receipt count");
        }
        CheckDocument(0,Open(0)); // actual negative NumberBox remains read-only
        CheckDocument(1,Open(1)); // independent positive exact native receipts
        var negative=Read(0);var before=baselines[0];
        Need(negative.Journal==2&&!negative.Basis.NumberEligible&&negative.IncomingBase==1&&
            negative.Basis.Identity.SameNative(before.Basis.Identity)&&negative.Basis.Row==before.Basis.Row&&
            negative.Basis.Controls==before.Basis.Controls&&negative.Metadata==before.Metadata&&
            SqlLinkedFinancialGraph.Same(negative.Graph,before.Graph),"positive edit altered protected negative document");
        Console.WriteLine("KP_NUMBER_MENU PASS: actual doc24 Actions/Properties number read-only (incoming base), Cancel + same Save journal0; doc39 number writable, Cancel + same Save journal0, native number Save/own Undo two receipts and exact NONNULL empty restored; protected negative native graph unchanged.");
        return 0;
    }
}
