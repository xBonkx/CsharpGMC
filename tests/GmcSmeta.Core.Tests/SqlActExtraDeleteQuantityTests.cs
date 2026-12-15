using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActExtraDeleteQuantityTests
{
    private static readonly SqlActExtraCommand.Position Shared = new(7, 0, "Доп", "шт", 10d, 15d,
        true, true, false, false, false, "", true, 6d, "", false);
    private static readonly SqlActExtraCommand.Line Own = new(8, 7, 4d, "", 15d, 0d);
    private static readonly SqlActExtraCommand.PeerLine SignedPeer = new(9, 1, true,
        new(10, 7, 6d, "", 15d, 0d));

    [Fact]
    public void ExactSharedDeleteAllowsSignedPeerWithoutChangingItsLine()
    {
        SqlActExtraCommand.RequireExactDeletionQuantity(Shared, Own, [SignedPeer]);
        SqlActExtraCommand.RequireExactDeletionQuantity(Shared with { Shared = false, Qty = 4, RemainingQty = 0 }, Own, []);
    }

    [Fact]
    public void LinkedDeletionRequiresExplicitValidatedReferenceMode()
    {
        var own=Own with {Formula="@12*2"};
        var peer=SignedPeer with {Line=SignedPeer.Line with {Formula="@13*3"}};
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared,own,[peer]));
        SqlActExtraCommand.RequireExactDeletionQuantity(Shared,own,[peer],linkedReferencesVerified:true);
        var sources=new HashSet<long>{12,13};
        GmcSmeta.Core.Domain.ActQuantityFormulas.RequireAllowedStoredReferences(own.Formula,sources);
        GmcSmeta.Core.Domain.ActQuantityFormulas.RequireAllowedStoredReferences(peer.Line.Formula,sources);
        Assert.Throws<InvalidOperationException>(()=>
            GmcSmeta.Core.Domain.ActQuantityFormulas.RequireAllowedStoredReferences("@7+1",sources));
        Assert.Throws<InvalidOperationException>(()=>
            GmcSmeta.Core.Domain.ActQuantityFormulas.RequireAllowedStoredReferences("@12**2",sources));
    }

    [Fact]
    public void LinkedDeletionUsesNativeSumRatherThanRoundingEachFormulaLine()
    {
        var own=Own with {Qty=0.123456499999d,Formula="@12/3"};
        var peer=SignedPeer with {Line=SignedPeer.Line with {Qty=0.234567499999d,Formula="@13/3"}};
        var position=Shared with {Qty=0.358024d,RemainingQty=0.234567d};
        SqlActExtraCommand.RequireExactDeletionQuantity(position,own,[peer],linkedReferencesVerified:true);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(position with {Qty=0.358023d},own,[peer],linkedReferencesVerified:true));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(position,own,[peer]));
        SqlActExtraCommand.RequireExactDeletionQuantity(
            position with {Shared=false,Qty=own.Qty,RemainingQty=0d},own,[],linkedReferencesVerified:true);
    }

    [Fact]
    public void ProtectedPositionIsRetainedOnlyWithExactAuthorizedEvidence()
    {
        var position=Shared with {Unsafe=true,RetainOnDelete=true,Shared=false,Qty=4d,RemainingQty=0d};
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(position,Own,[]));
        SqlActExtraCommand.RequireExactDeletionQuantity(position,Own,[],retainProtectedReferences:true);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(position with {RetainOnDelete=false},Own,[],
                retainProtectedReferences:true));
    }

    [Fact]
    public void RecalculatedDeletionPlanDistinguishesOrdinaryLineAndRetainedOrDeletedExtras()
    {
        var ordinary=Shared with {Id=11,Extra=false,Shared=false,Qty=20,RemainingQty=0,SystemId=3};
        var ordinaryLine=Own with {Id=12,PositionId=11,Formula="@99*0"};
        var privateExtra=Shared with {Id=13,Shared=false,Qty=4,RemainingQty=0,SystemId=5};
        var privateLine=Own with {Id=14,PositionId=13,Formula="@99*0"};
        var shared=Shared with {SystemId=7};
        var retained=shared with {Qty=6d};
        var evidence=new SqlActExtraCommand.FormulaDeletionEvidence(
            [shared,ordinary,privateExtra],[SignedPeer],[8,12,14],null);
        var plan=new SqlActExtraCommand.FormulaDeletionPlan(
            [new(ordinaryLine,ordinary,0m,ordinary),new(privateLine,privateExtra,0m,null),
             new(Own,shared,0m,retained)],evidence);
        Assert.Null(plan.ExpectedLine(ordinaryLine));
        Assert.Equal(ordinary,plan.ExpectedPosition(ordinary));
        Assert.Null(plan.ExpectedPosition(privateExtra));
        Assert.Equal(retained,plan.ExpectedPosition(shared));
        var changes=plan.Changes().ToArray();
        Assert.Equal(5,changes.Length);
        Assert.Contains(changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==7 &&
            c.Target.Field=="qty" && Equals(c.Desired.Value,6d));
        Assert.DoesNotContain(changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==11);
        Assert.Contains(changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==13 &&
            c.Target.Field=="extra_exists" && Equals(c.Desired.Value,false));
        Assert.Equal(2,plan.Scopes().Count());
        var positive=new SqlActExtraCommand.FormulaDeletionPlan(
            [new(ordinaryLine,ordinary,1.25m,ordinary)],evidence);
        Assert.Equal(ordinaryLine with {Qty=1.25d},positive.ExpectedLine(ordinaryLine));
        Assert.Equal(1.25d,positive.Changes().Single().Desired.Value);
    }

    [Fact]
    public void DeleteRefusesUnsafeLinksWrongAggregateAndAmbiguousPeerSet()
    {
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared with { Unsafe = true }, Own, [SignedPeer]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared with { Qty = 11d }, Own, [SignedPeer]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared with { RemainingQty = Math.BitIncrement(6d) }, Own, [SignedPeer]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared, Own, [SignedPeer, SignedPeer]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared, Own, []));
    }
    [Fact]
    public void DecimalProofAcceptsNativeSqlRoundedSumButRejectsUnroundedFloatAndEmptyOwnQty()
    {
        var a = SignedPeer with { Line = SignedPeer.Line with { Qty = 0.1d } };
        var b = SignedPeer with { ActId = 11, Line = SignedPeer.Line with { Id = 12, Qty = 0.2d } };
        var own = Own with { Qty = 0.1d };
        var exact = Shared with { Qty = 0.4d, RemainingQty = 0.3d };
        SqlActExtraCommand.RequireExactDeletionQuantity(exact, own, [a,b]);
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.RequireExactDeletionQuantity(
            exact with { RemainingQty = 0.1d + 0.2d }, own, [a,b]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.RequireExactDeletionQuantity(
            exact with { Shared = false, Qty = 0d, RemainingQty = 0d }, own with { Qty = 0d }, []));
    }
}
