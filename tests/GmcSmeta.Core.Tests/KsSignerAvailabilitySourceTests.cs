namespace GmcSmeta.Core.Tests;

public sealed class KsSignerAvailabilitySourceTests
{
    [Fact]
    public void TheOptionalSignerShowsTheActualUnavailabilityOnOpenAndReadback()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        string Source(string part) => File.ReadAllText(Path.Combine(root!.FullName, part));

        var snapshot = Source("src/GmcSmeta.Core/Db/SqlServerKsRequisites.cs");
        Assert.Contains("ReadOnlyReason.AdapterNotEnabled", snapshot);
        var capture = Source("src/GmcSmeta.Core/Db/SqlKsCustomerSignerCommand.cs");
        Assert.Contains("ReadOnlyReason.UnreviewedSqlShape", capture);
        Assert.Contains("ReadOnlyReason.ContractNotEligible", capture);
        Assert.Contains("SqlKsSitePartCommand.UnsupportedEditProjection", capture);
        var dialog = Source("src/GmcSmeta.App/KsRequisitesWindow.xaml.cs");
        Assert.Contains("box.ToolTip = value is not null ? null : signerExplanation", dialog);
        Assert.Contains("PublishOwned(values, cursor, editable, signerEditable, signerStatus);", dialog);
        Assert.Contains("PublishOwned(values, cursor, editable, signerEditable, signerStatus);",
            Source("src/GmcSmeta.App/KsRequisitesWindow.Scoped.cs"));
    }
}
