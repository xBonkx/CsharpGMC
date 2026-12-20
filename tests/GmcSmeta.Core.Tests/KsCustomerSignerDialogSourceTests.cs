namespace GmcSmeta.Core.Tests;

public sealed class KsCustomerSignerDialogSourceTests
{
    [Fact]
    public void SignerInputObservesItsOwnAdmissionAndDoesNotSaveTwoDirtyFields()
    {
        var dialog = Source("KsRequisitesWindow.xaml.cs");
        var route = Source("KsRequisitesWindow.Scoped.cs");
        Assert.Contains("CustNameBox.TextChanged", dialog);
        Assert.Contains("CustNameBox.IsReadOnly = locked || _signerEditable is null || sitePartDirty;", route);
        Assert.Contains("SitePartBox.IsReadOnly = locked || _editable is null || signerDirty;", route);
        Assert.Contains("sitePartDirty && signerDirty", route);
    }

    [Fact]
    public void SignerUsesTheSameQueueAndReadbackWithoutAnyLegacyWriter()
    {
        var route = Source("KsRequisitesWindow.Scoped.cs");
        Assert.Contains("SqlKsCustomerSignerCommand.Create(", route);
        Assert.Contains("command.MatchesReadback(_session, result, snapshot.SignerEditable)", route);
        Assert.Single(route.Split("queue.EnqueueScoped(", StringSplitOptions.None).Skip(1));
        Assert.Single(route.Split("SqlWriteExecutor.ReconcileOwnedSchema32(", StringSplitOptions.None).Skip(1));
        Assert.DoesNotContain("SqlServerKsRequisites.Save(", route);
    }

    private static string Source(string file)
    {
        const string app = "src/GmcSmeta.App";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, app))) root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, app, file));
    }
}
