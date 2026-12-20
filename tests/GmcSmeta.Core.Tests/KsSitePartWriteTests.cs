using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsSitePartWriteTests
{
    [Fact]
    public void ContractHeaderManifestMustDispatchTheExactDocumentPrintField()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName,"GmcSmeta.slnx"))) dir=dir.Parent;
        Assert.NotNull(dir);
        var db=Path.Combine(dir.FullName,"src","GmcSmeta.Core","Db");
        Assert.Contains("SqlKsSitePartCommand",File.ReadAllText(Path.Combine(db,"SqlWriteProtocolAdmission.cs")));
        Assert.Contains("is SqlKsSitePartCommand",File.ReadAllText(Path.Combine(db,"SqlWriteExecutor.cs")));
    }

    private static readonly Guid Epoch=Guid.NewGuid(), Session=Guid.NewGuid();
    private static readonly string Nonce=Guid.NewGuid().ToString("N");
    private static SqlKsSitePartCommand.Basis Draft(string? part=null) =>
        new(Epoch,23,7,9,"main",null,"5","3","000000000000001A",part);

    [Fact]
    public void OnlyOneDocumentFieldIsRequestedAndNativeNullIsRestored()
    {
        var original=Draft();
        var cmd=Assert.IsType<SqlKsSitePartCommand>(SqlKsSitePartCommand.Create(Nonce,original,"Блок Б ",Guid.NewGuid(),Session));
        var change=Assert.Single(cmd.Intent.Changes);
        Assert.Equal(new SqlWriteTarget(SqlWriteEntity.Contract,23,"ks_site_part"),change.Target);
        Assert.Null(change.Expected.Value);
        Assert.Equal("Блок Б ",change.Desired.Value);
        Assert.Equal(Nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(cmd.Kind,cmd));
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(cmd.Intent,[new(change.Target,change.Expected,change.Desired)]));
        var saved=original with {SitePart="Блок Б "};
        Assert.True(cmd.MatchesReadback(Session,result,saved));
        Assert.False(cmd.MatchesReadback(Guid.NewGuid(),result,saved));
        Assert.False(cmd.MatchesReadback(Session,result,saved with {AgreementId=10}));
        Assert.False(cmd.MatchesReadback(Session,result,saved with {LegalVersion="000000000000001B"}));
        Assert.False(cmd.MatchesReadback(Session,result,saved with {SitePart="Блок Б"}));
        Assert.False(cmd.MatchesReadback(Session,result,null));
        var undo=cmd.CreateInverse(Session,result,Guid.NewGuid()).Intent.Changes.Single();
        Assert.Equal("Блок Б ",undo.Expected.Value);
        Assert.Null(undo.Desired.Value);
        Assert.Throws<InvalidOperationException>(()=>cmd.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
    }

    [Fact]
    public void MissingOwnerOrUnrepresentableSitePartCannotSubmit()
    {
        Assert.Null(SqlKsSitePartCommand.Create(Nonce,Draft(),"",Guid.NewGuid(),Session));
        Assert.Throws<ArgumentException>(()=>SqlKsSitePartCommand.Create(Nonce,Draft(),new string('а',256),Guid.NewGuid(),Session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKsSitePartCommand.Create(Nonce,Draft() with {Kind="dop"},"А",Guid.NewGuid(),Session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKsSitePartCommand.Create(Nonce,Draft() with {AgreementId=0},"А",Guid.NewGuid(),Session));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlKsSitePartCommand.Create("bad",Draft(),"А",Guid.NewGuid(),Session));
    }

    [Theory]
    [InlineData(207, true)]  // Missing edit-only column
    [InlineData(208, true)]  // Missing edit-only relation
    [InlineData(8622, true)] // Reviewed index shape could not produce a seek plan
    [InlineData(229, false)]
    [InlineData(-2, false)]
    [InlineData(1205, false)]
    [InlineData(3960, false)]
    public void ReadOnlyFallbackIsLimitedToAnUnsupportedOptionalProjection(int error,bool expected) =>
        Assert.Equal(expected,SqlKsSitePartCommand.UnsupportedEditProjection(error));

    [Fact]
    public void SignedSiblingAndNativePostimageAreCheckedAroundTheJournal()
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while(dir is not null && !File.Exists(Path.Combine(dir.FullName,"GmcSmeta.slnx"))) dir=dir.Parent;
        var source=File.ReadAllText(Path.Combine(dir!.FullName,"src/GmcSmeta.Core/Db/SqlKsSitePartCommand.cs"));
        Assert.Contains("peer.agreement_id=g.id AND (a.signed IS NULL OR a.signed<>0)",source);
        Assert.Contains("WITH(FORCESEEK,HOLDLOCK)",source);
        Assert.Contains("DATALENGTH(ks_site_part)=DATALENGTH(@old)",source);
        var write=source.IndexOf("UPDATE dbo.contracts SET ks_site_part");
        var journal=source.IndexOf("SqlWriteReceiptStore.Record",write);
        Assert.True(write>=0 && journal>write && source.IndexOf("after.Basis!=desired",journal)>journal);
        Assert.DoesNotContain("UPDATE dbo.objects",source);
        Assert.DoesNotContain("UPDATE dbo.agreements",source);
    }
}
