namespace GmcSmeta.Core.Tests;

public sealed class KsCustomerSignerDialogSourceTests
{
    [Fact]
    public void SignerInputObservesItsOwnAdmissionAndDoesNotSaveTwoDirtyFields()
    {
        var dialog = Source("KsRequisitesWindow.xaml.cs");
        var route = Source("KsRequisitesWindow.Scoped.cs");
        Assert.Contains("CustNameBox.TextChanged", dialog);
        Assert.Contains("box.IsReadOnly = locked || _signerEditable?.Get(field) is null || siteDirty", route);
        Assert.Contains("SitePartBox.IsReadOnly = locked || _editable is null || changed.Length != 0", route);
        Assert.Contains("if (dirtyCount > 1)", route);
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

    [Fact]
    public void PrintedCustomerPositionAndOrganizationUseTheSameProtectedEdit()
    {
        var dialog = Source("KsRequisitesWindow.xaml.cs");
        var route = Source("KsRequisitesWindow.Scoped.cs");
        Assert.Contains("CustPostBox.TextChanged", dialog);
        Assert.Contains("CustOrgBox.TextChanged", dialog);
        Assert.Contains("SqlKsCustomerSignerCommand.Field.Position", route);
        Assert.Contains("SqlKsCustomerSignerCommand.Field.Organization", route);
        Assert.Contains("r.CustomerPosition,r.CustomerOrganization,r.CustomerName", Source("KsExcelForms.cs"));
        Assert.Contains("r.CustomerPosition", Source("KsPdfForms.cs"));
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
