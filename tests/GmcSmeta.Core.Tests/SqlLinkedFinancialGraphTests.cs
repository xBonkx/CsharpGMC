using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedFinancialGraphTests
{
    private static SqlWriteTarget P(string field) => new(SqlWriteEntity.Position, 3, field);
    private static SqlWriteTarget L(string field) => new(SqlWriteEntity.ActLine, 5, field);
    private static SqlLinkedFinancialGraph.Snapshot Original(object? linePrice = null, long actOwner = 1) => new(1,
        new Dictionary<SqlWriteTarget, SqlWriteValue>
        {
            [P("price")] = SqlWriteValue.From(7d),
            [L("position_id")] = SqlWriteValue.From(3L),
            [L("act_id")] = SqlWriteValue.From(4L),
            [L("price")] = SqlWriteValue.From(linePrice),
            [new(SqlWriteEntity.Act, 4, "contract_id")] = SqlWriteValue.From(actOwner),
            [new(SqlWriteEntity.Act, 4, "signed")] = SqlWriteValue.From(false)
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NullLinePriceRetainsLegacyCallerSemantics(bool single)
    {
        var before = Original();
        var after = SqlLinkedFinancialGraph.Project(before,
            [new(P("price"), SqlWriteValue.From(7d), SqlWriteValue.From(null))], single, false, []);
        Assert.Equal(SqlWriteValue.From(single ? (object)0d : null), after.Cells[L("price")]);
        Assert.Null(before.Cells[L("price")].Value);
    }

    [Fact]
    public void UnchangedPositionStillUpdatesHistoricalUnsignedLine()
    {
        var before = Original(2d);
        var after = SqlLinkedFinancialGraph.Project(before,
            [new(P("price"), SqlWriteValue.From(7d), SqlWriteValue.From(7d))], true, false, []);
        var change = Assert.Single(SqlLinkedFinancialGraph.Changes(before, after));
        Assert.Equal(L("price"), change.Target);
        Assert.Equal(SqlWriteValue.From(2d), change.Expected);
        Assert.Equal(SqlWriteValue.From(7d), change.Desired);
    }

    [Fact]
    public void ForeignActIsRejectedInsteadOfExcluded()
    {
        Assert.Throws<SqlWriteDependencyException>(() => SqlLinkedFinancialGraph.Project(Original(2d, 9),
            [new(P("price"), SqlWriteValue.From(7d), SqlWriteValue.From(8d))], true, false, []));
    }

    [Fact]
    public void NativeEvidenceDistinguishesNullAndBothZeroBits()
    {
        Assert.False(SqlLinkedFinancialGraph.Same(Original(), Original(0d)));
        Assert.False(SqlLinkedFinancialGraph.Same(Original(0d), Original(-0d)));
    }

    [Fact]
    public void SnapshotFreezesCallerDictionary()
    {
        var cells = new Dictionary<SqlWriteTarget, SqlWriteValue> { [P("price")] = SqlWriteValue.From(null) };
        var snapshot = new SqlLinkedFinancialGraph.Snapshot(1, cells);
        cells[P("price")] = SqlWriteValue.From(0d);
        Assert.Null(snapshot.Cells[P("price")].Value);
    }

    [Fact]
    public void WorkPriceUsesExistingActWorkCalculationAndPreservesNativeOriginals()
    {
        var cells=Original().Cells.ToDictionary(p=>p.Key,p=>p.Value);
        cells[P("work_price")]=SqlWriteValue.From(null);
        cells[new(SqlWriteEntity.Contract,1,"smr_mode")]=SqlWriteValue.From("pos");
        cells[L("work_price")]=SqlWriteValue.From(1.25d);
        cells[L("qty")]=SqlWriteValue.From(2d);
        cells[new(SqlWriteEntity.Act,4,"smr_amount")]=SqlWriteValue.From(null);
        var before=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var after=SqlLinkedFinancialGraph.Project(before,
            [new(P("work_price"),SqlWriteValue.From(null),SqlWriteValue.From(3d))],true,false,[]);
        Assert.Equal(SqlWriteValue.From(SqlServerDatabase.CalculateActWork([(2d,3d)])),after.Cells[new(SqlWriteEntity.Act,4,"smr_amount")]);
        Assert.Equal(SqlWriteValue.From(3d),after.Cells[L("work_price")]);
        Assert.Null(before.Cells[new(SqlWriteEntity.Act,4,"smr_amount")].Value);
    }

    [Fact]
    public void MoneyIsPlannedFromProjectedNativeMaterialsBeforeDml()
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        void Set(SqlWriteEntity entity,long id,string field,object? value)=>cells[new(entity,id,field)]=SqlWriteValue.From(value);
        foreach(var id in new[]{1L,2L})
        {
            Set(SqlWriteEntity.Contract,id,"object_id",9L);Set(SqlWriteEntity.Contract,id,"kind","kp");
            Set(SqlWriteEntity.Contract,id,"stage_of",id==1?null:1L);Set(SqlWriteEntity.Contract,id,"stage_rest",false);
            Set(SqlWriteEntity.Contract,id,"stage_sum",null);Set(SqlWriteEntity.Contract,id,"locked",false);
            Set(SqlWriteEntity.Contract,id,"form",null);Set(SqlWriteEntity.Contract,id,"material_tag_id",null);
            Set(SqlWriteEntity.Contract,id,"smr_mode","sum");Set(SqlWriteEntity.Contract,id,"smr_percent",null);
            Set(SqlWriteEntity.Contract,id,"smr_amount",id==1?100d:null);
            Set(SqlWriteEntity.Contract,id,"transport_amount",id==1?20d:null);Set(SqlWriteEntity.Contract,id,"pnr_amount",id==1?10d:null);
            Set(SqlWriteEntity.System,id,"contract_id",id);Set(SqlWriteEntity.System,id,"stage_sys_src",id==1?null:1L);
            Set(SqlWriteEntity.System,id,"smr_amount",null);
            Set(SqlWriteEntity.Position,id,"system_id",id);Set(SqlWriteEntity.Position,id,"parent_id",null);
            Set(SqlWriteEntity.Position,id,"out_of_kp",false);Set(SqlWriteEntity.Position,id,"qty",id==1?10d:5d);
            Set(SqlWriteEntity.Position,id,"price",2d);Set(SqlWriteEntity.Position,id,"stage_src",id==1?null:1L);
        }
        Set(SqlWriteEntity.Object,9,"archived",false);
        var graph=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var plan=Assert.Single(SqlLinkedFinancialGraph.PlanMoney(graph));
        Assert.Equal(50d,plan.Smr);Assert.Equal(10d,plan.Transport);Assert.Equal(5d,plan.Pnr);
        Assert.Null(graph.Cells[new(SqlWriteEntity.Contract,2,"smr_amount")].Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InlinePurchaseFactoryRetainsSignedLegacyAdmissionAndFreezesNativeBefore(bool locked)
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Position,3,"purchase_price")]=SqlWriteValue.From(null),
            [new(SqlWriteEntity.Position,3,"formulas")]=SqlWriteValue.From(null),
            [new(SqlWriteEntity.Position,3,"system_id")]=SqlWriteValue.From(2L),
            [new(SqlWriteEntity.System,2,"contract_id")]=SqlWriteValue.From(1L)
        };
        var identity=new SqlSectionIdentity(1,9,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,locked,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,new(1,cells));
        var command=SqlFinancialGraphCommand.CreateInline(original,3,"purchase_price","8",Guid.NewGuid(),Guid.NewGuid());
        Assert.Contains(command.Intent.Changes,c=>c.Target.Field=="purchase_price" && c.Expected.Value is null && Equals(c.Desired.Value,8d));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="financial_graph" && Equals(e.Expected.Value,SqlLinkedFinancialGraph.Digest(original.Graph)));
        Assert.Null(original.Graph.Cells[new(SqlWriteEntity.Position,3,"purchase_price")].Value);
    }

    [Fact]
    public void FullTenThousandAndOneCellBatchHasBoundedScopeAndExactNullInverse()
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>();
        var inputs=new Dictionary<long,string>();
        for(var id=1L;id<=10001;id++)
        {
            cells[new(SqlWriteEntity.Position,id,"purchase_price")]=SqlWriteValue.From(null);
            cells[new(SqlWriteEntity.Position,id,"formulas")]=SqlWriteValue.From(null);
            cells[new(SqlWriteEntity.Position,id,"system_id")]=SqlWriteValue.From(2L);
            inputs[id]="8";
        }
        cells[new(SqlWriteEntity.System,2,"contract_id")]=SqlWriteValue.From(1L);
        var identity=new SqlSectionIdentity(1,9,Guid.NewGuid(),"","kp",null,null,null,"",null,null,null,false,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,new(1,cells));
        var session=Guid.NewGuid();
        var command=SqlFinancialGraphCommand.CreateCells(original,"purchase_price",inputs,Guid.NewGuid(),session);
        Assert.Equal(20002,command.Intent.Changes.Count);
        var scope=command.PrepareScope(command.Intent);
        Assert.True(scope.Requests.Count+2<=scope.RequestLimit);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var inverse=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,receipt),Guid.NewGuid());
        Assert.All(inverse.Intent.Changes,c=>Assert.Null(c.Desired.Value));
        Assert.Equal(SqlLinkedFinancialGraph.Digest(command.ExpectedGraph),inverse.Intent.Expectations.Single(e=>e.Target.Field=="financial_graph").Expected.Value);
    }

    [Fact]
    public void FinancialCaptureUsesLegalAuthorityWithoutStructuralActExclusions()
    {
        Assert.Contains(SqlSectionOrderOriginal.OwnedIdentityFrom,SqlFinancialGraphOriginal.IdentitySql);
        Assert.DoesNotContain("a.signed<>0 OR c.kind=N'kp'",SqlFinancialGraphOriginal.IdentitySql);
        Assert.DoesNotContain("AND c.locked=0",SqlFinancialGraphOriginal.IdentitySql);
        Assert.DoesNotContain("AND (c.stage_of IS NULL OR c.stage_sum IS NULL)",SqlFinancialGraphOriginal.IdentitySql);
    }

    [Fact]
    public void FinancialScopeIncludesAgreementParentAndEveryKnownChildState()
    {
        var cells=new Dictionary<SqlWriteTarget,SqlWriteValue>
        {
            [new(SqlWriteEntity.Position,3,"purchase_price")]=SqlWriteValue.From(null),
            [new(SqlWriteEntity.Position,3,"formulas")]=SqlWriteValue.From(null),
            [new(SqlWriteEntity.Position,3,"system_id")]=SqlWriteValue.From(2L),
            [new(SqlWriteEntity.System,2,"contract_id")]=SqlWriteValue.From(1L),
            [new(SqlWriteEntity.Contract,5,"locked")]=SqlWriteValue.From(false),
            [new(SqlWriteEntity.Object,9,"archived")]=SqlWriteValue.From(false),
            [new(SqlWriteEntity.Act,6,"signed")]=SqlWriteValue.From(false)
        };
        var identity=new SqlSectionIdentity(1,9,Guid.NewGuid(),"","dop",7,8,10,"1",null,"2","1",false,true);
        var original=new SqlFinancialGraphOriginal(Guid.NewGuid().ToString("N"),identity,new(1,cells));
        var command=SqlFinancialGraphCommand.CreateInline(original,3,"purchase_price","8",Guid.NewGuid(),Guid.NewGuid());
        var scope=command.PrepareScope(command.Intent);
        foreach(var required in identity.IdentityScopes(false))
            Assert.Contains(scope.Requests,r=>r.Key.Resource==required.Key.Resource && r.Mode==required.Mode);
        foreach(var target in new[]{(SqlWriteEntity.Contract,5L),(SqlWriteEntity.Object,9L),(SqlWriteEntity.Act,6L)})
            Assert.Contains(scope.Requests,r=>r.Key.Resource==new SqlWriteScopeKey(target.Item1,target.Item2,SqlWriteScopeRole.State).Resource && r.Mode==SqlWriteLockMode.Shared);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WorkLineNullFollowsCallerPolicyAndActSumUsesZero(bool nullAsZero)
    {
        var cells=Original().Cells.ToDictionary(p=>p.Key,p=>p.Value);
        cells[P("work_price")]=SqlWriteValue.From(1.25d);
        cells[new(SqlWriteEntity.Contract,1,"smr_mode")]=SqlWriteValue.From("pos");
        cells[L("work_price")]=SqlWriteValue.From(1.25d);cells[L("qty")]=SqlWriteValue.From(2d);
        cells[new(SqlWriteEntity.Act,4,"smr_amount")]=SqlWriteValue.From(null);
        var before=new SqlLinkedFinancialGraph.Snapshot(1,cells);
        var after=SqlLinkedFinancialGraph.Project(before,[new(P("work_price"),SqlWriteValue.From(1.25d),SqlWriteValue.From(null))],nullAsZero,false,[]);
        Assert.Equal(SqlWriteValue.From(nullAsZero?(object)0d:null),after.Cells[L("work_price")]);
        Assert.Equal(SqlWriteValue.From(0d),after.Cells[new(SqlWriteEntity.Act,4,"smr_amount")]);
    }
}
