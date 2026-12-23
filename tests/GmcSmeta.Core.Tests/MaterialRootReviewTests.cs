using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class MaterialRootReviewTests
{
    private sealed class Transaction(DbConnection connection, IsolationLevel isolation = IsolationLevel.Snapshot) : DbTransaction
    {
        protected override DbConnection DbConnection => connection;
        public override IsolationLevel IsolationLevel => isolation;
        public override void Commit() => throw new NotSupportedException();
        public override void Rollback() => throw new NotSupportedException();
    }

    private static CostMaterialsPosition Root(long id, long? procurement = null) =>
        new(id,3,null,"row","u",1m,2m,1m,null,"","","",false) { NativeProcurementId=procurement };

    [Fact]
    public void RepackOnlyProvenNonPlainRootsAfterValidatingTheEntireSelection()
    {
        using var conn=new SqlConnection();
        using var tx=new Transaction(conn);
        var cursor=new SqlWriteFeedCursor(Guid.NewGuid(),19,4,43);
        var review=new SqlPlainPositionRead.MaterialRootReview(tx,7,cursor);
        var targets=Enumerable.Range(1,SqlFeedSnapshot.MaxLargeRows).Select(i =>
            (ContractId:7L, PositionId:review.Observe(Root(i,i%2==0?9000L+i:null),hasChild:i%2!=0))).ToArray();
        static int Commands(IReadOnlyList<(long ContractId,long PositionId)> rows) =>
            rows.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).Count();
        Assert.Equal(10,Commands(targets));
        Assert.Equal(0,Commands(review.Remaining(conn,tx,targets)));

        // Neither the visible cost/name nor a missing or invalid ID proves procurement membership.
        Assert.Equal(3001L,review.Observe(Root(3001) with { Fact=8m,Supplier="visible" },false));
        Assert.Equal(3002L,review.Observe(Root(3002,0),false));
        Assert.Equal(3003L,review.Observe(Root(3003,2) with { ParentId=19 },true));
        (long ContractId,long PositionId)[] mixed=[(7,3003),(7,1),(8,2),(7,2),(7,3002),(7,3001)];
        (long ContractId,long PositionId)[] remaining=[(7,3003),(8,2),(7,3002),(7,3001)];
        Assert.Equal(remaining,review.Remaining(conn,tx,mixed).ToArray());
        Assert.Equal(1,Commands(review.Remaining(conn,tx,mixed)));

        // Even a selection consisting entirely of negatives cannot hide invalid originals.
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,null!,"",
            [(7,1),(7,1)],materialRootReview:review));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,null!,"",
            [(0,1)],materialRootReview:review));
    }

    [Fact]
    public void OtherTransactionConnectionIsolationOrPartialCursorRunsTheUnchangedReview()
    {
        using var conn=new SqlConnection();
        using var otherConn=new SqlConnection();
        using var tx=new Transaction(conn);
        using var next=new Transaction(conn);
        using var weaker=new Transaction(conn,IsolationLevel.ReadCommitted);
        var epoch=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var partial=new SqlWriteFeedCursor(epoch,19,4,43,21,20,Guid.NewGuid());
        (long ContractId,long PositionId)[] targets=[(7,9)];
        SqlPlainPositionRead.MaterialRootReview Captured(DbTransaction source,SqlWriteFeedCursor mark)
        {
            var review=new SqlPlainPositionRead.MaterialRootReview(source,7,mark);
            review.Observe(Root(9,72),false);
            return review;
        }
        var owned=Captured(tx,cursor);
        Assert.Empty(owned.Remaining(conn,tx,targets));
        Assert.Same(targets,owned.Remaining(conn,next,targets));
        Assert.Same(targets,owned.Remaining(otherConn,tx,targets));
        Assert.Same(targets,Captured(weaker,cursor).Remaining(conn,weaker,targets));
        Assert.Same(targets,Captured(tx,partial).Remaining(conn,tx,targets));
    }
}
