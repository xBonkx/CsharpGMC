using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class CompanyPlainRootNegativeTests
{
    private sealed class Transaction(DbConnection connection,IsolationLevel isolation=IsolationLevel.Snapshot) : DbTransaction
    {
        protected override DbConnection DbConnection=>connection;
        public override IsolationLevel IsolationLevel=>isolation;
        public override void Commit()=>throw new NotSupportedException();
        public override void Rollback()=>throw new NotSupportedException();
    }

    [Fact]
    public void CompanyOwnerEliminatesTheEntireStrictRootReviewButNoOtherOwner()
    {
        using var conn=new SqlConnection();
        using var tx=new Transaction(conn);
        using var next=new Transaction(conn);
        using var weaker=new Transaction(conn,IsolationLevel.ReadCommitted);
        using var otherConn=new SqlConnection();
        var epoch=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var partial=new SqlWriteFeedCursor(epoch,19,4,43,21,20,Guid.NewGuid());
        var owner=new SqlSectionIdentity(13,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        var candidates=Enumerable.Range(1,2698).Select(id=>(ContractId:13L,PositionId:(long)id)).ToArray();
        int Queries(SqlPlainPositionRead.CompanyRootExclusion? proof,DbConnection connection,DbTransaction transaction,Guid? expected,
            IReadOnlyList<(long ContractId,long PositionId)> targets) =>
            proof?.Excludes(connection,transaction,expected,targets)==true?0:targets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions).Count();
        var exact=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
        Assert.Equal(0,Queries(exact,conn,tx,epoch,candidates));
        Assert.False(exact.Excludes(conn,tx,epoch,Array.Empty<(long ContractId,long PositionId)>()));
        Assert.Equal(11,Queries(null,conn,tx,epoch,candidates));
        foreach(var different in new[]{owner with {CompanyId=null}, owner with {CompanyId=0}, owner with {Locked=true},
            owner with {StageOf=40},owner with {Kind="main"},owner with {Schema32Fixture=false},
            owner with {ContractId=14},owner with {ProtocolEpoch=Guid.NewGuid()}})
            Assert.Equal(11,Queries(new(tx,different,cursor),conn,tx,epoch,candidates));
        Assert.Equal(11,Queries(exact,conn,tx,null,candidates));
        Assert.Equal(11,Queries(exact,conn,tx,Guid.NewGuid(),candidates));
        Assert.Equal(11,Queries(exact,conn,next,epoch,candidates));
        Assert.Equal(11,Queries(exact,otherConn,tx,epoch,candidates));
        Assert.Equal(11,Queries(new(weaker,owner,cursor),conn,weaker,epoch,candidates));
        Assert.Equal(11,Queries(new(tx,owner,partial),conn,tx,epoch,candidates));
        var mixed=candidates.ToArray();mixed[^1]=(14,1);
        Assert.Equal(11,Queries(exact,conn,tx,epoch,mixed));
        // A universal negative never bypasses full bounded target/fixture admission.
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,null!,"",
            [(13,1),(13,1)],companyRootExclusion:exact,expectedEpoch:epoch));
        Assert.Throws<ArgumentException>(()=>SqlPlainPositionRead.ReviewSchema32NoteTargets(conn,null!,"",
            [(13,0)],companyRootExclusion:exact,expectedEpoch:epoch));
    }

    [Fact]
    public void MaterialsNegativeRequiresIndependentCompanyOwnerAndExactPositiveTargets()
    {
        using var conn=new SqlConnection();
        using var tx=new Transaction(conn);
        using var next=new Transaction(conn);
        using var weaker=new Transaction(conn,IsolationLevel.ReadCommitted);
        using var foreign=new SqlConnection();
        var epoch=Guid.NewGuid();
        var cursor=new SqlWriteFeedCursor(epoch,19,4,43);
        var partial=new SqlWriteFeedCursor(epoch,19,4,43,21,20,Guid.NewGuid());
        var owner=new SqlSectionIdentity(13,2,epoch,"","kp",2,null,null,"",null,null,null,false,true);
        (long ContractId,long PositionId)[] targets=[(13,1),(13,2)];
        var exact=new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,cursor);
        Assert.True(exact.ExcludesMaterials(conn,tx,epoch,targets));
        Assert.False(exact.ExcludesMaterials(conn,tx,epoch,[]));
        Assert.False(exact.ExcludesMaterials(conn,tx,epoch,[(13,1),(13,1)]));
        Assert.False(exact.ExcludesMaterials(conn,tx,epoch,[(13,0)]));
        Assert.False(exact.ExcludesMaterials(conn,tx,epoch,[(13,1),(14,2)]));
        Assert.False(exact.ExcludesMaterials(conn,tx,null,targets));
        Assert.False(exact.ExcludesMaterials(conn,next,epoch,targets));
        Assert.False(exact.ExcludesMaterials(foreign,tx,epoch,targets));
        Assert.False(new SqlPlainPositionRead.CompanyRootExclusion(weaker,owner,cursor).ExcludesMaterials(conn,weaker,epoch,targets));
        Assert.False(new SqlPlainPositionRead.CompanyRootExclusion(tx,owner,partial).ExcludesMaterials(conn,tx,epoch,targets));
        foreach(var different in new[]{owner with {CompanyId=null}, owner with {CompanyId=0},
            owner with {Locked=true},owner with {StageOf=40},owner with {Kind="main"},
            owner with {Schema32Fixture=false},owner with {ContractId=14},owner with {ProtocolEpoch=Guid.NewGuid()},
            owner with {AgreementId=9},owner with {BaseContractId=10},owner with {Form="dop"},owner with {AnnexNumber="1"}})
            Assert.False(new SqlPlainPositionRead.CompanyRootExclusion(tx,different,cursor).ExcludesMaterials(conn,tx,epoch,targets));
    }

    [Fact]
    public void MaterialsReuseOnlyOmitsImpossibleOrdinaryLegsAfterOriginalAdmission()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,path));
        var feed=Read("src/GmcSmeta.App/EstimateView.ScopedMaterialsFeed.cs");
        var articles=feed.IndexOf("articles = SqlTotalsArticleOriginal.ReadDirectOwned(conn, tx, contract",StringComparison.Ordinal);
        var proof=feed.IndexOf("var companyRootExclusion=CaptureMaterialsCompanyRootExclusion(tx,contract,kind,checkpoint,common,articles,stageGroupHint)",StringComparison.Ordinal);
        var cells=feed.IndexOf("var cells = ReadScopedMaterialsCells(",StringComparison.Ordinal);
        Assert.True(articles>=0&&proof>articles&&cells>proof);
        Assert.Contains("!checkpoint.HistoryLost && !cursor.IsPartial && !common.Data.Locked",feed);
        Assert.Contains("!stageGroupHint.IsPhysicalStage && !stageGroupHint.MoneyFromStages",feed);
        Assert.Contains("articles is {Schema32Fixture:true,StageGroup:false,LegalHasActs:false,LegalOwner:{ } owner}",feed);
        Assert.Contains("common.Graph is {HasOtherContract:false} graph && graph.OwnerId==contract",feed);
        var scoped=Read("src/GmcSmeta.App/EstimateView.ScopedCells.cs");
        var admission=scoped.IndexOf("var primaryAdmitted = ids.Length != 0",StringComparison.Ordinal);
        var exact=scoped.IndexOf("var reviewed = SqlPlainPositionRead.PrepareReviewTargets(conn, tx, nonce, reviewTargets, token, materialRootReview)",StringComparison.Ordinal);
        var exclusion=scoped.IndexOf("else if (ownedRoots==OwnedRootProjection.Materials &&",StringComparison.Ordinal);
        Assert.True(admission>=0&&exact>admission&&exclusion>exact);
        Assert.Contains("companyRootExclusion?.ExcludesMaterials(conn,tx,expectedEpoch,reviewTargets)==true",scoped);
        Assert.Contains("if (costAdmitted && !excludeCompanyComponents)",scoped);
        Assert.Contains("SqlPlainPositionRead.ReadSchema32ComponentValues(conn, tx,",scoped);
        Assert.Contains("field: \"cost_note\", estimateScalarOnly:legalOnly, allowIneligible: true",scoped);
        Assert.Contains("if (note.ProtocolEpoch != expectedEpoch)",scoped);
        var plain=Read("src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs");
        Assert.Contains("AND c.company_id IS NULL",plain);
        Assert.Contains("LegalMaterialNotePositionEligibilityWithCompanyRoot(lockBasisRule)",plain);
        Assert.Contains("allowIneligibleCompanyRoot:true",plain);
    }

    [Fact]
    public void NegativeReviewRetainsSourcePredicatesAndIndependentScalarReaders()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,path));
        var plain=Read("src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs");
        Assert.Contains("AND c.company_id IS NULL",plain);
        int start=plain.IndexOf("internal static IReadOnlyList<long> ReviewSchema32NoteTargets(",StringComparison.Ordinal);
        int validate=plain.IndexOf("targets = PrepareReviewTargets(",start,StringComparison.Ordinal);
        int exclude=plain.IndexOf("companyRootExclusion?.Excludes(",start,StringComparison.Ordinal);
        int query=plain.IndexOf("targets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions)",start,StringComparison.Ordinal);
        Assert.True(start>=0&&validate>start&&exclude>validate&&query>exclude);
        var scoped=Read("src/GmcSmeta.App/EstimateView.ScopedCells.cs");
        Assert.Contains("primaryAdmitted ? SqlPlainPositionRead.ReviewSchema32NoteTargets",scoped);
        var combinedStart=scoped.IndexOf("var reviewed = SqlPlainPositionRead.PrepareReviewTargets(conn, tx, nonce, reviewTargets, token, materialRootReview)",StringComparison.Ordinal);
        var combinedNegative=scoped.IndexOf("companyRootExclusion?.Excludes(conn, tx, expectedEpoch, reviewed) == true",combinedStart,StringComparison.Ordinal);
        var combinedFallback=scoped.IndexOf("else eligible = reviewed.Select(t => t.PositionId).ToArray();",combinedNegative,StringComparison.Ordinal);
        var rootProjection=scoped.IndexOf("SqlPositionFeedProjection.TryReadEstimateOpening",combinedFallback,StringComparison.Ordinal);
        Assert.True(combinedStart>=0&&combinedNegative>combinedStart&&combinedFallback>combinedNegative&&rootProjection>combinedFallback);
        Assert.Contains("ownedRoots == OwnedRootProjection.Estimate",scoped[combinedStart..combinedNegative]);
        Assert.Contains("token.ThrowIfCancellationRequested();",scoped[combinedNegative..combinedFallback]);
        Assert.Contains("eligible = Array.Empty<long>();",scoped[combinedNegative..combinedFallback]);
        Assert.Contains("SqlPlainPositionRead.ReadSchema32EstimateColors(conn, tx,",scoped);
        Assert.Contains("SqlPlainPositionRead.ReadSchema32Notes(conn, tx,",scoped);
        Assert.Contains("field: \"basis\", estimateScalarOnly: true, allowIneligible: true",scoped);
        Assert.Contains("SqlPurchasePriceOriginal.ReadSchema32ComponentAreas(conn, tx,",scoped);
        var opening=Read("src/GmcSmeta.App/EstimateView.ScopedDiscount.cs");
        Assert.Contains("ReadOwnedIdentity(conn, tx, _contractId, ct, renameAndOrder: true);",opening);
        Assert.Contains("companyRootExclusion=new(tx,structureIdentity,cursor)",opening);
        Assert.Contains("if (structureIdentity is null && cellOwner.CompanyId is >0) companyRootExclusion=new(tx,cellOwner,cursor)",opening);
        Assert.Contains("completeCursor: !cursor.IsPartial, companyRootExclusion: companyRootExclusion",opening);
    }
}
