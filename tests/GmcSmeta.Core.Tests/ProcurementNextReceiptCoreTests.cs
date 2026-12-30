using System.Data;
using System.Collections.Immutable;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;
using static GmcSmeta.Core.Db.SqlServerProcurement;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementNextReceiptCoreTests
{
    private static long Bits(double quantity)=>BitConverter.DoubleToInt64Bits(quantity);
    private static readonly IndependentMovementLedgerRow First=new(81,"in",null,Bits(6.25));
    private static readonly IndependentMovementLedgerRow Second=new(82,"in",null,Bits(8.75));

    [Fact]
    public void NextQuantityCannotExceedTheExactPriorPartialRemainder()
    {
        Assert.True(FitsNextReceipt(Bits(15),First.QuantityBits,8.75m));
        Assert.True(FitsNextReceipt(Bits(15),First.QuantityBits,1m));
        Assert.False(FitsNextReceipt(Bits(15),First.QuantityBits,8.750001m));
        Assert.False(FitsNextReceipt(Bits(15),First.QuantityBits,0m));
        Assert.False(FitsNextReceipt(Bits(15),First.QuantityBits,0.0000001m));
        Assert.False(FitsNextReceipt(Bits(6.25),First.QuantityBits,1m));
        Assert.False(FitsNextReceipt(Bits(15),null,1m));
        Assert.False(FitsNextReceipt(Bits(15),Bits(double.NaN),1m));
        Assert.False(FitsNextReceipt(Bits(1e100),First.QuantityBits,1m));
        Assert.False(FitsNextReceipt(Bits(15),Bits(Math.BitIncrement(6.25)),8.75m));
    }

    [Fact]
    public void SecondArrivalAndItsInverseKeepOnlyTheExactRetainedFirstStockRow()
    {
        Assert.True(MatchesNextReceiptLedger([First],First,null));
        Assert.True(MatchesNextReceiptLedger([First,Second],First,Second));
        Assert.True(MatchesNextReceiptLedger([Second,First],First,Second));
        Assert.False(MatchesNextReceiptLedger([],First,null));
        Assert.False(MatchesNextReceiptLedger([First,Second],First,null));
        Assert.False(MatchesNextReceiptLedger([Second],First,Second));
        Assert.False(MatchesNextReceiptLedger([First,First],First,Second));
        Assert.False(MatchesNextReceiptLedger([First,Second with { Shipment=5 }],First,Second));
        Assert.False(MatchesNextReceiptLedger([First with { Kind="out" },Second],First,Second));
        Assert.False(MatchesNextReceiptLedger([First with { QuantityBits=Bits(Math.BitIncrement(6.25)) },Second],First,Second));
        Assert.False(MatchesNextReceiptLedger([First,Second,new(83,"in",null,Bits(1))],First,Second));
        Assert.False(MatchesNextReceiptLedger([First],First,First));
        Assert.False(MatchesNextReceiptLedger(null,First,null));
        // Existing first receipt remains strictly first-only.
        Assert.False(MatchesFirstReceiptLedger([First,Second],First));
        Assert.False(MatchesFirstReceiptLedger([First],null));
    }

    [Fact]
    public void DistinctOptInRetainsTheOriginalImmutableReceiptAndExistingInsertInverse()
    {
        Assert.NotEqual(OwnedFirstReceipt.FixtureKind,OwnedFirstReceipt.NextFixtureKind);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(OwnedFirstReceipt.NextFixtureKind));
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(OwnedFirstReceipt.NextFixtureKind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(OwnedFirstReceipt.NextFixtureKind+" "));
        Assert.DoesNotContain(OwnedFirstReceipt.NextFixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(OwnedFirstReceipt.NextFixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        var next=Source("SqlServerProcurement.NextReceipt.cs");
        Assert.Contains("previous.ReadProtected(conn,tx,Evidence.Request,default)==Evidence.Proof",next);
        Assert.Contains("previous.ReadNativeProof(conn,tx,Evidence.Proof.MovementId,Evidence.Proof.AuditId,locked,retainedText:true)==Evidence.Proof",next);
        Assert.Contains("BindEnabledPredicate(command)",next);
        Assert.Contains("session!=Guid.Empty",next);
        Assert.DoesNotContain("session==previous.Intent.ClientSessionId",next);
        Assert.Contains("i.is_primary_key=1",next);
        Assert.Contains("NextReceiptAuditKeySql",next);
        using var recovery=new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(recovery,OwnedFirstReceipt.NextFixtureKind);
        Assert.Equal(OwnedFirstReceipt.NextFixtureKind,recovery.Parameters["@generatedFenceKind"].Value);
        Assert.Equal(OwnedFirstReceipt.NextFixtureKind,recovery.Parameters["@manifestNextReceiptKind"].Value);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate,recovery.CommandText);
        Assert.Contains("session,Guid.NewGuid(),retained:retained",next);
        var prior=Source("SqlServerProcurement.NextReceipt.Prior.cs");
        Assert.Contains("tx.IsolationLevel!=IsolationLevel.Snapshot",prior);
        Assert.Contains("CommandTimeout=8",prior);
        Assert.Contains("return !reader.Read() && !reader.NextResult() ? journal : null",prior);
        Assert.Contains("exact.Previous.ReadNativeProof(conn,tx,native,exact.Proof.AuditId,locked:false,retainedText:true)!=exact.Proof",prior);
        Assert.DoesNotContain("SqlWriteExecutor.Execute",prior);
        Assert.Contains("receiptRows: firstReceipt ? 1 : 2",Source("SqlServerProcurement.FirstReceiptStock.cs"));
        var writer=Source("SqlServerProcurement.FirstReceiptWrite.cs");
        Assert.Contains("SqlWriteFingerprint.ComputeJsonEvidence(retained.Evidence)",writer);
        Assert.Contains("WITH(HOLDLOCK,FORCESEEK)",writer);
        Assert.Contains("ApplyIndependentMovementBatch(conn,tx,ContractId,[row]",writer);
        Assert.Contains("ApplyIndependentMovementDeletion(conn,tx,ContractId,PositionId,move",writer);
        var record=writer.IndexOf("SqlWriteReceiptStore.Record(conn,tx,intent,receipt)",StringComparison.Ordinal);
        Assert.True(record>=0);
        Assert.Contains("RequireReceiptStock(conn,tx,IsUndo ? null : Ledger(proof));",writer[record..]);
        Assert.Contains("!IsUndo,new(new(Intent),acknowledgement.Proof),retained",writer);
        Assert.DoesNotContain("meta.rev",next);
    }

    private const string Nonce="abcdef0123456789abcdef0123456789";
    private const string Doc="invoice A  ";
    private const string Note="prior note\r\n ";
    private const string Actor="operator A";
    private static readonly DateTime Day=new(2026,12,24);

    private static SqlProcurementFieldOriginal Original(Guid epoch,long position=11,long procurement=90,
        string name="material A",long system=8,long company=4,string note="old note")
    {
        using var table=new DataTable();
        Type[] types=[typeof(Guid),typeof(long),typeof(long),typeof(string),typeof(string),typeof(long),
            typeof(string),typeof(string),typeof(string),typeof(string)];
        foreach(var type in types)table.Columns.Add("c"+table.Columns.Count,type);
        table.Rows.Add(epoch,system,18L,name,"m",DBNull.Value,"","KP","System","kp");
        using var reader=table.CreateDataReader();
        Assert.True(reader.Read());
        var identity=new SqlNoteWriteBaseline(reader,17,position,schema32Fixture:true);
        var owner=new SqlSectionIdentity(17,18,epoch,"kp","kp",company,null,null,"",null,null,null,false,true);
        return new(identity,procurement,SqlProcurementField.Note,SqlWriteValue.From(note),null,legalOwner:owner,legalOutOfKp:false);
    }

    private static OwnedFirstReceipt.PriorArrivalJournal Journal(OwnedFirstReceipt command,OwnedFirstReceipt.Proof proof)
    {
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
        return new(new(command.Intent),command.EncodeCurrentProof(proof),
            SqlWriteReceiptCodec.Encode(receipt),SqlWriteNotificationCodec.Encode(receipt,command.Intent.ProtocolEpoch));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Utc)]
    public void ReopenedInitialArrivalRecoversOnlyItsExactOriginalOwnerAndWireValues(DateTimeKind kind)
    {
        var epoch=Guid.NewGuid();var original=Original(epoch);var firstSession=Guid.NewGuid();
        var first=new OwnedFirstReceipt(Nonce,original,new(11,6.2500m),Bits(15),DateTime.SpecifyKind(Day,kind),
            Doc,Note,Actor,firstSession,Guid.NewGuid(),initialOrigin:true);
        var proof=new OwnedFirstReceipt.Proof(First.Id,101,new string('A',64));
        var journal=Journal(first,proof);
        // Unrelated procurement note does not alter this operation's owner.
        var exact=OwnedFirstReceipt.ResolveInitialPrior(Nonce,Original(epoch,note:"peer edit"),Bits(15),First,Day,Doc,Note,Actor,journal);
        Assert.NotNull(exact);
        Assert.Equal(first.Intent.RequestFingerprint,exact.Value.Previous.Intent.RequestFingerprint);
        Assert.Equal(firstSession,exact.Value.Previous.Intent.ClientSessionId);
        Assert.Equal(proof,exact.Value.Proof);
        Assert.False(exact.Value.Previous.IsUndo);
        Assert.Equal(OwnedFirstReceipt.FixtureKind,exact.Value.Previous.Kind);
        // Changed source identity or native planned quantity is not a warrant
        // to reconstruct a different earlier receipt from current values.
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,Original(epoch,procurement:91),Bits(15),First,Day,Doc,Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,Original(epoch,name:"material B"),Bits(15),First,Day,Doc,Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,Original(epoch,system:9),Bits(15),First,Day,Doc,Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,Original(epoch,company:5),Bits(15),First,Day,Doc,Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,Original(epoch,position:12),Bits(15),First,Day,Doc,Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(16),First,Day,Doc,Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First with { Id=83 },Day,Doc,Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First,Day.AddDays(1),Doc,Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First,Day,Doc.TrimEnd(),Note,Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First,Day,Doc,Note,Actor+" ",journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First,Day,Doc,Note.TrimEnd(),Actor,journal));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First with { QuantityBits=Bits(6.5) },Day,Doc,Note,Actor,journal));
    }

    [Fact]
    public void JournalCandidateKeyIsExactLittleEndianMovementAndSingleTypedTarget()
    {
        var original=Original(Guid.NewGuid());
        var command=new OwnedFirstReceipt(Nonce,original,new(11,6.25m),Bits(15),Day,Doc,Note,Actor,Guid.NewGuid(),Guid.NewGuid(),initialOrigin:true);
        var proof=new OwnedFirstReceipt.Proof(0x0123456789ABCDEF,101,new string('A',64));
        var journal=Journal(command,proof);
        using var sql=new SqlCommand(OwnedFirstReceipt.PriorReceiptCandidateSql);
        OwnedFirstReceipt.BindPriorReceiptLookup(sql,11,proof.MovementId);
        Assert.Equal(OwnedFirstReceipt.PriorReceiptJournalLimit,sql.Parameters["@journalLimit"].Value);
        var moveAt=(int)sql.Parameters["@movementOffset"].Value-1;
        Assert.Equal((byte[])sql.Parameters["@movement"].Value,journal.Generated[moveAt..(moveAt+sizeof(long))]);
        var targetAt=(int)sql.Parameters["@targetOffset"].Value-1;
        Assert.Equal((byte[])sql.Parameters["@target"].Value,journal.Notification[targetAt..]);
        Assert.Equal(journal.Generated.Length,sql.Parameters["@proofBytes"].Value);
        Assert.Equal(journal.Receipt.Length,sql.Parameters["@receiptBytes"].Value);
        Assert.Equal(journal.Notification.Length,sql.Parameters["@notificationBytes"].Value);
        Assert.Contains("OFFSET @journalLimit ROWS FETCH NEXT 1 ROWS ONLY",sql.CommandText);
        Assert.Contains("SELECT TOP(2)",sql.CommandText);
        Assert.DoesNotContain("created_at",sql.CommandText);
        Assert.DoesNotContain("HOLDLOCK",sql.CommandText);
        Assert.DoesNotContain("LIKE",sql.CommandText);
    }

    [Fact]
    public void WrongJournalEpochNonceTargetActionOrPayloadNeverResolvesAsThePriorFirstAdd()
    {
        var original=Original(Guid.NewGuid());var firstSession=Guid.NewGuid();
        var first=new OwnedFirstReceipt(Nonce,original,new(11,6.25m),Bits(15),Day,Doc,Note,Actor,firstSession,Guid.NewGuid(),initialOrigin:true);
        var proof=new OwnedFirstReceipt.Proof(First.Id,101,new string('A',64));
        var journal=Journal(first,proof);
        bool Accepted(OwnedFirstReceipt.PriorArrivalJournal value)=>
            OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First,Day,Doc,Note,Actor,value) is not null;
        Assert.True(Accepted(journal));
        Assert.False(Accepted(journal with { Request=journal.Request with { ProtocolEpoch=Guid.NewGuid() } }));
        Assert.False(Accepted(journal with { Request=journal.Request with { ClientSessionId=Guid.NewGuid() } }));
        Assert.False(Accepted(journal with { Request=journal.Request with { OperationId=Guid.NewGuid() } }));
        Assert.False(Accepted(journal with { Request=journal.Request with { RequestFingerprint=new string('E',64) } }));
        byte[] Corrupt(byte[] payload,int offset) { var copy=payload.ToArray();copy[offset]^=1;return copy; }
        Assert.False(Accepted(journal with { Generated=Corrupt(journal.Generated,SqlWriteGeneratedIds.PayloadBytes(1)-sizeof(long)-16) }));
        Assert.False(Accepted(journal with { Receipt=Corrupt(journal.Receipt,journal.Receipt.Length-1) }));
        Assert.False(Accepted(journal with { Notification=Corrupt(journal.Notification,journal.Notification.Length-1) }));
        Assert.False(Accepted(journal with { Generated=journal.Generated[..^1] }));
        Assert.False(Accepted(journal with { Receipt=[..journal.Receipt,0] }));
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior("0123456789abcdef0123456789abcdef",original,Bits(15),First,Day,Doc,Note,Actor,journal));
        var source=new OwnedFirstReceipt.Source(new(first.Intent),proof);
        var undo=new OwnedFirstReceipt(Nonce,original,new(11,6.25m),Bits(15),Day,Doc,Note,Actor,firstSession,Guid.NewGuid(),true,source);
        Assert.False(Accepted(Journal(undo,proof)));
        var oldRedo=new OwnedFirstReceipt(Nonce,original,new(11,6.25m),Bits(15),Day,Doc,Note,Actor,firstSession,Guid.NewGuid(),source:source);
        Assert.False(Accepted(Journal(oldRedo,proof)));
        var ambiguousNote="replacement \uFFFD";
        var ambiguous=new OwnedFirstReceipt(Nonce,original,new(11,6.25m),Bits(15),Day,Doc,ambiguousNote,Actor,firstSession,Guid.NewGuid());
        Assert.Null(OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First,Day,Doc,ambiguousNote,Actor,Journal(ambiguous,proof)));
    }

    [Fact]
    public void OnlyAPersistedVersionedOriginalCanAuthorizeANewPartialReceipt()
    {
        var original=Original(Guid.NewGuid());var owner=Guid.NewGuid();var operation=Guid.NewGuid();
        var proof=new OwnedFirstReceipt.Proof(First.Id,101,new string('A',64));
        OwnedFirstReceipt FirstAdd(bool v2)=>new(Nonce,original,new(11,6.2500m),Bits(15),null,Doc,Note,Actor,owner,operation,initialOrigin:v2);
        var v2=FirstAdd(true);var journal=Journal(v2,proof);var legacy=Journal(FirstAdd(false),proof);
        var offset=legacy.Generated.Length;
        bool Accepted(OwnedFirstReceipt.PriorArrivalJournal got)=>
            OwnedFirstReceipt.ResolveInitialPrior(Nonce,original,Bits(15),First,null,Doc,Note,Actor,got) is not null;
        Assert.True(Accepted(journal));
        Assert.False(Accepted(legacy));
        Assert.NotEqual(legacy.Request.RequestFingerprint,journal.Request.RequestFingerprint);
        Assert.False(Accepted(legacy with { Generated=[..legacy.Generated,..journal.Generated[offset..]] }));
        Assert.False(Accepted(journal with { Generated=journal.Generated[..offset] }));
        Assert.False(Accepted(journal with { Generated=[..journal.Generated,0] }));
        byte[] ReplaceAt(int at,Action<BinaryWriter> write)
        {
            var bytes=journal.Generated.ToArray();
            using var stream=new MemoryStream(bytes,true);stream.Position=at;
            using var writer=new BinaryWriter(stream);write(writer);
            return bytes;
        }
        Assert.False(Accepted(journal with { Generated=ReplaceAt(offset,w=>w.Write(0u)) })); // tag
        Assert.False(Accepted(journal with { Generated=ReplaceAt(offset+4,w=>w.Write(3u)) })); // version
        Assert.False(Accepted(journal with { Generated=ReplaceAt(offset+8,w=>w.Write(99L)) })); // contract
        Assert.False(Accepted(journal with { Generated=ReplaceAt(offset+8+5*8,w=>w.Write(6.25m)) })); // same SQL value, different scale
        Assert.False(Accepted(journal with { Generated=ReplaceAt(offset+8+5*8+12,w=>w.Write(int.MaxValue)) })); // invalid decimal flags
        Assert.False(Accepted(journal with { Generated=ReplaceAt(journal.Generated.Length-8,w=>w.Write(-2L)) }));
        Assert.False(Accepted(journal with { Generated=ReplaceAt(journal.Generated.Length-8,w=>w.Write(Day.Ticks+1)) }));
        Assert.False(Accepted(journal with { Generated=ReplaceAt(journal.Generated.Length-8,w=>w.Write(Day.Ticks)) }));
        Assert.True(OwnedFirstReceipt.CanRecordInitialOrigin(Bits(15),6.2500m,Doc,Note,Actor));
        Assert.False(OwnedFirstReceipt.CanRecordInitialOrigin(Bits(15),15m,Doc,Note,Actor));
        Assert.False(OwnedFirstReceipt.CanRecordInitialOrigin(Bits(15),0.0000001m,Doc,Note,Actor));
        Assert.False(OwnedFirstReceipt.CanRecordInitialOrigin(null,6.25m,Doc,Note,Actor));
        Assert.False(OwnedFirstReceipt.CanRecordInitialOrigin(Bits(15),6.25m,Doc,"\uFFFD",Actor));
    }

    [Fact]
    public void OwnFirstUndoReadsTheVersionedSourceButNeverPublishesItAsAnotherOriginal()
    {
        var epoch=Guid.NewGuid();var original=Original(epoch);var owner=Guid.NewGuid();
        var add=new OwnedFirstReceipt(Nonce,original,new(11,6.2500m),Bits(15),Day,Doc,Note,Actor,owner,Guid.NewGuid(),initialOrigin:true);
        var proof=new OwnedFirstReceipt.Proof(First.Id,101,new string('A',64));
        var undoProof=new OwnedFirstReceipt.Proof(First.Id,105,new string('B',64));
        var cursor=new SqlWriteFeedCursor(epoch,15,5,6);
        SqlWriteExecutionResult Result(OwnedFirstReceipt command)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        OwnedFirstReceipt.Acknowledgement Ack(OwnedFirstReceipt command,OwnedFirstReceipt.Proof evidence)=>
            new(command.Intent.OperationId,evidence.MovementId,true,cursor,evidence);
        var undo=add.CreateInverse(owner,Result(add),Ack(add,proof),Guid.NewGuid());
        Assert.Equal(Nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(OwnedFirstReceipt.FixtureKind,add));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(OwnedFirstReceipt.NextFixtureKind,add));
        var firstBytes=add.EncodeCurrentProof(proof);
        var oldPrefix=OwnedFirstReceipt.EncodeProof(add.Intent,Nonce,proof);
        Assert.True(undo.IsUndo);
        Assert.Equal(proof,undo.VerifyGeneratedProof(firstBytes,new(add.Intent)));
        Assert.Throws<InvalidDataException>(()=>undo.VerifyGeneratedProof(oldPrefix,new(add.Intent)));
        var undoBytes=undo.EncodeCurrentProof(undoProof);
        Assert.Equal(oldPrefix.Length,undoBytes.Length);
        Assert.Equal(undoProof,undo.VerifyGeneratedProof(undoBytes,new(undo.Intent)));
        var redo=undo.CreateInverse(owner,Result(undo),Ack(undo,undoProof),Guid.NewGuid());
        Assert.False(redo.IsUndo);
        Assert.Equal(undoProof,redo.VerifyGeneratedProof(undoBytes,new(undo.Intent)));
        Assert.Equal(oldPrefix.Length,redo.EncodeCurrentProof(proof).Length);
        Assert.Throws<SqlWriteDependencyException>(()=>redo.VerifyGeneratedProof(firstBytes,new(add.Intent)));
        Assert.Throws<InvalidOperationException>(()=>add.CreateInverse(Guid.NewGuid(),Result(add),Ack(add,proof),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>add.CreateInverse(owner,new(SqlWriteExecutionState.Unconfirmed),Ack(add,proof),Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>add.CreateInverse(owner,Result(add),Ack(add,proof) with { MatchesCurrent=false },Guid.NewGuid()));
    }

    [Fact]
    public void NextMenuNeedsItsOwnCapabilityAndAnExactSingleNativePartialCandidate()
    {
        var epoch=Guid.NewGuid();var original=Original(epoch);
        var row=new BuyRow(11,"System","material A","m",15m,2m,"part_stock","","","",null,"","","",
            null,null,"","",false,6.25m,0m,false,false,[],SystemId:8)
            { ProcurementId=original.ProcurementId, SingleIndependentArrival=true };
        var basis=new ScopedBuySnapshot(new([row],[],"",Day),new(epoch,15,5,6),
            new[]{original}.ToImmutableDictionary(o=>(o.PositionId,o.Field)),null,17,true,true)
            { FirstReceiptRegistered=true, NextReceiptRegistered=true };
        ScopedBuySnapshot WithRow(BuyRow changed)=>basis with { Snapshot=basis.Snapshot with { Rows=[changed] } };
        Assert.True(CanSelectNextReceipt(basis,11));
        Assert.False(CanSelectFirstReceipt(basis,11));
        Assert.False(CanSelectNextReceipt(basis with { NextReceiptRegistered=false },11));
        Assert.False(CanSelectNextReceipt(basis with { FirstReceiptRegistered=false },11));
        Assert.False(CanSelectNextReceipt(basis with { ProjectionAdmitted=false },11));
        Assert.False(CanSelectNextReceipt(basis with { HistoryLost=true },11));
        Assert.False(CanSelectNextReceipt(WithRow(row with { SingleIndependentArrival=false }),11));
        Assert.False(CanSelectNextReceipt(WithRow(row with { Issued=1m }),11));
        Assert.False(CanSelectNextReceipt(WithRow(row with { Received=15m }),11));
        Assert.False(CanSelectNextReceipt(WithRow(row with { Received=0m }),11));
        Assert.True(CanSelectFirstReceipt(WithRow(row with { Received=0m,SingleIndependentArrival=false }) with { NextReceiptRegistered=false },11));
        Assert.False(CanSelectNextReceipt(WithRow(row with { ParentPositionId=8 }),11));
        Assert.False(CanSelectNextReceipt(WithRow(row with { ProcurementId=92 }),11));
        Assert.False(CanSelectNextReceipt(WithRow(row with { Work=true }),11));
        Assert.False(CanSelectNextReceipt(WithRow(row with { OutOfKp=true }),11));
        Assert.False(CanSelectNextReceipt(basis,12));
    }

    [Fact]
    public void ScopedArrivalCandidateReusesStockAggregateWithoutChangingLegacyOrSupplierReport()
    {
        Assert.DoesNotContain("single_independent_arrival",BuyRowsQuery());
        Assert.DoesNotContain("single_independent_arrival",BuyRowsQuery(2,includeProcurementIdentity:true,includeRequestEvidence:true));
        Assert.Throws<ArgumentException>(()=>BuyRowsQuery(2,includeProcurementIdentity:true,includeRequestEvidence:true,includeReceiptCandidate:true));
        Assert.Throws<ArgumentException>(()=>BuyRowsQuery(2,includeProcurementIdentity:false,includeReceiptCandidate:true));
        var query=BuyRowsQuery(2,includeProcurementIdentity:true,includeReceiptCandidate:true);
        Assert.Contains("COUNT_BIG(*)=1",query);
        Assert.Contains("m.shipment_id IS NULL",query);
        Assert.Contains("m.kind COLLATE Latin1_General_100_BIN2=N'in' AND DATALENGTH(m.kind)=DATALENGTH(N'in')",query);
        Assert.Single(query.Split("FROM dbo.movements",StringSplitOptions.None).Skip(1));
        Assert.Contains("WHERE ms.contract_id=@id AND m.position_id IN (@pos0,@pos1) GROUP BY m.position_id",query);
        // Same 31st ordinal as the server's *separate* supplier proof: never
        // decode a Boolean movement candidate as a supplier identifier.
        using var table=new DataTable();
        Type[] types=[typeof(long),typeof(string),typeof(string),typeof(string),typeof(double),typeof(double),typeof(bool),
            typeof(double),typeof(double),typeof(string),typeof(string),typeof(string),typeof(double),typeof(DateTime),
            typeof(string),typeof(string),typeof(bool),typeof(string),typeof(string),typeof(long),typeof(long),typeof(DateTime),
            typeof(string),typeof(DateTime),typeof(string),typeof(long),typeof(string),typeof(long),typeof(long),typeof(long),typeof(bool)];
        foreach(var type in types)table.Columns.Add(table.Columns.Count==30?"single_independent_arrival":"c"+table.Columns.Count,type);
        table.Rows.Add(11L,"System","material A","m",15d,2d,false,6.25d,0d,"none","","",DBNull.Value,DBNull.Value,
            "","",false,DBNull.Value,"buy",8L,DBNull.Value,DBNull.Value,"",DBNull.Value,"",DBNull.Value,"",1L,1L,90L,true);
        using(var reader=table.CreateDataReader())
        {
            Assert.True(reader.Read());var mapped=MapBuyRow(reader,Day,includeReceiptCandidate:true);
            Assert.True(mapped.SingleIndependentArrival);
            Assert.Equal(90L,mapped.ProcurementId);
            Assert.Null(mapped.RequestValues);
        }
        table.Columns[30].ColumnName="supplier_id";
        using(var reader=table.CreateDataReader())
        {
            Assert.True(reader.Read());
            Assert.Throws<InvalidDataException>(()=>MapBuyRow(reader,Day,includeReceiptCandidate:true));
        }
    }

    private static string Source(string name)
    {
        var path=Path.Combine("src","GmcSmeta.Core","Db",name);
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,path)))root=root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName,path));
    }
}
