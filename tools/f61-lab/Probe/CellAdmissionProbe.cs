using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

internal static partial class Probe
{
    // Real DataGrid cell lifecycle while the existing application gate is held.
    // Deliberately reject before SQL dispatch during teardown; this is not a real COMMIT test.
    static int CellAdmissionProbe(FrameworkElement page,DataGrid grid,Window host,string output,string tab)
    {
        object? Call(object target,string method,params object?[] args)=>target.GetType().GetMethods(All)
            .Single(m=>m.Name==method && m.GetParameters().Length==args.Length).Invoke(target,args);
        void Set(string field,object? value)=>page.GetType().GetField(field,All)!.SetValue(page,value);
        void Require(bool ok,string message){if(!ok)throw new Exception(message);Console.WriteLine("PASS: "+message);}
        void Pump(Func<bool> done,string message)
        {
            var watch=Stopwatch.StartNew();
            while(!done())
            {
                if(watch.Elapsed.TotalSeconds>20)throw new TimeoutException(message);
                var frame=new DispatcherFrame();var tick=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(10)};
                tick.Tick+=(_,_)=>{tick.Stop();frame.Continue=false;};tick.Start();Dispatcher.PushFrame(frame);
            }
        }
        void PumpFor(int ms){var watch=Stopwatch.StartNew();Pump(()=>watch.ElapsedMilliseconds>=ms,"dispatcher interval");}
        object[] Rows()=>grid.Items.Cast<object>().Where(row=>Convert.ToInt64(Get(row,"PositionId")??0)>0).Take(2).ToArray();
        TextBox? Editor(DependencyObject node)
        {
            if(node is TextBox box)return box;
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)if(Editor(VisualTreeHelper.GetChild(node,i)) is {} result)return result;
            return null;
        }
        var column=grid.Columns.Single(c=>tab=="materials" ? c.Header?.ToString()=="Закуп за ед." :
            Convert.ToString(Call(page,"SummaryColumnKey",c))=="m_ucost");
        bool Begin(object row)
        {
            grid.SelectedCells.Clear();grid.SelectedCells.Add(new DataGridCellInfo(row,column));
            grid.CurrentCell=new DataGridCellInfo(row,column);grid.ScrollIntoView(row,column);grid.UpdateLayout();grid.Focus();
            return grid.BeginEdit();
        }
        var gate=Get(page,"_writeLock")!;var hold=(Task)Call(gate,"WaitWithoutBaselineAsync")!;
        Pump(()=>hold.IsCompleted,"take diagnostic gate");hold.GetAwaiter().GetResult();
        var held=true;int ticks=0;var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(20)};
        timer.Tick+=(_,_)=>ticks++;timer.Start();
        try
        {
            var rows=Rows();Require(rows.Length==2,"ADMISSION two editable position rows");
            Require(Begin(rows[0]),"ADMISSION first DataGrid.BeginEdit");
            var editor=Editor(column.GetCellContent(rows[0]))??throw new Exception("Cell TextBox missing");
            editor.Text="410";
            Require(grid.CommitEdit(DataGridEditingUnit.Cell,true),"ADMISSION first real CellEditEnding committed");
            Pump(()=>Convert.ToInt32(Get(page,"_pendingWrites"))==1,"first accepted queue entry");
            PumpFor(200);
            var readyBefore=Get(page,tab=="materials"?"MaterialsCellReady":"SummaryWriteReady");
            var editingBefore=grid.Items is IEditableCollectionView {IsEditingItem:true};
            var started=Stopwatch.GetTimestamp();var second=Begin(Rows()[1]);
            var beginMs=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
            var current=Convert.ToString(Get(page,"_visibleEstimateMode"));
            Call(page,"ApplyEstimateMode",tab=="materials"?"summary":"materials");
            var tabDeferred=Convert.ToString(Get(page,"_visibleEstimateMode"))==current;
            Set("_costTabAfterSaveMode",null);Set("_summaryAfterSaveMode",null);
            Require(Convert.ToInt32(Get(page,"_pendingWrites"))==1,"ADMISSION first queue still pending");
            var closing=new CancelEventArgs();Call(page,"SaveHost_Closing",host,closing);
            Require(closing.Cancel,"ADMISSION application close guarded while pending");
            Call(host,"RetentionClose");PumpFor(100);
            var left=!ReferenceEquals((host.FindName("PageHost") as ContentControl)?.Content,page);
            Require(left && Equals(Call(host,"RetentionContains",page),true),"ADMISSION navigation retains pending view in cache");
            var result=new {Tab=tab,ActualDataGridEdit=true,SimulatedQueueWait=true,SqlWriteDispatched=false,
                NextEditAccepted=second,BeginEditMs=beginMs,ReadyBefore=readyBefore,RowTransactionBefore=editingBefore,
                TabSwitchDeferred=tabDeferred,DocumentLeaveAllowed=left,ApplicationCloseBlocked=closing.Cancel,DispatcherTicks=ticks,
                Note="application gate delay, not actual SQL lock; rejected before SQL in teardown; no production mutation"};
            // End the diagnostic without dispatching the held edit to SQL or erasing an unknown COMMIT.
            Set("_lastPresentedCellRecovery",long.MaxValue);Set("_serverConflict",true);
            Call(gate,"Release");held=false;
            Pump(()=>Convert.ToInt32(Get(page,"_pendingWrites"))==0,"abort held edit before SQL dispatch");
            (Get(page,"_reloadTimer") as DispatcherTimer)?.Stop();
            Require(Convert.ToInt32(Get(Get(page,"_cellRecovery"),"Count"))>0,"ADMISSION rejected test input retained in recovery");
            File.WriteAllText(Path.Combine(output,"cell-admission.json"),JsonSerializer.Serialize(result));
            Console.WriteLine("CELL_ADMISSION "+JsonSerializer.Serialize(result));
            Console.WriteLine("PASS: CELL_ADMISSION_PROBE_COMPLETE");return 0;
        }
        finally
        {
            timer.Stop();if(held){Set("_serverConflict",true);Call(gate,"Release");}
            // Only this isolated test window: retain evidence on disk, avoid a modal on test teardown.
            Call(page,"DetachSaveCloseGuard",true);
        }
    }
}
