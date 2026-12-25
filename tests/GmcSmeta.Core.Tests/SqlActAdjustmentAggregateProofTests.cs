using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActAdjustmentAggregateProofTests
{
    private static SqlActChargeOriginal.Scope PlainScope(string mode)
    {
        var date=new DateTime(2026,12,22);
        return new(Guid.NewGuid(),7,41,31,"0000000000000001","MAIN","","1",date,date,date,mode,"main",
            null,"",null,false,ContractDiscount:2.5d,Discount:2.5d);
    }

    private static SqlActChargeOriginal[] Charges(SqlActChargeOriginal.Scope h,long act=51,
        double smr=25.125d,double transport=12.25d,double pnr=0d)
    {
        var ctor=typeof(SqlActChargeOriginal).GetConstructors(System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic).Single();
        SqlActChargeOriginal Field(SqlActChargeField field,double amount)=>(SqlActChargeOriginal)ctor.Invoke(
            [h,act,field,SqlWriteValue.From(amount),true,Array.Empty<SqlWriteValue>(),null,null]);
        return [Field(SqlActChargeField.Pnr,pnr),Field(SqlActChargeField.Smr,smr),Field(SqlActChargeField.Transport,transport)];
    }

    [Theory]
    [InlineData("percent",true)]
    [InlineData("total",true)]
    [InlineData("flag",true)]
    [InlineData("sections",true)]
    [InlineData("percent",false)]
    [InlineData("total",false)]
    [InlineData("flag",false)]
    [InlineData("sections",false)]
    public void LinkedSpecialCorrectionUsesOnlyItsTerminalPeerProofAndCurrentNativeChargeSnapshot(string mode,bool saved)
    {
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public;
        var h=PlainScope("sum") with {DocumentKind="dop",BaseContractId=40,BaseNumber="MAIN",
            DocumentNumber="DS",AnnexNumber="1",Form="custom",
            SpecialForm=SqlActChargeOriginal.RequireSpecialForm("custom",5,"custom","{}",20d,true),GrossAdjustmentCents=137};
        var n=new SqlActAdjustmentCommand.Native(false,-1,2.5d,2.5d,25.125d,12.25d,false,"",0d);
        var original=new SqlActAdjustmentCommand.Original(h,51,n,"projection",1,"exact lines","protected native header",5,137);
        var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        var empty=new KsActAllocation.SectionAmounts(new Dictionary<long,decimal>(),new Dictionary<long,decimal>());
        var sections=new SqlServerActs.Schema31Sections(51,41,"","sum",false,false,true,25.125m,12.25m,false,"",
            [new(71,null,100m)],new(100m,100m,new Dictionary<long,decimal>{{71,100m}}),empty,empty);
        var amounts=new KsActAllocation.SectionAmounts(new Dictionary<long,decimal>{{71,15m}},new Dictionary<long,decimal>{{71,7m}});
        var validated=SqlServerActs.ValidateSections(sections,amounts);
        SqlActAdjustmentCommand Prepare()=>mode switch {
            "flag"=>SqlActAdjustmentCommand.BySystem(nonce,original,true,Guid.NewGuid(),session),
            "sections"=>SqlActAdjustmentCommand.Sections(nonce,new(original,sections,"exact limits"),amounts,Guid.NewGuid(),session),
            _=>SqlActAdjustmentCommand.Discount(nonce,original,mode,12.25m,Guid.NewGuid(),session)};
        SqlWriteReceipt Receipt(SqlActAdjustmentCommand c)=>new(c.Intent,c.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var command=Prepare();var own=Receipt(command);
        var plan=command.PrepareScope(command.Intent);
        var identity=mode switch {
            "percent"=>h with {DiscountOverride=true,Discount=12.25d},
            "total"=>h with {DiscountOverride=true,ManualTotalCents=1225,Discount=0d},
            "sections"=>h with {SmrBySystem=true,SectionJson=validated.Json},
            _=>h with {SmrBySystem=true}};
        var after=original with {Identity=identity,Values=n with {
            Override=identity.DiscountOverride,Cents=identity.ManualTotalCents,Percent=identity.Discount,BySystem=identity.SmrBySystem,
            Json=identity.SectionJson,Smr=mode=="sections"?15d:n.Smr,Transport=mode=="sections"?7d:n.Transport}};
        var peer=new SqlActChargeCommand.LinkedInitialNativeGraph("owner/tag suffix","","exact signed and draft peers","five native keys");
        var graph=new SqlActChargeCommand.LinkedInitialNativeGraph("after local header","own lines",peer.PeerLinesAndHeaders,peer.FinancialStorage)
        {PeerOnlyLocalHeaders=peer.LocalFinancialHeaders};
        Assert.Equal(peer,graph.ForFinancialPeerReadback());
        SqlActChargeOriginal Current(SqlActChargeOriginal.Scope owner, bool hasKeys,
            SqlActChargeCommand.LinkedInitialNativeGraph? witness,bool absence=true)
        {
            var c=Charges(owner)[0];
            typeof(SqlActChargeOriginal).GetProperty("SpecialFinancialCharge",flags)!.SetValue(c,hasKeys);
            typeof(SqlActChargeOriginal).GetProperty("DisplayedOpeningGraph",flags)!.SetValue(c,witness);
            typeof(SqlActChargeOriginal).GetProperty("ChargeFinancialStorageAbsent",flags)!.SetValue(c,!hasKeys && absence);
            return c;
        }
        var published=Current(identity,saved,saved?graph:null);
        bool? Match(SqlActChargeOriginal? charge=null,SqlActAdjustmentCommand.Original? actual=null,SqlWriteReceipt? evidence=null)=>
            command.MatchLinkedAdjustmentReadback(41,51,plan,evidence??own,actual??after,[charge??published]);

        // No retained prior transaction proof: an exact fresh graph alone
        // is not evidence that these were the peers before our write.
        Assert.Null(Match());
        void Terminal(SqlActAdjustmentCommand c)
        {
            var field=typeof(SqlActAdjustmentCommand).GetField("financialPostimage",flags)!;
            var constructor=field.FieldType.GetConstructors(flags).Single(x=>x.GetParameters().Length==2);
            field.SetValue(c,constructor.Invoke([saved?peer.FinancialStorage:null,saved?peer:null]));
        }
        Terminal(command);
        Assert.True(Match());
        Assert.False(Match(actual:after with {NativeLinesDigest="changed historical line"}));
        Assert.False(Match(actual:after with {ProtectedHeaderDigest="other exact header"}));
        Assert.False(Match(actual:after with {Values=after.Values with {Smr=Math.BitIncrement(after.Values.Smr)}}));
        Assert.Null(Match(evidence:Receipt(Prepare())));
        Assert.Null(command.MatchLinkedAdjustmentReadback(41,51,plan,own,after,null));
        Assert.Null(Match(Current(identity,false,null,absence:false)));
        Assert.False(Match(saved?Current(identity,false,null):Current(identity,true,graph)));
        Assert.Null(Match(Current(identity,true,graph with {PeerOnlyLocalHeaders=null})));
        if(saved)
        {
            Assert.False(Match(Current(identity,true,graph with {PeerLinesAndHeaders="other signed peer"})));
            Assert.False(Match(Current(identity,true,graph with {PeerOnlyLocalHeaders="other owner or tag"})));
            Assert.False(Match(Current(identity,true,graph with {FinancialStorage="changed ledger"})));
        }

        if(mode is "percent" or "total")
        {
            // Own inverse is a new transaction, not authorization borrowed
            // from the preceding adjustment receipt.
            typeof(SqlActAdjustmentCommand).GetField("discountPostimage",flags)!.SetValue(command,
                (after with {Projection=""},new SqlActAdjustmentCommand.ContractBudget(null,null,null)));
            var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
            var reverse=Receipt(undo);var reversePlan=undo.PrepareScope(undo.Intent);
            var priorCharge=Current(h,saved,saved?graph with {LocalFinancialHeaders="restored local header"}:null);
            Assert.Null(undo.MatchLinkedAdjustmentReadback(41,51,reversePlan,reverse,original,[priorCharge]));
            Terminal(undo);
            Assert.True(undo.MatchLinkedAdjustmentReadback(41,51,reversePlan,reverse,original,[priorCharge]));
            Assert.Null(undo.MatchLinkedAdjustmentReadback(41,51,reversePlan,own,original,[priorCharge]));
        }
    }

    [Fact]
    public void LinkedAdjustmentCannotDowngradeLostFinancialKeysToThePlainScalarPath()
    {
        var h=PlainScope("sum") with {DocumentKind="dop",BaseContractId=40,BaseNumber="MAIN"};
        var n=new SqlActAdjustmentCommand.Native(false,-1,2.5d,2.5d,25.125d,12.25d,false,"",0d);
        var original=new SqlActAdjustmentCommand.Original(h,51,n,"projection",1,"lines","header",null);
        var cmd=SqlActAdjustmentCommand.BySystem(Guid.NewGuid().ToString("N"),original,true,Guid.NewGuid(),Guid.NewGuid());
        var own=new SqlWriteReceipt(cmd.Intent,cmd.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        var after=original with {Identity=h with {SmrBySystem=true},Values=n with {BySystem=true}};
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public;
        var field=typeof(SqlActAdjustmentCommand).GetField("financialPostimage",flags)!;
        field.SetValue(cmd,field.FieldType.GetConstructors(flags).Single(x=>x.GetParameters().Length==2)
            .Invoke(["exact keys",new SqlActChargeCommand.LinkedInitialNativeGraph("owners","","peers","exact keys")]));
        var charges=Charges(after.Identity);
        foreach(var c in charges) typeof(SqlActChargeOriginal).GetProperty("ChargeFinancialStorageAbsent",flags)!.SetValue(c,true);
        Assert.False(cmd.ProvesPlainAdjustmentReadback(41,51,own,after,charges));
        Assert.False(cmd.MatchLinkedAdjustmentReadback(41,51,cmd.PrepareScope(cmd.Intent),own,after,charges));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicationReusesWholeNativeActLinesAcrossLifecyclePropertiesAndAdjustment(bool taggedLinked)
    {
        var owner=PlainScope("sum");
        if(taggedLinked) owner=owner with {DocumentKind="dop",BaseContractId=40,BaseNumber="BASE",DocumentNumber="DS-1",
            AnnexNumber="1",Form="custom",SpecialForm=SqlActChargeOriginal.RequireSpecialForm("custom",5,"custom","{}",20d,true),
            GrossAdjustmentCents=137};
        var signature=new SqlActSignatureCommand.Original(Charges(owner)[0],"report","audit",3,
            NativeLinesDigest:"native-lines",GrossAdjustmentCents:owner.GrossAdjustmentCents);
        var deletion=signature with {NativeLinesDigest=null,DeletionLinesDigest="native-lines"};
        var properties=new SqlActPropertiesCommand.Native(owner,51,"","","",
            new(3,"native-lines","protected",owner.SpecialForm?.Id,new(null,null,null),0,0,0));
        string? Read(SqlActSignatureCommand.Original? lifecycle,SqlActPropertiesCommand.Native? props=null)=>
            SqlActLifecycleCommand.PublishedNativeLines(owner,51,3,lifecycle,props);
        Assert.Equal("native-lines",Read(signature));
        Assert.Equal("native-lines",Read(deletion));
        Assert.Equal("native-lines",Read(null,properties));
        Assert.Equal("native-lines",Read(signature,properties));
        Assert.Null(Read(null));
        Assert.Null(Read(signature with {NativeLinesDigest=null}));
        Assert.Null(Read(signature with {DeletionLinesDigest="other"},properties));
        Assert.Null(Read(signature,properties with {Adjusted=properties.Adjusted! with {Lines="different"}}));
        Assert.Null(Read(signature with {LineCount=2}));
        Assert.Null(Read(signature with {GrossAdjustmentCents=owner.GrossAdjustmentCents+1}));
        Assert.Null(Read(signature with {Header=Charges(owner,act:52)[0]}));
        Assert.Null(Read(null,properties with {ActId=52}));
        Assert.Null(Read(null,properties with {Adjusted=properties.Adjusted! with {LineCount=4}}));
        Assert.Null(Read(null,properties with {Adjusted=null}));
        foreach(var changed in new[]{owner with {Epoch=Guid.NewGuid()},owner with {ObjectId=9},owner with {AgreementId=9},
            owner with {ContractId=9},owner with {BaseContractId=99},owner with {Signed=true},owner with {GroupFingerprint="other"},
            owner with {Discount=Math.BitIncrement(owner.Discount)},owner with {SectionJson="{}"}})
        {
            Assert.Null(Read(signature with {Header=Charges(changed)[0]}));
            Assert.Null(Read(null,properties with {Identity=changed}));
        }
        // If a lifecycle original is ineligible, the exact independently
        // loaded adjusted properties can still supply the native line witness.
        Assert.Equal("native-lines",Read(signature with {LineCount=2},properties));
    }

    [Theory]
    [InlineData("sum")]
    [InlineData("percent")]
    [InlineData("systems")]
    public void ReusesOnlyCompleteExactIndependentOrdinaryChargeProjection(string mode)
    {
        var h=PlainScope(mode);
        var pnr=BitConverter.Int64BitsToDouble(long.MinValue);
        var exact=Charges(h,pnr:pnr);
        var basis=SqlActAdjustmentCommand.PlainEditableBasis(41,51,exact);
        Assert.NotNull(basis);
        Assert.Equal(h,basis.Value.Identity);
        Assert.Equal(25.125d,basis.Value.Values.Smr);
        Assert.Equal(12.25d,basis.Value.Values.Transport);
        Assert.Equal(long.MinValue,BitConverter.DoubleToInt64Bits(basis.Value.Values.Pnr));
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,exact.Take(2).ToArray()));
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,[exact[0],exact[0],exact[2]]));
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(42,51,exact));
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,52,exact));
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,Charges(h,pnr:-1d)));
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,[exact[0],Charges(h with {Epoch=Guid.NewGuid()})[1],exact[2]]));
        foreach(var blocked in new[]{h with {Signed=true},h with {SmrMode="pos"},h with {Form="dns"},
            h with {BaseContractId=40},h with {DocumentKind="dop"},h with {SectionJson="{}"},h with {ExplicitGroup="group"},
            h with {GroupFingerprint="digest"},h with {GrossAdjustmentCents=1},h with {LinkedInitialNet="1"}})
            Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,Charges(blocked)));
        var linked=h with {DocumentKind="dop",BaseContractId=40,BaseNumber="BASE",DocumentNumber="DS-1",AnnexNumber="1"};
        var linkedBasis=SqlActAdjustmentCommand.PlainEditableBasis(41,51,Charges(linked,pnr:pnr));
        Assert.NotNull(linkedBasis);
        Assert.Equal(linked,linkedBasis.Value.Identity);
        Assert.Equal(basis.Value.Values,linkedBasis.Value.Values);
        var special=Charges(h);
        typeof(SqlActChargeOriginal).GetProperty("SpecialFinancialCharge",System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic)!.SetValue(special[0],true);
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,special));
    }

    private static (SqlActChargeOriginal[] Charges,SqlActQuantityCommand.Original? Graph) AdjustmentInputs(
        SqlActChargeOriginal.Scope h,double pnr=0d)
    {
        var all=Charges(h,pnr:pnr);
        if(h.SmrMode!="pos") return (all,null);
        var editable=all.Where(c=>c.Field!=SqlActChargeField.Smr).ToArray();
        var row=new SqlActQuantityCommand.Row(51,71,81,SqlWriteValue.From(1.25d),SqlWriteValue.From(2d),
            SqlWriteValue.From(10d),SqlWriteValue.From(20d));
        return (editable,new(editable[0],[row],[],FullFormulaScope:true,PositionalSmr:SqlWriteValue.From(25d)));
    }

    [Fact]
    public void PositionalAdjustmentReusesNativeStoredSmrOnlyFromSameCompleteQuantityGraph()
    {
        var h=PlainScope("pos");
        var (charges,captured)=AdjustmentInputs(h);
        var graph=captured!;
        var native=SqlActAdjustmentCommand.PlainEditableBasis(41,51,charges,graph);
        Assert.NotNull(native);
        Assert.Equal(25d,native.Value.Values.Smr);
        Assert.Equal(12.25d,native.Value.Values.Transport);
        Assert.Equal(0d,native.Value.Values.Pnr);
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,charges));
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,Charges(h),graph)); // SMR is not an independent editable field
        foreach(var changed in new[]{graph with {FullFormulaScope=false},graph with {AllowExtraFinancialMetadata=true},
            graph with {AllowChildStage=true},graph with {PositionalSmr=null},graph with {PositionalSmr=SqlWriteValue.From(null)},
            graph with {PositionalSmr=SqlWriteValue.From(-1d)},graph with {Header=Charges(h,act:52)[0]},
            graph with {Header=Charges(h,pnr:Math.BitIncrement(0d))[0]},
            graph with {Header=Charges(h with {AgreementVersion="0000000000000002"})[0]}})
            Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,charges,changed));
    }

    [Theory]
    [InlineData("percent","sum",false)]
    [InlineData("total","sum",false)]
    [InlineData("flag","sum",false)]
    [InlineData("percent","pos",false)]
    [InlineData("total","pos",false)]
    [InlineData("flag","pos",false)]
    [InlineData("percent","sum",true)]
    [InlineData("total","sum",true)]
    [InlineData("flag","sum",true)]
    [InlineData("percent","pos",true)]
    public void OwnAdjustmentUsesExactFreshNativeBasisAndFallsBackOnPeerOrMissingEvidence(string mode,string smrMode,bool linked)
    {
        var h=PlainScope(smrMode);
        if(linked) h=h with {DocumentKind="dop",BaseContractId=40,BaseNumber="BASE",DocumentNumber="DS-1",AnnexNumber="1"};
        var (beforeCharges,beforeGraph)=AdjustmentInputs(h);
        var prior=SqlActAdjustmentCommand.PlainEditableBasis(41,51,beforeCharges,beforeGraph)!.Value.Values;
        var original=new SqlActAdjustmentCommand.Original(h,51,prior,"before",1,"lines","header",null);
        var session=Guid.NewGuid();var nonce=Guid.NewGuid().ToString("N");
        SqlActAdjustmentCommand Prepare()=>mode=="flag"
            ? SqlActAdjustmentCommand.BySystem(nonce,original,true,Guid.NewGuid(),session)
            : SqlActAdjustmentCommand.Discount(nonce,original,mode,12.25m,Guid.NewGuid(),session);
        SqlWriteReceipt Receipt(SqlActAdjustmentCommand c)=>new(c.Intent,c.Intent.Changes.Select(change=>
            new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired)));
        var command=Prepare();var own=Receipt(command);
        var afterScope=mode switch
        {
            "total"=>h with {DiscountOverride=true,ManualTotalCents=1225,Discount=0d},
            "percent"=>h with {DiscountOverride=true,Discount=12.25d},
            _=>h with {SmrBySystem=true}
        };
        var (afterCharges,afterGraph)=AdjustmentInputs(afterScope);
        var after=original with {Identity=afterScope,Values=SqlActAdjustmentCommand.PlainEditableBasis(41,51,afterCharges,afterGraph)!.Value.Values,
            Projection="after"};
        Assert.True(command.ProvesPlainAdjustmentReadback(41,51,own,after,afterCharges,afterGraph));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,null,afterGraph));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,beforeCharges,beforeGraph));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,Receipt(Prepare()),after,afterCharges,afterGraph));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,original,beforeCharges,beforeGraph));
        var (peerCharges,peerGraph)=AdjustmentInputs(afterScope,pnr:Math.BitIncrement(0d));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,peerCharges,peerGraph));
        if(afterGraph is not null)
        {
            Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,afterCharges));
            Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,afterCharges,
                afterGraph with {PositionalSmr=SqlWriteValue.From(Math.BitIncrement(25d))}));
        }
        foreach(var changed in new[]{after with {NativeLinesDigest="other"},after with {ProtectedHeaderDigest="peer"},
            after with {Values=after.Values with {Pnr=BitConverter.Int64BitsToDouble(long.MinValue)}},after with {GrossAdjustmentCents=1},
            after with {Identity=afterScope with {AgreementVersion="0000000000000002"}},after with {ActId=52}})
            Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,changed,afterCharges,afterGraph));
        if(mode=="flag") return; // the existing checkbox does not create an inverse
        var witness=typeof(SqlActAdjustmentCommand).GetField("discountPostimage",System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic)!;
        var budget=new SqlActAdjustmentCommand.ContractBudget(null,null,null);
        witness.SetValue(command,(after with {Projection=""},budget));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid());
        Assert.True(undo.ProvesPlainAdjustmentReadback(41,51,Receipt(undo),original,beforeCharges,beforeGraph));
        Assert.False(undo.ProvesPlainAdjustmentReadback(41,51,own,original,beforeCharges,beforeGraph));
        witness.SetValue(undo,(original with {Projection=""},budget));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,Receipt(undo)),Guid.NewGuid());
        Assert.True(redo.ProvesPlainAdjustmentReadback(41,51,Receipt(redo),after,afterCharges,afterGraph));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SectionAdjustmentReadbackPreservesExactAllocationAndFreshIndependentOwner(bool linked)
    {
        var h=PlainScope("sum");
        if(linked) h=h with {DocumentKind="dop",BaseContractId=40,BaseNumber="BASE",DocumentNumber="DS-1",AnnexNumber="1"};
        var prior=SqlActAdjustmentCommand.PlainEditableBasis(41,51,Charges(h))!.Value.Values;
        var original=new SqlActAdjustmentCommand.Original(h,51,prior,"before",1,"lines","header",null);
        var empty=new KsActAllocation.SectionAmounts(new Dictionary<long,decimal>(),new Dictionary<long,decimal>());
        var sections=new SqlServerActs.Schema31Sections(51,41,"","sum",false,false,true,25.125m,12.25m,false,"",
            [new(71,null,100m)],new(100m,100m,new Dictionary<long,decimal>{{71,100m}}),empty,empty);
        var amounts=new KsActAllocation.SectionAmounts(new Dictionary<long,decimal>{{71,15m}},new Dictionary<long,decimal>{{71,7m}});
        var validated=SqlServerActs.ValidateSections(sections,amounts);
        var nonce=Guid.NewGuid().ToString("N");var session=Guid.NewGuid();
        var command=SqlActAdjustmentCommand.Sections(nonce,new(original,sections,"limits"),amounts,Guid.NewGuid(),session);
        var own=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var afterScope=h with {SmrBySystem=true,SectionJson=validated.Json};
        // Models the complete fresh ReadBasis, not derived or rounded UI totals.
        var after=original with {Identity=afterScope,Values=prior with {Smr=15d,Transport=7d,BySystem=true,Json=validated.Json},Projection="after"};
        var pnr=Charges(afterScope)[0];
        Assert.Null(SqlActAdjustmentCommand.PlainEditableBasis(41,51,[pnr]));
        Assert.True(command.ProvesPlainAdjustmentReadback(41,51,own,after,[pnr]));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,[]));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,[Charges(afterScope,pnr:Math.BitIncrement(0d))[0]]));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,[Charges(afterScope with {SectionJson=validated.Json+" "})[0]]));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,[Charges(afterScope with {BaseContractId=99})[0]]));
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after with {NativeLinesDigest="peer"},[pnr]));
        var metadata=Charges(afterScope)[0];
        typeof(SqlActChargeOriginal).GetProperty("SpecialFinancialCharge",System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic)!.SetValue(metadata,true);
        Assert.False(command.ProvesPlainAdjustmentReadback(41,51,own,after,[metadata]));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,
            new(SqlWriteExecutionState.ConfirmedApplied,own),Guid.NewGuid()));
    }

    [Theory]
    [InlineData("dns","{\"vat_top\":true}")]
    [InlineData("custom","{\"ks_dns\":true}")]
    public void FlagOnlySpecialFormsKeepTheirLegacyCheckboxWithoutAdmittingDiscounts(string key,string rules)
    {
        var date=new DateTime(2026,12,17);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v","MAIN",key,
            "1",date,date,date,"sum","dop",4,"1","MAIN",false,
            SpecialForm:SqlActChargeOriginal.RequireSpecialForm(key,5,key,rules,20,true));
        Assert.False(SqlActAdjustmentCommand.SupportsForm(scope,"Object"));
        Assert.True(SqlActAdjustmentCommand.SupportsBySystemForm(scope));
        Assert.False(SqlActAdjustmentCommand.SupportsBySystemForm(scope with {SpecialForm=null}));
        var basis=new SqlActAdjustmentCommand.Original(scope,6,new(false,-1,0,0,10,5,false,"",1),
            "projection",0,"lines","header",5,BySystemOnly:true);
        var nonce=Guid.NewGuid().ToString("N"); var owner=Guid.NewGuid();
        var command=SqlActAdjustmentCommand.BySystem(nonce,basis,true,Guid.NewGuid(),owner);
        var change=Assert.Single(command.Intent.Changes);
        Assert.Equal("smr_by_system",change.Target.Field);
        Assert.Equal(SqlWriteValue.From(true),change.Desired);
        Assert.Throws<ArgumentException>(()=>SqlActAdjustmentCommand.Discount(nonce,basis,"percent",5m,Guid.NewGuid(),owner));
    }

    [Theory]
    [InlineData(0x4000000000000000L)]
    [InlineData(0x4000000000000001L)]
    [InlineData(long.MinValue)]
    public void DiscountInverseRequiresExactConfirmedOwnTransactionPostimage(long rateBits)
    {
        var priorRate=BitConverter.Int64BitsToDouble(rateBits);
        var date=new DateTime(2026,12,16);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"version","DS-1","",
            "A-1",date,date,date,"sum","dop",4,"1","MAIN",false,Discount:priorRate);
        var original=new SqlActAdjustmentCommand.Original(scope,5,
            new(false,-1,priorRate,2d,10,5,false,"",1),"before",0,"lines","header",null);
        var session=Guid.NewGuid();
        var command=SqlActAdjustmentCommand.Discount(Guid.NewGuid().ToString("N"),original,
            "total",25m,Guid.NewGuid(),session);
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>
            new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        var ack=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,ack,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        // Model the executor-owned postimage without executing SQL. The
        // existing pilot separately exercises native transaction/trigger reads.
        var after=original with
        {
            Identity=scope with { DiscountOverride=true,ManualTotalCents=2500,Discount=0d },
            Values=original.Values with { Override=true,Cents=2500,Percent=0 },
            Projection=""
        };
        var budget=new SqlActAdjustmentCommand.ContractBudget(123L,null,456L);
        var witness=typeof(SqlActAdjustmentCommand).GetField("discountPostimage",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(witness);
        witness!.SetValue(command,(after,budget));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),ack,Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(session,ack,command.Intent.OperationId));
        var inverse=command.CreateInverse(session,ack,Guid.NewGuid());
        Assert.True(inverse.IsDiscountInverse);
        Assert.Equal(command.Intent.Changes.Count,inverse.Intent.Changes.Count);
        foreach(var changed in command.Intent.Changes)
        {
            var reverse=Assert.Single(inverse.Intent.Changes,c=>c.Target==changed.Target);
            Assert.Equal(changed.Desired,reverse.Expected);
            Assert.Equal(changed.Expected,reverse.Desired);
        }
        var rate=Assert.Single(inverse.Intent.Changes,c=>c.Target.Field=="discount_percent");
        Assert.Equal(rateBits,BitConverter.DoubleToInt64Bits(Assert.IsType<double>(rate.Desired.Value)));
        var oppositeReceipt=new SqlWriteReceipt(inverse.Intent,inverse.Intent.Changes.Select(c=>
            new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
        witness.SetValue(inverse,(original,budget));
        var redo=inverse.CreateInverse(session,
            new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,oppositeReceipt),Guid.NewGuid());
        foreach(var changed in command.Intent.Changes)
            Assert.Equal(changed,Assert.Single(redo.Intent.Changes,c=>c.Target==changed.Target));

    }

    [Fact]
    public void DirectDiscountAndSectionValuesAreExact()
    {
        var native=new SqlActAdjustmentCommand.Native(true,2345L,7.25d,3d,123d,19d,true,"{\"7\":10}",41.25d);
        SqlActAdjustmentCommand.RequirePersistedAdjustment(native,native with {});
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Smr=122d }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Json="{\"7\":11}" }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Cents=2346L }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { Pnr=42.25d }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native with { Pnr=0d },native with { Pnr=BitConverter.Int64BitsToDouble(long.MinValue) }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedAdjustment(
            native,native with { ContractRate=4d }));

    }

    [Fact]
    public void AdjustmentPostimageRetainsExactLegalIdentityAndOnlyIntendedChanges()
    {
        var date=new DateTime(2026,12,15);
        var original=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"version","DS-1","",
            "A-1",date,date,date,"sum","dop",4,"1","MAIN",false,
            "G-1","group-digest",3d,2d,false,-1,"",false);
        var desired=new SqlActAdjustmentCommand.Native(true,2345L,7.25d,3d,123d,19d,true,"{\"7\":10}",41.25d);
        var expected=original with { DiscountOverride=true,ManualTotalCents=2345L,
            Discount=7.25d,SmrBySystem=true,SectionJson=desired.Json };
        SqlActAdjustmentCommand.RequirePersistedIdentity(original,desired,expected);
        var zeroRate=desired with { ContractRate=0d,Percent=0d };
        var zeroScope=original with { ContractDiscount=0d };
        var expectedZero=expected with { ContractDiscount=0d,Discount=0d };
        SqlActAdjustmentCommand.RequirePersistedIdentity(zeroScope,zeroRate,expectedZero);
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedIdentity(
            zeroScope,zeroRate,expectedZero with { ContractDiscount=BitConverter.Int64BitsToDouble(long.MinValue) }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedIdentity(
            zeroScope,zeroRate,expectedZero with { Discount=BitConverter.Int64BitsToDouble(long.MinValue) }));
        SqlActAdjustmentCommand.RequirePersistedLines("native-lines","native-lines");
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedLines(
            "native-lines","different-lines"));
        foreach(var changed in new[] {
            expected with { Epoch=Guid.NewGuid() }, expected with { ObjectId=9 },
            expected with { ContractId=9 }, expected with { AgreementId=9 },
            expected with { BaseContractId=9 }, expected with { Signed=true },
            expected with { Form="dns" }, expected with { GroupFingerprint="different" },
            expected with { ContractDiscount=4d }, expected with { To=date.AddDays(1) },
            expected with { Discount=2d }, expected with { SectionJson="" } })
            Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedIdentity(
                original,desired,changed));
    }

    [Fact]
    public void AdjustmentAdmissionReusesExactSpecialFormAndDiscountPolicy()
    {
        var date=new DateTime(2026,12,15);
        var ordinary=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"version","DS-1","",
            "A-1",date,date,date,"sum","dop",4,"1","MAIN",false);
        var tag=SqlActChargeOriginal.RequireSpecialForm("custom",11,"custom","{\"round_rows\":true}",20d,true);
        var custom=ordinary with { Form="custom",SpecialForm=tag };
        Assert.True(SqlActAdjustmentCommand.SupportsForm(ordinary,"Обычный объект"));
        Assert.True(SqlActAdjustmentCommand.SupportsForm(custom,"Обычный объект"));
        Assert.False(SqlActAdjustmentCommand.SupportsForm(custom with { SpecialForm=null },"Обычный объект"));
        Assert.False(SqlActAdjustmentCommand.SupportsForm(custom with { Form="CUSTOM" },"Обычный объект"));
        Assert.False(SqlActAdjustmentCommand.SupportsForm(custom,"Днепровский"));
        Assert.False(SqlActAdjustmentCommand.SupportsForm(custom with
            { SpecialForm=tag with { Rules="{\"vat_top\":true}" } },"Обычный объект"));
        Assert.False(SqlActAdjustmentCommand.SupportsForm(custom with
            { SpecialForm=tag with { Rules="{\"ks_dns\":true}" } },"Обычный объект"));
        Assert.False(SqlActAdjustmentCommand.SupportsForm(custom with
            { Form="dns",SpecialForm=tag with { Key="dns",Rules="{}" } },"Обычный объект"));
        var r4=custom with { Form="r4",SpecialForm=tag with { Key="r4",Rules="{\"num_manual\":true}" } };
        Assert.True(SqlActAdjustmentCommand.SupportsForm(r4,"Обычный объект"));
        Assert.False(SqlActAdjustmentCommand.SupportsForm(r4,"Р4"));

        var native=new SqlActAdjustmentCommand.Native(false,-1,0d,0d,10d,20d,false,"",30d);
        SqlActAdjustmentCommand.RequirePersistedIdentity(custom,native,custom);
        foreach(var changed in new[] {
            custom with { SpecialForm=tag with { Id=12 } },
            custom with { SpecialForm=tag with { Rules="{\"round_rows\":false}" } },
            custom with { SpecialForm=tag with { VatRateBits=BitConverter.DoubleToInt64Bits(21d) } },
            custom with { SpecialForm=tag with { RowsExact=false } } })
            Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedIdentity(custom,native,changed));
        foreach(var identity in new[] { ordinary,custom })
        {
            var original=new SqlActAdjustmentCommand.Original(identity,5,native,"projection",0,
                "native-lines","native-header",tag.Id);
            var command=SqlActAdjustmentCommand.Discount(Guid.NewGuid().ToString("N"),original,
                "percent",3m,Guid.NewGuid(),Guid.NewGuid());
            var scope=command.PrepareScope(command.Intent);
            Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Object,
                identity.ObjectId,SqlWriteScopeRole.Identity) && r.Mode==SqlWriteLockMode.Shared);
            Assert.Contains(scope.Requests,r=>r.Key==new SqlWriteScopeKey(SqlWriteEntity.Tag,
                tag.Id,SqlWriteScopeRole.Identity) && r.Mode==SqlWriteLockMode.Shared);
        }
        SqlActAdjustmentCommand.RequirePersistedHeader("native-header","native-header");
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedHeader("native-header","different"));
    }

    [Fact]
    public void AdjustmentVerifiesContractBudgetAfterJournalBeforeReceiptReturns()
    {
        const string relative="src/GmcSmeta.Core/Db/SqlActAdjustmentCommand.cs";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,relative))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.Contains("c.smr_amount,c.transport_amount,c.smr_percent",source);
        Assert.Contains("reader.IsDBNull(column)?null:BitConverter.DoubleToInt64Bits(reader.GetDouble(column))",source);
        var apply=source.IndexOf("public SqlWriteReceipt Apply(",StringComparison.Ordinal);
        Assert.True(apply>=0);
        var route=source[apply..];
        var discount=route.IndexOf("SqlServerActs.ApplyDiscount",StringComparison.Ordinal);
        var section=route.IndexOf("SqlServerActs.ApplySections",StringComparison.Ordinal);
        var bySystem=route.IndexOf("SqlServerActs.ApplySmrBySystem",StringComparison.Ordinal);
        var proof=route.IndexOf("RequirePersistedBudget(initialBudget,persistedBudget);",StringComparison.Ordinal);
        var journal=route.IndexOf("if(record) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);",StringComparison.Ordinal);
        var receipt=route.IndexOf("return receipt;",StringComparison.Ordinal);
        Assert.True(discount>=0 && section>discount && bySystem>section && journal>bySystem && proof>journal && receipt>proof);
        Assert.Contains("Read(conn,tx,h.ContractId,act,out initialBudget)",route);
        Assert.Contains("ReadProtectedHeader(conn,tx,persisted.Identity,act,out _,out var persistedBudget,bySystemOnly:original.BySystemOnly)",route);
        Assert.Contains("column<headerColumns",source);
        Assert.Contains("initialBudget!=reviewedBudget",route);
        Assert.True(route.IndexOf("if(record) financialPostimage=new(financialStorage,financialPeers)",StringComparison.Ordinal)>proof);
        Assert.Contains("financialStorage!=afterStorage || financialPeers is not null",route);
        Assert.True(route.IndexOf("discountPostimage=(",StringComparison.Ordinal)>proof);
        Assert.True(route.IndexOf("discountPostimage=(",StringComparison.Ordinal)<receipt);
        Assert.DoesNotContain("ActsOfVersion",route);
        Assert.DoesNotContain("ActSheet",route);

        static long Bits(double amount)=>BitConverter.DoubleToInt64Bits(amount);
        var original=new SqlActAdjustmentCommand.ContractBudget(Bits(25000d),null,Bits(5d));
        SqlActAdjustmentCommand.RequirePersistedBudget(original,original);
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedBudget(
            original,original with { SmrBits=Bits(24999d) }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedBudget(
            original,original with { TransportBits=Bits(0d) }));
        Assert.Throws<InvalidDataException>(()=>SqlActAdjustmentCommand.RequirePersistedBudget(
            original,original with { SmrPercentBits=Bits(Math.BitIncrement(5d)) }));
    }

    [Fact]
    public void ContractDiscountRunsExistingNativeRateProofAfterItsProvisionalJournal()
    {
        const string db="src/GmcSmeta.Core/Db";
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,db))) root=root.Parent;
        Assert.NotNull(root);
        var source=File.ReadAllText(Path.Combine(root!.FullName,db,"SqlContractDiscountCommand.cs"));
        var apply=source[source.IndexOf("public SqlWriteReceipt Apply(",StringComparison.Ordinal)..
            source.IndexOf("internal bool MatchesReadback(",StringComparison.Ordinal)];
        Assert.Contains("recordBeforeNativeProof:false",apply);
        Assert.Contains("recordBeforeNativeProof:true",apply);
        var business=apply.IndexOf("SqlServerActs.ApplyContractDiscount(",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,",StringComparison.Ordinal);
        var read=apply.IndexOf("ReadRates(conn,tx,current.ContractId,default)",StringComparison.Ordinal);
        var check=apply.IndexOf("RequirePersistedRates(current,",StringComparison.Ordinal);
        Assert.True(business>=0 && journal>business && read>journal && check>read);
        Assert.Single(apply.Split("ReadRates(",StringSplitOptions.None).Skip(1));
        Assert.DoesNotContain("Commit(",apply);

        var executor=File.ReadAllText(Path.Combine(root.FullName,db,"SqlWriteExecutor.cs"));
        var dispatch=executor.IndexOf("if (adapter is SqlContractDiscountCommand discount)",StringComparison.Ordinal);
        var dispatchReturn=executor.IndexOf("Recorded(discount.ApplyAndRecord(conn, tx, intent))",StringComparison.Ordinal);
        var generic=executor.IndexOf("var receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && dispatchReturn>dispatch && generic>dispatchReturn);
    }

    [Fact]
    public void SameRateDiscountCannotChangeInheritedActRateMembershipOrNativeMoney()
    {
        var money=new SqlContractDiscountCommand.DependentMoney(123d,19d,null);
        var inherited=new SqlContractDiscountCommand.ActRate(1,false,false,-1,1d) { Money=money };
        var signed=new SqlContractDiscountCommand.ActRate(2,true,false,-1,2d) { Money=money };
        var original=new SqlContractDiscountCommand.Original(Guid.Empty,1,1,1,"",null,2d,[inherited,signed],"")
            { Money=money };
        SqlContractDiscountCommand.RequirePersistedRates(original,2d,2d,[inherited,signed],money);
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            original,2d,2d,[inherited with { Rate=2d },signed],money));
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            original,2d,2d,[inherited],money));
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            original,2d,2d,[inherited,signed with { Money=money with { Pnr=0d } }],money));
    }

    [Fact]
    public void InheritedDiscountCannotChangeProtectedMoneyOrRates()
    {
        var money=new SqlContractDiscountCommand.DependentMoney(123d,19d,null);
        var initial=new SqlContractDiscountCommand.ActRate(1,false,false,-1,2d) { Money=money };
        var signed=new SqlContractDiscountCommand.ActRate(2,true,false,-1,2d) { Money=money };
        var basis=new SqlContractDiscountCommand.Original(Guid.Empty,1,1,1,"",null,2d,
            [initial,signed],"") { Money=money };
        var expected=initial with { Rate=3d };
        SqlContractDiscountCommand.RequirePersistedRates(basis,3d,3d,[expected,signed],money);
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            basis,3d,3d,[expected with { Money=money with { Smr=124d } },signed],money));
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            basis,3d,3d,[expected,signed with { Rate=3d }],money));
        Assert.Throws<InvalidDataException>(()=>SqlContractDiscountCommand.RequirePersistedRates(
            basis,3d,3d,[expected,signed],money with { Pnr=0d }));

        // A readback is a later coherent snapshot, not the transaction's
        // original financial witness. Keep the own rate targets and owner
        // exact, but do not reject unrelated changes in the newer snapshot.
        var last=initial with { Id=4, Rate=1d };
        var original=basis with { Epoch=Guid.NewGuid(), Acts=[initial,signed,last] };
        var command=SqlContractDiscountCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),
            original,3m,Guid.NewGuid(),Guid.NewGuid());
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(change=>
            new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired)));
        var observed=original with
        {
            Rate=3d, AgreementVersion="peer", FinancialDigest="peer financial update",
            Money=money with { Pnr=0d },
            Acts=[expected,signed with { Money=money with { Smr=124d } },
                signed with { Id=3 },last with { Rate=3d }]
        };
        Assert.True(command.MatchesReadback(observed,receipt));
        Assert.False(command.MatchesReadback(observed with { ObjectId=2 },receipt));
        Assert.False(command.MatchesReadback(observed with { AgreementId=2 },receipt));
        Assert.False(command.MatchesReadback(observed with { BaseId=2 },receipt));
        Assert.False(command.MatchesReadback(observed with { Epoch=Guid.NewGuid() },receipt));
        Assert.False(command.MatchesReadback(observed with { Rate=2d },receipt));
        Assert.False(command.MatchesReadback(observed with { Acts=[expected,signed] },receipt));
        Assert.False(command.MatchesReadback(observed with { Acts=[expected,signed,last] },receipt));
        var unrelated=SqlContractDiscountCommand.CreateOwnedSchema32(Guid.NewGuid().ToString("N"),
            original,3m,Guid.NewGuid(),command.Intent.ClientSessionId);
        var otherReceipt=new SqlWriteReceipt(unrelated.Intent,unrelated.Intent.Changes.Select(change=>
            new SqlWriteAppliedChange(change.Target,change.Expected,change.Desired)));
        Assert.False(command.MatchesReadback(observed,otherReceipt));
    }
}
