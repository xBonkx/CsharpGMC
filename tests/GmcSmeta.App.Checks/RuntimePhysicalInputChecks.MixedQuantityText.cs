using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App.Checks;

internal static partial class RuntimePhysicalInputChecks
{
    // Observe the actual reload lease in this test window's dispatcher. Never
    // manufacture a lease or call private admission; input is real routed WPF.
    private static int RunMaterialQuantityText(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState)
    {
        if(document!=30072 || Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES")
            throw new InvalidOperationException("Only the reviewed disposable document 30072 is supported.");
        const long a=71124,other=71125,control=71126;
        long b=Environment.GetEnvironmentVariable("GMC_INPUT_MATERIAL_QTY_TEXT_SAME_ROW")=="1"?a:other;
        var ids=new[]{a,other,control};
        int Fail(string reason){Console.WriteLine("MATERIAL_MIXED_BLOCKED "+reason);return 1;}
        ((RadioButton)page.FindName("MaterialsModeTab")).IsChecked=true;
        Program.PumpUntil(()=>idle()&&state("_materialsData") is CostMaterialsData,"mixed open Materials");
        var panel=(FrameworkElement)((Border)page.FindName("MaterialsPanel")).Child;
        var grid=(DataGrid)panel.FindName("MaterialsGrid");
        EstimateView.MaterialsRow? Row(long id)=>grid.Items.Cast<object>().OfType<EstimateView.MaterialsRow>().SingleOrDefault(r=>PhysicalId(r)==id);
        DataGridColumn? Col(string field)=>grid.Columns.SingleOrDefault(c=>!c.IsReadOnly&&c.Visibility==Visibility.Visible&&
            (RuntimeInputBurstChecks.NativeField("Materials",c.SortMemberPath)==field||RuntimeInputBurstChecks.NativeField("Materials",c.Header?.ToString()??"")==field));
        if(Row(a) is not {Source:{} sourceA,Parent:{} header} rowA || Row(b) is not {} rowB ||
            state("_materialsData") is not CostMaterialsData data || Col("qty") is not {} quantity || Col("name") is not {} name ||
            state("_scopedSession") is not Guid session)return Fail("mount_or_native");
        var before=ReadNative(connection,nonce,document,ids);
        if(before.Count!=3*NativeFields.Length || before[(a,"qty")] is not double old || before[(b,"name")] is not string)
            return Fail("incomplete_native");
        var first=new Sample(new(1,"qty",a,true)){Input=(old+1.25).ToString("R",CultureInfo.InvariantCulture)};
        var second=new Sample(new(2,"name",b,true)){Input="S01 material "+Guid.NewGuid().ToString("N")[..8]};
        var post=sourceA with {Qty=Money.FromDouble(old+1.25)};
        var counts=MaterialsTileTotals.CountBySystem(data.Positions.Select(p=>p.Id==a?post:p));
        if(!counts.BySystem.TryGetValue(sourceA.SystemId,out var g))return Fail("system_totals");
        var expected=MaterialsTileTotals.IncludeTransport(counts.Total,data.TransportAmount,data.TransportCost);
        var render=(EstimateView.MaterialsRow)typeof(EstimateView).GetMethod("MaterialsPositionRow",BindingFlags.Static|BindingFlags.NonPublic)!
            .Invoke(null,[post,"",null,null])!;
        bool MoneyExact()=>rowA.PendingAmountText==render.PendingAmountText && rowA.PendingPurchaseAmount==render.PendingPurchaseAmount &&
            header.PendingAmountText==Money.Format(g.Rev) &&
            (panel.FindName("MatTileRevValue") as TextBlock)?.Text==Money.Format(expected.Rev);
        grid.ScrollIntoView(rowA,quantity);grid.UpdateLayout();
        var dispatcher=grid.Dispatcher;
        object? lease=null;
        var frame=new DispatcherFrame();
        void Observe(object? _,DispatcherHookEventArgs e)
        {
            if(state("_inputReadback") is {} own){lease=own;frame.Continue=false;}
        }
        dispatcher.Hooks.OperationCompleted+=Observe;
        try
        {
            if(!Gesture(grid,rowA,quantity,first)||state("_scopedCellBurst") is null)return Fail("quantity_enter");
            var timeout=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(6)};
            timeout.Tick+=(_,_)=>frame.Continue=false;
            try{timeout.Start();Dispatcher.PushFrame(frame);}finally{timeout.Stop();}
        }
        finally{dispatcher.Hooks.OperationCompleted-=Observe;}
        if(lease is null || state("_scopedCellBurst") is not {} burst || !ReferenceEquals(state("_inputReadback"),lease) ||
            Member(burst,"Accepted") is not IList entries || entries.Count!=1 || state("_scopedQueue") is not {} queue ||
            Member(entries[0]!,"ConfirmedReceipt") is not SqlWriteReceipt qtyReceipt)return Fail("actual_ack_read_lease");
        bool beforeMoney=MoneyExact();
        bool typed=Gesture(grid,rowB,name,second);
        bool ordered=typed && ReferenceEquals(burst,state("_scopedCellBurst")) && ReferenceEquals(queue,state("_scopedQueue")) &&
            entries.Count==2 && ReferenceEquals(Member(burst,"SupersededOwnRead"),lease);
        bool immediateMoney=MoneyExact();
        Program.PumpUntil(()=>idle()||unsafeState(),"mixed quantity/text settle");
        var actual=ReadNative(connection,nonce,document,ids);
        bool native=actual.Count==before.Count && before.All(p=>actual.TryGetValue(p.Key,out var value) &&
            (p.Key==(a,"qty")?MatchesNative("qty",value,first.Input):p.Key==(b,"name")?Equals(value,second.Input):Equals(value,p.Value)));
        bool receipts=ordered && !unsafeState() && Journal(entries[0]!,a,"qty") && Journal(entries[1]!,b,"name") &&
            ReferenceEquals(Member(entries[0]!,"ConfirmedReceipt"),qtyReceipt);
        Console.WriteLine($"MATERIAL_MIXED_QTY_TEXT first={a} second={b} control={control} actual_owned_read={lease is not null} first_attempt={typed} same_fifo={ordered} money_before={beforeMoney} money_after={immediateMoney} native_and_control={native} own_receipts={receipts}");
        if(!receipts||!native)return 1;
        var last=Member(entries[1]!,"Command") as SqlWritePreparedCommand;
        if(last is null)return Fail("identity_command");
        foreach(bool undo in new[]{true,false})
        {
            string key=undo?"_scopedUndo":"_scopedRedo",buttonName=undo?"UndoButton":"RedoButton";
            var history=state(key) as IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>;
            if(history is null || !history.Any() || (undo && history.Last().Command.Intent.OperationId!=last.Intent.OperationId) ||
                page.FindName(buttonName) is not Button {IsEnabled:true} button)return Fail(buttonName+"_not_ready");
            int count=history.Count();button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>idle()&&state(key) is IEnumerable<(SqlWritePreparedCommand,SqlWriteExecutionResult)> h&&h.Count()==count-1,
                "mixed history "+buttonName);
            var observed=ReadNative(connection,nonce,document,ids);
            bool exact=observed.Count==actual.Count && actual.All(p=>observed.TryGetValue(p.Key,out var value) &&
                Equals(value,p.Key==(b,"name")&&undo?before[p.Key]:p.Value));
            Console.WriteLine($"MATERIAL_MIXED_HISTORY route={buttonName} all_native_exact={exact}");
            if(!exact||unsafeState())return 1;
        }
        return beforeMoney&&immediateMoney?0:1;

