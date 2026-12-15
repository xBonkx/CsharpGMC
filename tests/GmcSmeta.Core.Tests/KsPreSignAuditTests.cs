using System.Data;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class KsPreSignAuditTests
{
    private static SqlServerActs.ActSheetRow Row(long id,
        decimal kp = 10m, decimal previouslyClosed = 0m,
        decimal inAct = 2m, decimal price = 125m,
        decimal issued = 10m, bool outside = false, bool tracked = true,
        long? lineId = null) =>
        new(id, 1, id.ToString(), "Воздуховод " + id, "м", kp, price, 0m,
            outside, "", lineId ?? id, inAct, "", price, 0m,
            previouslyClosed, issued, tracked);

    [Fact]
    public void HealthyAct_HasNoWarnings()
    {
        var report = KsPreSignAudit.Check([
            Row(1, previouslyClosed: 3m, inAct: 2m, issued: 7m),
            Row(2, previouslyClosed: 0m, inAct: 10m, issued: 10m)
        ]);
        Assert.Equal(2, report.PositionsInAct);
        Assert.Empty(report.Issues);
        Assert.Contains("Замечаний", report.Format());
    }

    [Fact]
    public void DetectsOverrunMissingPriceOutsideAndIssuedMismatch()
    {
        var report = KsPreSignAudit.Check([
            Row(1, kp: 10m, previouslyClosed: 8m, inAct: 5m,
                price: 0m, issued: 3m),
            Row(2, outside: true, inAct: 1m, tracked: false),
            Row(3, kp: 10m, inAct: 3m, issued: 0m, tracked: false),
            Row(4, kp: 10m, inAct: 0m, price: 0m, issued: 0m)
        ]);
        Assert.Equal(3, report.PositionsInAct);
        Assert.Equal(1, report.Count(KsPreSignAudit.IssueType.OverKp));
        Assert.Equal(1, report.Count(KsPreSignAudit.IssueType.MissingPrice));
        Assert.Equal(1, report.Count(KsPreSignAudit.IssueType.OutsideEstimate));
        Assert.Equal(1, report.Count(KsPreSignAudit.IssueType.MoreThanIssued));
        Assert.DoesNotContain(report.Issues, x => x.PositionId == 4);
        Assert.DoesNotContain(report.Issues, x => x.PositionId == 3);
        var text = report.Format();
        Assert.Contains("Превышен объём", text);
        Assert.Contains("№1", text);
        Assert.Contains("Позиции вне КП", text);
    }

    [Fact]
    public void ToleranceAndUntrackedIssueRowsDoNotCauseFalseWarnings()
    {
        var report = KsPreSignAudit.Check([
            Row(1, kp: 10m, previouslyClosed: 6m, inAct: 4.0000005m,
                issued: 0m, tracked: false),
            Row(2, kp: 10m, inAct: 0m, issued: 0m, tracked: true)
        ]);
        Assert.Empty(report.Issues);
    }

    [Fact]
    public void EmptyActIsFlagged_ButZeroQuantityRowsAreIgnored()
    {
        var report = KsPreSignAudit.Check([Row(1, inAct: 0m)]);
        Assert.Equal(0, report.PositionsInAct);
        Assert.Single(report.Issues);
        Assert.Equal(KsPreSignAudit.IssueType.EmptyAct, report.Issues[0].Kind);
    }

    [Fact]
    public void SignatureProjectionIsStableAndRejectsChangedReviewedValues()
    {
        var date=new DateTime(2026,12,14);
        var act=new SqlServerActs.ActInfo(7,"1",date,date,date,false,1,250m,8);
        var details=new SqlServerActs.ActDetails(7,8,"1",date,date,date,false,false,0m,0m,0m,false,"sum");
        var row=Row(1);
        var sheet=new SqlServerActs.ActSheetData([new(1,"Система",false,0)],[row],
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,"");
        string Digest(SqlServerActs.ActInfo a,SqlServerActs.ActDetails d,SqlServerActs.ActSheetData sh)=>
            SqlActSignatureCommand.ProjectionDigest(a,d,sh);
        var expected=Digest(act,details,sheet);
        Assert.Equal(expected,Digest(act with { },details with { },sheet with { Positions=new[]{row with { }} }));
        foreach(var changed in new[]{row with { LineQty=3m },row with { LinePrice=126m },
            row with { LineFormula="=1+1" },row with { Issued=1m },row with { ClosedByOthers=2m }})
            Assert.NotEqual(expected,Digest(act,details,sheet with { Positions=new[]{changed} }));
        Assert.NotEqual(expected,Digest(act with { Signed=true },details,sheet));
        Assert.NotEqual(expected,Digest(act,details with { Pnr=1m },sheet));
        Assert.NotEqual(expected,Digest(act,details with { PeriodFrom=date.AddDays(-1) },sheet));
        string Reviewed(SqlServerActs.ActDetails d,SqlServerActs.ActSheetData sh)=>
            SqlActSignatureCommand.ReviewedContentDigest(d,sh);
        var reviewed=Reviewed(details,sheet);
        // Only the two intended fields are normalized here; native rate bits
        // and the requested signature are independently proved in the writer.
        Assert.Equal(reviewed,Reviewed(details with { Signed=true,DiscountPercent=15.123456m },sheet));
        Assert.NotEqual(reviewed,Reviewed(details with { DsNo="ДС 1" },sheet));
        Assert.NotEqual(reviewed,Reviewed(details with { Pnr=1m },sheet));
        Assert.NotEqual(reviewed,Reviewed(details with { PeriodFrom=date.AddDays(-1) },sheet));
        Assert.NotEqual(reviewed,Reviewed(details,sheet with { Systems=new[]{new SqlServerActs.ActSheetSystem(1,"Другая система",false,0)} }));
        foreach(var changed in new[]{row with { Name="Другая позиция" },row with { Unit="шт" },
            row with { LineQty=3m },row with { LinePrice=126m },row with { LineFormula="=1+1" },
            row with { Issued=1m },row with { ClosedByOthers=2m }})
            Assert.NotEqual(reviewed,Reviewed(details,sheet with { Positions=new[]{changed} }));
    }

    [Fact]
    public void SignatureFinanceWitnessPreservesNativeFloatBitsAndNullFlags()
    {
        static (long? VatRateBits, bool? RowsExact) Decode(double? vat, bool? exact)
        {
            using var table = new DataTable();
            table.Columns.Add("vat_rate", typeof(double));
            table.Columns.Add("rows_exact", typeof(bool));
            table.Rows.Add(vat is double rate ? rate : DBNull.Value, exact is bool flag ? flag : DBNull.Value);
            using var reader = table.CreateDataReader();
            return SqlActSignatureCommand.DecodeNativeFinancialSettings(reader);
        }
        var original=Decode(20d,false);
        Assert.Equal(original,Decode(20d,false));
        Assert.NotEqual(original,Decode(Math.BitIncrement(20d),false));
        Assert.NotEqual(original,Decode(20d,true));
        Assert.NotEqual(original,Decode(20d,null));
        Assert.NotEqual(Decode(null,false),Decode(0d,false));
        Assert.Equal((long?)BitConverter.DoubleToInt64Bits(20d),original.VatRateBits);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("trailing")]
    [InlineData("wrong-type")]
    [InlineData("wrong-label")]
    public void SignatureFinanceWitnessRejectsAmbiguousResult(string fault)
    {
        using var table = new DataTable();
        table.Columns.Add(fault=="wrong-label"?"wrong":"vat_rate",fault=="wrong-type"?typeof(int):typeof(double));
        table.Columns.Add("rows_exact",typeof(bool));
        if(fault!="empty") table.Rows.Add(20,false);
        if(fault=="duplicate") table.Rows.Add(22,true);
        using var trailing=table.Clone();
        using var reader=fault=="trailing"?new DataTableReader(new[]{table,trailing}):table.CreateDataReader();
        Assert.Throws<InvalidDataException>(()=>SqlActSignatureCommand.DecodeNativeFinancialSettings(reader));
    }

    [Fact]
    public void LargeReportIsBoundedAndCountsAllIssues()
    {
        var rows = Enumerable.Range(1, 2500).Select(i =>
            Row(i, kp: 1m, previouslyClosed: 1m, inAct: 2m, issued: 0m))
            .ToArray();
        var report = KsPreSignAudit.Check(rows);
        Assert.Equal(2500, report.Count(KsPreSignAudit.IssueType.OverKp));
        var output = report.Format(examplesPerType: 3);
        Assert.Contains("Превышен объём по КП: 2500", output);
        Assert.Contains("…и ещё 2497 строк", output);
        Assert.True(output.Length < 3000, "Sign confirmation must not render 2500 rows");
    }
}
