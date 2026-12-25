using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class EstimateReadBatchRoundtripSourceTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
    }

    [Fact]
    public void MaterialsBatchPreservesScopeOrderingAndNullableFields()
    {
        var statements = SqlServerCostSummary.MaterialsReadBatchSql.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, statements.Length);
        Assert.Contains("WHERE contract_id=@id ORDER BY [order], id", statements[0]);
        Assert.Contains("WHERE sy.contract_id=@id AND ISNULL(p.out_of_kp,0)=0", statements[1]);
        Assert.Contains("ORDER BY sy.[order], sy.id, p.[order], p.id", statements[1]);
        Assert.Contains("LEFT JOIN dbo.procurement pr ON pr.position_id=p.id", statements[1]);
        Assert.Contains("transport_amount, transport_cost, transport_note, locked", statements[2]);
        Assert.Contains("WHERE c.id=@id", statements[2]);
        Assert.Contains("LEFT JOIN dbo.tags t ON t.[key]=c.form",statements[2]);
        var code = Source("SqlServerCostSummary.Materials.cs");
        Assert.Single(code.Split("new SqlCommand(").Skip(1));
        Assert.Contains("SqlReadCancellation.Register(read, token)", code);
        Assert.Contains("var hasNext = r.NextResult();", code);
        Assert.Equal(2, code.Split("Next();").Length - 1);
    }

    [Fact]
    public void LinksBatchPreservesDocumentAndActScopesAndOrder()
    {
        var statements = SqlServerStages.StageLinksReadBatchSql.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, statements.Length);
        Assert.Contains("c.object_id= (SELECT object_id FROM dbo.contracts WHERE id=@full)", statements[0]);
        Assert.Contains("c.base_contract_id IN (SELECT id FROM dbo.contracts WHERE stage_of=@full)", statements[0]);
        Assert.EndsWith("ORDER BY c.id", statements[0]);
        Assert.Contains("a.contract_id=@full OR a.contract_id IN (SELECT id FROM dbo.contracts WHERE stage_of=@full)", statements[1]);
        Assert.EndsWith("ORDER BY a.id", statements[1]);
        var code = Source("SqlServerStages.Links.cs");
        Assert.Single(code.Split("new SqlCommand(").Skip(1));
        Assert.Contains("if (!r.NextResult())", code);
    }
}
