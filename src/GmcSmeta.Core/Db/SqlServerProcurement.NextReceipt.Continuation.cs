using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    // This bounded proof is not an admission. An independently registered
    // third operation, typed locator and native apply checks are still needed.
    internal static bool FitsThirdReceipt(long? planned,IndependentMovementLedgerRow first,
        IndependentMovementLedgerRow second,decimal quantity)
    {
        if(!MatchesNextReceiptLedger([first,second],first,second) ||
            !NativeReceiptQuantity(planned,out var target) ||
            !NativeReceiptQuantity(first.QuantityBits,out var a) ||
            !NativeReceiptQuantity(second.QuantityBits,out var b) ||
            a>=target || b>=target-a || quantity<=0m || quantity>target-a-b)
            return false;
        return NativeReceiptQuantity(BitConverter.DoubleToInt64Bits((double)quantity),out var normalized) && normalized==quantity;
    }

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
        internal static bool IsThirdEnabled(SqlConnection conn,SqlTransaction tx)
        {
            using var command=new SqlCommand {Connection=conn,Transaction=tx,CommandTimeout=5};
            command.Parameters.Add("@thirdReceiptKind",SqlDbType.NVarChar,64).Value=ThirdFixtureKind;
            command.CommandText="SELECT CASE WHEN "+BindEnabledPredicate(command)+" AND "+
                BindNextEnabledPredicate(command)+" AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1"+
                " AND DATALENGTH(kind)=DATALENGTH(@thirdReceiptKind)"+
                " AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@thirdReceiptKind)) THEN 1 ELSE 0 END;";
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
            row=default!;day=null;
            if(generated.Length!=ProofBytes+NextOriginBytes)return false;
            using var memory=new MemoryStream(generated,ProofBytes,NextOriginBytes,writable:false);
            using var reader=new BinaryReader(memory);
            return TryReadArrivalOrigin(reader,NextOriginTag,NextOriginVersion,original,planned,out row,out day) &&
                SqlWriteBinaryCodec.ReadGuid(reader)==first.Evidence.Request.OperationId &&
                reader.ReadInt64()==first.Ledger.Id && memory.Position==memory.Length;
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
        // pure proof for future C; native checks remain mandatory before write,
        // under the selected owner, range locks and complete stock read.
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
                First.MatchesNative(conn,tx,locked) && Second.MatchesNative(conn,tx,locked);
        }
    }
}
