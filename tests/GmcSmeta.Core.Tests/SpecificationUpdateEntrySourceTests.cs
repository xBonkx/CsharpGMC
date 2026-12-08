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
    public void CollapsedAreaDocumentsAreRejectedBeforePreviewAndWrite()
    {
        var sql = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.cs"));
        Assert.Equal(2, sql.Split("RequireUncollapsedSpecification(r, 4);", StringSplitOptions.None).Length - 1);
        Assert.Equal(2, sql.Split("END,c.m2_mode", StringSplitOptions.None).Length - 1);
        Assert.Contains("reader.IsDBNull(ordinal) || reader.GetString(ordinal) != \"\"", sql);
        var undo = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.Undo.cs"));
        Assert.Contains("END,c.m2_mode", undo);
        Assert.Contains("RequireUncollapsedSpecification(reader, 4);", undo);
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
        Assert.Contains("WHERE q.position_id=e.id AND ", sql);
        Assert.Contains("WHERE q.position_id=p.id AND ", sql);
        Assert.Contains("q.source=N'buy'", sql);
        Assert.Contains("q.stage=N'plan'", sql);
        Assert.Contains("q.order_ref=N'' AND q.invoice_ref=N''", sql);
        Assert.Contains("q.paid_date IS NULL AND q.due_date IS NULL AND q.cost_price IS NULL", sql);
        Assert.Contains("q.direct_to_site=0 AND q.replacement=N''", sql);
        Assert.Contains("THEN 0 ELSE 1 END=1", sql);
        var undo = Source("GmcSmeta.Core", Path.Combine("Db", "SqlServerExcelExistingUpdate.Undo.cs"));
        Assert.Contains("WHERE q.position_id=e.id AND ", undo);
        Assert.Contains("ProtectedProcurement", undo);
        Assert.Contains("WHEN NOT MATCHED THEN INSERT", sql);
        Assert.DoesNotContain("DELETE FROM dbo.positions", sql);
        Assert.DoesNotContain("INSERT dbo.procurement", sql);
        Assert.DoesNotContain("UPDATE dbo.procurement", sql);
        Assert.DoesNotContain("DELETE FROM dbo.procurement", sql);
    }
}
