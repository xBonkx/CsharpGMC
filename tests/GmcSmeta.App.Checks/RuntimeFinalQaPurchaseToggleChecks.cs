using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// Native exact read-only A: actual local purchase-column visibility toggle.
// Only a native raw-exact existing purchase literal is typed; never Enter
// or a changed draft. Observe layout and editing state, not a synthetic grid.
internal static class RuntimeFinalQaPurchaseToggleChecks
{
    private const int Document=39,Owner=13;
    private const string Database="GmcSmetaPilot_Test_Dot_FinalQA_20261227A";
    private static readonly Guid DatabaseGuid=Guid.Parse("63ace9f4-fbc5-4a15-8ade-62d47c3def41"),
        Epoch=Guid.Parse("a5185f36-9019-4b9d-abf4-1fe79c43e06f");
    private const BindingFlags Members=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;

    private static void Need(bool condition,string why)
    {
        if(!condition)throw new InvalidOperationException("FINAL_QA_PURCHASE_TOGGLE: "+why);
    }

    private static object? F(object target,string name)=>target.GetType().GetField(name,Members)?.GetValue(target)??
        target.GetType().GetProperty(name,Members)?.GetValue(target);

    private static void Escape(DataGrid grid,TextBox editor)
    {
        var source=PresentationSource.FromVisual(editor)??throw new InvalidOperationException("No mounted editor source");
        var key=new KeyEventArgs(Keyboard.PrimaryDevice,source,Environment.TickCount,Key.Escape)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent};
        editor.RaiseEvent(key);
        if(!key.Handled){key.RoutedEvent=Keyboard.KeyDownEvent;editor.RaiseEvent(key);}
        Need(GridEditInteraction.EditingCellContent(grid) is null,"actual Escape did not close the editor");
    }
    private static void Idle()=>Dispatcher.CurrentDispatcher.Invoke(()=>{},
        DispatcherPriority.ApplicationIdle);

    internal static int Run(string manifestPath)
    {
        var previousProfile=EstimateUiSettings.CheckProfileDirectory;
        Application? app=null;
        MainWindow? main=null;
        DataGrid? grid=null;
        var phase="preflight";
        try
        {
            var expectation=Environment.GetEnvironmentVariable("GMC_FINALQA_PURCHASE_TOGGLE_EXPECT");
            Need(expectation is "old-hides" or "fixed-refuses","explicit old/fixed expectation required");
            var old=expectation=="old-hides";
            using var lease=RuntimeArchivedAttachmentMenuChecks.OpenSuppliedALease(manifestPath);
            var connection=lease.ConnectionString;
            var nonce=lease.Nonce;
            using var guard=SqlStrictMetaRevGuard.BeginOwned(connection,nonce);
            RuntimeKpPhaseMenuChecks.Native Native()=>RuntimeKpPhaseMenuChecks.ReadStandaloneNative(
                connection,nonce,Database,DatabaseGuid,Epoch,includeNumberAdmission:true,
                document:Document,objectId:Owner,positions:16);
            Need(lease.Documents.Single(d=>d.Id==Document) is {ObjectId:Owner,Positions:16,Locked:false},
                "exact supplied opening card differs");
            var before=Native();
            Need(before.Journal==0&&before.IncomingBase==0,"exact pristine standalone native basis required");

            var profile=Path.Combine(Path.GetTempPath(),"gmc-finalqa-purchase-toggle-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            EstimateUiSettings.CheckProfileDirectory=profile;
            Environment.SetEnvironmentVariable("GMC_SMETA_NO_UPDATE","1");
            Environment.SetEnvironmentVariable("GMC_SMETA_AUTO_RESTART","0");
            app=Program.CreateApplication();
            GridEditInteraction.Install();
            main=new MainWindow(lease){WindowState=WindowState.Normal,ShowActivated=false,ShowInTaskbar=false,
                Left=-10000,Top=-10000,Width=1500,Height=900,WindowStartupLocation=WindowStartupLocation.Manual};
            RuntimeArchivedAttachmentMenuChecks.Set(main,"_navigationSettings",
                new WpfSettingsStore(Path.Combine(profile,"settings.json")));
            main.InitializeWorkspaceNavigation();
            main.Show();
            var init=main.InitializeWorkspaceAsync(offerRetry:false);
            Program.PumpUntil(()=>init.IsCompleted,"actual native shell");
            Need(init.GetAwaiter().GetResult(),"actual native shell failed");
            main.RetentionOpen(Document);
            var host=(ContentControl)main.FindName("PageHost");
            Program.PumpUntil(()=>F(main,"_openDocumentId") is int id&&id==Document&&host.Content is EstimateView p&&
                p.IsLoaded&&p.IsVisible&&p.CanTransferDocument&&!p.HasCellRecovery&&!p.HasUnsettledCacheWrites,
                "actual current settled document");
            var page=(EstimateView)host.Content;
            grid=(DataGrid)page.FindName("EstimateGrid");
            var toggle=(CheckBox)page.FindName("PurchaseToggle");
            var purchase=F(page,"PurchaseColumn") as DataGridTemplateColumn ??
                throw new InvalidOperationException("Actual named PurchaseColumn is missing");
            Need(purchase.SortMemberPath=="purchase"&&grid.Columns.Contains(purchase),
                "actual named purchase column is not mounted in the exact grid");
            var settings=(EstimateUiSettings)F(page,"_uiSettings")!;
            bool Ready()=>F(main,"_openDocumentId") is int id&&id==Document&&ReferenceEquals(host.Content,page)&&
                page.IsLoaded&&page.IsVisible&&page.CanTransferDocument&&!page.HasCellRecovery&&!page.HasUnsettledCacheWrites&&
                F(page,"_materialsPrewarmScheduled") is false&&F(page,"_scopedCellBurst") is null&&
                F(page,"_publishedEstimateRevision") is string published&&published.Length>0&&
                Equals(published,F(page,"_serverRevision"))&&TableColumnMenu.CanChange(grid);
            Program.PumpUntil(Ready,"actual clean estimate layout");

            var toggleEvents=0;var commits=0;var cancels=0;
            void Toggled(object sender,RoutedEventArgs e)=>toggleEvents++;
            void Ending(object? sender,DataGridCellEditEndingEventArgs e)
            {
                if(e.EditAction==DataGridEditAction.Commit)commits++;
                if(e.EditAction==DataGridEditAction.Cancel)cancels++;
            }
            toggle.Checked+=Toggled;toggle.Unchecked+=Toggled;
            grid.CellEditEnding+=Ending;
            bool EditorState(TextBox editor,EditableEstimateRow row,string input)=>
                ReferenceEquals(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)),editor)&&
                ReferenceEquals(grid.CurrentCell.Item,row)&&ReferenceEquals(grid.CurrentCell.Column,purchase)&&editor.Text==input;
            try
            {
                void InvokeToggle()
                {
                    Need(toggle.IsVisible&&toggle.IsEnabled,"actual purchase toggle inaccessible");
                    int beforeEvents=toggleEvents;
                    ((IToggleProvider)new ToggleButtonAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
                    Program.PumpUntil(()=>toggleEvents>beforeEvents,"actual purchase toggle event");
                }
                void IdleToggle(bool show)
                {
                    Need(Ready(),"clean layout control unavailable");
                    if(toggle.IsChecked!=show)InvokeToggle();
                    Need(toggle.IsChecked==show&&purchase.Visibility==(show?Visibility.Visible:Visibility.Collapsed)&&
                        settings.PurchaseVisible==show&&EstimateUiSettings.Load().PurchaseVisible==show,
                        "idle toggle did not synchronize actual column and private preference");
                }

                phase="idle_controls";
                if(toggle.IsChecked!=true)InvokeToggle();
                IdleToggle(false);
                IdleToggle(true);
                Need(commits==0&&cancels==0,"idle layout did not remain read-only");
                Console.WriteLine("FINAL_QA_PURCHASE_IDLE actual_toggle_on_off=true column_and_private_preference_synchronized=true");

                // Choose only an exactly round-tripping native FLOAT literal.
                // A faulty visibility change might commit; never offer a
                // rounded display or a stored formula to this read-only test.
                bool ExactLiteral(EditableEstimateRow r)=>
                    !r.IsSystem&&!r.IsSub&&!r.IsVirtual&&!r.IsAreaSummary&&!r.OutOfKp&&
                    NumberText.Parse(r.PurchaseText) is decimal amount&&amount>0m&&
                    r.Source.PurchasePrice==amount&&EstimateCellFormula.Read(r.Source.Formulas,"purchase_price")==""&&
                    before.Graph.Cells.TryGetValue(new SqlWriteTarget(SqlWriteEntity.Position,r.Id,"purchase_price"),out var original)&&
                    original.Value is double raw&&BitConverter.DoubleToInt64Bits((double)amount)==BitConverter.DoubleToInt64Bits(raw);
                var row=grid.Items.OfType<EditableEstimateRow>().First(ExactLiteral);
                var next=grid.Items.OfType<EditableEstimateRow>().First(r=>!r.IsSystem&&!r.IsSub&&!r.IsVirtual&&
                    !r.IsAreaSummary&&!r.OutOfKp&&!ReferenceEquals(r,row));
                var qty=grid.Columns.Single(c=>c.SortMemberPath=="qty"&&c.Visibility==Visibility.Visible);
                DataGridCell Cell(EditableEstimateRow item,DataGridColumn col)
                {
                    var existing=ScopedEnterHarness.VisibleCell(grid,item,col);
                    if(existing is null){grid.ScrollIntoView(item,col);grid.UpdateLayout();existing=ScopedEnterHarness.VisibleCell(grid,item,col);}
                    return existing??throw new InvalidOperationException("Actual cell not realized");
                }
                var cell=Cell(row,purchase);
                var nextCell=Cell(next,qty);
                Need(ReferenceEquals(ScopedEnterHarness.VisibleCell(grid,row,purchase),cell),"exact current purchase cell lost realization");
                phase="active_editor";
                var input=row.PurchaseText;
                var source=grid.ItemsSource;
                var cursor=F(page,"_scopedCursor");
                GridEditingChecks.Click(cell,1);
                Need(!cell.IsEditing,"single click opened editor");
                var first=GridEditingChecks.TypeAtCell(cell,input);
                var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                Need(first.Handled&&editor is {IsReadOnly:false,IsKeyboardFocusWithin:true}&&EditorState(editor,row,input),
                    "actual exact raw purchase editor unavailable");
                Need(System.Windows.Data.BindingOperations.GetBinding(editor,TextBox.TextProperty) is
                    {Path.Path:"PurchaseText",Mode:System.Windows.Data.BindingMode.TwoWay,
                        UpdateSourceTrigger:System.Windows.Data.UpdateSourceTrigger.Explicit},
                    "actual purchase editor lost its exact source binding");
                Need(!TableColumnMenu.CanChange(grid)&&GridEditInteraction.HasLayoutBlockingEdit(grid)&&
                    !toggle.IsKeyboardFocusWithin&&commits==0&&cancels==0,
                    "exact live editor did not hold common layout gate");
                var priorCommits=commits;var priorCancels=cancels;
                InvokeToggle(); // Real WPF TogglePattern, no global focus/input.
                var sameImmediately=EditorState(editor!,row,input);
                Idle();
                var sameAfter=EditorState(editor!,row,input);
                var shown=purchase.Visibility==Visibility.Visible;
                var checkedState=toggle.IsChecked==true;
                var choice=settings.PurchaseVisible;
                var savedChoice=EstimateUiSettings.Load().PurchaseVisible;
                var stillPending=GridEditInteraction.HasPendingEdit(grid);
                var blocking=GridEditInteraction.HasLayoutBlockingEdit(grid);
                var sameOwner=ReferenceEquals(grid.ItemsSource,source)&&ReferenceEquals(F(page,"_scopedCursor"),cursor);
                Console.WriteLine($"FINAL_QA_PURCHASE_ACTIVE layout_gate_before=false toggle_checked={checkedState} column_visible={shown} private_preference={choice} saved_preference={savedChoice} same_editor_immediate={sameImmediately} same_editor_after={sameAfter} pending_row={stillPending} layout_blocking_after={blocking} commit_events={commits-priorCommits} cancel_events={cancels-priorCancels} raw_value_unchanged={row.PurchaseText==input} same_owner={sameOwner}");
                Need(old?!checkedState&&!shown&&choice==false&&savedChoice==false:
                    checkedState&&shown&&choice==true&&savedChoice==true&&sameAfter&&sameOwner&&blocking&&
                    commits==priorCommits&&cancels==priorCancels,
                    "actual active purchase layout differs from requested expectation");
                Need(row.PurchaseText==input,"same-value purchase editor changed original text");

                phase="cancel_and_idle";
                if(GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is { } current)
                {
                    Need(ReferenceEquals(current,editor)&&ReferenceEquals(grid.CurrentCell.Item,row),
                        "layout action replaced current editor; no foreign Cancel");
                    Escape(grid,current);
                }
                // A surviving idle native row closes by normal selection,
                // never by a test-only row commit or direct UI state change.
                if(ReferenceEquals(ScopedEnterHarness.VisibleCell(grid,next,qty),nextCell))
                    GridEditingChecks.Click(nextCell,1);
                Program.PumpUntil(Ready,"actual clean layout after editor cancellation");
                IdleToggle(false);
                IdleToggle(true);
                Console.WriteLine($"FINAL_QA_PURCHASE_CANCEL idle_toggle_restored=true actual_commit_events={commits} actual_cancel_events={cancels}");
            }
            finally
            {
                grid.CellEditEnding-=Ending;
                toggle.Checked-=Toggled;toggle.Unchecked-=Toggled;
            }

            var after=Native();
            Need(after.Journal==0&&after.Cursor.IsSameCompletedCheckpoint(before.Cursor)&&
                after.Metadata==before.Metadata&&after.Basis.Identity.SameNative(before.Basis.Identity)&&
                after.Basis.Controls==before.Basis.Controls&&after.Basis.Row==before.Basis.Row&&
                SqlLinkedFinancialGraph.Same(before.Graph,after.Graph)&&!File.Exists(guard.ReportPath),
                "local layout or same-value editor changed native originals/journal");
            Console.WriteLine("FINAL_QA_PURCHASE_TOGGLE_RESULT exact_raw_same_value_only=true native_originals_exact=true meta_rev=0 journal=0->0 writes=0");
            return 0;
        }
        catch(Exception ex){Console.Error.WriteLine("FINAL_QA_PURCHASE_TOGGLE FAIL phase="+phase+" "+ex);return 1;}
        finally
        {
            if(grid is not null&&GridEditInteraction.EditingCellContent(grid) is not null)
                grid.CancelEdit(DataGridEditingUnit.Cell);
            if(main is not null)RuntimeArchivedAttachmentMenuChecks.CloseShell(main);
            app?.Shutdown();
            EstimateUiSettings.CheckProfileDirectory=previousProfile;
        }
    }
}
