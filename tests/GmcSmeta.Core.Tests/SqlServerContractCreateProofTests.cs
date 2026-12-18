using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlServerContractCreateProofTests
{
    private static readonly SqlServerWorkspace.CreatedContractEvidence Created = new(11, 42, [0x12, 0x34, 0x56]);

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
        var wrapper = code.Split("internal static CreatedContractEvidence InsertEmptyContract(", StringSplitOptions.None)[0];
        var insert = wrapper.IndexOf("var created = InsertEmptyContract(", StringComparison.Ordinal);
        var capture = code.IndexOf("OUTPUT INSERTED.id,INSERTED.[order]", StringComparison.Ordinal);
        var decode = code.IndexOf("return ReadCreatedContractEvidence(reader)", StringComparison.Ordinal);
        var link = wrapper.IndexOf("var agreementId = SqlServerAgreements.AttachNewDocument", StringComparison.Ordinal);
        var audit = wrapper.IndexOf("LogCreatedEmptyContract(conn, tx", StringComparison.Ordinal);
        var revision = wrapper.IndexOf("BumpRevision(conn, tx);", StringComparison.Ordinal);
        var proof = wrapper.IndexOf("VerifyCreatedContract(conn, tx", StringComparison.Ordinal);
        var commit = wrapper.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(insert >= 0 && insert < link && link < audit && audit < revision && revision < proof && proof < commit);
        Assert.True(capture > wrapper.Length && capture < decode);
        Assert.Contains("Log(conn, tx, \"contract\", id, \"create\"", code);
        Assert.Contains("WHERE c.id=@id", code);
        Assert.Contains("c.agreement_id,c.annex_number", code);
        Assert.Contains("a.number,a.agreement_date,a.company_id", code);
        Assert.Contains("p.agreement_id=c.agreement_id", code);
        Assert.Contains("p.company_id IS NULL AND c.company_id IS NULL", code);
    }

    [Fact]
    public void CreatedContractProvesTheGeneratedOrderAndRawTimestampInTheSameNativeReadback()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.Core/Db/SqlServerWorkspace.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var code = File.ReadAllText(Path.Combine(root!.FullName, relative))
            .Split("public static long CreateEmptyContract(", StringSplitOptions.None)[1]
            .Split("public static long CopyContract(", StringSplitOptions.None)[0];
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.[order],CONVERT(varbinary(max),INSERTED.created_at) INTO @created", code);
        Assert.Contains(",c.[order],CONVERT(varbinary(max),c.created_at)", code);
        Assert.Contains("SqlInteger.ReadInt64(row, 25) != created.Order", code);
        Assert.Contains("row.GetValue(26) is not byte[] createdAt", code);
        Assert.Contains("created.CreatedAt.AsSpan().SequenceEqual(createdAt)", code);
    }

    [Fact]
    public void ExactCreatedAnnexAndLegacyWithoutLegalSchemaBothPass()
    {
        var annex = new SqlServerWorkspace.NewContractData("main", "A", "15.12.2026", "Work", 45, null)
            { AgreementId = 60, AnnexNumber = "2" };
        using (var legal = Row(annex, legal: true))
            SqlServerWorkspace.RequireCreatedContract(legal, Created, 22, annex, 20d, "form", 60, true);

        var legacyData = annex with { AgreementId = null };
        using var legacy = Row(legacyData, legal: false);
        SqlServerWorkspace.RequireCreatedContract(legacy, Created, 22, legacyData, 20d, "form", null, false);

        var kp = annex with { Kind = "kp", AgreementId = null, AnnexNumber = "" };
        using var standalone = Row(kp, legal: true);
        SqlServerWorkspace.RequireCreatedContract(standalone, Created, 22, kp, 20d, "form", null, true);

        var inherited = annex with { Kind = "dop", BaseContractId = 70, AgreementId = null, AnnexNumber = "" };
        using var addition = Row(inherited, legal: true);
        SqlServerWorkspace.RequireCreatedContract(addition, Created, 22, inherited, 20d, "form", 60, true);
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
            SqlServerWorkspace.RequireCreatedContract(row, Created, 22, data, 20d, "form", 60, true));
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
            SqlServerWorkspace.RequireCreatedContract(row, Created, 22, data, 20d, "form", 60, true));
    }

    [Fact]
    public void SupplementCannotConfirmDetachedOrUpdatedBase()
    {
        var data = new SqlServerWorkspace.NewContractData("dop", "A", "15.12.2026", "Work", 45, 70);
        using var changedParent = Row(data, legal: true, 21, false);
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireCreatedContract(changedParent, Created, 22, data, 20d, "form", 60, true));
        using var detached = Row(data, legal: true, 19, null);
        Assert.Throws<DBConcurrencyException>(() =>
            SqlServerWorkspace.RequireCreatedContract(detached, Created, 22, data, 20d, "form", null, true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreatedContractRejectsChangedOrderAndTimestampEvenWithoutLegalColumns(bool legal)
    {
        var data = new SqlServerWorkspace.NewContractData("kp", "A", "15.12.2026", "Work", null, null);
        foreach (var (ordinal, mutation) in new (int, object?)[]
        {
            (25, Created.Order + 1), (26, null), (26, new byte[] { 0x12, 0x34, 0x57 })
        })
        {
            using var row = Row(data, legal, ordinal, mutation);
            Assert.Throws<DBConcurrencyException>(() =>
                SqlServerWorkspace.RequireCreatedContract(row, Created, 22, data, 20d, "form", null, legal));
        }
    }

    [Fact]
    public void CreatedContractOutputMustBeOnePositiveNativeIdentityWithTimestamp()
    {
        using var table = new DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("order", typeof(long));
        table.Columns.Add("created", typeof(byte[]));
        using (var missing = table.CreateDataReader())
            Assert.Throws<DBConcurrencyException>(() => SqlServerWorkspace.ReadCreatedContractEvidence(missing));
        table.Rows.Add(Created.Id, Created.Order, Created.CreatedAt);
        using (var one = table.CreateDataReader())
        {
            var captured = SqlServerWorkspace.ReadCreatedContractEvidence(one);
            Assert.Equal(Created.Id, captured.Id);
            Assert.Equal(Created.Order, captured.Order);
            Assert.Equal(Created.CreatedAt, captured.CreatedAt);
        }
        using (var extra = new DataTableReader([table, table]))
            Assert.Throws<DBConcurrencyException>(() => SqlServerWorkspace.ReadCreatedContractEvidence(extra));
        table.Rows.Add(Created.Id + 1, Created.Order, Created.CreatedAt);
        using (var duplicate = table.CreateDataReader())
            Assert.Throws<DBConcurrencyException>(() => SqlServerWorkspace.ReadCreatedContractEvidence(duplicate));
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
            legal && data.Kind == "main" ? data.CompanyId : null,
            Created.Order, Created.CreatedAt.ToArray()];
        if(column>=0) values[column]=mutation;
        var table=new DataTable();
        for(var i=0;i<values.Length;i++) table.Columns.Add(new DataColumn("c"+i,typeof(object)));
        table.Rows.Add(values);
        return table.CreateDataReader();
    }
}
