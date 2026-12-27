using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

internal static class ContractLockProgressChecks
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") != "1")
            throw new InvalidOperationException("Separate desktop required");
        var rows = new[] {new EstimateRow(RowKind.Position,1,1,1,false,"1","Позиция","шт",2,10,20,5,false,"") {SystemId=7}};
        var doc = new EstimateDocument(41,"КП","КП","","","",0,false,true,"Сотрудник",1,1,rows,rows,
            new(41,"kp","",0,20,0,20,20,0,1));
        var meta = new DocRow(41,14,"kp","КП",doc.Title,"","","",true,0,0,0,0){LegalIdentity=new(null,false,"","",null,"")};
        using var h = new ScopedEnterHarness(doc,meta);
        var notice = (TextBlock)h.Page.FindName("EstimateOperationNotice");
        var price = (TextBlock)h.Page.FindName("PriceReadbackNotice");
        var chip = (FrameworkElement)h.Page.FindName("LockChip");
        var bar = (FrameworkElement)h.Page.FindName("LockedBar");
        var chipState = chip.Visibility; var barState = bar.Visibility;
        var otherText = price.Text;
        void Expect(string value)
        {
            h.Window.UpdateLayout();
            if (notice.Text != value || notice.IsVisible != (value.Length>0) ||
                value.Length>0 && (notice.ActualWidth<=0 || notice.ActualHeight<=0) || notice.Focusable ||
                value.Length>0 && (!notice.IsHitTestVisible || !Equals(notice.ToolTip,value)) ||
                price.Text!=otherText || chip.Visibility!=chipState || bar.Visibility!=barState ||
                !ReferenceEquals(h.Get("_estimate"),doc) || !ReferenceEquals(h.Get("_doc"),meta) || !doc.Locked || !meta.Locked)
                throw new Exception("Unexpected visible operation, price notice, or authoritative lock");
        }
        Expect("");
        foreach (var outcome in new[]{PendingCellOutcome.Confirmed,PendingCellOutcome.Rejected,PendingCellOutcome.Uncertain})
        {
            var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Action? ask=null; Action? admitted=null; Action<PendingCellOutcome>? settle=null;
            var work=h.Page.ShowContractLockProgressAsync(false,()=>true,CancellationToken.None,(q,a,o)=>
            {ask=q;admitted=a;settle=o;return hold.Task;});
            if(work.IsCompleted) throw new Exception("Capture should be held");
            Expect("Снятие блокировки: проверка…");
            ask!(); Expect("Снятие блокировки: подтвердите…");
            admitted!(); Expect("Снятие блокировки: ждём сервер…");
            settle!(outcome); Expect(outcome==PendingCellOutcome.Confirmed ? "Снятие блокировки: сверка…" : "");
            hold.SetResult(); ScopedEnterHarness.Wait(()=>work.IsCompletedSuccessfully,"owned lock progress retires");
            Expect(""); // even the receipt is not a replacement for the authoritative snapshot
        }
        using var lost = new CancellationTokenSource();
        var old = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? late=null;Action<PendingCellOutcome>? stale=null;
        var pending=h.Page.ShowContractLockProgressAsync(false,()=>!lost.IsCancellationRequested,lost.Token,(_,a,o)=>
        {late=a;stale=o;return old.Task;});
        Expect("Снятие блокировки: проверка…");
        using(var replacement=new EstimateOperationStatus(notice,()=>true))
        {
            replacement.Show("Другая операция");
            late!();stale!(PendingCellOutcome.Confirmed);lost.Cancel();
            Expect("Другая операция");
            old.SetResult();ScopedEnterHarness.Wait(()=>pending.IsCompletedSuccessfully,"late lock cleanup");
            Expect("Другая операция");
        }
        Expect("");
        var cancelled=h.Page.ShowContractLockProgressAsync(false,()=>true,CancellationToken.None,(_,_,_)=>Task.CompletedTask);
        if(!cancelled.IsCompletedSuccessfully)throw new Exception("Cancelled confirmation should not submit");
        Expect("");
        Console.WriteLine("PASS lock notice: visible before capture and after admission, confirmed/rejected/unknown, cancellation and superseded owner; no early unlock");
    }
}
