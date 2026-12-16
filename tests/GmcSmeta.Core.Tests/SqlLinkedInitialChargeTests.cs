using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedInitialChargeTests
{
    [Fact]
    public void LinkedInitialNetPreservesNativeShapeAndRefusesInvalidCosts()
    {
        const string native = "  {\"Year\":2026,\"StartNet\":1200.15,\"YearNet\":1.02}  ";
        Assert.Equal(native,SqlActChargeOriginal.RequireLinkedInitialNet(native));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireLinkedInitialNet("null"));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireLinkedInitialNet(
            "{\"Year\":2026,\"StartNet\":1.02,\"YearNet\":2}"));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeOriginal.RequireLinkedInitialNet(
            new string(' ',SqlWriteBinaryCodec.MaxTextLength+1)));
    }

    [Theory]
    [InlineData("sum",false,"{\"vat_top\":true}","Smr",true)]
    [InlineData("sum",false,"{\"round_rows\":true}","Smr",false)]
    [InlineData("sum",false,"{\"vat_top\":true}","Transport",false)]
    [InlineData("sum",false,"{\"vat_top\":true}","Pnr",false)]
    [InlineData("sum",true,"{\"vat_top\":true}","Smr",false)]
    [InlineData("percent",false,"{\"vat_top\":true}","Smr",false)]
    [InlineData("systems",false,"{\"vat_top\":true}","Smr",false)]
    [InlineData("pos",false,"{\"vat_top\":true}","Smr",false)]
    public void SpecialOpeningAdmissionMatchesOnlyManualVatTopSmr(string mode,bool bySystem,string rules,
        string fieldName,bool expected)
    {
        var field=Enum.Parse<SqlActChargeField>(fieldName);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v","A","vat-top","1",
            DateTime.Today,DateTime.Today,DateTime.Today,mode,"dop",4,"1","M",false,
            SmrBySystem:bySystem,SpecialForm:SqlActChargeOriginal.RequireSpecialForm("vat-top",5,"vat-top",rules,20,true));
        Assert.Equal(expected,SqlActChargeOriginal.SupportsLinkedOpeningSpecialSmr(scope,field));
        Assert.False(SqlActChargeOriginal.SupportsLinkedOpeningSpecialSmr(scope with {SpecialForm=null},field));
    }

    [Fact]
    public void LinkedSpecialSmrNoOpProvesHistoricalLinesAfterJournal()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(Directory.GetParent(app)!.FullName,"GmcSmeta.Core","Db");
        var charge=File.ReadAllText(Path.Combine(db,"SqlActChargeCommand.cs"));
        var apply=charge[(charge.IndexOf("private static IReadOnlyList<SqlWriteAppliedChange> ApplySelectedCore",StringComparison.Ordinal))..];
        var noOp=apply.IndexOf("if(changed.Count==0)",StringComparison.Ordinal);
        var journal=apply.IndexOf("record?.Invoke(actual);",noOp,StringComparison.Ordinal);
        var returned=apply.IndexOf("return actual;",journal,StringComparison.Ordinal);
        Assert.Contains("ReadNativeDeletionLines",apply[..noOp]);
        Assert.Contains("nativeLines!=SqlActLifecycleCommand.ReadNativeDeletionLines",apply[journal..returned]);
    }

    [Fact]
    public void OnlyReviewedOwnedChargesUseNarrowOpeningWitnessBeforeAndAfterJournal()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(Directory.GetParent(app)!.FullName,"GmcSmeta.Core","Db");
        var charge=File.ReadAllText(Path.Combine(db,"SqlActChargeCommand.cs"));
        var apply=charge[(charge.IndexOf("private static IReadOnlyList<SqlWriteAppliedChange> ApplySelectedCore",StringComparison.Ordinal))..];
        Assert.Contains("allowLinkedInitialNet:expectedGrossAdjustmentCents==0",charge);
        Assert.Contains("c.kind=N'dop' AND DATALENGTH(c.form)=0",charge);
        Assert.Contains("N'ks3_optional_deductions:v1:'",charge);
        Assert.Contains("N'ks3_opening:'",charge);
        Assert.Contains("protected_act.signed<>0",charge);
        Assert.Contains("selection[i]!=SqlActChargeField.Pnr",charge);
        Assert.Contains("SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive",charge);
        Assert.Contains("record is null || originals.Length!=1 ||",apply);
        Assert.Contains("original.Identity.SpecialForm is null ? original.Field!=SqlActChargeField.Pnr : !openingSpecialSmr",apply);
        Assert.Contains("c.kind=N'dop' AND @openingSpecialSmr=1 AND DATALENGTH(c.form)>0 AND DATALENGTH(b.form)=0",charge);
        Assert.Contains("c.smr_mode=N'sum' AND a.smr_by_system=0",charge);
        Assert.Contains("if(independentEditors && result[0].Identity.LinkedInitialNet is not null",charge);
        Assert.Contains("DisplayedOpeningGraph=SqlActChargeCommand.ReadLinkedInitialNativeGraph(conn,tx,result[0],token)",charge);
        Assert.Contains("first.DisplayedOpeningGraph is not { } graph",charge);
        Assert.Contains("dependencies=dependencies.Append(OpeningGraphExpectation(first,graph))",charge);
        Assert.Contains("""SqlWriteEntity.Act,original.ActId,"charge_opening_graph" """.TrimEnd(),charge);
        Assert.Contains("DisplayedOpeningGraph=DisplayedOpeningGraph",charge);
        Assert.Contains("!intent.Expectations.Contains(OpeningGraphExpectation(original,displayed)) || displayed!=initialGraph",apply);
        Assert.Contains("CASE WHEN @smr=0 THEN smr_amount END,transport_amount",apply);
        Assert.Contains("CASE WHEN @smr=1 THEN pnr_amount END",apply);
        var before=apply.IndexOf("var initialGraph=",StringComparison.Ordinal);
        var record=apply.IndexOf("record?.Invoke(actual);",before,StringComparison.Ordinal);
        var proof=apply.IndexOf("initialGraph!=ReadLinkedInitialNativeGraph",record,StringComparison.Ordinal);
        Assert.True(before>=0 && record>before && proof>record);
        var final=apply.LastIndexOf("initialGraph!=ReadLinkedInitialNativeGraph",StringComparison.Ordinal);
        Assert.True(final>apply.LastIndexOf("record?.Invoke(actual);",StringComparison.Ordinal));
        var readback=File.ReadAllText(Path.Combine(db,"SqlActReceiptReadback.cs"));
        Assert.Contains("SqlServerKsInitialCosts.Key(expectedInitial.Target.Id)",readback);
        Assert.Contains("witness.Matches(reader,0,SqlWriteValue.From(initialNet))",readback);
    }
}
