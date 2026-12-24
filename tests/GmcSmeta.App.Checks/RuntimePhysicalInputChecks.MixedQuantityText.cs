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
    // Real held acknowledged reader, real routed edits, independent native
    // fields and two own inverse/redo tickets. Only reviewed disposable KP.
    private static int RunMixedIdentityMatrix(EstimateView page,string connection,string nonce,int document,
        Func<string,object?> state,Func<bool> idle,Func<bool> unsafeState,string tab)
    {
        if(document!=30072 || Environment.GetEnvironmentVariable("GMC_INPUT_DISPOSABLE_COPY")!="YES" || tab is not ("Estimate" or "Materials" or "Summary"))
            throw new InvalidOperationException("Only the reviewed disposable document 30072 is supported.");
        string number=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_NUMBER")??"qty";
        string text=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_TEXT")??"name";
        bool reverse=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_REVERSE")=="1";
        bool same=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_SAME_ROW")=="1";
        bool formula=Environment.GetEnvironmentVariable("GMC_INPUT_MIXED_FORMULA")=="1";
        bool note=text=="note"&&tab=="Estimate" || text=="cost_note"&&tab=="Materials";
        if(number is not ("qty" or "price" or "purchase_price") || !note&&text is not ("name" or "unit") || !reverse&&tab=="Estimate"&&number=="purchase_price")
            throw new InvalidOperationException("Only native literal roots in the proven mixed directions.");
        long a=71124,b=same?a:71125;long control=71126;
        long[] ids=[71124,71125,control];
        int Fail(string reason){Console.WriteLine("MIXED_IDENTITY_BLOCKED "+tab+" "+reason);return 1;}
        ((RadioButton)page.FindName(tab+"ModeTab")).IsChecked=true;
        Program.PumpUntil(()=>idle()&&(tab=="Estimate" || (tab=="Materials"?state("_materialsData"):state("_costSummaryData")) is not null),"mixed identity open "+tab);
        if(tab=="Estimate" && number=="purchase_price" && page.FindName("PurchaseToggle") is CheckBox purchase && purchase.IsEnabled)purchase.IsChecked=true;
        var grid=tab=="Estimate"?(DataGrid)page.FindName("EstimateGrid"):
            (DataGrid)((FrameworkElement)((Border)page.FindName(tab+"Panel")).Child).FindName(tab+"Grid");
        object Row(long id)=>grid.Items.Cast<object>().Single(r=>PhysicalId(r)==id);
        DataGridColumn Col(string f)=>grid.Columns.Single(c=>!c.IsReadOnly&&c.Visibility==Visibility.Visible&&
            (RuntimeInputBurstChecks.NativeField(tab,c.SortMemberPath)==f||RuntimeInputBurstChecks.NativeField(tab,c.Header?.ToString()??"")==f));
        var before=ReadNative(connection,nonce,document,ids,includeNotes:note);
        if(before.Count!=ids.Length*(NativeFields.Length+(note?2:0)) || state("_scopedSession") is not Guid session)return Fail("native owner");
        var scalar=new Sample(new(1,number,a,true)){Input=InputFor(new(1,number,a,true),before[(a,number)],"mixed")};
        if(formula)scalar.Input="="+scalar.Input+"+0";
        var label=new Sample(new(2,text,b,true)){Input=InputFor(new(2,text,b,true),before[(b,text)],Guid.NewGuid().ToString("N")[..8])};
        var first=reverse?label:scalar;var second=reverse?scalar:label;
        var nativeNumber=(double)NumberText.Parse(scalar.Input)!.Value;
        var rowA=Row(a);var rowB=Row(b);
        string[] wanted=rowA switch
        {
            EditableEstimateRow kp=>[EstimateVisualPolicy.AmountText(Money.Amount(number=="qty"?Money.FromDouble(nativeNumber):kp.Source.Qty,
                number=="price"?Money.FromDouble(nativeNumber):kp.Source.Price))],
            EstimateView.MaterialsRow {Source:{} source}=>MaterialPaint((EstimateView.MaterialsRow)typeof(EstimateView)
                .GetMethod("MaterialsPositionRow",BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,
                    [number=="qty"?source with {Qty=Money.FromDouble(nativeNumber)}:number=="price"?source with {Price=Money.FromDouble(nativeNumber)}:
                    source with {Plan=Money.FromDouble(nativeNumber)},"",null,null])!),
            EstimateView.SummaryRow when state("_costSummaryData") is CostSummaryData data=>ExpectedSummary(data),
            _=>[]
        };
        string[] ExpectedSummary(CostSummaryData data)
        {
            var delta=new SqlWriteChange(new(SqlWriteEntity.Position,a,number),SqlWriteValue.From(before[(a,number)]),SqlWriteValue.From(nativeNumber));
            var result=SqlServerCostSummary.PreparedMoneyRows(data,[a],[delta]).GetValueOrDefault(a);
            return result is null?[]:[SumText(result.MCost),SumText(result.MSell),SumText(result.MCost+result.WCost),
                SumText(result.MSell+result.WSell),SummaryMoneyDisplay.Margin(result.MCost,result.MSell).Text];
        }
        string[] Paint()=>rowA switch
        {
            EditableEstimateRow kp=>[kp.DisplayAmountText],EstimateView.MaterialsRow material=>MaterialPaint(material),
            EstimateView.SummaryRow summary=>SummaryPaint(summary),_=>[]
        };
        (SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)[] History()=>
            ((IEnumerable<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)state("_scopedUndo")!).ToArray();
        int count=History().Length;
        if(!Gesture(grid,reverse?rowB:rowA,Col(first.Slot.Field),first))return Fail("first editor");
        var (read,reload)=ScopedEnterHarness.HoldConfirmedReadback(page);
        var fifo=state("_scopedCellBurst");var queue=state("_scopedQueue");
        if(History().Length!=count+1 || fifo is null || queue is null)return Fail("first receipt");
        if(!Gesture(grid,reverse?rowA:rowB,Col(second.Slot.Field),second) || !read.IsCancellationRequested ||
            !ReferenceEquals(fifo,state("_scopedCellBurst")) || !ReferenceEquals(queue,state("_scopedQueue")) || Member(fifo,"Accepted") is not IList entries || entries.Count!=2)
            return Fail("second editor/FIFO");
        bool money=wanted.Length>0&&Paint().SequenceEqual(wanted);
        Program.PumpUntil(()=>reload.IsCompleted,"obsolete mixed identity read");reload.GetAwaiter().GetResult();
        Program.PumpUntil(()=>idle()||unsafeState(),"mixed identity terminal");
        var after=ReadNative(connection,nonce,document,ids,includeNotes:note);
        var rawMap=SqlWriteValue.From(before[(a,"formulas")]);
        var beforeKey=SqlFormulaKeyEvidence.Read(rawMap,number);var afterKey=SqlFormulaKeyEvidence.FromInput(number,scalar.Input);
        var expectedMap=SqlFormulaKeyEvidence.Patch(rawMap,number,beforeKey,afterKey);
        // The existing logical-key inverse intentionally preserves unrelated
        // current tokens, not the formatting of the original JSON container.
        var undoMap=SqlFormulaKeyEvidence.Patch(expectedMap,number,afterKey,beforeKey);
        bool Native(IReadOnlyCollection<Sample> changes,Dictionary<(long Id,string Field),object?> observed)=>
            observed.Count==before.Count && before.All(p=>observed.TryGetValue(p.Key,out var value) &&
                (p.Key==(a,"formulas")?(changes.Contains(scalar)?expectedMap:undoMap).MatchesNative(value):
                    changes.SingleOrDefault(sample=>p.Key==(sample.Slot.Id,sample.Slot.Field)) is {} changed?
                        MatchesNative(changed.Slot.Field,value,ReferenceEquals(changed,scalar)?nativeNumber.ToString("R",CultureInfo.InvariantCulture):changed.Input):Equals(value,p.Value)));
        bool receipts=!unsafeState()&&History().Length==count+2&&History().Skip(count).Zip(new[]{first,second}).All(pair=>
            SqlWriteReceipt.IsConfirmed(session,pair.First.Command.Intent,pair.First.Result)&&pair.First.Command.Intent.Changes.Any(c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,pair.Second.Slot.Id,pair.Second.Slot.Field)));
        if(!receipts || !Native([first,second],after) || !money)return Fail("money/receipts/native");
        foreach(var (undo,expected) in new (bool,Sample[])[]{(true,[first]),(true,[]),(false,[first]),(false,[first,second])})
        {
            if(page.FindName(undo?"UndoButton":"RedoButton") is not Button {IsEnabled:true} button)return Fail("history unavailable");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(()=>idle()||unsafeState(),"mixed identity history");
            if(unsafeState()||!Native(expected,ReadNative(connection,nonce,document,ids,includeNotes:note)))return Fail("history native");
        }
        Console.WriteLine($"PASS MIXED_IDENTITY {tab} {number}/{text} reverse={reverse} same={same} formula={formula} two exact receipts+four history; immediate row money and control exact");
        return 0;
    }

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