        bool Journal(object entry,long id,string field)
        {
            if(Member(entry,"Command") is not SqlWritePreparedCommand cmd || Member(entry,"ConfirmedReceipt") is not SqlWriteReceipt own ||
                Member(entry,"Completion") is not Task<ContractCellSaveQueue.Receipt>{IsCompletedSuccessfully:true} task ||
                task.Result.ScopedResult is not {} result || !ReferenceEquals(result.Receipt,own) ||
                !SqlWriteReceipt.IsConfirmed(session,cmd.Intent,result) ||
                !cmd.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,id,field)))return false;
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(connection,nonce);
            using var sql=new SqlCommand("SELECT request_hash,receipt_version,outcome,receipt FROM dbo.gmc_write_operations WHERE client_session_id=@session AND operation_id=@op",conn);
            sql.Parameters.AddWithValue("@session",session);sql.Parameters.AddWithValue("@op",cmd.Intent.OperationId);
            using var rd=sql.ExecuteReader();
            return rd.Read()&&rd.GetFieldValue<byte[]>(0).SequenceEqual(Convert.FromHexString(cmd.Intent.RequestFingerprint))&&
                rd.GetInt32(1)==SqlWriteReceiptCodec.Version&&rd.GetByte(2)==1&&
                SqlWriteReceiptCodec.Decode(rd.GetFieldValue<byte[]>(3),cmd.Intent).Changes.SequenceEqual(own.Changes)&&!rd.Read();
        }
    }
}
