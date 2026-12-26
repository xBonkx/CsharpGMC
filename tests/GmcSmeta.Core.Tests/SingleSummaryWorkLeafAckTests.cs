using GmcSmeta.Core.Db;
using Microsoft.Data.Sqlite;

namespace GmcSmeta.Core.Tests;

public sealed class SingleSummaryWorkLeafAckTests
{
    [Theory]
    [InlineData("work_cost")]
    [InlineData("work_sell")]
    public void OwnLeafAcceptsOnlyMatchingFieldAndRetainsOtherRawOperands(string field)
    {
        CostSummaryRow Native(double? cost,double? sell,double qty=2d,long? procurement=null)
        {
            var row=SqlServerCostSummary.MapNativeSummaryPosition(14,3,"QA","m",qty,9.25d,5d,cost,sell,null,
                "","","",true,procurement);
            var rows=new List<CostSummaryRow>{row};
            SqlServerCostSummary.FinalizePrivateSummaryRows(rows,default,new SqlServerCostSummary.SummaryComponentCosts(true));
            return rows[0];
        }
        var before=Native(null,null);var after=field=="work_cost"?Native(7d,null):Native(null,7d);
        var delta=new SqlWriteAppliedChange(new(SqlWriteEntity.Position,14,field),SqlWriteValue.From(null),SqlWriteValue.From(7d));
        Assert.True(SqlServerCostSummary.IsSingleWorkLeaf(before,14));
        Assert.False(SqlServerCostSummary.IsSingleWorkLeaf(before,15));
        Assert.False(SqlServerCostSummary.IsSingleWorkLeaf(before with {},14));
        Assert.False(SqlServerCostSummary.IsSingleWorkLeaf(Native(null,null,procurement:8),14));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(before,delta,before:true));
        Assert.True(SqlServerCostSummary.MatchesNativeSummaryWork(after,delta,before:false));
        Assert.True(SqlServerCostSummary.CanPatchCostRow(before,after,field));
        Assert.True(SqlServerCostSummary.CanPatchCostRow(after,before,field));
        Assert.False(SqlServerCostSummary.CanPatchCostRow(before,field=="work_cost"?
            Native(7d,null,Math.BitIncrement(2d)):Native(null,7d,Math.BitIncrement(2d)),field));
    }

    [Fact]
    public void OneSelectRejectsAnyPhysicalChildNewProcurementOrWrongContract()
    {
        // Exercise the production predicate/column list, replacing only the
        // engine-specific schema and NULL function in this in-memory fixture.
        using var conn=new SqliteConnection("Data Source=:memory:");conn.Open();
        void Exec(string text)
        {
            using var cmd=conn.CreateCommand();cmd.CommandText=text;cmd.ExecuteNonQuery();
        }
        Exec("""
            CREATE TABLE contracts(id INTEGER,smr_mode TEXT);
            CREATE TABLE systems(id INTEGER,contract_id INTEGER,[order] INTEGER);
            CREATE TABLE positions(id INTEGER,system_id INTEGER,name TEXT,unit TEXT,qty REAL,price REAL,purchase_price REAL,
              work_cost REAL,work_sell REAL,out_of_kp INTEGER,parent_id INTEGER,cost_color TEXT,cost_note TEXT,[order] INTEGER);
            CREATE TABLE procurement(id INTEGER,position_id INTEGER,cost_price REAL,supplier_id INTEGER);
            CREATE TABLE suppliers(id INTEGER,name TEXT);
            INSERT INTO contracts VALUES(5,'sum');
            INSERT INTO systems VALUES(3,5,0);
            INSERT INTO positions(id,system_id,qty,price,work_cost) VALUES(14,3,2,9.25,7);
            """);
        using var read=conn.CreateCommand();
        read.CommandText=SqlServerCostSummary.SingleWorkLeafSql.Replace("dbo.","").Replace("ISNULL(","COALESCE(");
        Assert.Single(read.CommandText.Split(';',StringSplitOptions.RemoveEmptyEntries));
        read.Parameters.AddWithValue("@id",5);read.Parameters.AddWithValue("@position0",14);
        bool Found()
        {
            using var r=read.ExecuteReader();
            bool found=r.Read();
            if(found)
            {
                Assert.Equal(18,r.FieldCount);
                Assert.Equal(2d,r.GetDouble(4));Assert.Equal(9.25d,r.GetDouble(5));
                Assert.Equal(7d,r.GetDouble(7));Assert.True(r.IsDBNull(8));Assert.False(r.Read());
            }
            Assert.False(r.NextResult());
            return found;
        }
        Assert.True(Found());
        Exec("INSERT INTO positions(id,system_id,parent_id,out_of_kp) VALUES(15,999,14,1);");
        Assert.False(Found()); // outside, even in a different system, with no price
        Exec("UPDATE positions SET parent_id=20 WHERE id=15;");
        Assert.True(Found());
        Exec("INSERT INTO procurement(id,position_id) VALUES(42,14);");
        Assert.False(Found());
        Exec("UPDATE procurement SET position_id=20;");
        read.Parameters["@id"].Value=6;
        Assert.False(Found());
    }
}
