using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ExcelReplacementProgressChecks
{
    internal static void Run()
    {
        if(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP")!="1")
            throw new InvalidOperationException("Separate desktop required");
        var rows=Enumerable.Range(1,2501).Select(i=>new EstimateRow(RowKind.Position,1,i,i,false,
            i.ToString(),"Позиция "+i,"шт",1,10,10,5,false,""){SystemId=7}).ToArray();
        var doc=new EstimateDocument(41,"КП","КП","","", "",0,false,false,"",1,
            rows.Length,rows,rows,new(41,"kp","",0,25010,0,25010,25010,0,rows.Length));
        using var h=new ScopedEnterHarness(doc);
        var label=(TextBlock)h.Page.FindName("EstimateOperationNotice");
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        var source=grid.ItemsSource;
        int[] positions=[3,4,10,2501];
        var picked=positions.Select(i=>grid.Items[i-1]).ToArray();
        grid.UnselectAll();foreach(var row in picked)grid.SelectedItems.Add(row);
        bool SameRows()=>ReferenceEquals(source,grid.ItemsSource) && ReferenceEquals(doc,h.Get("_estimate")) &&
            grid.Items.Count==2501 && grid.SelectedItems.Count==picked.Length && picked.All(grid.SelectedItems.Contains);
        var scattered=EstimateView.ExcelReplacementRange([1,3,5,7,9,11],2);
        if(!scattered.Contains("1, 3, 5, 7 (+2 диапаз.)") || !scattered.Contains("6 → 2"))throw new Exception("Disjoint range lost");
        foreach(var (incoming,outcome) in new[]{(4,PendingCellOutcome.Confirmed),(7,PendingCellOutcome.Rejected),(2,PendingCellOutcome.Uncertain)})
        {
            var caption=EstimateView.ExcelReplacementRange(positions,incoming);
            if(!caption.Contains("3–4, 10, 2501") || !caption.Contains($"4 → {incoming}"))throw new Exception("Incorrect replacement range");
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action? accept=null;Action<PendingCellOutcome>? terminal=null;
            var run=EstimateView.WithExcelReplacementProgressAsync(new(label,()=>true),caption,(admitted,settled)=>
            {
                // The actual visible notice must exist before even starting command preparation.
                if(!label.IsVisible || !label.Text.Contains(caption) || !label.Text.Contains("проверяем"))throw new Exception("Late preparation notice");
                accept=admitted;terminal=settled;return gate.Task;
            });
            if(run.IsCompleted || !SameRows())throw new Exception("Preparation changed native selection");
            accept!();
            if(!label.IsVisible || !label.Text.Contains(caption) || !label.Text.Contains("ожидаем подтверждение"))throw new Exception("Admission phase missing");
            terminal!(outcome);
            if(label.IsVisible || !SameRows())throw new Exception("Terminal kept provisional display or changed native selection");
            gate.SetResult();ScopedEnterHarness.Wait(()=>run.IsCompleted,"Excel replacement terminal");run.GetAwaiter().GetResult();
        }
        // A preparation refusal has no ticket. A late prior completion must not erase a newer owner.
        var failed=EstimateView.WithExcelReplacementProgressAsync(new(label,()=>true),"Первая замена",(_,_)=>Task.FromException(new InvalidDataException("fixture")));
        if(failed.Exception?.GetBaseException() is not InvalidDataException || label.IsVisible || !SameRows())throw new Exception("Preparation failure remained visible");
        var oldGate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Action<PendingCellOutcome>? oldTerminal=null;
        var old=EstimateView.WithExcelReplacementProgressAsync(new(label,()=>true),"Первый диапазон",(_,settled)=>{oldTerminal=settled;return oldGate.Task;});
        using var newer=new EstimateOperationStatus(label,()=>true);newer.Show("Другой диапазон");
        oldTerminal!(PendingCellOutcome.Uncertain);oldGate.SetResult();ScopedEnterHarness.Wait(()=>old.IsCompleted,"old Excel replacement retired");old.GetAwaiter().GetResult();
        if(label.Text!="Другой диапазон" || !SameRows())throw new Exception("Late Excel terminal stole new notice");
        Console.WriteLine("PASS Excel replacement progress: prepare/admission/confirmed/rejected/unknown, same/grow/shrink ranges, disjoint rows, displaced owner and unchanged selection on 2501 rows; controlled WPF, no SQL");
    }
}
