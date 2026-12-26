using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedIndependentQuantityTests
{
    private static SqlWriteValue V(object? value)=>SqlWriteValue.From(value);
    private static SqlWriteReceipt Receipt(SqlEstimateIdentityCommand command,long id)=>
        new(command.Intent,command.Intent.Changes.Select(d=>new SqlWriteAppliedChange(d.Target,d.Expected,d.Desired)))
        {GeneratedIdentity=command.EncodeProof(new Dictionary<long,SqlEstimateIdentityCommand.CatalogDelta>{{id,new(19L,19L)}})};

    [Fact]
    public void LiteralOwnReceiptAndInverseRetainFixedStageAndIndependentRootScopes()
    {
        Guid epoch=Guid.NewGuid(),session=Guid.NewGuid();
        string nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(1,2,epoch,"","kp",8,null,null,"",null,null,null,false,true);
        var original=new SqlEstimateIdentityOriginal(nonce,owner,new long[]{10,20}.Select(id=>
            new SqlEstimateIdentityOriginal.Row(id,3L,null,null,false,V("A"),V("m"),V(19L),V(2d),V(null),V(null),V("{}")))){EstimateCells=true};
        var graph=new SqlLinkedFinancialGraph.Snapshot(1,new Dictionary<SqlWriteTarget,SqlWriteValue>{
            [new(SqlWriteEntity.Contract,4,"stage_of")]=V(1L),
            [new(SqlWriteEntity.Position,10,"qty")]=V(2d),[new(SqlWriteEntity.Position,20,"qty")]=V(2d),
            [new(SqlWriteEntity.Position,10,"price")]=V(10d),[new(SqlWriteEntity.Position,20,"price")]=V(10d)});
        var financial=new SqlFinancialGraphOriginal(nonce,owner,graph){EstimateCells=true};
        EstimateRow Row(int id)=>new(RowKind.Position,1,id,id,false,"1","A","m",2m,10m,20m,null,false,"")
            {SystemId=3,Formulas="{}"};
        EstimateRow[] rows=[Row(10),Row(20)];
        var doc=new EstimateDocument(1,"KP","KP","Object","Company","",0,false,false,"",1,2,rows,rows,
            new(1,"kp","",0,40,1,41,41,0,2)){MoneyFromStages=true,SmrMode="sum",RoundRows=true};
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        // No public factory for forging native eligibility. This test exercises
        // the actual identity preparation/receipt/inverse from a frozen fixture.
        var constructor=typeof(SqlEstimateIdentityCommand.LinkedQuantitySeries).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        var proof=(SqlEstimateIdentityCommand.LinkedQuantitySeries)constructor.Invoke([original,financial,doc,floor,4L,10d,
            rows.ToDictionary(r=>(long)r.Id)]);
        Assert.True(proof.CanReserve(original,financial,doc,floor,rows[0]));
        Assert.False(proof.CanReserve(original,financial,doc with {},floor,rows[0]));
        Assert.False(proof.CanReserve(original,financial,doc,floor,rows[0] with {}));
        Assert.False(proof.TryLiteral(original,financial,doc,floor,rows[0],"=2+2",out _));
        Assert.False(proof.TryLiteral(original,financial,doc,floor,rows[0],"2",out _));
        Assert.True(proof.TryLiteral(original,financial,doc,floor,rows[0],"4",out var quantity));

        var a=proof.Prepare(original,financial,doc,floor,rows[0],"4",Guid.NewGuid(),session);
        var b=proof.Prepare(original,financial,doc,floor,rows[1],"5",Guid.NewGuid(),session);
        Assert.True(a.IsLinkedIndependentQuantity);
        Assert.Contains(quantity!,a.Intent.Changes);
        Assert.Contains(a.Intent.Changes,c=>c.Target.Field=="formula_qty" && c.Expected.Value is null && c.Desired.Value is null);
        Assert.False(a.PrepareScope(a.Intent).ConflictsWith(b.PrepareScope(b.Intent)));
        Assert.DoesNotContain(a.PrepareScope(a.Intent).Requests,r=>r.Mode==SqlWriteLockMode.Exclusive &&
            r.Key==new SqlWriteScopeKey(SqlWriteEntity.Contract,1,SqlWriteScopeRole.Structure));
        bool Fixed(SqlWriteExpectation e)=>e.Target==new SqlWriteTarget(SqlWriteEntity.Contract,4,"stage_sum") && e.Expected.Equals(V(10d));
        Assert.Contains(a.Intent.Expectations,Fixed);
        Assert.Contains(a.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,10,"catalog_item_id") && e.Expected.Equals(V(19L)));
        Assert.Contains(a.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,10,"formulas") && e.Expected.Equals(V("{}")));
        Assert.Contains(a.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,10,"area_manual") && e.Expected.Value is null);

        var ra=Receipt(a,10); var rb=Receipt(b,20);
        Assert.NotNull(proof.OwnReceipt(a,ra,session,original));
        Assert.Null(proof.OwnReceipt(a,ra,Guid.NewGuid(),original));
        (SqlEstimateIdentityCommand Command,SqlWriteReceipt Receipt)[] writes=[(a,ra),(b,rb)];
        SqlWriteFeedPage Page(bool silent=false)=>new(new(epoch,12,1,7),writes.Select((w,i)=>
            new SqlWriteNotification(w.Receipt.OperationId,session,epoch,w.Receipt.RequestFingerprint,11+i,
                w.Receipt.Changes.Where(d=>!d.Before.Equals(d.After)).Select(d=>d.Target).ToArray())),silentJournalEntries:silent);
        Assert.Equal(2,proof.OwnReceipts(original,floor,Page(),writes,session)!.Count);
        Assert.Null(proof.OwnReceipts(original,floor,Page(),writes.Reverse().ToArray(),session));
        Assert.Null(proof.OwnReceipts(original,floor,Page(true),writes,session));
        Assert.Null(proof.OwnReceipts(original,floor,Page(),writes.Take(1).ToArray(),session));
        // Retaining the source-reference stamped sparse row must NOT compare an old raw
        // quantity to the new one. Check raw postimages explicitly: equal formatted values
        // without the native decoder evidence or a changed price/name cannot acquire admission.
        var delta=proof.OwnReceipt(a,ra,session,original)!;
        var native=original.AfterOwnCompanyQuantity(nonce,owner,original.Rows[10] with {Quantity=delta.After},delta)!;
        var terminal=financial with {Graph=graph.ProjectCell(new(delta.Target,delta.Before,delta.After))};
        EstimateRow Post(double rawQty,double rawPrice,string? name=null)
        {
            var fresh=Row(10) with {Qty=4,Amount=40,Name=name??"A"};
            return fresh.CaptureNativeSaleInputs(Totals.NativeClientValues.Read(rawQty,rawPrice,null));
        }
        EstimateDocument Published(EstimateRow row)=>doc with {Rows=[row,rows[1]],PositionsInOrder=[row,rows[1]]};
        var fresh=Post(4d,10d);var published=Published(fresh);var head=Page().Cursor;
        var effects=new Dictionary<long,SqlWriteAppliedChange>{{10,delta}};
        var retained=proof.Retain(native,terminal,published,head,effects,default);
        Assert.NotNull(retained);
        Assert.True(retained!.FromOwnReadback);
        Assert.True(retained.CanReserve(native,terminal,published,head,fresh));
        Assert.True(retained.CanReserve(native,terminal,published,head,rows[1]));
        Assert.False(retained.CanReserve(original,terminal,published,head,fresh));
        Assert.False(retained.CanReserve(native,financial,published,head,fresh));
        Assert.Null(proof.Retain(native,terminal,Published(Post(2d,10d)),head,effects,default));
        Assert.Null(proof.Retain(native,terminal,Published(Post(4d,10.00000000001d)),head,effects,default));
        Assert.Null(proof.Retain(native,terminal,Published(Post(4d,10d,"other")),head,effects,default));
        Assert.Null(proof.Retain(native,terminal,Published(fresh with{}),head,effects,default));
        Assert.Null(proof.Retain(native,financial,published,head,effects,default));
        var inverse=a.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,ra),Guid.NewGuid());
        Assert.True(inverse.IsLinkedIndependentQuantity);
        Assert.Contains(inverse.Intent.Expectations,Fixed);
        Assert.False(proof.MatchesForwardCommand(inverse,original,10));
        Assert.Contains(inverse.Intent.Changes,c=>c.Target.Field=="qty" && c.Expected.Equals(V(4d)) && c.Desired.Equals(V(2d)));
        Assert.Throws<InvalidOperationException>(()=>a.CreateInverse(Guid.NewGuid(),new(SqlWriteExecutionState.ConfirmedApplied,ra),Guid.NewGuid()));

        // The preexisting identity writer retains its old admission and scope.
        var legacy=SqlEstimateIdentityCommand.Create(original,"qty",[10],"4",Guid.NewGuid(),session);
        Assert.False(legacy.IsLinkedIndependentQuantity);
        Assert.DoesNotContain(legacy.Intent.Expectations,Fixed);
        Assert.False(proof.MatchesForwardCommand(legacy,original,10));
        var range=proof.CurrentRangeSql(writing:true);
        Assert.Contains("fixedStage.stage_rest=0 AND fixedStage.locked=1",range);
        foreach(var table in new[]{"dbo.positions child","dbo.positions copy","dbo.act_lines actLine","dbo.procurement procurement",
            "dbo.shipment_lines shipment","dbo.movements movement"})
            Assert.Contains(table+" WITH(HOLDLOCK,FORCESEEK)",range);
        Assert.Contains("p.area_manual IS NULL",range);
        Assert.Contains("targetSystem.stage_sys_src IS NULL",range);
    }
}
