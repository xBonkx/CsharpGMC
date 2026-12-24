using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ExcelAppendComparisonOwnerTests
{
    private static DataTable Result(params int[] values)
    {
        var table=new DataTable();table.Columns.Add("state",typeof(int));
        foreach(var value in values)table.Rows.Add(value);
        return table;
    }

    [Fact]
    public void SameSnapshotOmitsExactlyTheDuplicateOwnerSelectNotTheIndependentGuardOrReceiptProbe()
    {
        var owner=SqlSectionOrderOriginal.OwnedIdentitySql;
        var fresh=SqlExcelAppendCommand.IndependentIdentitySql(true,true);
        var shared=SqlExcelAppendCommand.IndependentIdentitySql(false,true);
        Assert.Equal(owner+"\n"+shared,fresh);
        Assert.DoesNotContain(owner,shared);
        foreach(var link in new[]{"dbo.acts","dbo.act_lines","dbo.procurement","dbo.movements","dbo.shipment_lines","THROW 51007"})
            Assert.Contains(link,shared);
        Assert.EndsWith(SqlWriteGeneratedIds.FixtureColumnProbeSql,shared);
        Assert.Contains("DECLARE @excel_owner_positions TABLE",shared);
        Assert.Contains("stage_of=@id)",shared);
        Assert.Contains("base_contract_id=@id)",shared);
        Assert.Contains("child.stage_src=p.id",shared);
        Assert.Contains("child.parent_id=p.id",shared);
        Assert.Contains("sy.contract_id<>@id",shared);
        Assert.DoesNotContain("OR EXISTS(SELECT 1 FROM dbo.positions",shared);
        Assert.Equal(owner+"\n"+SqlExcelAppendCommand.IndependentIdentitySql(false,false),
            SqlExcelAppendCommand.IndependentIdentitySql(true,false));
    }

    [Theory]
    [InlineData(true,1,true)]
    [InlineData(false,1,true)]
    [InlineData(true,0,false)]
    [InlineData(false,0,false)]
    public void TheCapabilityRowIsConsumedInTheCorrectPosition(bool header,int state,bool expected)
    {
        using var owner=Result(42);using var slot=Result(state);
        using var reader=new DataTableReader(header ? new[]{owner,slot} : new[]{slot});
        if(header){Assert.True(reader.Read());Assert.False(reader.Read());}
        Assert.Equal(expected,SqlExcelAppendCommand.ReadIndependentTail(reader,header,true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingMalformedRepeatedOrTrailingProofIsNeverAccepted(bool header)
    {
        void Reject(params DataTable[] tail)
        {
            using var owner=Result(42);
            try
            {
                using var reader=new DataTableReader(header ? new[]{owner}.Concat(tail).ToArray() : tail);
                if(header){Assert.True(reader.Read());Assert.False(reader.Read());}
                Assert.Throws<SqlWriteDependencyException>(()=>SqlExcelAppendCommand.ReadIndependentTail(reader,header,true));
            }
            finally{foreach(var table in tail)table.Dispose();}
        }
        Reject(Result());Reject(Result(-1));Reject(Result(1,1));Reject(Result(1),Result(1));
        if(header)Reject();
    }
}
