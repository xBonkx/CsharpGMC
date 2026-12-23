using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class FinancialSnapshotBasisTests
{
    private static readonly Guid Epoch = Guid.NewGuid();
    private const long Owner = 17;
    private static DataTable Table(string[] names, params object?[][] rows)
    {
        var table = new DataTable();
        for (var i=0;i<names.Length;i++)
            table.Columns.Add(names[i],rows.Select(r=>r[i]).FirstOrDefault(v=>v is not null)?.GetType() ?? typeof(long));
        foreach (var row in rows) table.Rows.Add(row);
        return table;
    }

    private static DataTable Identity(int count)
    {
        object?[] row=[Epoch,9L,"","kp",null,null,null,"",null,"17",null,false,null,null,null];
        return Table(Enumerable.Range(0,row.Length).Select(i=>$"f{i}").ToArray(),Enumerable.Repeat(row,count).ToArray());
    }
    private static DataTable[] Graph(long owner = Owner) =>
    [
        Table(["id","object_id","locked"],[owner,9L,false]),
        Table(["id","contract_id"],[5L,owner]),
        Table(["id","system_id","price","formulas"],[11L,5L,Math.BitIncrement(12.5d),null]),
        Table(["id","signed"],[4L,true]), Table(["id","act_id","price"],[7L,4L,10.5d]),
        Table(["id","archived"],[9L,false]), Table(["id","rules"])
    ];

    [Fact]
    public void OnePacketUsesUnchangedStatementsAndPreservesOrdinalsAndNativeValues()
    {
        var packet=SqlFinancialGraphOriginal.SnapshotBasisSql;
        Assert.StartsWith(SqlFinancialGraphOriginal.IdentitySql+"\nIF @@ROWCOUNT <> 1 RETURN;",packet);
        Assert.EndsWith(SqlLinkedFinancialGraph.Sql,packet);
        Assert.Contains("DECLARE @owner bigint=@id;",packet);
        using var joined=new DataTableReader([Identity(1),..Graph()]);
        var (identity,graph)=SqlFinancialGraphOriginal.DecodeSnapshotBasis(joined,Owner,null,default);
        using var separateIdentity=new DataTableReader(Identity(1));
        using var separateGraph=new DataTableReader(Graph());
        Assert.Equal(SqlSectionIdentity.ReadOwned(separateIdentity,Owner,default),identity);
        Assert.True(SqlLinkedFinancialGraph.Same(SqlLinkedFinancialGraph.Read(Owner,separateGraph,null)!,graph));
        Assert.True(graph.Cells[new(SqlWriteEntity.Position,11,"price")].MatchesNative(Math.BitIncrement(12.5d)));
        Assert.True(graph.Cells[new(SqlWriteEntity.Act,4,"signed")].MatchesNative(true));
        Assert.Null(graph.Cells[new(SqlWriteEntity.Position,11,"formulas")].Value);
    }

    [Theory]
    [InlineData("main",false)]
    [InlineData("dop",false)]
    [InlineData("kp",true)]
    public void EstimateCellPacketRetainsNumberedLegalOrPhysicalStageIdentity(string kind,bool stage)
    {
        var packet=SqlFinancialGraphOriginal.EstimateCellSnapshotBasisSql;
        Assert.StartsWith(SqlSectionOrderOriginal.EstimateCellIdentitySql+"\nIF @@ROWCOUNT <> 1 RETURN;",packet);
        Assert.EndsWith(SqlLinkedFinancialGraph.Sql,packet);
        Assert.NotEqual(SqlFinancialGraphOriginal.SnapshotBasisSql,packet);
        object?[] row=[Epoch,9L,"",kind,3L,5L,kind=="dop" ? 7L : null,stage ? "" : "2",
            "0000000000000003","17",kind=="dop" ? "BASE" : null,false,stage ? 23L : null,stage ? "dop" : null,stage ? 7L : null];
        var names=Enumerable.Range(0,row.Length).Select(i=>$"f{i}").ToArray();
        var graphSets=Graph();
        graphSets[0].Columns.Add("stage_of",typeof(long));
        graphSets[0].Rows[0]["stage_of"]=row[12] ?? DBNull.Value;
        using var joined=new DataTableReader([Table(names,row),..graphSets]);
        var (identity,graph)=SqlFinancialGraphOriginal.DecodeSnapshotBasis(joined,Owner,null,default,estimateCells:true);
        using var single=new DataTableReader(Table(names,row));
        Assert.Equal(SqlSectionIdentity.ReadOwned(single,Owner,default),identity);
        Assert.Equal(row[12],identity.StageOf);
        Assert.Equal(row[14],identity.ParentBaseId);
        using var separateGraph=new DataTableReader(graphSets);
        Assert.True(SqlLinkedFinancialGraph.Same(SqlLinkedFinancialGraph.Read(Owner,separateGraph,null)!,graph));
        Assert.True(graph.Cells[new(SqlWriteEntity.Act,4,"signed")].MatchesNative(true));

        row[11]=true;
        using var signed=new DataTableReader(Table(names,row)); // refuses before requesting a graph
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(signed,Owner,null,default,estimateCells:true));
    }

    private static DataTable LinkedOwner(string? parentAnnex, int count=1, bool locked=false)
    {
        object?[] row=[Epoch,9L,"","kp",3L,5L,null,"","0000000000000003","17",null,locked,23L,
            "dop",7L,"ДС-12",parentAnnex,"Прил. 1"];
        return Table(Enumerable.Range(0,row.Length).Select(i=>$"f{i}").ToArray(),Enumerable.Repeat(row,count).ToArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Прил. 02")]
    public void LinkedSummaryUsesAllThreeExtraFieldsAndReusesWarmGraph(string? annex)
    {
        var packet=SqlFinancialGraphOriginal.SummaryPlanSnapshotBasisSql;
        Assert.StartsWith(SqlSectionOrderOriginal.SummaryPlanIdentitySql.TrimEnd(';')+" AND pm.epoch=@epoch;\nIF @@ROWCOUNT <> 1 RETURN;",packet);
        Assert.EndsWith(SqlLinkedFinancialGraph.Sql,packet);
        var nonce=Guid.NewGuid().ToString("N");
        using var joined=new DataTableReader([LinkedOwner(annex),..Graph()]);
        var cold=SqlFinancialGraphCommand.DecodeSummaryPlanBasis(joined,null,nonce,Owner,Epoch,null,default);
        Assert.Equal(23L,cold.Identity.StageOf);
        Assert.Equal(7L,cold.Identity.ParentBaseId);
        Assert.Equal(new SqlFinancialGraphOriginal.PlanLink("ДС-12",annex,"Прил. 1"),cold.SummaryLink);
        using var separateGraph=new DataTableReader(Graph());
        Assert.True(SqlLinkedFinancialGraph.Same(SqlLinkedFinancialGraph.Read(Owner,separateGraph,null)!,cold.Graph));
        using var identityOnly=new DataTableReader(LinkedOwner(annex));
        var warm=SqlFinancialGraphCommand.DecodeSummaryPlanBasis(identityOnly,null,nonce,Owner,Epoch,cold with { SummaryLink=null },default);
        Assert.Same(cold.Graph,warm.Graph);
        Assert.Equal(cold.SummaryLink,warm.SummaryLink);

        using var alien=new DataTableReader(LinkedOwner(annex));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.DecodeSummaryPlanBasis(alien,null,
            nonce,Owner,Epoch,cold with { FixtureNonce=Guid.NewGuid().ToString("N") },default));
        using var extra=new DataTableReader([LinkedOwner(annex),..Graph()]);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.DecodeSummaryPlanBasis(extra,null,nonce,Owner,Epoch,cold,default));
    }

    [Fact]
    public void LinkedSummaryRejectsStaleEpochUnsignedIdentityFailureAndWrongGraphOwner()
    {
        var nonce=Guid.NewGuid().ToString("N");
        void Reject(DataTable[] sets,Guid epoch)
        {
            using var reader=new DataTableReader(sets);
            Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphCommand.DecodeSummaryPlanBasis(reader,null,
                nonce,Owner,epoch,null,default));
        }
        Reject([LinkedOwner("",count:0)],Epoch);
        Reject([LinkedOwner("",count:2)],Epoch);
        Reject([LinkedOwner("",locked:true)],Epoch);
        Reject([LinkedOwner("")],Guid.NewGuid());
        Reject([LinkedOwner(""),..Graph(Owner+1)],Epoch);
    }

    [Fact]
    public void MissingDuplicateForeignAndIncompleteResultsAreNeverAccepted()
    {
        using var missing=new DataTableReader(Identity(0));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(missing,Owner,null,default));
        using var duplicate=new DataTableReader(Identity(2));
        Assert.Throws<InvalidDataException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(duplicate,Owner,null,default));
        using var foreign=new DataTableReader([Identity(1),..Graph(Owner+1)]);
        Assert.Throws<SqlWriteDependencyException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(foreign,Owner,null,default));
        using var shortGraph=new DataTableReader([Identity(1),..Graph().SkipLast(1)]);
        Assert.Throws<InvalidDataException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(shortGraph,Owner,null,default));
        using var extra=new DataTableReader([Identity(1),..Graph(),Table(["unexpected"])]);
        Assert.Throws<InvalidDataException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(extra,Owner,null,default));
        using var canceled=new DataTableReader([Identity(1),..Graph()]);
        Assert.Throws<OperationCanceledException>(()=>SqlFinancialGraphOriginal.DecodeSnapshotBasis(canceled,Owner,null,new(true)));
    }
}
