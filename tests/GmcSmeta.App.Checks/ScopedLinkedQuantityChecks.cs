using System.Reflection;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// A real WPF editor and the production FIFO with a deterministic held SQL delegate.
// No database is opened. Its sealed native fixture is NOT evidence about any deployed KP.
internal static class ScopedLinkedQuantityChecks
{
    private const BindingFlags Flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    internal static void Run()
    {
        SuccessOrRefusal(null);SuccessOrRefusal(false);SuccessOrRefusal(true);
        SuccessOrRefusal(null,text:true);SuccessOrRefusal(false,text:true);SuccessOrRefusal(true,text:true);
    }

    private static void WaitBounded(Func<bool> done,string operation)
    {
        var watch=System.Diagnostics.Stopwatch.StartNew();
        ScopedEnterHarness.Wait(()=>done()||watch.ElapsedMilliseconds>8000,operation);
        if(!done())throw new TimeoutException("LINKED_QTY_HELD "+operation);
    }

    private static void Step(string phase)
    {
        Console.WriteLine("LINKED_QTY_PHASE "+phase);Console.Out.Flush();
    }

    private static void SuccessOrRefusal(bool? unknown,bool text=false)
    {
        static void Need(bool b,string detail){if(!b)throw new InvalidOperationException("LINKED_QTY_HELD "+detail);}
        static SqlWriteValue V(object? v)=>SqlWriteValue.From(v);
        var heading=new EstimateRow(RowKind.System,0,0,0,false,"","System","",0,0,40,null,false,""){SystemId=8};
        EstimateRow Root(int id,int sort,decimal qty=2m)=>new EstimateRow(RowKind.Position,1,sort,id,false,sort.ToString(),"Material "+id,"m",qty,10,qty*10,null,false,"")
            {SystemId=8,Formulas="{}"}.CaptureNativeSaleInputs(Totals.NativeClientValues.Read((double)qty,10d,null));
        var a=Root(31,1);var b=Root(42,2);var third=Root(53,3,0);
        var doc=new EstimateDocument(12,"KP","KP","","","",0m,true,false,"",1,3,[heading,a,b,third],[a,b,third],
            new(12,"kp","",0,40,0,40,40,0,3)){MoneyFromStages=true,RoundRows=true,SmrMode="sum",Statistics=new(40,0,0)};
        Step($"construct fixture scenario={unknown?.ToString()??"success"}");
        using var h=new ScopedEnterHarness(doc,new DocRow(12,14,"kp","KP","KP","","","",false,40,0,40,3){CompanyId=8});
        Step("fixture ready");
        try
        {
        var owner=new SqlSectionIdentity(12,14,h.Cursor.ProtocolEpoch,"","kp",8,null,null,"",null,null,null,false,true);
        var roots=new[]{a,b,third};
        var tree=new SqlEstimateIdentityOriginal(h.Nonce,owner,roots.Select(r=>new SqlEstimateIdentityOriginal.Row(r.Id,8,null,null,false,
            V(r.Name),V(r.Unit),V(19L),V((double)r.Qty),V(null),V(null),V("{}")))){EstimateCells=true};
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Contract(long id,string field,object value)=>cells[new(SqlWriteEntity.Contract,id,field)]=V(value);
        Contract(12,"smr_mode","sum");Contract(40,"stage_of",12L);Contract(40,"object_id",14L);Contract(40,"kind","kp");Contract(40,"locked",true);Contract(40,"stage_rest",false);Contract(40,"stage_sum",17d);
        foreach(var r in roots){cells[new(SqlWriteEntity.Position,r.Id,"qty")]=V((double)r.Qty);cells[new(SqlWriteEntity.Position,r.Id,"price")]=V(10d);}
        var financial=new SqlFinancialGraphOriginal(h.Nonce,owner,new(12,cells)){EstimateCells=true};
        // Reflection deliberately keeps this synthetic snapshot out of production admission.
        var make=typeof(SqlEstimateIdentityCommand.LinkedQuantitySeries).GetConstructors(Flags).Single();
        var series=(SqlEstimateIdentityCommand.LinkedQuantitySeries)make.Invoke([tree,financial,doc,h.Cursor,40L,17d,roots.ToDictionary(r=>(long)r.Id)]);
        object NewNested(string type,object?[] args)=>Activator.CreateInstance(typeof(EstimateView).GetNestedType(type,BindingFlags.NonPublic)!,Flags,null,args,null)!;
        var basis=NewNested("ScopedFinancialBasis",[h.Cursor,financial]);
        basis.GetType().GetProperty("LinkedQuantities",Flags)!.SetValue(basis,series);
        h.Set("_scopedEstimateFinancial",basis);h.Set("_scopedIdentityCursor",h.Cursor);h.Set("_scopedEstimateIdentity",tree);h.Set("_scopedStructureIdentity",owner);
        h.Set("_scopedCells",NewNested("ScopedCells",[new Dictionary<long,SqlNoteWriteBaseline>(),new Dictionary<(long,string),SqlScopedNumericCell>(),new Dictionary<(long,string),SqlNoteWriteBaseline>()]));
        var grid=(DataGrid)h.Page.FindName("EstimateGrid");
        if (text)
        {
            ScopedLinkedTextHeldChecks.Check(h,grid,doc,tree,unknown);
            return;
        }
        var column=grid.Columns.Single(c=>c.SortMemberPath=="qty");
        var A=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==31);var B=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==42);
        var C=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.Id==53);
        h.Window.Activate();
        if(unknown is null)
        {
            // Even an equal native identity object is a different opening. Replace it
            // once during owner admission and once after the tentative overlay.
            var replacement=new SqlEstimateIdentityOriginal(h.Nonce,owner,tree.Rows.Values){EstimateCells=true};
            var submit=typeof(EstimateView).GetMethod("TrySubmitLinkedQuantity",Flags)!;
            foreach(int replaceOn in new[]{1,2})
            {
                int calls=0;
                Func<bool> reenter=()=>{if(++calls==replaceOn)h.Set("_scopedEstimateIdentity",replacement);return true;};
                object?[] args=[A,"3",reenter,false];
                try
                {
                    Need(submit.Invoke(h.Page,args) is true && args[3] is false && calls==replaceOn &&
                        h.Get("_scopedCellBurst") is null && h.Submitted.Length==0 && A.DisplayAmount==a.Amount,
                        "an equal-looking replacement retained the checked input or its overlay");
                }
                finally{h.Set("_scopedEstimateIdentity",tree);}
            }
        }
        TextBox Edit(EditableEstimateRow row)=>ScopedEnterHarness.Begin(grid,row,column)??throw new InvalidOperationException("Missing linked quantity WPF editor "+row.Id);
        Step("editor A");
        Edit(A).Text="3";ScopedEnterHarness.Enter(grid);
        Step("first Enter");
        WaitBounded(()=>h.Submitted.Length==1 || h.Get("_serverConflict") is true,"first actual linked quantity is held");
        Need(h.Submitted.Length==1,"first command failed preparation");
        Need(A.DisplayAmount==30 && A.PreviewQtyText==EstimateVisualPolicy.Quantity(3),"first physical root postimage missing");
        h.Set("_serverConflict",true);Need(ScopedEnterHarness.Begin(grid,B,column) is null,"peer conflict admitted B");h.Set("_serverConflict",false);
        h.Set("_estimate",doc with{Locked=true});Need(ScopedEnterHarness.Begin(grid,B,column) is null,"signed replacement admitted B");h.Set("_estimate",doc);
        Step("editor B");
        Edit(B).Text="5";ScopedEnterHarness.Enter(grid);
        Step("second Enter");
        Need(h.Submitted.Length==1 && A.DisplayAmount==30 && B.DisplayAmount==50 &&
            B.PreviewQtyText==EstimateVisualPolicy.Quantity(5),"next distinct root waited or lost its native row");
        if(unknown.HasValue)
        {
            Step("injected definitive/unknown refusal");
            h.RejectNext(unknown.Value);
            WaitBounded(()=>h.Get("_scopedWritePending") is false,"definitive/unknown failure drained");
            Need(h.Submitted.Length==1 && h.Get("_serverConflict") is true &&
                h.Get("_scopedUndo") is System.Collections.IList {Count:0},"tail replay or invented inverse after failure");
            Step("refusal assertions passed");
            return;
        }
        Step("waiting canonical projection");
        var section=grid.Items.OfType<EditableEstimateRow>().Single(r=>r.IsSystem);
        string materials()=>((TextBlock)h.Page.FindName("MaterialsText")).Text;
        string total()=>((TextBlock)h.Page.FindName("TotalText")).Text;
        string expectedAmount=EstimateVisualPolicy.AmountText(80m);
        bool projected()=>materials()==expectedAmount && total()==expectedAmount && section.DisplayAmountText==expectedAmount &&
            section.OwnsSectionAmountPreview(80m);
        try{WaitBounded(projected,"canonical linked parent/footer before SQL ACK");}
        catch
        {
            Console.Error.WriteLine($"LINKED_QTY_HELD materials={materials()} total={total()} section={section.DisplayAmountText} root_mode={h.Get("_rootSaleMode")} unknown={h.Get("_cellMoneyUnknown")} root_published={h.Get("_rootSalePublished")}");
            throw;
        }
        Step("canonical visible projection confirmed");
        Need(h.Submitted.Length==1 && cells[new(SqlWriteEntity.Contract,40,"stage_sum")].Equals(V(17d)), "fixed stage amount/writer changed");
        Step("ACK A");
        h.AckLinkedQuantity(19);WaitBounded(()=>h.Submitted.Length==2 || h.Get("_serverConflict") is true,"second ordered queue ticket");
        Need(h.Submitted.Length==2,"second ticket refused");
        Step("ACK B");
        h.AckLinkedQuantity(19);ScopedEnterHarness.AwaitSettledReceiptFence(h.Page);
        Step("confirmed receipt fence (no supersession lease)");
        var history=(List<(SqlWritePreparedCommand Command,SqlWriteExecutionResult Result)>)h.Get("_scopedUndo")!;
        Need(history.Count==2 && history.Select(x=>x.Command.Intent.OperationId).SequenceEqual(h.Submitted.Select(x=>x.Intent.OperationId)) &&
            h.Submitted.Select(x=>x.Intent.OperationId).Distinct().Count()==2,"distinct own receipts not recorded in order");
        // This is the actual production capture passed to ReadOwnedEstimateSnapshotAsync.
        // HoldConfirmedReadback tests a DIFFERENT feature: a supersedable read lease.
        // Linked quantities intentionally must wait for the full targeted terminal ACK.
        object? Capture()=>typeof(EstimateView).GetMethod("CaptureCellReadback",Flags)!.Invoke(h.Page,null);
        bool OwnFrozenRead()
        {
            var captured=Capture();
            return captured is not null &&
                ReferenceEquals(captured.GetType().GetProperty("Document",Flags)!.GetValue(captured),doc) &&
                ReferenceEquals(captured.GetType().GetProperty("Cells",Flags)!.GetValue(captured),h.Get("_scopedCells")) &&
                captured.GetType().GetProperty("Journal",Flags)!.GetValue(captured) is null &&
                captured.GetType().GetProperty("Writes",Flags)!.GetValue(captured) is (ISqlWriteAdapter Adapter,SqlWriteReceipt Receipt)[] writes &&
                writes.Length==2 && writes.Select((w,i)=>ReferenceEquals(w.Adapter,history[i].Command.Adapter)&&
                    ReferenceEquals(w.Receipt,history[i].Result.Receipt)).All(exact=>exact) &&
                h.Get("_scopedCellReadbacks") is System.Collections.IDictionary {Count:2};
        }
        Need(OwnFrozenRead(),"the production reader did not capture both native receipts in exact FIFO order");
        Need(series.CanReserve(tree,financial,doc,h.Cursor,third) && series.TryLiteral(tree,financial,doc,h.Cursor,third,"1",out _),
            "third root is not an independent candidate");
        Need(h.Get("_inputReadback") is null && h.Get("_saveAwaitingReadback") is true &&
            ScopedEnterHarness.Begin(grid,C,column) is null && h.Submitted.Length==2 && OwnFrozenRead() &&
            h.Get("_inputReadback") is null && h.Get("_saveAwaitingReadback") is true,
            "a further input superseded the terminal reader without authorization");
        Step("two exact frozen own receipts; third root safely gated during final readback");
        foreach(var (cmd,result) in history)
        {
            var writer=(SqlEstimateIdentityCommand)cmd.Adapter;var receipt=result.Receipt!;
            Need(series.OwnReceipt(writer,receipt,h.Session,tree) is not null && receipt.Changes.All(c=>c.Target.Entity==SqlWriteEntity.Position),
                "stage changed or unverified receipt");
            var inverse=writer.CreateInverse(h.Session,result,Guid.NewGuid());
            Need(inverse.IsLinkedIndependentQuantity && inverse.Intent.Changes.All(c=>receipt.Changes.Any(d=>c.Target==d.Target&&c.Expected.Equals(d.After)&&c.Desired.Equals(d.Before))) &&
                inverse.Intent.Expectations.Any(e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,40,"stage_sum")&&e.Expected.Equals(V(17d))),"own inverse lost fixed-stage witness");
        }
        Console.WriteLine("LINKED_QTY_HELD_OFFLINE independent=2 receipts=2 own_inverses=2 parent_materials=80 fixed_stage_sum=17 SQL=controlled exact_receipt_fence=true supersede=false");
        Console.Out.Flush();
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);Console.Error.Flush();throw;
        }
        finally
        {
            Step("fixture cleanup");
            h.FinishLinkedQuantityFixture();
            Step("fixture guards released");
        }
    }
}
