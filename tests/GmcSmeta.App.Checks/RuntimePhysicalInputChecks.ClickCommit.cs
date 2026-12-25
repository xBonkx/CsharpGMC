using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    // One routed mouse transition commits the previous editor, selects the
    // next already-visible independent cell, then a routed first symbol edits it.
    // No Enter, BeginEdit, assignment to Text, scroll, waiting for SQL or retry.
    private static bool ClickCommitGestures(DataGrid grid,object[] rows,DataGridColumn[] columns,
        Sample[] samples,Func<int,bool> pending,out bool withinBudget)
    {
        withinBudget=false;
        var source=grid.ItemsSource;
        for(int i=0;i<rows.Length;i++)
        {
            var row=rows[i];var column=columns[i];var previous=i==0?null:samples[i-1];
            var sample=i<samples.Length?samples[i]:null;
            bool passed=false;
            var requested=Stopwatch.GetTimestamp();
            grid.Dispatcher.Invoke(DispatcherPriority.Input,new Action(()=>
            {
                double queueMs=Stopwatch.GetElapsedTime(requested).TotalMilliseconds;
                if(!ReferenceEquals(source,grid.ItemsSource) || ScopedEnterHarness.VisibleCell(grid,row,column) is not {} cell)return;
                bool Current()=>ReferenceEquals(source,grid.ItemsSource) && ReferenceEquals(grid.CurrentCell.Item,row) &&
                    ReferenceEquals(grid.CurrentCell.Column,column) && ReferenceEquals(cell.DataContext,row);
                if(previous is not null && (!ReferenceEquals(grid.CurrentCell.Item,rows[i-1]) ||
                    !ReferenceEquals(grid.CurrentCell.Column,columns[i-1]) ||
                    GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)) is not {IsKeyboardFocusWithin:true}))return;
                bool canceled=false;
                void Observe(object? _,DataGridCellEditEndingEventArgs e)
                {
                    if(previous is not null && ReferenceEquals(e.Row.Item,rows[i-1]) &&
                        ReferenceEquals(e.Column,columns[i-1]) && e.EditAction==DataGridEditAction.Commit)
                    {previous.CommitEvents++;canceled|=e.Cancel;}
                }
                var clickStarted=Stopwatch.GetTimestamp();
                grid.CellEditEnding+=Observe;
                try{GridEditingChecks.Click(cell,1);}
                finally{grid.CellEditEnding-=Observe;}
                double clickMs=Stopwatch.GetElapsedTime(clickStarted).TotalMilliseconds;
                if(!Current()||!cell.IsKeyboardFocusWithin||cell.IsEditing||GridEditInteraction.EditingCellContent(grid) is not null)return;
                if(previous is not null)
                {
                    previous.Committed=previous.CommitEvents==1&&!canceled&&MatchesText(previous.Slot.Field,Displayed(rows[i-1],previous.Slot.Field),previous.Input);
                    previous.ClickMs=clickMs;
                    if(!previous.Committed)return;
                }
                if(sample is not null)
                {
                    var first=GridEditingChecks.TypeAtCell(cell,sample.Input[..1]);
                    var editor=GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid));
                    sample.NextMs=Stopwatch.GetElapsedTime(requested).TotalMilliseconds;
                    sample.Ready=first.Handled&&Current()&&cell.IsEditing&&editor is {IsKeyboardFocusWithin:true,IsReadOnly:false}&&editor.Text==sample.Input[..1];
                    if(!sample.Ready)return;
                    if(sample.Input.Length>1)TextCompositionManager.StartComposition(new TextComposition(InputManager.Current,editor!,sample.Input[1..]));
                    if(!Current()||!ReferenceEquals(editor,GridEditInteraction.FindTextEditor(GridEditInteraction.EditingCellContent(grid)))||
                        !MatchesText(sample.Slot.Field,editor!.Text,sample.Input))return;
                }
                // Compare exact visible postimages and observe the one queue
                // only after measuring readiness; the first SQL row is still held.
                if(previous is not null && !pending(i))return;
                Console.WriteLine($"CLICK_COMMIT_INPUT index={i+1} row={PhysicalId(row)} previous={previous?.Slot.Id} prior_commit_events={previous?.CommitEvents} queue_ms={queueMs:F1} click_ms={clickMs:F1} next_editor_ms={sample?.NextMs:F1} held_pre_ACK={previous is not null} ready={sample?.Ready}");
                passed=true;
            }));
            if(!passed)
            {
                Console.WriteLine($"CLICK_COMMIT_INPUT_FAILED index={i+1} row={PhysicalId(row)} previous={previous?.Slot.Id} prior_commit_events={previous?.CommitEvents}");
                if(GridEditInteraction.EditingCellContent(grid) is not null||GridEditInteraction.HasPendingEdit(grid))
                {grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);}
                return false;
            }
        }
        var lat=samples.Skip(1).Select(s=>s.NextMs).Order().ToArray();
        withinBudget=lat.Length>=3 && lat.All(ms=>double.IsFinite(ms)&&ms<=Budget) && samples.All(s=>s.ClickMs<=Budget);
        Console.WriteLine($"CLICK_COMMIT_TIMING next_editors={lat.Length} next_p95_ms={lat[(int)Math.Ceiling(lat.Length*.95)-1]:F1} next_max_ms={lat[^1]:F1} commit_click_max_ms={samples.Max(s=>s.ClickMs):F1} budget={withinBudget} enter_events=0");
        return samples.All(s=>s.Ready&&s.Committed);
    }

    // In particular an originally absent procurement row must stay absent.
    // This bounded read is test evidence only, not a second production query.
    private static object?[][] ClickCommitProcurement(string connection,string nonce,int document,long[] ids)
    {
        using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
        var parameters=ids.Select((_,i)=>"@id"+i).ToArray();
        using var cmd=new SqlCommand("SELECT pr.* FROM dbo.procurement pr JOIN dbo.positions p ON p.id=pr.position_id "+
            "JOIN dbo.systems s ON s.id=p.system_id WHERE s.contract_id=@doc AND p.parent_id IS NULL AND p.id IN ("+string.Join(',',parameters)+") ORDER BY p.id,pr.id",conn);
        cmd.Parameters.AddWithValue("@doc",document);
        for(int i=0;i<ids.Length;i++)cmd.Parameters.AddWithValue(parameters[i],ids[i]);
        using var reader=cmd.ExecuteReader();
        var result=new List<object?[]>();
        while(reader.Read())result.Add(Enumerable.Range(0,reader.FieldCount).Select(i=>reader.IsDBNull(i)?null:reader.GetValue(i)).ToArray());
        return result.ToArray();
    }

    private static bool SameClickProcurement(object?[][] before,object?[][] after)=>before.Length==after.Length &&
        before.Zip(after).All(row=>row.First.Length==row.Second.Length && row.First.Zip(row.Second).All(v=>
            v.First is byte[] bytes?v.Second is byte[] current && bytes.AsSpan().SequenceEqual(current):
            SqlWriteValue.From(v.First).MatchesNative(v.Second)));
}
