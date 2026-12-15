using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlServerContractCreateProofTests
{
    [Fact]
    public void ContractCreationDecodesGuardedIdAndProvesExactRowAfterAuditAndRevision()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerWorkspace.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, relative))
            .Split("public static long CreateEmptyContract(", StringSplitOptions.None)[1]
            .Split("public static long CopyContract(", StringSplitOptions.None)[0];
        var capture = code.IndexOf("OUTPUT INSERTED.id INTO @created", StringComparison.Ordinal);
        var decode = code.IndexOf("SqlServerDatabase.DecodeBatchInsertedIds(reader, 1)[0]", StringComparison.Ordinal);
        var link = code.IndexOf("var agreementId = SqlServerAgreements.AttachNewDocument", StringComparison.Ordinal);
        var audit = code.IndexOf("Log(conn, tx", StringComparison.Ordinal);
        var revision = code.IndexOf("BumpRevision(conn, tx);", StringComparison.Ordinal);
        var proof = code.IndexOf("VerifyCreatedContract(conn, tx", StringComparison.Ordinal);
        var commit = code.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < decode && decode < link && link < audit &&
            audit < revision && revision < proof && proof < commit);
        Assert.Contains("WHERE c.id=@id", code);
        Assert.Contains("c.agreement_id,c.annex_number", code);
        Assert.Contains("a.number,a.agreement_date,a.company_id", code);
        Assert.Contains("p.agreement_id=c.agreement_id", code);
        Assert.Contains("p.company_id IS NULL AND c.company_id IS NULL", code);
    }

    [Fact]
    public void ExactCreatedAnnexAndLegacyWithoutLegalSchemaBothPass()
    {
        var annex = new SqlServerWorkspace.NewContractData("main", "A", "15.12.2026", "Work", 45, null)
            { AgreementId = 60, AnnexNumber = "2" };
        using (var legal = Row(annex, legal: true))
            SqlServerWorkspace.RequireCreatedContract(legal, 11, 22, annex, 20d, "form", 60, true);

        var legacyData = annex with { AgreementId = null };
        using var legacy = Row(legacyData, legal: false);
        SqlServerWorkspace.RequireCreatedContract(legacy, 11, 22, legacyData, 20d, "form", null, false);

        var kp = annex with { Kind = "kp", AgreementId = null, AnnexNumber = "" };
        using var standalone = Row(kp, legal: true);
        SqlServerWorkspace.RequireCreatedContract(standalone, 11, 22, kp, 20d, "form", null, true);

        var inherited = annex with { Kind = "dop", BaseContractId = 70, AgreementId = null, AnnexNumber = "" };
        using var addition = Row(inherited, legal: true);
        SqlServerWorkspace.RequireCreatedContract(addition, 11, 22, inherited, 20d, "form", 60, true);
    }

    [Theory]
    [InlineData(0, 12L)]
    [InlineData(1, 23L)]
    [InlineData(3, "Work ")]
    [InlineData(4, null)]
    [InlineData(6, 22d)]
    [InlineData(7, 46L)]
    [InlineData(8, 70L)]
    [InlineData(9, "volumes")]
    [InlineData(10, "form ")]
    [InlineData(11, 70L)]
    [InlineData(12, true)]
    [InlineData(13, true)]
    [InlineData(14, "sum ")]
    [InlineData(16, 1d)]
    [InlineData(19, null)]
    [InlineData(19, 61L)]
    [InlineData(20, "2 ")]
    [InlineData(21, false)]
    public void CollateralMutationCannotConfirmCreatedAnnex(int column,object? mutation)
    {
        var data=new SqlServerWorkspace.NewContractData("main", "A", "15.12.2026", "Work", 45, null)
            { AgreementId = 60, AnnexNumber = "2" };
        using var row = Row(data, legal: true, column, mutation);
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireCreatedContract(row, 11, 22, data, 20d, "form", 60, true));
    }

    [Theory]
    [InlineData(22, "A ")]
    [InlineData(23, "16.12.2026")]
    [InlineData(24, 46L)]
    [InlineData(24, null)]
    public void LegalAgreementMustStillMatchTheNewAnnexAtCommit(int column, object? mutation)
    {
        var data = new SqlServerWorkspace.NewContractData("main", "A", "15.12.2026", "Work", 45, null)
            { AgreementId = 60, AnnexNumber = "2" };
        if (column == 23) mutation = SqlServerAgreements.Date((string)mutation!);
        using var row = Row(data, legal: true, column, mutation);
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireCreatedContract(row, 11, 22, data, 20d, "form", 60, true));
    }

    [Fact]
    public void SupplementCannotConfirmDetachedOrUpdatedBase()
    {
        var data = new SqlServerWorkspace.NewContractData("dop", "A", "15.12.2026", "Work", 45, 70);
        using var changedParent = Row(data, legal: true, 21, false);
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireCreatedContract(changedParent, 11, 22, data, 20d, "form", 60, true));
        using var detached = Row(data, legal: true, 19, null);
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireCreatedContract(detached, 11, 22, data, 20d, "form", null, true));
    }

    private static DataTableReader Row(SqlServerWorkspace.NewContractData data, bool legal,
        int column=-1, object? mutation=null)
    {
        object?[] values=[11L,22L,data.Kind,data.Name,data.Number,data.Date,20d,data.CompanyId,data.BaseContractId,
            data.Kind == "kp" ? "volumes" : "", "form", null, false, false, "sum", 0d, 0d, 0d, 0d,
            legal && data.Kind != "kp" ? 60L : null,
            legal ? data.AnnexNumber : "", true,
            legal && data.Kind == "main" ? data.Number : null,
            legal && data.Kind == "main" ? SqlServerAgreements.Date(data.Date) : null,
            legal && data.Kind == "main" ? data.CompanyId : null];
        if(column>=0) values[column]=mutation;
        var table=new DataTable();
        for(var i=0;i<values.Length;i++) table.Columns.Add(new DataColumn("c"+i,typeof(object)));
        table.Rows.Add(values);
        return table.CreateDataReader();
    }
}
