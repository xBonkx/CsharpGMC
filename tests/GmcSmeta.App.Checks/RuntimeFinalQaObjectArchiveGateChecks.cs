using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Command=GmcSmeta.Core.Db.SqlServerWorkspace.SqlObjectArchiveCommand;

namespace GmcSmeta.App.Checks;

// Native read-only supplied A, whole object archive (not the individual KP archive).
// Real tree keyboard ContextMenuOpening on its actual focused selected container.
// Do NOT hold artificial work, force a pending field or send global mouse/keys.
// Same raw quantity only. No Enter, no affirmative archive response.
internal static class RuntimeFinalQaObjectArchiveGateChecks
{
    private const int Document=39,Owner=13;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),
        Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    private const string MenuCaption="Архивировать папку…";
    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_OBJECT_ARCHIVE_GATE: "+why);
    }
    private static object? F(object target,string key)=>target.GetType().GetField(key,Members)?.GetValue(target)??
        target.GetType().GetProperty(key,Members)?.GetValue(target);
    private static T Named<T>(FrameworkElement root,string key) where T:class =>
        root.FindName(key) as T??throw new InvalidOperationException("Missing actual control "+key);
    private static bool Gate(MainWindow root,string key,object target)=>
        (bool)typeof(MainWindow).GetMethod(key,Members)!.Invoke(root,[target])!;
    private static T Await<T>(Task<T> task)=>task.WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
    private sealed record Native(RuntimeKpPhaseMenuChecks.Native Document,Command.Basis Folder);
    private static bool Same(Native before,Native after)=>
        after.Document.Journal==0&&after.Document.Cursor.IsSameCompletedCheckpoint(before.Document.Cursor)&&
        after.Document.Metadata==before.Document.Metadata&&
        before.Document.Basis.Identity.SameNative(after.Document.Basis.Identity)&&
        after.Document.Basis.Controls==before.Document.Basis.Controls&&after.Document.Basis.Row==before.Document.Basis.Row&&
        SqlLinkedFinancialGraph.Same(before.Document.Graph,after.Document.Graph)&&
        after.Folder.Cursor.IsSameCompletedCheckpoint(before.Folder.Cursor)&&
        after.Folder.State==before.Folder.State&&after.Folder.Members==before.Folder.Members&&
        after.Folder.Documents.SequenceEqual(before.Folder.Documents);

    private static void Escape(DataGrid grid,TextBox editor)
    {
        var source=PresentationSource.FromVisual(editor)??throw new InvalidOperationException("Missing mounted editor source");
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent};
        editor.RaiseEvent(key);
        if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(key);}
        Need(GridEditInteraction.EditingCellContent(grid) is null,"actual Escape did not close known same-value editor");
    }
    private static string Body(Window w)=>string.Join("\n",CostTabToolbarChecks.Walk<TextBlock>(w).Select(t=>t.Text));

    // Only the exact native private modal and its default No. The Yes button
    // is inspected for default-state evidence and NEVER invoked.
    private static bool ClickWithExactNo(MainWindow main,ObjectRow obj,DocRow document,Action click,bool requireDialog)
    {
        var known=Application.Current.Windows.Cast<Window>().ToHashSet();
        bool seen=false;
        using var watchdog=new System.Threading.Timer(_=>
        {
            Console.Error.WriteLine("FINAL_QA_OBJECT_ARCHIVE_GATE timeout exact No; inspect native J0, no replay");
            Console.Error.Flush();Environment.Exit(1);
        },null,TimeSpan.FromSeconds(45),Timeout.InfiniteTimeSpan);
        var timer=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_) =>
        {
            try
            {
                var dialogs=Application.Current.Windows.Cast<Window>().Where(w=>!known.Contains(w)&&
                    w.IsLoaded&&w.IsVisible&&ReferenceEquals(w.Owner,main)).ToArray();
                if(dialogs.Length==0)return;
                Need(dialogs.Length==1&&!seen,"unexpected/duplicate owned archive modal");
                var w=dialogs[0];var body=Body(w);
                Need(w.GetType()==typeof(Window)&&w.Title=="Архивирование папки"&&
                    body.Contains($"Архивировать ВСЮ папку «{obj.Name}»?",StringComparison.Ordinal)&&
                    body.Contains("Будут скрыты из работы все документы (1), включая КП, договоры, ДС и этапы.",StringComparison.Ordinal)&&
                    body.Contains("• "+document.NavigationName,StringComparison.Ordinal)&&
                    body.Contains("Ничего не удаляется. Это не архивирование отдельной сметы.",StringComparison.Ordinal),
                    "unknown confirmation: never answer");
                var buttons=CostTabToolbarChecks.Walk<Button>(w).ToArray();
                var no=buttons.Single(b=>Equals(b.Content,"Нет"));
                var yes=buttons.Single(b=>Equals(b.Content,"Да"));
                Need(no.IsDefault&&!yes.IsDefault&&no.IsEnabled,"actual archive prompt/default No differs");
                seen=true;
                no.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,no));
            }
            catch(Exception ex)
            {
                timer.Stop();Console.Error.WriteLine(ex);Console.Error.Flush();Environment.Exit(1);
            }
        };
        timer.Start();
        try
        {
            click();
            if(requireDialog)
                Program.PumpUntil(()=>seen&&F(main,"_objectArchiveBusy") is false&&
                    F(main,"_objectArchivePending") is null,"actual idle folder prompt No and owner settled");
            else if(F(main,"_objectArchiveBusy") is true)
                Program.PumpUntil(()=>F(main,"_objectArchiveBusy") is false&&
                    F(main,"_objectArchivePending") is null,"unexpected archive read; exact No only");
        }
        finally{timer.Stop();}
        if(requireDialog)Need(seen,"exact actual idle prompt did not open");
        return seen;
    }

    internal static int Run(string manifestPath)
    {
        if(Path.GetFullPath(manifestPath)==RuntimeFinalQaWholeObjectArchiveChecks.ManifestPath||Path.GetFullPath(manifestPath)==RuntimeFinalQaWholeObjectArchiveChecks.YearManifestPath||Path.GetFullPath(manifestPath)==RuntimeFinalQaWholeObjectArchiveChecks.RenameManifestPath)
            return RuntimeFinalQaWholeObjectArchiveChecks.Run(manifestPath);
        if(Path.GetFullPath(manifestPath)==RuntimeFinalQaObjectCreateChecks.ManifestPath)
            return RuntimeFinalQaObjectCreateChecks.Run(manifestPath);
        var oldProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;MainWindow? main=null;DataGrid? grid=null;ContextMenu? opened=null;TextBox? knownEditor=null;
        TreeViewItem? watch=null;int opens=0;var phase="preflight";
        try
        {
            var expect=Environment.GetEnvironmentVariable("GMC_FINALQA_OBJECT_ARCHIVE_GATE_EXPECT");
            Need(expect is "old-enabled" or "fixed-disabled","explicit old/fixed mode required");
            var old=expect=="old-enabled";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var cs=lease.ConnectionString;var nonce=lease.Nonce;
            using var meta=SqlStrictMetaRevGuard.BeginOwned(cs,nonce);
            var obj=lease.Objects.Single(x=>x.Id==Owner);
            var doc=lease.Documents.Single(d=>d.Id==Document);
            Need(!obj.Archived&&lease.Documents.Where(d=>d.ObjectId==Owner).SequenceEqual([doc])&&
                doc is {ObjectId:Owner,CompanyId:2,Kind:"kp",Positions:16,Locked:false,IsStage:false,StageRest:false,IsKpArchived:false},
                "exact active sole-member folder owner differs");
            Native Read()
            {
                var d=RuntimeKpPhaseMenuChecks.ReadStandaloneNative(cs,nonce,Database,DatabaseGuid,Epoch,
                    includeNumberAdmission:true,document:Document,objectId:Owner,positions:16);
                var a=Await(Command.CaptureAsync(cs,nonce,d.Cursor,obj));
                Need(d.Journal==0&&d.IncomingBase==0&&!a.Cursor.IsPartial&&a.Cursor.IsSameCompletedCheckpoint(d.Cursor)&&
                    a.State.Id==Owner&&a.State.Archived!=true&&a.Documents.Select(x=>x.Id).SequenceEqual([Document]),
                    "native archive owner/capability/cursor or pristine graph differs");
                return new(d,a);
            }
            var before=Read();
            Need(before.Document.Cursor.IsCompletedContinuationOf(lease.Cursor),"native startup/graph floor differs");
            Console.WriteLine("FINAL_QA_OBJECT_ARCHIVE_GATE_NATIVE owner=13 document=39 members=1 positions=16 archive_adapter=true journal=0");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-object-archive-gate-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();GridEditInteraction.Install();
            EventManager.RegisterClassHandler(typeof(ContextMenu),ContextMenu.OpenedEvent,
                new RoutedEventHandler((sender,_) =>
                {
                    if(watch is not null&&sender is ContextMenu menu&&ReferenceEquals(menu.PlacementTarget,watch))
                    {opened=menu;opens++;}
                }),true);
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"native standard shell");
            Need(init.GetAwaiter().GetResult(),"native shell startup failed");
            main.Activate(); // exact private shell; no global mouse/keyboard injection.
            var host=Named<ContentControl>(main,"PageHost");
            var tree=Named<TreeView>(main,"NavigationTree");
            main.RetentionOpen(Document);
            Program.PumpUntil(()=>F(main,"_openDocumentId") is int id&&id==Document&&host.Content is EstimateView p&&
                p.IsLoaded&&p.IsVisible&&p.CanTransferDocument&&!p.HasCellRecovery&&!p.HasUnsettledCacheWrites&&
                F(p,"_materialsPrewarmScheduled") is false,"actual open settled doc39");
            var page=(EstimateView)host.Content;
            grid=Named<DataGrid>(page,"EstimateGrid");
            var cache=(Dictionary<int,EstimateView>)F(main,"_estimateCache")!;
            var nodes=(Dictionary<int,TreeViewItem>)F(main,"_objectNodes")!;
            TreeViewItem Node()=>nodes[Owner];
            bool ExactCached()=>cache.TryGetValue(Document,out var p)&&ReferenceEquals(p,page);
            bool PendingMember()=>ExactCached()&&!page.CanTransferDocument&&Gate(main,"ArchiveObjectHasPendingEditors",Owner);
            bool OtherBusy()=>F(main,"_objectArchiveBusy") is true||F(main,"_objectArchivePending") is not null||
                F(main,"_objectHeaderBusy") is true||F(main,"_objectHeaderPending") is not null||
                F(main,"_shellTrashBusy") is true||F(main,"_shellTrashPending") is not null||
                F(main,"_excelCreateBusy") is true||F(main,"_excelCreatePending") is not null||
                F(main,"_kpArchiveBusy") is true||F(main,"_kpArchivePending") is not null||
                F(main,"_objectCardTransitionPending") is true;
            bool CurrentNode(TreeViewItem node)=>nodes.TryGetValue(Owner,out var current)&&ReferenceEquals(current,node)&&
                node.Tag is ObjectRow displayed&&Equals(displayed,obj)&&node.IsLoaded&&node.IsVisible&&node.IsEnabled;
            bool FocusNode(TreeViewItem node)
            {
                if(!CurrentNode(node))return false;
                node.IsSelected=true;node.BringIntoView();tree.UpdateLayout();
                node.Focus();
                return CurrentNode(node)&&ReferenceEquals(ContextMenuTarget.KeyboardTreeNode(tree),node);
            }
            MenuItem? OpenFocused(TreeViewItem node)
            {
                if(!CurrentNode(node)||!ReferenceEquals(ContextMenuTarget.KeyboardTreeNode(tree),node))return null;
                watch=node;opened=null;var count=opens;
                var args=(ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),Members,
                    null,[node,true,-1d,-1d],null)!;
                Need(ContextMenuTarget.IsKeyboardInvocation(args),"expected actual keyboard row invocation");
                node.RaiseEvent(args);
                Need(args.Handled,"actual context event did not reach shell");
                Program.PumpUntil(()=>opened is not null,"actual object tree ContextMenu Opened");
                Need(opened is {IsOpen:true}&&opens==count+1&&ReferenceEquals(opened.PlacementTarget,node)&&CurrentNode(node),
                    "actual scoped object popup target/owner changed");
                return opened!.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,MenuCaption));
            }
            void CloseMenu(){if(opened is not null)opened.IsOpen=false;opened=null;watch=null;}

            phase="active_same_value";
            int commits=0,cancels=0;
            void Ending(object? sender,DataGridCellEditEndingEventArgs e)
            {
                if(e.EditAction==DataGridEditAction.Commit)commits++;
                if(e.EditAction==DataGridEditAction.Cancel)cancels++;
            }
            grid.CellEditEnding+=Ending;
            bool exercised=false;bool? actualEnabled=null;bool clicked=false;
            try
            {
                // A focus change can commit an editor. Select only exact same raw
                // quantity and no stored qty formula, never a rounded display.
                bool ExactLiteral(EditableEstimateRow r)=>
                    !r.IsSystem&&!r.IsSub&&!r.IsVirtual&&!r.IsAreaSummary&&!r.OutOfKp&&
                    NumberText.Parse(r.QtyText) is decimal amount&&amount>0m&&r.Source.Qty==amount&&
                    EstimateCellFormula.Read(r.Source.Formulas,"qty")==""&&
                    before.Document.Graph.Cells.TryGetValue(new SqlWriteTarget(SqlWriteEntity.Position,r.Id,"qty"),out var original)&&
                    original.Value is double raw&&BitConverter.DoubleToInt64Bits((double)amount)==BitConverter.DoubleToInt64Bits(raw);
                var row=grid.Items.OfType<EditableEstimateRow>().First(ExactLiteral);
                var column=grid.Columns.Single(c=>c.Visibility==Visibility.Visible&&c.SortMemberPath=="qty");
                var cell=ScopedEnterHarness.VisibleCell(grid,row,column);
                if(cell is null){grid.ScrollIntoView(row,column);grid.UpdateLayout();cell=ScopedEnterHarness.VisibleCell(grid,row,column);}
                Need(cell is not null,"actual exact-quantity cell missing");
                var input=row.QtyText;
                GridEditingChecks.Click(cell!,1);
                var first=GridEditingChecks.TypeAtCell(cell!,input);
                var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                Need(first.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&editor.Text==input&&
                    ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,column),
                    "actual exact-value first key refused");
                knownEditor=editor;
                var editorPending=PendingMember();
                Need(editorPending&&!OtherBusy(),"actual active same-value cached member guard must be pending alone");
                var node=Node();
                var focused=FocusNode(node);
                var beforeRoute=PendingMember();
                var item=focused?OpenFocused(node):null;
                var afterOpen=PendingMember();
                actualEnabled=item?.IsEnabled;
                Console.WriteLine($"FINAL_QA_OBJECT_ARCHIVE_GATE_SAMPLE row={row.Id} same_raw=true editor_pending={editorPending} exact_focus={focused} pending_before_route={beforeRoute} pending_menu_open={afterOpen} enabled={actualEnabled} offer={Gate(main,"CanOfferOwnedObjectArchive",obj)} other_busy={OtherBusy()}");
                // The native menu may settle the editor before the actual click.
                // This is NOT a successful reproduction. Never keep it pending artificially.
                exercised=focused&&item is not null&&beforeRoute&&afterOpen&&!OtherBusy()&&CurrentNode(node);
                if(exercised&&item is { } menuItem)
                {
                    Need(menuItem.IsEnabled==old,"actual pending-folder menu availability differs");
                    if(old&&PendingMember()&&!OtherBusy())
                    {
                        var status=Named<TextBlock>(main,"StatusText").Text;
                        var windows=Application.Current.Windows.Cast<Window>().ToHashSet();
                        clicked=true;
                        var modal=ClickWithExactNo(main,obj,doc,()=>menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,menuItem)),requireDialog:false);
                        // Immediate dispatch, no artificial wait. Original handler
                        // returns before any SQL/modal if this exact guard is false.
                        Need(!modal&&F(main,"_objectArchiveBusy") is false&&F(main,"_objectArchivePending") is null&&
                            Application.Current.Windows.Cast<Window>().All(w=>windows.Contains(w))&&
                            Named<TextBlock>(main,"StatusText").Text==status,
                            "enabled busy click entered actual archive action or emitted unexpected status");
                    }
                    else if(old)exercised=false;
                }
                CloseMenu();
                if(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is { } known)
                {
                    Need(ReferenceEquals(known,editor)&&known.Text==input,"another editor appeared; no cleanup beyond known draft");
                    Escape(grid,known);
                }
                Console.WriteLine($"FINAL_QA_OBJECT_ARCHIVE_GATE_ACTIVE exercised={exercised} click={clicked} commit_events={commits} cancel_events={cancels}");
            }
            finally{grid.CellEditEnding-=Ending;CloseMenu();}

            phase="idle_actual_default_no";
            Program.PumpUntil(()=>!OtherBusy()&&!Gate(main,"ArchiveObjectHasPendingEditors",Owner)&&
                GridEditInteraction.EditingCellContent(grid) is null,"natural settled cached member");
            var idleNode=Node();
            Need(CurrentNode(idleNode)&&FocusNode(idleNode),"actual idle object node unavailable");
            Program.PumpUntil(()=>!OtherBusy()&&!Gate(main,"ArchiveObjectHasPendingEditors",Owner)&&
                ReferenceEquals(host.Content,Named<FrameworkElement>(main,"ObjectPage"))&&
                F(main,"_selectedObject") is ObjectRow selected&&selected.Id==Owner,"actual naturally settled object card");
            idleNode=Node();Need(CurrentNode(idleNode)&&FocusNode(idleNode),"actual settled object node unavailable");
            var idleItem=OpenFocused(idleNode);
            Need(idleItem is {IsEnabled:true}&&!Gate(main,"ArchiveObjectHasPendingEditors",Owner)&&
                Gate(main,"CanOfferOwnedObjectArchive",obj)&&!OtherBusy(),"actual idle archive item unavailable");
            CloseMenu();
            _=ClickWithExactNo(main,obj,doc,()=>idleItem!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent,idleItem)),requireDialog:true);
            phase="native_terminal";
            var after=Read();
            Need(Same(before,after)&&!File.Exists(meta.ReportPath),"read-only probe changed native folder/member/graph or journal");
            if(!exercised)
            {
                Console.WriteLine("FINAL_QA_OBJECT_ARCHIVE_GATE NOT_EXERCISED actual_idle_default_No=true native_originals_exact=true journal=0->0 writes=0");
                return 2;
            }
            Need(old?clicked:!clicked,"actual expected busy click/disabled outcome differed");
            Console.WriteLine($"FINAL_QA_OBJECT_ARCHIVE_GATE PASS expectation={expect} pending_menu={actualEnabled} click={clicked} actual_idle_default_No=true native_originals_exact=true journal=0->0 writes=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_OBJECT_ARCHIVE_GATE FAIL phase="+phase+" "+ex);return 1;}
        finally
        {
            if(opened is not null)opened.IsOpen=false;
            if(grid is not null&&knownEditor is not null&&ReferenceEquals(knownEditor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid))))
                grid.CancelEdit(DataGridEditingUnit.Cell);
            if(main is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(main);
            app?.Shutdown();EstimateUiSettings.CheckProfileDirectory=oldProfile;
        }
    }
}
