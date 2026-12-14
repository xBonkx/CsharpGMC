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
