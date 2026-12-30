using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class SqlActExtraDeleteQuantityTests
{
    private static readonly SqlActExtraCommand.Position Shared = new(7, 0, "Доп", "шт", 10d, 15d,
        true, true, false, false, false, "", true, 6d, "", false);
    private static readonly SqlActExtraCommand.Line Own = new(8, 7, 4d, "", 15d, 0d);
    private static readonly SqlActExtraCommand.PeerLine SignedPeer = new(9, 1, true,
        new(10, 7, 6d, "", 15d, 0d));

    [Fact]
    public void DeletionUsesExistingNativeCascadeProofAfterTheProvisionalJournal()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        string Read(string file)=>File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",file));
        var command=Read("SqlActExtraCommand.cs");
        Assert.Contains("if(!IsDeletion) throw new InvalidOperationException",command);
        Assert.Contains("ApplyCore(conn,tx,intent,recordReceipt:false)",command);
        Assert.Contains("ApplyCore(conn,tx,intent,recordReceipt:true)",command);
        var apply=command[command.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..];
        var delete=apply.IndexOf("SqlServerActs.DeleteExtraLineCore",StringComparison.Ordinal);
        var audit=apply.IndexOf("SqlServerActs.LogQuantityBatch",StringComparison.Ordinal);
        var journal=apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal);
        var read=apply.IndexOf("var after=Read(",StringComparison.Ordinal);
        var graph=apply.IndexOf("formulaDeletion?.VerifyAfter",StringComparison.Ordinal);
        var receipt=apply.IndexOf("var receipt=new SqlWriteReceipt",StringComparison.Ordinal);
        Assert.True(delete>=0 && audit>delete && journal>audit && read>journal && graph>read && receipt>graph);
        Assert.Contains("after.ProtectedDeletion!=current.ProtectedDeletion",apply);
        Assert.Contains("!SameNativeSequence(after.PeerLines,current.PeerLines,SameNative)",apply);
        Assert.Contains("!SameNative(saved,expected) || line is not null",apply);
        var executor=Read("SqlWriteExecutor.cs");
        var dispatch=executor.IndexOf("SqlActExtraCommand { IsDeletion: true } extraDeletion",StringComparison.Ordinal);
        var terminal=executor.IndexOf("extraDeletion.ApplyAndRecord(conn, tx, intent)",StringComparison.Ordinal);
        var ordinary=executor.IndexOf("receipt = adapter.Apply(conn, tx, intent);",StringComparison.Ordinal);
        Assert.True(dispatch>=0 && terminal>dispatch && ordinary>terminal);
    }

    [Fact]
    public void OrdinaryPositiveQuantityReusesExactProtectedProofWithoutGrantingStructuralOrStageAccess()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        string Read(string path)=>File.ReadAllText(Path.Combine(root!.FullName,"src",path));
        var command=Read("GmcSmeta.Core/Db/SqlActExtraCommand.cs");
        Assert.Contains("action!=Action.Quantity || quantityTarget!=positionId || original.ProtectedDeletion is null",command);
        Assert.Contains("var protectedTarget=linkedDeletionTarget??protectedEditTarget??positiveQuantityTarget;",command);
        Assert.Contains("requireUnstaged:!protectedEditTarget.HasValue",command);
        Assert.Contains("retainProtectedReferences:p.RetainOnDelete",command);
        Assert.Contains("action==Action.Quantity && original.PositiveQuantityTarget.HasValue;",command);
        var apply=command[command.IndexOf("private SqlWriteReceipt ApplyCore(",StringComparison.Ordinal)..];
        Assert.Equal(2,apply.Split("positiveQuantityTarget:original.PositiveQuantityTarget",StringSplitOptions.None).Length-1);
        Assert.True(apply.IndexOf("SqlWriteReceiptStore.Record",StringComparison.Ordinal)<
            apply.IndexOf("after.ProtectedDeletion!=current.ProtectedDeletion",StringComparison.Ordinal));
        var scoped=Read("GmcSmeta.App/ActsEditorView.ScopedWrites.cs");
        Assert.Contains("positiveQuantityTarget:parsed.Quantity>0.000001m ? row.PositionId : null",scoped);
        Assert.Contains("SqlActQuantityCommand.RequireDisplayedExtraLines(displayedGraph,sheet,basis);",scoped);
        var graph=Read("GmcSmeta.Core/Db/SqlActQuantityCommand.cs");
        Assert.Contains("extraPlan?.Evidence.ProtectedLinks is {Count:>0};",graph);
        Assert.Contains("extraPlan.RequireAfter(after.LinkedExtraEvidence",graph);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(" { } ", "{ }")]
    [InlineData("{}", "{\"qty\":null,\"price\":\"\"}")]
    [InlineData("{}", "{\"purchase_price\":\"=3*2\",\"work_price\":\"=2+3\"}")]
    [InlineData("{}", "{\"work_price\":\"@10\",\"work_sell\":\"=7*2\",\"work_cost\":\"=5*2\"}")]
    [InlineData("{}", "{\"qty\":\"=2+@7\",\"price\":\"=10/0\",\"unknown\":null}")]
    [InlineData("{}", "{\"work_price\":\"5\",\"work_price\":\"6\"}")]
    [InlineData("{}", "{\"Work_price\":\"5\",\"qty\":4}")]
    [InlineData("{\"src\":\"Имя\",\"excel_source_name\":\"Имя\",\"excel_imported_qty\":\"2\",\"excel_source_sha256\":\"abc\"}", "{}")]
    [InlineData("{\"m2\":\"steel:1\",\"m2_sys\":1,\"m2_order\":2}", "{\"area_manual\":\"=2+2\"}")]
    [InlineData("{\"A\":\"1\",\"a\":\"2\",\"A\":\"3\"}", "{}")]
    [InlineData("[]", "{")]
    [InlineData(null, "{}")]
    [InlineData("{}", null)]
    public void SharedCloneRetainsBoundedRawLegacyMetadataWithoutReinterpretingIt(string? extra,string? formulas)
    {
        Assert.True(SqlActExtraCommand.CopyableMetadata(extra,formulas));
    }

    [Fact]
    public void SharedCloneStillRejectsMetadataBeyondExistingProtocolBudget()
    {
        var limit=SqlWriteBinaryCodec.MaxTextLength;
        var maximum=new string('x',limit);
        var overflow=maximum+"x";
        Assert.True(SqlActExtraCommand.CopyableMetadata(maximum,maximum));
        Assert.False(SqlActExtraCommand.CopyableMetadata(overflow,""));
        Assert.False(SqlActExtraCommand.CopyableMetadata("",overflow));
    }

    [Fact]
    public void SharedCloneSeparatesPositionFormulaMetadataFromNativeActLineOperands()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.Core")))
            root=root.Parent;
        Assert.NotNull(root);
        var command=File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db","SqlActExtraCommand.cs"));
        Assert.Contains("internal static bool CopyableMetadata(string? extraJson,string? formulas)",command);
        Assert.Contains("(extraJson?.Length??0)<=SqlWriteBinaryCodec.MaxTextLength",command);
        Assert.Contains("(formulas?.Length??0)<=SqlWriteBinaryCodec.MaxTextLength",command);
        Assert.DoesNotContain("StructuralMetadataKeys",command);
        Assert.DoesNotContain("JsonDocument.Parse",command);
        Assert.Contains("if(!p.Copyable)",command);
        Assert.DoesNotContain("CopyableFormulaValues",command);
        Assert.Contains("RequireExactDeletionQuantity(p,line,original.PeerLines,linkedReferencesVerified:true,",command);
        Assert.Contains("DigestFields(r,digestOrdinals)",command);
        Assert.Contains("RequireEditedPostimage(saved,expected,line,oldLine with {PositionId=id,Price=linePrice})",command);
        var dml=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.Core","Db","SqlServerActs.Extras.cs"));
        Assert.Contains("purchase_price,note,extra_json,source_row,@order,1,formulas,stage_src,area_manual,",dml);
        Assert.Contains("cloneOperation.HasValue?row.NativeQuantity:(double)row.Quantity",dml);
    }

    [Fact]
    public void ExactSharedDeleteAllowsSignedPeerWithoutChangingItsLine()
    {
        SqlActExtraCommand.RequireExactDeletionQuantity(Shared, Own, [SignedPeer]);
        SqlActExtraCommand.RequireExactDeletionQuantity(Shared with { Shared = false, Qty = 4, RemainingQty = 0 }, Own, []);
    }

    [Fact]
    public void ExplicitDeleteAdmitsOnlyAnExactEmptyPrivateExtraWithoutChangingMoney()
    {
        const System.Reflection.BindingFlags access = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var date = new DateTime(2026,12,16);
        var scope = new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v1","C","",
            "1",date,date,date,"pos","main",null,"",null,false);
        var header = (SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(access).Single()
            .Invoke([scope,4L,SqlActChargeField.Pnr,SqlWriteValue.From(0d),true,Array.Empty<SqlWriteValue>(),null,null]);
        var position = Shared with { Shared=false, Qty=0d, RemainingQty=0d, CanonicalNew=true, SystemId=5 };
        var line = Own with { Qty=0d };
        var original = new SqlActExtraCommand.Original(header,5,"system",0d,0d,[position],[line],[],
            LinkedDeletionTarget:position.Id,ProtectedDeletion:new(0,"empty"));
        var nonce = Guid.NewGuid().ToString("N");
        var session = Guid.NewGuid();
        SqlActExtraCommand Delete(SqlActExtraCommand.Original value) =>
            SqlActExtraCommand.Delete(nonce,value,position.Id,Guid.NewGuid(),session);

        var command = Delete(original);
        Assert.True(command.IsDeletion);
        Assert.False(command.SupportsStructuralHistory);
        Assert.Equal(2, command.Intent.Changes.Count(x=>x.Target.Field=="extra_exists"));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Smr=1d}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {AllowDeletionChildStage=true}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {ProtectedDeletion=null}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Positions=[position with {Shared=true}],PeerLines=[SignedPeer]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Positions=[position with {Unsafe=true}]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Positions=[position with {Qty=Math.BitIncrement(0d)}]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Lines=[line with {Qty=BitConverter.Int64BitsToDouble(long.MinValue)}]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Lines=[line with {Formula="@77"}]}));
        Assert.Throws<SqlWriteDependencyException>(()=>SqlActExtraCommand.SetQuantity(nonce,original,
            position.Id,0m,Guid.NewGuid(),session));
    }

    [Theory]
    [InlineData("pos",0d,0d)]
    [InlineData("pos",0d,12.345678d)]
    [InlineData("sum",0d,0d)]
    [InlineData("sum",12.345678d,0d)]
    [InlineData("sum",12.345678d,1_000_000_000_000d)]
    [InlineData("percent",0d,0d)]
    [InlineData("percent",1_000_000_000_000d,0d)]
    [InlineData("percent",1_000_000_000_000d,123d)]
    [InlineData("systems",0d,0d)]
    [InlineData("systems",0.001d,0d)]
    [InlineData("systems",0.001d,0.001d)]
    public void SpecialEmptyPrivateExtraNeedsExactDsAndAnUnchangedPayableForm(
        string smrMode,double originalSmr,double originalTransport)
    {
        const System.Reflection.BindingFlags access = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var date = new DateTime(2026,12,16);
        var form = SqlActChargeOriginal.RequireSpecialForm("dns",9,"dns","{}",20d,true);
        var scope = new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v1","C","dns",
            "1",date,date,date,smrMode,"main",null,"",null,false,SpecialForm:form);
        SqlActChargeOriginal Header(SqlActChargeOriginal.Scope identity,bool haveDs,double? transport,double? smr,
            double? pnr=0d)
        {
            var h = (SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(access).Single()
                .Invoke([identity,4L,SqlActChargeField.Pnr,SqlWriteValue.From(pnr),true,
                    new[] {SqlWriteValue.From(transport),SqlWriteValue.From(smr)},null,null]);
            if(haveDs) typeof(SqlActChargeOriginal).GetProperty("NativeRequisites",access)!
                .SetValue(h,new byte[]?[] { null, [], [65,0] });
            return h;
        }
        SqlActChargeOriginal MatchingHeader(SqlActChargeOriginal.Scope? identity=null,bool haveDs=true) =>
            Header(identity??scope,haveDs,originalTransport,originalSmr);
        var empty = Shared with { Shared=false, Qty=0d, RemainingQty=0d, CanonicalNew=true, SystemId=5 };
        var paid = empty with { Id=11, Extra=false, Qty=1d };
        var zero = Own with { Qty=0d };
        var paidLine = Own with { Id=12, PositionId=paid.Id, Qty=1d };
        var ds = new SqlActQuantityCommand.SpecialWorkWitness(SqlWriteValue.From(null),
            SqlWriteValue.From(""),SqlWriteValue.From("A"));
        var original = new SqlActExtraCommand.Original(MatchingHeader(),5,"system",originalSmr,originalTransport,
            [empty,paid],[zero,paidLine],[],
            LinkedDeletionTarget:empty.Id,ProtectedDeletion:new(0,"empty")) {SpecialRequisites=ds};
        SqlActExtraCommand Delete(SqlActExtraCommand.Original value) =>
            SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),value,empty.Id,Guid.NewGuid(),Guid.NewGuid());

        var command=Delete(original);
        Assert.True(command.IsDeletion);
        Assert.False(command.SupportsStructuralHistory);
        Assert.Equal(smrMode=="pos",command.Intent.Changes.Any(c=>c.Target.Field=="smr_amount"));
        Assert.DoesNotContain(command.Intent.Changes,c=>c.Target.Field=="transport_amount");
        Assert.True(SqlActExtraCommand.SameSpecialEmptyHeader(original.Header,MatchingHeader()));
        var changedTransport=originalTransport==1_000_000_000_000d
            ? Math.BitDecrement(originalTransport) : Math.BitIncrement(originalTransport);
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(original.Header,Header(scope,true,changedTransport,originalSmr)));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Transport=changedTransport}));
        foreach(var amount in new double?[]{null,-0d,-0.001d,1_000_000_000_001d})
            Assert.False(SqlActExtraCommand.CanDeleteSpecialEmpty(Header(scope,true,amount,originalSmr)));
        var pnr=smrMode=="percent" ? 1_000_000_000_000d : 12.345678d;
        SqlActChargeOriginal PnrHeader(double? amount)=>Header(scope,true,originalTransport,originalSmr,pnr:amount);
        var pnrOriginal=original with {Header=PnrHeader(pnr)};
        var pnrCommand=Delete(pnrOriginal);
        Assert.True(pnrCommand.IsDeletion);
        Assert.DoesNotContain(pnrCommand.Intent.Changes,c=>c.Target.Field=="pnr_amount");
        Assert.True(SqlActExtraCommand.SameSpecialEmptyHeader(pnrOriginal.Header,PnrHeader(pnr)));
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(pnrOriginal.Header,PnrHeader(Math.BitDecrement(pnr))));
        foreach(var amount in new double?[]{null,-0d,-0.001d,1_000_000_000_001d})
            Assert.False(SqlActExtraCommand.CanDeleteSpecialEmpty(PnrHeader(amount)));
        if(smrMode!="pos")
        {
            var changedSmr=originalSmr==1_000_000_000_000d ? Math.BitDecrement(originalSmr) : Math.BitIncrement(originalSmr);
            Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(original.Header,Header(scope,true,originalTransport,changedSmr)));
            Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Smr=changedSmr}));
            foreach(var amount in new double?[]{null,-0d,-0.001d,1_000_000_000_001d})
                Assert.False(SqlActExtraCommand.CanDeleteSpecialEmpty(Header(scope,true,originalTransport,amount)));
            Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with
                {Header=MatchingHeader(scope with {SmrMode="unknown"})}));
        }
        var rate=smrMode=="percent" ? 100d : 12.345678901234d;
        var inherited=scope with {Discount=rate,ContractDiscount=rate};
        var discountHeader=MatchingHeader(inherited);
        var discountCommand=Delete(original with {Header=discountHeader});
        Assert.True(discountCommand.IsDeletion);
        Assert.DoesNotContain(discountCommand.Intent.Changes,c=>c.Target.Field=="discount_percent");
        foreach(var entity in new[]{SqlWriteEntity.Contract,SqlWriteEntity.Act})
            Assert.Contains(discountCommand.Intent.Expectations,e=>e.Target.Entity==entity &&
                e.Target.Field=="discount_percent" && e.Expected.MatchesNative(rate));
        var changedRate=Math.BitDecrement(rate);
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(discountHeader,
            MatchingHeader(inherited with {Discount=changedRate,ContractDiscount=changedRate})));
        var ownRate=inherited with {DiscountOverride=true,ContractDiscount=23d};
        var ownRateHeader=MatchingHeader(ownRate);
        var ownRateCommand=Delete(original with {Header=ownRateHeader});
        Assert.True(ownRateCommand.IsDeletion);
        Assert.DoesNotContain(ownRateCommand.Intent.Changes,c=>c.Target.Field is "discount_percent" or "discount_override");
        Assert.Contains(ownRateCommand.Intent.Expectations,e=>e.Target.Entity==SqlWriteEntity.Act &&
            e.Target.Field=="discount_override" && e.Expected.MatchesNative(true));
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(ownRateHeader,MatchingHeader(ownRate with {Discount=changedRate})));
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(ownRateHeader,MatchingHeader(ownRate with {ContractDiscount=23.001d})));
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(discountHeader,MatchingHeader(inherited with {DiscountOverride=true})));
        Assert.True(SqlActExtraCommand.CanDeleteSpecialEmpty(MatchingHeader(ownRate with {Discount=0d})));
        foreach(var unsupported in new[]{
            inherited with {Discount=changedRate}, ownRate with {ManualTotalCents=1},
            ownRate with {Discount=100.001d}, ownRate with {ContractDiscount=100.001d},
            ownRate with {Discount=-0.001d}, ownRate with {ContractDiscount=-0.001d}})
            Assert.False(SqlActExtraCommand.CanDeleteSpecialEmpty(MatchingHeader(unsupported)));
        Assert.True(SqlActExtraCommand.CanDeleteSpecialEmpty(MatchingHeader(scope with {Discount=-0d})));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Header=MatchingHeader(haveDs:false)}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {SpecialRequisites=null}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Positions=[empty],Lines=[zero]}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Header=MatchingHeader(scope with {Discount=1})}));
        Assert.Throws<SqlWriteDependencyException>(()=>Delete(original with {Header=MatchingHeader(scope with {GrossAdjustmentCents=1})}));
    }

    [Theory]
    [InlineData("",0L)]
    [InlineData("",134567L)]
    [InlineData("dns",100000000000000L)]
    public void ManualPayableDeletesOnlyProvenPrivateEmptyWithoutTouchingFinancialFields(string form,long cents)
    {
        const System.Reflection.BindingFlags access=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var date=new DateTime(2026,12,16);
        var scope=new SqlActChargeOriginal.Scope(Guid.NewGuid(),1,2,3,"v1","C",form,"1",date,date,date,"sum","main",
            null,"",null,false,DiscountOverride:true,ManualTotalCents:cents,ContractDiscount:23d,
            SpecialForm:form.Length==0?null:SqlActChargeOriginal.RequireSpecialForm(form,9,form,"{}",20d,true));
        SqlActChargeOriginal Header(SqlActChargeOriginal.Scope identity,double vat=20d,bool rowsExact=true)
        {
            var h=(SqlActChargeOriginal)typeof(SqlActChargeOriginal).GetConstructors(access).Single().Invoke([
                identity,4L,SqlActChargeField.Pnr,SqlWriteValue.From(7.5d),true,
                new[] {SqlWriteValue.From(9d),SqlWriteValue.From(4d)},null,((long?)BitConverter.DoubleToInt64Bits(vat),(bool?)rowsExact)]);
            typeof(SqlActChargeOriginal).GetProperty("NativeRequisites",access)!.SetValue(h,new byte[]?[] { null, [], [65,0] });
            return h;
        }
        var zero=Shared with { Shared=false, Qty=0d, RemainingQty=0d, CanonicalNew=true, SystemId=5 };
        var paid=zero with {Id=11,Extra=false,Qty=1d};
        var own=Own with {Qty=0d};
        var paidLine=Own with {Id=12,PositionId=paid.Id,Qty=1d};
        var original=new SqlActExtraCommand.Original(Header(scope),5,"system",4d,9d,[zero,paid],[own,paidLine],[],
            LinkedDeletionTarget:zero.Id,ProtectedDeletion:new(0,"empty"))
        {
            AllowDeletionFinancialMetadata=true,
            SpecialRequisites=form.Length==0?null:new SqlActQuantityCommand.SpecialWorkWitness(SqlWriteValue.From(null),SqlWriteValue.From(""),SqlWriteValue.From("A"))
        };
        bool Admitted(SqlActExtraCommand.Original o)=>SqlActExtraCommand.CanDeleteSavedManualEmpty(o,zero.Id);
        SqlActExtraCommand Delete(SqlActExtraCommand.Original o)=>SqlActExtraCommand.Delete(Guid.NewGuid().ToString("N"),o,zero.Id,Guid.NewGuid(),Guid.NewGuid());
        Assert.True(Admitted(original));
        var command=Delete(original);
        Assert.True(command.IsDeletion);
        Assert.False(command.SupportsStructuralHistory);
        Assert.Equal(zero.Id,command.SpecialEmptyDeletionPositionId);
        Assert.Equal(2,command.Intent.Changes.Count);
        Assert.All(command.Intent.Changes,c=>Assert.Equal("extra_exists",c.Target.Field));
        Assert.Contains(command.Intent.Expectations,e=>e.Target.Field=="manual_total_cents" && e.Expected.MatchesNative(cents));
        Assert.True(SqlActExtraCommand.SameSpecialEmptyHeader(original.Header,Header(scope)));
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(original.Header,Header(scope,vat:22d)));
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(original.Header,Header(scope,rowsExact:false)));
        Assert.False(SqlActExtraCommand.SameSpecialEmptyHeader(original.Header,Header(scope with {ManualTotalCents=cents==0?1:0})));
        foreach(var changed in new[]{scope with {Signed=true},scope with {Discount=0.01d},scope with {DiscountOverride=false},
            scope with {DocumentKind="dop",BaseContractId=2},scope with {ManualTotalCents=-1},scope with {ManualTotalCents=100000000000001L},
            scope with {SmrMode="pos"},scope with {SmrBySystem=true},scope with {SectionJson="{}"},scope with {ExplicitGroup="linked"},
            scope with {GrossAdjustmentCents=1}})
            Assert.False(Admitted(original with {Header=Header(changed)}));
        foreach(var changed in new[]{original with {Positions=[zero with {Shared=true},paid]},
            original with {Positions=[zero with {RetainOnDelete=true},paid]},original with {ProtectedDeletion=new(1,"procurement")},
            original with {Lines=[own with {Qty=1d},paidLine]},original with {Lines=[own,paidLine with {Formula="@7"}]},
            original with {Lines=[own]},original with {Smr=Math.BitIncrement(4d)},original with {Transport=8d},
            original with {PeerLines=[SignedPeer]},original with {AllowDeletionChildStage=true}})
        {
            Assert.False(Admitted(changed));
            Assert.Throws<SqlWriteDependencyException>(()=>Delete(changed));
        }
    }

    [Fact]
    public void EmptyExtraMenuUsesTheConfirmedSingleRowDeleteNotQuantityEditing()
    {
        var ui = AppResourceSource.ReadSource("ActsEditorView.xaml.cs");
        var route = ui.Split("private async void ClearSelected_Click(", StringSplitOptions.None)[1]
            .Split("var scopedStates=", StringSplitOptions.None)[0];
        Assert.Contains("scopedSelection is [var empty]", route);
        Assert.Contains("SequenceEqual(scopedSelection)", route);
        Assert.Contains("await DeleteScopedExtraAsync(empty,scopedTarget,SameEmptySelection);", route);
        var menu = ui.Split("bool CanExtraDelete()", StringSplitOptions.None)[1].Split("var rest =", StringSplitOptions.None)[0];
        Assert.Contains("CanRead()", menu);
        Assert.Contains("ScopedExtraRowAvailable(hit) ||", menu);
        Assert.Contains("menuRows is [var selected] && ReferenceEquals(selected,hit) && CanDeleteSavedEmptyExtra(hit)",menu);
        var scoped = AppResourceSource.ReadSource("ActsEditorView.ScopedWrites.cs");
        var delete = scoped.Split("private async Task DeleteScopedExtraAsync(", StringSplitOptions.None)[1]
            .Split("private static ScopedActInputs ReadScopedActInputs", StringSplitOptions.None)[0];
        var busy = delete.IndexOf("if(_scopedExtraDeletePreparing) return;", StringComparison.Ordinal);
        var own = delete.IndexOf("_scopedExtraDeletePreparing=true;", StringComparison.Ordinal);
        var attempt = delete.IndexOf("try", StringComparison.Ordinal);
        var basis = delete.IndexOf("var basis=", StringComparison.Ordinal);
        var submit = delete.IndexOf("await SubmitScopedExtraAsync(", StringComparison.Ordinal);
        var release = delete.IndexOf("finally { _scopedExtraDeletePreparing=false; }", StringComparison.Ordinal);
        Assert.True(busy >= 0 && own > busy && attempt > own && basis > attempt && submit > basis && release > submit);
        var current = delete.Split("bool CurrentTarget()=>", StringSplitOptions.None)[1]
            .Split("if(!CurrentTarget()", StringSplitOptions.None)[0];
        Assert.DoesNotContain("_scopedExtraDeletePreparing", current);
        Assert.Contains("CanDeleteSavedEmptyExtra(row)", current);
        Assert.Contains("if(!CurrentTarget() || !GridEditInteraction.TryCommitEditor(ActGrid) || !CurrentTarget()) return;", delete);
        Assert.Contains("NativeLineBits:(0L,_,0L)", scoped);
        Assert.Contains("sheet.Positions.Any(IsSavedEmptyExtra)", scoped);
        Assert.Contains("Удаление нельзя отменить.", delete);
        Assert.True(delete.IndexOf("SqlActExtraCommand.Delete(", StringComparison.Ordinal) <
            delete.IndexOf("Confirm(", StringComparison.Ordinal));
        Assert.True(delete.IndexOf("Confirm(", StringComparison.Ordinal) <
            delete.IndexOf("SubmitScopedExtraAsync(command", StringComparison.Ordinal));
    }

    [Fact]
    public void LinkedDeletionRequiresExplicitValidatedReferenceMode()
    {
        var own=Own with {Formula="@12*2"};
        var peer=SignedPeer with {Line=SignedPeer.Line with {Formula="@13*3"}};
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared,own,[peer]));
        SqlActExtraCommand.RequireExactDeletionQuantity(Shared,own,[peer],linkedReferencesVerified:true);
        var sources=new HashSet<long>{12,13};
        GmcSmeta.Core.Domain.ActQuantityFormulas.RequireAllowedStoredReferences(own.Formula,sources);
        GmcSmeta.Core.Domain.ActQuantityFormulas.RequireAllowedStoredReferences(peer.Line.Formula,sources);
        Assert.Throws<InvalidOperationException>(()=>
            GmcSmeta.Core.Domain.ActQuantityFormulas.RequireAllowedStoredReferences("@7+1",sources));
        Assert.Throws<InvalidOperationException>(()=>
            GmcSmeta.Core.Domain.ActQuantityFormulas.RequireAllowedStoredReferences("@12**2",sources));
    }

    [Fact]
    public void LinkedDeletionUsesNativeSumRatherThanRoundingEachFormulaLine()
    {
        var own=Own with {Qty=0.123456499999d,Formula="@12/3"};
        var peer=SignedPeer with {Line=SignedPeer.Line with {Qty=0.234567499999d,Formula="@13/3"}};
        var position=Shared with {Qty=0.358024d,RemainingQty=0.234567d};
        SqlActExtraCommand.RequireExactDeletionQuantity(position,own,[peer],linkedReferencesVerified:true);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(position with {Qty=0.358023d},own,[peer],linkedReferencesVerified:true));
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(position,own,[peer]));
        SqlActExtraCommand.RequireExactDeletionQuantity(
            position with {Shared=false,Qty=own.Qty,RemainingQty=0d},own,[],linkedReferencesVerified:true);
    }

    [Fact]
    public void ProtectedPositionIsRetainedOnlyWithExactAuthorizedEvidence()
    {
        var position=Shared with {Unsafe=true,RetainOnDelete=true,Shared=false,Qty=4d,RemainingQty=0d};
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(position,Own,[]));
        SqlActExtraCommand.RequireExactDeletionQuantity(position,Own,[],retainProtectedReferences:true);
        Assert.Throws<SqlWriteDependencyException>(()=>
            SqlActExtraCommand.RequireExactDeletionQuantity(position with {RetainOnDelete=false},Own,[],
                retainProtectedReferences:true));
    }

    [Fact]
    public void RecalculatedDeletionPlanDistinguishesOrdinaryLineAndRetainedOrDeletedExtras()
    {
        var ordinary=Shared with {Id=11,Extra=false,Shared=false,Qty=20,RemainingQty=0,SystemId=3};
        var ordinaryLine=Own with {Id=12,PositionId=11,Formula="@99*0"};
        var privateExtra=Shared with {Id=13,Shared=false,Qty=4,RemainingQty=0,SystemId=5};
        var privateLine=Own with {Id=14,PositionId=13,Formula="@99*0"};
        var shared=Shared with {SystemId=7};
        var retained=shared with {Qty=6d};
        var evidence=new SqlActExtraCommand.FormulaDeletionEvidence(
            [shared,ordinary,privateExtra],[SignedPeer],[8,12,14],null);
        var plan=new SqlActExtraCommand.FormulaDeletionPlan(
            [new(ordinaryLine,ordinary,0m,ordinary),new(privateLine,privateExtra,0m,null),
             new(Own,shared,0m,retained)],evidence);
        Assert.Null(plan.ExpectedLine(ordinaryLine));
        Assert.Equal(ordinary,plan.ExpectedPosition(ordinary));
        Assert.Null(plan.ExpectedPosition(privateExtra));
        Assert.Equal(retained,plan.ExpectedPosition(shared));
        var changes=plan.Changes().ToArray();
        Assert.Equal(5,changes.Length);
        Assert.Contains(changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==7 &&
            c.Target.Field=="qty" && Equals(c.Desired.Value,6d));
        Assert.DoesNotContain(changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==11);
        Assert.Contains(changes,c=>c.Target.Entity==SqlWriteEntity.Position && c.Target.Id==13 &&
            c.Target.Field=="extra_exists" && Equals(c.Desired.Value,false));
        Assert.Equal(2,plan.Scopes().Count());
        var positive=new SqlActExtraCommand.FormulaDeletionPlan(
            [new(ordinaryLine,ordinary,1.25m,ordinary)],evidence);
        Assert.Equal(ordinaryLine with {Qty=1.25d},positive.ExpectedLine(ordinaryLine));
        Assert.Equal(1.25d,positive.Changes().Single().Desired.Value);
    }

    [Fact]
    public void DeleteRefusesUnsafeLinksWrongAggregateAndAmbiguousPeerSet()
    {
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared with { Unsafe = true }, Own, [SignedPeer]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared with { Qty = 11d }, Own, [SignedPeer]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared with { RemainingQty = Math.BitIncrement(6d) }, Own, [SignedPeer]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared, Own, [SignedPeer, SignedPeer]));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlActExtraCommand.RequireExactDeletionQuantity(Shared, Own, []));
    }
    [Fact]
    public void DecimalProofAcceptsNativeSqlRoundedSumButRejectsUnroundedFloatAndEmptyOwnQty()
    {
        var a = SignedPeer with { Line = SignedPeer.Line with { Qty = 0.1d } };
        var b = SignedPeer with { ActId = 11, Line = SignedPeer.Line with { Id = 12, Qty = 0.2d } };
        var own = Own with { Qty = 0.1d };
        var exact = Shared with { Qty = 0.4d, RemainingQty = 0.3d };
        SqlActExtraCommand.RequireExactDeletionQuantity(exact, own, [a,b]);
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.RequireExactDeletionQuantity(
            exact with { RemainingQty = 0.1d + 0.2d }, own, [a,b]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.RequireExactDeletionQuantity(
            exact with { Shared = false, Qty = 0d, RemainingQty = 0d }, own with { Qty = 0d }, []));
    }

    [Fact]
    public void PrivateExtraPositiveFormulaPlanUpdatesExactAggregateAndRejectsStaleOrLinkedInput()
    {
        var position = Shared with
        {
            Id = 20, Order = 0, Qty = 2d, Price = 15d, Shared = false, RemainingQty = 0d, SystemId = 5
        };
        var line = Own with { Id = 21, PositionId = 20, Qty = 2d, Formula = "=1+1" };
        var evidence = new SqlActExtraCommand.FormulaDeletionEvidence([position], [], [21], null);
        var sources = new HashSet<long> { 12 };
        var plan = SqlActExtraCommand.BuildFormulaPlan([line], sources,
            [(20, 3.5m, "=1.5+2", true)], evidence);
        var edit = Assert.Single(plan.Edits);
        Assert.Equal(20, edit.Position.Id);
        Assert.Equal(3.5m, edit.Quantity);
        Assert.Equal("=1.5+2", edit.DesiredFormula);
        var afterLine = Assert.IsType<SqlActExtraCommand.Line>(plan.ExpectedLine(line));
        Assert.Equal(3.5d, afterLine.Qty);
        Assert.Equal("=1.5+2", afterLine.Formula);
        Assert.Equal(3.5d, plan.ExpectedPosition(position)!.Qty);
        var changes = plan.Changes().ToArray();
        Assert.Equal(3, changes.Length);
        Assert.Contains(changes, c => c.Target.Entity == SqlWriteEntity.ActLine && c.Target.Id == 21 &&
            c.Target.Field == "qty" && Equals(c.Desired.Value, 3.5d));
        Assert.Contains(changes, c => c.Target.Entity == SqlWriteEntity.ActLine && c.Target.Id == 21 &&
            c.Target.Field == "qty_formula" && Equals(c.Desired.Value, "=1.5+2"));
        Assert.Contains(changes, c => c.Target.Entity == SqlWriteEntity.Position && c.Target.Id == 20 &&
            c.Target.Field == "qty" && Equals(c.Desired.Value, 3.5d));
        plan.RequireAfter(new SqlActExtraCommand.FormulaDeletionEvidence(
            [position with { Qty = 3.5d }], [], [21], null));
        Assert.Throws<InvalidDataException>(() => plan.RequireAfter(new SqlActExtraCommand.FormulaDeletionEvidence(
            [position with { Qty = 3.6d }], [], [21], null)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.BuildFormulaPlan(
            [line], sources, [(20, 3.5m, "=1.5+2", true)],
            evidence with { Positions = [position with { Qty = 2.1d }] }));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.BuildFormulaPlan(
            [line], sources, [(20, 3.5m, "@99*1.5", true)], evidence));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.BuildFormulaPlan(
            [line], sources, [(20, 3.5m, "=1.5+2", false)], evidence));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.BuildFormulaPlan(
            [line], sources, [(20, 3.5m, "=1.5+2", true)],
            evidence with { Positions = [position with { Shared = true }] }));
    }

    [Fact]
    public void PrivateExtraOwnInversePlanRestoresUnroundedNativeAggregateAndFormula()
    {
        const double native = 4.0000001d;
        var position = Shared with
        {
            Id = 30, Order = 0, Qty = native, Price = 15d, Shared = false, RemainingQty = 0d, SystemId = 5
        };
        var line = Own with { Id = 31, PositionId = 30, Qty = native, Formula = "=4.0000001" };
        var evidence = new SqlActExtraCommand.FormulaDeletionEvidence([position], [], [31], null);
        var plan = SqlActExtraCommand.BuildFormulaPlan([line], new HashSet<long>(),
            [(30, 4.0000001m, "=2+2.0000001", true)], evidence,
            restoredPrivateAggregates: new Dictionary<long, double> { [30] = native });
        var edit = Assert.Single(plan.Edits);
        Assert.Equal(native, edit.RestoredPrivateAggregate);
        Assert.Equal(native, plan.ExpectedPosition(position)!.Qty);
        Assert.Equal("=2+2.0000001", plan.ExpectedLine(line)!.Formula);
        Assert.Contains(plan.Changes(), c => c.Target.Entity == SqlWriteEntity.ActLine &&
            c.Target.Id == 31 && c.Target.Field == "qty_formula" &&
            Equals(c.Desired.Value, "=2+2.0000001"));
    }

    [Fact]
    public void SharedExtraPositiveFormulaPlanPreservesSignedPeersAndRecomputesAggregate()
    {
        var shared = Shared with
        {
            Id = 40, Order = 0, Qty = 12.75d, Price = 15d, Shared = true, RemainingQty = 8.625d, SystemId = 5
        };
        var own = Own with { Id = 41, PositionId = 40, Qty = 4.125d, Formula = "=3+1.125" };
        var signedPeer = new SqlActExtraCommand.PeerLine(11, 1, true, new(61, 40, 6.125d, "=6+0.125", 15d, 0d));
        var plainPeer = new SqlActExtraCommand.PeerLine(12, 1, false, new(62, 40, 2.5d, "", 15d, 0d));
        var evidence = new SqlActExtraCommand.FormulaDeletionEvidence(
            [shared], [signedPeer, plainPeer], [41], null);
        var plan = SqlActExtraCommand.BuildFormulaPlan([own], new HashSet<long> { 50 },
            [(40, 4.75m, "=4.75", true)], evidence);
        var edit = Assert.Single(plan.Edits);
        Assert.Equal(40, edit.Position.Id);
        Assert.Equal("=4.75", edit.DesiredFormula);
        var afterPosition = Assert.IsType<SqlActExtraCommand.Position>(plan.ExpectedPosition(shared));
        Assert.True(afterPosition.Shared);
        Assert.Equal(13.375d, afterPosition.Qty);
        Assert.Equal(8.625d, afterPosition.RemainingQty);
        var afterLine = Assert.IsType<SqlActExtraCommand.Line>(plan.ExpectedLine(own));
        Assert.Equal(4.75d, afterLine.Qty);
        Assert.Equal("=4.75", afterLine.Formula);
        var changes = plan.Changes().ToArray();
        Assert.Equal(3, changes.Length);
        Assert.DoesNotContain(changes, c => c.Target.Entity == SqlWriteEntity.ActLine &&
            c.Target.Id is 61 or 62);
        var after = new SqlActExtraCommand.FormulaDeletionEvidence(
            [shared with { Qty = 13.375d }], [signedPeer, plainPeer], [41], null);
        plan.RequireAfter(after);
        Assert.True(SqlActExtraCommand.SameFormulaEvidence(after,after with {}));
        Assert.False(SqlActExtraCommand.SameFormulaEvidence(after,null));
        foreach(var changed in new[]
        {
            signedPeer with {Line=signedPeer.Line with {Price=Math.BitIncrement(15d)}},
            signedPeer with {Line=signedPeer.Line with {WorkPrice=BitConverter.Int64BitsToDouble(long.MinValue)}}
        })
        {
            var stale=after with {Peers=[changed,plainPeer]};
            Assert.False(SqlActExtraCommand.SameFormulaEvidence(after,stale));
            Assert.Throws<InvalidDataException>(()=>plan.RequireAfter(stale));
        }
        Assert.Throws<InvalidDataException>(() => plan.RequireAfter(after with
        {
            Peers = [signedPeer with { Signed = false }, plainPeer]
        }));
        Assert.Throws<InvalidDataException>(() => plan.RequireAfter(after with
        {
            Peers = [signedPeer with { Line = signedPeer.Line with { Qty = 6.126d } }, plainPeer]
        }));
        Assert.Throws<InvalidDataException>(() => plan.RequireAfter(after with
        {
            Peers = [signedPeer with { Line = signedPeer.Line with { Formula = "=6+0.126" } }, plainPeer]
        }));
    }

    [Fact]
    public void SharedExtraLinkedFormulaPlanPreservesOtherActsAndOwnInverse()
    {
        var before = Shared with
        {
            Id = 50, Order = 0, Qty = 7.125d, Price = 15d, Shared = true, RemainingQty = 3d, SystemId = 7
        };
        var own = Own with { Id = 51, PositionId = 50, Qty = 4.125d, Formula = "@99*0+4.125" };
        var peer = new SqlActExtraCommand.PeerLine(21, 1, true, new(71, 50, 3d, "=3", 15d, 0d));
        var sources = new HashSet<long> { 99 };
        var evidence = new SqlActExtraCommand.FormulaDeletionEvidence([before], [peer], [51], null);
        var plan = SqlActExtraCommand.BuildFormulaPlan([own], sources,
            [(50, 4.75m, "@99*0+4.75", true)], evidence);
        var afterPosition = Assert.IsType<SqlActExtraCommand.Position>(plan.ExpectedPosition(before));
        var afterLine = Assert.IsType<SqlActExtraCommand.Line>(plan.ExpectedLine(own));
        Assert.Equal(7.75d, afterPosition.Qty);
        Assert.Equal(4.75d, afterLine.Qty);
        Assert.Equal("@99*0+4.75", afterLine.Formula);
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.BuildFormulaPlan([own], sources,
            [(50, 4.75m, "@98*0+4.75", true)], evidence));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.BuildFormulaPlan([own], sources,
            [(50, 4.75m, "@99*0+4.75", true)], evidence with { Positions = [before with { Qty = 7.5d }] }));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.BuildFormulaPlan([own], sources,
            [(50, 4.75m, "@99*0+4.75", true)], evidence,
            restoredPrivateAggregates: new Dictionary<long, double> { [50] = 7.5d }));
        Assert.Throws<SqlWriteDependencyException>(() => SqlActExtraCommand.BuildFormulaPlan([own], sources,
            [(50, 4.75m, "=4+0.8", true)], evidence));
        var afterOwn = own with { Qty = 4.75d, Formula = "@99*0+4.75" };
        var afterShared = before with { Qty = 7.75d };
        var undo = SqlActExtraCommand.BuildFormulaPlan([afterOwn], sources,
            [(50, 4.125m, "@99*0+4.125", true)],
            new SqlActExtraCommand.FormulaDeletionEvidence([afterShared], [peer], [51], null));
        Assert.Equal(7.125d, undo.ExpectedPosition(afterShared)!.Qty);
        var restored = Assert.IsType<SqlActExtraCommand.Line>(undo.ExpectedLine(afterOwn));
        Assert.Equal(4.125d, restored.Qty);
        Assert.Equal("@99*0+4.125", restored.Formula);
        undo.RequireAfter(new SqlActExtraCommand.FormulaDeletionEvidence([before], [peer], [51], null));
    }
}
