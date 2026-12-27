using System.Reflection;
using System.Collections.Frozen;
using Witness=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedRestCopyWitness;
using Series=GmcSmeta.Core.Db.SqlEstimateIdentityCommand.LinkedQuantitySeries;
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
    public void AllPhysicalRootsNeedPositiveNativeIncomingEvidenceToExcludeNoCopyRead()
    {
        EstimateRow Row(int id)=>new(RowKind.Position,1,id,id,false,"1","A","m",2m,10m,20m,null,false,""){SystemId=3};
        EstimateRow[] rows=[Row(10),Row(20)];
        var doc=new EstimateDocument(1,"KP","KP","Object","Company","",0,false,false,"",1,2,rows,rows,
            new(1,"kp","",0,40,1,41,41,0,2)){MoneyFromStages=true,SmrMode="sum",RoundRows=true};
        var complete=new Dictionary<SqlWriteTarget,SqlWriteValue>{[new(SqlWriteEntity.Contract,4,"stage_of")]=V(1L),
            [new(SqlWriteEntity.System,3,"contract_id")]=V(1L),[new(SqlWriteEntity.Position,100,"stage_src")]=V(10L),
            [new(SqlWriteEntity.Position,200,"stage_src")]=V(20L)};
        foreach(long id in new long[]{10,20})
        {
            complete[new(SqlWriteEntity.Position,id,"system_id")]=V(3L);
            complete[new(SqlWriteEntity.Position,id,"parent_id")]=V(null);
            complete[new(SqlWriteEntity.Position,id,"stage_src")]=V(null);
        }
        SqlLinkedFinancialGraph.Snapshot Graph(Action<Dictionary<SqlWriteTarget,SqlWriteValue>>? alter=null,long owner=1)
        {var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>(complete);alter?.Invoke(cells);return new(owner,cells);}
        Assert.True(Series.PositiveNoCopyExclusion(Graph(),doc));
        // A genuine possible no-copy root, or an edge to a different root,
        // must continue through its existing global native query.
        Assert.False(Series.PositiveNoCopyExclusion(Graph(c=>c.Remove(new(SqlWriteEntity.Position,200,"stage_src"))),doc));
        Assert.False(Series.PositiveNoCopyExclusion(Graph(c=>c[new(SqlWriteEntity.Position,200,"stage_src")]=V(99L)),doc));
        // Missing exact native candidate membership, a foreign graph/owner,
        // or an incomplete DTO never suppresses native inspection.
        Assert.False(Series.PositiveNoCopyExclusion(Graph(c=>c.Remove(new(SqlWriteEntity.Position,20,"system_id"))),doc));
        Assert.False(Series.PositiveNoCopyExclusion(Graph(c=>c[new(SqlWriteEntity.System,3,"contract_id")]=V(2L)),doc));
        Assert.False(Series.PositiveNoCopyExclusion(Graph(owner:2),doc));
        Assert.False(Series.PositiveNoCopyExclusion(Graph(),doc with {Positions=3}));
    }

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

    private static (SqlEstimateIdentityOriginal Original, SqlFinancialGraphOriginal Financial,EstimateDocument Doc,
        SqlWriteFeedCursor Floor,EstimateRow[] Rows,Witness[] Witnesses) RestFixture()
    {
        Guid epoch=Guid.NewGuid();string nonce=Guid.NewGuid().ToString("N");
        var owner=new SqlSectionIdentity(1,2,epoch,"","kp",8,null,null,"",null,null,null,false,true);
        var original=new SqlEstimateIdentityOriginal(nonce,owner,new long[]{10,20}.Select(id=>
            new SqlEstimateIdentityOriginal.Row(id,id==10?3L:5L,null,null,false,V("A"),V("m"),V(19L),V(2d),V(null),V(null),V("{}")))){EstimateCells=true};
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>{[new(SqlWriteEntity.Contract,4,"stage_of")]=V(1L)};
        SqlWriteTarget P(long id,string f)=>new(SqlWriteEntity.Position,id,f);
        foreach(var root in new[]{10L,20L}){cells[P(root,"qty")]=V(2d);cells[P(root,"price")]=V(10d);}
        var financial=new SqlFinancialGraphOriginal(nonce,owner,new(1,cells)){EstimateCells=true};
        var floor=new SqlWriteFeedCursor(epoch,10,1,7);
        EstimateRow Row(int id)=>new(RowKind.Position,1,id,id,false,"1","A","m",2m,10m,20m,null,false,"")
            {SystemId=id==10?3:5,Formulas="{}"};
        EstimateRow[] rows=[Row(10),Row(20)];
        var doc=new EstimateDocument(1,"KP","KP","Object","Company","",0,false,false,"",2,2,rows,rows,
            new(1,"kp","",0,40,1,41,41,0,2)){MoneyFromStages=true,SmrMode="sum",RoundRows=true};
        // Synthetic scope/intent-only fixture, just like the earlier no-copy
        // test. Reflection cannot mint the actual native index/read seal. The
        // separate live disposable runtime test must use CaptureRestCopies.
        var candidateType=typeof(Witness).GetNestedType("Candidate",BindingFlags.NonPublic)!;
        var ctor=typeof(Witness).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        Witness Mutable(long root,long copy,long system,long copySystem)
        {
            var v=new Dictionary<SqlWriteTarget,SqlWriteValue>{[P(root,"qty")]=V(2d),[P(root,"price")]=V(10d),
                [P(root,"formulas")]=V("{}"),[P(copy,"qty")]=V(1d),[P(copy,"stage_src")]=V(root),
                [P(copy,"formulas")]=V("{}"),[P(copy,"system_id")]=V(copySystem),
                [new(SqlWriteEntity.System,system,"contract_id")]=V(1L),[new(SqlWriteEntity.System,copySystem,"contract_id")]=V(7L),
                [new(SqlWriteEntity.Contract,7,"stage_of")]=V(1L),[new(SqlWriteEntity.Contract,7,"locked")]=V(false)};
            var candidate=Activator.CreateInstance(candidateType,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,
                [root,copy,7L,4L,10d,v],null)!;
            return (Witness)ctor.Invoke([financial,floor,candidate,v,null]);
        }
        return (original,financial,doc,floor,rows,[Mutable(10,110,3,13),Mutable(20,120,5,15)]);
    }

    private static Series Cohort(SqlEstimateIdentityOriginal original,SqlFinancialGraphOriginal financial,EstimateDocument doc,
        SqlWriteFeedCursor floor,EstimateRow[] rows,params Witness[] witnesses)
    {
        var ctor=typeof(Series).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        var proof=(Series)ctor.Invoke([original,financial,doc,floor,4L,10d,rows.ToDictionary(r=>(long)r.Id)]);
        if(witnesses.Length!=0)
        {
            typeof(Series).GetProperty("restCopies",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(proof,witnesses.ToFrozenDictionary(p=>p.Root));
            typeof(Series).GetProperty("restKinds",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(proof,
                new[]{SqlPurchasePriceKeyCommand.FixtureKind}.ToFrozenSet(StringComparer.Ordinal));
        }
        return proof;
    }

    [Fact]
    public void CheckedQuantityDisplayStillNeedsExactRowAndBothRawFloatOperands()
    {
        foreach(var (rawQty,rawPrice,exact) in new[]{(2d,10d,true),(Math.BitIncrement(2d),10d,false),(2d,Math.BitIncrement(10d),false)})
        {
            var (identity,basis,doc,floor,rows,_)=RestFixture();
            var row=rows[0].CaptureNativeSaleInputs(Totals.NativeClientValues.Read(rawQty,rawPrice,null));
            var series=Cohort(identity,basis,doc,floor,rows);
            Assert.True(series.TryLiteral(identity,basis,doc,floor,row,"4",out var qty));
            Assert.Equal(exact,series.HasDisplayOperands(row,qty!));
            Assert.Equal(exact,series.MatchesDisplayChange(basis,doc,row,"4",qty!));
            Assert.False(series.MatchesDisplayChange(basis,doc,row,"5",qty!));
            Assert.False(series.HasDisplayOperands(row with {},qty!));
            Assert.False(series.HasDisplayOperands(row,qty! with {Target=new(SqlWriteEntity.Position,row.Id,"price")}));
        }
    }

    [Fact]
    public void RestCopyNativeCommandScopesBindOnlyItsOwnRootAndCopyAndDoNotLendWarmReadback()
    {
        var (original,financial,doc,floor,rows,witnesses)=RestFixture();
        var session=Guid.NewGuid();
        SqlWriteTarget P(long id,string f)=>new(SqlWriteEntity.Position,id,f);
        var proof=Cohort(original,financial,doc,floor,rows,witnesses);
        Assert.False(witnesses[0].IsNativeFor(financial,floor,10));
        Assert.False(witnesses[0].SameOwnHistory(witnesses[0]));
        Assert.Null(witnesses[0].AdvanceVerified(financial,floor,null));
        var a=proof.Prepare(original,financial,doc,floor,rows[0],"4",Guid.NewGuid(),session);
        var b=proof.Prepare(original,financial,doc,floor,rows[1],"5",Guid.NewGuid(),Guid.NewGuid());
        var stale=proof.Prepare(original,financial,doc,floor,rows[0],"6",Guid.NewGuid(),Guid.NewGuid());
        Assert.True(a.IsLinkedRestCopyQuantity);Assert.True(b.IsLinkedRestCopyQuantity);
        var sa=a.PrepareScope(a.Intent);var sb=b.PrepareScope(b.Intent);
        Assert.False(sa.ConflictsWith(sb));Assert.True(sa.ConflictsWith(stale.PrepareScope(stale.Intent)));
        Assert.Contains(sa.Requests,r=>r.Mode==SqlWriteLockMode.Shared&&r.Key==new SqlWriteScopeKey(SqlWriteEntity.Contract,7,SqlWriteScopeRole.Membership));
        Assert.Contains(sa.Requests,r=>r.Mode==SqlWriteLockMode.Shared&&r.Key==SqlWriteScopeKey.ForField(P(110,"qty")));
        Assert.Contains(sa.Requests,r=>r.Mode==SqlWriteLockMode.Exclusive&&r.Key==SqlWriteScopeKey.ForField(P(10,"qty")));
        Assert.DoesNotContain(sa.Requests,r=>r.Mode==SqlWriteLockMode.Exclusive&&new[]{1L,4L,7L}.Any(id=>
            new[]{SqlWriteScopeRole.State,SqlWriteScopeRole.Structure,SqlWriteScopeRole.Membership,SqlWriteScopeRole.Identity}
                .Any(role=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Contract,id,role))));
        Assert.Contains(a.Intent.Expectations,e=>e.Target==P(10,"linked_qty_rest_copy")&&e.Expected.Equals(V(110L)));
        Assert.Contains(a.Intent.Expectations,e=>e.Target==P(110,"qty")&&e.Expected.Equals(V(1d)));
        Assert.Contains(a.Intent.Expectations,e=>e.Target==P(110,"linked_qty_global_incoming")&&e.Expected.Equals(V(0L)));
        Assert.DoesNotContain(a.Intent.Expectations,e=>e.Target==P(120,"qty"));
        Assert.Contains("p.id=@qtyRestRoot",proof.CurrentRangeSql(writing:true,10));
        Assert.Throws<SqlWriteDependencyException>(()=>proof.CurrentRangeSql(writing:true,999));
        var receipt=Receipt(a,10);Assert.NotNull(proof.OwnReceipt(a,receipt,session,original));
        var inverse=a.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.True(inverse.IsLinkedRestCopyQuantity);
        Assert.Contains(inverse.Intent.Changes,c=>c.Target==P(10,"qty")&&c.Expected.Equals(V(4d))&&c.Desired.Equals(V(2d)));
        Assert.Contains(inverse.Intent.Expectations,e=>e.Target==P(110,"qty")&&e.Expected.Equals(V(1d)));
        Assert.False(proof.CanVerifyReceipt(original,financial,doc,floor,a,receipt,session,true,out _));
        Assert.Null(proof.Retain(original,financial,doc,floor,new Dictionary<long,SqlWriteAppliedChange>(),default));
        Assert.Throws<InvalidOperationException>(()=>a.CreateInverse(Guid.NewGuid(),new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid()));
    }

    [Fact]
    public void OneOpeningKeepsCopiedAndUncopiedRootsInOneSeriesWithDifferentNativeGuards()
    {
        var (identity,basis,doc,floor,rows,witnesses)=RestFixture();
        Series Plain(EstimateDocument d,SqlWriteFeedCursor f,params EstimateRow[] r)=>Cohort(identity,basis,d,f,r);
        var copied=Cohort(identity,basis,doc,floor,[rows[0]],witnesses[0]);
        Assert.Null(copied.WithUncopiedOpening(Plain(doc,floor,rows[0]))); // same root
        Assert.Null(copied.WithUncopiedOpening(Plain(doc,floor,rows[1] with {Id=110}))); // its copy
        Assert.Null(copied.WithUncopiedOpening(Plain(doc with {},floor,rows[1])));
        Assert.Null(copied.WithUncopiedOpening(Plain(doc,new(floor.ProtocolEpoch,floor.Version,1,7),rows[1])));
        var series=Assert.IsType<Series>(copied.WithUncopiedOpening(Plain(doc,floor,rows[1])));
        var session=Guid.NewGuid();
        var a=series.Prepare(identity,basis,doc,floor,rows[0],"4",Guid.NewGuid(),session);
        var b=series.Prepare(identity,basis,doc,floor,rows[1],"5",Guid.NewGuid(),session);
        Assert.True(a.IsLinkedRestCopyQuantity);Assert.True(b.IsLinkedIndependentQuantity);Assert.False(b.IsLinkedRestCopyQuantity);
        Assert.False(a.PrepareScope(a.Intent).ConflictsWith(b.PrepareScope(b.Intent)));
        Assert.Contains("p.id=@qtyRestRoot",series.CurrentRangeSql(true,10));
        Assert.Contains("dbo.positions copy WITH(HOLDLOCK,FORCESEEK)",series.CurrentRangeSql(true,20));
        Assert.Throws<SqlWriteDependencyException>(()=>series.CurrentRangeSql(true,110));
        Assert.Contains(a.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,110,"qty"));
        Assert.Contains(b.Intent.Expectations,e=>e.Target==new SqlWriteTarget(SqlWriteEntity.Position,20,"linked_quantity_independent"));
        Assert.DoesNotContain(b.Intent.Expectations,e=>e.Target.Id==110);
        foreach(var (cmd,id) in new[]{(a,10L),(b,20L)})
        {
            var receipt=Receipt(cmd,id);
            Assert.NotNull(series.OwnReceipt(cmd,receipt,session,identity));
            var inverse=cmd.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
            Assert.Equal(cmd.IsLinkedRestCopyQuantity,inverse.IsLinkedRestCopyQuantity);
            Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid()));
        }
    }

}
