using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    // This bounded second-arrival route is a separate capability: an installed
    // first-arrival adapter alone must never authorize a wider ledger mutation.
    // Resolve only the selected source's existing typed first arrival. No
    // in-memory history/own prior session requirement; this is a NEW operation,
    // never an inverse or replay of the prior operator's request.
    internal static Task<OwnedFirstReceipt> PrepareNextReceiptAsync(string cs,string nonce,ScopedBuySnapshot displayed,
        SqlWriteFeedCursor observed,MovementInput row,DateTime? date,string doc,string note,Guid session,
        CancellationToken token=default)
    {
        var invalid=ValidateMovementBatch([row],"in");
        if(invalid is not null || doc.Length>255 || note.Length>4096 || session==Guid.Empty ||
            !observed.IsCompletedContinuationOf(displayed.Cursor) ||
            ReceiptOriginal(displayed,row.PositionId,subsequent:true) is not { } original)
            throw new SqlWriteDependencyException(invalid ?? "Не подтверждён точный исходный частичный приход.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,observed);
            if(!OwnedFirstReceipt.IsNextEnabled(conn,tx) || !OwnedFirstReceipt.ReviewedShape(conn,tx))
                throw NextReceiptUnavailable();
            OwnedFirstReceipt.RequireOwner(conn,tx,original);
            var bits=OwnedFirstReceipt.ReadPlannedQuantity(conn,tx,row.PositionId);
            var native=displayed.Snapshot.Rows.Single(r=>r.PositionId==row.PositionId);
            if(ReadReceiptStock(conn,tx,row.PositionId,lockRows:false,firstReceipt:false) is not [var prior] ||
                !MatchesNextReceiptLedger([prior],prior,null) ||
                !NativeReceiptQuantity(bits,out var planned) || !NativeReceiptQuantity(prior.QuantityBits,out var received) ||
                native.Qty!=planned || native.Received!=received || !FitsNextReceipt(bits,prior.QuantityBits,row.Quantity))
                throw NextReceiptUnavailable();
            // Same Snapshot as the source, stock and cursor. Do not refresh
            // the procurement grid or search the journal during grid loading.
            var retained=OwnedFirstReceipt.RetainedFirstArrival.ResolvePriorArrival(conn,tx,nonce,original,bits,prior,ct);
            var actor=ChangeLog.CurrentUser;
            // The same snapshot must carry explicit third registration.
            // Existing first/next-only installations keep their old envelope.
            var origin=displayed.ThirdReceiptRegistered && retained.CanRecordNextOrigin(nonce,original,bits,session,row.Quantity,doc,note,actor);
            if(origin && !OwnedFirstReceipt.IsThirdEnabled(conn,tx))throw NextReceiptUnavailable();
            return new OwnedFirstReceipt(nonce,original,row,bits,date?.Date,doc,note,actor,
                session,Guid.NewGuid(),retained:retained,nextOrigin:origin);
        },token);
    }

    private static SqlWriteDependencyException NextReceiptUnavailable()=>
        new("Не подтверждён первый приход без выдач и правок или точный остаток поставки. Обновите список.");

    // Quantity is the same six-sign decimal displayed by the established
    // procurement calculation, backed independently by the unchanged SQL FLOAT.
    private static bool NativeReceiptQuantity(long? bits,out decimal quantity)
    {
        quantity=0m;
        if(bits is not long value || BitConverter.Int64BitsToDouble(value) is not (>0 and <double.PositiveInfinity))
            return false;
        try { quantity=Money.FromDouble(BitConverter.Int64BitsToDouble(value)); }
        catch(OverflowException) { return false; }
        // The narrow route will not silently normalize a historical value
        // outside the established six-sign quantity representation.
        return quantity>0m && BitConverter.DoubleToInt64Bits((double)quantity)==value;
    }

    internal static bool FitsNextReceipt(long? planned,long? prior,decimal quantity)
    {
        return NativeReceiptQuantity(planned,out var target) && NativeReceiptQuantity(prior,out var received) &&
            received<target && FitsReceiptQuantity(quantity,target-received);
    }

    internal static bool MatchesNextReceiptLedger(IReadOnlyList<IndependentMovementLedgerRow>? rows,
        IndependentMovementLedgerRow retained,IndependentMovementLedgerRow? added)
    {
        bool Ordinary(IndependentMovementLedgerRow x)=>x is {Id:>0,Kind:"in",Shipment:null} &&
            NativeReceiptQuantity(x.QuantityBits,out _);
        if(!Ordinary(retained) || rows is null || rows.Count!=(added is null?1:2))return false;
        if(added is { } own && (!Ordinary(own) || own.Id==retained.Id))return false;
        // The inverse of the next receipt removes just its own generated ID;
        // all preceding stock remains exactly the same.
        return added is null ? rows[0]==retained :
            rows.Count(x=>x==retained)==1 && rows.Count(x=>x==added.Value)==1;
    }

    internal sealed partial class OwnedFirstReceipt
    {
        internal const string NextFixtureKind="fixture32_procurement_next_receipt";
        private readonly RetainedFirstArrival? retained;
        private readonly RetainedArrivalPair? retainedPair;

        internal sealed partial class RetainedFirstArrival
        {
            private readonly OwnedFirstReceipt previous;
            internal Source Evidence { get; }
            internal IndependentMovementLedgerRow Ledger=>previous.Ledger(Evidence.Proof)!.Value;

            private RetainedFirstArrival(OwnedFirstReceipt previous,Source evidence)
                =>(this.previous,Evidence)=(previous,evidence);

            internal bool MatchesRequest(string nonce,SqlProcurementFieldOriginal current,long? planned,Guid session,decimal quantity)=>
                nonce==previous.FixtureNonce && session!=Guid.Empty &&
                previous.original.SameOwnership(current) && planned==previous.plannedQuantityBits &&
                FitsNextReceipt(planned,Ledger.QuantityBits,quantity);

            internal bool MatchesNative(SqlConnection conn,SqlTransaction tx,bool locked)
            {
                // Both the original receipt bytes and the original movement +
                // audit after-image must survive an add, undo, or redo unchanged.
                return previous.ReadProtected(conn,tx,Evidence.Request,default)==Evidence.Proof &&
                    previous.ReadNativeProof(conn,tx,Evidence.Proof.MovementId,Evidence.Proof.AuditId,locked,retainedText:true)==Evidence.Proof;
            }
        }

        // Predicate is kept separately so the existing procurement admission
        // query can return both capabilities without a second SQL round trip.
        internal static string BindNextEnabledPredicate(SqlCommand command)
        {
            command.Parameters.Add("@nextReceiptKind",SqlDbType.NVarChar,64).Value=NextFixtureKind;
            return "EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1"+
                " AND DATALENGTH(kind)=DATALENGTH(@nextReceiptKind)"+
                " AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@nextReceiptKind)) AND "+NextReceiptAuditKeySql;
        }

        // Reused by the optional installer BEFORE registration; no circular
        // prerequisite or second variant of the exact native-index predicate.
        internal const string NextReceiptAuditKeySql="""
                 EXISTS(SELECT 1 FROM sys.columns c JOIN sys.index_columns k ON k.object_id=c.object_id AND k.column_id=c.column_id
                   JOIN sys.indexes i ON i.object_id=k.object_id AND i.index_id=k.index_id
                   WHERE c.object_id=OBJECT_ID(N'dbo.change_log',N'U') AND c.name=N'id'
                     AND c.is_nullable=0 AND c.is_computed=0 AND c.user_type_id=c.system_type_id
                     AND c.system_type_id IN(TYPE_ID(N'int'),TYPE_ID(N'bigint'))
                     AND i.is_primary_key=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                     AND i.type IN(1,2) AND i.data_space_id>0 AND k.key_ordinal=1 AND NOT EXISTS(
                         SELECT 1 FROM sys.index_columns z WHERE z.object_id=i.object_id AND z.index_id=i.index_id AND z.key_ordinal>1))
                 """;

        internal static bool ReviewedNextPrerequisites(SqlConnection conn,SqlTransaction tx)
        {
            // Installer and status need this proof before activation, without
            // assuming their own registry row already exists.
            using var command=new SqlCommand {Connection=conn,Transaction=tx,CommandTimeout=5};
            command.CommandText="SELECT CASE WHEN "+BindEnabledPredicate(command)+" AND "+NextReceiptAuditKeySql+
                " THEN 1 ELSE 0 END;";
            return Equals(command.ExecuteScalar(),1) && ReviewedShape(conn,tx);
        }

        internal static bool IsNextEnabled(SqlConnection conn,SqlTransaction tx)
        {
            // Requires independent activation and its existing first-approval
            // prerequisite. No defaults, no widened adapter catalog.
            using var command=new SqlCommand {Connection=conn,Transaction=tx};
            command.CommandText="SELECT CASE WHEN "+BindEnabledPredicate(command)+" AND "+
                BindNextEnabledPredicate(command)+" THEN 1 ELSE 0 END;";
            return Equals(command.ExecuteScalar(),1);
        }

        internal bool MatchesReceiptStock(SqlConnection conn,SqlTransaction tx,IndependentMovementLedgerRow? own,bool lockRows)
        {
            if(objectIssue is not null)return IsObjectReturnEnabled(conn,tx) && objectIssue.MatchesCurrent(conn,tx,own,lockRows);
            if(retainedPair is not null)
                return IsThirdEnabled(conn,tx) &&
                    retainedPair.MatchesLedger(ReadReceiptStock(conn,tx,PositionId,lockRows,firstReceipt:false,thirdReceipt:true),own) &&
                    retainedPair.MatchesNative(conn,tx,lockRows);
            if(retained is null)return MatchesFirstReceiptStock(conn,tx,PositionId,own,lockRows);
            return IsNextEnabled(conn,tx) &&
                MatchesNextReceiptLedger(ReadReceiptStock(conn,tx,PositionId,lockRows,firstReceipt:false),retained.Ledger,own) &&
                retained.MatchesNative(conn,tx,lockRows);
        }

        private void RequireReceiptStock(SqlConnection conn,SqlTransaction tx,IndependentMovementLedgerRow? own)
        {
            if(objectIssue is not null)
            {
                if(tx.Connection!=conn || tx.IsolationLevel!=IsolationLevel.ReadCommitted || !MatchesReceiptStock(conn,tx,own,lockRows:true))
                    throw ObjectReturnUnavailable();
                return;
            }
            if(retained is null && retainedPair is null)
            {
                RequireFirstReceiptStock(conn,tx,PositionId,own);
                return;
            }
            if(tx.Connection!=conn || tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
                !MatchesReceiptStock(conn,tx,own,lockRows:true))
                throw retainedPair is not null ? ThirdReceiptUnavailable() : NextReceiptUnavailable();
        }
    }
}
