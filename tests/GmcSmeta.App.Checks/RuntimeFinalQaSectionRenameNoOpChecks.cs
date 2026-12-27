using System.Data;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

// Native read-only supplied A: the real ordinary physical section heading
// F2 (edited Cancel + unchanged Save) and the real context menu parity.
// No changed draft is ever accepted, no writer/Undo is directly invoked.
internal static class RuntimeFinalQaSectionRenameNoOpChecks
{
    private const int Document=39,Owner=13,SystemId=1642;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),
        Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const string Title="Переименовать раздел",Label="Наименование раздела",MenuCaption="Переименовать систему";
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_SECTION_RENAME_NOOP: "+why);
    }
    private static object? F(object target,string key)=>target.GetType().GetField(key,Members)?.GetValue(target)??
        target.GetType().GetProperty(key,Members)?.GetValue(target);
    private static T Named<T>(FrameworkElement root,string key) where T:class =>
        root.FindName(key) as T??throw new InvalidOperationException("Missing actual control "+key);
    private static void Click(Button b)
    {
        Need(b.IsEnabled&&b.IsVisible&&b.IsLoaded&&PresentationSource.FromVisual(b) is not null,
            "actual owned prompt button unavailable");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,b));
    }
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Doc,SqlSectionRenameOriginal Section,
        SqlWriteFeedCursor Cursor,string Raw);

    private static Native Read(string cs,string nonce)
    {
        var doc=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,
            includeNumberAdmission:true,document:Document,objectId:Owner,positions:16);
        Need(doc.Journal==0&&doc.IncomingBase==0&&!doc.Cursor.IsPartial,"native standalone J0 owner differs");
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);SqlRuntimeAdmission.RequireEpoch(Epoch);
        using(var verify=new SqlCommand("""
            SELECT CONVERT(bit,CASE WHEN DB_NAME()=@db AND @@SERVERNAME=@server AND
                EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
                AND NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations)
                AND (SELECT COUNT_BIG(*) FROM dbo.systems WHERE contract_id=@doc)=16
                AND EXISTS(SELECT 1 FROM dbo.systems s WHERE s.id=@sys AND s.contract_id=@doc
                    AND s.parent_id IS NULL AND s.stage_sys_src IS NULL)
                AND EXISTS(SELECT 1 FROM dbo.positions p WHERE p.id=16762 AND p.system_id=@sys)
                AND (SELECT COUNT_BIG(*) FROM dbo.positions WHERE system_id=@sys)=1
                THEN 1 ELSE 0 END);
            """,conn,tx))
        {
            verify.Parameters.AddWithValue("@db",Database);verify.Parameters.AddWithValue("@server",Environment.MachineName);
            verify.Parameters.AddWithValue("@guid",DatabaseGuid);verify.Parameters.AddWithValue("@doc",Document);
            verify.Parameters.AddWithValue("@sys",SystemId);
            Need(verify.ExecuteScalar() is true,"wrong native database/system root/position anchor");
        }
        var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,default,doc.Cursor);
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        Need(cursor.IsSameCompletedCheckpoint(doc.Cursor)&&kinds.Contains(SqlSectionRenameCommand.FixtureKind),
            "section rename native capability/cursor differs");
        // The authoritative read used by the typed section rename, including all
        // native collateral of this actual physical system. Never reconstruct
        // a system identity using display names or infer from position text.
        var section=SqlSectionRenameOriginal.Read(conn,tx,Document,SystemId,default,
            schema32Fixture:true,readCollateral:true);
        Need(section.ContractId==Document&&section.ProtocolEpoch==Epoch&&section.SystemId==SystemId&&
            section.ParentId is null&&section.Order==0&&section.StageSource is null&&section.Collateral is not null&&
            section.Name.Length<=255&&section.Identity is {ObjectId:Owner,CompanyId:2,Kind:"kp",Locked:false,
                StageOf:null,AgreementId:null,BaseContractId:null,Form:"",AnnexNumber:""},
            "native typed section owner/order/name/collateral unavailable");
        using var raw=new SqlCommand("""
            SELECT c.* FROM dbo.contracts c WHERE c.id=@doc ORDER BY c.id;
            SELECT o.* FROM dbo.objects o WHERE o.id=@owner ORDER BY o.id;
            SELECT sy.* FROM dbo.systems sy WHERE sy.contract_id=@doc ORDER BY sy.id;
            SELECT p.* FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY p.id;
            SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id
                JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@doc ORDER BY pr.id;
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations;
            """,conn,tx);
        raw.Parameters.AddWithValue("@doc",Document);raw.Parameters.AddWithValue("@owner",Owner);
        using var reader=raw.ExecuteReader();
        var counts=new List<int>();
        var evidence=SqlWriteFingerprint.ComputeEvidence(writer=>
        {
            for(int table=0;table<5;table++)
            {
                if(table>0)Need(reader.NextResult(),"native raw domain missing");
                writer.Write(reader.FieldCount);
                var count=0;long last=0;
                var idOrdinal=reader.GetOrdinal("id");
                while(reader.Read())
                {
                    long id=SqlInteger.ReadInt64(reader,idOrdinal);
                    Need(id>last,"native raw identities not ordered/unique");last=id;count++;
                    writer.Write(true);
                    for(int i=0;i<reader.FieldCount;i++)
                    {
                        writer.Write(reader.GetName(i));SqlNativeValueWitness.WriteEvidence(writer,reader,i);
                    }
                }
                writer.Write(false);counts.Add(count);
            }
        });
        Need(counts.SequenceEqual([1,1,16,16,16])&&reader.NextResult()&&reader.Read()&&reader.GetInt64(0)==0&&
            !reader.Read()&&!reader.NextResult(),"native raw domain counts/J0 differ");
        reader.Close();tx.Commit();
        return new(doc,section,cursor,evidence);
    }
    private static bool Same(Native before,Native after)=>
        after.Doc.Journal==0&&after.Doc.Metadata==before.Doc.Metadata&&
        before.Doc.Basis.Identity.SameNative(after.Doc.Basis.Identity)&&
        before.Doc.Basis.Controls==after.Doc.Basis.Controls&&before.Doc.Basis.Row==after.Doc.Basis.Row&&
        SqlLinkedFinancialGraph.Same(before.Doc.Graph,after.Doc.Graph)&&
        before.Section.SameScope(after.Section)&&before.Section.Name==after.Section.Name&&
        before.Section.Collateral==after.Section.Collateral&&before.Raw==after.Raw&&
        after.Cursor.IsSameCompletedCheckpoint(before.Cursor);

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? main=null;ContextMenu? opened=null;DataGrid? watch=null;int menuOpens=0;
        var phase="preflight";
        try
        {
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var cs=lease.ConnectionString;var nonce=lease.Nonce;
            using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var native=Read(cs,nonce);
            Need(native.Cursor.IsCompletedContinuationOf(lease.Cursor)&&
                lease.Documents.Single(d=>d.Id==Document) is {ObjectId:Owner,CompanyId:2,Positions:16,Locked:false},
                "exact supplied opening card differs");
            Console.WriteLine($"FINAL_QA_SECTION_RENAME_NATIVE doc={Document} system={SystemId} order={native.Section.Order} parent_null=true physical=16 raw_domains=5 journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-section-rename-noop-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
                new RoutedEventHandler((sender,_) =>
                {
                    if(watch is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watch))
                    {opened=menu;menuOpens++;}
                }),true);
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,WindowStartupLocation=WindowStartupLocation.Manual,Width=1500,Height=900};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native standard shell");
            Need(init.GetAwaiter().GetResult(),"native shell startup failed");
            main.Activate(); // isolated private desktop; not global input.
            var host=Named<ContentControl>(main,"PageHost");
            main.RetentionOpen(Document);
            Program.PumpUntil(()=>F(main,"_openDocumentId") is int id&&id==Document&&host.Content is EstimateView p&&
                p.IsLoaded&&p.IsVisible&&p.CanTransferDocument&&!p.HasCellRecovery&&!p.HasUnsettledCacheWrites&&
                F(p,"_materialsPrewarmScheduled") is false,"actual open settled doc39");
            var page=(EstimateView)host.Content;
            var grid=Named<DataGrid>(page,"EstimateGrid");
            var col=grid.Columns.Single(c=>c.SortMemberPath=="name"&&c.Visibility==Visibility.Visible);
            bool Current()=>main.IsCurrentEstimatePage(Document,Owner,page)&&ReferenceEquals(host.Content,page)&&
                page.IsLoaded&&page.IsVisible&&!page.HasCellRecovery&&F(page,"_visibleEstimateMode") is "estimate"&&
                (F(page,"_scopedReadNonce") as string)==nonce;
            EditableEstimateRow Header()=>grid.Items.OfType<EditableEstimateRow>().Single(r=>
                r.IsSystem&&!r.IsVirtual&&r.Source.SystemId==SystemId&&r.Source.ParentSystemId is null);
            bool Selected(EditableEstimateRow row)=>Current()&&grid.SelectedItems.Count==1&&
                ReferenceEquals(grid.SelectedItem,row)&&ReferenceEquals(grid.CurrentItem,row)&&
                ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,col);
            bool Ready(EditableEstimateRow row)
            {
                if(!Selected(row)||!page.CanTransferDocument||page.HasUnsettledCacheWrites||
                    F(page,"_estimate") is not EstimateDocument shown||F(page,"_scopedStructureIdentity") is not SqlSectionIdentity owner)return false;
                var context=typeof(EstimateView).GetMethod("CaptureScopedSectionContext",Members)!.Invoke(page,[shown,row]);
                if(context is null||typeof(EstimateView).GetMethod("ScopedSectionContextCurrent",Members)!.Invoke(page,[context,false]) is not true)return false;
                var displayed=SqlSectionRenameOriginal.FromDisplayed(owner,shown,SystemId);
                return native.Section.SameScope(displayed)&&displayed.Name==native.Section.Name&&row.Source.Name==native.Section.Name;
            }
            int History(string key)=>((System.Collections.IEnumerable)F(page,key)!).Cast<object>().Count();
            void Frame(string step)
            {
                var current=Read(cs,nonce);
                Need(Current()&&Same(native,current)&&F(page,"_scopedCursor") is SqlWriteFeedCursor shown&&
                    shown.IsSameCompletedCheckpoint(current.Cursor)&&Header().Source.Name==native.Section.Name&&
                    Header().Name==native.Section.Name&&History("_scopedUndo")==0&&History("_scopedRedo")==0&&
                    !File.Exists(meta.ReportPath),"no-op changed native section/raw graph or history");
                Console.WriteLine("FINAL_QA_SECTION_RENAME_FRAME "+step+" journal=0 native_original_exact=true own_undo=0 own_redo=0");
            }
            DataGridCell SelectHeading()
            {
                var row=Header();
                grid.ScrollIntoView(row,col);grid.UpdateLayout();
                var cell=ScopedEnterHarness.VisibleCell(grid,row,col)??throw new InvalidOperationException("actual heading cell not realized");
                GridEditingChecks.Click(cell,1);
                Need(Selected(row)&&!cell.IsEditing&&ContextMenuTarget.KeyboardCell(grid) is {IsValid:true} target&&
                    ReferenceEquals(target.Item,row)&&ReferenceEquals(target.Column,col),"actual exact heading focus/current selection unavailable");
                Program.PumpUntil(()=>Ready(row),"naturally ready actual section rename guard");
                Need(Ready(row)&&ReferenceEquals(ScopedEnterHarness.VisibleCell(grid,row,col),cell),"exact heading was displaced");
                return cell;
            }
            void F2(DataGridCell cell)
            {
                var source=PresentationSource.FromVisual(cell)??throw new InvalidOperationException("actual heading input surface absent");
                var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.F2)
                    {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                cell.RaiseEvent(key);
                if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;cell.RaiseEvent(key);}
                Need(key.Handled,"actual section F2 route did not handle key");
            }
            MenuItem Menu(DataGridCell cell)
            {
                watch=grid;opened=null;var prior=menuOpens;
                try
                {
                    var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,
                        null,[cell,true,-1d,-1d],null)!;
                    Need(ContextMenuTarget.IsKeyboardInvocation(args),"actual keyboard row context event required");
                    cell.RaiseEvent(args);Need(args.Handled,"actual row context route not handled");
                    Program.PumpUntil(()=>opened is not null,"actual physical section context menu");
                    Need(menuOpens==prior+1&&opened is {IsOpen:true}&&ReferenceEquals(opened.PlacementTarget,grid),
                        "wrong actual context popup target");
                    var item=opened!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,MenuCaption)&&i.InputGestureText=="F2");
                    Need(item.IsEnabled&&Ready(Header()),"actual section rename context item unavailable");
                    return item;
                }
                finally{if(opened is not null)opened.IsOpen=false;opened=null;watch=null;cell.Focus();}
            }
            void Prompt(string kind,bool cancelEdited,Action gesture)
            {
                var row=Header();Need(Ready(row),"exact original section not naturally ready before actual gesture");
                var before=Application.Current.Windows.Cast<Window>().ToHashSet();
                bool seen=false;
                using var watchdog=new System.Threading.Timer(_=>
                {Console.Error.WriteLine("FINAL_QA_SECTION_RENAME_NOOP STOP exact owned prompt timeout; no replay");Console.Error.Flush();Environment.Exit(1);},
                    null,TimeSpan.FromSeconds(35),Timeout.InfiniteTimeSpan);
                CostTabToolbarChecks.OpenModal<PromptDialog>(gesture,dialog=>
                {
                    try
                    {
                        Need(!seen&&!before.Contains(dialog)&&dialog.Owner==main&&dialog.Title==Title&&
                            dialog.IsLoaded&&dialog.IsVisible&&Current()&&Selected(row)&&dialog.RawValue==native.Section.Name,
                            "wrong actual prompt owner/header/original; never accept");
                        var box=CostTabToolbarChecks.Walk<TextBox>(dialog).Single();
                        Need(AutomationProperties.GetName(box)==Label&&box.Text==native.Section.Name,
                            "actual original section name input differs");
                        var buttons=CostTabToolbarChecks.Walk<Button>(dialog).ToArray();
                        var cancel=buttons.Single(b=>b.IsCancel);
                        var save=buttons.Single(b=>b.IsDefault&&!b.IsCancel);
                        if(cancelEdited)
                        {
                            box.Text=native.Section.Name=="QA_Cancel_Section"?"QA_Cancel_Section_2":"QA_Cancel_Section";
                            Need(dialog.RawValue!=native.Section.Name,"cancel draft not actually changed");
                            seen=true;Click(cancel);
                        }
                        else
                        {
                            // Original raw text is untouched, even if it is
                            // empty or padded. The actual command must no-op.
                            Need(dialog.RawValue==native.Section.Name,"same-name proof lost");
                            seen=true;Click(save);
                        }
                    }
                    catch(Exception ex)
                    {
                        Console.Error.WriteLine(ex);Console.Error.Flush();
                        // Never respond to or close an unidentified modal.
                        Environment.Exit(1);
                    }
                });
                Need(seen,"actual section rename prompt did not open");
                Program.PumpUntil(()=>!Application.Current.Windows.OfType<PromptDialog>().Any(w=>w.IsVisible&&w.Owner==main)&&
                    Current()&&page.CanTransferDocument&&!page.HasUnsettledCacheWrites,"actual prompt safely settled");
                Frame(kind);
            }
            Frame("initial");
            phase="F2_edited_cancel";var first=SelectHeading();Prompt(phase,true,()=>F2(first));
            phase="F2_unchanged";var second=SelectHeading();Prompt(phase,false,()=>F2(second));
            phase="context_unchanged";var third=SelectHeading();var item=Menu(third);
            Need(Ready(Header())&&item.IsEnabled,"actual context choice lost after popup close");
            Prompt(phase,false,()=>item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,item)));
            Need(menuOpens==1,"actual context parity menu count differs");
            Console.WriteLine("FINAL_QA_SECTION_RENAME_NOOP PASS actual_F2_cancel=true actual_F2_unchanged=true context_same=true native_graph_exact=true own_history=0 journal=0->0 writes=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_SECTION_RENAME_NOOP FAIL phase="+phase+" "+ex);return 1;}
        finally
        {
            if(opened is not null)opened.IsOpen=false;
            if(main is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(main);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
