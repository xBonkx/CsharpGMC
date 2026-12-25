using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlLinkedInitialChargeTests
{
    private static SqlActChargeOriginal FinancialOriginal(string mode,SqlActChargeField field,
        SqlActChargeCommand.LinkedInitialNativeGraph? graph,bool main=false,bool special=true,
        Func<SqlActChargeOriginal.Scope,SqlActChargeOriginal.Scope>? transform=null,bool financial=true,bool absenceReviewed=false)
    {
        var date=new DateTime(2026,12,17);
        var scope=new SqlActChargeOriginal.Scope(Guid.Parse("7c2053a7-cbfd-4fee-b102-1621293eecf1"),1,2,3,"v","MAIN","custom",
            "1",date,date,date,mode,main?"main":"dop",main?null:4,main?"":"D",main?null:"MAIN",false,
            SmrBySystem:true,SpecialForm:SqlActChargeOriginal.RequireSpecialForm("custom",5,"custom","{}",20,true));
        if(!special) scope=scope with { Form="",SpecialForm=null };
        if(transform is not null) scope=transform(scope);
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var original=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(flags).Single().Invoke(
            [scope,10L,field,SqlWriteValue.From(10d),true,Array.Empty<SqlWriteValue>(),null,null]);
        typeof(SqlActChargeOriginal).GetProperty("SpecialFinancialCharge",flags)!.SetValue(original,financial);
        typeof(SqlActChargeOriginal).GetProperty("ChargeFinancialStorageAbsent",flags)!.SetValue(original,absenceReviewed);
        typeof(SqlActChargeOriginal).GetProperty("DisplayedOpeningGraph",flags)!.SetValue(original,graph);
        return original;
    }

    [Theory]
    [InlineData("sum","Pnr",true)]
    [InlineData("pos","Pnr",true)]
    [InlineData("sum","Transport",true)]
    [InlineData("percent","Transport",true)]
    [InlineData("systems","Transport",true)]
    [InlineData("pos","Transport",true)]
    [InlineData("sum","Smr",true)]
    [InlineData("percent","Smr",true)]
    [InlineData("systems","Smr",true)]
    [InlineData("sum","Pnr",false)]
    [InlineData("pos","Transport",false)]
    [InlineData("sum","Smr",false)]
    public void LinkedOrdinaryChargeReadbackUsesSameNativeFinancialGraphAndOwnReceipt(string mode,string fieldName,bool financial)
    {
        var field=Enum.Parse<SqlActChargeField>(fieldName);
        var otherField=field==SqlActChargeField.Pnr ? SqlActChargeField.Transport : SqlActChargeField.Pnr;
        var graph=new SqlActChargeCommand.LinkedInitialNativeGraph("header","own","peers","exact-five-keys");
        var nativeGraph=financial?graph:null;
        var basis=FinancialOriginal(mode,field,nativeGraph,special:false,financial:financial);
        var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        SqlActChargeCommand Prepare()=>SqlActChargeCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),session,12.25m);
        SqlWriteReceipt Receipt(SqlActChargeCommand cmd)=>new(cmd.Intent,cmd.Intent.Changes.Select(c=>
            new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var command=Prepare();var own=Receipt(command);
        var scope=command.PrepareScope(command.Intent);
        var after=basis.Advance(SqlWriteValue.From(12.25d));
        bool? Proof(SqlActChargeOriginal observed,SqlWriteReceipt? evidence=null,SqlWriteScopePlan? plan=null)=>
            command.MatchLinkedChargeReadback(2,10,plan??scope,evidence??own,[observed]);
        SqlActChargeOriginal Observed(SqlActChargeCommand.LinkedInitialNativeGraph? witness,
            Func<SqlActChargeOriginal.Scope,SqlActChargeOriginal.Scope>? change=null)=>
            FinancialOriginal(mode,field,witness,special:false,transform:change,financial:financial).Advance(after.Value);
        Assert.True(Proof(after));
        Assert.False(Proof(basis));
        Assert.False(Proof(after.Advance(SqlWriteValue.From(Math.BitIncrement(12.25d)))));
        Assert.Null(Proof(after,Receipt(Prepare())));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,scope,own,null));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,scope,own,[after,after]));
        Assert.Null(Proof(after,plan:new(scope.Requests.Where(request=>request.Key!=
            new SqlWriteScopeKey(SqlWriteEntity.Contract,4,SqlWriteScopeRole.State)))));
        foreach(var changed in new[]{graph with {LocalFinancialHeaders="new"},graph with {OwnLines="new"},
            graph with {PeerLinesAndHeaders="new"},graph with {FinancialStorage="new"},graph with {FinancialStorage=null}})
            Assert.Null(Proof(Observed(changed)));
        if(financial) Assert.Null(Proof(Observed(null)));
        Assert.Null(Proof(FinancialOriginal(mode,field,financial?null:graph,special:false,financial:!financial).Advance(after.Value)));
        var other=FinancialOriginal(mode,otherField,nativeGraph,special:false,financial:financial).Advance(after.Value);
        Assert.Null(Proof(other));
        // ReadEditable may attach the same graph to multiple independent fields.
        Assert.True(command.MatchLinkedChargeReadback(2,10,scope,own,[other,after]));
        Assert.Null(Proof(FinancialOriginal(mode,field,nativeGraph,main:true,special:false,financial:financial).Advance(after.Value)));
        Assert.Null(Proof(FinancialOriginal(mode,field,nativeGraph,financial:financial).Advance(after.Value)));
        foreach(var modify in new Func<SqlActChargeOriginal.Scope,SqlActChargeOriginal.Scope>[] {
            h=>h with {Signed=true},h=>h with {BaseContractId=5},h=>h with {AgreementId=5},
            h=>h with {ObjectId=5},h=>h with {AgreementVersion="other"},h=>h with {Epoch=Guid.NewGuid()},
            h=>h with {GroupFingerprint="other"}})
            Assert.Null(Proof(Observed(nativeGraph,modify)));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
        Assert.True(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),Receipt(undo),[basis]));
        Assert.Null(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),own,[basis]));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        Assert.True(redo.MatchLinkedChargeReadback(2,10,redo.PrepareScope(redo.Intent),Receipt(redo),[after]));
    }

    [Theory]
    [InlineData("sum", "Smr",true)]
    [InlineData("percent","Smr",false)]
    [InlineData("systems","Smr",true)]
    [InlineData("pos","Transport",false)]
    [InlineData("sum","Transport",true)]
    [InlineData("pos","Pnr",true)]
    public void SpecialFinancialChargeReadbackReusesExactPublishedGraphAndTag(string mode,string fieldName,bool main)
    {
        var field=Enum.Parse<SqlActChargeField>(fieldName);
        var graph=new SqlActChargeCommand.LinkedInitialNativeGraph("legal headers","native act lines","peer lines and headers","storage digest");
        var basis=FinancialOriginal(mode,field,graph,main);
        var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        SqlActChargeCommand Prepare()=>SqlActChargeCommand.CreateOwnedSchema32(nonce,basis,Guid.NewGuid(),session,12.25m);
        SqlWriteReceipt Receipt(SqlActChargeCommand cmd)=>new(cmd.Intent,cmd.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var command=Prepare();var own=Receipt(command);var scope=command.PrepareScope(command.Intent);
        var after=basis.Advance(SqlWriteValue.From(12.25d));
        bool? Proof(SqlActChargeOriginal observed,SqlWriteReceipt? evidence=null,SqlWriteScopePlan? plan=null)=>
            command.MatchLinkedChargeReadback(2,10,plan??scope,evidence??own,[observed]);
        SqlActChargeOriginal Observed(SqlActChargeCommand.LinkedInitialNativeGraph? witness,
            Func<SqlActChargeOriginal.Scope,SqlActChargeOriginal.Scope>? change=null,bool financial=true)=>
            FinancialOriginal(mode,field,witness,main,transform:change,financial:financial).Advance(after.Value);
        // The postimage is the actual ReadEditable original, not a reconstruction
        // from the rounded charge shown in the grid. No separate SQL is needed.
        Assert.Null(command.MatchPlainChargeReadback(2,10,own,[after]));
        Assert.True(Proof(after));
        Assert.False(Proof(basis));
        Assert.False(Proof(after.Advance(SqlWriteValue.From(Math.BitIncrement(12.25d)))));
        Assert.Null(Proof(after,Receipt(Prepare())));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,scope,own,null));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,scope,own,[after,after]));
        foreach(var changed in new[]{graph with {LocalFinancialHeaders="new"},graph with {OwnLines="new"},
            graph with {PeerLinesAndHeaders="new"},graph with {FinancialStorage="new"},graph with {FinancialStorage=null}})
            Assert.Null(Proof(Observed(changed)));
        Assert.Null(Proof(Observed(null)));
        Assert.Null(Proof(Observed(null,financial:false)));
        foreach(var modify in new Func<SqlActChargeOriginal.Scope,SqlActChargeOriginal.Scope>[] {
            h=>h with {Signed=true},h=>h with {BaseContractId=5},h=>h with {AgreementId=5},
            h=>h with {ObjectId=5},h=>h with {Epoch=Guid.NewGuid()},
            h=>h with {SpecialForm=h.SpecialForm! with {Id=6}},h=>h with {SpecialForm=h.SpecialForm! with {Rules="{\"round_rows\":true}"}},
            h=>h with {SpecialForm=h.SpecialForm! with {RowsExact=false}},h=>h with {SpecialForm=h.SpecialForm! with {VatRateBits=0}},
            h=>h with {GroupFingerprint="other"},h=>h with {GrossAdjustmentCents=1},h=>h with {LinkedInitialNet="{}"}})
            Assert.Null(Proof(Observed(graph,modify)));
        var fences=new List<SqlWriteScopeKey>{new(SqlWriteEntity.Tag,5,SqlWriteScopeRole.Identity),
            new(SqlWriteEntity.Agreement,3,SqlWriteScopeRole.Aggregate),new(SqlWriteEntity.Act,10,SqlWriteScopeRole.Aggregate,"quantity_graph")};
        if(!main) fences.Add(new(SqlWriteEntity.Contract,4,SqlWriteScopeRole.State));
        foreach(var fence in fences)
            Assert.Null(Proof(after,plan:new(scope.Requests.Where(request=>request.Key!=fence))));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
        Assert.True(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),Receipt(undo),[basis]));
        Assert.Null(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),own,[basis]));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        Assert.True(redo.MatchLinkedChargeReadback(2,10,redo.PrepareScope(redo.Intent),Receipt(redo),[after]));

        // Without exact financial storage/graph this special-form proof must
        // stay on the existing SQL readback, not settle based on the scalar.
        var plain=FinancialOriginal(mode,field,null,main,financial:false);
        var plainCommand=SqlActChargeCommand.CreateOwnedSchema32(nonce,plain,Guid.NewGuid(),session,12.25m);
        Assert.Null(plainCommand.MatchLinkedChargeReadback(2,10,plainCommand.PrepareScope(plainCommand.Intent),Receipt(plainCommand),[plain.Advance(after.Value)]));
    }

    [Theory]
    [InlineData("sum","Smr",true)]
    [InlineData("percent","Smr",false)]
    [InlineData("systems","Smr",true)]
    [InlineData("pos","Transport",false)]
    public void SpecialChargeWithoutSavedFinancialKeysReusesOnlyReviewedAbsence(string mode,string fieldName,bool main)
    {
        var field=Enum.Parse<SqlActChargeField>(fieldName);
        SqlActChargeOriginal Basis(bool reviewed,Func<SqlActChargeOriginal.Scope,SqlActChargeOriginal.Scope>? change=null)=>
            FinancialOriginal(mode,field,null,main,transform:change,financial:false,absenceReviewed:reviewed);
        var basis=Basis(true);var unreviewed=Basis(false);
        var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        SqlActChargeCommand Prepare(SqlActChargeOriginal original)=>SqlActChargeCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),session,12.25m);
        SqlWriteReceipt Receipt(SqlActChargeCommand step)=>new(step.Intent,step.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var command=Prepare(basis);var own=Receipt(command);var scope=command.PrepareScope(command.Intent);
        var desired=SqlWriteValue.From(12.25d);var after=basis.Advance(desired);
        bool? Proof(SqlActChargeOriginal observed,SqlWriteScopePlan? plan=null)=>
            command.MatchLinkedChargeReadback(2,10,plan??scope,own,[observed]);
        Assert.Null(command.MatchPlainChargeReadback(2,10,own,[after]));
        Assert.True(Proof(after));Assert.False(Proof(basis));
        Assert.False(Proof(after.Advance(SqlWriteValue.From(Math.BitIncrement(12.25d)))));
        Assert.Null(Proof(unreviewed.Advance(desired))); // false flag is not an absence proof
        var unknown=Prepare(unreviewed);
        Assert.Null(unknown.MatchLinkedChargeReadback(2,10,unknown.PrepareScope(unknown.Intent),Receipt(unknown),[after]));
        Assert.Null(Proof(FinancialOriginal(mode,field,new("h","l","p","new keys"),main).Advance(desired)));
        Assert.Null(Proof(FinancialOriginal(mode,field,null,main,absenceReviewed:true).Advance(desired)));
        Assert.Null(Proof(Basis(true,h=>h with {Signed=true}).Advance(desired)));
        Assert.Null(Proof(Basis(true,h=>h with {SpecialForm=h.SpecialForm! with {Rules="{\"round_rows\":true}"}}).Advance(desired)));
        Assert.Null(Proof(Basis(true,h=>h with {GrossAdjustmentCents=1}).Advance(desired)));
        Assert.Null(Proof(Basis(true,h=>h with {LinkedInitialNet="{}"}).Advance(desired)));
        var fences=new[]{new SqlWriteScopeKey(SqlWriteEntity.Tag,5,SqlWriteScopeRole.Identity),
            new(SqlWriteEntity.Agreement,3,SqlWriteScopeRole.Aggregate),new(SqlWriteEntity.Act,10,SqlWriteScopeRole.Aggregate,"quantity_graph")};
        foreach(var fence in fences)
            Assert.Null(Proof(after,new(scope.Requests.Where(request=>request.Key!=fence))));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
        Assert.True(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),Receipt(undo),[basis]));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        Assert.True(redo.MatchLinkedChargeReadback(2,10,redo.PrepareScope(redo.Intent),Receipt(redo),[after]));
    }

    [Theory]
    [InlineData(true,true,12345L)]
    [InlineData(false,true,-12345L)]
    [InlineData(true,false,7L)]
    [InlineData(false,false,-7L)]
    public void AdjustedSpecialChargeMatchesItsExactGrossAndAllNativeFinancialMetadata(bool main,bool saved,long adjustment)
    {
        var graph=saved ? new SqlActChargeCommand.LinkedInitialNativeGraph("adjusted headers","own lines","peers","exact keys") : null;
        SqlActChargeOriginal Native(long cents)=>FinancialOriginal("sum",SqlActChargeField.Smr,graph,main,
            transform:h=>h with {GrossAdjustmentCents=cents},financial:saved,absenceReviewed:!saved);
        var basis=Native(adjustment); var session=Guid.NewGuid();
        var command=SqlActChargeCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),basis,Guid.NewGuid(),session,12.25m);
        SqlWriteReceipt Receipt(SqlActChargeCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var own=Receipt(command); var plan=command.PrepareScope(command.Intent);
        var after=basis.Advance(SqlWriteValue.From(12.25d));
        Assert.True(command.MatchLinkedChargeReadback(2,10,plan,own,[after]));
        Assert.False(command.MatchLinkedChargeReadback(2,10,plan,own,[basis]));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,plan,own,[Native(adjustment+1).Advance(after.Value)]));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
        var inverse=Receipt(undo);
        Assert.True(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),inverse,[basis]));
        Assert.Null(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),own,[basis]));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,inverse),Guid.NewGuid());
        Assert.True(redo.MatchLinkedChargeReadback(2,10,redo.PrepareScope(redo.Intent),Receipt(redo),[after]));
    }

    [Theory]
    [InlineData(true,false,0L)]
    [InlineData(false,false,12345L)]
    [InlineData(true,true,-12345L)]
    [InlineData(false,true,0L)]
    public void GroupMatchesEveryOwnFieldAndTheSameAdmittedNativeGroupWithoutChangingWriter(bool main,bool saved,long adjustment)
    {
        var graph=saved ? new SqlActChargeCommand.LinkedInitialNativeGraph("header","own","signed-and-draft","exact ledger and order") : null;
        var scopeTransform=new Func<SqlActChargeOriginal.Scope,SqlActChargeOriginal.Scope>(h=>h with {
            GrossAdjustmentCents=adjustment,ExplicitGroup=saved?"group":null,GroupFingerprint=saved?"exact group":null});
        SqlActChargeOriginal Before(SqlActChargeField field)
        {
            var row=FinancialOriginal("sum",field,null,main,transform:scopeTransform,financial:false,absenceReviewed:!saved);
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            typeof(SqlActChargeOriginal).GetProperty("ReviewedChargeReadbackGraph",flags)!.SetValue(row,graph);
            return row;
        }
        SqlActChargeOriginal Observed(SqlActChargeField field,double amount,SqlActChargeCommand.LinkedInitialNativeGraph? witness)=>
            FinancialOriginal("sum",field,witness,main,transform:scopeTransform,financial:saved,absenceReviewed:!saved).Advance(SqlWriteValue.From(amount));
        var basis=new[]{Before(SqlActChargeField.Pnr),Before(SqlActChargeField.Transport),Before(SqlActChargeField.Smr)};
        var amounts=new[]{12.25m,15m,16.75m};
        var session=Guid.NewGuid();
        var command=SqlActChargeCommand.CreateGroupOwnedSchema32(Guid.NewGuid().ToString("N"),basis.Zip(amounts).Select(x=>(x.First,x.Second)),
            Guid.NewGuid(),session,Guid.NewGuid());
        // The extra graph is only a publication witness. The restricted
        // grouped writer still doesn't get SpecialFinancialCharge admission.
        Assert.All(basis,row=>Assert.False(row.SpecialFinancialCharge));
        Assert.DoesNotContain(command.Intent.Expectations,e=>e.Target.Field=="charge_opening_graph");
        SqlWriteReceipt Receipt(SqlActChargeCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var own=Receipt(command); var plan=command.PrepareScope(command.Intent);
        var after=basis.Zip(amounts).Select(x=>Observed(x.First.Field,(double)x.Second,graph)).ToArray();
        Assert.True(command.MatchLinkedChargeReadback(2,10,plan,own,after.Reverse().ToArray()));
        Assert.False(command.MatchLinkedChargeReadback(2,10,plan,own,[after[0],after[1],Observed(basis[2].Field,Math.BitIncrement(16.75d),graph)]));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,plan,own,[after[0],after[1]]));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,plan,own,[after[0],after[1],after[2],after[2]]));
        if(saved)
            Assert.Null(command.MatchLinkedChargeReadback(2,10,plan,own,
                [after[0],after[1],Observed(basis[2].Field,16.75d,graph! with {PeerLinesAndHeaders="changed"})]));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
        var reverse=Receipt(undo);
        Assert.True(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),reverse,
            basis.Select(x=>Observed(x.Field,10d,graph)).ToArray()));
        Assert.Null(undo.MatchLinkedChargeReadback(2,10,undo.PrepareScope(undo.Intent),own,after));
    }

    [Fact]
    public void LegacyOpeningSpecialSmrReusesOnlyItsOwnExactMarkerAndSingleFieldMaskedGraph()
    {
        const string initial=@"  {""Year"":2026,""StartNet"":101.24,""YearNet"":1.02}  ";
        var graph=new SqlActChargeCommand.LinkedInitialNativeGraph("single field header","own","peers");
        SqlActChargeOriginal Native(string raw,SqlActChargeCommand.LinkedInitialNativeGraph witness,bool financial=false)=>
            FinancialOriginal("sum",SqlActChargeField.Smr,witness,transform:h=>h with {LinkedInitialNet=raw,SmrBySystem=false,
                SpecialForm=h.SpecialForm! with {Rules=@"{""vat_top"":true}"}},financial:financial);
        var basis=Native(initial,graph);
        var command=SqlActChargeCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),basis,Guid.NewGuid(),Guid.NewGuid(),12.25m);
        var own=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var scope=command.PrepareScope(command.Intent);
        Assert.True(command.MatchLinkedChargeReadback(2,10,scope,own,[basis.Advance(SqlWriteValue.From(12.25d))]));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,scope,own,[Native(initial.Trim(),graph).Advance(SqlWriteValue.From(12.25d))]));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,scope,own,[Native(initial,graph with {FinancialStorage="all charges"},true).Advance(SqlWriteValue.From(12.25d))]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinkedManualAllocationPreservesTheExistingIndependentPnrAndExactSectionEvidence(bool financial)
    {
        const string allocation="{\"smr\":{\"42\":10},\"transport\":{\"42\":2}}";
        var graph=financial?new SqlActChargeCommand.LinkedInitialNativeGraph("header","own","peers","keys"):null;
        SqlActChargeOriginal Native(string json)=>FinancialOriginal("sum",SqlActChargeField.Pnr,graph,special:false,
            transform:h=>h with {SectionJson=json},financial:financial);
        var basis=Native(allocation);
        var command=SqlActChargeCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),basis,Guid.NewGuid(),Guid.NewGuid(),12.25m);
        var own=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var scope=command.PrepareScope(command.Intent);
        Assert.True(command.MatchLinkedChargeReadback(2,10,scope,own,[basis.Advance(SqlWriteValue.From(12.25d))]));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,scope,own,[Native(allocation+" ").Advance(SqlWriteValue.From(12.25d))]));
    }

    [Theory]
    [InlineData("pos","Smr","")]
    [InlineData("sum","Smr","{}")]
    [InlineData("sum","Transport","{}")]
    public void LinkedReadbackNeverAdmitsAFieldOutsideTheExistingIndependentEditor(string mode,string fieldName,string allocations)
    {
        var field=Enum.Parse<SqlActChargeField>(fieldName);
        var original=FinancialOriginal(mode,field,new("header","own","peers","keys"),special:false,
            transform:h=>h with {SectionJson=allocations});
        var command=SqlActChargeCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),original,Guid.NewGuid(),Guid.NewGuid(),12.25m);
        var own=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        Assert.Null(command.MatchLinkedChargeReadback(2,10,command.PrepareScope(command.Intent),own,
            [original.Advance(SqlWriteValue.From(12.25d))]));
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
        Assert.Contains("if(independentEditors && result[0].SpecialFinancialCharge && financialStorage is null)",charge);
        Assert.Contains("row.ChargeFinancialStorageAbsent=true;",charge);
        Assert.Contains("if(original.SpecialFinancialCharge)",charge);
        Assert.Contains("FinancialStorage",charge);
        Assert.Contains("CASE WHEN @financial=0 AND @field<>N'transport_amount' THEN transport_amount END",charge);
        var readback=File.ReadAllText(Path.Combine(db,"SqlActReceiptReadback.cs"));
        Assert.Contains("MatchesFinancialReadback",readback); // full fallback if evidence missing
        Assert.Contains("chargeReadback.MatchLinkedChargeReadback(contractId,actId,command.DomainScope,receipt,freshCharges)) is bool match)",readback);
        Assert.True(readback.IndexOf("chargeReadback.MatchLinkedChargeReadback",StringComparison.Ordinal)<
            readback.IndexOf("var positions = new Dictionary",StringComparison.Ordinal));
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
    public void OrdinaryLinkedPnrUsesBoundedNativeWitnessBeforeAndAfterJournal()
    {
        var db=Path.Combine(Directory.GetParent(AppResourceSource.AppDirectory())!.FullName,"GmcSmeta.Core","Db");
        var charge=File.ReadAllText(Path.Combine(db,"SqlActChargeCommand.cs"));
        var apply=charge[(charge.IndexOf("private static IReadOnlyList<SqlWriteAppliedChange> ApplySelectedCore",StringComparison.Ordinal))..
            charge.IndexOf("internal sealed record LinkedInitialNativeGraph",StringComparison.Ordinal)];
        var before=apply.IndexOf("var initialGraph=",StringComparison.Ordinal);
        var journal=apply.LastIndexOf("record?.Invoke(actual);",StringComparison.Ordinal);
        var after=apply.LastIndexOf("initialGraph!=ReadLinkedInitialNativeGraph",StringComparison.Ordinal);
        Assert.True(before>=0 && journal>before && after>journal);
        var editable=charge[charge.IndexOf("internal static SqlActChargeOriginal[] ReadEditable(",StringComparison.Ordinal)..
            charge.IndexOf("internal static SqlActChargeOriginal[] ReadGroup(",StringComparison.Ordinal)];
        Assert.Contains("independentEditors:true",editable);
        Assert.Contains("allowSpecialFinancialCharges:true",editable);
        var ui=File.ReadAllText(Path.Combine(AppResourceSource.AppDirectory(),"ActsEditorView.ScopedWrites.cs"));
        Assert.Contains("SqlActChargeOriginal.ReadEditable(conn,tx,contractId,actId,fields,token",ui);
        Assert.Contains("SqlActChargeCommand.CreateOwnedSchema32(_scopedReadNonce!,basis,",ui);
        Assert.Contains("main.HasValue &&",charge);
        Assert.Contains("BoundsOrdinaryLinkedPnrRead(identity,field,financial,peerOnly,completeLifecycle)",charge);
        Assert.Equal(2,charge.Split("boundByCapturedCount:boundOrdinaryLinkedPnr",StringSplitOptions.None).Length-1);
        Assert.Contains("expectedGrossAdjustmentCents:grossAdjustment,freshLines:signature??deletion",ui);
        Assert.DoesNotContain("freshLines:",apply); // independent terminal proofs, never reused from publication
        var graph=charge[charge.IndexOf("private static LinkedInitialNativeGraph ReadLinkedInitialNativeGraph(",StringComparison.Ordinal)..];
        var counted=graph.IndexOf("own=reader.GetInt32(0)",StringComparison.Ordinal);
        var reuse=graph.IndexOf("PublishedNativeLines(identity,act,own,freshLines)",StringComparison.Ordinal);
        Assert.True(counted>=0 && reuse>counted);
        Assert.Contains("if(freshLines is not null) SqlFeedSnapshot.RequireSnapshot(conn,tx)",graph);
        Assert.Contains("!peerOnly && identity is not null && freshLines is not null",graph);
        Assert.Contains("publishedOwnLines ?? SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,own,token",graph);
        Assert.Contains("SqlActLifecycleCommand.ReadNativeDeletionLines(conn,tx,act,peer,token,",graph[reuse..]);
        Assert.Contains("capturedFinancialStorage??SqlActChargeOriginal.ReadChargeFinancialStorage",graph[reuse..]);
        var reader=File.ReadAllText(Path.Combine(db,"SqlActLifecycleCommand.cs"));
        Assert.Contains("if(++count>expectedCount)",reader);
        Assert.Contains("if(++headers>expectedHeaders)",reader);
        Assert.Contains("if(count!=expectedCount || reader.NextResult())",reader);
        Assert.Contains("if(headers!=expectedHeaders)",reader);
    }

    [Theory]
    [InlineData("Pnr",true,false,false,false,false,true)]
    [InlineData("Pnr",false,false,false,false,false,false)]
    [InlineData("Pnr",true,true,false,false,false,false)]
    [InlineData("Pnr",true,false,true,false,false,false)]
    [InlineData("Pnr",true,false,false,true,false,false)]
    [InlineData("Pnr",true,false,false,false,true,false)]
    [InlineData("Transport",true,false,false,false,false,false)]
    public void OnlyTheOrdinaryAnnexPnrEditorOnTheFinancialGraphUsesTheBound(
        string column,bool financial,bool peerOnly,bool lifecycle,bool main,bool special,bool expected)
    {
        var field=Enum.Parse<SqlActChargeField>(column);
        var original=FinancialOriginal("sum",field,new("headers","own","peers","storage"),main,special);
        Assert.True(original.SpecialFinancialCharge);
        Assert.Null(original.Identity.LinkedInitialNet); // ReadEditable's actual metadata path.
        Assert.Equal(expected,SqlActChargeCommand.BoundsOrdinaryLinkedPnrRead(original.Identity,field,
            financial,peerOnly,lifecycle));
    }

    [Theory]
    [InlineData(0,0)]
    [InlineData(7,3)]
    [InlineData(SqlActChargeOriginal.MaxNativeActLines,SqlActChargeOriginal.MaxNativePeerActs)]
    public void BoundedLinkedPnrReadsAtMostCapturedLinesAndHeadersPlusOne(int lines,int headers)
    {
        using var connection=new Microsoft.Data.SqlClient.SqlConnection();
        using var own=SqlActLifecycleCommand.BuildNativeDeletionRead(connection,null,11L,lines,boundByCapturedCount:true);
        using var peers=SqlActLifecycleCommand.BuildNativeDeletionRead(connection,null,11L,lines,
            agreementId:7L,expectedPeerActs:headers,boundByCapturedCount:true);
        using var lifecycle=SqlActLifecycleCommand.BuildNativeDeletionRead(connection,null,11L,lines,
            agreementId:7L,expectedPeerActs:headers);
        Assert.Equal(lines+1,own.Parameters["@nativeLineLimit"].Value);
        Assert.Equal(lines+1,peers.Parameters["@nativeLineLimit"].Value);
        Assert.Equal(headers+1,peers.Parameters["@nativeHeaderLimit"].Value);
        Assert.StartsWith("SELECT TOP (@nativeLineLimit) id,position_id,qty,qty_formula,price,work_price",own.CommandText);
        Assert.EndsWith("ORDER BY id",own.CommandText);
        Assert.Contains("ORDER BY l.id;\nSELECT TOP (@nativeHeaderLimit) a.id,a.contract_id",peers.CommandText);
        Assert.EndsWith("ORDER BY a.id",peers.CommandText);
        Assert.Contains("c.agreement_id=@agreement AND c.kind IN (N'main',N'dop') AND a.id<>@act",peers.CommandText);
        Assert.Equal(lifecycle.CommandText,peers.CommandText.Replace(" TOP (@nativeLineLimit)","",StringComparison.Ordinal)
            .Replace(" TOP (@nativeHeaderLimit)","",StringComparison.Ordinal));
        Assert.False(lifecycle.Parameters.Contains("@nativeLineLimit"));
        Assert.False(lifecycle.Parameters.Contains("@nativeHeaderLimit"));
    }

    [Theory]
    [InlineData(-1,0)]
    [InlineData(SqlActChargeOriginal.MaxNativeActLines+1,0)]
    [InlineData(0,-1)]
    [InlineData(0,SqlActChargeOriginal.MaxNativePeerActs+1)]
    public void OversizedOrNegativeNativeWitnessCountIsNotSentToSql(int lines,int headers)
    {
        using var connection=new Microsoft.Data.SqlClient.SqlConnection();
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActLifecycleCommand.BuildNativeDeletionRead(
            connection,null,11L,lines,agreementId:7L,expectedPeerActs:headers,boundByCapturedCount:true));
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
