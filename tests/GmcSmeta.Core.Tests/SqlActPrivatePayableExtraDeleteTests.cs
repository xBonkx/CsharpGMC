using System.Reflection;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActPrivatePayableExtraDeleteTests
{
    private static SqlActExtraCommand.Original Basis(bool top=false,bool rowsExact=true,string allocation="",bool bySystem=false,
        string mode="sum",double discount=0d,long cents=12345,bool linked=false,long adjustment=0)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var date=new DateTime(2026,12,22);
        var key=top ? "dns" : "";
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v1","C",key,"1",date,date,date,mode,linked ? "dop" : "main",
            linked ? 6L : null,"",linked ? "C" : null,false,Discount:discount,DiscountOverride:true,ManualTotalCents:cents,SectionJson:allocation,SmrBySystem:bySystem,
            SpecialForm:top ? SqlActChargeOriginal.RequireSpecialForm(key,9,key,"{}",20d,rowsExact) : null) {GrossAdjustmentCents=adjustment};
        var h=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(hidden).Single().Invoke([
            scope,4L,SqlActChargeField.Pnr,SqlWriteValue.From(7d),true,new[]{SqlWriteValue.From(5d),SqlWriteValue.From(3d)},
            null,((long?)BitConverter.DoubleToInt64Bits(20d),(bool?)rowsExact)]);
        typeof(SqlActChargeOriginal).GetProperty("NativeRequisites",hidden)!.SetValue(h,new byte[]?[]{null,[],[65,0]});
        var p=new SqlActExtraCommand.Position(7,1,"Доп","шт",3,10.005,true,true,false,true,false,"",false,0,"",false,SystemId:5);
        var line=new SqlActExtraCommand.Line(8,p.Id,3,"",10.005,0);
        var other=p with {Id=11,Order=0,Extra=false,Qty=1,Price=50.985};
        var a=KsFinancialPolicy.Calculate(81m,3m,5m,7m,20m,top,adjustment,discountPercent:(decimal)discount,manualTotalCents:cents);
        var act=new SqlServerActs.ActInfo(4,"1",date,date,date,false,2,a.Gross,ContractId:2,Ks3Net:a.Ks3Net,
            Vat:a.Vat,Materials:a.Materials,Smr:3m,Transport:5m,Pnr:7m,VatRate:20m,VatOnTop:top,
            GrossAdjustmentCents:adjustment,RowsExact:rowsExact,DiscountPercent:(decimal)discount,DiscountOverride:true,ManualTotalCents:cents,SectionAmountsJson:allocation,SmrBySystem:bySystem);
        return new(h,5,"system",3,5,[p,other],[line,line with {Id=12,PositionId=11,Qty=1,Price=50.985,WorkPrice=mode=="pos" ? 3d : 0d}],[],
            LinkedDeletionTarget:7,ProtectedDeletion:new(0,"empty"))
        {
            AllowDeletionFinancialMetadata=true,PayableAct=act,PayableTag=new(2,key,top ? 9L : null,top ? key : null,top ? "{}" : null,false),
            SpecialRequisites=top ? new(SqlWriteValue.From(null),SqlWriteValue.From(""),SqlWriteValue.From("A")) : null,
        };
    }

    private static SqlActExtraCommand Delete(SqlActExtraCommand.Original o)=>
        SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),o,7,Guid.NewGuid(),Guid.NewGuid());

    private static SqlServerKsContractScope.Scope LegalScope(SqlActExtraCommand.Original o,
        SqlServerActs.ActInfo? peer=null)
    {
        var own=o.PayableAct! with {SourceName="ДС"};
        var documents=new SqlServerKsContractScope.Document[]{new(6,1,"main","C","",null,"",20m,""),
            new(2,1,"dop","C","",6,o.Header.Identity.Form,20m,"")};
        return new(2,"C",documents,peer is null ? [own] : [peer,own]) {LegalAgreementId=3,
            Storage=new(null,null,null)};
    }

    private static SqlActExtraCommand.PayableLegalProof Legal(SqlServerKsContractScope.Scope scope,string peer="native-peer") =>
        new(scope,new("headers","",peer,""),4);

    [Theory]
    [InlineData("sum",12345L)]
    [InlineData("percent",12345L)]
    [InlineData("systems",12345L)]
    [InlineData("pos",12345L)]
    [InlineData("percent",-1L)]
    [InlineData("systems",-1L)]
    [InlineData("pos",-1L)]
    public void LinkedDraftDeletionUsesExistingNativeAmountsForAllModes(string mode,long cents)
    {
        var json=mode=="pos" ? "{\"transport\":{\"5\":2.25}}" : "{\"smr\":{\"5\":3},\"transport\":{\"5\":2.25}}";
        var o=Basis(allocation:json,bySystem:true,mode:mode,discount:12.5d,cents:cents,linked:true);
        var lines=o.Lines.Select(l=>l.PositionId==7 ? l with {Formula="@11*3"} : l).ToList().AsReadOnly();
        var graph=lines.ToDictionary(l=>l.PositionId,l=>(l.Formula,Money.FromDouble(l.Qty)));
        var calculated=ActQuantityFormulas.Calculate(graph,graph.ToDictionary(x=>x.Key,x=>(x.Value.Item2,x.Value.Formula)),new HashSet<long>{11});
        o=o with {Lines=lines,HasLinkedExtras=true,PayableFormulas=SqlActExtraCommand.PayableFormulaProof.FromCalculated(lines,calculated),
            AllocationSystems=new HashSet<long>{5},AllocationOwners=mode=="pos" ? [new(7,5,0),new(11,5,0)] : null};
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o,7)); // linked owner alone is not financial authority
        var scope=LegalScope(o); var legal=Legal(scope); o=o with {PayableLegal=legal};
        var command=Delete(Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value);
        var amounts=KsFinancialPolicy.Calculate(50.99m,3m,5m,7m,20m,false,discountPercent:12.5m,manualTotalCents:cents);
        Assert.Equal(amounts,command.PayableAfter);
        Assert.False(command.SupportsStructuralHistory);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="section_amounts_json" && e.Expected.MatchesNative(json));
        Assert.True(command.PrepareScope(command.Intent).TryGetMode(new(SqlWriteEntity.Agreement,3,SqlWriteScopeRole.Aggregate),out var aggregate));
        Assert.Equal(SqlWriteLockMode.Exclusive,aggregate);
        var saved=scope.Acts[0] with {Lines=1,Materials=amounts.Materials,Vat=amounts.Vat,Ks3Net=amounts.Ks3Net,Total=amounts.Gross};
        var after=scope with {Acts=[saved]};
        Assert.True(legal.MatchesAfter(Legal(after),o.PayableAct!,amounts));
        Assert.False(legal.MatchesAfter(Legal(after,"changed native peer"),o.PayableAct!,amounts));
        Assert.False(legal.MatchesAfter(Legal(after with {Acts=[saved with {Materials=saved.Materials+0.01m}]}),o.PayableAct!,amounts));
        if(mode=="pos") Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {AllocationOwners=null},7));
    }

    [Theory]
    [InlineData("sum",12345L,true,false,false)]
    [InlineData("percent",12345L,false,true,false)]
    [InlineData("systems",-1L,true,true,false)]
    [InlineData("pos",-1L,true,true,false)]
    [InlineData("pos",12345L,true,true,true)]
    public void RetainedGroupUsesSameLegalFinancialAndPhysicalPostimage(string mode,long cents,bool shared,bool protectedLink,bool savedZero)
    {
        var json=mode=="pos" ? "{\"transport\":{\"5\":2.25}}" :
            "{\"smr\":{\"5\":3},\"transport\":{\"5\":2.25}}";
        var o=Basis(allocation:json,bySystem:true,mode:mode,cents:cents,linked:true);
        var ownQty=savedZero ? 0d : 3d;
        var remaining=shared ? 2d : 0d;
        var target=o.Positions[0] with {Qty=ownQty+remaining,RemainingQty=remaining,Shared=shared,
            CanonicalNew=false,Unsafe=protectedLink,RetainOnDelete=protectedLink};
        var own=o.Lines[0] with {Qty=ownQty,Formula=savedZero ? "@11*0" : "@11*3"};
        var other=o.Positions[1];
        var extra=o.Positions[0] with {Id=13,Order=2,Qty=1,Price=12};
        var extraLine=new SqlActExtraCommand.Line(14,13,1,"",12,0);
        var before=KsFinancialPolicy.Calculate(savedZero ? 62.99m : 93m,3,5,7,20,false,manualTotalCents:cents);
        var act=o.PayableAct! with {Lines=3,Materials=before.Materials,Total=before.Gross,Vat=before.Vat,Ks3Net=before.Ks3Net};
        var lines=new[]{own,o.Lines[1],extraLine}.ToList().AsReadOnly();
        var graph=lines.ToDictionary(l=>l.PositionId,l=>(l.Formula,Money.FromDouble(l.Qty)));
        var calculated=ActQuantityFormulas.Calculate(graph,graph.ToDictionary(x=>x.Key,x=>(x.Value.Item2,x.Value.Formula)),new HashSet<long>{11});
        var peerAct=act with {Id=41,Number="2",Signed=true,Date=act.Date.AddDays(-1)};
        o=o with {Positions=[target,other,extra],Lines=lines,
            PeerLines=shared ? [new(41,2,true,own with {Id=18,Qty=remaining,Formula="@11*2"})] : [],
            ProtectedDeletion=new(protectedLink ? 1 : 0,"native-protected"),PayableAct=act,
            PrivatePayableOwners=new Dictionary<long,long>{{7,5},{13,5}},AllocationSystems=new HashSet<long>{5},
            AllocationOwners=mode=="pos" ? [new(7,5,0),new(11,5,0),new(13,5,0)] : null,
            HasLinkedExtras=true,PayableFormulas=SqlActExtraCommand.PayableFormulaProof.FromCalculated(lines,calculated)};
        var scope=LegalScope(o,shared ? peerAct : null);
        var legal=Legal(scope); o=o with {PayableLegal=legal};
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        var cmd=Delete(admitted[7]);
        var amount=KsFinancialPolicy.Calculate(62.99m,3,5,7,20,false,manualTotalCents:cents);
        Assert.Equal(amount,cmd.PayableAfter);
        Assert.False(cmd.SupportsStructuralHistory);
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,7,"qty") &&
            c.Expected.MatchesNative(target.Qty) && c.Desired.MatchesNative(remaining));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,8,"extra_exists"));
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,7,"extra_exists"));
        SqlServerActs.ActSheetRow Row(long id,string num)
        {
            var p=o.Positions.Single(p=>p.Id==id); var l=o.Lines.Single(l=>l.PositionId==id);
            return new(id,p.SystemId,num,p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,p.Extra,"",l.Id,(decimal)l.Qty,l.Formula,
                (decimal)l.Price,(decimal)l.WorkPrice,(decimal)p.RemainingQty,0,false)
                {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),BitConverter.DoubleToInt64Bits(l.WorkPrice))};
        }
        var sheet=new SqlServerActs.ActSheetData([new(5,"Раздел",false,0)],
            [Row(11,"2"),Row(7,"2.1"),Row(13,"2.2")],new Dictionary<long,string>(),new Dictionary<long,string>(),false,"") {NativeOwner=(2,4)};
        var after=cmd.PrivatePayableSheetAfter(sheet);
        var retained=after.Positions.Single(p=>p.PositionId==7);
        Assert.Null(retained.LineId);
        Assert.Null(retained.NativeLineBits);
        Assert.Equal("",retained.NumText);
        Assert.Equal(0m,retained.LineQty);
        Assert.Equal((decimal)remaining,retained.QtyByKp);
        Assert.Equal((decimal)remaining,retained.ClosedByOthers);
        Assert.Equal("2.1",after.Positions.Single(p=>p.PositionId==13).NumText);
        var saved=scope.Acts.Single(a=>a.Id==4) with {Lines=2,Materials=amount.Materials,Vat=amount.Vat,Ks3Net=amount.Ks3Net,Total=amount.Gross};
        Assert.True(legal.MatchesAfter(Legal(scope with {Acts=scope.Acts.Select(a=>a.Id==4 ? saved : a).ToArray()}),act,amount));
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {PayableLegal=null},[7,13],default));
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {Positions=[target with {Qty=target.Qty+1},other,extra]},[7,13],default));
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {PayableFormulas=null},[7,13],default));
        if(protectedLink)
            Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {ProtectedDeletion=new(0,"missing")},[7,13],default));
    }

    [Fact]
    public void AdjustedSpecialAnnexKeepsGrossAdjustmentAndNativeChargeWitness()
    {
        var o=Basis(top:true,allocation:"{\"transport\":{\"5\":2.25}}",cents:-1,linked:true,adjustment:125);
        o=o with {AllocationSystems=new HashSet<long>{5},PayableLegal=Legal(LegalScope(o))};
        var command=Delete(Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value);
        Assert.Equal(KsFinancialPolicy.Calculate(50.99m,3m,5m,7m,20m,true,125),command.PayableAfter);
        Assert.Equal(125L,command.ReceiptGrossAdjustmentCents);
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="gross_adjustment_cents" && e.Expected.MatchesNative(125L));
    }

    [Fact]
    public void PrivateDeletionCannotChangeSignedGroupOrLaterSignedHistory()
    {
        var o=Basis(top:true,linked:true);
        var peer=o.PayableAct! with {Id=41,ContractId=6,Signed=true,Number="2",Date=o.PayableAct.Date.AddDays(-1)};
        var scope=LegalScope(o,peer);
        Assert.NotNull(SqlActExtraCommand.PrivatePayableAfter(o with {PayableLegal=Legal(scope)},7));
        // Both actual selected/KС-3 and following signed cumulative history are protected.
        var mixed=scope with {Acts=[peer with {Number="1",Date=o.PayableAct.Date},scope.Acts[1]]};
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {PayableLegal=Legal(mixed)},7));
        var later=scope with {Acts=[peer with {Date=o.PayableAct.Date.AddDays(1)},scope.Acts[1]]};
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {PayableLegal=Legal(later)},7));
        // A VAT-included manual total with unchanged gross/net/VAT keeps later history identical.
        var included=Basis(linked:true);
        var includedScope=LegalScope(included,peer with {Date=included.PayableAct!.Date.AddDays(1)});
        Assert.NotNull(SqlActExtraCommand.PrivatePayableAfter(included with {PayableLegal=Legal(includedScope)},7));
    }

    [Theory]
    [InlineData(false,@"{""smr"":{},""transport"":{""5"":2.25,""0"":1}}")]
    [InlineData(true,@"{""smr"":{""5"":1.01,""0"":0.99},""transport"":{""5"":2.25}}")]
    [InlineData(true,@"{""smr"":{},""transport"":{}}")]
    public void LinkedManualDeletionPreservesExplicitSharesAndUnallocatedRemainder(bool bySystem,string json)
    {
        var o=Basis(allocation:json,bySystem:bySystem);
        var l=o.Lines[0] with {Formula="@11*3"};
        var lines=new[]{l,o.Lines[1]}.ToList().AsReadOnly();
        var graph=lines.ToDictionary(x=>x.PositionId,x=>(x.Formula,Money.FromDouble(x.Qty)));
        var calculated=ActQuantityFormulas.Calculate(graph,graph.ToDictionary(x=>x.Key,x=>(x.Value.Item2,x.Value.Formula)),
            new HashSet<long>{11});
        var proof=SqlActExtraCommand.PayableFormulaProof.FromCalculated(lines,calculated);
        Assert.NotNull(proof);
        o=o with {Lines=lines,PayableFormulas=proof,HasLinkedExtras=true,AllocationSystems=new HashSet<long>{5}};
        var admitted=Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value;
        var cmd=Delete(admitted);
        Assert.Equal(123.45m,cmd.PayableAfter!.Gross);
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal("extra_exists",c.Target.Field));
        Assert.False(cmd.SupportsStructuralHistory);
        Assert.False(SqlActExtraCommand.CanDeleteSavedManualEmpty(o,7));
        Assert.Contains(cmd.Intent.Expectations,e=>e.Target.Field=="section_amounts_json" && e.Expected.MatchesNative(json));
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {AllocationSystems=null},7));
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {PayableAct=o.PayableAct! with {SectionAmountsJson="{}"}},7));
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {PayableFormulas=null},7));
        var stale=new[]{l with {Qty=Math.BitIncrement(l.Qty)},lines[1]};
        Assert.Null(SqlActExtraCommand.PayableFormulaProof.FromCalculated(stale,calculated));
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {Lines=stale},7));
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {ProtectedDeletion=new(1,"procurement")},7));
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {PayableAct=o.PayableAct! with {Signed=true}},[7],default));
    }

    [Fact]
    public void SurvivorReferencesAnOrdinaryRootNotTheRemovedPrivatePosition()
    {
        var o=Basis();
        var source=o.Lines[1] with {PositionId=17,Id=18,Price=0};
        var lines=new[]{o.Lines[0],o.Lines[1] with {Formula="@17*2-1"},source}.ToList().AsReadOnly();
        var all=lines.ToDictionary(x=>x.PositionId,x=>(x.Formula,Money.FromDouble(x.Qty)));
        var graph=ActQuantityFormulas.Calculate(all,all.ToDictionary(x=>x.Key,x=>(x.Value.Item2,x.Value.Formula)),new HashSet<long>{11,17});
        o=o with {Lines=lines,Positions=[..o.Positions,o.Positions[1] with {Id=17,Order=2,Price=0}],
            PayableAct=o.PayableAct! with {Lines=3},PayableFormulas=SqlActExtraCommand.PayableFormulaProof.FromCalculated(lines,graph)};
        var command=Delete(Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value);
        Assert.All(command.Intent.Changes,c=>Assert.DoesNotContain(c.Target.Id,new long[]{11,12,17,18}));
        Assert.Equal(50.99m,command.PayableAfter!.Materials);
        Assert.Throws<InvalidOperationException>(()=>ActQuantityFormulas.Calculate(all,
            new Dictionary<long,(decimal,string)>{{11,(1m,"@7+1")}},new HashSet<long>{11,17}));
    }

    [Fact]
    public void AutomaticSharesAgreeBeforeAndAfterOrRejectACentAssignedToAnotherSection()
    {
        var o=Basis(bySystem:true);
        var systems=new HashSet<long>{5,6};
        SqlActExtraCommand.AllocationOwner[] owners=[new(7,5,0),new(11,5,0)];
        o=o with {AllocationSystems=systems,AllocationOwners=owners};
        var cmd=Delete(Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value);
        Assert.Equal(123.45m,cmd.PayableAfter!.Gross);
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal("extra_exists",c.Target.Field));
        var lines=new[]{o.Lines[0] with {Price=1,Qty=1},o.Lines[1] with {Price=1,Qty=1}};
        var act=o.PayableAct! with {Smr=0.01m};
        // Print order 6 then 5, budget order by act_line id 5 then 6.
        // On two equal rows they would place the last kopeck in different sections.
        SqlActExtraCommand.AllocationOwner[] reversed=[new(7,5,1),new(11,6,0)];
        Assert.False(SqlActExtraCommand.AgreeOnAutomaticShares(lines,reversed,systems,act,null));
        Assert.True(SqlActExtraCommand.AgreeOnAutomaticShares(lines,reversed,systems,act,7));
        Assert.False(SqlActExtraCommand.AgreeOnAutomaticShares(lines,reversed,new HashSet<long>{5},act,7));
        Assert.False(SqlActExtraCommand.AgreeOnAutomaticShares(lines,reversed.Reverse().ToArray(),systems,act,null));
        // A disagreement may arise only AFTER removing the zero-valued third system.
        var three=new[]{lines[0],lines[1],lines[1] with {Id=20,PositionId=18,Price=0}};
        SqlActExtraCommand.AllocationOwner[] threeOwners=[..reversed,new(18,9,2)];
        Assert.True(SqlActExtraCommand.AgreeOnAutomaticShares(three,threeOwners,new HashSet<long>{5,6,9},act,null));
        Assert.False(SqlActExtraCommand.AgreeOnAutomaticShares(three,threeOwners,new HashSet<long>{5,6,9},act,18));
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {AllocationOwners=null},7));
    }

    [Theory]
    [InlineData(true,@"{""smr"":{""5"":1,""5"":2}}")]
    [InlineData(true,@"{""smr"":{""005"":1}}")]
    [InlineData(true,@"{""delivery"":{""5"":1}}")]
    [InlineData(true,@"{""smr"":{""88"":1}}")]
    [InlineData(true,@"{""smr"":{""5"":3.01}}")]
    [InlineData(false,@"{""smr"":{""5"":1}}")]
    [InlineData(false,@"{""transport"":{""5"":0.001}}")]
    public void UnknownOrInconsistentSectionChargesNeverAuthorizeDeletion(bool bySystem,string json)
    {
        var o=Basis(allocation:json,bySystem:bySystem) with {AllocationSystems=new HashSet<long>{5}};
        Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o,7));
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(o));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void CompleteNativeLinesUseCanonicalVatAndKeepManualPayable(bool top,bool unpriced)
    {
        var o=Basis(top);
        var after=KsFinancialPolicy.Calculate(50.99m,3m,5m,7m,20m,top,manualTotalCents:12345);
        if(unpriced)
        {
            o=o with {Positions=[o.Positions[0] with {Price=0d},o.Positions[1]],
                Lines=[o.Lines[0] with {Price=0d},o.Lines[1]],
                PayableAct=o.PayableAct! with {Materials=after.Materials,Vat=after.Vat,Ks3Net=after.Ks3Net,Total=after.Gross}};
            Assert.True(SqlActExtraCommand.IsPrivateRemovalPrice(0d));
            var negativeZero=BitConverter.Int64BitsToDouble(long.MinValue);
            Assert.False(SqlActExtraCommand.IsPrivateRemovalPrice(negativeZero));
            Assert.False(SqlActExtraCommand.IsPrivateRemovalPrice(-1d));
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {Lines=[o.Lines[0] with {Price=negativeZero},o.Lines[1]]},7));
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {ProtectedDeletion=new(1,"procurement")},7));
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {PeerLines=[new(77,2,false,o.Lines[0] with {Id=99})]},7));
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(o with {PayableAct=o.PayableAct! with {Materials=50.98m}},7));
        }
        var act=o.PayableAct!;
        Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default));
        var command=Delete(o);
        Assert.Equal(after,command.PayableAfter);
        Assert.Equal(123.45m,after.Gross);
        Assert.Equal(top ? 13.20m : 20.58m,after.Vat);
        Assert.False(command.SupportsStructuralHistory);
        Assert.False(SqlActExtraCommand.CanDeleteSavedManualEmpty(o,7));
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.All(command.Intent.Changes,c=>Assert.Equal("extra_exists",c.Target.Field));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="manual_total_cents" && e.Expected.MatchesNative(12345L));
        var displayed=act with {Lines=1,Materials=after.Materials,Vat=after.Vat,Ks3Net=after.Ks3Net};
        Assert.True(command.MatchesPayableAfter(displayed));
        Assert.False(command.MatchesPayableAfter(displayed with {Materials=51m}));
        Assert.Equal(after,KsQuantityPreview.PendingTotals(act,SqlWriteExecutor.Prepare(command.Intent,command)));
    }

    [Theory]
    [InlineData(false,false,false,false)]
    [InlineData(true,false,false,false)]
    [InlineData(false,true,false,false)]
    [InlineData(true,true,false,false)]
    [InlineData(false,true,true,false)]
    [InlineData(true,true,true,false)]
    [InlineData(false,false,false,true)]
    [InlineData(true,false,false,true)]
    [InlineData(false,true,false,true)]
    [InlineData(true,true,false,true)]
    [InlineData(false,true,true,true)]
    [InlineData(true,false,true,true)]
    public void PrivateDeletionPreservesExactIndependentSurvivorFormulaAndManualGross(bool top,bool unpriced,bool empty,bool selectedFormula)
    {
        var o=Basis(top);
        var selected=o.Positions[0] with {Qty=empty?0d:3d,Price=unpriced?0d:10.005d};
        var selectedLine=o.Lines[0] with {Qty=selected.Qty,Price=selected.Price,
            Formula=selectedFormula ? (empty?"=1-1":"=6/2") : ""};
        var survivor=o.Lines[1] with {Formula="=1/2+1/2"};
        var expected=KsFinancialPolicy.Calculate(50.99m,3,5,7,20,top,manualTotalCents:12345);
        var before=unpriced||empty?expected:KsFinancialPolicy.Calculate(81m,3,5,7,20,top,manualTotalCents:12345);
        o=o with {Positions=[selected,o.Positions[1]],Lines=[selectedLine,survivor],
            PayableAct=o.PayableAct! with {Materials=before.Materials,Total=before.Gross,Vat=before.Vat,Ks3Net=before.Ks3Net}};
        Assert.True(SqlActExtraCommand.IsUnchangedIndependentPayableFormula(survivor.Formula,survivor.Qty));
        Assert.True(SqlActExtraCommand.IsUnchangedIndependentPayableFormula(selectedLine.Formula,selectedLine.Qty));
        Assert.False(SqlActExtraCommand.CanDeleteSavedManualEmpty(o,7)); // the older partial-money route remains closed
        var admitted=Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value;
        var cmd=Delete(admitted);
        Assert.Equal(expected,cmd.PayableAfter);
        Assert.False(cmd.SupportsStructuralHistory);
        Assert.Equal(2,cmd.Intent.Changes.Count);
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal("extra_exists",c.Target.Field));
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Id==survivor.Id || c.Target.Field=="qty_formula");
        Assert.True(cmd.MatchesPayableAfter(o.PayableAct! with {Lines=1,Materials=expected.Materials,Vat=expected.Vat,Ks3Net=expected.Ks3Net}));
        SqlServerActs.ActSheetRow Row(SqlActExtraCommand.Position p,SqlActExtraCommand.Line l,string num) =>
            new(p.Id,p.SystemId,num,p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,p.Extra,"",l.Id,(decimal)l.Qty,l.Formula,
                (decimal)l.Price,0,0,0,false)
            {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0)};
        var survivorRow=Row(o.Positions[1],survivor,"2");
        var sheet=new SqlServerActs.ActSheetData([new(5,"Раздел",false,0)],
            [survivorRow,Row(selected,selectedLine,"2.1")],new Dictionary<long,string>(),new Dictionary<long,string>(),
            false,top?"dns":"") {NativeOwner=(2,4)};
        Assert.Equal(survivorRow,Assert.Single(cmd.PrivatePayableSheetAfter(sheet).Positions));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {
            Positions=[survivorRow with {LineFormula="=1"},sheet.Positions[1]]}));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {
            Positions=[survivorRow,sheet.Positions[1] with {LineFormula=selectedLine.Formula+" "}]}));
        foreach(var changed in new[]{
            o with {Lines=[selectedLine,survivor with {Formula="=2"}]},
            o with {Lines=[selectedLine,survivor with {Formula="@7"}]},
            o with {Lines=[selectedLine,survivor with {Formula="=1 "}]},
            o with {Lines=[selectedLine with {Formula=empty?"=1":"=4"},survivor]}, // stale selected expression
            o with {Lines=[selectedLine with {Formula="@11"},survivor]},
            o with {RemainingFormulaValuesExact=false},o with {HasLinkedExtras=true},
            o with {ProtectedDeletion=new(1,"procurement")},o with {PeerLines=[new(77,2,false,selectedLine with {Id=98})]}})
        {
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed,7));
            Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(changed,[7],default));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MultipleSectionsKeepTheNativeArithmeticOfTheSurvivingOrdinaryLine(bool selectedFormula)
    {
        var o=Basis();
        var zero=o.Positions[0] with {Price=0d};
        var second=zero with {Id=13,SystemId=6,Order=2,Qty=1,Price=12};
        var ordinary=o.Lines[1] with {Formula="=1"};
        var total=KsFinancialPolicy.Calculate(62.99m,3,5,7,20,false,manualTotalCents:12345);
        o=o with {Positions=[zero,o.Positions[1],second],Lines=[o.Lines[0] with {Price=0d,Formula=selectedFormula?"=6/2":""},ordinary,new(14,13,1,selectedFormula?"=2/2":"",12,0)],
            PayableAct=o.PayableAct! with {Lines=3,Materials=total.Materials,Total=total.Gross,Ks3Net=total.Ks3Net,Vat=total.Vat},
            PrivatePayableOwners=new Dictionary<long,long>{{7,5},{13,6}},PayableSystems=new HashSet<long>{5,6}};
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        var cmd=Delete(admitted[7]);
        Assert.Equal(total,cmd.PayableAfter);
        Assert.DoesNotContain(cmd.Intent.Changes,c=>c.Target.Id==13 || c.Target.Id==14 || c.Target.Id==ordinary.Id);
        // Any dependent or stale formula on a survivor must block the whole batch of candidates.
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {Lines=[o.Lines[0],ordinary with {Formula="@7"},o.Lines[2]]},[7,13],default));
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {Lines=[o.Lines[0],ordinary with {Formula="=2"},o.Lines[2]]},[7,13],default));
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {Lines=[o.Lines[0],ordinary,o.Lines[2] with {Formula="=2"}]},[7,13],default));
    }

    [Theory]
    [InlineData(7L,false,false,false,false)]
    [InlineData(13L,true,true,false,false)]
    [InlineData(7L,true,true,false,false)]
    [InlineData(7L,false,false,true,false)]
    [InlineData(7L,true,true,true,false)]
    [InlineData(13L,true,false,true,false)]
    [InlineData(7L,false,false,false,true)]
    [InlineData(13L,true,true,false,true)]
    public void MultiplePrivateExtrasDeleteOnlyChosenIdentityAndRenumberSurvivor(long chosen,bool top,bool manualNumbers,bool multi,bool nested)
    {
        var o=Basis(top);
        var added=o.Positions[0] with {Id=13,Order=2,Qty=1,Price=12,SystemId=multi ? 6 : 5};
        var extraLine=new SqlActExtraCommand.Line(14,13,1,"",12,0);
        var before=KsFinancialPolicy.Calculate(93m,3,5,7,20,top,manualTotalCents:12345);
        var act=o.PayableAct! with { Lines=3,Materials=before.Materials,Total=before.Gross,Vat=before.Vat,Ks3Net=before.Ks3Net };
        o=o with {Positions=[..o.Positions,added],Lines=[..o.Lines,extraLine],PayableAct=act,
            PrivatePayableOwners=new Dictionary<long,long>{{7,5},{13,added.SystemId}},
            PayableSystems=nested ? new HashSet<long>{4,5} : multi ? new HashSet<long>{5,6} : null,
            PayablePositionSystems=nested ? new HashSet<long>{5} : null,
            // Child label is "Родитель › Без системы": its raw reserved name,
            // not that display label, must be used for automatic numbering.
            PayableHierarchy=nested ? [(4L,"Родитель",0L),(5L,"Без системы",4L)] : null};
        Assert.Null(o.ForPrivatePayable(11));
        Assert.Null((o with {ProtectedDeletion=new(1,"peer")}).ForPrivatePayable(13));
        Assert.Null((o with {PrivatePayableOwners=null}).ForPrivatePayable(13));
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        var target=admitted[chosen];
        Assert.Equal(chosen==13 ? added.SystemId : 5,target.SystemId);
        var cmd=SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),target,chosen,Guid.NewGuid(),Guid.NewGuid());
        var left=chosen==7 ? 13 : 7;
        var line=o.Lines.Single(l=>l.PositionId==chosen);
        Assert.Equal(KsFinancialPolicy.Calculate(chosen==7 ? 62.99m : 81m,3,5,7,20,top,manualTotalCents:12345),cmd.PayableAfter);
        Assert.False(cmd.SupportsStructuralHistory);
        Assert.Equal(2,cmd.Intent.Changes.Count);
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,chosen,"extra_exists"));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,line.Id,"extra_exists"));
        var anchor=manualNumbers ? "КП-4" : "2";
        SqlServerActs.ActSheetRow Row(long id,string num)
        {
            var p=o.Positions.Single(p=>p.Id==id); var l=o.Lines.Single(l=>l.PositionId==id);
            return new(id,p.SystemId,num,p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,p.Extra,"",l.Id,(decimal)l.Qty,"",
                (decimal)l.Price,0,0,0,false) {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0)};
        }
        var sheet=new SqlServerActs.ActSheetData(nested ? SqlServerActs.ProjectActSystems(o.PayableHierarchy!) :
            multi ? [new(5,"Раздел",false,0),new(6,"Второй",false,0)] : [new(5,"Раздел",false,0)],
            [Row(11,anchor),Row(7,anchor+".1"),Row(13,anchor+".2")],new Dictionary<long,string>(),new Dictionary<long,string>(),
            manualNumbers,top ? "dns" : "") {NativeOwner=(2,4)};
        var projected=cmd.PrivatePayableSheetAfter(sheet);
        Assert.Equal(new long[]{11,left},projected.Positions.Select(p=>p.PositionId));
        Assert.Equal(anchor+".1",projected.Positions[1].NumText);
        Assert.Equal(o.Lines.Single(l=>l.PositionId==left).Id,projected.Positions[1].LineId);
        Assert.Equal(anchor+".2",sheet.Positions[2].NumText);
        var sections=KsActSheetProjection.Sections(projected,null,false,false);
        Assert.Equal(chosen==7 ? 62.98m : 81m,sections.Sum(s=>s.Amount)); // sections round visible rows; act uses native exact total
        if(multi)
        {
            Assert.Equal(chosen==7 ? 50.98m : 81m,sections.Single(s=>s.SystemId==5).Amount);
            if(chosen==7) Assert.Equal(12m,sections.Single(s=>s.SystemId==6).Amount);
            else Assert.DoesNotContain(sections,s=>s.SystemId==6);
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {
                Systems=[sheet.Systems[0],sheet.Systems[1] with {ParentId=5,IsSub=true}]}));
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {
                Positions=[sheet.Positions[0],sheet.Positions[1],sheet.Positions[2] with {SystemId=5}]}));
        }
        if(nested)
        {
            Assert.Equal(new long[]{4,5},sections.Select(s=>s.SystemId));
            Assert.True(cmd.PrepareScope(cmd.Intent).TryGetMode(new(SqlWriteEntity.Contract,2,SqlWriteScopeRole.Structure),out var structure));
            Assert.Equal(SqlWriteLockMode.Exclusive,structure);
            Assert.True(cmd.PrepareScope(cmd.Intent).TryGetMode(new(SqlWriteEntity.Contract,2,SqlWriteScopeRole.Membership),out var membership));
            Assert.Equal(SqlWriteLockMode.Exclusive,membership);
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {Systems=sheet.Systems.Reverse().ToArray()}));
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {Positions=sheet.Positions.Reverse().ToArray()}));
            Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {
                Systems=[sheet.Systems[0],sheet.Systems[1] with {ParentId=0,IsSub=false}]}));
            foreach(var bad in new[]{o with {PayableHierarchy=[(4L,"Родитель",0L),(5L,"Без системы",9L)]},
                o with {PayableHierarchy=o.PayableHierarchy!.Reverse().ToArray()},
                o with {PayableHierarchy=[(4L,"Родитель",0L),(5L,"Без системы",4L),(6L,"Лишний",5L)]},
                o with {PayableSystems=new HashSet<long>{4,5,6}},
                o with {PayableHierarchy=[(4L,"Родитель",0L),(5L,"Без системы",0L)]},
                o with {PrivatePayableOwners=new Dictionary<long,long>{{7,5},{13,4}}}})
                Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(bad,[7,13],default));
        }
        Assert.True(cmd.MatchesPayableAfter(act with {Lines=2,Materials=cmd.PayableAfter!.Materials,
            Vat=cmd.PayableAfter.Vat,Ks3Net=cmd.PayableAfter.Ks3Net}));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {NativeOwner=(2,99)}));
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {
            Positions=[sheet.Positions[0],sheet.Positions[1],sheet.Positions[2] with {NativeLineBits=(0,0,0)}]}));
    }

    [Theory]
    [InlineData(7L,false,false)]
    [InlineData(13L,true,false)]
    [InlineData(7L,true,true)]
    [InlineData(13L,false,true)]
    public void DirectChildrenShareOneNativeWitnessAndOnlyTheChosenSectionSurvivesUnchanged(long selected,bool top,bool differentRoots)
    {
        var o=Basis(top);
        var second=o.Positions[0] with {Id=13,SystemId=6,Order=2,Qty=1,Price=12};
        // This ordinary root has no line in this act but remains in the displayed subsection.
        var ordinary=second with {Id=21,Extra=false,Order=0,Qty=9};
        IReadOnlyList<(long Id,string Name,long Parent)> tree=differentRoots
            ? [(4L,"А",0L),(5L,"Без системы",4L),(8L,"Б",0L),(6L,"Подраздел",8L)]
            : [(4L,"А",0L),(5L,"Без системы",4L),(6L,"Подраздел",4L)];
        var total=KsFinancialPolicy.Calculate(93m,3,5,7,20,top,manualTotalCents:12345);
        var act=o.PayableAct! with {Lines=3,Materials=total.Materials,Vat=total.Vat,Ks3Net=total.Ks3Net,Total=total.Gross};
        o=o with {Positions=[..o.Positions,second,ordinary],Lines=[..o.Lines,new(14,13,1,"",12,0)],PayableAct=act,
            PrivatePayableOwners=new Dictionary<long,long>{{7,5},{13,6}},PayableHierarchy=tree,
            PayableSystems=tree.Select(s=>s.Id).ToHashSet(),PayablePositionSystems=new HashSet<long>{5,6}};
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        var cmd=SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),admitted[selected],selected,Guid.NewGuid(),Guid.NewGuid());
        var left=selected==7 ? 13 : 7;
        Assert.Equal(2,cmd.Intent.Changes.Count);
        Assert.False(cmd.SupportsStructuralHistory);
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,selected,"extra_exists"));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,selected==7 ? 8L : 14L,"extra_exists"));
        var after=KsFinancialPolicy.Calculate(selected==7 ? 62.99m : 81m,3,5,7,20,top,manualTotalCents:12345);
        Assert.Equal(after,cmd.PayableAfter);
        Assert.True(cmd.MatchesPayableAfter(act with {Lines=2,Materials=after.Materials,Vat=after.Vat,Ks3Net=after.Ks3Net}));
        SqlServerActs.ActSheetRow Row(long id,string num)
        {
            var p=o.Positions.Single(p=>p.Id==id); var l=o.Lines.SingleOrDefault(l=>l.PositionId==id);
            return new(id,p.SystemId,num,p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,p.Extra,"",l?.Id,
                (decimal)(l?.Qty??0d),"",(decimal)(l?.Price??0d),0,0,0,false)
                {NativeLineBits=l is null ? null : (BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0L)};
        }
        var anchor=differentRoots ? "5" : "4";
        var sheet=new SqlServerActs.ActSheetData(SqlServerActs.ProjectActSystems(tree),
            [Row(11,"2"),Row(7,"2.1"),Row(21,anchor),Row(13,anchor+".1")],
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,top ? "dns" : "") {NativeOwner=(2,4)};
        var projected=cmd.PrivatePayableSheetAfter(sheet);
        Assert.Equal(tree.Select(s=>s.Id),KsActSheetProjection.Sections(projected,null,false,false).Select(s=>s.SystemId));
        Assert.Equal(selected==7 ? anchor+".1" : "2.1",projected.Positions.Single(p=>p.PositionId==left).NumText);
        Assert.DoesNotContain(projected.Positions,p=>p.PositionId==selected);
        Assert.Equal(projected.Positions.Count,sheet.Positions.Count-1);
        // A proven last row in the second child can disappear together with
        // its ancestor header if that root has no other visible descendants.
        // The native system rows themselves are not deleted.
        var lastChild=o with {Positions=o.Positions.Where(p=>p.Id!=21).ToArray()};
        var lastAdmitted=SqlActExtraCommand.AdmitPrivatePayables(lastChild,[7,13],default);
        Assert.Equal(2,lastAdmitted.Count);
        var lastDelete=SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),lastAdmitted[13],13,Guid.NewGuid(),Guid.NewGuid());
        var lastSheet=sheet with {Positions=sheet.Positions.Where(p=>p.PositionId!=21).ToArray()};
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(lastSheet)); // not the old native membership
        var lastProjected=lastDelete.PrivatePayableSheetAfter(lastSheet);
        Assert.Equal(new long[]{4,5},KsActSheetProjection.Sections(lastProjected,null,false,false).Select(s=>s.SystemId));
        Assert.Equal(tree.Select(s=>s.Id),lastProjected.Systems.Select(s=>s.SystemId));
        Assert.Equal("2.1",lastProjected.Positions.Single(p=>p.PositionId==7).NumText);
        Assert.Equal(new long[]{11,7},lastProjected.Positions.Select(p=>p.PositionId));
        foreach(var bad in new[]{o with {PayablePositionSystems=new HashSet<long>{5}},
            o with {PayablePositionSystems=new HashSet<long>{4,5,6}},o with {PayableHierarchy=tree.Reverse().ToArray()},
            o with {PeerLines=[new(77,2,false,o.Lines[0] with {Id=99})]},
            o with {ProtectedDeletion=new(1,"procurement")}})
            Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(bad,[7,13],default));
    }

    [Theory]
    [InlineData(7L,false,false,true)]
    [InlineData(13L,true,false,true)]
    [InlineData(7L,true,true,true)]
    [InlineData(13L,false,true,true)]
    [InlineData(7L,false,false,false)]
    [InlineData(7L,true,true,false)]
    [InlineData(13L,false,true,false)]
    public void MixedRootAndChildPrivateExtrasShareExactNativeOrderAndSelectOnlyOneIdentity(
        long selected,bool top,bool differentRoots,bool ordinary)
    {
        var o=Basis(top);
        var child=o.Positions[0] with {Id=13,SystemId=6,Order=2,Qty=1,Price=12};
        IReadOnlyList<SqlActExtraCommand.Position> preceding=ordinary ? o.Positions : [o.Positions[0]];
        IReadOnlyList<SqlActExtraCommand.Line> precedingLines=ordinary ? o.Lines : [o.Lines[0]];
        IReadOnlyList<(long Id,string Name,long Parent)> tree=differentRoots
            ? [(5L,"Первый",0L),(4L,"Второй",0L),(6L,"Подраздел",4L)]
            : [(5L,"Первый",0L),(6L,"Подраздел",5L)];
        var total=KsFinancialPolicy.Calculate(ordinary ? 93m : 42.02m,3,5,7,20,top,manualTotalCents:12345);
        var act=o.PayableAct! with {Lines=precedingLines.Count+1,Materials=total.Materials,Vat=total.Vat,
            Ks3Net=total.Ks3Net,Total=total.Gross};
        o=o with {Positions=[..preceding,child],Lines=[..precedingLines,new(14,13,1,"",12,0)],PayableAct=act,
            PrivatePayableOwners=new Dictionary<long,long>{{7,5},{13,6}},PayableHierarchy=tree,
            PayableSystems=tree.Select(s=>s.Id).ToHashSet(),PayablePositionSystems=new HashSet<long>{5,6}};
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        var command=SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),admitted[selected],selected,
            Guid.NewGuid(),Guid.NewGuid());
        var left=selected==7 ? 13 : 7;
        Assert.False(command.SupportsStructuralHistory);
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,selected,"extra_exists"));
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,selected==7 ? 8L : 14L,"extra_exists"));
        var materials=selected==7 ? (ordinary ? 62.99m : 12m) : (ordinary ? 81m : 30.02m);
        var after=KsFinancialPolicy.Calculate(materials,3,5,7,20,top,manualTotalCents:12345);
        Assert.Equal(after,command.PayableAfter);
        Assert.True(command.MatchesPayableAfter(act with {Lines=act.Lines-1,Materials=after.Materials,Vat=after.Vat,Ks3Net=after.Ks3Net}));
        SqlServerActs.ActSheetRow Row(long id,string num)
        {
            var p=o.Positions.Single(p=>p.Id==id); var l=o.Lines.Single(l=>l.PositionId==id);
            return new(id,p.SystemId,num,p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,p.Extra,"",l.Id,
                (decimal)l.Qty,"",(decimal)l.Price,0,0,0,false)
                {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0L)};
        }
        var anchor=ordinary ? "2" : "";
        var rows=ordinary ? new[]{Row(11,"2"),Row(7,anchor+".1"),Row(13,anchor+".2")}
            : new[]{Row(7,".1"),Row(13,".2")};
        var sheet=new SqlServerActs.ActSheetData(SqlServerActs.ProjectActSystems(tree),rows,
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,top ? "dns" : "") {NativeOwner=(2,4)};
        var projected=command.PrivatePayableSheetAfter(sheet);
        Assert.Equal(tree.Select(s=>s.Id),projected.Systems.Select(s=>s.SystemId)); // only headers may disappear
        Assert.Equal(anchor+".1",projected.Positions.Single(p=>p.PositionId==left).NumText);
        Assert.DoesNotContain(projected.Positions,p=>p.PositionId==selected);
        long[] remainingSections=selected==13 ? [5L] :
            ordinary || !differentRoots ? tree.Select(s=>s.Id).ToArray() : [4L,6L];
        Assert.Equal(remainingSections,KsActSheetProjection.Sections(projected,null,false,false).Select(s=>s.SystemId));
        Assert.Throws<SqlWriteDependencyException>(()=>command.PrivatePayableSheetAfter(sheet with {Positions=rows.Reverse().ToArray()}));
        Assert.Throws<SqlWriteDependencyException>(()=>command.PrivatePayableSheetAfter(sheet with {
            Positions=rows.Select(r=>r.PositionId==13 ? r with {SystemId=5} : r).ToArray()}));
        foreach(var bad in new[]{o with {PayablePositionSystems=new HashSet<long>{5}},
            o with {PayableSystems=new HashSet<long>{5,6,99}},
            o with {PayableHierarchy=[(5L,"Родитель",0L),(6L,"Сирота",99L)]},
            o with {PrivatePayableOwners=new Dictionary<long,long>{{7,6},{13,5}}},
            o with {PeerLines=[new(77,2,false,o.Lines[0] with {Id=99})]},
            o with {ProtectedDeletion=new(1,"procurement")}})
            Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(bad,[7,13],default));
    }

    [Theory]
    [InlineData(7L,false,false)]
    [InlineData(13L,true,false)]
    [InlineData(7L,true,true)]
    [InlineData(13L,false,true)]
    public void RootOnlyPrivateGroupUsesWholeTreeEvenWhenChildIsUnrelated(long selected,bool top,bool childRow)
    {
        var o=Basis(top); var second=o.Positions[0] with {Id=13,SystemId=6,Order=2,Qty=1,Price=12};
        IReadOnlyList<(long Id,string Name,long Parent)> tree=[(5L,"Первый",0L),(8L,"Без системы",5L),(6L,"Второй",0L)];
        var total=KsFinancialPolicy.Calculate(93m,3,5,7,20,top,manualTotalCents:12345);
        var act=o.PayableAct! with {Lines=3,Materials=total.Materials,Vat=total.Vat,Ks3Net=total.Ks3Net,Total=total.Gross};
        o=o with {Positions=[..o.Positions,second],Lines=[..o.Lines,new(14,13,1,"",12,0)],PayableAct=act,
            PrivatePayableOwners=new Dictionary<long,long>{{7,5},{13,6}},PayableHierarchy=tree,
            PayableSystems=tree.Select(s=>s.Id).ToHashSet(),PayablePositionSystems=new HashSet<long>{5,6}};
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        var command=SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),admitted[selected],selected,
            Guid.NewGuid(),Guid.NewGuid());
        var left=selected==7 ? 13 : 7;
        Assert.False(command.SupportsStructuralHistory);
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,selected,"extra_exists"));
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,selected==7 ? 8L : 14L,"extra_exists"));
        var after=KsFinancialPolicy.Calculate(selected==7 ? 62.99m : 81m,3,5,7,20,top,manualTotalCents:12345);
        Assert.Equal(after,command.PayableAfter);
        Assert.True(command.MatchesPayableAfter(act with {Lines=2,Materials=after.Materials,Vat=after.Vat,Ks3Net=after.Ks3Net}));
        SqlServerActs.ActSheetRow Row(long id,string num)
        {
            var p=o.Positions.Single(p=>p.Id==id); var l=o.Lines.Single(l=>l.PositionId==id);
            return new(id,p.SystemId,num,p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,p.Extra,"",l.Id,
                (decimal)l.Qty,"",(decimal)l.Price,0,0,0,false)
                {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0L)};
        }
        // A separate ordinary child row may survive in the authoritative
        // full sheet; its position is outside the selected root write scope.
        var unrelated=Row(11,"3") with {PositionId=21,SystemId=8,LineId=null,LineQty=0m,LinePrice=0m,NativeLineBits=null};
        var rows=childRow ? new[]{Row(11,"2"),Row(7,"2.1"),unrelated,Row(13,"3.1")} :
            new[]{Row(11,"2"),Row(7,"2.1"),Row(13,"2.2")};
        var sheet=new SqlServerActs.ActSheetData(SqlServerActs.ProjectActSystems(tree),rows,
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,top ? "dns" : "") {NativeOwner=(2,4)};
        var projected=command.PrivatePayableSheetAfter(sheet);
        Assert.Equal(tree.Select(s=>s.Id),projected.Systems.Select(s=>s.SystemId));
        Assert.DoesNotContain(projected.Positions,p=>p.PositionId==selected);
        Assert.Equal(selected==7 && childRow ? "3.1" : "2.1",projected.Positions.Single(p=>p.PositionId==left).NumText);
        var expected=tree.Where(s=>(selected!=13 || s.Id!=6) && (childRow || s.Id!=8)).Select(s=>s.Id);
        Assert.Equal(expected,KsActSheetProjection.Sections(projected,null,false,false).Select(s=>s.SystemId));
        Assert.Throws<SqlWriteDependencyException>(()=>command.PrivatePayableSheetAfter(sheet with {
            Systems=[sheet.Systems[0],sheet.Systems[2],sheet.Systems[1]]}));
        Assert.Throws<SqlWriteDependencyException>(()=>command.PrivatePayableSheetAfter(sheet with {
            Systems=sheet.Systems.Where(s=>s.SystemId!=8).ToArray()}));
        Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(o with {PayablePositionSystems=new HashSet<long>{5,6,8}},[7,13],default));
    }

    private static SqlActExtraCommand.Original Mixed(bool top=false,bool emptyFirst=true,bool unpriced=false)
    {
        var o=Basis(top);
        // No ordinary sibling: deleting the paid line leaves just the saved zero-value line and manual payable.
        var zeroQty=unpriced ? 2d : 0d;
        var first=o.Positions[0] with {Qty=emptyFirst ? zeroQty : 3d,Price=emptyFirst ? 0d : 10.005d};
        var second=first with {Id=13,SystemId=6,Qty=emptyFirst ? 3d : zeroQty,Price=emptyFirst ? 10.005d : 0d};
        var sum=KsFinancialPolicy.Calculate(30.02m,3,5,7,20,top,manualTotalCents:12345);
        var act=o.PayableAct! with {Lines=2,Materials=sum.Materials,Vat=sum.Vat,Ks3Net=sum.Ks3Net,Total=sum.Gross};
        return o with {Positions=[first,second],Lines=[new(8,7,first.Qty,"",first.Price,0),new(14,13,second.Qty,"",second.Price,0)],
            PayableAct=act,PrivatePayableOwners=new Dictionary<long,long>{{7,5},{13,6}},PayableSystems=new HashSet<long>{5,6}};
    }

    [Theory]
    [InlineData(7L,true,false,false)]
    [InlineData(13L,true,true,false)]
    [InlineData(7L,false,false,false)]
    [InlineData(13L,false,true,false)]
    [InlineData(7L,true,false,true)]
    [InlineData(13L,true,true,true)]
    [InlineData(7L,false,false,true)]
    [InlineData(13L,false,true,true)]
    public void MixedGroupUsesExactZeroValueOrPaidProofForEitherSelection(long id,bool emptyFirst,bool top,bool unpriced)
    {
        var o=Mixed(top,emptyFirst,unpriced);
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        var cmd=SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),admitted[id],id,Guid.NewGuid(),Guid.NewGuid());
        var zero=(id==7)==emptyFirst;
        var after=KsFinancialPolicy.Calculate(zero ? 30.02m : 0m,3,5,7,20,top,manualTotalCents:12345);
        Assert.Equal(after,cmd.PayableAfter);
        Assert.True(cmd.MatchesPayableAfter(o.PayableAct! with {Lines=1,Materials=after.Materials,Vat=after.Vat,Ks3Net=after.Ks3Net}));
        Assert.False(cmd.SupportsStructuralHistory);
        Assert.Equal(2,cmd.Intent.Changes.Count);
        Assert.All(cmd.Intent.Changes,c=>Assert.Equal("extra_exists",c.Target.Field));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.ActLine && c.Target.Id==(id==7 ? 8 : 14));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==id);

        SqlServerActs.ActSheetRow Row(int i)
        {
            var p=o.Positions[i]; var l=o.Lines[i];
            return new(p.Id,p.SystemId,i==0 ? ".1" : ".2",p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,true,"",l.Id,
                (decimal)l.Qty,l.Formula,(decimal)l.Price,0,0,0,false) {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),
                    BitConverter.DoubleToInt64Bits(l.Price),0)};
        }
        var sheet=new SqlServerActs.ActSheetData([new(5,"А",false,0),new(6,"Б",false,0)],[Row(0),Row(1)],
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,top ? "dns" : "") {NativeOwner=(2,4)};
        var projected=cmd.PrivatePayableSheetAfter(sheet); var kept=Assert.Single(projected.Positions);
        Assert.Equal(id==7 ? 13 : 7,kept.PositionId); Assert.Equal(id==7 ? 14L : 8L,kept.LineId);
        Assert.Equal(".1",kept.NumText); Assert.Equal(".2",sheet.Positions[1].NumText);
        var section=Assert.Single(KsActSheetProjection.Sections(projected,null,false,false));
        Assert.Equal(kept.SystemId,section.SystemId); Assert.Equal(after.Materials,section.Amount);
    }

    [Fact]
    public void IndependentlySavedZeroRowsKeepTheManualPayableAndStillRemoveOneRealLine()
    {
        var o=Mixed(top:true); var a=o.PayableAct!;
        var same=KsFinancialPolicy.Calculate(0,3,5,7,20,true,manualTotalCents:12345);
        o=o with {Positions=[o.Positions[0],o.Positions[1] with {Qty=0}],
            Lines=[o.Lines[0],o.Lines[1] with {Qty=0}],PayableAct=a with {Materials=0,Vat=same.Vat,Ks3Net=same.Ks3Net}};
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        foreach(var (id,original) in admitted)
        {
            var cmd=SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),original,id,Guid.NewGuid(),Guid.NewGuid());
            Assert.Equal(same,cmd.PayableAfter);
            Assert.True(cmd.MatchesPayableAfter(o.PayableAct! with {Lines=1}));
            Assert.False(cmd.MatchesPayableAfter(o.PayableAct));
        }
    }

    private static SqlActExtraCommand.Original LastZero(bool top=false,bool unpriced=false)
    {
        var o=Basis(top); var p=o.Positions[0] with {Qty=unpriced ? 3d : 0d,Price=unpriced ? 0d : o.Positions[0].Price};
        var a=KsFinancialPolicy.Calculate(0,3,5,7,20,top,manualTotalCents:12345);
        return o with {Positions=[p],Lines=[o.Lines[0] with {Qty=p.Qty,Price=p.Price}],FlatPayableSystem=true,
            PayableAct=o.PayableAct! with {Lines=1,Materials=0,Vat=a.Vat,Ks3Net=a.Ks3Net,Total=a.Gross}};
    }

    private static SqlActExtraCommand.Original LastPaid(bool top=false)
    {
        var o=LastZero(top); var p=o.Positions[0] with {Qty=3d};
        var a=KsFinancialPolicy.Calculate(30.02m,3,5,7,20,top,manualTotalCents:12345);
        return o with {Positions=[p],Lines=[o.Lines[0] with {Qty=p.Qty}],
            PayableAct=o.PayableAct! with {Materials=a.Materials,Vat=a.Vat,Ks3Net=a.Ks3Net,Total=a.Gross}};
    }

    [Theory]
    [InlineData(false,true,false)]
    [InlineData(true,true,true)]
    [InlineData(true,false,false)]
    [InlineData(false,false,true)]
    public void LastPositiveNativeTinyPriceCanRoundToZeroWithoutPretendingPriceIsZero(bool top,bool exact,bool nested)
    {
        const double tiny=.00001d;
        var o=Basis(top,exact); var p=o.Positions[0] with {Price=tiny};
        var l=o.Lines[0] with {Price=tiny};
        var money=KsFinancialPolicy.Calculate(0,3,5,7,20,top,manualTotalCents:12345);
        o=o with {Positions=[p],Lines=[l],FlatPayableSystem=!nested,
            PayableAct=o.PayableAct! with {Lines=1,Materials=0,Vat=money.Vat,Ks3Net=money.Ks3Net,Total=money.Gross},
            PayableHierarchy=nested ? [(4L,"Корень",0L),(5L,"Подраздел",4L)] : null,
            PayableSystems=nested ? new HashSet<long>{4,5} : null,PayablePositionSystems=nested ? new HashSet<long>{5} : null};
        Assert.False(SqlActExtraCommand.IsExactZeroMaterialValue(l.Qty,l.Price));
        var command=Delete(Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value);
        Assert.Equal(money,command.PayableAfter);
        Assert.True(command.MatchesPayableAfter(o.PayableAct! with {Lines=0}));
        Assert.False(command.SupportsStructuralHistory);
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,l.Id,"extra_exists"));
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,p.Id,"extra_exists"));
        var row=new SqlServerActs.ActSheetRow(p.Id,p.SystemId,".1",p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,true,"",
            l.Id,(decimal)l.Qty,"",(decimal)l.Price,0,0,0,false)
            {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0)};
        var sheet=new SqlServerActs.ActSheetData(nested ? SqlServerActs.ProjectActSystems(o.PayableHierarchy!) : [new(5,"Раздел",false,0)],
            [row],new Dictionary<long,string>(),new Dictionary<long,string>(),false,top ? "dns" : "") {NativeOwner=(2,4)};
        Assert.Empty(command.PrivatePayableSheetAfter(sheet).Positions);
        Assert.Throws<SqlWriteDependencyException>(()=>command.PrivatePayableSheetAfter(sheet with {
            Positions=[row with {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),0L,0L)}]}));
        foreach(var changed in new[]{o with {Lines=[l with {Price=.01d}],Positions=[p with {Price=.01d}]},
            o with {PayableAct=o.PayableAct! with {Materials=.01m}},o with {ProtectedDeletion=new(1,"procurement")}})
        {
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed,7));
            Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(changed,[7],default));
        }
    }

    [Theory]
    [InlineData(true,false)]
    [InlineData(true,true)]
    [InlineData(false,true)]
    public void PositiveTinyNativePriceUsesActualAggregateDeltaNotDisplayedZero(bool exact,bool boundary)
    {
        const double tiny=.00001d;
        var o=Basis(top:true,rowsExact:exact);
        var ordinaryPrice=boundary ? 50.98499d : 50d;
        var p=o.Positions[0] with {Price=tiny}; var other=o.Positions[1] with {Price=ordinaryPrice};
        var before=KsFinancialPolicy.Calculate(boundary ? (exact ? 50.99m : 50.98m) : 50m,3,5,7,20,true,manualTotalCents:12345);
        o=o with {Positions=[p,other],Lines=[o.Lines[0] with {Price=tiny},o.Lines[1] with {Price=ordinaryPrice}],
            PayableAct=o.PayableAct! with {Materials=before.Materials,Vat=before.Vat,Ks3Net=before.Ks3Net,Total=before.Gross}};
        var expected=KsFinancialPolicy.Calculate(boundary ? 50.98m : 50m,3,5,7,20,true,manualTotalCents:12345);
        var command=Delete(Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value);
        Assert.Equal(expected,command.PayableAfter);
        Assert.Equal(exact && boundary ? .01m : 0m,before.Materials-expected.Materials);
        Assert.Equal(before.Gross,expected.Gross);
        Assert.True(command.MatchesPayableAfter(o.PayableAct! with {Lines=1,Materials=expected.Materials,Vat=expected.Vat,Ks3Net=expected.Ks3Net}));
    }

    [Fact]
    public void TinyPricedLineInPrivateGroupKeepsTheExactManualMoney()
    {
        var o=Mixed(top:true,unpriced:true);
        var p=o.Positions[0] with {Price=.00001d}; var l=o.Lines[0] with {Price=.00001d};
        o=o with {Positions=[p,o.Positions[1]],Lines=[l,o.Lines[1]]};
        var admitted=SqlActExtraCommand.AdmitPrivatePayables(o,[7,13],default);
        Assert.Equal(2,admitted.Count);
        var command=Delete(admitted[7]);
        var old=o.PayableAct!;
        Assert.Equal(KsFinancialPolicy.Calculate(old.Materials,old.Smr,old.Transport,old.Pnr,old.VatRate,true,
            manualTotalCents:old.ManualTotalCents),command.PayableAfter);
        Assert.True(command.MatchesPayableAfter(old with {Lines=1}));
    }

    [Theory]
    [InlineData(false,false,false,false)]
    [InlineData(true,false,false,false)]
    [InlineData(true,true,false,false)]
    [InlineData(false,false,true,false)]
    [InlineData(true,false,true,false)]
    [InlineData(true,true,true,false)]
    [InlineData(false,false,false,true)]
    [InlineData(true,false,false,true)]
    [InlineData(true,true,false,true)]
    public void LastSavedPrivateLineLeavesNoNativeActLinesButKeepsActualManualMoney(bool top,bool unselectedKp,bool unpriced,bool paid)
    {
        var o=paid ? LastPaid(top) : LastZero(top,unpriced); var p=o.Positions[0]; var l=Assert.Single(o.Lines);
        if(unselectedKp) o=o with {Positions=[p,p with {Id=11,Extra=false,Qty=9}]};
        Assert.False(SqlActExtraCommand.CanDeleteSavedManualEmpty(o,7)); // the older sibling-only grant is still closed
        var admitted=Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value;
        var cmd=Delete(admitted);
        var a=o.PayableAct!;
        var money=KsFinancialPolicy.Calculate(0,3,5,7,20,top,manualTotalCents:12345);
        Assert.Equal(money,cmd.PayableAfter);
        Assert.Equal(0m,money.Materials);
        Assert.Equal(a.Total,money.Gross);
        Assert.Equal(a.Smr,money.Smr); Assert.Equal(a.Transport,money.Transport); Assert.Equal(a.Pnr,money.Pnr);
        var current=a with {Lines=0,Materials=money.Materials,Vat=money.Vat,Ks3Net=money.Ks3Net,Total=money.Gross};
        Assert.True(cmd.MatchesPayableAfter(current));
        Assert.False(cmd.MatchesPayableAfter(a));
        Assert.False(cmd.MatchesPayableAfter(current with {ManualTotalCents=12344}));
        Assert.False(cmd.MatchesPayableAfter(current with {Ks3Net=current.Ks3Net+.01m}));
        Assert.False(cmd.MatchesPayableAfter(current with {Materials=.01m}));
        Assert.False(cmd.MatchesPayableAfter(current with {Smr=current.Smr+1m}));
        if(top && paid)
        {
            Assert.Equal(9m,a.Vat);
            Assert.Equal(3m,money.Vat);
            Assert.Equal(120.45m,money.Ks3Net);
            Assert.False(cmd.MatchesPayableAfter(current with {Vat=a.Vat,Ks3Net=a.Ks3Net}));
        }
        Assert.False(cmd.SupportsStructuralHistory);
        Assert.Equal(2,cmd.Intent.Changes.Count);
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,p.Id,"extra_exists"));
        Assert.Contains(cmd.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,l.Id,"extra_exists"));

        var row=new SqlServerActs.ActSheetRow(p.Id,p.SystemId,".1",p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,true,"",
            l.Id,(decimal)l.Qty,"",(decimal)l.Price,0,0,0,false)
            {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0)};
        var sheet=new SqlServerActs.ActSheetData([new(5,"Раздел",false,0)],
            unselectedKp ? [row,row with {PositionId=11,OutOfKp=false,NumText="2",QtyByKp=9m,LineQty=0m,LinePrice=0m,LineId=null,NativeLineBits=null}] : [row],
            new Dictionary<long,string>(),new Dictionary<long,string>(),false,top ? "dns" : "") {NativeOwner=(2,4)};
        var after=cmd.PrivatePayableSheetAfter(sheet);
        Assert.DoesNotContain(after.Positions,r=>r.LineId.HasValue);
        Assert.Equal(unselectedKp ? 1 : 0,KsActSheetProjection.Sections(after,null,false,false).Count);
        Assert.Throws<SqlWriteDependencyException>(()=>cmd.PrivatePayableSheetAfter(sheet with {
            Systems=[sheet.Systems[0] with {ParentId=3,IsSub=true}]}));
    }

    [Theory]
    [InlineData(false,false,false,false,false,false)]
    [InlineData(true,true,false,false,false,false)]
    [InlineData(false,true,true,false,false,false)]
    [InlineData(true,false,true,false,false,false)]
    [InlineData(false,true,false,true,false,false)]
    [InlineData(true,false,true,true,false,false)]
    [InlineData(false,false,false,false,true,false)]
    [InlineData(true,false,true,false,true,false)]
    [InlineData(false,false,false,true,true,false)]
    [InlineData(true,false,true,true,true,false)]
    [InlineData(false,false,false,false,false,true)]
    [InlineData(true,true,false,false,false,true)]
    [InlineData(false,true,true,true,false,true)]
    [InlineData(true,false,true,false,true,true)]
    [InlineData(false,false,false,true,true,true)]
    public void LastNativeChildExtraVanishesWithEmptyAncestorsOnly(bool top,bool unpriced,bool parentRemains,bool deeper,bool paid,bool selectedFormula)
    {
        IReadOnlyList<(long Id,string Name,long Parent)> tree=deeper ?
            [(4L,"Корень",0L),(9L,"Средний",4L),(5L,"Подраздел",9L)] :
            [(4L,"Корень",0L),(5L,"Подраздел",4L)];
        var o=(paid ? LastPaid(top) : LastZero(top,unpriced)) with {FlatPayableSystem=false,PayableHierarchy=tree,
            PayableSystems=tree.Select(s=>s.Id).ToHashSet(),PayablePositionSystems=new HashSet<long>{5}};
        var p=Assert.Single(o.Positions); var l=Assert.Single(o.Lines);
        if(selectedFormula)
        {
            l=l with {Formula=l.Qty==0d?"=1-1":"=6/2"}; o=o with {Lines=[l]};
        }
        var command=Delete(Assert.Single(SqlActExtraCommand.AdmitPrivatePayables(o,[7],default)).Value);
        var money=KsFinancialPolicy.Calculate(0,3,5,7,20,top,manualTotalCents:12345);
        Assert.Equal(money,command.PayableAfter);
        Assert.Equal(o.PayableAct!.Total,money.Gross);
        Assert.True(command.MatchesPayableAfter(o.PayableAct! with {Lines=0,Materials=0m,Vat=money.Vat,Ks3Net=money.Ks3Net,Total=money.Gross}));
        Assert.False(command.SupportsStructuralHistory);
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.Position,p.Id,"extra_exists"));
        Assert.Contains(command.Intent.Changes,c=>c.Target==new SqlWriteTarget(SqlWriteEntity.ActLine,l.Id,"extra_exists"));

        var extra=new SqlServerActs.ActSheetRow(p.Id,p.SystemId,".1",p.Name,p.Unit,(decimal)p.Qty,(decimal)p.Price,0,true,"",
            l.Id,(decimal)l.Qty,l.Formula,(decimal)l.Price,0,0,0,false)
            {NativeLineBits=(BitConverter.DoubleToInt64Bits(l.Qty),BitConverter.DoubleToInt64Bits(l.Price),0)};
        // The native position scope is only the chosen child. A parent root
        // row may still exist in the full authoritative sheet.
        var parent=extra with {PositionId=11,SystemId=deeper ? 9 : 4,OutOfKp=false,NumText=deeper ? "3" : "2",QtyByKp=9m,
            LineQty=0m,LinePrice=0m,LineFormula="",LineId=null,NativeLineBits=null};
        var sheet=new SqlServerActs.ActSheetData(SqlServerActs.ProjectActSystems(o.PayableHierarchy!),
            parentRemains ? [parent,extra] : [extra],new Dictionary<long,string>(),new Dictionary<long,string>(),
            false,top ? "dns" : "") {NativeOwner=(2,4)};
        Assert.Equal(tree.Select(s=>s.Id),KsActSheetProjection.Sections(sheet,null,false,false).Select(s=>s.SystemId));
        var after=command.PrivatePayableSheetAfter(sheet);
        Assert.Equal(tree.Select(s=>s.Id),after.Systems.Select(s=>s.SystemId)); // no physical system deletion
        Assert.DoesNotContain(after.Positions,r=>r.LineId.HasValue);
        Assert.Equal(parentRemains ? tree.Take(tree.Count-1).Select(s=>s.Id).ToArray() : Array.Empty<long>(),
            KsActSheetProjection.Sections(after,null,false,false).Select(s=>s.SystemId));
        Assert.Throws<SqlWriteDependencyException>(()=>command.PrivatePayableSheetAfter(sheet with {Systems=sheet.Systems.Reverse().ToArray()}));
        Assert.Throws<SqlWriteDependencyException>(()=>command.PrivatePayableSheetAfter(sheet with {
            Positions=sheet.Positions.Select(r=>r.PositionId==7 ? r with {SystemId=4} : r).ToArray()}));
        foreach(var changed in new[]{o with {PayableHierarchy=null},o with {PayableHierarchy=o.PayableHierarchy!.Reverse().ToArray()},
            o with {PayablePositionSystems=new HashSet<long>{4}},o with {PayableSystems=new HashSet<long>{4,5,6}},
            o with {PayableHierarchy=tree.Select(s=>s.Id==5 ? (s.Id,s.Name,5L) : s).ToArray()}, // self link
            o with {PayableHierarchy=tree.Select(s=>s.Id==4 ? (s.Id,s.Name,5L) : s).ToArray()}, // cycle/forward parent
            o with {Positions=[p with {Qty=p.Qty+1d}]},o with {Lines=[l with {Formula="@11"}]},
            o with {ProtectedDeletion=new(1,"procurement")},o with {PeerLines=[new(77,2,false,l with {Id=99})]}})
        {
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed,7));
            Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(changed,[7],default));
        }
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public void LastPrivateLineCannotBeInferredFromRoundedMoneyOrPartialMembership(bool unpriced,bool paid)
    {
        var o=paid ? LastPaid() : LastZero(unpriced:unpriced); var p=o.Positions[0]; var l=o.Lines[0]; var a=o.PayableAct!;
        foreach(var changed in new[]{o with {FlatPayableSystem=false},o with {Positions=[p with {Qty=-.0000001}]},
            o with {Positions=[p with {Qty=p.Qty+1d}]},
            o with {Lines=[l with {Qty=BitConverter.Int64BitsToDouble(long.MinValue)}]},o with {PayableAct=a with {Lines=0}},
            o with {PayableAct=a with {ManualTotalCents=0}},o with {PayableAct=a with {Signed=true}},
            o with {PayableAct=a with {Materials=.01m}},o with {Lines=[l,l with {Id=99,PositionId=11}]},
            o with {PayableAct=a with {Smr=a.Smr+1m}},o with {Lines=[l with {WorkPrice=1d}]},
            o with {PayableSystems=new HashSet<long>{5,6}},o with {ProtectedDeletion=new(1,"procurement")},
            o with {Positions=[p with {RetainOnDelete=true}]},o with {PeerLines=[new(77,2,false,l with {Id=99})]},
            o with {Lines=[l with {Formula="@11"}]},o with {AllowDeletionChildStage=true},o with {PayableTag=null}})
        {
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed,7));
            Assert.Throws<SqlWriteDependencyException>(()=>Delete(changed));
        }
        if(unpriced)
            foreach(var price in new[]{.01d,BitConverter.Int64BitsToDouble(long.MinValue),-1d})
            {
                var changed=o with {Positions=[p with {Price=price}],Lines=[l with {Price=price}]};
                Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(changed,[7],default));
                Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed,7));
                Assert.Throws<SqlWriteDependencyException>(()=>Delete(changed));
            }
    }

    [Fact]
    public void MalformedZeroOrSiblingCannotBecomeGroupEvidence()
    {
        var o=Mixed(); var z=o.Positions[0]; var l=o.Lines[0]; var p=o.Positions[1]; var paid=o.Lines[1];
        foreach(var changed in new[]{o with {Positions=[z with {Qty=0.0000001},p]},
            o with {Lines=[l with {Qty=BitConverter.Int64BitsToDouble(long.MinValue)},paid]},
            o with {Positions=[z,p with {Qty=4}]},o with {Lines=[l with {WorkPrice=1},paid]},
            o with {Positions=[z with {RetainOnDelete=true},p]},o with {PeerLines=[new(77,2,false,l with {Id=99})]},
            o with {PrivatePayableOwners=new Dictionary<long,long>{{7,6},{13,6}}}})
        {
            Assert.Empty(SqlActExtraCommand.AdmitPrivatePayables(changed,[7,13],default));
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed,7));
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed.ForPrivatePayable(13)!,13));
        }
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void RemovalIndexMatchesCanonicalFullTotalsWithMoreThan256PrivateRows(bool exact,bool roundRows)
    {
        var o=Basis();
        var rows=Enumerable.Range(1,301).Select(i=>new SqlActExtraCommand.Line(i,i,1.003,"",i%3+0.005,0)).ToArray();
        var materials=KsFinancialPolicy.Materials(rows.Select(l=>(KsFinancialPolicy.NativeDecimal(l.Qty),KsFinancialPolicy.NativeDecimal(l.Price))),exact,roundRows);
        var act=o.PayableAct! with { Lines=rows.Length,Materials=materials,RowsExact=exact,RoundRows=roundRows };
        var map=KsQuantityPreview.PrivateRemovalMaterials(act,rows,default);
        Assert.Equal(rows.Length,map!.Count);
        foreach(var index in new[]{0,150,300})
        {
            var removed=rows[index];
            var expected=KsQuantityPreview.ReplaceMaterials(act,rows.Select(l=>(l.Qty,l.Price)),
                rows.Where(l=>l.PositionId!=removed.PositionId).Select(l=>(l.Qty,l.Price)),true);
            Assert.Equal(expected,map[removed.PositionId]);
        }
        Assert.Null(KsQuantityPreview.PrivateRemovalMaterials(act with {Materials=materials+.01m},rows,default));
        Assert.Null(KsQuantityPreview.PrivateRemovalMaterials(act,rows.Skip(1).ToArray(),default));
    }

    [Fact]
    public void MissingPeerMoneyTagOrPrivateGraphNeverGrantsCapability()
    {
        var o=Basis(); var a=o.PayableAct!; var p=o.Positions[0]; var line=o.Lines[0];
        foreach(var changed in new[]{o with {PayableAct=a with {Materials=81.01m}},o with {PayableAct=a with {Lines=1}},
            o with {PayableAct=a with {Vat=a.Vat+0.01m}},o with {PayableAct=a with {Signed=true}},
            o with {PayableAct=a with {ManualTotalCents=12344}},o with {PayableAct=a with {VatOnTop=true}},
            o with {PayableTag=o.PayableTag! with {Id=23,Key="",Rules="{}"}},o with {PayableTag=null},
            o with {AllowDeletionChildStage=true},o with {ProtectedDeletion=new(1,"procurement")},
            o with {Positions=[p with {Qty=4},o.Positions[1]]},o with {Positions=[p with {Shared=true},o.Positions[1]]},
            o with {PeerLines=[new(64,2,true,line with {Id=99})]},o with {Lines=[line,o.Lines[1] with {Formula="@11"}]},
            o with {Smr=3.1},o with {Lines=[line with {WorkPrice=1},o.Lines[1]]}})
        {
            Assert.Null(SqlActExtraCommand.PrivatePayableAfter(changed,7));
            Assert.Throws<SqlWriteDependencyException>(()=>Delete(changed));
        }
    }
}
