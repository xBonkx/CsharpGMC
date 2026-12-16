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
    public void OnlyOwnedPnrUsesNarrowOpeningWitnessBeforeAndAfterJournal()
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
        Assert.Contains("record is null || originals.Length!=1 || original.Field!=SqlActChargeField.Pnr",apply);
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
