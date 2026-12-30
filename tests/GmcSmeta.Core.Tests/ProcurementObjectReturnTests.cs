using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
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

    [Theory]
    [InlineData("402E000000000000",15d)]
    [InlineData("4029000000000000",12.5d)]
    [InlineData("401D000000000000",7.25d)]
    public void EqualRawNativePositionWitnessesAreNotComparedToTypedIeeeBits(string sqlBinary,double value)
    {
        // Observed SQL FLOAT binary(8) bytes are packed by the existing
        // MovementMutationOriginal reader as a host Int64. Never reinterpret
        // that opaque fingerprint as the typed ReadPlannedQuantity result.
        var raw=BitConverter.ToInt64(Convert.FromHexString(sqlBinary));
        var typed=Bits(value);
        Assert.Equal(sqlBinary,unchecked((ulong)typed).ToString("X16"));
        if(BitConverter.IsLittleEndian)Assert.NotEqual(typed,raw);
        var basis=(ParentId:(long?)null,StageSource:(long?)null,Outside:(long?)0,QuantityBits:(long?)raw);
        Assert.True(SameOrdinaryObjectReturnPositionBasis(basis,basis));
        Assert.False(SameOrdinaryObjectReturnPositionBasis(basis,(null,null,0L,raw^1)));
        Assert.False(SameOrdinaryObjectReturnPositionBasis(basis,(null,null,0L,null)));
        Assert.False(SameOrdinaryObjectReturnPositionBasis((null,null,0L,null),(null,null,0L,null)));
        Assert.False(SameOrdinaryObjectReturnPositionBasis((1L,null,0L,raw),(1L,null,0L,raw)));
        Assert.False(SameOrdinaryObjectReturnPositionBasis((null,1L,0L,raw),(null,1L,0L,raw)));
        Assert.False(SameOrdinaryObjectReturnPositionBasis((null,null,1L,raw),(null,null,1L,raw)));
        Assert.False(SameOrdinaryObjectReturnPositionBasis((null,null,null,raw),(null,null,null,raw)));
    }

    [Fact]
    public void TypedPlannedQuantityRemainsExactInSameSnapshotAndHeldWriteBeforeAndAfterDml()
    {
        var source=Source("SqlServerProcurement.ObjectReturn.cs");
        static void InOrder(string text,params string[] strings)
        {
            var offset=0;
            foreach(var value in strings)
            {
                var at=text.IndexOf(value,offset,StringComparison.Ordinal);
                Assert.True(at>=0,$"Missing exact ordered quantity safeguard: {value}");
                offset=at+value.Length;
            }
        }
        InOrder(source,"return SqlFeedSnapshot.RunOwnedSchema32Async",
            "OwnedFirstReceipt.ReadPlannedQuantity(conn,tx,position)",
            "TryObjectReturnPrior(bits,ReadReceiptStock",
            "native.Qty!=quantity","RetainedObjectIssue.Capture(conn,tx,original,bits!.Value,arrival,issue)");
        InOrder(source,"SqlFeedSnapshot.RequireSnapshot(conn,tx)",
            "ReadMovementMutationOriginal(conn,tx,checked((int)owner.ContractId),owner.PositionId,arrival.Id,lockRows:false,boundedText:true)",
            "ReadMovementMutationOriginal(conn,tx,checked((int)owner.ContractId),owner.PositionId,issue.Id,lockRows:false,boundedText:true)");
        Assert.Contains("SameOrdinaryObjectReturnPositionBasis(arrival.PositionBasis,issue.PositionBasis)",source);
        Assert.Contains("a==arrival && b==issue",source);
        Assert.Contains("movement.PositionBasis.QuantityBits",source); // opaque original digest unchanged
        Assert.DoesNotContain("native.PositionBasis.QuantityBits==planned",source);
        var writer=Source("SqlServerProcurement.FirstReceiptWrite.cs");
        InOrder(writer,"public void Validate(SqlConnection","dbo.positions p WITH(UPDLOCK,HOLDLOCK)",
            "RequirePlannedQuantity(conn,tx)","RequireReceiptStock(conn,tx,Ledger(proof))",
            "SqlWriteReceiptStore.Record(conn,tx,intent,receipt)","RequirePlannedQuantity(conn,tx)",
            "RequireReceiptStock(conn,tx,IsUndo ? null : Ledger(proof))",
            "internal Acknowledgement ReadAcknowledgement(","RequirePlannedQuantity(conn,tx)",
            "matches=MatchesReceiptStock(conn,tx");
        Assert.Contains("ReadPlannedQuantity(conn,tx,PositionId)!=plannedQuantityBits",writer);
        Assert.Contains("basis.QuantityBytes is { } bytes ? BitConverter.ToInt64(bytes) : null",
            Source("SqlServerProcurement.Movements.cs")); // legacy equality and raw digest unchanged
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
        Assert.Equal(SqlWriteGeneratedIds.PayloadBytes(1)+sizeof(long)+32,payload.Length);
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

    private sealed class WrongReturnAdapter : ISqlWriteAdapter
    {
        public string Kind=>OwnedFirstReceipt.ObjectReturnFixtureKind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)=>throw new NotSupportedException();
        public void Validate(SqlConnection cn,SqlTransaction tx,SqlWriteIntent intent)=>throw new NotSupportedException();
        public SqlWriteReceipt Apply(SqlConnection cn,SqlTransaction tx,SqlWriteIntent intent)=>throw new NotSupportedException();
    }

    private static SqlProcurementFieldOriginal Original(Guid epoch)
    {
        // Use the ordinary original decoder, rather than duplicating its
        // dependence list in the assertion or inventing a retained issue.
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        foreach(var type in types)table.Columns.Add("c"+table.Columns.Count,type);
        table.Rows.Add(epoch,8L,18L,"material A","m",DBNull.Value,"","KP","System","kp");
        using var reader=table.CreateDataReader();
        Assert.True(reader.Read());
        var identity=new SqlNoteWriteBaseline(reader,17,11,schema32Fixture:true);
        var owner=new SqlSectionIdentity(17,18,epoch,"kp","kp",4L,null,null,"",null,null,null,false,true);
        return new(identity,90,SqlProcurementField.Note,SqlWriteValue.From("old note"),null,legalOwner:owner,legalOutOfKp:false);
    }

    [Fact]
    public void ReturnAdmissionRequiresEntireExactStandaloneIntentAndOwnInverseSource()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var original=Original(epoch);
        SqlWriteExpectation Position(string field,object value)=>new(new(SqlWriteEntity.Position,11,field),SqlWriteValue.From(value));
        var dependencies=original.Dependencies().Append(Position("procurement_receipt_planned_qty",Bits(15)))
            .Append(Position("procurement_return_basis",new string('A',64))).ToArray();
        var target=new SqlWriteTarget(SqlWriteEntity.Position,11,"procurement_object_return");
        var amount=SqlWriteValue.From(new string('B',64));var empty=SqlWriteValue.From(null);
        var source=Position("procurement_receipt_source",new string('C',64));
        SqlWriteIntent Intent(IEnumerable<SqlWriteExpectation> expected,bool undo=false,Guid? group=null,bool hasEpoch=true)=>
            new(Guid.NewGuid(),session,OwnedFirstReceipt.ObjectReturnFixtureKind,
                [new(target,undo?amount:empty,undo?empty:amount)],expected,atomicGroupId:group,protocolEpoch:hasEpoch?epoch:null);
        var add=Intent(dependencies);
        var inverse=Intent(dependencies.Append(source),undo:true);
        var redo=Intent(dependencies.Append(source));
        Assert.Equal(27,add.Expectations.Count);
        Assert.Equal(28,inverse.Expectations.Count);
        foreach(var exact in new[]{add,inverse,redo})
        {
            Assert.True(OwnedFirstReceipt.HasExactObjectReturnIntentShape(exact));
            exact.RequireDurableTargets();
        }
        foreach(var invalid in new[]{Intent(dependencies,true),Intent(dependencies,group:Guid.NewGuid()),
            Intent(dependencies,hasEpoch:false),Intent(dependencies.Where(d=>d.Target.Field!="procurement_return_basis")),
            Intent(dependencies.Select(d=>d.Target.Field=="agreement_id"?d with{Expected=SqlWriteValue.From(7L)}:d)),
            Intent(dependencies.Select(d=>d.Target.Field=="procurement_id"?d with{Expected=SqlWriteValue.From(91L)}:d)),
            Intent(dependencies.Select(d=>d.Target.Field=="procurement_receipt_planned_qty"?d with{Expected=SqlWriteValue.From(Bits(double.NaN))}:d)),
            Intent(dependencies.Append(Position("procurement_receipt_source","invalid")))})
        {
            Assert.False(OwnedFirstReceipt.HasExactObjectReturnIntentShape(invalid));
            Assert.Throws<SqlWriteDependencyException>(invalid.RequireDurableTargets);
        }
        var fake=new WrongReturnAdapter();
        const string nonce="abcdef0123456789abcdef0123456789";
        Assert.False(OwnedFirstReceipt.MatchesObjectReturnBinding(add,fake,nonce));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(add.Kind,fake));
        Assert.Throws<ArgumentException>(()=>SqlWriteExecutor.Prepare(add,fake));
        var ordinary=new OwnedFirstReceipt(nonce,original,new(11,2.125m),Bits(15),null,"","","operator",session,Guid.NewGuid());
        Assert.False(OwnedFirstReceipt.MatchesObjectReturnBinding(add,ordinary,nonce));
    }

    [Fact]
    public void ReturnKindHasOneSeparateEnabledOnlyFlagAndStandardGeneratedRecoveryFence()
    {
        var kind=OwnedFirstReceipt.ObjectReturnFixtureKind;
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind+" "));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        foreach(var guidRuntime in new[]{false,true})
        {
            using var manifest=new SqlCommand();
            var sql=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(manifest,guidRuntime);
            Assert.Equal(kind,manifest.Parameters["@manifestObjectReturnKind"].Value);
            // Three legacy-independent native letter extensions precede the
            // tail in GUID v2, so the exact previous DATE/pair flags remain.
            var index=guidRuntime?63:60;
            Assert.Contains("protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@manifestObjectReturnKind) AND "+
                "CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestObjectReturnKind) THEN 1 ELSE 0 END) AS k"+index,sql);
            Assert.Contains($" + CASE WHEN flags.k{index}=1 THEN 1 ELSE 0 END",sql);
            Assert.Contains($" + CASE WHEN flags.k{index-1}=1 THEN 1 ELSE 0 END",sql); // prior DATE
        }
        using var recovery=new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(recovery,kind);
        Assert.Equal(kind,recovery.Parameters["@generatedFenceKind"].Value);
        Assert.Equal(kind,recovery.Parameters["@manifestObjectReturnKind"].Value);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@generatedFenceKind)",recovery.CommandText);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@generatedFenceKind)",recovery.CommandText);
        Assert.Contains(SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql,recovery.CommandText);
    }

    [Theory]
    [InlineData(true,0,true,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,1,true,true,true,"READY","METADATA_ONLY")]
    [InlineData(true,1,true,true,false,"INCOMPATIBLE","OBJECT_RETURN_NATIVE_RANGES_NOT_VERIFIED")]
    [InlineData(true,1,true,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,1,false,true,true,"INCOMPATIBLE","TYPED_ADAPTER_NOT_REGISTERED")]
    [InlineData(true,2,true,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,-1,true,true,true,"INCOMPATIBLE","ADAPTER_METADATA_INVALID")]
    [InlineData(false,1,true,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    public void ReturnStatusDoesNotConfuseNativeShapeWithLiveOwnerOrActivation(
        bool installation,int state,bool registered,bool generated,bool shape,string expected,string reason)
    {
        var capability=SqlRuntimeOptionalAdapterStatus.ObjectReturnCapability;
        Assert.True(capability.RequiresGeneratedIdentity);
        Assert.Equal(OwnedFirstReceipt.ObjectReturnFixtureKind,capability.Kind);
        Assert.DoesNotContain(capability,SqlRuntimeOptionalAdapterStatus.Kinds);
        var result=SqlRuntimeOptionalAdapterStatus.Classify(capability,installation,state,registered,generated,objectReturnShape:shape);
        Assert.Equal(expected,result.Status);Assert.Equal(reason,result.Reason);
    }

    [Fact]
    public void ExplicitReturnActivationOnlyUsesExistingReviewedNativeRangesAndExactInstaller()
    {
        var upgrade=Source("SqlRuntimeObjectCreateUpgrade.cs");
        var activation=upgrade.Split("internal static bool EnableObjectReturn(")[1].Split("internal static bool EnableLetterDraftCreation(")[0];
        Assert.Contains("EnableKind(conn,tx,target,deployment,epoch,SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind",activation);
        Assert.Contains("HasExactGeneratedIdentitySlot(c,t)&&SqlServerProcurement.OwnedFirstReceipt.ReviewedObjectReturnShape(c,t)",activation);
        Assert.DoesNotContain("prepareMissing",activation);
        Assert.DoesNotContain("CREATE INDEX",activation);
        Assert.DoesNotContain("EnableObjectReturn",Source("SqlRuntimeInstaller.cs"));
        Assert.DoesNotContain("EnableObjectReturn",SetupSource("RuntimeOfficeProtocolApply.cs"));
        var status=Source("SqlRuntimeOptionalAdapterStatus.cs");
        Assert.Contains("Read(target,deployment,epoch,[ObjectReturnCapability])",status);
        Assert.Contains("objectReturnShape = SqlServerProcurement.OwnedFirstReceipt.ReviewedObjectReturnShape(conn,tx)",status);
        var setup=SetupSource("Program.cs");
        Assert.Contains("var objectReturnStatus=args is [\"--procurement-object-return-status\", _, _, _]",setup);
        Assert.Contains("\"--enable-procurement-object-return\" => SqlRuntimeObjectCreateUpgrade.EnableObjectReturn(conn,tx,target,args[2],upgradeEpoch)",setup);
        Assert.Contains("Inspect --procurement-object-return-status; do not retry an uncertain activation.",setup);
    }

    private static string SetupSource(string file)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"tools","runtime-setup","GmcSmeta.RuntimeSetup",file));
    }

    private static string Source(string file)
    {
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,"src","GmcSmeta.Core","Db",file));
    }
}
