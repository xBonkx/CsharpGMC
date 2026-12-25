using System.Data;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryOpeningSingleSourceTests
{
    [Theory]
    [InlineData(false, false, 16)]
    [InlineData(false, true, 17)]
    [InlineData(true, false, 23)]
    [InlineData(true, true, 23)]
    public void OneSourcePerDisplaySetWithoutMovingProcurementOrdinals(bool suppliers, bool procurement, int columns)
    {
        var sql = SqlServerCostSummary.OpeningSummaryBatch(suppliers, procurement);
        var sets = sql.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(6, sets.Length);
        Assert.Contains("id,name,parent_id,smr_amount", sets[0]);
        Assert.Contains("p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0", sets[1]);
        Assert.EndsWith("ORDER BY sy.[order], sy.id, p.[order], p.id", sets[1]);
        var root = sets[1][..sets[1].IndexOf(" FROM dbo.positions", StringComparison.Ordinal)].Split(',');
        Assert.Equal(columns, root.Length);
        Assert.Equal("p.work_price", root[13].Trim());
        if (columns > 16) Assert.Equal("pr.id", root[16].Trim());
        if (suppliers) Assert.Contains("c.locked=0 AND p.stage_src IS NULL", root[22]);
        Assert.StartsWith("SELECT p.parent_id, p.system_id, p.qty, p.id,", sets[2]);
        var children=sets[2][..sets[2].IndexOf("FROM dbo.positions",StringComparison.Ordinal)].Split(',');
        Assert.Equal(suppliers||procurement?9:7,children.Length);
        if(suppliers||procurement)
        {
            Assert.Equal("pr.id",children[7].Trim());
            Assert.Equal("pr.supplier_id",children[8].Trim());
        }
        Assert.Contains("p.parent_id IS NOT NULL OR ISNULL(p.out_of_kp,0)=1", sets[2]);
        Assert.EndsWith("ORDER BY p.[order], p.id", sets[2]);
        Assert.StartsWith("SELECT transport_amount, transport_cost, pnr_cost, pnr_amount, consumables_cost, other_cost, reserve_cost, ",sets[4]);
        Assert.Contains(Totals.OpeningTermsColumns,sets[4]);
        Assert.EndsWith(" FROM dbo.contracts WHERE id=@id",sets[4]);
        Assert.Single(sets.Where(q => q.Contains("FROM dbo.contracts WHERE id=@id") || q.Contains("FROM contracts WHERE id=@id")));
        Assert.DoesNotContain("stage.stage_of", sql);
        Assert.EndsWith(Totals.OwnedTagsSql, sql);
        Assert.DoesNotContain("COUNT(*)", sql);
        Assert.Equal(2, sets.Count(q => q.Contains("FROM dbo.positions")));
    }

    [Theory]
    [InlineData(true, 7)]
    [InlineData(true, 8)]
    [InlineData(false, 7)]
    public void SummaryArticlesRemainNullableAndCanonicalTermsRequireSameTableAndOwner(bool sameTable,int sourceId)
    {
        static DataTable Native(params object?[] fields)
        {
            var t=new DataTable();
            for(int i=0;i<fields.Length;i++) t.Columns.Add("c"+i,typeof(object));
            t.Rows.Add(fields.Select(v=>v??DBNull.Value).ToArray());
            return t;
        }
        object?[] articles=[null,0d,null,-2.015d,-.125d,null,-0d];
        object?[] terms=[sourceId,"kp","q",20d,"percent",null,15d,null,-2.015d,3.14159265358979d];
        using var old=Native(terms); using var oldReader=old.CreateDataReader();
        var canonical=Totals.ReadOwnedContractTerms(oldReader);
        if (!sameTable) terms[3]="unproven foreign VAT must not be decoded";
        using var joined=Native([..articles,..terms,sameTable]); using var reader=joined.CreateDataReader();
        Assert.True(reader.Read());
        var a=SqlServerCostSummary.ReadSummaryArticles(reader);
        Assert.Equal(0m,a.TransportSell); Assert.Equal(0m,a.TransportCost); Assert.Null(a.PnrCost);
        Assert.Equal(-2.015m,a.PnrSell); Assert.Equal(-.125m,a.Consumables); Assert.Null(a.Other); Assert.Equal(0m,a.Reserve);
        var h=Totals.ReadOpeningTerms(reader,7,7);
        Assert.Equal(sameTable && sourceId==7 ? canonical : null,h);
        if (h is null) Assert.Null(new SqlServerCostSummary.OpeningClientInputs().Finish(7,h,new TagRules(),[],default));
    }

    private static CostSummaryRow Row(long id, int system, decimal qty, decimal price) =>
        new(id, system, "", "", qty, "", 0, 0, 0, 0, false, false, false, false,
            null, price, 333m, 999m, false, null, false, false);

    [Theory]
    [InlineData("sum", true)]
    [InlineData("systems", false)]
    [InlineData("percent", true)]
    [InlineData("pos", false)]
    [InlineData("pos", true)]
    public void MatchesIndependentFullClientReader(string mode, bool roundRows)
    {
        static DataTable Table(params object[] first)
        {
            var t = new DataTable();
            for (var i = 0; i < first.Length; i++) t.Columns.Add("c" + i, first[i].GetType());
            t.Rows.Add(first);
            return t;
        }
        var tags = Table("q", roundRows ? "{\"round_rows\":true,\"vat_top\":true}" : "{}");
        var head = Table(7L, "kp", "q", 20d, mode, 11d, 15d, -3d, 2d, 7d);
        var systems = Table(10L, 7L, 4d); systems.Rows.Add(20L, 7L, -5d); systems.Rows.Add(30L, 7L, 7d);
        var positions = Table(10L, 1.5d, 1.005d, -7.005d);
        positions.Rows.Add(10L, -1d, 1.005d, DBNull.Value); positions.Rows.Add(20L, 1d, 2.005d, 8.005d);
        using var canonical = new DataTableReader([tags, head, systems, positions, Table(7L, 6L)]);
        var expected = Assert.Single(Totals.ReadSqlResultSets(canonical, out var tagsRead, true, default));
        using var header = head.CreateDataReader();
        var terms = Totals.ReadOwnedContractTerms(header);

        var inputs = new SqlServerCostSummary.OpeningClientInputs();
        inputs.System(20, -5); inputs.System(30, 7); inputs.System(10, 4);
        var rows = new[] { Row(5, 20, 1, 2.005m), Row(9, 10, 1.5m, 1.005m), Row(3, 10, -1, 1.005m) };
        inputs.Root(rows[0], 8.005m); inputs.Root(rows[1], -7.005m); inputs.Root(rows[2], 0);
        // Includes unpriced and outside positions; duplicate procurement joins are not positions.
        foreach (var id in new long[] { 70, 70, 41, 12, 12 }) inputs.Component(id);
        Assert.Equal(expected, inputs.Finish(7, terms, tagsRead, rows, default));
        Assert.Null(inputs.Finish(8, terms, tagsRead, rows, default));
        Assert.Null(inputs.Finish(7, null, tagsRead, rows, default));
        Assert.Throws<OperationCanceledException>(() => inputs.Finish(7, terms, tagsRead, rows, new(true)));
        inputs.Component(null);
        Assert.Null(inputs.Finish(7, terms, tagsRead, rows, default));
    }

    [Fact]
    public void EmptyDocumentIsExactButMissingSystemRequiresFullRead()
    {
        var header = new TotalsContract(1, "kp", "", 0, "pos", 0, 0, 0, 0);
        var rules = new TagRules();
        var inputs = new SqlServerCostSummary.OpeningClientInputs();
        Assert.Equal(Totals.CalculateOne(rules, header, [], [], 0), inputs.Finish(1, header, rules, [], default));
        var orphan = Row(1, 200, 1, 2);
        inputs.Root(orphan, 1);
        Assert.Null(inputs.Finish(1, header, rules, [orphan], default));
    }

    [Theory]
    [InlineData("sum",false)]
    [InlineData("pos",false)]
    [InlineData("percent",false)]
    [InlineData("systems",false)]
    [InlineData("sum",true)]
    [InlineData("pos",true)]
    [InlineData("percent",true)]
    [InlineData("systems",true)]
    public void SummaryAndTotalsOpeningFinishTheSameExactNativeCapture(string mode,bool metadata)
    {
        var rules=new TagRules();
        var terms=new TotalsContract(7,"kp","q",20m,mode,19m,15m,2m,3m,0m);
        var raw=Totals.NativeClientValues.Read(2d,10d,7d);
        var row=SqlServerCostSummary.MapNativeSummaryPosition(1,14,"Клапан","шт",2d,10d,6d,3d,4d,null,"","","",true,null);
        var inputs=new SqlServerCostSummary.OpeningClientInputs();
        inputs.System(14,11m); inputs.Root(row,7m,raw);
        var capture=new Totals.ClientCapture(requireNative:true);
        var selected=SqlServerCostSummary.OpeningCapture(metadata?null:capture,metadata?capture:null);
        Assert.Same(capture,selected);
        Assert.Null(SqlServerCostSummary.OpeningCapture(null,null));
        Assert.Throws<InvalidOperationException>(()=>SqlServerCostSummary.OpeningCapture(capture,new Totals.ClientCapture(true)));
        Assert.Null(inputs.Finish(7,null,rules,[row],default,selected)); // fallback still has an unused capture
        var actual=inputs.Finish(7,terms,rules,[row],default,selected);
        var expected=Totals.CalculateOne(rules,terms,[new(14,11m)],[new(14,2m,10m,7m,false,false)],1);
        Assert.Equal(expected,actual);
        var basis=Assert.IsType<Totals.ClientBasis>(capture.Basis);
        Assert.Same(actual,basis.Document);
        Assert.True(basis.MatchesDisplayed([row]));
        Assert.True(basis.MatchesRow(new(1,14,2m,10m,7m){Native=raw}));
        Assert.False(basis.MatchesRow(new(1,14,2m,10m,7m){Native=Totals.NativeClientValues.Read(2d,10d,Math.BitIncrement(7d))}));
    }

    [Fact]
    public void RealOwnedSummaryPassesDirectCaptureThroughTheExistingOpeningAndOnlyFallsBackOnMissingTerms()
    {
        string Source(string file)
        {
            var root=new DirectoryInfo(AppContext.BaseDirectory);
            while(root is not null && !File.Exists(Path.Combine(root.FullName,file))) root=root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName,file));
        }
        var app=Source("src/GmcSmeta.App/EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("openingSummary: true, plainProbe: plainProbe,clientCapture:clientCapture",app);
        Assert.Contains("new GmcSmeta.Core.Domain.Totals.ClientCapture(requireNative:true)",app);
        var read=Source("src/GmcSmeta.Core/Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("if (openingSummary && (transaction is null || rehearsalSchema != 32 || contractId <= 0))",read);
        Assert.Contains("var openingCapture = openingSummary ? OpeningCapture(clientCapture, totalsMetadata?.Client) : null;",read);
        Assert.Contains("client?.Root(row, Totals.ReadClientAmount(r, 13), openingCapture is not null",read);
        Assert.Contains("documentTotals = client.Finish(contractId, header, rules, rows, token, openingCapture);",read);
        Assert.Contains("if ((!openingSummary || documentTotals is null) && contractId > 0)",read);
    }

}
