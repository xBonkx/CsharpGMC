using GmcSmeta.Core.Db;
using static GmcSmeta.Core.Db.SqlServerProcurement;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementObjectReturnTests
{
    private static long Bits(double quantity)=>BitConverter.DoubleToInt64Bits(quantity);
    private static readonly IndependentMovementLedgerRow In=new(81,"in",null,Bits(12.5));
    private static readonly IndependentMovementLedgerRow Out=new(82,"out",null,Bits(7.25));
    private static readonly IndependentMovementLedgerRow Back=new(83,"back",null,Bits(2.125));

    private static bool Prior(IReadOnlyList<IndependentMovementLedgerRow>? rows,long? planned=null)=>
        TryObjectReturnPrior(planned??Bits(15),rows,out _,out _,out _,out _,out _);

    [Fact]
    public void OneExactIndependentArrivalAndIssueAreTheOnlySupportedReturnBasis()
    {
        Assert.True(TryObjectReturnPrior(Bits(15),[Out,In],out var arrival,out var issue,out var qty,out var received,out var issued));
        Assert.Equal(In,arrival);Assert.Equal(Out,issue);
        Assert.Equal(15m,qty);Assert.Equal(12.5m,received);Assert.Equal(7.25m,issued);
        Assert.True(Prior([In,Out]));
        Assert.False(Prior(null));
        Assert.False(TryObjectReturnPrior(null,[In,Out],out _,out _,out _,out _,out _));
        Assert.False(Prior([In]));
        Assert.False(Prior([In,Out,Back]));
        Assert.False(Prior([In,Out with{Id=In.Id}]));
        Assert.False(Prior([In,Out with{Shipment=19}]));
        Assert.False(Prior([In with{Shipment=19},Out]));
        Assert.False(Prior([In,Out with{Kind="out "}]));
        Assert.False(Prior([In,Out with{Kind="back"}]));
        Assert.False(Prior([In,Out with{QuantityBits=Bits(13)}]));
        Assert.False(Prior([In,Out with{QuantityBits=Bits(0)}]));
        Assert.False(Prior([In,Out with{QuantityBits=Bits(double.NaN)}]));
        Assert.False(Prior([In,Out with{QuantityBits=Bits(Math.BitIncrement(7.25))}]));
        Assert.False(Prior([In,Out],Bits(10)));
        Assert.False(Prior([In,Out],Bits(double.PositiveInfinity)));
        Assert.False(MatchesNextReceiptLedger([In,Out],In,Out)); // no accidental second-arrival admission
    }

    [Fact]
    public void ReturnAndOwnInversePreserveBothPhysicalOriginalRowsExactly()
    {
        Assert.True(MatchesObjectReturnLedger([Out,In],In,Out,null));
        Assert.True(MatchesObjectReturnLedger([Out,Back,In],In,Out,Back));
        var all=Back with{QuantityBits=Out.QuantityBits};
        Assert.True(MatchesObjectReturnLedger([In,Out,all],In,Out,all));
        Assert.False(MatchesObjectReturnLedger([In,Out,Back],In,Out,null));
        Assert.False(MatchesObjectReturnLedger([In,Out],In,Out,Back));
        Assert.False(MatchesObjectReturnLedger([In,Out,Back,Back with{Id=84}],In,Out,Back));
        Assert.False(MatchesObjectReturnLedger([In,Out with{QuantityBits=Bits(7)},Back],In,Out,Back));
        Assert.False(MatchesObjectReturnLedger([In with{Id=84},Out,Back],In,Out,Back));
        Assert.False(MatchesObjectReturnLedger([In,Out with{Shipment=19},Back],In,Out,Back));
        var over=Back with{QuantityBits=Bits(7.250001)};
        Assert.False(MatchesObjectReturnLedger([In,Out,over],In,Out,over));
        var linked=Back with{Shipment=19};
        Assert.False(MatchesObjectReturnLedger([In,Out,linked],In,Out,linked));
        Assert.False(MatchesObjectReturnLedger([In,Out,Back with{Id=Out.Id}],In,Out,Back with{Id=Out.Id}));
        Assert.False(MatchesObjectReturnLedger([In,Out,Back with{Kind="in"}],In,Out,Back with{Kind="in"}));
    }

    [Fact]
    public void StandaloneReturnUsesSameFiveAbsenceRangesWithoutWideningShipmentFix()
    {
        var ranges=new Dictionary<int,string>{{1,"stage"},{2,"source"},{3,"parent"},{4,"actLine"},{5,"act"}};
        var indexes=new SqlServerShipments.DraftFixIndexes(new(new("lines","shipmoves"),"stock"),ranges);
        var fix=SqlServerShipments.DraftFixOwnerSql(indexes,1,true);
        var ordinary=SqlServerShipments.OrdinaryMovementOwnerSql(ranges,1,true,standaloneKp:true);
        const string main="CONVERT(varbinary(128),c.kind) IN(CONVERT(varbinary(128),N'main'),CONVERT(varbinary(128),N'dop'))";
        const string kp="CONVERT(varbinary(128),c.kind)=CONVERT(varbinary(128),N'kp')";
        Assert.Contains(main,fix);Assert.DoesNotContain(kp,fix);
        Assert.Equal(fix.Replace(main,kp,StringComparison.Ordinal),ordinary);
        foreach(var guard in new[]{"p.parent_id IS NULL","p.stage_src IS NULL","c.stage_of IS NULL","c.stage_rest=0",
            "c.agreement_id IS NULL","c.locked=0","x.stage_of=c.id","x.stage_src=p.id","x.parent_id=p.id",
            "x.position_id=p.id","x.contract_id=c.id AND (x.signed<>0 OR x.signed IS NULL)","HOLDLOCK"})
            Assert.Contains(guard,ordinary);
        Assert.DoesNotContain("HOLDLOCK",SqlServerShipments.OrdinaryMovementOwnerSql(ranges,1,false,true));
    }

    [Fact]
    public void NewReturnKeepsProtectedGeneratedReceiptAndSharedMutationPath()
    {
        var session=Guid.NewGuid();var epoch=Guid.NewGuid();
        var intent=new SqlWriteIntent(Guid.NewGuid(),session,OwnedFirstReceipt.ObjectReturnFixtureKind,
            [new(new(SqlWriteEntity.Position,13,"procurement_object_return"),SqlWriteValue.From(null),SqlWriteValue.From(new string('A',64)))],
            protocolEpoch:epoch);
        var proof=new OwnedFirstReceipt.Proof(83,101,new string('B',64));
        const string nonce="abcdef0123456789abcdef0123456789";
        var payload=OwnedFirstReceipt.EncodeProof(intent,nonce,proof);
        Assert.Equal(proof,OwnedFirstReceipt.DecodeProof(payload,new(intent),nonce));
        var unrelated=new SqlWriteIntent(Guid.NewGuid(),session,OwnedFirstReceipt.ObjectReturnFixtureKind,intent.Changes,protocolEpoch:epoch);
        Assert.Throws<InvalidDataException>(()=>OwnedFirstReceipt.DecodeProof(payload,new(unrelated),nonce));
        Assert.Throws<InvalidDataException>(()=>OwnedFirstReceipt.DecodeProof(payload,new(intent),"0123456789abcdef0123456789abcdef"));
        Assert.DoesNotContain(OwnedFirstReceipt.ObjectReturnFixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(OwnedFirstReceipt.ObjectReturnFixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        var source=Source("SqlServerProcurement.ObjectReturn.cs");
        Assert.Contains("IsObjectReturnEnabled(conn,tx)",source);
        Assert.Contains("RequireStandaloneMovementOwner",source);
        Assert.Contains("NativeReceiptQuantity(issueLedger.QuantityBits",source);
        Assert.Contains("MatchesObjectReturnLedger(ReadReceiptStock",source);
        Assert.Contains("boundedText:true",source);
        Assert.Contains("a==arrival && b==issue",source);
        Assert.Contains("owner.SameOwnership(current)",source);
        Assert.Contains("ReferenceEquals(basis,displayed)",source);
        Assert.DoesNotContain("SqlWriteExecutor.Execute",source);
        Assert.DoesNotContain("tx.Commit(",source);
        var writer=Source("SqlServerProcurement.FirstReceiptWrite.cs");
        Assert.Contains("ApplyIndependentMovementBatch(conn,tx,ContractId,[row],MovementKind",writer);
        Assert.Contains("ApplyIndependentMovementDeletion(conn,tx,ContractId,PositionId,move",writer);
        var record=writer.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        Assert.True(record>=0);
        Assert.Contains("VerifyIndependentMovementBatch(conn,tx,ContractId,1,MovementKind",writer[record..]);
        Assert.Contains("RequireReceiptStock(conn,tx,IsUndo ? null : Ledger(proof));",writer[record..]);
        Assert.Contains("ReadProtected(conn,tx,new(intent),default)!=proof",writer[record..]);
        Assert.Contains("objectIssue:objectIssue",writer);
    }

    private static string Source(string file)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",file));
    }
}
