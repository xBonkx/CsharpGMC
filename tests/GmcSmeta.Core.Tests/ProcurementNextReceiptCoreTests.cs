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
        Assert.Contains("receiptRows: firstReceipt ? 1 : thirdReceipt ? 3 : 2",Source("SqlServerProcurement.FirstReceiptStock.cs"));
        Assert.Contains("bool firstReceipt,bool thirdReceipt=false",Source("SqlServerProcurement.FirstReceiptStock.cs"));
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
        Assert.DoesNotContain("independent_arrival_count",BuyRowsQuery());
        Assert.DoesNotContain("independent_arrival_count",BuyRowsQuery(2,includeProcurementIdentity:true,includeRequestEvidence:true));
        Assert.Throws<ArgumentException>(()=>BuyRowsQuery(2,includeProcurementIdentity:true,includeRequestEvidence:true,includeReceiptCandidate:true));
        Assert.Throws<ArgumentException>(()=>BuyRowsQuery(2,includeProcurementIdentity:false,includeReceiptCandidate:true));
        var query=BuyRowsQuery(2,includeProcurementIdentity:true,includeReceiptCandidate:true);
        Assert.Contains("COUNT_BIG(*) IN(1,2)",query);
        Assert.Contains("MIN(CASE WHEN m.shipment_id IS NULL",query);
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
            typeof(string),typeof(DateTime),typeof(string),typeof(long),typeof(string),typeof(long),typeof(long),typeof(long),typeof(byte)];
        foreach(var type in types)table.Columns.Add(table.Columns.Count==30?"independent_arrival_count":"c"+table.Columns.Count,type);
        table.Rows.Add(11L,"System","material A","m",15d,2d,false,6.25d,0d,"none","","",DBNull.Value,DBNull.Value,
            "","",false,DBNull.Value,"buy",8L,DBNull.Value,DBNull.Value,"",DBNull.Value,"",DBNull.Value,"",1L,1L,90L,(byte)1);
        using(var reader=table.CreateDataReader())
        {
            Assert.True(reader.Read());var mapped=MapBuyRow(reader,Day,includeReceiptCandidate:true);
            Assert.True(mapped.SingleIndependentArrival);
            Assert.False(mapped.TwoIndependentArrivals);
            Assert.Equal(90L,mapped.ProcurementId);
            Assert.Null(mapped.RequestValues);
        }
        table.Rows[0][30]=(byte)2;
        using(var reader=table.CreateDataReader())
        {
            Assert.True(reader.Read());var mapped=MapBuyRow(reader,Day,includeReceiptCandidate:true);
            Assert.False(mapped.SingleIndependentArrival);Assert.True(mapped.TwoIndependentArrivals);
        }
        table.Rows[0][30]=(byte)3;
        using(var reader=table.CreateDataReader())
        {
            Assert.True(reader.Read());
            Assert.Throws<InvalidDataException>(()=>MapBuyRow(reader,Day,includeReceiptCandidate:true));
        }
        table.Rows[0][30]=(byte)1;
        table.Columns[30].ColumnName="supplier_id";
        using(var reader=table.CreateDataReader())
        {
            Assert.True(reader.Read());
            Assert.Throws<InvalidDataException>(()=>MapBuyRow(reader,Day,includeReceiptCandidate:true));
        }
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Utc)]
    public void VersionedSecondKeepsTheOriginalFirstAndExactSecondWithoutIdOrderOrHashGuessing(DateTimeKind kind)
    {
        var original=Original(Guid.NewGuid());var planned=Bits(15);
        var second=Second with { Id=First.Id-1,QuantityBits=Bits(4) }; // deliberately reversed physical ID order
        var firstAdd=new OwnedFirstReceipt(Nonce,original,new(11,6.2500m),planned,Day,Doc,Note,Actor,
            Guid.NewGuid(),Guid.NewGuid(),initialOrigin:true);
        var firstProof=new OwnedFirstReceipt.Proof(First.Id,101,new string('A',64));
        var firstJournal=Journal(firstAdd,firstProof);
        var a=OwnedFirstReceipt.RetainedFirstArrival.ResolveInitialEvidence(Nonce,original,planned,First,Day,Doc,Note,Actor,firstJournal);
        Assert.NotNull(a);
        var otherSession=Guid.NewGuid();var operation=Guid.NewGuid();
        var secondDay=Day.AddDays(1);const string secondDoc="second invoice  ",secondNote="next note\r\n ",secondActor="operator B";
        OwnedFirstReceipt Build(bool origin,DateTime date,decimal quantity)=>new(Nonce,original,new(11,quantity),planned,
            date,secondDoc,secondNote,secondActor,otherSession,operation,retained:a,nextOrigin:origin);
        var secondAdd=Build(true,DateTime.SpecifyKind(secondDay,kind),4.0000m);
        var secondProof=new OwnedFirstReceipt.Proof(second.Id,102,new string('B',64));
        var secondJournal=Journal(secondAdd,secondProof);
        var legacy=Journal(Build(false,DateTime.SpecifyKind(secondDay,kind),4.0000m),secondProof);
        Assert.Equal(224,firstJournal.Generated.Length);
        Assert.Equal(152,legacy.Generated.Length);
        Assert.Equal(248,secondJournal.Generated.Length);
        Assert.Equal(new byte[]{0x47,0x52,0x4e,0x33,3,0,0,0},secondJournal.Generated[152..160]);
        Assert.Equal(OwnedFirstReceipt.NextFixtureKind,secondAdd.Kind);
        Assert.NotEqual(legacy.Request.RequestFingerprint,secondJournal.Request.RequestFingerprint);
        Assert.NotEqual(secondAdd.Intent.RequestFingerprint,Build(true,secondDay,4m).Intent.RequestFingerprint);
        Assert.Equal(secondAdd.Intent.RequestFingerprint,Build(true,secondDay,4.0000m).Intent.RequestFingerprint);
        var pair=OwnedFirstReceipt.RetainedArrivalPair.Resolve(Nonce,Original(original.ProtocolEpoch,note:"peer remark"),planned,
            First,Day,Doc,Note,Actor,firstJournal,second,secondDay,secondDoc,secondNote,secondActor,secondJournal);
        Assert.NotNull(pair);
        Assert.Equal(firstProof,pair.First.Evidence.Proof);
        Assert.Equal(secondProof,pair.Second.Evidence.Proof);
        Assert.Equal(firstJournal.Request,pair.First.Evidence.Request);
        Assert.Equal(secondJournal.Request,pair.Second.Evidence.Request);
        Assert.True(pair.MatchesRequest(Nonce,original,planned,Guid.NewGuid(),4.75m));
        Assert.False(pair.MatchesRequest(Nonce,original,planned,Guid.Empty,1m));
        Assert.False(pair.MatchesRequest(Nonce,Original(original.ProtocolEpoch,procurement:91),planned,Guid.NewGuid(),1m));
        Assert.False(pair.MatchesRequest(Nonce,original,Bits(16),Guid.NewGuid(),1m));
        Assert.False(pair.MatchesRequest(Nonce,original,planned,Guid.NewGuid(),4.750001m));
        Assert.True(pair.MatchesLedger([second,First],null));
        var third=new IndependentMovementLedgerRow(99,"in",null,Bits(2));
        Assert.True(pair.MatchesLedger([third,second,First],third));
        Assert.False(pair.MatchesLedger([third,second,First],null)); // stale peer
        Assert.False(pair.MatchesLedger([First,third],third)); // second disappeared
        Assert.False(pair.MatchesLedger([First,second with { Shipment=7 },third],third));
        Assert.False(pair.MatchesLedger([First,second,third,new(100,"in",null,Bits(1))],third));
        Assert.False(pair.MatchesLedger([First,First,third],third));
        Assert.False(pair.MatchesLedger([First,second,third with { QuantityBits=Bits(2.01) }],third));
        Assert.False(pair.MatchesLedger([First,second],First));
        Assert.False(FitsThirdReceipt(planned,First,Second,1m)); // already complete
        Assert.False(FitsThirdReceipt(planned,First,second,0.0000001m));
        Assert.False(FitsThirdReceipt(planned,First,second with { Kind="out" },1m));
        Assert.False(FitsThirdReceipt(planned,First,second with { Shipment=1 },1m));
        Assert.False(FitsThirdReceipt(planned,First,second with { QuantityBits=Bits(Math.BitIncrement(4)) },1m));
        Assert.False(FitsThirdReceipt(Bits(double.NaN),First,second,1m));
    }

    [Fact]
    public void SecondOriginRejectsHistoricProofsTamperingOwnerAndMismatchedFirstLink()
    {
        var original=Original(Guid.NewGuid());var planned=Bits(15);
        var second=Second with { QuantityBits=Bits(4) };
        var first=new OwnedFirstReceipt(Nonce,original,new(11,6.2500m),planned,null,Doc,Note,Actor,
            Guid.NewGuid(),Guid.NewGuid(),initialOrigin:true);
        var firstProof=new OwnedFirstReceipt.Proof(First.Id,101,new string('A',64));
        var firstJournal=Journal(first,firstProof);
        var a=OwnedFirstReceipt.RetainedFirstArrival.ResolveInitialEvidence(Nonce,original,planned,First,null,Doc,Note,Actor,firstJournal);
        Assert.NotNull(a);
        var owner=Guid.NewGuid();var operation=Guid.NewGuid();
        var next=new OwnedFirstReceipt(Nonce,original,new(11,4.0000m),planned,null,Doc,Note,Actor,owner,operation,retained:a,nextOrigin:true);
        var proof=new OwnedFirstReceipt.Proof(second.Id,102,new string('B',64));
        var journal=Journal(next,proof);
        var old=Journal(new(Nonce,original,new(11,4.0000m),planned,null,Doc,Note,Actor,owner,operation,retained:a),proof);
        bool Accepted(OwnedFirstReceipt.PriorArrivalJournal got,OwnedFirstReceipt.PriorArrivalJournal? gotFirst=null,
            SqlProcurementFieldOriginal? gotOwner=null,IndependentMovementLedgerRow? gotSecond=null,
            long? gotPlanned=null,DateTime? gotDay=null,string? gotDoc=null,string? gotNote=null,string? gotActor=null) =>
            OwnedFirstReceipt.RetainedArrivalPair.Resolve(Nonce,gotOwner??original,gotPlanned??planned,
                First,null,Doc,Note,Actor,gotFirst??firstJournal,gotSecond??second,
                gotDay,gotDoc??Doc,gotNote??Note,gotActor??Actor,got) is not null;
        Assert.True(Accepted(journal));
        Assert.False(Accepted(old));
        Assert.False(Accepted(old with { Generated=[..old.Generated,..journal.Generated[152..]] }));
        Assert.False(Accepted(journal with { Generated=journal.Generated[..152] }));
        Assert.False(Accepted(journal with { Generated=[..journal.Generated,0] }));
        Assert.False(Accepted(journal with { Request=journal.Request with { ClientSessionId=Guid.NewGuid() } }));
        Assert.False(Accepted(journal with { Request=journal.Request with { OperationId=Guid.NewGuid() } }));
        Assert.False(Accepted(journal with { Request=journal.Request with { ProtocolEpoch=Guid.NewGuid() } }));
        Assert.False(Accepted(journal with { Request=journal.Request with { RequestFingerprint=new string('E',64) } }));
        byte[] Corrupt(byte[] payload,int offset){var copy=payload.ToArray();copy[offset]^=1;return copy;}
        foreach(var offset in new[]{152,156,160,168,176,184,192,200,212,216,224,240})
            Assert.False(Accepted(journal with { Generated=Corrupt(journal.Generated,offset) }));
        Assert.False(Accepted(journal with { Receipt=Corrupt(journal.Receipt,journal.Receipt.Length-1) }));
        Assert.False(Accepted(journal with { Notification=Corrupt(journal.Notification,journal.Notification.Length-1) }));
        var alteredFirst=Journal(first,firstProof with { NativeDigest=new string('F',64) });
        Assert.False(Accepted(journal,gotFirst:alteredFirst)); // B binds complete A evidence, not just movement ID
        Assert.False(Accepted(journal,gotOwner:Original(original.ProtocolEpoch,company:5)));
        Assert.False(Accepted(journal,gotOwner:Original(original.ProtocolEpoch,system:9)));
        Assert.False(Accepted(journal,gotOwner:Original(original.ProtocolEpoch,procurement:91)));
        Assert.False(Accepted(journal,gotPlanned:Bits(16)));
        Assert.False(Accepted(journal,gotSecond:second with { Id=83 }));
        Assert.False(Accepted(journal,gotSecond:second with { QuantityBits=Bits(4.5) }));
        Assert.False(Accepted(journal,gotSecond:second with { Shipment=9 }));
        Assert.False(Accepted(journal,gotDay:Day));
        Assert.False(Accepted(journal,gotDoc:Doc.TrimEnd()));
        Assert.False(Accepted(journal,gotNote:Note.TrimEnd()));
        Assert.False(Accepted(journal,gotActor:Actor+" "));
        Assert.Throws<SqlWriteDependencyException>(()=>new OwnedFirstReceipt(Nonce,original,new(11,8.75m),planned,null,
            Doc,Note,Actor,owner,Guid.NewGuid(),retained:a,nextOrigin:true)); // not partial
        Assert.Throws<SqlWriteDependencyException>(()=>new OwnedFirstReceipt(Nonce,original,new(11,4m),planned,null,
            Doc,"\uFFFD",Actor,owner,Guid.NewGuid(),retained:a,nextOrigin:true));
        Assert.Throws<SqlWriteDependencyException>(()=>new OwnedFirstReceipt(Nonce,original,new(11,4m),planned,null,
            Doc,Note,Actor,owner,Guid.NewGuid(),nextOrigin:true)); // missing A
        var duplicateAudit=Journal(next,proof with { AuditId=firstProof.AuditId });
        Assert.False(Accepted(duplicateAudit));
        Assert.DoesNotContain(OwnedFirstReceipt.ThirdFixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(OwnedFirstReceipt.ThirdFixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
    }

    [Fact]
    public void VersionedSecondOwnUndoConsumesExactSuffixButRedoCannotBecomeAThirdSource()
    {
        var original=Original(Guid.NewGuid());var planned=Bits(15);
        var first=new OwnedFirstReceipt(Nonce,original,new(11,6.2500m),planned,Day,Doc,Note,Actor,
            Guid.NewGuid(),Guid.NewGuid(),initialOrigin:true);
        var firstProof=new OwnedFirstReceipt.Proof(First.Id,101,new string('A',64));
        var firstJournal=Journal(first,firstProof);
        var a=OwnedFirstReceipt.RetainedFirstArrival.ResolveInitialEvidence(Nonce,original,planned,First,Day,Doc,Note,Actor,firstJournal);
        Assert.NotNull(a);
        var owner=Guid.NewGuid();var second=Second with { QuantityBits=Bits(4) };
        var next=new OwnedFirstReceipt(Nonce,original,new(11,4.000m),planned,DateTime.SpecifyKind(Day,DateTimeKind.Utc),
            Doc,Note,Actor,owner,Guid.NewGuid(),retained:a,nextOrigin:true);
        var proof=new OwnedFirstReceipt.Proof(second.Id,102,new string('B',64));
        var undoProof=new OwnedFirstReceipt.Proof(second.Id,103,new string('C',64));
        var redoProof=new OwnedFirstReceipt.Proof(99,104,new string('D',64));
        var cursor=new SqlWriteFeedCursor(original.ProtocolEpoch,15,5,6);
        SqlWriteExecutionResult Result(OwnedFirstReceipt command)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        OwnedFirstReceipt.Acknowledgement Ack(OwnedFirstReceipt command,OwnedFirstReceipt.Proof evidence)=>
            new(command.Intent.OperationId,evidence.MovementId,true,cursor,evidence);
        var undo=next.CreateInverse(owner,Result(next),Ack(next,proof),Guid.NewGuid());
        var nextBytes=next.EncodeCurrentProof(proof);
        Assert.Equal(248,nextBytes.Length);
        Assert.True(undo.IsUndo);
        Assert.Equal(proof,undo.VerifyGeneratedProof(nextBytes,new(next.Intent)));
        Assert.Throws<InvalidDataException>(()=>undo.VerifyGeneratedProof(nextBytes[..152],new(next.Intent)));
        var corrupted=nextBytes.ToArray();corrupted[^1]^=1;
        Assert.Throws<InvalidDataException>(()=>undo.VerifyGeneratedProof(corrupted,new(next.Intent)));
        var undoBytes=undo.EncodeCurrentProof(undoProof);
        Assert.Equal(152,undoBytes.Length);
        var redo=undo.CreateInverse(owner,Result(undo),Ack(undo,undoProof),Guid.NewGuid());
        Assert.False(redo.IsUndo);
        Assert.Equal(undoProof,redo.VerifyGeneratedProof(undoBytes,new(undo.Intent)));
        Assert.Equal(152,redo.EncodeCurrentProof(redoProof).Length);
        Assert.Null(OwnedFirstReceipt.RetainedArrivalPair.Resolve(Nonce,original,planned,First,Day,Doc,Note,Actor,firstJournal,
            second with { Id=99 },Day,Doc,Note,Actor,Journal(redo,redoProof)));
        Assert.Null(OwnedFirstReceipt.RetainedArrivalPair.Resolve(Nonce,original,planned,First,Day,Doc,Note,Actor,firstJournal,
            second,Day,Doc,Note,Actor,Journal(undo,undoProof)));
        Assert.Throws<InvalidOperationException>(()=>next.CreateInverse(Guid.NewGuid(),Result(next),Ack(next,proof),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>next.CreateInverse(owner,new(SqlWriteExecutionState.Unconfirmed),Ack(next,proof),Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>next.CreateInverse(owner,Result(next),Ack(next,proof) with { MatchesCurrent=false },Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>new OwnedFirstReceipt(Nonce,original,new(11,4.000m),planned,Day,
            Doc,Note,Actor,owner,Guid.NewGuid(),source:new(new(undo.Intent),undoProof),retained:a,nextOrigin:true));
    }

    [Fact]
    public void ThirdLocatorUsesOneBoundedNextProbeForTwoPhysicalIdsAndThenExactFirstPk()
    {
        var original=Original(Guid.NewGuid());var planned=Bits(15);
        var second=Second with { Id=First.Id-1,QuantityBits=Bits(4) };
        var firstAdd=new OwnedFirstReceipt(Nonce,original,new(11,6.2500m),planned,Day,Doc,Note,Actor,
            Guid.NewGuid(),Guid.NewGuid(),initialOrigin:true);
        var firstProof=new OwnedFirstReceipt.Proof(First.Id,101,new string('A',64));
        var firstJournal=Journal(firstAdd,firstProof);
        var a=OwnedFirstReceipt.RetainedFirstArrival.ResolveInitialEvidence(Nonce,original,planned,First,Day,Doc,Note,Actor,firstJournal);
        Assert.NotNull(a);
        var b=new OwnedFirstReceipt(Nonce,original,new(11,4.0000m),planned,Day,Doc,Note,Actor,
            Guid.NewGuid(),Guid.NewGuid(),retained:a,nextOrigin:true);
        var proof=new OwnedFirstReceipt.Proof(second.Id,102,new string('B',64));
        var next=Journal(b,proof);
        var keys=OwnedFirstReceipt.ResolvePriorLocators(Nonce,original,planned,second,First,next);
        Assert.NotNull(keys);
        Assert.Equal(First,keys.Value.First);
        Assert.Equal(second,keys.Value.Second);
        Assert.Equal(firstAdd.Intent.OperationId,keys.Value.FirstOperation);
        Assert.Equal(keys,OwnedFirstReceipt.ResolvePriorLocators(Nonce,original,planned,First,second,next));
        Assert.Null(OwnedFirstReceipt.ResolvePriorLocators(Nonce,original,planned,First,second with { Id=99 },next));
        Assert.Null(OwnedFirstReceipt.ResolvePriorLocators(Nonce,original,planned,First,First,next));
        Assert.Null(OwnedFirstReceipt.ResolvePriorLocators(Nonce,original,planned,First,second with { Shipment=1 },next));
        Assert.Null(OwnedFirstReceipt.ResolvePriorLocators(Nonce,original,planned,First,second,next with { Generated=next.Generated[..152] }));
        Assert.Null(OwnedFirstReceipt.ResolvePriorLocators("0123456789abcdef0123456789abcdef",original,planned,First,second,next));
        using var probe=new SqlCommand(OwnedFirstReceipt.NextPriorReceiptCandidateSql);
        OwnedFirstReceipt.BindNextPriorReceiptLookup(probe,11,First.Id,second.Id);
        var moveAt=(int)probe.Parameters["@movementOffset"].Value-1;
        var targetAt=(int)probe.Parameters["@targetOffset"].Value-1;
        Assert.Equal(firstJournal.Generated[moveAt..(moveAt+sizeof(long))],(byte[])probe.Parameters["@movement"].Value);
        Assert.Equal(next.Generated[moveAt..(moveAt+sizeof(long))],(byte[])probe.Parameters["@otherMovement"].Value);
        Assert.Equal(next.Notification[targetAt..],(byte[])probe.Parameters["@target"].Value);
        Assert.Equal(next.Generated.Length,probe.Parameters["@proofBytes"].Value);
        Assert.Equal(next.Receipt.Length,probe.Parameters["@receiptBytes"].Value);
        Assert.Equal(next.Notification.Length,probe.Parameters["@notificationBytes"].Value);
        Assert.Equal(OwnedFirstReceipt.PriorReceiptJournalLimit,probe.Parameters["@journalLimit"].Value);
        Assert.Contains("SELECT TOP(2)",probe.CommandText);
        Assert.Contains("OFFSET @journalLimit ROWS FETCH NEXT 1 ROWS ONLY",probe.CommandText);
        Assert.Contains("IN(@movement,@otherMovement)",probe.CommandText);
        Assert.DoesNotContain("HOLDLOCK",probe.CommandText);
        Assert.DoesNotContain("created_at",probe.CommandText);
        Assert.Throws<SqlWriteDependencyException>(()=>OwnedFirstReceipt.BindNextPriorReceiptLookup(new SqlCommand(),11,First.Id,First.Id));

        foreach(var locked in new[]{false,true})
        {
            using var pk=new SqlCommand(OwnedFirstReceipt.PriorReceiptByOperationSql(locked));
            OwnedFirstReceipt.BindPriorReceiptByOperation(pk,11,First.Id,keys.Value.FirstOperation,next:false);
            Assert.Equal(firstAdd.Intent.OperationId,pk.Parameters["@operation"].Value);
            Assert.Equal(firstJournal.Generated.Length,pk.Parameters["@proofBytes"].Value);
            Assert.Equal(firstJournal.Notification[targetAt..],(byte[])pk.Parameters["@target"].Value);
            Assert.DoesNotContain("OFFSET",pk.CommandText);
            Assert.DoesNotContain("otherMovement",pk.CommandText);
            Assert.Contains("operation_id=@operation",pk.CommandText);
            Assert.Equal(locked,pk.CommandText.Contains("WITH(HOLDLOCK,FORCESEEK)",StringComparison.Ordinal));
            using var pkB=new SqlCommand(OwnedFirstReceipt.PriorReceiptByOperationSql(locked));
            OwnedFirstReceipt.BindPriorReceiptByOperation(pkB,11,second.Id,b.Intent.OperationId,next:true);
            Assert.Equal(next.Generated.Length,pkB.Parameters["@proofBytes"].Value);
            Assert.Equal(next.Notification[targetAt..],(byte[])pkB.Parameters["@target"].Value);
        }
    }

    [Fact]
    public void ThirdIntentAndOwnUndoRedoUseTheSameWriterWithBothPriorEvidenceAndNoFourthOrigin()
    {
        var original=Original(Guid.NewGuid());var planned=Bits(15);var second=Second with { QuantityBits=Bits(4) };
        var firstAdd=new OwnedFirstReceipt(Nonce,original,new(11,6.25m),planned,Day,Doc,Note,Actor,
            Guid.NewGuid(),Guid.NewGuid(),initialOrigin:true);
        var firstJournal=Journal(firstAdd,new(First.Id,101,new string('A',64)));
        var a=OwnedFirstReceipt.RetainedFirstArrival.ResolveInitialEvidence(Nonce,original,planned,First,Day,Doc,Note,Actor,firstJournal);
        Assert.NotNull(a);
        var b=new OwnedFirstReceipt(Nonce,original,new(11,4.00m),planned,Day,Doc,Note,Actor,
            Guid.NewGuid(),Guid.NewGuid(),retained:a,nextOrigin:true);
        var secondJournal=Journal(b,new(second.Id,102,new string('B',64)));
        var pair=OwnedFirstReceipt.RetainedArrivalPair.Resolve(Nonce,original,planned,First,Day,Doc,Note,Actor,firstJournal,
            second,Day,Doc,Note,Actor,secondJournal);
        Assert.NotNull(pair);
        var thirdOwner=Guid.NewGuid();
        var display=new BuyRow(11,"System","material A","m",15m,2m,"part_stock","","","",null,"","","",
            null,null,"","",false,10.25m,0m,false,false,[],SystemId:8)
            { ProcurementId=original.ProcurementId,TwoIndependentArrivals=true };
        var basis=new ScopedBuySnapshot(new([display],[],"",Day),new(original.ProtocolEpoch,15,5,6),
            new[]{original}.ToImmutableDictionary(o=>(o.PositionId,o.Field)),null,17,true,true)
            { FirstReceiptRegistered=true,NextReceiptRegistered=true,ThirdReceiptRegistered=true };
        var offer=new ThirdReceiptOffer(basis,basis.Cursor,original,planned,pair,Nonce);
        Assert.False(offer.MatchesScreen(Nonce,basis with { HistoryLost=true },basis.Cursor,11));
        Assert.False(offer.MatchesScreen(Nonce,basis,new(original.ProtocolEpoch,15,5,6),11));
        Assert.True(offer.MatchesScreen(Nonce,basis,basis.Cursor,11));
        var c=offer.CreateCommand(Nonce,basis,basis.Cursor,new(11,2m),Day,Doc,Note,thirdOwner);
        Assert.False(offer.MatchesScreen(Nonce,basis,basis.Cursor,11));
        Assert.Throws<SqlWriteDependencyException>(()=>offer.CreateCommand(Nonce,basis,basis.Cursor,new(11,2m),Day,Doc,Note,thirdOwner));
        Assert.Equal(OwnedFirstReceipt.ThirdFixtureKind,c.Kind);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(c.Kind));
        Assert.Equal(Nonce,SqlWriteProtocolAdmission.RequireFixtureNonce(c.Kind,c));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(c.Kind,b));
        Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(b.Kind,c));
        Assert.Equal("procurement_third_receipt",Assert.Single(c.Intent.Changes).Target.Field);
        var expectedA=c.Intent.Expectations.Single(x=>x.Target.Field=="procurement_receipt_retained");
        var expectedB=c.Intent.Expectations.Single(x=>x.Target.Field=="procurement_receipt_retained_second");
        Assert.Equal(SqlWriteValue.From(SqlWriteFingerprint.ComputeJsonEvidence(pair.First.Evidence)),expectedA.Expected);
        Assert.Equal(SqlWriteValue.From(SqlWriteFingerprint.ComputeJsonEvidence(pair.Second.Evidence)),expectedB.Expected);
        Assert.NotEqual(expectedA.Expected,expectedB.Expected);
        Assert.DoesNotContain(c.Intent.Expectations,x=>x.Target.Field is "procurement_receipt_origin_v2" or "procurement_receipt_origin_v3");
        Assert.Throws<SqlWriteDependencyException>(()=>new OwnedFirstReceipt(Nonce,original,new(11,4.750001m),planned,Day,
            Doc,Note,Actor,thirdOwner,Guid.NewGuid(),retainedPair:pair));
        Assert.Throws<SqlWriteDependencyException>(()=>new OwnedFirstReceipt(Nonce,original,new(11,2m),planned,Day,
            Doc,Note,Actor,thirdOwner,Guid.NewGuid(),retained:a,retainedPair:pair));
        Assert.Throws<SqlWriteDependencyException>(()=>new OwnedFirstReceipt(Nonce,original,new(11,2m),planned,Day,
            Doc,Note,Actor,thirdOwner,Guid.NewGuid(),retainedPair:pair,nextOrigin:true));
        var proof=new OwnedFirstReceipt.Proof(99,103,new string('C',64));
        var inverseProof=new OwnedFirstReceipt.Proof(99,104,new string('D',64));
        var cursor=new SqlWriteFeedCursor(original.ProtocolEpoch,15,5,6);
        SqlWriteExecutionResult Result(OwnedFirstReceipt command)=>new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired))));
        OwnedFirstReceipt.Acknowledgement Ack(OwnedFirstReceipt command,OwnedFirstReceipt.Proof evidence)=>
            new(command.Intent.OperationId,evidence.MovementId,true,cursor,evidence);
        var bytes=c.EncodeCurrentProof(proof);
        Assert.Equal(152,bytes.Length);
        var undo=c.CreateInverse(thirdOwner,Result(c),Ack(c,proof),Guid.NewGuid());
        Assert.True(undo.IsUndo);
        Assert.Equal(c.Kind,undo.Kind);
        Assert.Equal(proof,undo.VerifyGeneratedProof(bytes,new(c.Intent)));
        Assert.Contains(expectedA,undo.Intent.Expectations);
        Assert.Contains(expectedB,undo.Intent.Expectations);
        var redo=undo.CreateInverse(thirdOwner,Result(undo),Ack(undo,inverseProof),Guid.NewGuid());
        Assert.False(redo.IsUndo);
        Assert.Equal(inverseProof,redo.VerifyGeneratedProof(undo.EncodeCurrentProof(inverseProof),new(undo.Intent)));
        Assert.Contains(expectedA,redo.Intent.Expectations);
        Assert.Contains(expectedB,redo.Intent.Expectations);
        Assert.Equal(152,redo.EncodeCurrentProof(new(100,105,new string('E',64))).Length);
        Assert.Throws<InvalidOperationException>(()=>c.CreateInverse(Guid.NewGuid(),Result(c),Ack(c,proof),Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(()=>c.CreateInverse(thirdOwner,new(SqlWriteExecutionState.Unconfirmed),Ack(c,proof),Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(()=>c.CreateInverse(thirdOwner,Result(c),Ack(c,proof) with { MatchesCurrent=false },Guid.NewGuid()));
    }

    [Fact]
    public void ThirdRequiresSeparateClientCandidateAndExactServerGateWithTheExistingOwnerAndStockPredicates()
    {
        var original=Original(Guid.NewGuid());
        var row=new BuyRow(11,"System","material A","m",15m,2m,"part_stock","","","",null,"","","",
            null,null,"","",false,10.25m,0m,false,false,[],SystemId:8)
            { ProcurementId=original.ProcurementId,SingleIndependentArrival=false,TwoIndependentArrivals=true };
        var basis=new ScopedBuySnapshot(new([row],[],"",Day),new(original.ProtocolEpoch,15,5,6),
            new[]{original}.ToImmutableDictionary(o=>(o.PositionId,o.Field)),null,17,true,true)
            { FirstReceiptRegistered=true,NextReceiptRegistered=true,ThirdReceiptRegistered=true };
        ScopedBuySnapshot WithRow(BuyRow changed)=>basis with { Snapshot=basis.Snapshot with { Rows=[changed] } };
        Assert.True(CanSelectThirdReceipt(basis,11));
        Assert.False(CanSelectThirdReceipt(basis with { ThirdReceiptRegistered=false },11));
        Assert.False(CanSelectThirdReceipt(WithRow(row with { TwoIndependentArrivals=false }),11));
        Assert.False(CanSelectNextReceipt(basis,11));
        Assert.False(CanSelectThirdReceipt(WithRow(row with { SingleIndependentArrival=true }),11));
        Assert.False(CanSelectThirdReceipt(WithRow(row with { Received=15m }),11));
        Assert.False(CanSelectThirdReceipt(WithRow(row with { Issued=1m }),11));
        Assert.False(CanSelectThirdReceipt(WithRow(row with { ProcurementId=91 }),11));
        Assert.False(CanSelectThirdReceipt(basis with { HistoryLost=true },11));
        Assert.False(CanSelectThirdReceipt(basis with { NextReceiptRegistered=false },11));
        Assert.False(CanSelectThirdReceipt(basis with { FirstReceiptRegistered=false },11));
        Assert.False(CanSelectThirdReceipt(basis with { ProjectionAdmitted=false },11));
        Assert.Throws<SqlWriteDependencyException>(()=>
        {
            _=PrepareThirdReceiptAsync("no connection",Nonce,basis with { ThirdReceiptRegistered=false },basis.Cursor,new(11,2m),
                Day,Doc,Note,Guid.NewGuid());
        });

        using var gate=new SqlCommand();
        var predicate=OwnedFirstReceipt.BindThirdEnabledPredicate(gate);
        Assert.Equal(OwnedFirstReceipt.ThirdFixtureKind,gate.Parameters["@thirdReceiptKind"].Value);
        Assert.Contains("protocol_version=2 AND enabled=1",predicate);
        Assert.Contains("c.name=N'operation_id'",predicate);
        Assert.Contains("i.is_primary_key=1",predicate);
        Assert.Contains("AND z.key_ordinal>1",predicate);
        var continuation=Source("SqlServerProcurement.NextReceipt.Continuation.cs");
        Assert.Contains("IsThirdEnabled(conn,tx) || !OwnedFirstReceipt.ReviewedShape(conn,tx)",continuation);
        Assert.Contains("ReadReceiptStock(conn,tx,position,lockRows:false,firstReceipt:false,thirdReceipt:true)",continuation);
        Assert.Contains("First.MatchesCompleteNative(conn,tx,locked,next:false)",continuation);
        Assert.Contains("Second.MatchesCompleteNative(conn,tx,locked,next:true)",continuation);
        Assert.Contains("ReadPriorArrivalJournalByOperation(conn,tx,previous.original",continuation);
        Assert.Contains("VerifyPriorAdd(previous,Ledger,journal)",continuation);
        Assert.DoesNotContain("ApplyIndependentMovementBatch",continuation); // no new writer
        var route=Source("SqlServerProcurement.NextReceipt.cs");
        Assert.Contains("retainedPair.MatchesLedger(ReadReceiptStock(conn,tx,PositionId,lockRows,firstReceipt:false,thirdReceipt:true),own)",route);
        Assert.Contains("retainedPair.MatchesNative(conn,tx,lockRows)",route);
        Assert.DoesNotContain("meta.rev",continuation);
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
