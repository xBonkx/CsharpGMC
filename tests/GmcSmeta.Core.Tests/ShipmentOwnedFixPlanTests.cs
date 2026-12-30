using System.Data;
using GmcSmeta.Core.Db;
using Shipment=GmcSmeta.Core.Db.SqlServerShipments;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentOwnedFixPlanTests
{
    private const string Nonce="abcdef0123456789abcdef0123456789";
    private const long ObjectId=7;
    private static readonly DateTime Day=new(2026,12,22);
    private static readonly DateTime FixedAt=Day.AddTicks(1234567);
    private static readonly DateTime Created=Day.AddTicks(7654321);
    private static readonly SqlWriteFeedCursor Cursor=new(Guid.Parse("11111111-1111-4111-8111-111111111111"),10,1,42);
    private static readonly Shipment.ShipmentInfo Draft=new(5,"12",Day,"receiver","issuer",false,2,"header ");
    private static readonly Shipment.ShipmentLineSnapshot A=new(11,2,BitConverter.DoubleToInt64Bits(2.5d),"keep ",31,41,"main");
    private static readonly Shipment.ShipmentLineSnapshot B=new(10,9,BitConverter.DoubleToInt64Bits(3.125d),null,32,42,"dop");
    private static readonly Shipment.IssuableRow SourceA=new(31,2,41,"System","Material A","pcs",15m,2m,10m,0m,false);
    private static readonly Shipment.IssuableRow SourceB=new(32,9,42,"System2","Material B","pcs",20m,1m,8m,0m,false);

    private static SqlWriteValue[] V(params object?[] values)=>values.Select(SqlWriteValue.From).ToArray();
    private static Shipment.RowWriteEvidence E(Shipment.ShipmentLineSnapshot line,Shipment.IssuableRow source)=>new(source,
        new Shipment.ShipmentLineRow(line.LineId,line.PositionId,Draft.Id,source.Name,source.Unit,
            GmcSmeta.Core.Money.FromDouble(BitConverter.Int64BitsToDouble(line.QtyBits)),source.Price,source.Qty,source.Issued)
        {ContractId=line.ContractId});
    private static Shipment.DraftFixLine[] Selected()=>Shipment.SelectOwnedDraftFixLines(Draft,[A,B],[E(A,SourceA),E(B,SourceB)]);
    private static Shipment.ShipmentRemovalWitness Before()=>new(V(ObjectId,false,null,null,"12",Day,"receiver","issuer","header ",Day),
        [V(B.PositionId,B.LineId,3.125d,null,B.SystemId,B.ContractId,ObjectId,B.Kind),
         V(A.PositionId,A.LineId,2.5d,"keep ",A.SystemId,A.ContractId,ObjectId,A.Kind)],[],[],[]);
    private static Shipment.DraftAdditionNativeWitness Stock()=>new(
        [new(V(2L,31L,41L,"System","Material A","pcs",15d,2d,false,null,null,"main",null,null,null)),
         new(V(9L,32L,42L,"System2","Material B","pcs",20d,1d,false,null,null,"dop",null,null,null))],
        [V(2L,100L,"in",null,10d,Day,"invoice",null,"other",Created),
         V(9L,101L,"in",null,8d,Day,"invoice"," ","other",Created)]);
    private static Shipment.OwnedDraftFixPlan Plan()=>new(ObjectId,Draft,Selected(),Before(),Stock(),Cursor);
    private static Shipment.ShipmentRemovalWitness Fixed()
    {
        var before=Before();
        // Native movements are ID-ordered, whereas generated identity artifact
        // is input-position ordered: preserve that exact distinction.
        return before with{Header=V(ObjectId,true,FixedAt,"actor","12",Day,"receiver","issuer","header ",Day),
            Movements=[V(9L,201L,"out",3.125d,Day,"Ведомость № 12","receiver","actor",Created),
                       V(2L,202L,"out",2.5d,Day,"Ведомость № 12","receiver","actor",Created)]};
    }
    private static Shipment.DraftAdditionNativeWitness After()
    {
        var before=Stock();
        return new(before.Sources,
            [before.Ledger[0],V(2L,202L,"out",5L,2.5d,Day,"Ведомость № 12","receiver","actor",Created),
             before.Ledger[1],V(9L,201L,"out",5L,3.125d,Day,"Ведомость № 12","receiver","actor",Created)]);
    }
    private static Shipment.FixAuditNative Audit()=>new(303,Created,"actor","fix",5,ObjectId,"Object: Ведомость № 12, строк 2");

    [Fact]
    public void FullLedgerDecoderPreservesNullAndNativeTimeWithoutChangingDefaultProjection()
    {
        static DataTable Table(params Type[] types)
        {
            var t=new DataTable();foreach(var type in types)t.Columns.Add("c"+t.Columns.Count,type);return t;
        }
        var source=Table(typeof(long),typeof(long),typeof(long),typeof(string),typeof(string),typeof(string),
            typeof(double),typeof(double),typeof(bool),typeof(long),typeof(long),typeof(string),typeof(long),typeof(long),typeof(long));
        source.Rows.Add(2L,31L,41L,"System","Material A","pcs",15d,2d,false,
            DBNull.Value,DBNull.Value,"main",DBNull.Value,DBNull.Value,DBNull.Value);
        var full=Table(typeof(long),typeof(long),typeof(string),typeof(long),typeof(double),typeof(DateTime),
            typeof(string),typeof(string),typeof(string),typeof(DateTime));
        full.Rows.Add(2L,100L,"in",DBNull.Value,10d,Day,"invoice",DBNull.Value,"other",Created);
        using(var reader=new DataTableReader([source,full]))
        {
            var actual=Shipment.CaptureDraftAdditionNativeWitness(reader,[2],fullLedger:true);
            Assert.Equal(10,actual.Ledger[0].Length);
            Assert.Null(actual.Ledger[0][7].Value);
            Assert.Equal(Created,actual.Ledger[0][9].Value);
        }
        using(var wrong=new DataTableReader([source,full]))
            Assert.Throws<DBConcurrencyException>(()=>Shipment.CaptureDraftAdditionNativeWitness(wrong,[2]));
    }

    [Fact]
    public void CompleteDisplayedMembershipAndSufficientStockAreRequired()
    {
        Assert.Equal(new long[]{2,9},Selected().Select(row=>row.Line.PositionId));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftFixLines(Draft,[A,B],[E(A,SourceA)]));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftFixLines(Draft,[A,B],[E(A,SourceA),E(A,SourceA)]));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftFixLines(Draft with{Fixed=true},[A,B],[E(A,SourceA),E(B,SourceB)]));
        foreach(var bad in new[]{SourceA with{Received=0m},SourceA with{Received=2m},SourceA with{Issued=1m},
            SourceA with{Qty=2m},SourceA with{IsSub=true}})
            Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftFixLines(Draft,[A,B],[E(A,bad),E(B,SourceB)]));
        var old=A with{QtyBits=BitConverter.DoubleToInt64Bits(0.10000000000000002d)};
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftFixLines(Draft,[old,B],[E(old,SourceA),E(B,SourceB)]));
        Assert.Throws<SqlWriteDependencyException>(()=>Shipment.SelectOwnedDraftFixLines(Draft with{Lines=65},[A,B],[E(A,SourceA),E(B,SourceB)]));
    }

    [Fact]
    public void ExactOwnerRangesAndFullLedgerAreAdditionalToAcceptedDraftRoutes()
    {
        var indexes=new Shipment.DraftFixIndexes(new(new("lines","shipmoves"),"stock"),
            new Dictionary<int,string>{{1,"stage_owner"},{2,"stage_source"},{3,"parent"},{4,"act_position"},{5,"act_owner"}});
        var sql=Shipment.DraftFixOwnerSql(indexes,2,true);
        Assert.Contains("p.parent_id IS NULL AND p.stage_src IS NULL AND c.stage_of IS NULL AND c.stage_rest=0",sql);
        Assert.Contains("c.agreement_id IS NULL AND c.locked=0",sql);
        foreach(var key in new[]{"[stage_owner] (stage_of)","[stage_source] (stage_src)","[parent] (parent_id)","[act_position] (position_id)","[act_owner] (contract_id)"})
            Assert.Contains(key,sql);
        Assert.Contains("x.signed<>0 OR x.signed IS NULL",sql);
        var original=Shipment.DraftAdditionNativeSql("stock",2,true);
        var extended=Shipment.DraftAdditionNativeSql("stock",2,true,fullLedger:true);
        Assert.DoesNotContain("m.created_at",original);
        Assert.Contains("wanted.id,m.id,m.kind,m.shipment_id,m.qty,m.[date],m.doc,m.note,m.[user],m.created_at",extended);
        Assert.Equal(original,extended.Replace(",m.[date],m.doc,m.note,m.[user],m.created_at","",StringComparison.Ordinal));
    }

    [Fact]
    public void NativeLedgerCannotBeReplacedByNetStockOrAPriorOutgoingMovement()
    {
        var plan=Plan();var changed=Stock();
        changed.Ledger[0][6]=SqlWriteValue.From("another invoice");
        Assert.False(plan.MatchesBefore(Before(),changed));
        changed=Stock();changed.Ledger[0][2]=SqlWriteValue.From("out");
        Assert.Throws<SqlWriteDependencyException>(()=>new Shipment.OwnedDraftFixPlan(ObjectId,Draft,Selected(),Before(),changed,Cursor));
        changed=Stock();changed.Ledger[0][3]=SqlWriteValue.From(99L);
        Assert.Throws<SqlWriteDependencyException>(()=>new Shipment.OwnedDraftFixPlan(ObjectId,Draft,Selected(),Before(),changed,Cursor));
        Assert.True(plan.MatchesBefore(Before(),Stock()));
        var scope=plan.CreateScope().Requests;
        Assert.Equal(4,scope.Count(row=>row.Mode==SqlWriteLockMode.Exclusive));
        Assert.DoesNotContain(scope,row=>row.Key.Resource.StartsWith("GMC.SqlWrite.v2/Contract/",StringComparison.Ordinal)&&row.Mode==SqlWriteLockMode.Exclusive);
    }

    [Fact]
    public void FixProofBindsNativeIdsTimestampsFullStockAndAuditToExactOwnIntent()
    {
        var plan=Plan();var session=Guid.NewGuid();
        var intent=plan.CreateIntent(Guid.NewGuid(),session,"actor","Object");
        Assert.Contains(new SqlWriteExpectation(new(SqlWriteEntity.Shipment,Draft.Id,"lines"),SqlWriteValue.From(2)),intent.Expectations);
        var proof=plan.RequireFixedProof(Fixed(),After(),"actor","Object",FixedAt,[202L,201L],Audit());
        Assert.Equal(new long[]{202,201},proof.MovementIds);
        var bytes=Shipment.OwnedDraftFixPlan.EncodeProof(intent,Nonce,proof);
        var decoded=Shipment.OwnedDraftFixPlan.DecodeProof(bytes,intent,Nonce,2);
        Assert.Equal(proof.MovementIds.ToArray(),decoded.MovementIds.ToArray());
        Assert.Equal(proof.NativeDigest,decoded.NativeDigest);
        Assert.Equal(proof.AuditId,decoded.AuditId);
        Assert.Throws<InvalidDataException>(()=>Shipment.OwnedDraftFixPlan.DecodeProof(bytes,
            plan.CreateIntent(Guid.NewGuid(),session,"actor","Object"),Nonce,2));
        var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=bytes};
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var undo=plan.RequireOwnUnfixPlan(intent,Nonce,session,confirmed,bytes,Fixed(),After(),"actor","Object",FixedAt,Audit());
        Assert.Equal(new long[]{201,202},undo.RemovedMovementIds);
        Assert.Empty(undo.Movements);Assert.Empty(undo.RemovedLineIds);
        Assert.Equal("",undo.Header[3].Value);
        Assert.True(plan.MatchesUnfixedStock(Stock()));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.RequireOwnUnfixPlan(intent,Nonce,Guid.NewGuid(),confirmed,
            bytes,Fixed(),After(),"actor","Object",FixedAt,Audit()));
        // Full native proof is needed even if every numeric quantity matches.
        var edited=After();edited.Ledger[0][6]=SqlWriteValue.From("peer invoice changed");
        Assert.Throws<DBConcurrencyException>(()=>plan.RequireFixedProof(Fixed(),edited,"actor","Object",FixedAt,[202L,201L],Audit()));
        Assert.Throws<DBConcurrencyException>(()=>plan.RequireFixedProof(Fixed(),After(),"actor","Object",FixedAt.AddTicks(1),[202L,201L],Audit()));
        Assert.Throws<DBConcurrencyException>(()=>plan.RequireFixedProof(Fixed(),After(),"actor","Object",FixedAt,[201L,202L],Audit()));
        Assert.Throws<DBConcurrencyException>(()=>plan.RequireFixedProof(Fixed(),After(),"actor","Object",FixedAt,[202L,201L],Audit() with{Action="unfix"}));
        var altered=Fixed();altered.Movements[0][8]=SqlWriteValue.From(Created.AddTicks(1));
        var changedAfter=After();changedAfter.Ledger[3][9]=SqlWriteValue.From(Created.AddTicks(1));
        Assert.Throws<SqlWriteDependencyException>(()=>plan.RequireOwnUnfixPlan(intent,Nonce,session,confirmed,
            bytes,altered,changedAfter,"actor","Object",FixedAt,Audit()));
    }

    [Fact]
    public void PairedWritersBindExactReceiptScopeAndDoNotApplyWithoutProtectedJournal()
    {
        var plan=Plan();var session=Guid.NewGuid();
        var fix=new Shipment.OwnedShipmentFix(plan,Nonce,Guid.NewGuid(),session,"actor","Object");
        Assert.True(Shipment.HasExactFixIntentShape(fix.Intent,false));
        Assert.False(Shipment.HasExactFixIntentShape(fix.Intent,true));
        Assert.Throws<InvalidOperationException>(()=>fix.Apply(null!,null!,fix.Intent));
        var proof=plan.RequireFixedProof(Fixed(),After(),"actor","Object",FixedAt,[202L,201L],Audit());
        var bytes=Shipment.OwnedDraftFixPlan.EncodeProof(fix.Intent,Nonce,proof);
        var receipt=new SqlWriteReceipt(fix.Intent,fix.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=bytes};
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var ack=new Shipment.OwnedDraftFixPlan.Acknowledgement(confirmed,Cursor,true);
        var undo=fix.CreateUnfixFromAcknowledgement(ack,Cursor,Guid.NewGuid(),session);
        Assert.Throws<SqlWriteDependencyException>(()=>fix.CreateUnfixFromAcknowledgement(ack with{MatchesCurrent=false},Cursor,Guid.NewGuid(),session));
        Assert.Throws<SqlWriteDependencyException>(()=>fix.CreateUnfixFromAcknowledgement(ack,Cursor,Guid.NewGuid(),Guid.NewGuid()));
        Assert.True(Shipment.HasExactFixIntentShape(undo.Intent,true));
        Assert.Equal(session,undo.Intent.ClientSessionId);
        Assert.Equal(fix.Intent.OperationId,undo.Intent.Expectations.Single(x=>x.Target.Field=="source_fix_operation").Expected.Value);
        Assert.Equal(fix.Intent.RequestFingerprint,undo.Intent.Expectations.Single(x=>x.Target.Field=="source_fix_request").Expected.Value);
        Assert.Equal(2,undo.ProofCount);
        Assert.Equal(fix.PrepareScope(fix.Intent).Requests.ToArray(),undo.PrepareScope(undo.Intent).Requests.ToArray());
        Assert.Throws<InvalidOperationException>(()=>undo.Apply(null!,null!,undo.Intent));
        Assert.Throws<InvalidOperationException>(()=>new Shipment.OwnedShipmentUnfix(plan,Nonce,fix.Intent,
            new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed),proof,bytes,Cursor,Guid.NewGuid(),"actor","Object"));
        var changed=fix.Intent.Changes.Single();
        var deps=fix.Intent.Expectations.Where(e=>e.Target!=changed.Target).Select(e=>e.Target.Field=="lines"?
            e with{Expected=SqlWriteValue.From(65)}:e);
        var malformed=new SqlWriteIntent(Guid.NewGuid(),session,fix.Intent.Kind,[changed],deps,protocolEpoch:Cursor.ProtocolEpoch);
        Assert.False(Shipment.HasExactFixIntentShape(malformed,false));
    }

    [Fact]
    public void OutputMustProveEachNativeGeneratedIdAndServerTimestampBeforeJournal()
    {
        static DataTable Table(params Type[] types)
        {
            var t=new DataTable();foreach(var type in types)t.Columns.Add("c"+t.Columns.Count,type);return t;
        }
        DataTable Move(long position,long id,double quantity,long shipment,DateTime stamped)
        {
            var t=Table(typeof(long),typeof(long),typeof(string),typeof(double),typeof(DateTime),
                typeof(string),typeof(string),typeof(string),typeof(DateTime),typeof(long));
            t.Rows.Add(position,id,"out",quantity,Day,"Ведомость № 12","receiver","actor",stamped,shipment);
            return t;
        }
        SqlWriteValue[][] Decode(params DataTable[] tables)
        {
            using var reader=new DataTableReader(tables);
            return Shipment.ReadFixMovementOutputs(reader,Draft.Id,Selected(),Day,"Ведомость № 12","receiver","actor");
        }
        var rows=Decode(Move(2,202,2.5d,5,Created),Move(9,201,3.125d,5,FixedAt));
        Assert.Equal(202L,rows[0][1].Value);Assert.Equal(201L,rows[1][1].Value);
        Assert.Equal(Created,rows[0][8].Value);Assert.Equal(FixedAt,rows[1][8].Value);
        Assert.Throws<DBConcurrencyException>(()=>Decode(Move(2,202,2.5d,5,Created),Move(9,202,3.125d,5,FixedAt)));
        Assert.Throws<DBConcurrencyException>(()=>Decode(Move(2,202,Math.BitIncrement(2.5d),5,Created),Move(9,201,3.125d,5,FixedAt)));
        Assert.Throws<DBConcurrencyException>(()=>Decode(Move(2,202,2.5d,6,Created),Move(9,201,3.125d,5,FixedAt)));
        Assert.Throws<DBConcurrencyException>(()=>Decode(Move(2,202,2.5d,5,Created)));
        Assert.Throws<DBConcurrencyException>(()=>Decode(Move(2,202,2.5d,5,Created),Move(9,201,3.125d,5,FixedAt),Move(9,300,3.125d,5,FixedAt)));
        var header=Table(typeof(long),typeof(long),typeof(bool),typeof(DateTime),typeof(string));
        header.Rows.Add(Draft.Id,ObjectId,true,FixedAt,"actor");
        using(var reader=new DataTableReader(header))
            Assert.Equal(FixedAt,Shipment.ReadFixHeaderOutput(reader,Draft.Id,ObjectId,"actor"));
        using(var reader=new DataTableReader(header))
            Assert.Throws<DBConcurrencyException>(()=>Shipment.ReadFixHeaderOutput(reader,Draft.Id,ObjectId,"foreign"));
        var audit=Table(typeof(long),typeof(DateTime),typeof(string),typeof(string),typeof(long),typeof(string),
            typeof(string),typeof(long),typeof(long));
        audit.Rows.Add(303L,Created,"actor","shipment",Draft.Id,"fix","Object: Ведомость № 12, строк 2",DBNull.Value,ObjectId);
        using(var reader=new DataTableReader(audit))
            Assert.Equal(Audit(),Shipment.ReadFixAuditOutput(reader,Draft.Id,ObjectId,"actor","fix",Audit().Details));
        audit.Rows[0][7]=33L;
        using(var reader=new DataTableReader(audit))
            Assert.Throws<DBConcurrencyException>(()=>Shipment.ReadFixAuditOutput(reader,Draft.Id,ObjectId,"actor","fix",Audit().Details));
    }

    [Fact]
    public void PairedNativeWritesUseOutputExactIdsAndPostJournalProofWithoutLegacyCommit()
    {
        Assert.Contains("OUTPUT INSERTED.position_id,INSERTED.id",Shipment.ScopedFixMovementSql);
        Assert.Contains("INSERTED.created_at,INSERTED.shipment_id INTO @created",Shipment.ScopedFixMovementSql);
        Assert.Contains("[user],shipment_id,created_at)",Shipment.ScopedFixMovementSql);
        Assert.Contains("@user,@shipment,SYSDATETIME())",Shipment.ScopedFixMovementSql);
        Assert.DoesNotContain("sys.default_constraints",Shipment.DraftFixNativeShapeSql);
        Assert.Contains("c.name=N'created_at' AND c.system_type_id=TYPE_ID(N'datetime2') AND c.scale IN(6,7) AND c.is_nullable=0",Shipment.DraftFixNativeShapeSql);
        Assert.Contains("fixed_at=SYSDATETIME()",Shipment.ScopedFixHeaderSql);
        Assert.Contains("INSERTED.fixed_at,INSERTED.fixed_by INTO @marked",Shipment.ScopedFixHeaderSql);
        Assert.Contains("id=@movement AND position_id=@position",Shipment.ScopedUnfixMovementSql);
        Assert.Contains("CONVERT(binary(8),qty)=CONVERT(binary(8),@qty)",Shipment.ScopedUnfixMovementSql);
        Assert.Contains("fixed=1 AND object_id=@object",Shipment.ScopedUnfixHeaderSql);
        Assert.Contains("INSERTED.contract_id,INSERTED.object_id INTO @audit",Shipment.ScopedFixAuditSql);
        Assert.Contains("delete_referential_action<>0",Shipment.DraftFixNativeShapeSql);
        var root=new DirectoryInfo(AppContext.BaseDirectory);
        const string relative="src/GmcSmeta.Core/Db/SqlServerShipments.OwnedFixWrites.cs";
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,relative)))root=root.Parent;
        Assert.NotNull(root);
        var code=File.ReadAllText(Path.Combine(root!.FullName,relative));
        Assert.DoesNotContain("tx.Commit(",code);Assert.DoesNotContain("LockRevision(",code);Assert.DoesNotContain("BumpPositionRevision(",code);
        var fix=code[code.IndexOf("internal SqlWriteReceipt ApplyAndRecordFix",StringComparison.Ordinal)..
            code.IndexOf("internal SqlWriteIntent CreateUnfixIntent",StringComparison.Ordinal)];
        Assert.True(fix.IndexOf("RequireLockedBefore",StringComparison.Ordinal)<fix.IndexOf("batch.ExecuteReader",StringComparison.Ordinal));
        var journal=fix.IndexOf("var receipt=RecordFixProof",StringComparison.Ordinal);
        Assert.True(journal>fix.IndexOf("var proof=Terminal()",StringComparison.Ordinal)&&
            fix.IndexOf("var terminal=Terminal()",StringComparison.Ordinal)>journal&&
            fix.IndexOf("RequireStoredPayload",StringComparison.Ordinal)>journal);
        var unfix=code[code.IndexOf("internal SqlWriteReceipt ApplyAndRecordUnfix",StringComparison.Ordinal)..
            code.IndexOf("internal sealed record Acknowledgement",StringComparison.Ordinal)];
        Assert.True(unfix.IndexOf("ReadOwnUnfix",StringComparison.Ordinal)<unfix.IndexOf("SqlDmlCount.ExecuteBatch",StringComparison.Ordinal));
        journal=unfix.IndexOf("var receipt=RecordFixProof",StringComparison.Ordinal);
        Assert.True(journal>unfix.IndexOf("var proof=RequireUnfixTerminal",StringComparison.Ordinal)&&
            unfix.IndexOf("var terminal=RequireUnfixTerminal",StringComparison.Ordinal)>journal&&
            unfix.IndexOf("RequireStoredPayload(conn,tx,source",StringComparison.Ordinal)>journal);
    }


    [Theory]
    [InlineData(0,0,false,null)]
    [InlineData(0,1,true,"SHIPMENT_FIX_PAIR_NOT_VERIFIED")]
    [InlineData(1,0,true,"SHIPMENT_FIX_PAIR_NOT_VERIFIED")]
    [InlineData(1,2,true,"SHIPMENT_FIX_PAIR_NOT_VERIFIED")]
    [InlineData(1,-1,true,"SHIPMENT_FIX_PAIR_NOT_VERIFIED")]
    [InlineData(1,1,false,"SHIPMENT_FIX_NATIVE_RANGES_NOT_VERIFIED")]
    [InlineData(1,1,true,null)]
    [InlineData(2,1,false,null)] // base classifier must still report ADAPTER_DISABLED
    public void PairClassifierOnlyAddsExactPartnerOrNativeShapeBlocker(int state,int partner,bool nativeShape,string? reason)
    {
        Assert.Equal(reason,SqlShipmentFixAdmission.PairFailureReason(state,partner,nativeShape));
        Assert.Contains("protocol_version=2 AND enabled=1",SqlShipmentFixAdmission.ExactEnabledPairSql);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@fix)",SqlShipmentFixAdmission.ExactEnabledPairSql);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@unfix)",SqlShipmentFixAdmission.ExactEnabledPairSql);
        Assert.Equal("--enable-shipment-fix-pair",SqlShipmentFixAdmission.EnableCommand);
        Assert.Equal("--shipment-fix-pair-status",SqlShipmentFixAdmission.StatusCommand);
    }

    [Fact]
    public void SharedPairBindingRejectsForeignIntentPartnerAndNonce()
    {
        var plan=Plan();var session=Guid.NewGuid();
        var fix=new Shipment.OwnedShipmentFix(plan,Nonce,Guid.NewGuid(),session,"actor","Object");
        Assert.True(SqlShipmentFixAdmission.HasExactIntentShape(fix.Intent));
        Assert.Equal(2,SqlShipmentFixAdmission.GeneratedMovementCount(fix.Intent));
        Assert.Equal(Nonce,SqlShipmentFixAdmission.FixtureNonce(fix.Kind,fix));
        Assert.True(SqlShipmentFixAdmission.MatchesBinding(fix.Intent,fix,Nonce));
        fix.Intent.RequireDurableTargets();
        _=SqlWriteExecutor.Prepare(fix.Intent,fix);
        Assert.Equal(Nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(fix.Kind,fix));
        var unrelated=new Shipment.OwnedShipmentFix(plan,Nonce,Guid.NewGuid(),session,"actor","Object");
        Assert.False(SqlShipmentFixAdmission.MatchesBinding(fix.Intent,unrelated,Nonce));
        Assert.False(SqlShipmentFixAdmission.MatchesBinding(fix.Intent,fix,"0123456789abcdef0123456789abcdef"));
        Assert.Null(SqlShipmentFixAdmission.FixtureNonce(SqlShipmentFixAdmission.UnfixKind,fix));
        var proof=plan.RequireFixedProof(Fixed(),After(),"actor","Object",FixedAt,[202L,201L],Audit());
        var bytes=Shipment.OwnedDraftFixPlan.EncodeProof(fix.Intent,Nonce,proof);
        var receipt=new SqlWriteReceipt(fix.Intent,fix.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
            {GeneratedIdentity=bytes};
        var confirmed=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var undo=new Shipment.OwnedShipmentUnfix(plan,Nonce,fix.Intent,confirmed,proof,bytes,Cursor,Guid.NewGuid(),"actor","Object");
        Assert.True(SqlShipmentFixAdmission.MatchesBinding(undo.Intent,undo,Nonce));
        undo.Intent.RequireDurableTargets();
        _=SqlWriteExecutor.Prepare(undo.Intent,undo);
        Assert.Equal(Nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(undo.Kind,undo));
        Assert.Equal(2,SqlShipmentFixAdmission.GeneratedMovementCount(undo.Intent));
        Assert.Null(SqlShipmentFixAdmission.FixtureNonce(SqlShipmentFixAdmission.FixKind,undo));
        Assert.False(SqlShipmentFixAdmission.MatchesBinding(fix.Intent,undo,Nonce));
        Assert.False(SqlShipmentFixAdmission.MatchesBinding(undo.Intent,fix,Nonce));
    }

}
