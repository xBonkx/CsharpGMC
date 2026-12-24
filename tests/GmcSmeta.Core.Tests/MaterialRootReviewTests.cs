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

    [Theory]
    [InlineData(SqlPositionFeedProjection.MaterialsDraftFields,2500,40,10)]
    [InlineData(SqlPositionFeedFields.PurchasePrice,2500,20,10)]
    [InlineData(SqlPositionFeedProjection.EstimateDraftFields,2500,60,10)]
    [InlineData(SqlPositionFeedProjection.EstimateDraftFields,10000,237,40)]
    public void FullPlainOpeningUsesOneCombinedRequestPerNativeBatch(SqlPositionFeedFields fields,int count,int oldRequests,int newRequests)
    {
        var ids=Enumerable.Range(1,count).Select(i=>(long)i).ToArray();
        Assert.Equal(oldRequests,ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).Count()+SqlFeedSnapshot.Batches(ids,fields).Count());
        Assert.Equal(newRequests,ids.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).Count());
    }

    [Theory]
    [InlineData((int)OwnedRootProjection.Summary,false,20,SqlPositionFeedProjection.SummaryDraftFields)]
    [InlineData((int)OwnedRootProjection.Materials,true,22,SqlPositionFeedProjection.MaterialsDraftFields)]
    [InlineData((int)OwnedRootProjection.Estimate,false,25,SqlPositionFeedProjection.EstimateDraftFields)]
    [InlineData((int)OwnedRootProjection.Estimate,true,26,SqlPositionFeedProjection.EstimateDraftFields)]
    public void CombinedResultMustKeepTheExactIdAndMask(int shape,bool costText,int width,SqlPositionFeedFields fields)
    {
        var mode=(OwnedRootProjection)shape;
        using var table=new DataTable();
        for(int i=0;i<width;i++)
            table.Columns.Add("c"+i,i==16?typeof(int):typeof(long));
        var values=Enumerable.Repeat<object>(DBNull.Value,table.Columns.Count).ToArray();
        values[16]=(int)fields; values[^1]=41L;
        table.Rows.Add(values);
        using var reader=table.CreateDataReader();Assert.True(reader.Read());
        SqlPlainPositionRead.VerifyOwnedRootRow(reader,41,fields,mode,costText);
        Assert.Throws<System.IO.InvalidDataException>(()=>SqlPlainPositionRead.VerifyOwnedRootRow(reader,42,fields,mode,costText));
        Assert.Throws<System.IO.InvalidDataException>(()=>SqlPlainPositionRead.VerifyOwnedRootRow(reader,41,SqlPositionFeedFields.PurchasePrice,mode,costText));
        if (mode == OwnedRootProjection.Estimate)
            Assert.Throws<System.IO.InvalidDataException>(()=>SqlPlainPositionRead.VerifyOwnedRootRow(reader,41,fields,mode,!costText));
    }

    [Fact]
    public void CombinedProjectionRejectsAnotherShapeBeforeAccessingSql()
    {
        using var conn=new SqlConnection();
        int Read(SqlPositionFeedFields fields,OwnedRootProjection ownedRoots=OwnedRootProjection.Materials,bool materialText=true,
            bool estimate=false,bool schema=true,IReadOnlySet<long>? manual=null) =>
            SqlPlainPositionRead.ReadProjection(conn,null!,[(7L,9L,fields)],(_,_,_)=>1,schema32Fixture:schema,
                includeCostNote:materialText,includeEstimateFields:estimate,ownedRoots:ownedRoots,manualAreaIds:manual).Count;
        Assert.Throws<ArgumentException>(()=>Read(SqlPositionFeedFields.WorkSell));
        Assert.Throws<ArgumentException>(()=>Read(SqlPositionFeedFields.PurchasePrice,materialText:false));
        Assert.Throws<ArgumentException>(()=>Read(SqlPositionFeedProjection.EstimateDraftFields,estimate:true));
        Assert.Throws<ArgumentException>(()=>Read(SqlPositionFeedProjection.MaterialsDraftFields,ownedRoots:OwnedRootProjection.Summary));
        Assert.Throws<ArgumentException>(()=>Read(SqlPositionFeedProjection.EstimateDraftFields,OwnedRootProjection.Estimate,estimate:false));
        Assert.Throws<ArgumentException>(()=>Read(SqlPositionFeedFields.Note,OwnedRootProjection.Estimate,estimate:true));
        Assert.Throws<ArgumentException>(()=>Read(SqlPositionFeedProjection.EstimateDraftFields,OwnedRootProjection.Estimate,estimate:true,schema:false));
        Assert.Throws<ArgumentException>(()=>Read(SqlPositionFeedProjection.EstimateDraftFields,OwnedRootProjection.Estimate,estimate:true,
            manual:new HashSet<long>{9}));
    }

    [Fact]
    public void NarrowMaterialsProofUsesExactlyTheSameEligibilityWithoutTransportingNativeValues()
    {
        var summary=SqlPlainPositionRead.SummaryRootProofSql;
        var materials=SqlPlainPositionRead.MaterialsRootProofSql;
        const string from="FROM dbo.positions p";
        Assert.Equal(summary[summary.IndexOf(from,StringComparison.Ordinal)..],
            materials[materials.IndexOf(from,StringComparison.Ordinal)..]);
        Assert.StartsWith("SELECT pm.epoch,p.id",materials);
        Assert.DoesNotContain("{{",materials);
        Assert.Equal(10,Enumerable.Range(1,2500).Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).Count());
    }

    [Fact]
    public void NarrowMaterialsProofRejectsUnexpectedRowsGenerationAndOrder()
    {
        Guid epoch=Guid.NewGuid();
        var known=new HashSet<long>{1,5,10};
        IReadOnlyList<long>? Read(params (Guid Epoch,long Id)[] ids)
        {
            using var reader=ScriptedReader.Of((new[]{"epoch","id"},ids.Select(id=>new object?[]{id.Epoch,id.Id}).ToArray()));
            return SqlPlainPositionRead.DecodeMaterialsRootProof(reader,epoch,known,default);
        }
        Assert.Equal(new long[]{1,10},Read((epoch,1),(epoch,10)));
        Assert.Empty(Read()!);
        Assert.Null(Read((epoch,5),(epoch,1)));
        Assert.Null(Read((epoch,5),(epoch,5)));
        Assert.Null(Read((epoch,20)));
        Assert.Null(Read((Guid.NewGuid(),1)));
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
        Assert.True(owned.IsCurrent(conn,tx,7,epoch));
        Assert.False(owned.IsCurrent(conn,tx,8,epoch));
        Assert.False(owned.IsCurrent(conn,tx,7,Guid.NewGuid()));
        Assert.False(owned.IsCurrent(conn,next,7,epoch));
        Assert.False(Captured(weaker,cursor).IsCurrent(conn,weaker,7,epoch));
        Assert.False(Captured(tx,partial).IsCurrent(conn,tx,7,epoch));
        Assert.Empty(owned.Remaining(conn,tx,targets));
        Assert.Same(targets,owned.Remaining(conn,next,targets));
        Assert.Same(targets,owned.Remaining(otherConn,tx,targets));
        Assert.Same(targets,Captured(weaker,cursor).Remaining(conn,weaker,targets));
        Assert.Same(targets,Captured(tx,partial).Remaining(conn,tx,targets));
    }
}
