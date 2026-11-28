namespace GmcSmeta.Core.Tests;

public sealed class ProcurementStructuralReadbackSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void RequiredReadbackRejectsMissingPublicationAndInvalidatesRevision()
    {
        var source = Source("ProcurementPane.CommandScope.cs");
        Assert.Contains("if (await ReloadAsync(preserveStatus: true)) return;", source);
        Assert.Contains("Снимок не опубликован", source);
        Assert.Contains("_revision = \"\";", source);
        Assert.Contains("_needsReloadAfterAttach = true;", source);
        Assert.Contains("не повторяйте запись", source);
    }

    [Theory]
    [InlineData("ProcurementPane.Extras.cs", "var created =")]
    [InlineData("ProcurementPane.Extras.cs", "var updated =")]
    [InlineData("ProcurementPane.Extras.cs", "SetStatus($\"ДС №")]
    [InlineData("ProcurementPane.BulkExtras.cs", "SetStatus($\"Удалено:")]
    [InlineData("ProcurementPane.SheetImport.cs", "SetStatus($\"Импорт выполнен:")]
    public void StructuralSuccessRequiresPublishedSnapshot(string file, string marker)
    {
        var source = Source(file).Replace("\r\n", "\n");
        Assert.Contains("await RequireCommittedBuySnapshotAsync();\n            " + marker, source);
    }
}
