using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedInitialChargeTests
{
    private static SqlActChargeOriginal FinancialOriginal(string mode,SqlActChargeField field,
        SqlActChargeCommand.LinkedInitialNativeGraph? graph,bool main=false,bool special=true)
    {
        var date=new DateTime(2026,12,17);
        var scope=new SqlActChargeOriginal.Scope(Guid.Parse("7c2053a7-cbfd-4fee-b102-1621293eecf1"),1,2,3,"v","MAIN","custom",
            "1",date,date,date,mode,main?"main":"dop",main?null:4,main?"":"D",main?null:"MAIN",false,
            SmrBySystem:true,SpecialForm:SqlActChargeOriginal.RequireSpecialForm("custom",5,"custom","{}",20,true));
        if(!special) scope=scope with { Form="",SpecialForm=null };
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var original=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(flags).Single().Invoke(
            [scope,10L,field,SqlWriteValue.From(10d),true,Array.Empty<SqlWriteValue>(),null,null]);
        typeof(SqlActChargeOriginal).GetProperty("SpecialFinancialCharge",flags)!.SetValue(original,true);
        typeof(SqlActChargeOriginal).GetProperty("DisplayedOpeningGraph",flags)!.SetValue(original,graph);
        return original;
    }

    [Theory]
    [InlineData("sum","Smr",false,true)]
    [InlineData("percent","Smr",false,true)]
    [InlineData("systems","Smr",true,true)]
    [InlineData("pos","Pnr",false,true)]
    [InlineData("pos","Transport",true,true)]
    [InlineData("sum","Smr",false,false)]
    [InlineData("percent","Smr",false,false)]
    [InlineData("systems","Smr",true,false)]
    [InlineData("pos","Pnr",false,false)]
    [InlineData("pos","Transport",true,false)]
    public void LinkedFinancialChargeKeepsOnlyItsOwnChangeAndConfirmedUndo(string mode,string fieldName,bool main,bool special)
    {
        var field=Enum.Parse<SqlActChargeField>(fieldName);
        var owner=Guid.NewGuid();
        var basis=FinancialOriginal(mode,field,new("headers","own-lines","signed-and-draft-peers","exact-five-keys"),main,special);
        var command=SqlActChargeCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),basis,Guid.NewGuid(),owner,12.25m);
        Assert.True(SqlActChargeOriginal.SupportsMode(field,mode));
        Assert.Single(command.Intent.Changes);
        Assert.Equal(SqlActChargeCommand.Target(basis),command.Intent.Changes[0].Target);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="charge_opening_graph");
        Assert.True(command.PrepareScope(command.Intent).TryGetMode(new(SqlWriteEntity.Agreement,3,SqlWriteScopeRole.Aggregate),out var lockMode));
        Assert.Equal(SqlWriteLockMode.Exclusive,lockMode);
        SqlWriteExecutionResult Confirm(SqlActChargeCommand step)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(step.Intent,step.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo=command.CreateInverse(owner,Confirm(command),Guid.NewGuid());
        Assert.Equal(command.Intent.Expectations.Where(e=>e.Target!=SqlActChargeCommand.Target(basis)),
            undo.Intent.Expectations.Where(e=>e.Target!=SqlActChargeCommand.Target(basis)));
        Assert.Equal(SqlWriteValue.From(12.25d),undo.Intent.Expectations.Single(e=>e.Target==SqlActChargeCommand.Target(basis)).Expected);
        Assert.Equal(SqlWriteValue.From(10d),Assert.Single(undo.Intent.Changes).Desired);
        var redo=undo.CreateInverse(owner,Confirm(undo),Guid.NewGuid());
        Assert.Equal(command.Intent.Changes,redo.Intent.Changes);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(owner,new(SqlWriteExecutionState.Unconfirmed),Guid.NewGuid()));
    }

    [Fact]
    public void FinancialGraphIsRequiredAndEveryNativePartBindsTheIntent()
    {
        var nonce=Guid.NewGuid().ToString("N"); var op=Guid.NewGuid(); var owner=Guid.NewGuid();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActChargeCommand.CreateOwnedSchema32(nonce,
            FinancialOriginal("sum",SqlActChargeField.Smr,null),op,owner,12m));
        var graph=new SqlActChargeCommand.LinkedInitialNativeGraph("header","line","peer","marker");
        string Fingerprint(SqlActChargeCommand.LinkedInitialNativeGraph evidence)=>SqlActChargeCommand.CreateOwnedSchema32(nonce,
            FinancialOriginal("sum",SqlActChargeField.Smr,evidence),op,owner,12m).Intent.RequestFingerprint;
        var expected=Fingerprint(graph);
        foreach(var changed in new[]{graph with {LocalFinancialHeaders="new-header"},graph with {OwnLines="new-line"},
            graph with {PeerLinesAndHeaders="new-peer"},graph with {FinancialStorage="new-marker"},graph with {FinancialStorage=null}})
            Assert.NotEqual(expected,Fingerprint(changed));
    }

    [Theory]
    [InlineData("sum",false)]
    [InlineData("pos",false)]
    [InlineData("sum",true)]
    [InlineData("pos",true)]
    public void ChildStageGraphWithoutExtrasRetainsHistoricalRatesAndOwnFormulaHistory(string mode,bool special)
    {
        var header=FinancialOriginal(mode,SqlActChargeField.Pnr,null,special:special);
        var row=new SqlActQuantityCommand.Row(7,31,3,SqlWriteValue.From(4d),SqlWriteValue.From(8d),
            SqlWriteValue.From(15d),SqlWriteValue.From(12d),"=4",14d,11d);
        var graph=new SqlActQuantityCommand.Original(header,[row],[],true,
            mode=="pos"?SqlWriteValue.From(44d):null)
            {AllowChildStage=true,AllowExtraFinancialMetadata=true};
        var session=Guid.NewGuid();
        var command=SqlActQuantityCommand.CreateFormulaOwnedSchema32(Guid.NewGuid().ToString("N"),graph,
            Guid.NewGuid(),session,[new(31,5m,"=5",false)],Guid.NewGuid());
        Assert.True(command.RequiresTerminalGraph);
        Assert.False(command.IsStructural);
        Assert.Contains(command.Intent.Changes,c=>c.Target==row.Target && c.Desired.Equals(SqlWriteValue.From(5d)));
        Assert.Contains(command.Intent.Changes,c=>c.Target==row.HistoricalPriceTarget && c.Desired.Equals(SqlWriteValue.From(14d)));
        SqlWriteExecutionResult Confirm(SqlActQuantityCommand step)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(step.Intent,step.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))));
        var undo=command.CreateInverse(session,Confirm(command),Guid.NewGuid());
        Assert.True(undo.RequiresTerminalGraph);
        Assert.Contains(undo.Intent.Changes,c=>c.Target==row.FormulaTarget && c.Desired.Equals(SqlWriteValue.From("=4")));
        var redo=undo.CreateInverse(session,Confirm(undo),Guid.NewGuid());
        Assert.Equal(command.Intent.Changes,redo.Intent.Changes);
        Assert.Throws<ArgumentException>(()=>SqlActQuantityCommand.CreateOwnedSchema32(
            Guid.NewGuid().ToString("N"),graph with {FullFormulaScope=false},Guid.NewGuid(),session,
            new Dictionary<long,decimal>{{31,5m}}));
    }

    [Fact]
    public void SpecialFinancialChargesUseTheDisplayedGraphForAllLegacyDirectFields()
    {
        var db=Path.Combine(Directory.GetParent(AppResourceSource.AppDirectory())!.FullName,"GmcSmeta.Core","Db");
        var charge=File.ReadAllText(Path.Combine(db,"SqlActChargeCommand.cs"));
        Assert.Contains("allowSpecialFinancialCharges:true",charge);
        Assert.Contains("SpecialFinancialCharge=allowSpecialFinancialCharges }",charge);
        Assert.Contains("original.Identity.SpecialForm is not null || original.SpecialFinancialCharge",charge);
        Assert.Contains("SpecialFinancialCharge=SpecialFinancialCharge",charge);
        Assert.Contains("if(original.SpecialFinancialCharge)",charge);
        Assert.Contains("FinancialStorage",charge);
        Assert.Contains("CASE WHEN @financial=0 AND @field<>N'transport_amount' THEN transport_amount END",charge);
        Assert.Contains("MatchesFinancialReadback",File.ReadAllText(Path.Combine(db,"SqlActReceiptReadback.cs")));
    }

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
        Assert.Contains("if(independentEditors && (result[0].SpecialFinancialCharge",charge);
        Assert.Contains("foreach(var row in result.Take(resultCount)) row.DisplayedOpeningGraph=graph",charge);
        Assert.Contains("first.DisplayedOpeningGraph is not { } graph",charge);
        Assert.Contains("dependencies=dependencies.Append(OpeningGraphExpectation(first,graph))",charge);
        Assert.Contains("""SqlWriteEntity.Act,original.ActId,"charge_opening_graph" """.TrimEnd(),charge);
        Assert.Contains("DisplayedOpeningGraph=DisplayedOpeningGraph",charge);
        Assert.Contains("!intent.Expectations.Contains(OpeningGraphExpectation(original,displayed)) || displayed!=initialGraph",apply);
        Assert.Contains("CASE WHEN @financial=0 AND @field<>N'smr_amount' THEN smr_amount END",apply);
        Assert.Contains("CASE WHEN @financial=0 AND @field<>N'pnr_amount' THEN pnr_amount END",apply);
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
