using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ContractTransferLegalPrintProofTests
{
    [Fact]
    public void TransferChecksBothLegalCardsAfterLastWriteInSameTransaction()
    {
        const string path = "src/GmcSmeta.Core/Db/SqlServerWorkspace.ContractTransfer.cs";
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
        var source = File.ReadAllText(Path.Combine(root!.FullName, path));
        var verify = source.Split("private static void VerifyTransferPostimage(")[1].Split("public static void TransferContract(")[0];
        Assert.Contains("RequireTransferLegalPostimages(", verify);
        Assert.Contains("SqlEmptyObjectAgreementCreate.NativeColumns", verify);
        Assert.Contains("ORDER BY CASE WHEN a.id=@sourceLegal", verify);
        var capture=File.ReadAllText(Path.Combine(root.FullName,"src/GmcSmeta.Core/Db/SqlServerAgreements.cs"))
            .Split("internal static long TransferTarget(")[1];
        Assert.Contains("WITH(UPDLOCK,HOLDLOCK) WHERE a.id=@id AND a.object_id=@source",capture);
        Assert.True(capture.IndexOf("RequireTransferSource(original,source)",StringComparison.Ordinal) <
                    capture.IndexOf("return Save(",StringComparison.Ordinal));
    }

    [Fact]
    public void TriggerChangesToEachOfTheNineteenStoredLegalValuesFailTheTerminalProof()
    {
        var print=new SqlServerKsRequisites.Values(6,"object","customer","site","org","post",
            "signer ","role","second","s-post","s-name","work","12.12.2026","");
        var card=new SqlServerAgreements.Values(0,6," № 1 ","",null,"desc ", "",
            "address","contractor","c-post","c-name",print);
        var expected=SqlEmptyObjectAgreementCreate.NativeValues(SqlServerAgreements.Validate(card));
        Assert.Equal(19, expected.Count);
        Assert.Equal("№ 1",expected[0].Value);
        var values=expected.Select(v=>v.Value).ToArray();
        var old=SqlEmptyObjectAgreementCreate.NativeValues(card);
        var before=old.Select(v=>v.Value).ToArray();
        SqlServerWorkspace.RequireTransferSource(old,card);
        using(var actual=Row(before,values)) SqlServerWorkspace.RequireTransferLegalPostimages(actual,old,expected);
        for(int i=0;i<values.Length;i++)
        {
            var changed=(object?[])values.Clone();
            changed[i]=values[i] switch
            {
                string t => t.EndsWith(' ') ? t.TrimEnd() : t+" ",
                DateTime d => d.AddDays(1),
                _ => i==2 ? (object)0L : new DateTime(2026,1,1)
            };
            using var afterTrigger=Row(before,changed);
            Assert.Throws<DBConcurrencyException>(()=>SqlServerWorkspace.RequireTransferLegalPostimages(afterTrigger,old,expected));
            var changedSource=(object?[])before.Clone();
            changedSource[i]=changed[i];
            using var alteredSource=Row(changedSource,values);
            Assert.Throws<DBConcurrencyException>(()=>SqlServerWorkspace.RequireTransferLegalPostimages(alteredSource,old,expected));
            Assert.Throws<DBConcurrencyException>(()=>SqlServerWorkspace.RequireTransferSource(
                changedSource.Select(SqlWriteValue.From).ToArray(),card));
        }
        foreach(var rows in new[]{new[]{before},new[]{before, values, values}})
        {
            using var changed=Row(rows);
            Assert.Throws<DBConcurrencyException>(()=>SqlServerWorkspace.RequireTransferLegalPostimages(changed,old,expected));
        }
    }

    [Fact]
    public void MappedEmptyTextAndLegacyCompanyIdKeepTheirNativeSourceImage()
    {
        var print=new SqlServerKsRequisites.Values(6,"obj","","","","","","","","","","","",SitePart:"");
        var shown=new SqlServerAgreements.Values(1,6,"N","",42L,"","","","","","",print);
        var original=SqlEmptyObjectAgreementCreate.NativeValues(shown).ToArray();
        original[2]=SqlWriteValue.From((int)42);
        original[3]=SqlWriteValue.From(null);
        SqlServerWorkspace.RequireTransferSource(original,shown);
        Assert.Throws<DBConcurrencyException>(()=>SqlServerWorkspace.RequireTransferSource(original,shown with { CompanyId=1 }));
        var clone=SqlEmptyObjectAgreementCreate.NativeValues(shown).ToArray();
        clone[2]=original[2];
        var before=original.Select(v=>v.Value).ToArray();
        var after=clone.Select(v=>v.Value).ToArray();
        using(var actual=Row(before,after)) SqlServerWorkspace.RequireTransferLegalPostimages(actual,original,clone);
        before[3]="";
        using(var changed=Row(before,after))
            Assert.Throws<DBConcurrencyException>(()=>SqlServerWorkspace.RequireTransferLegalPostimages(changed,original,clone));
    }

    private static DataTableReader Row(params object?[][] rows)
    {
        var table=new DataTable();
        for(int i=0;i<rows[0].Length;i++) table.Columns.Add($"f{i}",typeof(object));
        foreach(var values in rows) table.Rows.Add(values.Select(x=>x??DBNull.Value).ToArray());
        return table.CreateDataReader();
    }
}
