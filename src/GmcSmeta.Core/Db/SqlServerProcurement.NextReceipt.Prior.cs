using System.Buffers.Binary;
using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    internal sealed partial class OwnedFirstReceipt
    {
        // The v1 journal has only the operation PK, not a movement locator.
        // Restrict the one-time explicit preparation to a finite journal and
        // at most two exact candidates. A future version needs an indexed
        // typed locator, not a scan of arbitrary history after every grid read.
        internal const int PriorReceiptJournalLimit=65_536;
        internal const string PriorReceiptCandidateSql="""
            IF EXISTS(SELECT 1 FROM dbo.gmc_write_operations ORDER BY operation_id
                OFFSET @journalLimit ROWS FETCH NEXT 1 ROWS ONLY)
                THROW 51006,'Selected receipt lookup exceeds reviewed journal budget',1;
            SELECT TOP(2) operation_id,client_session_id,request_hash,generated_identity,
                CASE WHEN DATALENGTH(receipt)=@receiptBytes THEN receipt END,
                CASE WHEN DATALENGTH(notification)=@notificationBytes THEN notification END
            FROM dbo.gmc_write_operations
            WHERE receipt_version=@receiptVersion AND outcome=1
              AND DATALENGTH(generated_identity)=@proofBytes
              AND SUBSTRING(generated_identity,@movementOffset,8)=@movement
              AND SUBSTRING(notification,@targetOffset,@targetBytes)=@target;
            """;

        internal sealed record PriorArrivalJournal(SqlWriteGeneratedIds.RequestIdentity Request,
            byte[] Generated,byte[] Receipt,byte[] Notification);

        // Binary target and generated-ID offsets are defined by the existing
        // protocol, not by LIKE/parsed audit text, time, or a displayed total.
        internal static void BindPriorReceiptLookup(SqlCommand command,long position,long movement)
        {
            if(movement<=0)throw NextReceiptUnavailable();
            var target=new SqlWriteTarget(SqlWriteEntity.Position,position,"procurement_first_receipt");
            using var buffer=new MemoryStream();
            using(var writer=new BinaryWriter(buffer,Encoding.UTF8,leaveOpen:true))SqlWriteBinaryCodec.Target(writer,target);
            var address=buffer.ToArray();
            var movementBytes=new byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(movementBytes,movement);
            command.Parameters.Add("@journalLimit",SqlDbType.Int).Value=PriorReceiptJournalLimit;
            command.Parameters.Add("@receiptVersion",SqlDbType.Int).Value=SqlWriteReceiptCodec.Version;
            command.Parameters.Add("@proofBytes",SqlDbType.Int).Value=ProofBytes+InitialOriginBytes;
            command.Parameters.Add("@movementOffset",SqlDbType.Int).Value=SqlWriteGeneratedIds.PayloadBytes(1)-sizeof(long)+1;
            command.Parameters.Add("@movement",SqlDbType.Binary,sizeof(long)).Value=movementBytes;
            command.Parameters.Add("@targetOffset",SqlDbType.Int).Value=SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch:true)+1;
            command.Parameters.Add("@targetBytes",SqlDbType.Int).Value=address.Length;
            command.Parameters.Add("@target",SqlDbType.VarBinary,address.Length).Value=address;
            command.Parameters.Add("@notificationBytes",SqlDbType.Int).Value=SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch:true)+address.Length;
            command.Parameters.Add("@receiptBytes",SqlDbType.Int).Value=InitialReceiptBytes(target);
        }

        private static int InitialReceiptBytes(SqlWriteTarget target)=>
            SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch:false)+SqlWriteBinaryCodec.TargetSize(target)+
            SqlWriteBinaryCodec.ScalarSize(SqlWriteValue.From(null))+SqlWriteBinaryCodec.ScalarSize(SqlWriteValue.From(new string('F',64)));

        private static PriorArrivalJournal? ReadPriorArrivalJournal(SqlConnection conn,SqlTransaction tx,
            SqlProcurementFieldOriginal original,long movement,CancellationToken ct)
        {
            if(tx.Connection!=conn || tx.IsolationLevel!=IsolationLevel.Snapshot)throw NextReceiptUnavailable();
            using var command=new SqlCommand(PriorReceiptCandidateSql,conn,tx) { CommandTimeout=8 };
            BindPriorReceiptLookup(command,original.PositionId,movement);
            using var cancel=SqlReadCancellation.Register(command,ct);
            using var reader=SqlReadCancellation.ExecuteReader(command,ct);
            if(!reader.Read())return null;
            // All projected LOBs have their exact size checked on the server.
            // A malformed or ambiguous candidate never authorizes an arrival.
            if(reader.IsDBNull(3) || reader.IsDBNull(4) || reader.IsDBNull(5))return null;
            var journal=new PriorArrivalJournal(new(reader.GetGuid(0),reader.GetGuid(1),original.ProtocolEpoch,
                Convert.ToHexString((byte[])reader.GetValue(2))),
                (byte[])reader.GetValue(3),(byte[])reader.GetValue(4),(byte[])reader.GetValue(5));
            return !reader.Read() && !reader.NextResult() ? journal : null;
        }

        private static bool IsDigest(string? text)=>text is { Length:64 } && text.All(char.IsAsciiHexDigitUpper);

        private static SqlWriteValue? ReadInitialReceiptValue(PriorArrivalJournal journal,SqlWriteTarget target)
        {
            if(journal.Receipt.Length!=InitialReceiptBytes(target))return null;
            using var buffer=new MemoryStream(journal.Receipt,writable:false);
            using var reader=new BinaryReader(buffer);
            var request=journal.Request;
            if(!SqlWriteBinaryCodec.MatchesJournalIdentity(reader,SqlWriteReceiptCodec.Version,
                request.OperationId,request.ClientSessionId,null,request.RequestFingerprint) ||
                SqlWriteBinaryCodec.ReadJournalCount(reader,SqlWriteBinaryCodec.MinTargetSize+2,expectedCount:1)!=1 ||
                SqlWriteBinaryCodec.Target(reader)!=target || SqlWriteBinaryCodec.Scalar(reader).Value is not null)
                return null;
            var after=SqlWriteBinaryCodec.Scalar(reader);
            return buffer.Position==buffer.Length && after.Value is string hash && IsDigest(hash) ? after : null;
        }

        // The old JSON hash loses invalid UTF-16 code units. A literal U+FFFD
        // could also be the substitution for an unpaired surrogate, so do not
        // infer old text from such a history. This does not change v1 writing.
        private static readonly UTF8Encoding StrictPriorTextEncoding=new(false,true);
        private static bool UnambiguousPriorText(string? value)
        {
            if(value is null)return true;
            if(value.Contains('\uFFFD'))return false;
            try { _=StrictPriorTextEncoding.GetByteCount(value); return true; }
            catch(EncoderFallbackException) { return false; }
        }

        // A v2 initial ADD stores only what SQL FLOAT/DATE cannot retain
        // (including the exact decimal scale) plus explicit owner/address.
        // Strings are already present on that exact native movement. We check
        // the complete typed intent, original receipt, journal and native proof;
        // no sensitive note or actor is duplicated in the journal suffix.
        private const uint InitialOriginVersion=2;
        private const uint InitialOriginTag=0x32495247; // GRI2
        private const int InitialOriginBytes=2*sizeof(uint)+6*sizeof(long)+4*sizeof(int);

        private static byte[] EncodeInitialOrigin(SqlProcurementFieldOriginal original,long planned,
            MovementInput row,DateTime? day)
        {
            using var memory=new MemoryStream(InitialOriginBytes);
            using var w=new BinaryWriter(memory);
            WriteArrivalOrigin(w,InitialOriginTag,InitialOriginVersion,original,planned,row,day);
            if(memory.Length!=InitialOriginBytes)throw new InvalidDataException("Invalid first arrival origin size.");
            return memory.ToArray();
        }

        // Common wire fields: keep the original GRI2 prefix byte-for-byte.
        private static void WriteArrivalOrigin(BinaryWriter writer,uint tag,uint version,
            SqlProcurementFieldOriginal original,long planned,MovementInput row,DateTime? day)
        {
            writer.Write(tag); writer.Write(version);
            writer.Write((long)original.ContractId); writer.Write((long)original.Identity.SystemId);
            writer.Write(original.ProcurementId); writer.Write(row.PositionId); writer.Write(planned);
            writer.Write(row.Quantity); writer.Write(day?.Ticks ?? -1L);
        }

        private static bool TryReadInitialOrigin(byte[] generated,SqlProcurementFieldOriginal original,long planned,
            out MovementInput row,out DateTime? day)
        {
            row=default!; day=null;
            if(generated.Length!=ProofBytes+InitialOriginBytes)return false;
            using var memory=new MemoryStream(generated,ProofBytes,InitialOriginBytes,writable:false);
            using var reader=new BinaryReader(memory);
            return TryReadArrivalOrigin(reader,InitialOriginTag,InitialOriginVersion,original,planned,out row,out day)
                && memory.Position==memory.Length;
        }

        private static bool TryReadArrivalOrigin(BinaryReader reader,uint tag,uint version,
            SqlProcurementFieldOriginal original,long planned,out MovementInput row,out DateTime? day)
        {
            row=default!; day=null;
            if(reader.ReadUInt32()!=tag || reader.ReadUInt32()!=version ||
                reader.ReadInt64()!=original.ContractId || reader.ReadInt64()!=original.Identity.SystemId ||
                reader.ReadInt64()!=original.ProcurementId || reader.ReadInt64()!=original.PositionId ||
                reader.ReadInt64()!=planned)return false;
            row=new(original.PositionId,reader.ReadDecimal());
            var ticks=reader.ReadInt64();
            if(ticks!=-1)
            {
                if(ticks<0 || ticks>DateTime.MaxValue.Ticks || ticks%TimeSpan.TicksPerDay!=0)return false;
                day=new DateTime(ticks,DateTimeKind.Unspecified);
            }
            return true;
        }

        // Accept only persisted v2 original data. Historic v1 first supplies,
        // legacy movements and REDO records do not become a new source.
        internal static (OwnedFirstReceipt Previous,Proof Proof)? ResolveInitialPrior(string nonce,
            SqlProcurementFieldOriginal original,long? planned,IndependentMovementLedgerRow ledger,
            DateTime? day,string doc,string note,string actor,PriorArrivalJournal journal)
        {
            var request=journal.Request;
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !PlainFirstReceiptOwner(original) ||
                request.ProtocolEpoch!=original.ProtocolEpoch || request.OperationId==Guid.Empty || request.ClientSessionId==Guid.Empty ||
                !IsDigest(request.RequestFingerprint) || !MatchesNextReceiptLedger([ledger],ledger,null) ||
                !NativeReceiptQuantity(ledger.QuantityBits,out var quantity) ||
                !NativeReceiptQuantity(planned,out var targetQty) || quantity>=targetQty ||
                ValidateMovementBatch([new(original.PositionId,quantity)],"in") is not null ||
                doc.Length>255 || note.Length>4096 || actor.Length>64 ||
                !UnambiguousPriorText(doc) || !UnambiguousPriorText(note) || !UnambiguousPriorText(actor))return null;
            try
            {
                if(planned is not long plannedBits || !TryReadInitialOrigin(journal.Generated,original,plannedBits,out var firstRow,out var exactDate) ||
                    firstRow.Quantity!=quantity || exactDate!=day || BitConverter.DoubleToInt64Bits((double)firstRow.Quantity)!=ledger.QuantityBits)
                    return null;
                var matched=new OwnedFirstReceipt(nonce,original,firstRow,planned,exactDate,doc,note,actor,
                    request.ClientSessionId,request.OperationId,initialOrigin:true);
                return VerifyPriorAdd(matched,ledger,journal);
            }
            catch(Exception ex) when(ex is IOException or ArgumentException or OverflowException or SqlWriteDependencyException or InvalidDataException)
            { return null; }
        }

        private static (OwnedFirstReceipt Previous,Proof Proof)? VerifyPriorAdd(OwnedFirstReceipt matched,
            IndependentMovementLedgerRow ledger,PriorArrivalJournal journal)
        {
            var request=journal.Request;
            if(new SqlWriteGeneratedIds.RequestIdentity(matched.Intent)!=request)return null;
            var proof=matched.VerifyGeneratedProof(journal.Generated,request);
            if(proof.MovementId!=ledger.Id)return null;
            var target=matched.Intent.Changes.Single().Target;
            if(ReadInitialReceiptValue(journal,target) is not { } expected ||
                !matched.Intent.Changes.Single().Desired.Equals(expected))return null;
            var receipt=new SqlWriteReceipt(matched.Intent,matched.Intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)));
            if(!SqlWriteReceiptCodec.Encode(receipt).SequenceEqual(journal.Receipt) ||
                !SqlWriteNotificationCodec.Encode(receipt,request.ProtocolEpoch).SequenceEqual(journal.Notification))return null;
            return (matched,proof);
        }

        internal sealed partial class RetainedFirstArrival
        {
            // Pure exact journal verification; any SQL caller must additionally
            // prove the native movement and audit under the same snapshot.
            internal static RetainedFirstArrival? ResolveInitialEvidence(string nonce,
                SqlProcurementFieldOriginal original,long? planned,IndependentMovementLedgerRow ledger,
                DateTime? day,string doc,string note,string actor,PriorArrivalJournal journal) =>
                ResolveInitialPrior(nonce,original,planned,ledger,day,doc,note,actor,journal) is { } exact ?
                    new(exact.Previous,new(journal.Request,exact.Proof)) : null;

            internal static RetainedFirstArrival ResolvePriorArrival(SqlConnection conn,SqlTransaction tx,string nonce,
                SqlProcurementFieldOriginal original,long? planned,IndependentMovementLedgerRow ledger,CancellationToken ct)
            {
                // The exact native movement must still have its initially
                // submitted fields, and source/owner/planned qty must reproduce
                // the original immutable request and native digest. A legacy
                // movement has no such terminal typed receipt.
                var native=ReadMovementMutationOriginal(conn,tx,checked((int)original.ContractId),original.PositionId,ledger.Id,lockRows:false);
                if(native is null || native.Id!=ledger.Id || native.PositionId!=original.PositionId ||
                    native.Kind!="in" || native.ShipmentId is not null || native.CreatedAt is null ||
                    BitConverter.DoubleToInt64Bits(native.Quantity)!=ledger.QuantityBits ||
                    native.Document is not string doc || native.Note is not string note || native.User is not string actor ||
                    !UnambiguousPriorText(native.PositionName))throw NextReceiptUnavailable();
                var journal=ReadPriorArrivalJournal(conn,tx,original,ledger.Id,ct);
                if(journal is null || ResolveInitialPrior(nonce,original,planned,ledger,native.Date,doc,note,actor,journal) is not { } exact ||
                    exact.Previous.ReadNativeProof(conn,tx,native,exact.Proof.AuditId,locked:false,retainedText:true)!=exact.Proof)
                    throw NextReceiptUnavailable();
                return new(exact.Previous,new(journal.Request,exact.Proof));
            }
        }
    }
}
