using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    private static SqlWriteDependencyException ThirdReceiptUnavailable()=>
        new("Не подтверждены два исходных прихода без выдач и правок или точный остаток поставки. Обновите список.");

    // Candidate only: the third menu stays disabled until the single
    // selected click-time native/journal proof has completed in the background.
    internal static bool CanSelectThirdReceipt(ScopedBuySnapshot displayed,long position)=>
        ReceiptOriginal(displayed,position,subsequent:true,third:true) is not null;

    // Menu-local exact proof. Its captured owner/cursor/pair can be consumed
    // once to make a *new* typed command after the standard editable dialog.
    // The writer still locks and revalidates the full pair before mutation;
    // a stale modal never reuses or replays anyone's receipt.
    internal sealed class ThirdReceiptOffer
    {
        private readonly ScopedBuySnapshot basis;
        private readonly SqlWriteFeedCursor observed;
        private readonly SqlProcurementFieldOriginal original;
        private readonly long? planned;
        private readonly OwnedFirstReceipt.RetainedArrivalPair pair;
        private readonly string nonce;
        private int consumed;

        internal ThirdReceiptOffer(ScopedBuySnapshot basis,SqlWriteFeedCursor observed,SqlProcurementFieldOriginal original,
            long? planned,OwnedFirstReceipt.RetainedArrivalPair pair,string nonce)
            =>(this.basis,this.observed,this.original,this.planned,this.pair,this.nonce)=(basis,observed,original,planned,pair,nonce);

        internal bool MatchesScreen(string nonce,ScopedBuySnapshot displayed,SqlWriteFeedCursor cursor,long position)=>
            Volatile.Read(ref consumed)==0 && this.nonce==nonce && ReferenceEquals(basis,displayed) &&
            ReferenceEquals(observed,cursor) && original.PositionId==position && CanSelectThirdReceipt(displayed,position);

        internal OwnedFirstReceipt CreateCommand(string nonce,ScopedBuySnapshot displayed,SqlWriteFeedCursor cursor,
            MovementInput row,DateTime? date,string doc,string note,Guid session)
        {
            if(!MatchesScreen(nonce,displayed,cursor,row.PositionId) || ValidateMovementBatch([row],"in") is not null ||
                doc.Length>255 || note.Length>4096 || session==Guid.Empty ||
                !pair.MatchesRequest(nonce,original,planned,session,row.Quantity) || Interlocked.Exchange(ref consumed,1)!=0)
                throw ThirdReceiptUnavailable();
            return new OwnedFirstReceipt(nonce,original,row,planned,date?.Date,doc,note,ChangeLog.CurrentUser,
                session,Guid.NewGuid(),retainedPair:pair);
        }
    }

    internal static Task<ThirdReceiptOffer> CaptureThirdReceiptOfferAsync(string cs,string nonce,ScopedBuySnapshot displayed,
        SqlWriteFeedCursor observed,long position,CancellationToken token=default)
    {
        if(!observed.IsCompletedContinuationOf(displayed.Cursor) ||
            ReceiptOriginal(displayed,position,subsequent:true,third:true) is not { } original)
            throw ThirdReceiptUnavailable();
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,observed);
            if(!OwnedFirstReceipt.IsThirdEnabled(conn,tx) || !OwnedFirstReceipt.ReviewedShape(conn,tx))
                throw ThirdReceiptUnavailable();
            OwnedFirstReceipt.RequireOwner(conn,tx,original);
            var bits=OwnedFirstReceipt.ReadPlannedQuantity(conn,tx,position);
            var native=displayed.Snapshot.Rows.Single(r=>r.PositionId==position);
            if(ReadReceiptStock(conn,tx,position,lockRows:false,firstReceipt:false,thirdReceipt:true) is not [var left,var right] ||
                !TryThirdReceiptQuantities(bits,left,right,out var target,out var received) ||
                native.Qty!=target || native.Received!=received)
                throw ThirdReceiptUnavailable();
            var pair=OwnedFirstReceipt.RetainedFirstArrival.ResolvePriorPair(conn,tx,nonce,original,bits,left,right,ct);
            return new ThirdReceiptOffer(displayed,observed,original,bits,pair,nonce);
        },token);
    }

    // Existing preparation pattern for a non-UI typed caller; same exact offer,
    // no second prior-journal lookup or separate application mechanism.
    internal static Task<OwnedFirstReceipt> PrepareThirdReceiptAsync(string cs,string nonce,ScopedBuySnapshot displayed,
        SqlWriteFeedCursor observed,MovementInput row,DateTime? date,string doc,string note,Guid session,
        CancellationToken token=default)
    {
        if(ValidateMovementBatch([row],"in") is not null || doc.Length>255 || note.Length>4096 || session==Guid.Empty)
            throw ThirdReceiptUnavailable();
        var capture=CaptureThirdReceiptOfferAsync(cs,nonce,displayed,observed,row.PositionId,token);
        return PrepareAsync();
        async Task<OwnedFirstReceipt> PrepareAsync() =>
            (await capture.ConfigureAwait(false)).CreateCommand(nonce,displayed,observed,row,date,doc,note,session);
    }

    private static bool TryThirdReceiptQuantities(long? planned,IndependentMovementLedgerRow first,
        IndependentMovementLedgerRow second,out decimal target,out decimal received)
    {
        target=received=0m;
        if(!MatchesNextReceiptLedger([first,second],first,second) ||
            !NativeReceiptQuantity(planned,out target) ||
            !NativeReceiptQuantity(first.QuantityBits,out var a) ||
            !NativeReceiptQuantity(second.QuantityBits,out var b) || a>=target || b>=target-a)
            return false;
        received=a+b;
        return true;
    }

    private static bool FitsReceiptQuantity(decimal quantity,decimal remainder)=>
        quantity>0m && quantity<=remainder &&
        NativeReceiptQuantity(BitConverter.DoubleToInt64Bits((double)quantity),out var normalized) && normalized==quantity;

    internal static bool FitsThirdReceipt(long? planned,IndependentMovementLedgerRow first,
        IndependentMovementLedgerRow second,decimal quantity)=>
        TryThirdReceiptQuantities(planned,first,second,out var target,out var received) &&
        FitsReceiptQuantity(quantity,target-received);

    internal static bool MatchesThirdReceiptLedger(IReadOnlyList<IndependentMovementLedgerRow>? rows,
        IndependentMovementLedgerRow first,IndependentMovementLedgerRow second,IndependentMovementLedgerRow? added)
    {
        if(!MatchesNextReceiptLedger([first,second],first,second) || rows is null ||
            rows.Count!=(added is null?2:3))return false;
        if(added is { } own && (own.Id==first.Id || !MatchesNextReceiptLedger([second,own],second,own)))
            return false;
        return rows.Count(x=>x==first)==1 && rows.Count(x=>x==second)==1 &&
            (added is null || rows.Count(x=>x==added.Value)==1);
    }

    internal sealed partial class OwnedFirstReceipt
    {
        // Only a new, non-REDO second partial can get this origin. There are no
        // changes to the first GRI2 or historical 152-byte next envelopes.
        // Persist the exact first operation/movement locator, not IDs inferred
        // from order or a hash guessed from stored FLOAT/DATE values.
        private const uint NextOriginTag=0x334E5247; // GRN3
        private const uint NextOriginVersion=3;
        private const int NextOriginBytes=InitialOriginBytes+16+sizeof(long);
        internal const string ThirdFixtureKind="fixture32_procurement_third_receipt";

        // Future activation is separate from the current first/next approval.
        // No registry/default/UI changes here; without registration new origins
        // may be exercised only as pure proofs, never as SQL mutations.
        internal const string ThirdReceiptJournalKeySql="""
            EXISTS(SELECT 1 FROM sys.columns c JOIN sys.index_columns k ON k.object_id=c.object_id AND k.column_id=c.column_id
              JOIN sys.indexes i ON i.object_id=k.object_id AND i.index_id=k.index_id
              WHERE c.object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U') AND c.name=N'operation_id'
                AND c.is_nullable=0 AND c.is_computed=0 AND c.user_type_id=c.system_type_id
                AND c.system_type_id=TYPE_ID(N'uniqueidentifier')
                AND i.is_primary_key=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                AND i.type IN(1,2) AND i.data_space_id>0 AND k.key_ordinal=1 AND NOT EXISTS(
                    SELECT 1 FROM sys.index_columns z WHERE z.object_id=i.object_id AND z.index_id=i.index_id AND z.key_ordinal>1))
            """;

        internal static string BindThirdEnabledPredicate(SqlCommand command)
        {
            command.Parameters.Add("@thirdReceiptKind",SqlDbType.NVarChar,64).Value=ThirdFixtureKind;
            return "EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1"+
                " AND DATALENGTH(kind)=DATALENGTH(@thirdReceiptKind)"+
                " AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@thirdReceiptKind)) AND "+ThirdReceiptJournalKeySql;
        }

        internal static bool ReviewedThirdPrerequisites(SqlConnection conn,SqlTransaction tx)
        {
            using var command=new SqlCommand {Connection=conn,Transaction=tx,CommandTimeout=5};
            command.CommandText="SELECT CASE WHEN "+BindEnabledPredicate(command)+" AND "+
                BindNextEnabledPredicate(command)+" AND "+ThirdReceiptJournalKeySql+" THEN 1 ELSE 0 END;";
            return Equals(command.ExecuteScalar(),1) && ReviewedShape(conn,tx);
        }

        internal static bool IsThirdEnabled(SqlConnection conn,SqlTransaction tx)
        {
            using var command=new SqlCommand {Connection=conn,Transaction=tx,CommandTimeout=5};
            command.CommandText="SELECT CASE WHEN "+BindEnabledPredicate(command)+" AND "+
                BindNextEnabledPredicate(command)+" AND "+BindThirdEnabledPredicate(command)+" THEN 1 ELSE 0 END;";
            return Equals(command.ExecuteScalar(),1);
        }

        private static byte[] EncodeNextOrigin(SqlProcurementFieldOriginal original,long planned,
            MovementInput row,DateTime? day,RetainedFirstArrival first)
        {
            using var memory=new MemoryStream(NextOriginBytes);
            using var w=new BinaryWriter(memory);
            WriteArrivalOrigin(w,NextOriginTag,NextOriginVersion,original,planned,row,day);
            SqlWriteBinaryCodec.WriteGuid(w,first.Evidence.Request.OperationId);
            w.Write(first.Ledger.Id);
            if(memory.Length!=NextOriginBytes)throw new InvalidDataException("Invalid second arrival origin size.");
            return memory.ToArray();
        }

        private static bool TryReadNextOrigin(byte[] generated,SqlProcurementFieldOriginal original,long planned,
            RetainedFirstArrival first,out MovementInput row,out DateTime? day)
        {
            return TryReadNextOriginLink(generated,original,planned,out row,out day,out var firstOperation,out var firstMovement) &&
                firstOperation==first.Evidence.Request.OperationId && firstMovement==first.Ledger.Id;
        }

        private static bool TryReadNextOriginLink(byte[] generated,SqlProcurementFieldOriginal original,long planned,
            out MovementInput row,out DateTime? day,out Guid firstOperation,out long firstMovement)
        {
            row=default!;day=null;firstOperation=Guid.Empty;firstMovement=0;
            if(generated.Length!=ProofBytes+NextOriginBytes)return false;
            using var memory=new MemoryStream(generated,ProofBytes,NextOriginBytes,writable:false);
            using var reader=new BinaryReader(memory);
            if(!TryReadArrivalOrigin(reader,NextOriginTag,NextOriginVersion,original,planned,out row,out day))return false;
            firstOperation=SqlWriteBinaryCodec.ReadGuid(reader);
            firstMovement=reader.ReadInt64();
            return firstOperation!=Guid.Empty && firstMovement>0 && memory.Position==memory.Length;
        }

        // A locator alone is not an admitted journal. It only identifies the
        // physical A/B rows before the first PK journal and both native proofs.
        internal static (IndependentMovementLedgerRow First,IndependentMovementLedgerRow Second,Guid FirstOperation)? ResolvePriorLocators(
            string nonce,SqlProcurementFieldOriginal original,long? planned,IndependentMovementLedgerRow left,
            IndependentMovementLedgerRow right,PriorArrivalJournal next)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !PlainFirstReceiptOwner(original) ||
                next.Request.ProtocolEpoch!=original.ProtocolEpoch || next.Request.OperationId==Guid.Empty ||
                next.Request.ClientSessionId==Guid.Empty || !IsDigest(next.Request.RequestFingerprint) ||
                !TryThirdReceiptQuantities(planned,left,right,out _,out _))return null;
            try
            {
                if(planned is not long bits ||
                    !TryReadNextOriginLink(next.Generated,original,bits,out var secondRow,out _,out var firstOperation,out var firstMovement) ||
                    firstOperation==next.Request.OperationId)return null;
                var proof=DecodeProof(next.Generated[..ProofBytes],next.Request,nonce);
                if(proof.MovementId==firstMovement)return null;
                var ordered=left.Id==firstMovement && right.Id==proof.MovementId ? (First:left,Second:right) :
                    right.Id==firstMovement && left.Id==proof.MovementId ? (First:right,Second:left) : default;
                if(ordered.First.Id<=0 || ordered.Second.QuantityBits!=BitConverter.DoubleToInt64Bits((double)secondRow.Quantity))return null;
                return (ordered.First,ordered.Second,firstOperation);
            }
            catch(Exception ex) when(ex is IOException or ArgumentException or OverflowException or SqlWriteDependencyException or InvalidDataException)
            { return null; }
        }

        internal sealed partial class RetainedFirstArrival
        {
            internal bool CanRecordNextOrigin(string nonce,SqlProcurementFieldOriginal current,long? planned,
                Guid session,decimal quantity,string doc,string note,string actor) =>
                previous.initialOriginBytes is not null && MatchesRequest(nonce,current,planned,session,quantity) &&
                doc.Length<=255 && note.Length<=4096 && actor.Length<=64 &&
                CanRecordInitialOrigin(planned,quantity,doc,note,actor) &&
                NativeReceiptQuantity(planned,out var target) &&
                NativeReceiptQuantity(Ledger.QuantityBits,out var received) && quantity<target-received;

            internal static RetainedArrivalPair ResolvePriorPair(SqlConnection conn,SqlTransaction tx,string nonce,
                SqlProcurementFieldOriginal original,long? planned,IndependentMovementLedgerRow left,
                IndependentMovementLedgerRow right,CancellationToken ct)
            {
                if(tx.Connection!=conn || tx.IsolationLevel!=IsolationLevel.Snapshot)throw ThirdReceiptUnavailable();
                var next=ReadNextPriorArrivalJournal(conn,tx,original,left.Id,right.Id,ct);
                if(next is null || ResolvePriorLocators(nonce,original,planned,left,right,next) is not { } locators)
                    throw ThirdReceiptUnavailable();
                var first=ReadPriorArrivalJournalByOperation(conn,tx,original,locators.First.Id,locators.FirstOperation,
                    next:false,locked:false,ct);
                if(first is null)throw ThirdReceiptUnavailable();
                var nativeA=ReadPriorNativeMovement(conn,tx,original,locators.First);
                var nativeB=ReadPriorNativeMovement(conn,tx,original,locators.Second);
                var pair=RetainedArrivalPair.Resolve(nonce,original,planned,locators.First,nativeA.Date,nativeA.Document!,nativeA.Note!,nativeA.User!,first,
                    locators.Second,nativeB.Date,nativeB.Document!,nativeB.Note!,nativeB.User!,next);
                // The selected native rows and journals were already read in
                // this snapshot: only the two exact audit rows remain to prove.
                if(pair is null ||
                    pair.First.previous.ReadNativeProof(conn,tx,nativeA,pair.First.Evidence.Proof.AuditId,locked:false,retainedText:true)!=pair.First.Evidence.Proof ||
                    pair.Second.previous.ReadNativeProof(conn,tx,nativeB,pair.Second.Evidence.Proof.AuditId,locked:false,retainedText:true)!=pair.Second.Evidence.Proof)
                    throw ThirdReceiptUnavailable();
                return pair;
            }

            internal bool MatchesCompleteNative(SqlConnection conn,SqlTransaction tx,bool locked,bool next)
            {
                // Both prior journals are proved again by operation PK,
                // including receipt and notification, under the writer's
                // already held physical owner and position-range protection.
                var journal=ReadPriorArrivalJournalByOperation(conn,tx,previous.original,Evidence.Proof.MovementId,
                    Evidence.Request.OperationId,next,locked,default);
                if(journal is null)return false;
                try
                {
                    return VerifyPriorAdd(previous,Ledger,journal) is { } exact && exact.Proof==Evidence.Proof &&
                        previous.ReadNativeProof(conn,tx,Evidence.Proof.MovementId,Evidence.Proof.AuditId,locked,retainedText:true)==Evidence.Proof;
                }
                catch(Exception ex) when(ex is IOException or ArgumentException or OverflowException or SqlWriteDependencyException or InvalidDataException)
                { return false; }
            }

            // Recover only the versioned second ADD from its exact retained
            // first witness. Read-only proof, not a way of originating another
            // request from historic 152-byte or REDO records.
            internal static RetainedFirstArrival? ResolveNextEvidence(string nonce,
                SqlProcurementFieldOriginal original,long? planned,RetainedFirstArrival first,
                IndependentMovementLedgerRow ledger,DateTime? day,string doc,string note,string actor,
                PriorArrivalJournal journal)
            {
                var request=journal.Request;
                if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !PlainFirstReceiptOwner(original) ||
                    request.ProtocolEpoch!=original.ProtocolEpoch || request.OperationId==Guid.Empty ||
                    request.OperationId==first.Evidence.Request.OperationId || request.ClientSessionId==Guid.Empty ||
                    !IsDigest(request.RequestFingerprint) ||
                    !MatchesNextReceiptLedger([first.Ledger,ledger],first.Ledger,ledger) ||
                    !NativeReceiptQuantity(ledger.QuantityBits,out var quantity) ||
                    !first.CanRecordNextOrigin(nonce,original,planned,request.ClientSessionId,quantity,doc,note,actor) ||
                    ValidateMovementBatch([new(original.PositionId,quantity)],"in") is not null)return null;
                try
                {
                    if(planned is not long bits ||
                        !TryReadNextOrigin(journal.Generated,original,bits,first,out var secondRow,out var exactDate) ||
                        secondRow.Quantity!=quantity || exactDate!=day ||
                        BitConverter.DoubleToInt64Bits((double)secondRow.Quantity)!=ledger.QuantityBits)return null;
                    var matched=new OwnedFirstReceipt(nonce,original,secondRow,planned,exactDate,doc,note,actor,
                        request.ClientSessionId,request.OperationId,retained:first,nextOrigin:true);
                    if(VerifyPriorAdd(matched,ledger,journal) is not { } exact ||
                        exact.Proof.AuditId==first.Evidence.Proof.AuditId)return null;
                    return new(exact.Previous,new(journal.Request,exact.Proof));
                }
                catch(Exception ex) when(ex is IOException or ArgumentException or OverflowException or SqlWriteDependencyException or InvalidDataException)
                { return null; }
            }
        }

        // Two independent exact ADD journal witnesses, ordered by explicit
        // first-link binding, never by movement ID/time. This type carries the
        // exact proof for C; SQL preparation and apply both additionally
        // verify the native rows and audit under the same owner/checkpoint.
        internal sealed class RetainedArrivalPair
        {
            internal RetainedFirstArrival First { get; }
            internal RetainedFirstArrival Second { get; }
            private RetainedArrivalPair(RetainedFirstArrival first,RetainedFirstArrival second)
                =>(First,Second)=(first,second);

            internal static RetainedArrivalPair? Resolve(string nonce,SqlProcurementFieldOriginal original,
                long? planned,IndependentMovementLedgerRow first,DateTime? firstDay,string firstDoc,string firstNote,string firstActor,
                PriorArrivalJournal firstJournal,IndependentMovementLedgerRow second,DateTime? secondDay,string secondDoc,
                string secondNote,string secondActor,PriorArrivalJournal secondJournal)
            {
                var a=RetainedFirstArrival.ResolveInitialEvidence(nonce,original,planned,first,
                    firstDay,firstDoc,firstNote,firstActor,firstJournal);
                if(a is null)return null;
                var b=RetainedFirstArrival.ResolveNextEvidence(nonce,original,planned,a,second,
                    secondDay,secondDoc,secondNote,secondActor,secondJournal);
                return b is null ? null : new(a,b);
            }

            internal bool MatchesRequest(string nonce,SqlProcurementFieldOriginal current,long? planned,Guid session,decimal quantity) =>
                First.MatchesRequest(nonce,current,planned,session,quantity) &&
                Second.MatchesRequest(nonce,current,planned,session,quantity) &&
                FitsThirdReceipt(planned,First.Ledger,Second.Ledger,quantity);

            internal bool MatchesLedger(IReadOnlyList<IndependentMovementLedgerRow>? rows,IndependentMovementLedgerRow? own) =>
                MatchesThirdReceiptLedger(rows,First.Ledger,Second.Ledger,own);

            internal bool MatchesNative(SqlConnection conn,SqlTransaction tx,bool locked) =>
                First.MatchesCompleteNative(conn,tx,locked,next:false) &&
                Second.MatchesCompleteNative(conn,tx,locked,next:true);
        }
    }
}
