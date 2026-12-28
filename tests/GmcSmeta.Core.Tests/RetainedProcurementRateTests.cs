using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class RetainedProcurementRateTests
{
    private readonly Guid _epoch=Guid.NewGuid(), _session=Guid.NewGuid();
    private const string Nonce="11111111111111111111111111111111";
    private static readonly DateTime Stamp=new(2025,9,1,13,44,32);

    private static SqlServerRateTransfer.NativeRateRow Row(bool source,bool existing,long? supplier=null) =>
        new(source?1:2,source?11:21,null,null,source?17.25d:null,null,source?"""{"purchase_price":"=69/4"}""":null,
            existing?(source?111:121):null,supplier,existing?Stamp:null,existing?"Ирина":null,source?10:20,null,null,true,
            existing ? new("Кран",supplier.HasValue?"Завод":null) : null);

    private SqlServerRateTransfer.OwnedOriginal Snapshot(SqlServerRateTransfer.NativeRateRow s,SqlServerRateTransfer.NativeRateRow t,
        bool protectedPrice=false,long? reviewedSupplier=null,bool supplierTouchSlot=false,long? targetCompany=null)
    {
        RateDocument Document(SqlServerRateTransfer.NativeRateRow r,bool donor)
        {
            var row=new RateRow((int)r.Id,(int)r.Id,"Кран","","шт",["ОВ"],"",null,"",null,1,[null,null,r.PurchasePrice is double purchase?Money.FromDouble(purchase):null,null],r.Formulas??"")
                { SupplierId=donor ? reviewedSupplier??r.Supplier : r.Supplier };
            return new(r.Owner,"КП "+r.Owner,r.Owner,(false,0),0,[row]);
        }
        var data=new TransferData(Document(s,true),Document(t,false),protectedPrice?[21]:[]);
        if(supplierTouchSlot) data=SqlServerRateTransfer.WithNativeSupplierNames(data,[s,t]);
        return new(Nonce,_epoch,data,true,[s,t],101,202,targetCompany:targetCompany,reviewedObjects:new(101,202),supplierTouchSlot:supplierTouchSlot);
    }
    private static IReadOnlyDictionary<long,SqlServerRateTransfer.ProcurementTouch> Touches(SqlServerRateTransfer.ProcurementTouch touch)=>
        new Dictionary<long,SqlServerRateTransfer.ProcurementTouch>{{21,touch}};

    private SqlServerRateTransfer.OwnedCommand Prepare(SqlServerRateTransfer.OwnedOriginal b) =>
        b.PreparePurchaseRates([new(11,21,[(RateFields.PurchasePrice,17.25m)])],false,Guid.NewGuid(),_session);

    [Theory]
    [InlineData(true,false,null)]
    [InlineData(false,true,null)]
    [InlineData(true,true,null)]
    [InlineData(true,true,17L)]
    public void SameOrEmptySupplierCopiesOnlyPositionPlanAndLeavesExactProcurementForInverse(bool haveSource,bool haveTarget,long? supplier)
    {
        var s=Row(true,haveSource,supplier); var t=Row(false,haveTarget,supplier);
        var before=Snapshot(s,t); var cmd=Prepare(before); var write=Assert.Single(cmd.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position,21,"purchase_price"),write.Target);
        Assert.Null(write.Expected.Value); Assert.Equal(17.25d,write.Desired.Value);
        Assert.Equal(cmd.Intent.OperationId,cmd.Intent.AtomicGroupId); cmd.RequireCurrent(before);
        var scope=cmd.PrepareScope(cmd.Intent);
        foreach (var retained in new[]{s,t}.Where(r=>r.RetainedPlan is not null))
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Procurement,retained.ProcurementId!.Value,SqlWriteScopeRole.Membership),
                SqlWriteLockMode.Shared),scope.Requests);
        if (supplier is long id) Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Supplier,id,SqlWriteScopeRole.Identity),
            SqlWriteLockMode.Shared),scope.Requests);
        var target=t with { PurchasePrice=17.25d };
        var after=Snapshot(s,target);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after));
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,target}}));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after); Assert.Null(Assert.Single(undo.Intent.Changes).Desired.Value);
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before));
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone)); redo.RequireCurrent(before);
        Assert.Throws<SqlWriteDependencyException>(()=>redo.RequireCurrent(Snapshot(s with { Formulas="{}" },t)));
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.Unconfirmed)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EmptyDonorSupplierKeepsTheReviewedRecipientSupplierAndItsOwnExactPriceUndo(bool sourcePlan,bool replace)
    {
        var s=Row(true,sourcePlan);
        var t=Row(false,true,17) with { PurchasePrice=replace ? 8.125d : null };
        var before=Snapshot(s,t);
        // Legacy does not erase the existing supplier when the source has none.
        var preview=new TransferData(before.Data.Source,before.Data.Target with {
            Rows=[before.Data.Target.Rows.Single() with { Supplier="Завод" }] },[]);
        var pair=Assert.Single(RateTransfer.MakePreview(preview,[RateFields.PurchasePrice],overwrite:replace));
        Assert.Null(pair.SupplierChange);
        Assert.Equal((RateFields.PurchasePrice,17.25m),Assert.Single(pair.Changes));

        var cmd=before.PreparePurchaseRates([new(11,21,pair.Changes)],replace,Guid.NewGuid(),_session);
        Assert.Equal("purchase_price",Assert.Single(cmd.Intent.Changes).Target.Field);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Supplier,17,SqlWriteScopeRole.Identity),
            SqlWriteLockMode.Shared),cmd.PrepareScope(cmd.Intent).Requests);
        cmd.RequireCurrent(before);
        var target=t with { PurchasePrice=17.25d };
        var after=Snapshot(s,target);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after));
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,target}}));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        Assert.Equal(SqlWriteValue.From(t.PurchasePrice),Assert.Single(undo.Intent.Changes).Desired);
        undo.RequireCurrent(after);
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before));
        undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone)).RequireCurrent(before);

        // A nonempty different donor still needs a new, atomic supplier writer.
        var changedDonor=Row(true,true,18);
        Assert.False(Snapshot(changedDonor,t).HasOwnedPurchaseRatePair(11,21));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(Snapshot(changedDonor,t)));
        foreach(var changedTarget in new[]{target with { Supplier=18 },
            target with { RetainedPlan=new("Кран","Другой") },target with { UpdatedAt=Stamp.AddTicks(1) },
            target with { PlannedPurchaseEligible=false },target with { ProcurementId=null }})
        {
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(before,Snapshot(s,changedTarget)));
            Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,changedTarget}}));
            Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Snapshot(s,changedTarget)));
        }
    }

    [Theory]
    [InlineData(0d,false,false)]
    [InlineData(12.875d,false,true)]
    [InlineData(0d,true,true)]
    [InlineData(12.875d,true,false)]
    public void PlanTransferPreservesNativeFactAndSupplierThroughExactFormulaReceiptUndoRedo(double fact,bool donorSupplier,bool replace)
    {
        var s=Row(true,true,donorSupplier?17L:null);
        s=s with {RetainedPlan=s.RetainedPlan! with {FactPrice=7.25d}};
        var t=Row(false,true,17);
        t=t with {PurchasePrice=replace?8.125d:null,
            Formulas=replace?""" { "qty":"=1+1", "purchase_price":"=65/8" } """:null,
            RetainedPlan=t.RetainedPlan! with {FactPrice=fact}};
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a,SqlServerRateTransfer.NativeRateRow b) =>
            Snapshot(a,b,supplierTouchSlot:true);
        var before=Observe(s,t);
        Assert.True(before.HasOwnedPurchaseRatePair(11,21));
        Assert.False(before.NeedsSupplierSwitch(11,21));
        var preview=Assert.Single(RateTransfer.MakePreview(before.Data,[RateFields.PurchasePrice],overwrite:replace));
        Assert.Null(preview.SupplierChange);
        Assert.Equal((RateFields.PurchasePrice,17.25m),Assert.Single(preview.Changes));
        var cmd=before.PreparePurchaseRates([new(11,21,preview.Changes)],replace,Guid.NewGuid(),_session);
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal(SqlWriteEntity.Position,c.Target.Entity));
        Assert.Equal(replace?2:1,cmd.Intent.Changes.Count);
        foreach(var retained in new[]{s,t})
        {
            var key=new SqlWriteTarget(SqlWriteEntity.Procurement,retained.ProcurementId!.Value,"cost_price");
            Assert.Contains(new SqlWriteExpectation(key,SqlWriteValue.From(retained.RetainedPlan!.FactPrice)),cmd.Intent.Expectations);
            Assert.Contains(SqlPlainPositionRead.FieldScope(key,SqlWriteLockMode.Shared),cmd.PrepareScope(cmd.Intent).Requests);
            Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Equals(key));
        }
        cmd.RequireCurrent(before);
        var target=t with {PurchasePrice=17.25d,Formulas=replace?
            (string?)SqlFormulaKeyEvidence.Patch(SqlWriteValue.From(t.Formulas),"purchase_price",
                SqlFormulaKeyEvidence.Read(SqlWriteValue.From(t.Formulas),"purchase_price"),SqlWriteValue.From(null)).Value:null};
        var after=Observe(s,target);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after));
        Assert.Null(receipt.GeneratedIdentity); // no supplier/plan insertion or touch occurred
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,target}}));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after);
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before));
        Assert.True(undo.MatchesTargetReadbackRows(undone,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,t}}));
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone));
        redo.RequireCurrent(before); Assert.Equal(cmd.Intent.Changes.Count,redo.RequireResult(before,after).Length);
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.Unconfirmed)));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(Observe(s with {RetainedPlan=s.RetainedPlan! with {FactPrice=7.25000000001d}},t)));
        foreach(double? drift in new double?[]{null,Math.BitIncrement(fact),fact==0d?BitConverter.Int64BitsToDouble(long.MinValue):0d})
        {
            var changed=target with {RetainedPlan=target.RetainedPlan! with {FactPrice=drift}};
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(before,Observe(s,changed)));
            Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,changed}}));
            Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(s,changed)));
        }
        // Existing fact is not a new supplier-assignment privilege, even with a
        // protected touch slot and explicit overwrite confirmation.
        var conflicting=s with {Supplier=18,RetainedPlan=s.RetainedPlan! with {SupplierName="Другой"}};
        Assert.True(Observe(conflicting,t).HasOwnedPurchaseRatePair(11,21));
        Assert.False(Snapshot(conflicting,t).HasOwnedPurchaseRatePair(11,21));
        Assert.Throws<SqlWriteDependencyException>(()=>Observe(conflicting,t).PreparePurchaseRates(
            [new(11,21,preview.Changes,"Не выбран")],true,Guid.NewGuid(),_session));
        var switched=Observe(conflicting,t).PreparePurchaseRates(
            [new(11,21,preview.Changes,"Другой")],true,Guid.NewGuid(),_session);
        Assert.Contains(switched.Intent.Changes,c=>c.Target.Field=="supplier_id" && c.Desired.MatchesNative(18L));
        Assert.DoesNotContain(switched.Intent.Changes,c=>c.Target.Field=="cost_price");
        Assert.False(Observe(s,t with {PlannedPurchaseEligible=false}).HasOwnedPurchaseRatePair(11,21));
    }

    [Fact]
    public void FillBlankPlanFromDifferentSupplierKeepsBothAssignmentsFactHistoryAndOwnUndo()
    {
        var s=Row(true,true,17);
        var t=Row(false,true,18);
        t=t with { RetainedPlan=t.RetainedPlan! with { SupplierName="Другой",FactPrice=12d,HistoryProof=new string('a',64) } };
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a,SqlServerRateTransfer.NativeRateRow b) =>
            Snapshot(a,b,supplierTouchSlot:true,targetCompany:7);
        var before=Observe(s,t);
        var pair=Assert.Single(RateTransfer.MakePreview(before.Data,[RateFields.PurchasePrice],false));
        Assert.True(before.HasOwnedPurchaseRatePair(11,21));
        Assert.True(before.KeepsReviewedSupplier(pair,false));
        Assert.Null(pair.SupplierChange);
        Assert.False(before.KeepsReviewedSupplier(pair,true));
        Assert.False(before.KeepsReviewedSupplier(pair with { Target=pair.Target! with { SupplierId=99 } },false));
        Assert.Throws<SqlWriteDependencyException>(()=>before.PreparePurchaseRates([new(11,21,pair.Changes)],true,Guid.NewGuid(),_session));
        var command=Prepare(before);
        command.RequireCurrent(before);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position,21,"purchase_price"),Assert.Single(command.Intent.Changes).Target);
        var afterRow=t with {PurchasePrice=17.25d};
        var after=Observe(s,afterRow);
        var receipt=new SqlWriteReceipt(command.Intent,command.RequireResult(before,after));
        Assert.Null(receipt.GeneratedIdentity);
        Assert.True(command.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,afterRow}}));
        var undo=command.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after);
        var inverseReceipt=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before));
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,inverseReceipt));
        redo.RequireCurrent(before);
        Assert.Single(redo.RequireResult(before,after));
        foreach(var changed in new[]{afterRow with {Supplier=19},afterRow with {UpdatedAt=Stamp.AddTicks(1)},
            afterRow with {RetainedPlan=afterRow.RetainedPlan! with {FactPrice=13d}},
            afterRow with {RetainedPlan=afterRow.RetainedPlan! with {HistoryProof=new string('b',64)}}})
        {
            Assert.Throws<SqlWriteDependencyException>(()=>command.RequireResult(before,Observe(s,changed)));
            Assert.False(command.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,changed}}));
            Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(s,changed)));
        }
        var sameName=Observe(s,t with {RetainedPlan=t.RetainedPlan! with {SupplierName=s.RetainedPlan!.SupplierName}});
        var ambiguous=Assert.Single(RateTransfer.MakePreview(sameName.Data,[RateFields.PurchasePrice],false));
        Assert.False(sameName.KeepsReviewedSupplier(ambiguous,false));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(sameName));
        Assert.False(sameName.KeepsReviewedSupplier(ambiguous,true,preserveSuppliers:true));
        Assert.Throws<SqlWriteDependencyException>(()=>sameName.PreparePurchaseRates([new(11,21,ambiguous.Changes)],true,Guid.NewGuid(),_session,preserveSuppliers:true));
    }

    [Theory]
    [InlineData(true,18L)]
    [InlineData(true,null)]
    [InlineData(false,null)]
    public void ExplicitPriceOnlyReplacesPlanWithoutAssigningOrChangingSupplier(bool existing,long? assigned)
    {
        var s=Row(true,true,17);
        var t=Row(false,existing,assigned) with {PurchasePrice=8.125d,
            Formulas=""" { "qty":"=1+1", "purchase_price":"=65/8" } """, PlanCreationForm=existing?null:"kp"};
        if(existing)t=t with {RetainedPlan=t.RetainedPlan! with {SupplierName=assigned.HasValue?"Другой":null,
            FactPrice=13.5d,HistoryProof=new string('a',64)}};
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a,SqlServerRateTransfer.NativeRateRow b) =>
            Snapshot(a,b,supplierTouchSlot:true,targetCompany:7);
        var before=Observe(s,t);
        var combined=Assert.Single(RateTransfer.MakePreview(before.Data,[RateFields.PurchasePrice],overwrite:true));
        Assert.NotNull(combined.SupplierChange);
        var pair=Assert.Single(RateTransfer.MakePreview(before.Data,[RateFields.PurchasePrice],overwrite:true,includeSuppliers:false));
        Assert.Null(pair.SupplierChange);
        Assert.Equal((RateFields.PurchasePrice,17.25m),Assert.Single(pair.Changes));
        Assert.False(before.KeepsReviewedSupplier(pair,true));
        Assert.True(before.KeepsReviewedSupplier(pair,true,preserveSuppliers:true));
        Assert.Throws<SqlWriteDependencyException>(()=>before.PreparePurchaseRates([new(11,21,pair.Changes)],true,Guid.NewGuid(),_session));
        Assert.Throws<SqlWriteDependencyException>(()=>before.PreparePurchaseRates([new(11,21,pair.Changes,combined.SupplierChange)],true,Guid.NewGuid(),_session,preserveSuppliers:true));
        Assert.Throws<SqlWriteDependencyException>(()=>before.PreparePurchaseRates([new(11,21,pair.Changes)],false,Guid.NewGuid(),_session,preserveSuppliers:true));
        var cmd=before.PreparePurchaseRates([new(11,21,pair.Changes)],true,Guid.NewGuid(),_session,preserveSuppliers:true);
        Assert.Equal(new[]{"formula_purchase_price","purchase_price"},cmd.Intent.Changes.Select(c=>c.Target.Field).OrderBy(f=>f).ToArray());
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal(SqlWriteEntity.Position,c.Target.Entity));
        cmd.RequireCurrent(before);
        var afterRow=t with{PurchasePrice=17.25d,Formulas=(string?)SqlFormulaKeyEvidence.Patch(SqlWriteValue.From(t.Formulas),"purchase_price",
            SqlFormulaKeyEvidence.Read(SqlWriteValue.From(t.Formulas),"purchase_price"),SqlWriteValue.From(null)).Value};
        var after=Observe(s,afterRow);var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after));
        Assert.Null(receipt.GeneratedIdentity);
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,afterRow}}));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after);
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before));
        Assert.True(undo.MatchesTargetReadbackRows(undone,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,t}}));
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone));
        redo.RequireCurrent(before);Assert.Equal(2,redo.RequireResult(before,after).Length);
        // A newly assigned supplier or a newly created procurement row is a
        // peer mutation, even when the recipient price itself is unchanged.
        var peer=afterRow with {Supplier=19,ProcurementId=existing?t.ProcurementId:999,UpdatedAt=Stamp,UpdatedBy="peer",
            RetainedPlan=new("Шкаф","Peer")};
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(before,Observe(s,peer)));
        Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,peer}}));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(s,peer)));
        if(existing)
        {
            var drift=afterRow with {RetainedPlan=afterRow.RetainedPlan! with{FactPrice=14.5d}};
            Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(s,drift)));
        }
        var equal=Assert.Single(RateTransfer.MakePreview(after.Data,[RateFields.PurchasePrice],overwrite:true,includeSuppliers:false));
        Assert.False(equal.HasChanges);Assert.Null(equal.SupplierChange);
        Assert.Throws<SqlWriteDependencyException>(()=>after.PreparePurchaseRates([new(11,21,equal.Changes)],true,Guid.NewGuid(),_session,preserveSuppliers:true));
    }

    [Fact]
    public void ExistingPurchaseHistoryDoesNotRelaxCreationOrChangeOtherCleanPlanWriters()
    {
        var clean=SqlServerRateTransfer.PlannedPurchaseEligibility;
        var retained=SqlServerRateTransfer.TransferPurchaseEligibility;
        Assert.Contains("pr.cost_price IS NULL",SqlServerRateTransfer.RetainedBuyPlanTuple);
        Assert.Contains("DATALENGTH(pr.invoice_ref)=0",clean);
        Assert.Contains("pr.paid_date IS NULL AND pr.due_date IS NULL",clean);
        Assert.Contains("pr.id IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.movements",retained);
        Assert.Contains("pr.cost_price IS NULL OR pr.cost_price>=0",retained);
        Assert.Contains("sl.position_id=p.id",retained);
        Assert.Contains("allocated.stage_src=p.id",retained);
        Assert.Contains("m.position_id=p.id",retained);
        Assert.Contains("al.position_id=p.id",retained);
        var source=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerRateTransfer.Owned.cs");
        var readback=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerRateTransfer.OwnedReadback.cs");
        Assert.Contains("+ TransferPurchaseEligibility +",source);
        Assert.Contains("END,pr.cost_price",source);
        Assert.Contains("reader.GetDouble(names+2)",source);
        Assert.Contains("+ TransferPurchaseEligibility +",readback);
        var writer=AppResourceSource.ReadSource("../GmcSmeta.Core/Db/SqlServerRateTransfer.OwnedCommand.cs");
        Assert.Contains("SupplierTouchSlot &&",writer);
        Assert.Contains("pr.note,pr.buy_name",source);
        Assert.Contains("ORDER BY m.id FOR JSON PATH,INCLUDE_NULL_VALUES",source);
        Assert.Contains("ORDER BY sl.id FOR JSON PATH,INCLUDE_NULL_VALUES",source);
        Assert.Contains("SqlWriteValue.From(a.RetainedPlan.FactPrice).MatchesNative(b.RetainedPlan!.FactPrice)",writer);
        var cleanPlan=new SqlServerRateTransfer.RetainedRatePlan("Кран","Завод");
        var cleanJson=System.Text.Json.JsonSerializer.Serialize(cleanPlan);
        Assert.DoesNotContain("FactPrice",cleanJson);
        Assert.Contains("FactPrice",System.Text.Json.JsonSerializer.Serialize(cleanPlan with {FactPrice=0d}));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetainedBatchChecksEveryPlanAndCannotPublishOrUndoHalfOfIt(bool pricesOnly)
    {
        var s=Row(true,true,17); var t=Row(false,true,pricesOnly?18:17);
        if(pricesOnly)t=t with {PurchasePrice=8d,RetainedPlan=t.RetainedPlan! with{SupplierName="Другой",FactPrice=12d}};
        var s2=s with { Id=12,ProcurementId=112,RetainedPlan=new("Муфта","Завод") };
        var t2=t with { Id=22,ProcurementId=122,RetainedPlan=t.RetainedPlan! with{ItemName="Муфта"} };
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a,SqlServerRateTransfer.NativeRateRow b)
        {
            var basis=Snapshot(s,a,supplierTouchSlot:pricesOnly); var source=basis.Data.Source; var target=basis.Data.Target;
            RateRow Second(RateRow first,SqlServerRateTransfer.NativeRateRow n) => first with {
                Id=(int)n.Id,Lineage=(int)n.Id,Name="Муфта", Prices=[null,null,(decimal?)n.PurchasePrice,null] };
            return new(Nonce,_epoch,new(source with { Rows=[source.Rows[0],Second(source.Rows[0],s2)] },
                target with { Rows=[target.Rows[0],Second(target.Rows[0],b)] },[]),true,
                [s,s2,a,b],101,202,reviewedObjects:new(101,202),supplierTouchSlot:pricesOnly);
        }
        var before=Observe(t,t2);
        var cmd=before.PreparePurchaseRates([new(11,21,[(RateFields.PurchasePrice,17.25m)]),
            new(12,22,[(RateFields.PurchasePrice,17.25m)])],pricesOnly,Guid.NewGuid(),_session,preserveSuppliers:pricesOnly);
        Assert.Equal(2,cmd.Intent.Changes.Count); Assert.Equal(cmd.Intent.OperationId,cmd.Intent.AtomicGroupId);
        var post1=t with { PurchasePrice=17.25d }; var post2=t2 with { PurchasePrice=17.25d };
        var after=Observe(post1,post2);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(before,Observe(post1,t2)));
        Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,post1}}));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after); Assert.Equal(2,undo.RequireResult(after,before).Length);
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(post1,post2 with { ProcurementId=999 })));
    }

    [Fact]
    public void ConflictInvoiceAndAnyRetainedMetadataDriftCannotBecomeAPriceOnlySuccess()
    {
        var s=Row(true,true,17); var t=Row(false,true,17);
        var original=Snapshot(s,t); var cmd=Prepare(original);
        foreach (var invalid in new[]{t with { Supplier=18 },t with { RetainedPlan=null },t with { UpdatedAt=null },
            t with { PlannedPurchaseEligible=false },t with { Parent=7 },t with { StageSource=7 },
            t with { RetainedPlan=new("Кран","Другой") }, t with { Formulas="""{"purchase_price":"=2*4"}""" }})
            Assert.Throws<SqlWriteDependencyException>(()=>Prepare(Snapshot(s,invalid)));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(Snapshot(s,t,protectedPrice:true)));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(Snapshot(s,t,reviewedSupplier:18)));
        Assert.Throws<SqlWriteDependencyException>(()=>Prepare(Snapshot(s with { RetainedPlan=new("Другой","Завод") },t)));
        var target=t with { PurchasePrice=17.25d }; var after=Snapshot(s,target);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(original,after));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        foreach (var dirty in new[]{target with { ProcurementId=999 },target with { UpdatedAt=Stamp.AddTicks(1) },
            target with { UpdatedBy="Другой" },target with { Supplier=18 },target with { RetainedPlan=new("Кран","Новое имя") },
            target with { RetainedPlan=null,PlannedPurchaseEligible=false }})
        {
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(original,Snapshot(s,dirty)));
            Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,dirty}}));
            Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Snapshot(s,dirty)));
        }
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(Snapshot(s with { UpdatedBy="Чужой" },t)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(18L)]
    [InlineData(18L,0d)]
    [InlineData(null,28.125d)]
    public void KnownSupplierAndPriceUseOneReceiptWithExactNativeTouchThroughUndoRedo(long? formerSupplier,double? fact=null)
    {
        var s=Row(true,true,17);
        var history=fact.HasValue?new string('A',64):null;
        if(history is not null) s=s with {RetainedPlan=s.RetainedPlan! with {FactPrice=7.25d,HistoryProof=history}};
        var t=Row(false,true,formerSupplier) with { PurchasePrice=8d,
            RetainedPlan=new("Кран",formerSupplier is null?null:"Прежний",fact,history),UpdatedAt=Stamp.AddTicks(3),UpdatedBy="До" };
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow target) => Snapshot(s,target,supplierTouchSlot:true);
        var before=Observe(t);
        Assert.False(Snapshot(s,t).HasOwnedPurchaseRatePair(11,21));
        Assert.True(before.HasOwnedPurchaseRatePair(11,21));
        var pair=Assert.Single(RateTransfer.MakePreview(before.Data,[RateFields.PurchasePrice],overwrite:true));
        Assert.Equal("Завод",pair.SupplierChange);
        Assert.Throws<SqlWriteDependencyException>(()=>before.PreparePurchaseRates([new(11,21,pair.Changes)],true,Guid.NewGuid(),_session));
        var cmd=before.PreparePurchaseRates([new(11,21,pair.Changes,pair.SupplierChange)],true,Guid.NewGuid(),_session);
        var supplier=Assert.Single(cmd.Intent.Changes.Where(c=>c.Target.Entity==SqlWriteEntity.Procurement));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Procurement,121,"supplier_id"),supplier.Target);
        Assert.Equal(SqlWriteValue.From(formerSupplier),supplier.Expected);
        Assert.Equal(SqlWriteValue.From(17L),supplier.Desired);
        cmd.RequireCurrent(before);
        var touch=new SqlServerRateTransfer.ProcurementTouch(Stamp.AddTicks(91),"Записал");
        var changed=t with { PurchasePrice=17.25d,Supplier=17,RetainedPlan=t.RetainedPlan! with { SupplierName="Завод" },UpdatedAt=touch.At,UpdatedBy=touch.By };
        var after=Observe(changed);
        var payload=cmd.EncodeSupplierTouches(Touches(touch));
        Assert.Equal(touch,cmd.DecodeSupplierTouches(payload,new(cmd.Intent))[21]);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after,Touches(touch))){GeneratedIdentity=payload};
        var rows=new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,changed}};
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,rows));
        var recovered=new SqlWriteReceipt(cmd.Intent,receipt.Changes);
        Assert.False(cmd.MatchesTargetReadbackRows(recovered,rows)); // touch must be read from durable journal
        Assert.True(cmd.MatchesTargetReadbackRows(recovered,rows,Touches(touch)));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,recovered));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(after));
        undo.RequireCurrent(after,Touches(touch));
        var oldTouch=new SqlServerRateTransfer.ProcurementTouch(t.UpdatedAt!.Value,t.UpdatedBy!);
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before,Touches(oldTouch))){GeneratedIdentity=undo.EncodeSupplierTouches(Touches(oldTouch))};
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone));
        redo.RequireCurrent(before,Touches(oldTouch));
        Assert.Throws<InvalidDataException>(()=>redo.DecodeSupplierTouches(payload,new(redo.Intent)));
        foreach(var dirty in new[]{changed with { RetainedPlan=changed.RetainedPlan! with { HistoryProof=new string('B',64) } },
            changed with { RetainedPlan=changed.RetainedPlan! with { FactPrice=0.000000001d } },
            changed with { UpdatedAt=touch.At.AddTicks(1) },changed with { UpdatedBy="Коллега" },
            changed with { ProcurementId=999 },changed with { Supplier=55 },changed with { RetainedPlan=new("Кран","Другое имя") },
            changed with { PlannedPurchaseEligible=false }})
        {
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(before,Observe(dirty),Touches(touch)));
            Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,dirty}}));
            Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(dirty),Touches(touch)));
        }
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(Snapshot(s with { UpdatedBy="Чужой" },t,supplierTouchSlot:true)));
        Assert.False(Snapshot(s,Row(false,false),supplierTouchSlot:true).HasOwnedPurchaseRatePair(11,21));
    }

    [Theory]
    [InlineData(true,null,false)]
    [InlineData(true,18L,true)]
    [InlineData(false,null,false)]
    [InlineData(false,null,true)]
    public void EqualReviewedPurchaseTransfersOnlySupplierAndPreservesExactNativePriceAndFormula(bool existing,long? former,bool formula)
    {
        var s=Row(true,true,17);
        var t=Row(false,existing,former) with {
            PurchasePrice=formula?17.25d:17.25000012d,
            Formulas=formula?"""{"purchase_price":"=69/4","qty":"=2+2"}""":"""{"qty":"=2+2"}""",
            RetainedPlan=existing?new("Кран",former is null?null:"Старый"):null,
            PlanCreationForm=existing?null:"kp"
        };
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow target)=>Snapshot(s,target,supplierTouchSlot:true);
        var before=Observe(t);
        Assert.True(before.HasOwnedSupplierOnlyPair(11,21));
        var overwrite=former.HasValue;
        var pair=Assert.Single(RateTransfer.MakePreview(before.Data,[RateFields.PurchasePrice],overwrite:overwrite));
        Assert.Empty(pair.Changes); Assert.Equal("Завод",pair.SupplierChange);
        Assert.Throws<SqlWriteDependencyException>(()=>before.PreparePurchaseRates([new(11,21,[])],overwrite,Guid.NewGuid(),_session));
        if(overwrite) Assert.Throws<SqlWriteDependencyException>(()=>before.PreparePurchaseRates([new(11,21,[],pair.SupplierChange)],false,Guid.NewGuid(),_session));
        var cmd=before.PreparePurchaseRates([new(11,21,pair.Changes,pair.SupplierChange)],overwrite,Guid.NewGuid(),_session);
        Assert.Equal(SqlServerRateTransfer.SupplierTarget(t),Assert.Single(cmd.Intent.Changes).Target);
        var price=new SqlWriteTarget(SqlWriteEntity.Position,21,"purchase_price");
        var key=new SqlWriteTarget(SqlWriteEntity.Position,21,"formula_purchase_price");
        Assert.Contains(new SqlWriteExpectation(price,SqlWriteValue.From(t.PurchasePrice)),cmd.Intent.Expectations);
        Assert.Contains(new SqlWriteExpectation(key,SqlWriteValue.From(t.Value("formula_purchase_price"))),cmd.Intent.Expectations);
        Assert.Contains(SqlPlainPositionRead.FieldScope(price,SqlWriteLockMode.Shared),cmd.PrepareScope(cmd.Intent).Requests);
        Assert.Contains(SqlPlainPositionRead.FieldScope(key,SqlWriteLockMode.Shared),cmd.PrepareScope(cmd.Intent).Requests);
        cmd.RequireCurrent(before);
        var touch=new SqlServerRateTransfer.ProcurementTouch(Stamp.AddTicks(8),"Записал",existing?null:901L);
        var post=t with { ProcurementId=touch.Id??t.ProcurementId,Supplier=17,RetainedPlan=s.RetainedPlan,UpdatedAt=touch.At,UpdatedBy=touch.By };
        var after=Observe(post);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after,Touches(touch))){GeneratedIdentity=cmd.EncodeSupplierTouches(Touches(touch))};
        var rows=new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,post}};
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,rows));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,receipt));
        undo.RequireCurrent(after,Touches(touch));
        // Even a hidden-bit price edit or equivalent-valued formula edit is
        // a peer change of the purchase associated with this supplier.
        var changedPrice=post with { PurchasePrice=Math.BitIncrement(post.PurchasePrice!.Value) };
        var changedFormula=post with { Formulas="""{"purchase_price":"=17.25","qty":"=2+2"}""" };
        foreach(var changed in new[]{changedPrice,changedFormula})
        {
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(before,Observe(changed),Touches(touch)));
            Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,changed}}));
            Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(changed),Touches(touch)));
        }
        // Unrelated formula keys don't become owned merely because the
        // supplier changed, and are neither overwritten nor put in receipt.
        var peerFormula=formula?"""{"purchase_price":"=69/4","qty":"=3+3"}""":"""{"qty":"=3+3"}""";
        undo.RequireCurrent(Observe(post with { Formulas=peerFormula }),Touches(touch));
        var restored=existing?new SqlServerRateTransfer.ProcurementTouch(t.UpdatedAt!.Value,t.UpdatedBy!):touch;
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before,Touches(restored))){GeneratedIdentity=undo.EncodeSupplierTouches(Touches(restored))};
        Assert.True(undo.MatchesTargetReadbackRows(undone,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,t}}));
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone));
        redo.RequireCurrent(before,Touches(restored));
        var next=touch with { At=Stamp.AddTicks(15),Id=existing?null:950L };
        var redoneRow=post with { ProcurementId=next.Id??t.ProcurementId,UpdatedAt=next.At };
        var redone=new SqlWriteReceipt(redo.Intent,redo.RequireResult(before,Observe(redoneRow),Touches(next))){GeneratedIdentity=redo.EncodeSupplierTouches(Touches(next))};
        Assert.True(redo.MatchesTargetReadbackRows(redone,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,redoneRow}}));
        Assert.False(Observe(t with { PurchasePrice=16d }).HasOwnedSupplierOnlyPair(11,21));
        Assert.False(Observe(t with { PlannedPurchaseEligible=false }).HasOwnedSupplierOnlyPair(11,21));
    }

    [Theory]
    [InlineData(false,false,false)]
    [InlineData(true,false,false)]
    [InlineData(false,true,false)]
    [InlineData(true,true,false)]
    [InlineData(false,true,true)]
    [InlineData(true,false,true)]
    public void MixedAndNewSupplierPlansShareOneOrderedReceiptAndAtomicInverse(bool createFirst,bool createSecond,bool supplierOnlyFirst)
    {
        var s1=Row(true,true,17);
        var s2=Row(true,true,27) with { Id=12,ProcurementId=112,RetainedPlan=new("Муфта","Завод 2"),PurchasePrice=21d,Formulas=null };
        var t1=Row(false,true,18) with { RetainedPlan=new("Кран","Старый"),PurchasePrice=supplierOnlyFirst?17.25d:8d };
        var t2=Row(false,true) with { Id=22,ProcurementId=122,RetainedPlan=new("Муфта",null),UpdatedAt=Stamp.AddTicks(3) };
        SqlServerRateTransfer.NativeRateRow Absent(SqlServerRateTransfer.NativeRateRow row)=>row with {
            ProcurementId=null,Supplier=null,RetainedPlan=null,UpdatedAt=null,UpdatedBy=null,PlanCreationForm="kp" };
        if(createFirst) t1=Absent(t1);
        if(createSecond) t2=Absent(t2);
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a,SqlServerRateTransfer.NativeRateRow b)
        {
            var basis=Snapshot(s1,a,supplierTouchSlot:true);
            RateRow Second(RateRow first,SqlServerRateTransfer.NativeRateRow n)=>first with {
                Id=(int)n.Id,Lineage=(int)n.Id,Name="Муфта",Prices=[null,null,(decimal?)n.PurchasePrice,null],
                Formulas=n.Formulas??"",SupplierId=n.Supplier,Supplier=n.RetainedPlan?.SupplierName??"" };
            var data=new TransferData(basis.Data.Source with { Rows=[basis.Data.Source.Rows.Single(),Second(basis.Data.Source.Rows.Single(),s2)] },
                basis.Data.Target with { Rows=[basis.Data.Target.Rows.Single(),Second(basis.Data.Target.Rows.Single(),b)] },[]);
            return new(Nonce,_epoch,data,true,[s1,s2,a,b],101,202,reviewedObjects:new(101,202),supplierTouchSlot:true);
        }
        var original=Observe(t1,t2);
        var pairs=RateTransfer.MakePreview(original.Data,[RateFields.PurchasePrice],overwrite:true);
        Assert.Equal(2,pairs.Count(p=>p.SupplierChange is not null));
        Assert.Equal(supplierOnlyFirst?1:2,pairs.Count(p=>p.Changes.Length==1));
        var selected=pairs.AsEnumerable().Reverse().Select(p=>new SqlServerRateTransfer.OwnedOriginal.RateSelection(p.Source.Id,p.Target!.Id,p.Changes,p.SupplierChange)).ToArray();
        var cmd=original.PreparePurchaseRates(selected,true,Guid.NewGuid(),_session);
        Assert.Equal(supplierOnlyFirst?3:4,cmd.Intent.Changes.Count);
        Assert.Equal((createFirst?0:1)+(createSecond?0:1),cmd.Intent.Changes.Count(c=>c.Target.Entity==SqlWriteEntity.Procurement));
        foreach(var target in new[]{t1,t2}.Where(row=>row.ProcurementId is null))
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position,target.Id,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),cmd.PrepareScope(cmd.Intent).Requests);
        Assert.Equal(cmd.Intent.OperationId,cmd.Intent.AtomicGroupId);
        cmd.RequireCurrent(original);
        var touch1=new SqlServerRateTransfer.ProcurementTouch(Stamp.AddTicks(17),"Записал",createFirst?901L:null);
        var touch2=new SqlServerRateTransfer.ProcurementTouch(Stamp.AddTicks(27),"Записал",createSecond?902L:null);
        var touches=new Dictionary<long,SqlServerRateTransfer.ProcurementTouch>{{22,touch2},{21,touch1}};
        var post1=t1 with { PurchasePrice=17.25d,Supplier=17,ProcurementId=touch1.Id??t1.ProcurementId,RetainedPlan=s1.RetainedPlan,UpdatedAt=touch1.At,UpdatedBy=touch1.By };
        var post2=t2 with { PurchasePrice=21d,Supplier=27,ProcurementId=touch2.Id??t2.ProcurementId,RetainedPlan=s2.RetainedPlan,UpdatedAt=touch2.At,UpdatedBy=touch2.By };
        var after=Observe(post1,post2);
        var payload=cmd.EncodeSupplierTouches(touches);
        var decoded=cmd.DecodeSupplierTouches(payload,new(cmd.Intent));
        Assert.Equal(touch1,decoded[21]); Assert.Equal(touch2,decoded[22]);
        var badPadding=(byte[])payload.Clone();
        var firstPadding=SqlWriteGeneratedIds.PayloadBytes(2)+sizeof(long)+sizeof(int)+touch1.By.Length*sizeof(ushort);
        badPadding[firstPadding]=1;
        Assert.Throws<InvalidDataException>(()=>cmd.DecodeSupplierTouches(badPadding,new(cmd.Intent)));
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(original,after,touches)){GeneratedIdentity=payload};
        var rows=new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,post1},{22,post2}};
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,rows));
        var recovered=new SqlWriteReceipt(cmd.Intent,receipt.Changes);
        Assert.False(cmd.MatchesTargetReadbackRows(recovered,rows));
        Assert.True(cmd.MatchesTargetReadbackRows(recovered,rows,touches));
        var incomplete=new Dictionary<long,SqlServerRateTransfer.ProcurementTouch>{{21,touch1}};
        Assert.Throws<InvalidDataException>(()=>cmd.EncodeSupplierTouches(incomplete));
        Assert.False(cmd.MatchesTargetReadbackRows(recovered,rows,incomplete));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireResult(original,after,incomplete));
        var badIds=(byte[])payload.Clone();
        var ids=SqlWriteGeneratedIds.PayloadBytes(2)-2*sizeof(long);
        BitConverter.GetBytes(post2.ProcurementId!.Value).CopyTo(badIds,ids); BitConverter.GetBytes(post1.ProcurementId!.Value).CopyTo(badIds,ids+sizeof(long));
        if(createFirst && createSecond)
        {
            var swapped=cmd.DecodeSupplierTouches(badIds,new(cmd.Intent));
            Assert.False(cmd.MatchesTargetReadbackRows(recovered,rows,swapped));
        }
        else Assert.Throws<InvalidDataException>(()=>cmd.DecodeSupplierTouches(badIds,new(cmd.Intent)));
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,recovered));
        Assert.Equal(2,undo.Intent.Expectations.Count(e=>e.Target.Field=="transfer_touch_operation"));
        undo.RequireCurrent(after,touches);
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(after,incomplete));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(post1,post2 with { UpdatedAt=touch2.At.AddTicks(1) }),touches));
        Assert.False(cmd.MatchesTargetReadbackRows(receipt,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,post1},{22,post2 with { Supplier=98 }}}));
        var restored=new Dictionary<long,SqlServerRateTransfer.ProcurementTouch>{
            {21,createFirst?touch1:new(t1.UpdatedAt!.Value,t1.UpdatedBy!)},
            {22,createSecond?touch2:new(t2.UpdatedAt!.Value,t2.UpdatedBy!)}};
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,original,restored)){GeneratedIdentity=undo.EncodeSupplierTouches(restored)};
        Assert.True(undo.MatchesTargetReadbackRows(undone,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,t1},{22,t2}}));
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone));
        redo.RequireCurrent(original,restored);
        Assert.Throws<InvalidDataException>(()=>redo.DecodeSupplierTouches(payload,new(redo.Intent)));
        var dirty=Absent(t2) with { PlanCreationForm=null };
        Assert.Throws<SqlWriteDependencyException>(()=>Observe(t1,dirty).PreparePurchaseRates(selected,true,Guid.NewGuid(),_session));
        var redoTouch1=touch1 with { At=Stamp.AddTicks(71),Id=createFirst?951L:null };
        var redoTouch2=touch2 with { At=Stamp.AddTicks(72),Id=createSecond?952L:null };
        var redone1=post1 with { UpdatedAt=redoTouch1.At,ProcurementId=redoTouch1.Id??t1.ProcurementId };
        var redone2=post2 with { UpdatedAt=redoTouch2.At,ProcurementId=redoTouch2.Id??t2.ProcurementId };
        var redoTouches=new Dictionary<long,SqlServerRateTransfer.ProcurementTouch>{{21,redoTouch1},{22,redoTouch2}};
        var redone=new SqlWriteReceipt(redo.Intent,redo.RequireResult(original,Observe(redone1,redone2),redoTouches)){GeneratedIdentity=redo.EncodeSupplierTouches(redoTouches)};
        Assert.True(redo.MatchesTargetReadbackRows(redone,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,redone1},{22,redone2}}));
    }

    [Theory]
    [InlineData("",false,null)]
    [InlineData("kp",true,null)]
    [InlineData("",false,79L)]
    [InlineData("kp",true,79L)]
    public void FirstSupplierAndPriceUseGeneratedProcurementProofAndDeleteOnlyThatPlan(string form,bool replace,long? company)
    {
        var s=Row(true,true,17); var t=Row(false,false) with { PlanCreationForm=form,PurchasePrice=replace?8d:null };
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow target)=>Snapshot(s,target,supplierTouchSlot:true,targetCompany:company);
        var before=Observe(t);
        Assert.True(before.HasOwnedPurchaseRatePair(11,21));
        Assert.False(Snapshot(s,t,supplierTouchSlot:true,targetCompany:0).HasOwnedPurchaseRatePair(11,21));
        Assert.Equal("Завод",before.Data.Source.Rows.Single().Supplier); // exact native preview, no directory re-query
        Assert.False(Snapshot(s,t).HasOwnedPurchaseRatePair(11,21));
        Assert.False(Observe(t with { PlanCreationForm=null }).HasOwnedPurchaseRatePair(11,21));
        var pair=Assert.Single(RateTransfer.MakePreview(before.Data,[RateFields.PurchasePrice],overwrite:replace));
        Assert.Equal("Завод",pair.SupplierChange);
        var cmd=before.PreparePurchaseRates([new(11,21,pair.Changes,pair.SupplierChange)],replace,Guid.NewGuid(),_session);
        var supplier=Assert.Single(cmd.Intent.Changes.Where(c=>c.Target.Field=="material_supplier_creation"));
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Position,21,"material_supplier_creation"),supplier.Target);
        Assert.Null(supplier.Expected.Value); Assert.Equal(17L,supplier.Desired.Value);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position,21,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),cmd.PrepareScope(cmd.Intent).Requests);
        cmd.RequireCurrent(before);
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.RequireCurrent(Snapshot(s,t,supplierTouchSlot:true,targetCompany:80)));
        var touch=new SqlServerRateTransfer.ProcurementTouch(Stamp.AddTicks(14),"Записал",901);
        var created=t with { PurchasePrice=17.25,ProcurementId=901,Supplier=17,UpdatedAt=touch.At,UpdatedBy=touch.By,RetainedPlan=new("Кран","Завод") };
        var after=Observe(created);
        var receipt=new SqlWriteReceipt(cmd.Intent,cmd.RequireResult(before,after,Touches(touch))){GeneratedIdentity=cmd.EncodeSupplierTouches(Touches(touch))};
        Assert.Equal(touch,cmd.DecodeSupplierTouches(receipt.GeneratedIdentity!,new(cmd.Intent))[21]);
        var post=new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,created}};
        Assert.True(cmd.MatchesTargetReadbackRows(receipt,post));
        var recovered=new SqlWriteReceipt(cmd.Intent,receipt.Changes);
        Assert.False(cmd.MatchesTargetReadbackRows(recovered,post));
        Assert.True(cmd.MatchesTargetReadbackRows(recovered,post,Touches(touch))); // loaded durable artifact
        var undo=cmd.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,recovered));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(after));
        undo.RequireCurrent(after,Touches(touch));
        var undone=new SqlWriteReceipt(undo.Intent,undo.RequireResult(after,before,Touches(touch))){GeneratedIdentity=undo.EncodeSupplierTouches(Touches(touch))};
        Assert.True(undo.MatchesTargetReadbackRows(undone,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,t}}));
        Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireResult(after,before,Touches(touch with { Id=902 })));
        foreach(var changed in new[]{created with { ProcurementId=902 },created with { UpdatedAt=touch.At.AddTicks(1) },
            created with { Supplier=22 },created with { RetainedPlan=new("Кран","Другой") },created with { PlannedPurchaseEligible=false }})
            Assert.Throws<SqlWriteDependencyException>(()=>undo.RequireCurrent(Observe(changed),Touches(touch)));
        var redo=undo.CreateInverse(Guid.NewGuid(),_session,new(SqlWriteExecutionState.ConfirmedApplied,undone));
        redo.RequireCurrent(before,Touches(touch));
        var newTouch=new SqlServerRateTransfer.ProcurementTouch(Stamp.AddTicks(91),"Записал",950);
        var newTarget=created with { ProcurementId=newTouch.Id,UpdatedAt=newTouch.At,UpdatedBy=newTouch.By };
        Assert.Throws<SqlWriteDependencyException>(()=>redo.RequireCurrent(Observe(created),Touches(touch)));
        var redone=new SqlWriteReceipt(redo.Intent,redo.RequireResult(before,Observe(newTarget),Touches(newTouch))){GeneratedIdentity=redo.EncodeSupplierTouches(Touches(newTouch))};
        Assert.Equal(newTouch,redo.DecodeSupplierTouches(redone.GeneratedIdentity!,new(redo.Intent))[21]);
        Assert.True(redo.MatchesTargetReadbackRows(redone,new Dictionary<long,SqlServerRateTransfer.NativeRateRow>{{21,newTarget}}));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompanyFirstAssignmentUsesTheExistingIndependentRootRangesAndOnlyItsReceiptPlan(bool writing)
    {
        var before=SqlServerRateTransfer.OwnedCommand.CreationRootSql(true,writing,false);
        var after=SqlServerRateTransfer.OwnedCommand.CreationRootSql(true,writing,true);
        var independent=SqlFinancialGraphCommand.DirectCompanyQuantitySql(writing,exactPosition:true,rootIdentity:true).TrimEnd().TrimEnd(';');
        Assert.StartsWith(independent+" AND ",before);
        Assert.Equal(before.Replace("WHERE pr.position_id=p.id)","WHERE pr.position_id=p.id AND pr.id<>@retainedRootPlan)"),after);
        foreach(var predicate in new[]{"c.company_id=@company","c.object_id=@object","p.id=@position",
            "p.system_id,p.name,p.unit,c.form","sy.stage_sys_src IS NULL","p.parent_id IS NULL",
            "linked.stage_of=c.id","linked.base_contract_id=c.id","al.position_id=p.id",
            "sl.position_id=p.id","mv.position_id=p.id","DATALENGTH(p.name) BETWEEN 2 AND 512"})
            Assert.Contains(predicate,before);
        Assert.DoesNotContain("@retainedRootPlan",before);
        var batch=SqlServerRateTransfer.OwnedCommand.CreationRootsSql(true,writing,true,2);
        Assert.Contains("(@position0,@procurement0),(@position1,@procurement1)",batch);
        Assert.Contains("CROSS APPLY ("+after.TrimEnd().TrimEnd(';')
            .Replace("@position","requested.position_id").Replace("@retainedRootPlan","requested.procurement_id"),batch);
        Assert.Contains("pr.id<>requested.procurement_id",batch);
        Assert.Contains("c.company_id IS NULL",SqlServerRateTransfer.OwnedCommand.CreationRootSql(false,writing,false));
        Assert.DoesNotContain("c.company_id=@company",SqlServerRateTransfer.OwnedCommand.CreationRootSql(false,writing,true));
        if(writing) Assert.Contains("WITH(UPDLOCK,HOLDLOCK)",before);
        else Assert.DoesNotContain("HOLDLOCK",before);
    }

    [Fact]
    public void CleanPlanShapeIncludesEveryNativeColumnAndIndexedNegativeWindows()
    {
        var sql=SqlServerRateTransfer.PlannedPurchaseEligibility;
        Assert.Contains(SqlServerRateTransfer.CanonicalRetainedBuyPlan,sql);
        Assert.Contains(SqlServerRateTransfer.RetainedBuyPlanTuple,SqlServerRateTransfer.CanonicalRetainedBuyPlan);
        Assert.Contains(SqlServerRateTransfer.RetainedBuyPlanNameEquality,SqlServerRateTransfer.CanonicalRetainedBuyPlan);
        Assert.DoesNotMatch(@"\bp\.name\b",SqlServerRateTransfer.RetainedBuyPlanTuple);
        Assert.Contains("sp.name",SqlServerRateTransfer.RetainedBuyPlanTuple);
        Assert.Contains("DATALENGTH(pr.buy_name)=DATALENGTH(p.name)",SqlServerRateTransfer.RetainedBuyPlanNameEquality);
        Assert.Contains("pr.buy_name COLLATE Latin1_General_100_BIN2=p.name COLLATE Latin1_General_100_BIN2",SqlServerRateTransfer.RetainedBuyPlanNameEquality);
        Assert.DoesNotContain("p.parent_id IS NULL",SqlServerRateTransfer.CanonicalRetainedBuyPlan);
        foreach (var field in new[]{"pr.source","pr.stage","pr.order_ref","pr.invoice_ref","pr.paid_date","pr.due_date","pr.cost_price",
            "pr.responsible","pr.replacement","pr.direct_to_site","pr.note","pr.buy_name","pr.updated_at","pr.updated_by","pr.supplier_id",
            "sp.name","child.parent_id=p.id","allocated.stage_src=p.id","al.position_id=p.id","m.position_id=p.id","sl.position_id=p.id"})
            Assert.Contains(field,sql);
        Assert.Contains("pr.cost_price IS NULL",sql); Assert.Contains("DATALENGTH(pr.invoice_ref)=0",sql);
        var indexes=SqlServerRateTransfer.PurchaseRateIndexedRangesSql;
        foreach (var key in new[]{"(N'suppliers',N'id',127,1)","(N'procurement',N'position_id',127,1)","(N'positions',N'parent_id',127,0)",
            "(N'positions',N'stage_src',127,0)","(N'movements',N'position_id',127,0)","(N'shipment_lines',N'position_id',127,0)","(N'act_lines',N'position_id',127,0)"})
            Assert.Contains(key,indexes);
        Assert.DoesNotContain("N'suppliers'",SqlServerRateTransfer.OwnedRateIndexedRangesSql);
        Assert.Contains("dbo.suppliers sp WITH (ROWLOCK,HOLDLOCK,FORCESEEK)",
            SqlServerRateTransfer.HoldRateTables("LEFT JOIN dbo.suppliers sp ON sp.id=pr.supplier_id"));
    }
}
