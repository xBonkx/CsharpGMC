using System.Data;
using System.Reflection;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SummaryAgreementRowVersionTests
{
    [Fact]
    public void SummaryOwnerHeaderAndProcurementAllUseOneExactNativeRowVersionProjection()
    {
        const string canonical = "CONVERT(varchar(16),CONVERT(binary(8),g.row_version),2)";
        Assert.Equal(canonical,SqlSectionOrderOriginal.AgreementVersionHexSql);
        var procurement=(string)typeof(SqlPlainPositionRead).GetField("ProcurementOwnerColumns",
            BindingFlags.Static|BindingFlags.NonPublic)!.GetRawConstantValue()!;
        string[] statements =
        [
            SqlSectionOrderOriginal.EstimateCellIdentitySql,
            SqlFinancialGraphOriginal.IdentitySql,
            SqlFinancialGraphOriginal.NumberedMainPriceIdentitySql,
            SqlTotalsArticleOriginal.ReadSql(true,true,legalDocument:true),
            SqlTotalsArticleOriginal.ReadSql(true,true,stageGroup:true),
            SqlTotalsArticleOriginal.SmrOwnerSql(true),
            procurement
        ];
        foreach(var sql in statements)
        {
            Assert.Contains(canonical,sql);
            Assert.DoesNotContain("CONVERT(varchar(16),g.row_version,2)",sql);
        }
    }

    [Fact]
    public void NativeOwnerReceiptKeepsAllLeadingZerosAndDistinguishesNextAgreementVersion()
    {
        var epoch=Guid.NewGuid();
        var original=Owner("00000000000007D3");
        var peer=Owner("00000000000007D4");
        var target=new SqlWriteTarget(SqlWriteEntity.Agreement,3,"row_version");
        Assert.Equal("00000000000007D3",original.AgreementVersion);
        Assert.Equal(16,original.AgreementVersion!.Length);
        Assert.Equal(SqlWriteValue.From("00000000000007D3"),
            original.Dependencies().Single(e=>e.Target==target).Expected);
        Assert.NotEqual(original,peer);
        Assert.NotEqual(original.Dependencies().Single(e=>e.Target==target).Expected,
            peer.Dependencies().Single(e=>e.Target==target).Expected);

        SqlSectionIdentity Owner(string version)
        {
            using var table=new DataTable();
            Type[] types=[typeof(Guid),typeof(long),typeof(string),typeof(string),typeof(long),typeof(long),
                typeof(long),typeof(string),typeof(string),typeof(string),typeof(string),typeof(bool),
                typeof(long),typeof(string),typeof(long)];
            for(var i=0;i<types.Length;i++)table.Columns.Add("c"+i,types[i]);
            table.Rows.Add(epoch,92L,"special","main",30L,3L,DBNull.Value,"",version,"D-1",DBNull.Value,
                false,DBNull.Value,DBNull.Value,DBNull.Value);
            using var reader=table.CreateDataReader();
            return SqlSectionIdentity.ReadOwned(reader,11,default);
        }
    }
}
