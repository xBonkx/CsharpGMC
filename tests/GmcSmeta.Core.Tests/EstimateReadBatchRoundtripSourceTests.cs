using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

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

    [Theory]
    [InlineData(true, true, true, IsolationLevel.Snapshot, true, 20)]
    [InlineData(true, false, true, IsolationLevel.Snapshot, true, 19)]
    [InlineData(true, true, true, IsolationLevel.ReadCommitted, false, 20)]
    [InlineData(true, false, true, null, false, 19)]
    [InlineData(true, false, false, IsolationLevel.Snapshot, false, 19)]
    [InlineData(false, false, true, IsolationLevel.Snapshot, false, 18)]
    [InlineData(false, false, false, null, false, 18)]
    public void FullPositionReadRanksOnlyNativeKeysAndOnlyInTheOwnedSnapshot(
        bool native, bool identity, bool metadata, IsolationLevel? isolation, bool keyed, int columns)
    {
        var sql = EstimateReader.PositionReadSql(native, identity, metadata, isolation);
        var statements = sql.Split(';', StringSplitOptions.RemoveEmptyEntries);
        const string owner = " FROM positions p JOIN systems sy ON sy.id = p.system_id WHERE sy.contract_id = @id";
        const string order = "p.\"order\", p.id";
        const string ordinalProjection = "SELECT p.id, p.system_id, p.parent_id, p.num, p.name, p.unit, p.qty, p.price, " +
            "p.purchase_price, p.out_of_kp, p.note, p.\"order\", p.work_price, p.area_manual, p.basis, p.extra_json, p.formulas, p.cost_color";
        var fields = ordinalProjection + (columns >= 19 ? ", p.stage_src" : "") +
            (columns == 20 ? ",p.catalog_item_id AS identity_catalog_item_id" : "");
        if (!keyed)
        {
            Assert.Equal(fields + owner + " ORDER BY " + order, Assert.Single(statements));
            return;
        }
        Assert.Equal(3, statements.Length);
        Assert.Equal("DECLARE @estimatePositionKeys TABLE (seq bigint NOT NULL PRIMARY KEY CLUSTERED, id bigint NOT NULL)", statements[0]);
        Assert.Equal("INSERT INTO @estimatePositionKeys (seq,id) SELECT ROW_NUMBER() OVER (ORDER BY " + order + "), p.id" + owner, statements[1]);
        Assert.Equal(fields + " FROM @estimatePositionKeys k INNER LOOP JOIN positions p ON p.id=k.id ORDER BY k.seq OPTION (FORCE ORDER, MAXDOP 1)", statements[2]);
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
