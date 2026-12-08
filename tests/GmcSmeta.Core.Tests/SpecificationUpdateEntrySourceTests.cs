namespace GmcSmeta.Core.Tests;

public sealed class SpecificationUpdateEntrySourceTests
{
    private static string Source(string project, string path)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "EstimateView.xaml.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", project, path));
    }

    [Fact]
    public void ReconciliationIsSeparateAndScopedToTheOpenKp()
    {
        string Read(string name) => Source("GmcSmeta.App", name);
        var entry = Read("EstimateView.SpecificationUpdate.cs");
        Assert.Contains("AddSpecificationUpdateCommand(menu);", Read("EstimateView.xaml.cs"));
        Assert.Contains("_isKp && !_doc.IsStage && !_doc.StageRest", entry);
        Assert.Contains("SqlServerWorkspace.RequirePilotDatabase(_sqlConnectionString)", entry);
        Assert.Contains("new[] { document }", entry);
        Assert.Contains("plan.ContractId != _contractId || plan.Revision != revision", entry);
        Assert.Contains("preview.ShowDialog() != true", entry);
        Assert.Contains("RunEstimateMutationAsync(", entry);
        Assert.Contains("SqlServerExcelExistingUpdate.Apply(", entry);
        Assert.DoesNotContain("SqlServerExcelImport.Import(", entry);
        Assert.DoesNotContain("SqlServerExcelExistingUpdate.Apply(", Read("MainWindow.ExcelImport.cs"));
    }

    [Fact]
    public void ExistingPositionsUpdateOnlyQuantityAndProcurementRemainsProtected()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        var writes = System.Text.RegularExpressions.Regex.Matches(sql, @"\bUPDATE\s+\w+\s+SET\s+[^\r\n]+");
        var update = Assert.Single(writes.Cast<System.Text.RegularExpressions.Match>());
        Assert.Equal("UPDATE p SET qty=e.new_qty", update.Value);
        Assert.Contains("OR p.qty<>e.old_qty OR p.price<>e.old_price", sql);
        Assert.Contains("EXCEPT SELECT e.old_purchase_price,e.old_work_price", sql);
        Assert.Contains("EXISTS(SELECT 1 FROM dbo.procurement q WITH (HOLDLOCK) WHERE q.position_id=e.id)", sql);
        Assert.Contains("WHEN NOT MATCHED THEN INSERT", sql);
        Assert.DoesNotContain("DELETE FROM dbo.positions", sql);
        Assert.DoesNotContain("INSERT dbo.procurement", sql);
        Assert.DoesNotContain("UPDATE dbo.procurement", sql);
        Assert.DoesNotContain("DELETE FROM dbo.procurement", sql);
    }
}
