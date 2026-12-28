using GmcSmeta.Core.Db;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementReviewedBulkScalarTests
{
    private static SqlProcurementFieldOriginal Original(Guid epoch, long id, SqlProcurementField field)
    {
        var native = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(native, value);
        Set(nameof(native.Schema32Fixture), true);
        Set(nameof(native.ProtocolEpoch), epoch);
        Set(nameof(native.PositionId), id);
        Set(nameof(native.ContractId), 17L);
        Set(nameof(native.ObjectId), 18L);
        Set(nameof(native.SystemId), 19L);
        foreach (var column in new[] { nameof(native.Name), nameof(native.Unit), nameof(native.Form), nameof(native.CatalogId) })
            Set(column, SqlWriteValue.From(null));
        return field == SqlProcurementField.Stage
            ? new(native, 10000 + id, field, SqlWriteValue.From(id == 1 ? "ordered" : "invoice"), SqlWriteValue.From("buy"))
            : new(native, 10000 + id, field, SqlWriteValue.From(id == 1 ? null : new DateTime(2026, 12, 24)), null);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("disjoint")]
    [InlineData("overlap")]
    [InlineData("workshop")]
    [InlineData("stock")]
    [InlineData("part_stock")]
    [InlineData("issued")]
    [InlineData("part_issued")]
    [InlineData("none")]
    [InlineData("third-field")]
    [InlineData("linked")]
    [InlineData("no-id")]
    [InlineData("existing-stage")]
    [InlineData("existing-invoice")]
    [InlineData("whitespace-invoice")]
    [InlineData("source-drift")]
    public void PairedStageAndInvoiceUseOneExactReceiptAndOwnHistoryOrRefuseWholeSheet(string shape)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();var operation=Guid.NewGuid();var group=Guid.NewGuid();
        var proposed=shape is "stock" or "part_stock" or "issued" or "part_issued" or "none" ? shape :
            shape=="workshop" ? "shop_queued" : "invoice";
        var target=new SqlServerProcurement.SheetCandidate(1,"System","A","ea",1,false,null,"","","","",
            null,null,"","") {NativeSource="buy"};
        var other=target with {Id=2,Name="B",Stage="paid"};
        var peer=target with {Id=3,Name="Peer",InvoiceRef="retained",Stage="ordered",Note="manual"};
        var row=new SqlServerProcurement.SheetRow(1,"System","A","ea",1,"",proposed,"",
            shape=="disjoint" ? "" : "INV-A",null,null,"","");
        var rowB=row with {PositionId=2,Name="B",Stage="",InvoiceRef=shape is "same" or "workshop" ? "" : "INV-B"};
        var rowPeer=row with {PositionId=3,Name="Peer",Stage=peer.Stage,InvoiceRef=peer.InvoiceRef,Note=peer.Note};
        if(shape=="third-field") row=row with {Note="extra"};
        if(shape=="linked") target=target with {Linked=true};
        if(shape=="no-id") rowB=rowB with {PositionId=null};
        if(shape=="existing-stage") target=target with {Stage="paid"};
        if(shape=="existing-invoice") target=target with {InvoiceRef="manual"};
        if(shape=="whitespace-invoice") target=target with {InvoiceRef="  "};
        if(shape=="source-drift") target=target with {NativeSource=null};
        var rows=new[]{row,rowB,rowPeer};var targets=new[]{target,other,peer};
        var plan=new SqlServerProcurement.OwnedSheetPlan(17,null!,rows,SqlServerProcurement.PlanSheet(rows,targets,false),
            targets,[],new string('A',64));
        if(shape is not ("same" or "disjoint" or "overlap" or "workshop"))
        {
            Assert.Throws<SqlWriteDependencyException>(()=>SqlServerProcurement.ReviewPairedInvoice(plan,SqlProcurementField.Stage));
            return;
        }
        Assert.Equal(SqlProcurementField.Stage,SqlServerProcurement.ClassifyOwnedSheetFill(plan));
        var (stages,invoices)=SqlServerProcurement.ReviewPairedInvoice(plan,SqlProcurementField.Stage)!.Value;
        Assert.Equal(proposed,stages[1]);Assert.Single(stages);
        var invoiceIds=shape switch {"disjoint"=>new long[]{2},"overlap"=>new long[]{1,2},_=>new long[]{1}};
        Assert.Equal(invoiceIds,invoices.Keys);
        Assert.DoesNotContain(3L,stages.Keys.Concat(invoices.Keys));
        SqlProcurementFieldCommand Part(SqlProcurementField field,IReadOnlyDictionary<long,string> inputs)
        {
            var originals=inputs.Keys.Select(id=>new SqlProcurementFieldOriginal(
                Original(epoch,id,SqlProcurementField.Stage).Identity,10000+id,field,SqlWriteValue.From(""),
                field==SqlProcurementField.Stage ? SqlWriteValue.From("buy") : null));
            return SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,originals,operation,session,inputs,default,group);
        }
        var cmd=new SqlServerProcurement.OwnedSheetInvoiceWrite(nonce,plan,
            Part(SqlProcurementField.Stage,stages),stages,Part(SqlProcurementField.InvoiceRef,invoices));
        Assert.True(cmd.HasPairedInvoice);
        Assert.Equal(group,cmd.Intent.AtomicGroupId);
        Assert.Equal(invoiceIds.Append(1L).Distinct().Order(),cmd.PositionIds.Order());
        Assert.Equal(invoiceIds.Select(id=>(10000+id,"invoice_ref")).Append((10001L,"stage")).Append((10001L,"source")).Order(),
            cmd.Intent.Changes.Select(c=>(c.Target.Id,c.Target.Field)).Order());
        Assert.Equal(shape=="workshop" ? "shop" : "buy",cmd.Intent.Changes.Single(c=>c.Target.Field=="source").Desired.Value);
        static SqlWriteExecutionResult Confirm(SqlWriteIntent i)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(i,i.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var ack=Confirm(cmd.Intent);
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Equal(1+invoiceIds.Length,cmd.AdvanceConfirmed(session,ack).Count);
        var undo=cmd.CreateInverse(session,ack,Guid.NewGuid());
        var redo=undo.CreateInverse(session,Confirm(undo.Intent),Guid.NewGuid());
        foreach(var step in new[]{cmd,undo,redo}) Assert.NotNull(SqlWriteExecutor.Prepare(step.Intent,step));
        Assert.All(undo.Intent.Changes,c=>Assert.Equal(c.Target.Field=="source" ? "buy" : "",c.Desired.Value));
        Assert.Equal(cmd.Intent.Changes,redo.Intent.Changes.ToArray());
    }

    [Theory]
    [InlineData("same-rows")]
    [InlineData("disjoint")]
    [InlineData("overlap")]
    [InlineData("existing-untouched")]
    [InlineData("another-field")]
    [InlineData("conflicting-order")]
    [InlineData("conflicting-invoice")]
    [InlineData("no-id")]
    [InlineData("linked")]
    [InlineData("due-same-rows")]
    [InlineData("due-disjoint")]
    [InlineData("due-overlap")]
    [InlineData("due-existing-untouched")]
    [InlineData("due-another-field")]
    [InlineData("due-conflicting-date")]
    [InlineData("due-conflicting-invoice")]
    [InlineData("due-no-id")]
    [InlineData("due-linked")]
    public void PairedSheetNeedsExactFieldTargetsAndOneConfirmedUndo(string shape)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var op=Guid.NewGuid(); var group=Guid.NewGuid();
        var isDue=shape.StartsWith("due-",StringComparison.Ordinal);
        if(isDue) shape=shape[4..];
        var primary=isDue ? SqlProcurementField.DueDate : SqlProcurementField.OrderRef;
        var proposedDue=new DateTime(2026,12,24,17,30,0);
        var target=new SqlServerProcurement.SheetCandidate(1,"С","А","шт",1,shape=="linked",null,"","ordered",
            shape=="conflicting-order" ? "ручной" : "",shape is "conflicting-invoice" or "existing-untouched" ? "счёт вручную" : "",
            null,shape=="conflicting-date" ? proposedDue.AddDays(-1).Date : null,"","") { NativeSource="buy" };
        var row=new SqlServerProcurement.SheetRow(1,"С","А","шт",1,"","",isDue ? "" : "Z-10",
            shape is "disjoint" or "existing-untouched" ? "" : "IN-20",null,isDue ? proposedDue : null,"",shape=="another-field" ? "новое" : "");
        var other=row with { PositionId=shape=="no-id" ? null : 2,Name="Б",OrderRef="",DueDate=null,
            InvoiceRef=shape is "disjoint" or "overlap" or "existing-untouched" ? "IN-30" : "" };
        var targets=new[]{target,target with { Id=2,Name="Б",Linked=false,OrderRef=shape=="existing-untouched" ? "заказ вручную" : "",
            InvoiceRef="",DueDate=isDue && shape=="existing-untouched" ? proposedDue.AddDays(1).Date : null }};
        var rows=new[]{row,other};
        var plan=new SqlServerProcurement.OwnedSheetPlan(17,null!,rows,SqlServerProcurement.PlanSheet(rows,targets,false),
            targets,[],new string('A',64));
        if(shape=="conflicting-invoice")
        {
            // No invoice is fillable: the combined reviewer declines this route.
            // The real single-field fallback must still reject the unprojected conflict.
            Assert.Contains(plan.Decisions, decision=>decision.State=="BLOCKED");
            Assert.Null(SqlServerProcurement.ReviewPairedInvoice(plan,primary));
            Assert.Throws<SqlWriteDependencyException>(()=>
                SqlServerProcurement.RequireOwnedSheetFillInputs(plan,primary));
            return;
        }
        if(shape=="conflicting-date")
        {
            // With an already-set different date the classifier tries invoice,
            // but its unprojected review must refuse the whole workbook.
            Assert.Equal(SqlProcurementField.InvoiceRef,SqlServerProcurement.ClassifyOwnedSheetFill(plan));
            Assert.Throws<SqlWriteDependencyException>(()=>
                SqlServerProcurement.RequireOwnedSheetFillInputs(plan,SqlProcurementField.InvoiceRef));
            return;
        }
        if(shape is not ("same-rows" or "disjoint" or "overlap" or "existing-untouched"))
        {
            Assert.Throws<SqlWriteDependencyException>(()=>SqlServerProcurement.ReviewPairedInvoice(plan,primary));
            return;
        }
        var (primaryInputs,invoices)=SqlServerProcurement.ReviewPairedInvoice(plan,primary)!.Value;
        Assert.Equal(isDue ? "24.12.2026" : "Z-10",Assert.Single(primaryInputs).Value);
        var invoiceIds=shape switch { "same-rows" => new long[]{1}, "overlap" => new long[]{1,2}, _ => new long[]{2} };
        Assert.Equal(invoiceIds,invoices.Keys);
        Assert.All(invoices,entry=>Assert.Equal(entry.Key==1 ? "IN-20" : "IN-30",entry.Value));
        SqlProcurementFieldCommand Part(SqlProcurementField field,IReadOnlyDictionary<long,string> inputs)
        {
            var originals=inputs.Keys.Select(id=>new SqlProcurementFieldOriginal(
                Original(epoch,id,SqlProcurementField.DueDate).Identity,10000+id,field,SqlWriteValue.From(field==SqlProcurementField.DueDate ? null : ""),
                field==SqlProcurementField.OrderRef ? SqlWriteValue.From("ordered") : null));
            return SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,originals,op,session,inputs,default,group,
                preserveSheetOrderStage:field==SqlProcurementField.OrderRef);
        }
        var cmd=new SqlServerProcurement.OwnedSheetInvoiceWrite(nonce,plan,Part(primary,primaryInputs),primaryInputs,
            Part(SqlProcurementField.InvoiceRef,invoices));
        static SqlWriteExecutionResult Confirm(SqlWriteIntent i)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(i,i.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.Equal(invoiceIds.Append(1L).Distinct().Order(),cmd.PositionIds.Order());
        var expected=invoiceIds.Select(id=>(10000+id,"invoice_ref"))
            .Append((10001L,isDue ? "due_date" : "order_ref"));
        if(!isDue) expected=expected.Append((10001L,"stage"));
        else Assert.Equal(proposedDue.Date,cmd.Intent.Changes.Single(c=>c.Target.Field=="due_date").Desired.Value);
        Assert.Equal(expected.Order(),cmd.Intent.Changes.Select(c=>(c.Target.Id,c.Target.Field)).Order());
        var ack=Confirm(cmd.Intent);
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Equal(1+invoiceIds.Length,cmd.AdvanceConfirmed(session,ack).Count);
        var undo=cmd.CreateInverse(session,ack,Guid.NewGuid());
        var redo=undo.CreateInverse(session,Confirm(undo.Intent),Guid.NewGuid());
        Assert.All(undo.Intent.Changes,c=>Assert.Equal(c.Target.Field=="due_date" ? null : c.Target.Field=="stage" ? "ordered" : "",c.Desired.Value));
        Assert.Equal(cmd.Intent.Changes,redo.Intent.Changes.ToArray());
    }

    [Theory]
    [InlineData("same-rows")]
    [InlineData("disjoint")]
    [InlineData("another-field")]
    [InlineData("linked")]
    [InlineData("manual-value")]
    [InlineData("replacement-same-rows")]
    [InlineData("replacement-disjoint")]
    [InlineData("replacement-another-field")]
    [InlineData("replacement-linked")]
    [InlineData("replacement-manual-value")]
    public void PairedSheetTextAndInvoiceKeepExactReferencesAndOwnUndo(string scenario)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var replacement=scenario.StartsWith("replacement-",StringComparison.Ordinal);
        if(replacement) scenario=scenario["replacement-".Length..];
        var field=replacement ? SqlProcurementField.Replacement : SqlProcurementField.Note;
        var column=SqlProcurementFieldPolicy.Column(field);
        const string value="Новая строка\r\nК заявке";
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var op=Guid.NewGuid(); var group=Guid.NewGuid();
        var beforeText=scenario=="disjoint" ? " \t " : scenario=="manual-value" ? "Ручная запись" : "";
        var rows=new[]{
            new SqlServerProcurement.SheetRow(1,"С","А","шт",1,"","","",scenario=="disjoint" ? "" : "INV-1",
                null,null,replacement ? value : scenario=="another-field" ? "Новая замена" : "",
                replacement ? scenario=="another-field" ? "Новое примечание" : "" : value),
            new SqlServerProcurement.SheetRow(2,"С","Б","шт",1,"","","",scenario=="disjoint" ? "INV-2" : "",
                null,null,"","")
        };
        var targets=new[]{
            new SqlServerProcurement.SheetCandidate(1,"С","А","шт",1,scenario=="linked",null,"","ordered",
                "Ручной заказ",scenario=="disjoint" ? "Ручной счёт" : "",null,null,
                replacement ? beforeText : "",replacement ? "" : beforeText) { NativeSource="buy" },
            new SqlServerProcurement.SheetCandidate(2,"С","Б","шт",1,false,null,"","ordered",
                "","",null,null,"Другая ручная замена","Другое ручное примечание") { NativeSource="buy" }
        };
        var plan=new SqlServerProcurement.OwnedSheetPlan(17,null!,rows,SqlServerProcurement.PlanSheet(rows,targets,false),
            targets,[],new string('A',64));
        if(scenario is not ("same-rows" or "disjoint"))
        {
            var classified=SqlServerProcurement.ClassifyOwnedSheetFill(plan);
            Assert.Throws<SqlWriteDependencyException>(()=>
            {
                if(SqlServerProcurement.ReviewPairedInvoice(plan,classified) is null)
                    _=SqlServerProcurement.RequireOwnedSheetFillInputs(plan,classified);
            });
            return;
        }
        Assert.Equal(field,SqlServerProcurement.ClassifyOwnedSheetFill(plan));
        var (text,invoices)=SqlServerProcurement.ReviewPairedInvoice(plan,field)!.Value;
        Assert.Equal(value,Assert.Single(text).Value);
        var invoiceId=scenario=="disjoint" ? 2L : 1L;
        Assert.Equal("INV-"+invoiceId,invoices[invoiceId]);
        SqlProcurementFieldCommand Part(SqlProcurementField targetField,IReadOnlyDictionary<long,string> inputs,string before)
        {
            var id=Assert.Single(inputs).Key;
            var original=new SqlProcurementFieldOriginal(Original(epoch,id,SqlProcurementField.DueDate).Identity,
                10000+id,targetField,SqlWriteValue.From(before),null);
            return SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,[original],op,session,inputs,default,group);
        }
        var cmd=new SqlServerProcurement.OwnedSheetInvoiceWrite(nonce,plan,Part(field,text,beforeText),
            text,Part(SqlProcurementField.InvoiceRef,invoices,""));
        Assert.Equal(2,cmd.Intent.Changes.Count);
        Assert.Equal(value,cmd.Intent.Changes.Single(c=>c.Target.Field==column).Desired.Value);
        Assert.Equal(10000+invoiceId,cmd.Intent.Changes.Single(c=>c.Target.Field=="invoice_ref").Target.Id);
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.Equal(2,cmd.AdvanceConfirmed(session,ack).Count);
        var undo=cmd.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Equal(beforeText,undo.Intent.Changes.Single(c=>c.Target.Field==column).Desired.Value);
        Assert.Equal("",undo.Intent.Changes.Single(c=>c.Target.Field=="invoice_ref").Desired.Value);
    }

    [Theory]
    [InlineData("same-rows")]
    [InlineData("disjoint-zero")]
    [InlineData("existing-price")]
    [InlineData("existing-zero")]
    [InlineData("another-field")]
    [InlineData("linked")]
    public void PairedSheetCostAndInvoicePreserveExactNativePriceAndOwnUndo(string scenario)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var op=Guid.NewGuid(); var group=Guid.NewGuid();
        var disjoint=scenario=="disjoint-zero";
        var proposed=disjoint ? 0m : 12345.67m;
        var rows=new[]{
            new SqlServerProcurement.SheetRow(1,"С","А","шт",1,"","","",disjoint ? "" : "INV-1",
                proposed,null,scenario=="another-field" ? "Новая замена" : "",""),
            new SqlServerProcurement.SheetRow(2,"С","Б","шт",1,"","","",disjoint ? "INV-2" : "",
                null,null,"","")
        };
        var targets=new[]{
            new SqlServerProcurement.SheetCandidate(1,"С","А","шт",1,scenario=="linked",null,"","ordered",
                "Ручной заказ",disjoint ? "Ручной счёт" : "",
                scenario switch { "existing-price" => 75.69m, "existing-zero" => 0m, _ => null },null,"","") { NativeSource="buy" },
            new SqlServerProcurement.SheetCandidate(2,"С","Б","шт",1,false,null,"","ordered",
                "","",disjoint ? 89.01m : null,null,"","") { NativeSource="buy" }
        };
        var plan=new SqlServerProcurement.OwnedSheetPlan(17,null!,rows,SqlServerProcurement.PlanSheet(rows,targets,false),
            targets,[],new string('A',64));
        var selected=SqlServerProcurement.ClassifyOwnedSheetFill(plan);
        if(scenario is not ("same-rows" or "disjoint-zero"))
        {
            Assert.Throws<SqlWriteDependencyException>(()=>
            {
                if(SqlServerProcurement.ReviewPairedInvoice(plan,selected) is null)
                    _=SqlServerProcurement.RequireOwnedSheetFillInputs(plan,selected);
            });
            return;
        }
        Assert.Equal(SqlProcurementField.FactCost,selected);
        var (prices,invoices)=SqlServerProcurement.ReviewPairedInvoice(plan,selected)!.Value;
        Assert.Equal(1L,Assert.Single(prices).Key);
        var invoiceId=disjoint ? 2L : 1L;
        Assert.Equal(invoiceId,Assert.Single(invoices).Key);
        SqlProcurementFieldCommand Part(SqlProcurementField field,IReadOnlyDictionary<long,string> inputs)
        {
            var id=Assert.Single(inputs).Key;
            var original=new SqlProcurementFieldOriginal(Original(epoch,id,SqlProcurementField.DueDate).Identity,
                10000+id,field,SqlWriteValue.From(field==SqlProcurementField.FactCost ? null : ""),null);
            return SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,[original],op,session,inputs,default,group);
        }
        var cmd=new SqlServerProcurement.OwnedSheetInvoiceWrite(nonce,plan,Part(selected,prices),
            prices,Part(SqlProcurementField.InvoiceRef,invoices));
        Assert.Equal(2,cmd.Intent.Changes.Count);
        var cost=cmd.Intent.Changes.Single(c=>c.Target.Field=="cost_price");
        Assert.Equal(10001L,cost.Target.Id);
        Assert.Null(cost.Expected.Value);
        Assert.Equal(BitConverter.DoubleToInt64Bits((double)proposed),
            BitConverter.DoubleToInt64Bits(Assert.IsType<double>(cost.Desired.Value)));
        Assert.Equal(10000+invoiceId,cmd.Intent.Changes.Single(c=>c.Target.Field=="invoice_ref").Target.Id);
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        Assert.Equal(2,cmd.AdvanceConfirmed(session,ack).Count);
        var undo=cmd.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Null(undo.Intent.Changes.Single(c=>c.Target.Field=="cost_price").Desired.Value);
        Assert.Equal("",undo.Intent.Changes.Single(c=>c.Target.Field=="invoice_ref").Desired.Value);
    }

    [Theory]
    [InlineData("Поставщик A","buy")]
    [InlineData("Цех № 1","shop")]
    public void SheetSupplierReceiptPreservesStageAndUndoRestoresNullAndExactSource(string name,string source)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var session=Guid.NewGuid();
        var identity=Original(Guid.NewGuid(),1,SqlProcurementField.DueDate).Identity;
        var original=new SqlProcurementFieldOriginal(identity,10001,SqlProcurementField.Supplier,
            SqlWriteValue.From(null),SqlWriteValue.From("buy"));
        var supplier=new SqlSupplierChoice(42,name,identity.ProtocolEpoch);
        var target=new SqlServerProcurement.SheetCandidate(1,"С","А","шт",1,false,null,"","ordered","","",null,null,"","")
        { NativeSource="buy" };
        var row=new SqlServerProcurement.SheetRow(1,"С","А","шт",1,name,"","","",null,null,"","");
        var plan=new SqlServerProcurement.OwnedSheetPlan(17,null!,[row],
            SqlServerProcurement.PlanSheet([row],[target],false),[target],[(name,42)],new string('A',64));
        var inputs=SqlServerProcurement.RequireOwnedSheetFillInputs(plan,SqlProcurementField.Supplier);
        var writer=SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,[original],Guid.NewGuid(),
            session,supplier,Guid.NewGuid());
        var sheet=new SqlServerProcurement.OwnedSheetInvoiceWrite(nonce,plan,writer,inputs);
        Assert.Equal(new[]{"source","supplier_id"},sheet.Intent.Changes.Select(c=>c.Target.Field));
        var receipt=new SqlWriteReceipt(sheet.Intent,sheet.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var actual=Assert.Single(sheet.AdvanceConfirmed(session,ack));
        Assert.Equal(42L,actual.Value.Value);
        Assert.Equal(name,actual.SupplierName);
        Assert.Equal(source,actual.Companion!.Value);
        var undo=sheet.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Null(Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="supplier_id").Desired.Value);
        Assert.Equal("buy",Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="source").Desired.Value);
    }

    [Theory]
    [InlineData("Заказано","ordered","buy")]
    [InlineData("Заявка в цех","shop_queued","shop")]
    public void SheetStageReceiptProvesSourceAndInverseRestoresIt(string excel,string stage,string source)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var session=Guid.NewGuid();
        var basis=Original(Guid.NewGuid(),1,SqlProcurementField.Stage);
        var original=basis.WithConfirmed(SqlWriteValue.From(""),SqlWriteValue.From("buy"));
        var target=new SqlServerProcurement.SheetCandidate(1,"С","А","шт",1,false,null,"","","","",null,null,"","")
        { NativeSource="buy" };
        var row=new SqlServerProcurement.SheetRow(1,"С","А","шт",1,"",excel,"","",null,null,"","");
        var plan=new SqlServerProcurement.OwnedSheetPlan(17,null!,[row],
            SqlServerProcurement.PlanSheet([row],[target],false),[target],[],new string('A',64));
        var inputs=SqlServerProcurement.RequireOwnedSheetFillInputs(plan,SqlProcurementField.Stage);
        var writer=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,[original],Guid.NewGuid(),
            session,inputs,default,Guid.NewGuid());
        var sheet=new SqlServerProcurement.OwnedSheetInvoiceWrite(nonce,plan,writer,inputs);
        var receipt=new SqlWriteReceipt(sheet.Intent,sheet.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var updated=Assert.Single(sheet.AdvanceConfirmed(session,ack));
        Assert.Equal(stage,updated.Value.Value);
        Assert.Equal(source,updated.Companion!.Value);
        IEnumerable<SqlWriteExpectation> Native(string observed)=>
            updated.Dependencies().Append(new(updated.Target("stage"),updated.Value))
                .Append(new(updated.Target("source"),SqlWriteValue.From(observed)));
        Assert.True(SqlServerProcurement.MatchesInvoiceAfterImage(writer.Intent,Native(source)));
        Assert.False(SqlServerProcurement.MatchesInvoiceAfterImage(writer.Intent,Native(source=="buy" ? "shop" : "buy")));
        var undo=sheet.CreateInverse(session,ack,Guid.NewGuid());
        Assert.Equal("",Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="stage").Desired.Value);
        Assert.Equal("buy",Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="source").Desired.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("plan")]
    [InlineData("ordered")]
    public void SheetOrderReceiptAndInverseKeepTheNativeStage(string stage)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var session=Guid.NewGuid();
        var identity=Original(Guid.NewGuid(),1,SqlProcurementField.DueDate).Identity;
        var original=new SqlProcurementFieldOriginal(identity,10001,SqlProcurementField.OrderRef,
            SqlWriteValue.From("  "),SqlWriteValue.From(stage));
        var inputs=new Dictionary<long,string>{{1,"З-12"}};
        var writer=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,[original],Guid.NewGuid(),
            session,inputs,default,Guid.NewGuid(),preserveSheetOrderStage:true);
        var target=new SqlServerProcurement.SheetCandidate(1,"С","А","шт",1,false,null,"",stage,"  ","",null,null,"","");
        var row=new SqlServerProcurement.SheetRow(1,"С","А","шт",1,"","","З-12","",null,null,"","");
        var plan=new SqlServerProcurement.OwnedSheetPlan(17,null!,[row],
            SqlServerProcurement.PlanSheet([row],[target],false),[target],[],new string('A',64));
        var sheet=new SqlServerProcurement.OwnedSheetInvoiceWrite(nonce,plan,writer,inputs);
        var receipt=new SqlWriteReceipt(sheet.Intent,sheet.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var updated=Assert.Single(sheet.AdvanceConfirmed(session,ack));
        Assert.Equal("З-12",updated.Value.Value);
        Assert.Equal(stage,updated.Stage!.Value);
        var undo=sheet.CreateInverse(session,ack,Guid.NewGuid());
        var back=Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="order_ref");
        Assert.Equal("  ",back.Desired.Value);
        Assert.Equal(stage,Assert.Single(undo.Intent.Changes,c=>c.Target.Field=="stage").Desired.Value);
    }

    [Fact]
    public void SupplierRequestNeedsEveryReviewedPhysicalRowAndPreservesOwnInverse()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var rows = new long[]{1,2501}.Select(id => new SqlServerProcurement.BuyRow(id,"Раздел","Клапан","шт",2,3,
            "none","","","","Поставщик","","старый","",null,null,"","",false,0,0,false,false,[],
            SystemId:19) { ProcurementId=10000+id, RequestValues=new(SqlWriteValue.From(2d),
                SqlWriteValue.From(0d),SqlWriteValue.From(0d),41,SqlWriteValue.From(null)) }).ToArray();
        var originals = rows.SelectMany(row =>
        {
            var identity = Original(epoch,row.PositionId,SqlProcurementField.DueDate).Identity;
            foreach (var (prop,value) in new[]{(nameof(identity.Name),row.Name),(nameof(identity.Unit),row.Unit)})
                typeof(SqlNoteWriteBaseline).GetField($"<{prop}>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic)!
                    .SetValue(identity,SqlWriteValue.From(value));
            return new[]{
                new SqlProcurementFieldOriginal(identity,row.ProcurementId!.Value,SqlProcurementField.OrderRef,
                    SqlWriteValue.From(row.OrderRef),SqlWriteValue.From(row.Stage)),
                new SqlProcurementFieldOriginal(identity,row.ProcurementId.Value,SqlProcurementField.Supplier,
                    SqlWriteValue.From(41L),SqlWriteValue.From(row.Source),row.Supplier)
            };
        }).ToImmutableDictionary(o=>(o.PositionId,o.Field));
        var basis = new SqlServerProcurement.ScopedBuySnapshot(new(rows,[],"",DateTime.Today),
            new(epoch,15,5,6),originals,null,17,true,false)
            { ReviewedRows=SqlServerProcurement.BuyEditScope.For(rows) };
        SqlProcurementFieldCommand Prepare(SqlServerProcurement.ScopedBuySnapshot snapshot) =>
            SqlProcurementFieldCommand.CreateOwnedSupplierRequest(nonce,snapshot,rows,Guid.NewGuid(),session,Guid.NewGuid(),"27");
        var command=Prepare(basis);
        Assert.Equal(2,command.Intent.Changes.Count(c => c.Desired.Equals(SqlWriteValue.From("Заявка №27"))));
        Assert.Equal(2,command.Intent.Changes.Count(c => c.Desired.Equals(SqlWriteValue.From("ordered"))));
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo=command.CreateInverse(session,confirmed,Guid.NewGuid());
        Assert.All(command.Intent.Changes,c=>Assert.Equal(c.Expected,Assert.Single(undo.Intent.Changes,u=>u.Target==c.Target).Desired));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(basis with {ReviewedRows=null}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(basis with {WriteScope=false}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(basis with {ReviewedRows=SqlServerProcurement.BuyEditScope.For([rows[0]])}));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(basis with {ReviewedRows=SqlServerProcurement.BuyEditScope.For(
            [rows[0], rows[1] with {ProcurementId=42000}])}));
    }

    // Exercise the same local gate as ProcurementPane, without SQL or a new
    // budget. The unselected neighbor shares a section and contract with A/B.
    // These are logical overlaps; server wait behavior needs its own live proof.
    [Fact]
    public void BulkDueDateKeepsExactOrdinaryPeerConflictsInsteadOfRowOnlyOverlap()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var day = new DateTime(2026, 12, 24);
        var selected = new long[] { 1, 3 };
        var due = SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,
            selected.Select(id => Original(epoch, id, SqlProcurementField.DueDate)), Guid.NewGuid(), session,
            selected.ToDictionary(id => id, _ => "25.12.2026"), day, Guid.NewGuid());
        var group = SqlWriteExecutor.Prepare(due.Intent, due).DomainScope;
        var membership = new SqlWriteScopeKey(SqlWriteEntity.Contract, 17, SqlWriteScopeRole.Membership);
        Assert.True(group.TryGetMode(membership, out var groupMode));
        Assert.Equal(SqlWriteLockMode.Shared, groupMode);

        foreach (var field in Enum.GetValues<SqlProcurementField>())
        foreach (var id in new long[] { 1, 2, 3 })
        {
            var basis = Original(epoch, id, SqlProcurementField.DueDate);
            var (original, companion, input) = field switch
            {
                SqlProcurementField.DueDate or SqlProcurementField.PaidDate => (SqlWriteValue.From(null), null, "25.12.2026"),
                SqlProcurementField.FactCost => (SqlWriteValue.From(null), null, "12"),
                SqlProcurementField.DirectToSite => (SqlWriteValue.From(false), null, "1"),
                SqlProcurementField.Stage => (SqlWriteValue.From("ordered"), SqlWriteValue.From("buy"), "paid"),
                SqlProcurementField.OrderRef => (SqlWriteValue.From(""), SqlWriteValue.From("ordered"), "A"),
                SqlProcurementField.Supplier => (SqlWriteValue.From(null), SqlWriteValue.From("buy"), ""),
                SqlProcurementField.InvoiceRef or SqlProcurementField.Note or SqlProcurementField.Replacement or
                    SqlProcurementField.Responsible => (SqlWriteValue.From(""), null, "B"),
                _ => throw new ArgumentOutOfRangeException(nameof(field))
            };
            var row = new SqlProcurementFieldOriginal(basis.Identity, basis.ProcurementId, field, original, companion);
            var peer = field == SqlProcurementField.Supplier
                ? SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce, [row], Guid.NewGuid(), session,
                    new SqlSupplierChoice(42, "Поставщик", epoch), Guid.NewGuid())
                : SqlProcurementFieldCommand.CreateOwnedSchema32(nonce, row, Guid.NewGuid(), session, input, day);
            var peerScope = SqlWriteExecutor.Prepare(peer.Intent, peer).DomainScope;
            // Do not infer independence from distinct row IDs or a conflict from
            // identical IDs. Check the exact intersection in the actual plans.
            var expected = new List<SqlWriteScopeKey>();
            if (field == SqlProcurementField.Supplier) expected.Add(membership);
            if (field == SqlProcurementField.DueDate && selected.Contains(id))
                expected.Add(new(SqlWriteEntity.Procurement, row.ProcurementId, SqlWriteScopeRole.Field, "due_date"));
            var actual = peerScope.Requests.Where(r => group.TryGetMode(r.Key, out var mode) &&
                (mode == SqlWriteLockMode.Exclusive || r.Mode == SqlWriteLockMode.Exclusive)).Select(r => r.Key);
            Assert.Equal(expected, actual);
            Assert.Equal(expected.Count != 0, group.ConflictsWith(peerScope));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BulkDueDateCaptureReturnsOnlyTheWholeCurrentSelection(bool reviewed)
    {
        const SqlProcurementField field = SqlProcurementField.DueDate;
        var epoch = Guid.NewGuid();
        var dueDate = new DateTime(2026, 12, 24);
        var count = reviewed ? 2 : SqlProcurementFieldCommand.MaxOwnedPositions;
        var originals = Enumerable.Range(1, count).Select(i => Original(epoch, i, field)).ToArray();
        SqlServerProcurement.BuyRow ScreenRow(long id, DateTime? day) =>
            new(id, "Раздел", "Материал", "шт", 1, 1, "", "", "", "", null, "", "", "",
                null, day, "", "", false, 0, 0, false, false, [], SystemId: 19)
            { ProcurementId = 10000 + id };
        var rows = originals.Select(o => ScreenRow(o.PositionId, (DateTime?)o.Value.Value)).ToArray();
        var neighbor = ScreenRow(SqlProcurementFieldCommand.MaxOwnedPositions + 1, dueDate);
        var displayed = reviewed
            ? rows.Concat(Enumerable.Range(3, SqlProcurementFieldCommand.MaxOwnedPositions - 1)
                .Select(i => ScreenRow(i, dueDate))).ToImmutableList()
            : rows.ToImmutableList();
        var snapshot = new SqlServerProcurement.ScopedBuySnapshot(
            new(displayed, [], "", dueDate) { CanWrite = true }, new(epoch, 15, 5, 6),
            originals.ToImmutableDictionary(o => (o.PositionId, o.Field)), null, 17, true, !reviewed)
            { ReviewedRows = reviewed ? SqlServerProcurement.BuyEditScope.For(rows) : null };

        Assert.True(snapshot.TryCaptureDueDates(rows, out var captured));
        Assert.Equal(originals, captured.ToArray());
        Assert.Null(captured[0].Value.Value);
        Assert.Equal(dueDate, captured[^1].Value.Value);

        void Refuses(SqlServerProcurement.ScopedBuySnapshot basis, SqlServerProcurement.BuyRow? tail)
        {
            Assert.False(basis.TryCaptureDueDates([.. rows[..^1], tail], out var rejected));
            Assert.Empty(rejected); // never expose the accepted prefix
        }

        Refuses(snapshot, rows[^1] with { ProcurementId = rows[^1].ProcurementId + 1 });
        Refuses(snapshot, rows[^1] with { DueDate = null }); // SQL NULL is not the displayed date
        Refuses(snapshot, rows[^1] with { DueDate = DateTime.SpecifyKind(dueDate, DateTimeKind.Utc) });
        Refuses(snapshot, rows[^1] with { SystemId = 20 });
        Refuses(snapshot, rows[0]);
        Refuses(snapshot, null);
        var key = (rows[^1].PositionId, field);
        Refuses(snapshot with { Originals = snapshot.Originals.Remove(key) }, rows[^1]);
        Refuses(snapshot with { Originals = snapshot.Originals.SetItem(key,
            Original(Guid.NewGuid(), rows[^1].PositionId, field)) }, rows[^1]);
        Refuses(snapshot with { ContractId = 99 }, rows[^1]);
        if (reviewed)
            Refuses(snapshot with { Originals = snapshot.Originals.Add((neighbor.PositionId, field),
                Original(epoch, neighbor.PositionId, field)) }, neighbor);
    }

    [Fact]
    public void FullExistingDueDateVectorPopulatesOneExactTypedStagingRelation()
    {
        // This exercises the input to the existing SqlBulkCopy, not execution
        // or the independent scope limit that still rejects the full group.
        var epoch = Guid.NewGuid();
        var field = SqlProcurementField.DueDate;
        var date = new DateTime(2026, 12, 24);
        var originals = Enumerable.Range(0, SqlProcurementFieldCommand.MaxOwnedPositions)
            .Select(i => Original(epoch, 8_000_000_000L + i * 7L, field)
                .WithConfirmed(SqlWriteValue.From(i % 3 == 0 ? null : date), null))
            .ToArray();
        var changes = originals.Select((o, i) => new SqlWriteChange(o.Target("due_date"), o.Value,
            SqlWriteValue.From(i % 5 == 0 ? null : i % 2 == 0 ? date : date.AddDays(1)))).ToArray();
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), SqlProcurementFieldCommand.FixtureKind,
            changes, atomicGroupId: Guid.NewGuid(), protocolEpoch: epoch);
        using var input = SqlProcurementFieldBatch.CreateBulkInput(intent, originals, field, out var changed);
        Assert.Equal(2500, input.Rows.Count);
        Assert.Equal(changes.Count(c => !c.Expected.Equals(c.Desired)), changed);
        for (var i = 0; i < input.Rows.Count; i++)
        {
            var row = input.Rows[i];
            var change = changes[i];
            var edited = !change.Expected.Equals(change.Desired);
            Assert.Equal(originals[i].ProcurementId, row["id"]);
            Assert.Equal(originals[i].PositionId, row["position_id"]);
            Assert.Equal(change.Expected.Value ?? DBNull.Value, row["b"]);
            Assert.Equal(change.Desired.Value ?? DBNull.Value, row["a"]);
            Assert.True(row.IsNull("bs") && row.IsNull("as_"));
            Assert.Equal(edited, row["changed"]);
            Assert.Equal(!edited, row.IsNull("details"));
        }

        // A count-only check cannot detect replacement of the final identity.
        var replaced = originals.ToArray();
        replaced[^1] = Original(epoch, originals[^1].PositionId + 1, field);
        Assert.Equal("Procurement target order mismatch.", Assert.Throws<InvalidOperationException>(
            () => SqlProcurementFieldBatch.CreateBulkInput(intent, replaced, field, out _)).Message);
        Assert.Throws<ArgumentException>(() => SqlProcurementFieldBatch.CreateBulkInput(
            intent, [.. originals, replaced[^1]], field, out _));
    }

    [Theory]
    [InlineData(SqlProcurementField.Stage,"paid")]
    [InlineData(SqlProcurementField.DueDate,"25.12.2026")]
    [InlineData(SqlProcurementField.DueDate,"")]
    public void TwoReviewedRowsKeepOneExistingIntentAndRestoreBothNativeValues(SqlProcurementField field,string input)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var originals = new long[]{1,2501}.Select(id => Original(epoch, id, field)).ToArray();
        var scope = SqlServerProcurement.BuyEditScope.For(originals.Select(o =>
            new SqlServerProcurement.BuyRow(o.PositionId,"Раздел","Материал","шт",1,1,"","","","",null,"","","",
                null,null,"","",false,0,0,false,false,[]) { ProcurementId=o.ProcurementId }));
        Assert.NotNull(scope);
        Assert.All(originals,o=>Assert.True(scope!.Includes(o.PositionId,o.ProcurementId)));
        Assert.False(scope!.Includes(2501,12502));

        var operation = Guid.NewGuid();
        var command = SqlProcurementFieldCommand.CreateOwnedSchema32Group("abcdef0123456789abcdef0123456789",
            originals, operation, session, originals.ToDictionary(o=>o.PositionId,_=>input),
            new DateTime(2026,12,17),Guid.NewGuid());
        var prepared = SqlWriteExecutor.Prepare(command.Intent,command);
        Assert.Equal(operation,prepared.Intent.OperationId);
        Assert.NotNull(prepared.Intent.AtomicGroupId);
        var column = field == SqlProcurementField.Stage ? "stage" : "due_date";
        foreach (var original in originals)
        {
            var change = Assert.Single(prepared.Intent.Changes,c=>c.Target.Id==original.ProcurementId && c.Target.Field==column);
            Assert.Equal(original.Value,change.Expected);
            Assert.Equal(field==SqlProcurementField.Stage ? "paid" : input=="" ? null : new DateTime(2026,12,25),change.Desired.Value);
        }
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session,ack,Guid.NewGuid());
        foreach (var original in originals)
            Assert.Equal(original.Value,
                Assert.Single(undo.Intent.Changes,c=>c.Target.Id==original.ProcurementId&&c.Target.Field==column).Desired);
    }

    [Theory]
    [InlineData("TryGetScopedBulkField(selection, SqlProcurementField.Stage, out var stages)",
        "Submit(SqlProcurementField.Stage, stages, code)")]
    [InlineData("TryGetScopedBulkField(selection, SqlProcurementField.DueDate, out var dates)",
        "Submit(SqlProcurementField.DueDate, dates, prompt.Value)")]
    public void OrdinaryBulkStatusAndDueDoNotDiscardTheLowerDetailsDraft(string capture, string dispatch)
    {
        const string relative = "src/GmcSmeta.App/ProcurementPane.Navigation.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var lookupStart = source.IndexOf("private bool TryGetScopedBulkField", StringComparison.Ordinal);
        var menuStart = source.IndexOf("private bool PopulateScopedBulkStatusMenu", StringComparison.Ordinal);
        var lookup = source[lookupStart..menuStart];
        var guardStart = lookup.IndexOf("if (reviewed is null && (field is SqlProcurementField.Stage or SqlProcurementField.DueDate)", StringComparison.Ordinal);
        var collect = lookup.IndexOf("var found = new SqlProcurementFieldOriginal", StringComparison.Ordinal);
        Assert.True(guardStart >= 0 && collect > guardStart);
        Assert.Contains("HasUnsubmittedBuyDetails()) return false;", lookup[guardStart..collect]);
        Assert.Contains("reviewed is not null && (!basis.WriteScope || HasUnsubmittedBuyDetails()", lookup);
        var menu = source[menuStart..source.IndexOf("private void ProcurementStatusMenu_Click", StringComparison.Ordinal)];
        Assert.Contains(capture, menu);
        Assert.Contains(dispatch, menu);
        Assert.Contains("TryGetScopedBulkField(selection, field, out var current) && originals.SequenceEqual(current)", menu);
        var guard = menu.IndexOf("if (!IsCurrent(field, originals))", StringComparison.Ordinal);
        var prepare = menu.IndexOf("SqlProcurementFieldCommand.CreateOwnedSchema32Group", StringComparison.Ordinal);
        Assert.True(guard >= 0 && prepare > guard);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewedSupplierSelectionKeepsOneExactAssignmentAndInverse(bool clear)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        const string nonce = "abcdef0123456789abcdef0123456789";
        var first = Original(epoch, 1, SqlProcurementField.DueDate).Identity;
        var last = Original(epoch, 2501, SqlProcurementField.DueDate).Identity;
        SqlProcurementFieldOriginal[] originals = [
            new(first, 10001, SqlProcurementField.Supplier, SqlWriteValue.From(null), SqlWriteValue.From("buy")),
            new(last, 12501, SqlProcurementField.Supplier, SqlWriteValue.From(41L), SqlWriteValue.From("shop"), "Цех старый  ")
        ];
        SqlServerProcurement.BuyRow ScreenRow(long id) =>
            new(id,"Раздел","Материал","шт",1,1,"","","","",null,"","","",
                null,null,"","",false,0,0,false,false,[]) { ProcurementId=10000+id };
        var screen = Enumerable.Range(1, 2501).Select(i => ScreenRow(i)).ToArray();
        Assert.Null(SqlServerProcurement.BuyEditScope.For(screen));
        var reviewed = SqlServerProcurement.BuyEditScope.For([screen[0], screen[^1]])!;
        Assert.All(originals, o => Assert.True(reviewed.Includes(o.PositionId, o.ProcurementId)));
        Assert.False(reviewed.Includes(2, 10002));
        Assert.False(reviewed.Includes(2501, 12502));
        var choice = clear ? null : new SqlSupplierChoice(42, "Поставщик  ", epoch);
        var command = SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce, originals, Guid.NewGuid(),
            session, choice, Guid.NewGuid());
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.NotNull(prepared.Intent.AtomicGroupId);
        Assert.Equal(4, prepared.Intent.Changes.Count);
        foreach (var original in originals)
        {
            var id = original.ProcurementId;
            var supplier = Assert.Single(prepared.Intent.Changes, c => c.Target.Id == id && c.Target.Field == "supplier_id");
            var source = Assert.Single(prepared.Intent.Changes, c => c.Target.Id == id && c.Target.Field == "source");
            Assert.Equal(original.Value, supplier.Expected);
            Assert.Equal(SqlWriteValue.From(choice?.Id), supplier.Desired);
            Assert.Equal(original.Companion, source.Expected);
            Assert.Equal(clear ? original.Companion : SqlWriteValue.From("buy"), source.Desired);
        }
        SqlWriteExecutionResult Confirm(SqlProcurementFieldCommand wrote) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(wrote.Intent, wrote.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.All(undo.AdvanceConfirmed(session, Confirm(undo)), row =>
            Assert.True(row.SameEvidence(originals.Single(o => o.PositionId == row.PositionId))));
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
    }

    [Fact]
    public void ReviewedSupplierButtonAndContextMenuReuseTheGuardedWholeSelection()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.Navigation.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var nav = File.ReadAllText(Path.Combine(app,"ProcurementPane.Navigation.cs"));
        var scoped = File.ReadAllText(Path.Combine(app,"ProcurementPane.ScopedCells.cs"));
        Assert.Contains("TryGetScopedBulkField(selected, SqlProcurementField.Supplier, out originals)", scoped);
        Assert.DoesNotContain("basis.ReviewedRows is not null && selected.Length != 1", scoped);
        Assert.Contains("IsCurrent(SqlProcurementField.Supplier, suppliers)", nav);
        Assert.Contains("reviewed is not null && !reviewed.Includes(original.PositionId, original.ProcurementId)", nav);
        Assert.Contains("selected[i].SnapshotRow?.ProcurementId != original.ProcurementId", nav);
        Assert.Contains("owner is { IsLoaded: true } && ReferenceEquals(owner, Window.GetWindow(this))", nav);
        Assert.Contains("originals.SequenceEqual(current)", scoped);
        Assert.Contains("SubmitScopedBuyCommand(command, basis, reviewedEdit: true)", scoped);
        Assert.Contains("SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce, originals", scoped);
    }

    [Fact]
    public void ReviewedMultiRowOrderDialogEnablesExplicitClearPaymentOnlyAfterExactSelectionCheck()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementOrderDialog.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var pane = File.ReadAllText(Path.Combine(app, "ProcurementPane.Requests.cs"));
        var start = pane.IndexOf("private void OpenScopedBuyOrder", StringComparison.Ordinal);
        var end = pane.IndexOf("private async void ProcurementOrder_Click", start, StringComparison.Ordinal);
        var order = pane[start..end];
        var enable = order.IndexOf("dialog.AllowReviewedPaymentClear(selected.Length)", StringComparison.Ordinal);
        var show = order.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        Assert.True(enable > order.IndexOf("if (!Current()", StringComparison.Ordinal) && enable < show);
        Assert.Contains("if (!Current())", order[show..]);
        Assert.DoesNotContain("AllowReviewedPaymentClear", pane[end..]);
        var dialog = File.ReadAllText(Path.Combine(app, "ProcurementOrderDialog.cs"));
        Assert.Contains("_clearPayment.IsEnabled = true;", dialog);
        Assert.Contains("_setPayment.IsChecked = false;", dialog);
    }

    [Fact]
    public void F4OffersMultiRowInvoiceClearOnlyForTheReviewedSelectionAndNeverByDefault()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementOrderDialog.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var pane = File.ReadAllText(Path.Combine(app, "ProcurementPane.Requests.cs"));
        var start = pane.IndexOf("private void OpenScopedBuyOrder", StringComparison.Ordinal);
        var end = pane.IndexOf("private async void ProcurementOrder_Click", start, StringComparison.Ordinal);
        var order = pane[start..end];
        var enable = order.IndexOf("dialog.AllowReviewedInvoiceClear(selected.Length)", StringComparison.Ordinal);
        var show = order.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        Assert.True(enable > order.IndexOf("if (!Current()", StringComparison.Ordinal) && enable < show);
        Assert.Contains("if (!Current())", order[show..]);
        Assert.Contains("dialog.InvoiceRef", order[show..]);
        Assert.DoesNotContain("AllowReviewedInvoiceClear", pane[end..]);
        var dialog = File.ReadAllText(Path.Combine(app, "ProcurementOrderDialog.cs"));
        Assert.Contains("InvoiceRef => _clearInvoice.IsChecked == true ? string.Empty :", dialog);
        Assert.Contains("Visibility = Visibility.Collapsed", dialog);
        Assert.Contains("_clearInvoice.Checked += (_, _) => _invoice.IsEnabled = false", dialog);
        Assert.Contains("_clearInvoice.Unchecked += (_, _) => _invoice.IsEnabled = true", dialog);
        Assert.DoesNotContain("_clearInvoice.IsChecked = true", dialog);
    }

    [Fact]
    public void F4OffersMultiRowRequestNumberClearOnlyForTheReviewedSelection()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ProcurementOrderDialog.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var pane = File.ReadAllText(Path.Combine(app, "ProcurementPane.Requests.cs"));
        var start = pane.IndexOf("private void OpenScopedBuyOrder", StringComparison.Ordinal);
        var end = pane.IndexOf("private async void ProcurementOrder_Click", start, StringComparison.Ordinal);
        var order = pane[start..end];
        var enable = order.IndexOf("dialog.AllowReviewedOrderClear(selected.Length)", StringComparison.Ordinal);
        var show = order.IndexOf("dialog.ShowDialog()", StringComparison.Ordinal);
        Assert.True(enable > order.IndexOf("if (!Current()", StringComparison.Ordinal) && enable < show);
        Assert.Contains("originals[SqlProcurementField.OrderRef].Any", order[..enable]);
        Assert.Contains("if (!Current())", order[show..]);
        Assert.Contains("dialog.OrderRef", order[show..]);
        Assert.DoesNotContain("AllowReviewedOrderClear", pane[end..]);
        var dialog = File.ReadAllText(Path.Combine(app, "ProcurementOrderDialog.cs"));
        Assert.Contains("OrderRef => _clearOrder.IsChecked == true ? string.Empty :", dialog);
        Assert.Contains("_single || !string.IsNullOrWhiteSpace(_order.Text) ? _order.Text.Trim() : null", dialog);
        Assert.Contains("if (_single || selectedCount < 2) return;", dialog);
        Assert.Contains("_clearOrder.Checked += (_, _) => _order.IsEnabled = false", dialog);
        Assert.Contains("_clearOrder.Unchecked += (_, _) => _order.IsEnabled = true", dialog);
        Assert.Contains("Очистку номера заявки / заказа выполните отдельно от других правок.", dialog);
        Assert.DoesNotContain("_clearOrder.IsChecked = true", dialog);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReviewedOrderOrClearPaymentUsesOneExactGroupAndRestoresAllChanges(bool clearPaid)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var paid = new DateTime(2026, 12, 19);
        var originalPaid = new DateTime(2026, 12, 17);
        const string nonce = "abcdef0123456789abcdef0123456789";
        var ids = new long[] {1, 2501};
        var screen = Enumerable.Range(1, 2501).Select(id =>
            new SqlServerProcurement.BuyRow(id,"Раздел","Материал","шт",1,1,"","","","",null,"","","",
                null,null,"","",false,0,0,false,false,[]) { ProcurementId=10000+id }).ToArray();
        var reviewed = SqlServerProcurement.BuyEditScope.For([screen[0], screen[^1]])!;
        SqlProcurementFieldOriginal[] Rows(SqlProcurementField field, Func<long, object?> value,
            Func<long, string>? side = null, Func<long, string?>? name = null) =>
            ids.Select(id => new SqlProcurementFieldOriginal(Original(epoch, id, SqlProcurementField.DueDate).Identity,
                10000+id, field, SqlWriteValue.From(value(id)), side is null ? null : SqlWriteValue.From(side(id)),
                name?.Invoke(id))).ToArray();
        var originals = new Dictionary<SqlProcurementField, SqlProcurementFieldOriginal[]>
        {
            [SqlProcurementField.OrderRef] = Rows(SqlProcurementField.OrderRef, id => id == 1 ? "A  " : "Z", id => id == 1 ? "invoice" : "ordered"),
            [SqlProcurementField.Supplier] = Rows(SqlProcurementField.Supplier, id => id == 1 ? 41L : null, id => id == 1 ? "shop" : "buy",
                id => id == 1 ? "Цех  " : null),
            [SqlProcurementField.InvoiceRef] = Rows(SqlProcurementField.InvoiceRef, id => id == 1 ? "Счёт  " : ""),
            [SqlProcurementField.PaidDate] = Rows(SqlProcurementField.PaidDate, id => id == 1 ? originalPaid : null)
        };
        Assert.All(originals.Values.SelectMany(rows=>rows), row => Assert.True(reviewed.Includes(row.PositionId,row.ProcurementId)));
        // A blank multi-row dialog changes nothing. Only the explicit clear flag
        // changes paid_date, including a selected row whose native value was already NULL.
        SqlWritePreparedCommand? PaymentOnly(bool clear) => SqlMixedCellWriteCommand.CreateOwnedOrder(
            nonce, Guid.NewGuid(), session, Guid.NewGuid(), originals, false, null, null,
            null, null, null, clear, null, paid);
        Assert.Null(PaymentOnly(false));
        var clearOrder = Assert.IsType<SqlProcurementFieldCommand>(SqlMixedCellWriteCommand.CreateOwnedOrder(
            nonce, Guid.NewGuid(), session, Guid.NewGuid(), originals, false, null, null,
            "", null, null, false, null, paid)!.Adapter);
        Assert.NotNull(clearOrder.Intent.AtomicGroupId);
        Assert.Equal(ids.Select(id=>10000+id),
            clearOrder.Intent.Changes.Where(c=>c.Target.Field=="order_ref").Select(c=>c.Target.Id));
        Assert.Equal(ids.Length, clearOrder.Intent.Changes.Count(c=>!c.Desired.Equals(c.Expected)));
        Assert.DoesNotContain(clearOrder.Intent.Changes,c=>c.Target.Field is not ("order_ref" or "stage"));
        Assert.All(clearOrder.Intent.Changes.Where(c=>!c.Desired.Equals(c.Expected)), c =>
        {
            Assert.Equal("order_ref", c.Target.Field);
            Assert.Equal(SqlWriteValue.From(""), c.Desired);
        });
        Assert.All(clearOrder.Intent.Changes.Where(c=>c.Target.Field=="stage"),c=>Assert.Equal(c.Expected,c.Desired));
        var orderReceipt = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(clearOrder.Intent,clearOrder.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undoOrder = clearOrder.CreateInverse(session,orderReceipt,Guid.NewGuid());
        Assert.Equal(new[]{"A  ","Z"},undoOrder.Intent.Changes.Where(c=>c.Target.Field=="order_ref").Select(c=>(string)c.Desired.Value!));
        Assert.Throws<InvalidOperationException>(()=>clearOrder.CreateInverse(Guid.NewGuid(),orderReceipt,Guid.NewGuid()));
        var clearInvoice = Assert.IsType<SqlProcurementFieldCommand>(SqlMixedCellWriteCommand.CreateOwnedOrder(
            nonce, Guid.NewGuid(), session, Guid.NewGuid(), originals, false, null, null,
            null, "", null, false, null, paid)!.Adapter);
        Assert.NotNull(clearInvoice.Intent.AtomicGroupId);
        Assert.Equal(ids.Select(id=>10000+id), clearInvoice.Intent.Changes.Select(c=>c.Target.Id));
        Assert.All(clearInvoice.Intent.Changes, c =>
        {
            Assert.Equal("invoice_ref", c.Target.Field);
            Assert.Equal(SqlWriteValue.From(""), c.Desired);
        });
        var invoiceReceipt = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(clearInvoice.Intent,clearInvoice.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undoInvoice = clearInvoice.CreateInverse(session,invoiceReceipt,Guid.NewGuid());
        Assert.Equal(new[]{"Счёт  ",""},undoInvoice.Intent.Changes.Select(c=>(string)c.Desired.Value!));
        Assert.Throws<InvalidOperationException>(()=>clearInvoice.CreateInverse(Guid.NewGuid(),invoiceReceipt,Guid.NewGuid()));
        var cleared = Assert.IsType<SqlProcurementFieldCommand>(PaymentOnly(true)!.Adapter);
        Assert.NotNull(cleared.Intent.AtomicGroupId);
        Assert.Equal(ids.Select(id => 10000 + id), cleared.Intent.Changes.Select(c => c.Target.Id));
        Assert.All(cleared.Intent.Changes, c =>
        {
            Assert.Equal("paid_date", c.Target.Field);
            Assert.Equal(SqlWriteValue.From(null), c.Desired);
        });
        var clearedReceipt = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cleared.Intent, cleared.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undoClear = cleared.CreateInverse(session, clearedReceipt, Guid.NewGuid());
        foreach (var before in cleared.Intent.Changes)
            Assert.Equal(before.Expected, Assert.Single(undoClear.Intent.Changes, c => c.Target == before.Target).Desired);
        SqlWritePreparedCommand Prepare() => SqlMixedCellWriteCommand.CreateOwnedOrder(
            nonce,Guid.NewGuid(),session,Guid.NewGuid(),originals,false,null,null,
            clearPaid ? null : "З-1","С-2",clearPaid ? null : paid,clearPaid,null,paid)!;
        var prepared = Prepare();
        var command = Assert.IsType<SqlMixedCellWriteCommand>(prepared.Adapter);
        Assert.NotNull(prepared.Intent.AtomicGroupId);
        Assert.Equal(ids,command.OwnedLogicalKeys().Select(key=>key.Id).Distinct().Order().ToArray());
        var changed = prepared.Intent.Changes;
        Assert.Equal(clearPaid ? 4 : 8,changed.Count);
        Assert.DoesNotContain(changed,c=>c.Target.Field is "supplier_id" or "source");
        Assert.All(changed.Where(c=>c.Target.Field=="paid_date"),
            c=>Assert.Equal(SqlWriteValue.From(clearPaid ? null : paid),c.Desired));
        if (clearPaid) Assert.DoesNotContain(changed,c=>c.Target.Field is "order_ref" or "stage");
        else Assert.All(changed.Where(c=>c.Target.Field=="stage"),c=>Assert.Equal(SqlWriteValue.From("paid"),c.Desired));

        SqlWriteExecutionResult Confirm(SqlMixedCellWriteCommand wrote) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(wrote.Intent,wrote.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        var restored = undo.AdvanceOwnedLogical(session,Confirm(undo)).Procurements;
        Assert.All(restored,r=>Assert.True(r.SameEvidence(originals[r.Field].Single(o=>o.PositionId==r.PositionId))));
        var redo = undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        Assert.Equal(changed.ToArray(),redo.Intent.Changes.ToArray());

        var end = originals[SqlProcurementField.PaidDate][1];
        originals[SqlProcurementField.PaidDate][1] = new(end.Identity,end.ProcurementId+1,end.Field,end.Value,end.Companion);
        Assert.Throws<ArgumentException>(()=>Prepare());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("цех 017")]
    public void ReviewedShopKeepsTheExactExistingSupplierAndSameOrderReceiptWithOrWithoutNumber(string? reference)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        const string nonce = "abcdef0123456789abcdef0123456789";
        long[] ids = [1, 2501];
        var screen = Enumerable.Range(1, 2501).Select(id =>
            new SqlServerProcurement.BuyRow(id,"Раздел","Материал","шт",1,1,"","","","",null,"","","",
                null,null,"","",false,0,0,false,false,[]) { ProcurementId=10000+id }).ToArray();
        var reviewed = SqlServerProcurement.BuyEditScope.For([screen[0], screen[^1]])!;
        SqlProcurementFieldOriginal[] Rows(SqlProcurementField field, Func<long, object?> value,
            Func<long, string>? side = null, Func<long, string?>? name = null) =>
            ids.Select(id => new SqlProcurementFieldOriginal(Original(epoch, id, SqlProcurementField.DueDate).Identity,
                10000+id, field, SqlWriteValue.From(value(id)), side is null ? null : SqlWriteValue.From(side(id)),
                name?.Invoke(id))).ToArray();
        var originals = new Dictionary<SqlProcurementField, SqlProcurementFieldOriginal[]>
        {
            [SqlProcurementField.OrderRef] = Rows(SqlProcurementField.OrderRef, id => id == 1 ? "A  " : "",
                id => id == 1 ? "ordered" : "shop_work"),
            [SqlProcurementField.Supplier] = Rows(SqlProcurementField.Supplier, id => id == 1 ? null : 41L,
                id => id == 1 ? "buy" : "shop", id => id == 1 ? null : "Прежний "),
            [SqlProcurementField.InvoiceRef] = Rows(SqlProcurementField.InvoiceRef, id => id == 1 ? "Счёт  " : ""),
            [SqlProcurementField.PaidDate] = Rows(SqlProcurementField.PaidDate, id => id == 1 ? new DateTime(2026, 12, 17) : null)
        };
        Assert.All(originals.Values.SelectMany(rows=>rows), row => Assert.True(reviewed.Includes(row.PositionId,row.ProcurementId)));
        Assert.False(reviewed.Includes(2, 10002));
        var shop = new SqlSupplierChoice(42, SqlServerProcurement.ShopSupplier, epoch);
        Assert.True(SqlSupplierChoice.TryResolveDirectoryName([shop], SqlServerProcurement.ShopSupplier, out var choice));
        Assert.Same(shop, choice);
        Assert.False(SqlSupplierChoice.TryResolveDirectoryName(null, SqlServerProcurement.ShopSupplier, out _));
        Assert.False(SqlSupplierChoice.TryResolveDirectoryName([shop, new(43, " цех ", epoch)],
            SqlServerProcurement.ShopSupplier, out _));
        SqlWritePreparedCommand Prepare(SqlSupplierChoice supplier) => SqlMixedCellWriteCommand.CreateOwnedOrder(
            nonce, Guid.NewGuid(), session, Guid.NewGuid(), originals, true, supplier, "shop_queued", reference,
            null, null, false, null, new DateTime(2026, 12, 17))!;
        var prepared = Prepare(shop);
        var command = Assert.IsType<SqlMixedCellWriteCommand>(prepared.Adapter);
        Assert.NotNull(prepared.Intent.AtomicGroupId);
        Assert.Equal(ids, command.OwnedLogicalKeys().Select(key => key.Id).Distinct().Order().ToArray());
        var changes = prepared.Intent.Changes;
        Assert.Equal(8, changes.Count);
        Assert.DoesNotContain(changes, c => c.Target.Field is "invoice_ref" or "paid_date" or "due_date");
        Assert.Contains(prepared.Intent.Expectations,
            e => e.Target == new SqlWriteTarget(SqlWriteEntity.Supplier, 42, "name") &&
                e.Expected.Equals(SqlWriteValue.From(SqlServerProcurement.ShopSupplier)));
        foreach (var id in ids)
        {
            var targets = changes.Where(c => c.Target.Id == 10000 + id).ToDictionary(c => c.Target.Field);
            Assert.Equal(42L, targets["supplier_id"].Desired.Value);
            Assert.Equal("shop", targets["source"].Desired.Value);
            Assert.Equal("shop_queued", targets["stage"].Desired.Value);
            Assert.Equal(reference ?? targets["order_ref"].Expected.Value, targets["order_ref"].Desired.Value);
        }
        SqlWriteExecutionResult Confirm(SqlMixedCellWriteCommand wrote) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(wrote.Intent,wrote.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        var restored = undo.AdvanceOwnedLogical(session, Confirm(undo)).Procurements;
        Assert.All(restored,r=>Assert.True(r.SameEvidence(originals[r.Field].Single(o=>o.PositionId==r.PositionId))));
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(changes.ToArray(), redo.Intent.Changes.ToArray());

        Assert.Throws<ArgumentException>(() => Prepare(new(42, shop.Name, Guid.NewGuid())));
        var end = originals[SqlProcurementField.PaidDate][1]; // unused field still certifies the exact cohort
        originals[SqlProcurementField.PaidDate][1] = new(end.Identity, end.ProcurementId + 1, end.Field, end.Value, end.Companion);
        Assert.Throws<ArgumentException>(() => Prepare(shop));
    }

    [Fact]
    public void GuardedShopAndOrderRoutesCanSubmitAnExactReviewedOrderGroup()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.Navigation.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var nav = File.ReadAllText(Path.Combine(app,"ProcurementPane.Navigation.cs"));
        var requests = File.ReadAllText(Path.Combine(app,"ProcurementPane.Requests.cs"));
        Assert.Contains("TryGetScopedBulkField(selected, field, out var exact, reviewedOrder: true)",requests);
        Assert.Contains("!reviewedOrder || !ScopedOrderFields.Contains(field)",nav);
        Assert.Contains("!reviewed.Includes(original.PositionId, original.ProcurementId)",nav);
        var shopStart = requests.IndexOf("private void OpenScopedBuyShop",StringComparison.Ordinal);
        var orderStart = requests.IndexOf("private void OpenScopedBuyOrder",StringComparison.Ordinal);
        var shop = requests[shopStart..orderStart];
        var order = requests[orderStart..requests.IndexOf("private async void ProcurementOrder_Click",orderStart,StringComparison.Ordinal)];
        Assert.Contains("TryGetScopedShopSupplier(basis, out var supplier)",shop);
        Assert.Contains("if (!Current())",shop);
        Assert.Contains("ReferenceEquals(observed, _scopedBuyHistoryCursor)",shop);
        Assert.Contains("visit == _controlExportVisibilityGeneration",shop);
        Assert.Contains("ReferenceEquals(owner, Window.GetWindow(this))",shop);
        Assert.Contains("IsScopedOrderCurrent(basis, selected, originals, attachment, generation, selectionVersion)",shop);
        Assert.Contains("supplier, \"shop_queued\"",shop);
        Assert.Contains("reviewedOrder: true",shop);
        Assert.Equal(2,order.Split("reviewedOrder: true",StringSplitOptions.None).Length-1);
        Assert.Contains("var submitted = reviewedOrder && basis.ReviewedRows is not null\n" +
            "            ? SubmitScopedBuyPrepared(command, basis, reviewedEdit: true)",requests.ReplaceLineEndings("\n"));
        Assert.Contains("var hasShop = hasOrder && TryGetScopedShopSupplier(basis, out _);",nav);
        Assert.Contains("shopSelection == _scopedBuySelectionVersion",nav);
        Assert.Contains("TryGetScopedShopSupplier(shopBasis, out _)",nav);
        Assert.Contains("basis.ReviewedRows is null || string.Equals(supplier.Name, SqlServerProcurement.ShopSupplier,",
            requests);
        Assert.Contains("supplier.ProtocolEpoch == basis.Cursor.ProtocolEpoch",requests);
        var core = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var executor = File.ReadAllText(Path.Combine(core, "SqlWriteExecutor.cs"));
        var apply = executor.IndexOf("receipt = adapter.Apply(conn, tx, intent);", StringComparison.Ordinal);
        Assert.True(apply >= 0);
        var journal = executor.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", apply, StringComparison.Ordinal);
        Assert.True(journal > apply);
        var terminal = executor.IndexOf("mixedProcurement.VerifyTerminalOwnedProcurement(conn, tx)", journal, StringComparison.Ordinal);
        Assert.True(terminal > journal);
        var supplier = File.ReadAllText(Path.Combine(core, "SqlProcurementFieldCommand.cs"));
        var proofStart = supplier.IndexOf("internal void VerifyTerminalOwnedFields", StringComparison.Ordinal);
        Assert.Contains("SqlSupplierChoice.RequireCurrent(connection, transaction, supplierChoices)", supplier[proofStart..
            supplier.IndexOf("private SqlWriteReceipt ApplyCore", proofStart, StringComparison.Ordinal)]);
    }

    [Fact]
    public void ReviewedTransportDoesNotGrantExtraDomains()
    {
        var epoch = Guid.NewGuid();
        var fitted = Enumerable.Range(1,250).Select(i=>Original(epoch,i,SqlProcurementField.DueDate)).ToArray();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.CreateOwnedSchema32Group(
            "abcdef0123456789abcdef0123456789",fitted,Guid.NewGuid(),Guid.NewGuid(),
            fitted.ToDictionary(o=>o.PositionId,_=>"25.12.2026"),new DateTime(2026,12,17),Guid.NewGuid()));
    }

    [Fact]
    public void ReviewedAdmissionRequiresExactMembershipAndOnlyTheScalarMenuUsesIt()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementPane.Navigation.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var nav = File.ReadAllText(Path.Combine(app,"ProcurementPane.Navigation.cs"));
        Assert.Contains("if (reviewed is not null && (!basis.WriteScope || HasUnsubmittedBuyDetails() ||",nav);
        Assert.Contains("field is not (SqlProcurementField.Stage or SqlProcurementField.DueDate or SqlProcurementField.Supplier) &&",nav);
        Assert.Contains("reviewed.Includes(original.PositionId, original.ProcurementId)",nav);
        Assert.Contains("selected[i].SnapshotRow?.ProcurementId != original.ProcurementId",nav);
        Assert.Contains("visit == _controlExportVisibilityGeneration",nav);
        Assert.Contains("originals.SequenceEqual(current)",nav);
        Assert.Contains("SubmitScopedBuyCommand(command, basis, reviewedEdit: true)",nav);
        Assert.Contains("new PromptDialog(\"Ожидаем поставку\"",nav);
        Assert.DoesNotContain("ExecutePrepared",nav);
        var scoped = File.ReadAllText(Path.Combine(app,"ProcurementPane.ScopedCells.cs"));
        Assert.Contains("basis.ReviewedRows is not null && !reviewedEdit && historySource?.ReviewedRows is null",scoped);
        Assert.Single(scoped.Split("queue.EnqueueScoped(pending.Command, reservation)",StringSplitOptions.None).Skip(1));
    }
}
