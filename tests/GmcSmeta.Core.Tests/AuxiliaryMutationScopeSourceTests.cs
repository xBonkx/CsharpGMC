namespace GmcSmeta.Core.Tests;

public sealed class AuxiliaryMutationScopeSourceTests
{
    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    [Fact]
    public void CatalogPreviewIsCheckedBeforeFirstMergeWrite()
    {
        var sql = Source("GmcSmeta.Core", "Db/SqlServerCatalog.cs");
        Assert.Contains("ReadMergeTarget(conn, tx, itemId, key)", sql);
        var guard = sql.IndexOf("RequireMergePreview(preview, itemId", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < sql.IndexOf("UPDATE dbo.price_history", StringComparison.Ordinal));
        var ui = Source("GmcSmeta.App", "WorkspaceQueryWindows.cs");
        Assert.Contains("SqlServerCatalog.PreviewMerge(", ui);
        Assert.Contains("preview.Target is { } target", ui);
        Assert.Contains("revision, item.Uses, preview", ui);
    }

    [Fact]
    public void PtoCopyAndDeleteUseTheDisplayedRowRevision()
    {
        var list = Source("GmcSmeta.Core", "Domain/PtoPackageListProjection.cs");
        Assert.Contains("Revision=p.Revision", list);
        var ui = Source("GmcSmeta.App", "PtoWindow.Packages.cs");
        Assert.Contains("current.Revision!=selected.Revision", ui);
        Assert.Contains("current.ContractId!=selected.ContractId", ui);
        Assert.Contains("archive.Sql.Copy(p.Id,p.Revision,p.ObjectId)", ui);
        var sql = Source("GmcSmeta.Core", "Db/SqlServerPto.cs");
        Assert.Contains("SaveCore(copy,null,existing)", sql);
        var guard = sql.IndexOf("if(copySource is not null)", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < sql.IndexOf("INSERT dbo.gmc_pto_packages(id", guard, StringComparison.Ordinal));
        Assert.Contains("WHERE id=@id AND object_id=@obj AND revision=@rev", sql);
    }

    [Fact]
    public void LetterCopyRechecksItsPersistedSourceInTheWriteTransaction()
    {
        var ui = Source("GmcSmeta.App", "LettersWindow.xaml.cs");
        Assert.Contains("current.Revision != source.Revision", ui);
        var sql = Source("GmcSmeta.Core", "Db/SqlServerLetters.cs");
        Assert.Contains("copySource: source", sql);
        Assert.Contains("Read(conn, tx, copySource.Id, true, out var sourceJson)", sql);
        Assert.Contains("current.Revision != copySource.Revision", sql);
        Assert.Contains("current.AgreementId != copySource.AgreementId", sql);
    }
}
