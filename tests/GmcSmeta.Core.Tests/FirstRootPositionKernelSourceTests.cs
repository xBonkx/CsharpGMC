namespace GmcSmeta.Core.Tests;

public sealed class FirstRootPositionKernelSourceTests
{
    [Fact]
    public void FirstRootUsesOneCallerTransactionAndRechecksBothNativeIdsAfterAudits()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        string Source(string file)=>File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db",file));
        var rootInsert=Source("SqlServerPositions.Insert.cs");
        Assert.Contains("ExistsOwnedEmptySection(conn, tx, contractId, systemId)",rootInsert);
        var emptyGuard=rootInsert.IndexOf("COUNT_BIG(*) FROM dbo.systems WITH (UPDLOCK,HOLDLOCK)",StringComparison.Ordinal);
        var section=rootInsert.IndexOf("InsertSectionInTransaction(conn, tx, contractId, FirstSectionName, firstSection).Id",StringComparison.Ordinal);
        var rootDml=rootInsert.IndexOf("INSERT INTO dbo.positions",StringComparison.Ordinal);
        var both=rootInsert.IndexOf("SqlDmlCount.Execute(log, VerifyFirstRootAndSectionSql)",StringComparison.Ordinal);
        Assert.True(emptyGuard>=0 && section>emptyGuard && rootDml>section && both>rootDml,
            "The guarded empty section must use the shared kernel before inserting and verifying its first root on the same transaction.");
        Assert.DoesNotContain("INSERT INTO dbo.systems",rootInsert);
        Assert.DoesNotContain(".Commit()",rootInsert);
        var sectionKernel=Source("SqlServerSections.cs");
        var fastPath=sectionKernel.IndexOf("if (onlySection) return new(id",StringComparison.Ordinal);
        var staging=sectionKernel.IndexOf("CREATE TABLE #section_order",StringComparison.Ordinal);
        Assert.True(fastPath>=0 && staging>fastPath,"An empty section plan must bypass renumbering SQL.");
        Assert.Contains("FirstSectionMatchesSql",sectionKernel);
        Assert.Contains("FirstSectionMatchesSql",rootInsert);
        Assert.Contains("BlankPositionMatchesSql",rootInsert);
    }
}
