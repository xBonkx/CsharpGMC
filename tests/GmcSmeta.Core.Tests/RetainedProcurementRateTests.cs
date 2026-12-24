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
        bool protectedPrice=false,long? reviewedSupplier=null)
    {
        RateDocument Document(SqlServerRateTransfer.NativeRateRow r,bool donor)
        {
            var row=new RateRow((int)r.Id,(int)r.Id,"Кран","","шт",["ОВ"],"",null,"",null,1,[null,null,(decimal?)r.PurchasePrice,null],r.Formulas??"")
                { SupplierId=donor ? reviewedSupplier??r.Supplier : r.Supplier };
            return new(r.Owner,"КП "+r.Owner,r.Owner,(false,0),0,[row]);
        }
        return new(Nonce,_epoch,new(Document(s,true),Document(t,false),protectedPrice?[21]:[]),true,
            [s,t],101,202,reviewedObjects:new(101,202));
    }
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

    [Fact]
    public void RetainedBatchChecksEveryPlanAndCannotPublishOrUndoHalfOfIt()
    {
        var s=Row(true,true,17); var t=Row(false,true,17);
        var s2=s with { Id=12,ProcurementId=112,RetainedPlan=new("Муфта","Завод") };
        var t2=t with { Id=22,ProcurementId=122,RetainedPlan=new("Муфта","Завод") };
        SqlServerRateTransfer.OwnedOriginal Observe(SqlServerRateTransfer.NativeRateRow a,SqlServerRateTransfer.NativeRateRow b)
        {
            var basis=Snapshot(s,a); var source=basis.Data.Source; var target=basis.Data.Target;
            RateRow Second(RateRow first,SqlServerRateTransfer.NativeRateRow n) => first with {
                Id=(int)n.Id,Lineage=(int)n.Id,Name="Муфта", Prices=[null,null,(decimal?)n.PurchasePrice,null] };
            return new(Nonce,_epoch,new(source with { Rows=[source.Rows[0],Second(source.Rows[0],s2)] },
                target with { Rows=[target.Rows[0],Second(target.Rows[0],b)] },[]),true,
                [s,s2,a,b],101,202,reviewedObjects:new(101,202));
        }
        var before=Observe(t,t2);
        var cmd=before.PreparePurchaseRates([new(11,21,[(RateFields.PurchasePrice,17.25m)]),
            new(12,22,[(RateFields.PurchasePrice,17.25m)])],false,Guid.NewGuid(),_session);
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
