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

    [Theory]
    [InlineData("SqlActChargeCommand", "g")]
    [InlineData("SqlActLifecycleCommand", "g")]
    [InlineData("SqlAgreementCompanyCommand", "a")]
    [InlineData("SqlContractDiscountCommand", "g")]
    [InlineData("SqlFinancialGraphCommand.HistoricalKpSale", "g")]
    [InlineData("SqlKsCustomerSignerCommand", "a")]
    [InlineData("SqlKsGroupCommand", "g")]
    [InlineData("SqlKsSitePartCommand", "g")]
    [InlineData("SqlOwnedAgreementSubjectCommand", "a")]
    [InlineData("SqlServerWorkspace.ContractHeaderCommand", "g")]
    [InlineData("SqlServerWorkspace.ContractLockCommand", "g")]
    [InlineData("SqlStageCreationCommand", "g")]
    [InlineData("SqlStageRenameCommand", "g")]
    public void LegalOwnerReaderUsesCanonicalProjectionForItsPhysicalAlias(string file, string alias)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx")))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file + ".cs"));
        var member = alias == "a" ? nameof(SqlSectionOrderOriginal.AgreementVersionHexSqlForA)
            : nameof(SqlSectionOrderOriginal.AgreementVersionHexSql);
        Assert.Contains("{" + nameof(SqlSectionOrderOriginal) + "." + member + "}", source);
        Assert.DoesNotContain("CONVERT(varchar(16)," + alias + ".row_version,2)", source);
        Assert.Equal($"CONVERT(varchar(16),CONVERT(binary(8),{alias}.row_version),2)",
            alias == "a" ? SqlSectionOrderOriginal.AgreementVersionHexSqlForA : SqlSectionOrderOriginal.AgreementVersionHexSql);
    }

    [Theory]
    [InlineData("00000000000007D3", "00000000000007D4")]
    [InlineData("FF000000000007D3", "FE000000000007D3")]
    public void StageIntentAndCardSignerKeepExactOriginalAndRejectPeerVersion(string native, string peer)
    {
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var stage = new SqlStageRenameCommand.Original(epoch, 7, 23, 24, "Parent", "Original", 9, native, 4);
        var target = new SqlWriteTarget(SqlWriteEntity.Agreement, 9, "row_version");
        SqlWriteValue Expected(SqlStageRenameCommand.Original owner) =>
            SqlStageRenameCommand.CreateOwnedSchema32(nonce, owner, "Next", operation, session)
                .Intent.Expectations.Single(x => x.Target == target).Expected;
        Assert.Equal(SqlWriteValue.From(native), Expected(stage));
        Assert.NotEqual(Expected(stage), Expected(stage with { AgreementVersion = peer }));

        var card = new SqlOwnedAgreementSubjectCommand.Original(epoch, 7, 9, 23, "A1", "Address")
            { Address = true, RowVersion = native };
        var signer = new SqlKsCustomerSignerCommand.Basis(epoch, 23, 7, 9, "A1", "", native, "Original");
        Assert.True(SqlKsCustomerSignerCommand.MatchesCard(signer, card));
        Assert.Throws<SqlWriteDependencyException>(() => SqlKsCustomerSignerCommand.CreateCardSigner(nonce, signer,
            card with { RowVersion = peer }, SqlKsCustomerSignerCommand.Field.Name, "Next", operation, session));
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
