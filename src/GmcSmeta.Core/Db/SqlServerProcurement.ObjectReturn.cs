using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    private static SqlWriteDependencyException ObjectReturnUnavailable()=>
        new("Не подтверждены единственные независимые приход и выдача или доступный возврат с объекта. Обновите закупки.");

    private static bool PlainObjectReturnOwner(SqlProcurementFieldOriginal original)=>
        PlainFirstReceiptOwner(original) && original.Identity.StageSourceId is null &&
        original.Identity.Schema32Fixture && original.Field==SqlProcurementField.Note &&
        original.Identity.Name.Value is string {Length:>0 and <=4096} &&
        original.Identity.Unit.Value is (null or string) &&
        (original.Identity.CatalogId.Value is null || original.Identity.CatalogId.Value is long catalog&&catalog>0) &&
        original.MaterialCompanyId is null && original.Identity.NoteOwner is null && original.Identity.NumericOwner is null &&
        original.LegalOwner is {Schema32Fixture:true,Form:"" or "kp",AnnexNumber:""} owner &&
        original.Identity.Form.MatchesNative(owner.Form) && (owner.CompanyId is null || owner.CompanyId>0);

    private static SqlProcurementFieldOriginal? ObjectReturnOriginal(ScopedBuySnapshot displayed,long position)
    {
        if(!displayed.WriteScope || !displayed.ProjectionAdmitted || displayed.HistoryLost || displayed.Cursor.IsPartial ||
            !displayed.Originals.TryGetValue((position,SqlProcurementField.Note),out var original) ||
            original.ContractId!=displayed.ContractId || original.ProtocolEpoch!=displayed.Cursor.ProtocolEpoch ||
            !PlainObjectReturnOwner(original) ||
            displayed.ReviewedRows?.Includes(position,original.ProcurementId)==false)
            return null;
        return displayed.Snapshot.Rows.SingleOrDefault(r=>r.PositionId==position) is
            {Work:false,OutOfKp:false,ParentPositionId:null} row && row.Qty>0m &&
            row.Issued>0m && row.Received>=row.Issued && row.Received<=row.Qty &&
            row.ProcurementId==original.ProcurementId && row.SystemId==original.Identity.SystemId ? original:null;
    }

    // Only a display candidate: the menu may not enable the command until the
    // exact two physical native rows, no shipment lines and opt-in are proved.
    internal static bool CanSelectObjectReturn(ScopedBuySnapshot displayed,long position)=>
        ObjectReturnOriginal(displayed,position) is not null;

    internal static bool TryObjectReturnPrior(long? planned,IReadOnlyList<IndependentMovementLedgerRow>? rows,
        out IndependentMovementLedgerRow arrival,out IndependentMovementLedgerRow issue,
        out decimal quantity,out decimal received,out decimal issued)
    {
        arrival=issue=default;quantity=received=issued=0m;
        if(rows is not [var a,var b] || a.Id<=0 || b.Id<=0 || a.Id==b.Id ||
            a.Shipment is not null || b.Shipment is not null ||
            !NativeReceiptQuantity(planned,out quantity))return false;
        if(a.Kind=="out" && b.Kind=="in")(a,b)=(b,a);
        if(a.Kind!="in" || b.Kind!="out" || !NativeReceiptQuantity(a.QuantityBits,out received) ||
            !NativeReceiptQuantity(b.QuantityBits,out issued) || received>quantity || issued>received)
            return false;
        arrival=a;issue=b;return true;
    }

    internal static bool MatchesObjectReturnLedger(IReadOnlyList<IndependentMovementLedgerRow>? rows,
        IndependentMovementLedgerRow arrival,IndependentMovementLedgerRow issue,IndependentMovementLedgerRow? own)
    {
        if(arrival is not {Id:>0,Kind:"in",Shipment:null} || issue is not {Id:>0,Kind:"out",Shipment:null} ||
            arrival.Id==issue.Id || !NativeReceiptQuantity(arrival.QuantityBits,out var received) ||
            !NativeReceiptQuantity(issue.QuantityBits,out var issued) || issued>received ||
            rows is null || rows.Count!=(own is null?2:3) ||
            rows.Count(x=>x==arrival)!=1 || rows.Count(x=>x==issue)!=1)return false;
        return own is null || own.Value is {Id:>0,Kind:"back",Shipment:null} returned &&
            returned.Id!=arrival.Id && returned.Id!=issue.Id &&
            NativeReceiptQuantity(returned.QuantityBits,out var quantity) && quantity<=issued &&
            rows.Count(x=>x==returned)==1;
    }

    // The SQL binary(8) position witness is opaque: the legacy reader packs
    // raw bytes into a host Int64 for equality/digest, not IEEE FLOAT bits.
    // Both joined rows must witness the same nonnull ordinary position. The
    // typed planned FLOAT is captured and checked separately in that Snapshot
    // and again under the existing write/readback safeguards.
    internal static bool SameOrdinaryObjectReturnPositionBasis(
        (long? ParentId,long? StageSource,long? Outside,long? QuantityBits) arrival,
        (long? ParentId,long? StageSource,long? Outside,long? QuantityBits) issue)=>
        arrival.ParentId is null && arrival.StageSource is null && arrival.Outside==0 &&
        arrival.QuantityBits is not null && arrival==issue;

    // Same menu-local offer pattern as the accepted third arrival; not a new
    // persistence mechanism. The request keeps the exact captured native rows
    // through the existing editable dialog, then the writer revalidates them.
    internal sealed class ObjectReturnOffer
    {
        private readonly ScopedBuySnapshot basis;
        private readonly SqlWriteFeedCursor observed;
        private readonly SqlProcurementFieldOriginal original;
        private readonly long planned;
        private readonly OwnedFirstReceipt.RetainedObjectIssue issue;
        private readonly string nonce;
        private int consumed;

        internal ObjectReturnOffer(ScopedBuySnapshot basis,SqlWriteFeedCursor observed,SqlProcurementFieldOriginal original,
            long planned,OwnedFirstReceipt.RetainedObjectIssue issue,string nonce)=>
            (this.basis,this.observed,this.original,this.planned,this.issue,this.nonce)=(basis,observed,original,planned,issue,nonce);

        internal bool MatchesScreen(string nonce,ScopedBuySnapshot displayed,SqlWriteFeedCursor cursor,long position)=>
            Volatile.Read(ref consumed)==0 && this.nonce==nonce && ReferenceEquals(basis,displayed) &&
            ReferenceEquals(observed,cursor) && original.PositionId==position &&
            ReferenceEquals(ObjectReturnOriginal(displayed,position),original);

        internal OwnedFirstReceipt CreateCommand(string nonce,ScopedBuySnapshot displayed,SqlWriteFeedCursor cursor,
            MovementInput row,DateTime? date,string doc,string note,Guid session)
        {
            var actor=ChangeLog.CurrentUser;
            if(!MatchesScreen(nonce,displayed,cursor,row.PositionId) || !issue.MatchesRequest(original,planned,row,date,doc,note,actor,session) ||
                Interlocked.Exchange(ref consumed,1)!=0)throw ObjectReturnUnavailable();
            return new OwnedFirstReceipt(nonce,original,row,planned,date?.Date,doc,note,actor,session,Guid.NewGuid(),objectIssue:issue);
        }
    }

    internal static Task<ObjectReturnOffer> CaptureObjectReturnOfferAsync(string cs,string nonce,ScopedBuySnapshot displayed,
        SqlWriteFeedCursor observed,long position,CancellationToken token=default)
    {
        if(!observed.IsCompletedContinuationOf(displayed.Cursor) || ObjectReturnOriginal(displayed,position) is not { } original)
            throw ObjectReturnUnavailable();
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,observed);
            if(!OwnedFirstReceipt.IsObjectReturnEnabled(conn,tx) || !OwnedFirstReceipt.ReviewedObjectReturnNativeShape(conn,tx))
                throw ObjectReturnUnavailable();
            OwnedFirstReceipt.RequireOwner(conn,tx,original);
            SqlServerShipments.RequireStandaloneMovementOwner(conn,tx,original.Identity.ObjectId,position,hold:false,ct);
            var bits=OwnedFirstReceipt.ReadPlannedQuantity(conn,tx,position);
            var native=displayed.Snapshot.Rows.Single(r=>r.PositionId==position);
            if(!TryObjectReturnPrior(bits,ReadReceiptStock(conn,tx,position,lockRows:false,firstReceipt:false,thirdReceipt:true),
                out var arrival,out var issue,out var quantity,out var received,out var issued) ||
                native.Qty!=quantity || native.Received!=received || native.Issued!=issued)
                throw ObjectReturnUnavailable();
            var retained=OwnedFirstReceipt.RetainedObjectIssue.Capture(conn,tx,original,bits!.Value,arrival,issue);
            return new ObjectReturnOffer(displayed,observed,original,bits.Value,retained,nonce);
        },token);
    }

    internal sealed partial class OwnedFirstReceipt
    {
        internal const string ObjectReturnFixtureKind="fixture32_procurement_object_return";
        private readonly RetainedObjectIssue? objectIssue;
        internal string MovementKind=>objectIssue is null?"in":"back";

        // Exact durable one-position return shape. The actual typed binding
        // also requires the same immutable command reference and reviewed owner.
        internal static bool HasExactObjectReturnIntentShape(SqlWriteIntent intent)
        {
            if(intent.Kind!=ObjectReturnFixtureKind || intent.ProtocolEpoch is not Guid epoch || epoch==Guid.Empty ||
                intent.AtomicGroupId is not null || intent.Changes.Count!=1 || intent.Expectations.Count is not (27 or 28))return false;
            static bool Digest(object? value)=>value is string {Length:64} text&&text.All(char.IsAsciiHexDigitUpper);
            var change=intent.Changes[0];
            if(change.Target.Entity!=SqlWriteEntity.Position || change.Target.Field!="procurement_object_return")return false;
            var add=change.Expected.Value is null&&Digest(change.Desired.Value);
            var undo=Digest(change.Expected.Value)&&change.Desired.Value is null;
            if(!add&&!undo)return false;
            var position=change.Target.Id;
            var dependencies=intent.Expectations.ToDictionary(e=>e.Target,e=>e.Expected.Value);
            bool Get(SqlWriteEntity entity,long id,string field,out object? value)=>
                dependencies.TryGetValue(new(entity,id,field),out value);
            bool Exact(SqlWriteEntity entity,long id,string field,object? value)=>
                Get(entity,id,field,out var actual)&&SqlWriteValue.From(value).MatchesNative(actual);
            bool Key(SqlWriteEntity entity,long id,string field,out long key)
            {
                key=0;return Get(entity,id,field,out var value)&&value is long positive&&positive>0&&(key=positive)>0;
            }
            if(!Key(SqlWriteEntity.Position,position,"system_id",out var system) ||
                !Key(SqlWriteEntity.Position,position,"procurement_id",out var procurement) ||
                !Key(SqlWriteEntity.System,system,"contract_id",out var contract) ||
                !Key(SqlWriteEntity.Contract,contract,"object_id",out var owner))return false;
            var source=Get(SqlWriteEntity.Position,position,"procurement_receipt_source",out var sourceDigest);
            if(intent.Expectations.Count!=(source?28:27) || (undo&&!source) || source&&!Digest(sourceDigest))return false;
            return Get(SqlWriteEntity.Position,position,"procurement_object_return",out var prior)&&change.Expected.MatchesNative(prior) &&
                Get(SqlWriteEntity.Position,position,"procurement_return_basis",out var basis)&&Digest(basis) &&
                Get(SqlWriteEntity.Position,position,"procurement_receipt_planned_qty",out var bits)&&bits is long native&&NativeReceiptQuantity(native,out _) &&
                Get(SqlWriteEntity.Position,position,"name",out var name)&&name is string {Length:>0 and <=4096} &&
                Get(SqlWriteEntity.Position,position,"unit",out var unit)&&(unit is null or string) &&
                Get(SqlWriteEntity.Position,position,"catalog_item_id",out var catalog)&&(catalog is null || catalog is long catalogId&&catalogId>0) &&
                Exact(SqlWriteEntity.Position,position,"parent_id",null) && Exact(SqlWriteEntity.Position,position,"stage_src",null) &&
                Exact(SqlWriteEntity.Position,position,"out_of_kp",false) &&
                Exact(SqlWriteEntity.Procurement,procurement,"position_id",position) &&
                Exact(SqlWriteEntity.Object,owner,"archived",false) &&
                Exact(SqlWriteEntity.Contract,contract,"kind","kp") &&
                Get(SqlWriteEntity.Contract,contract,"form",out var form)&&(form is "" or "kp") &&
                Get(SqlWriteEntity.Contract,contract,"company_id",out var company)&&(company is null || company is long companyId&&companyId>0) &&
                Exact(SqlWriteEntity.Contract,contract,"base_contract_id",null) &&
                Exact(SqlWriteEntity.Contract,contract,"stage_of",null) &&
                Exact(SqlWriteEntity.Contract,contract,"stage_rest",false) &&
                Exact(SqlWriteEntity.Contract,contract,"kp_archived",false) &&
                Exact(SqlWriteEntity.Contract,contract,"agreement_id",null) &&
                Exact(SqlWriteEntity.Contract,contract,"annex_number","") &&
                Get(SqlWriteEntity.Contract,contract,"number",out var number)&&(number is null or string) &&
                Exact(SqlWriteEntity.Contract,contract,"agreement_mapping_present",false) &&
                Exact(SqlWriteEntity.Contract,contract,"locked",false);
        }

        internal static bool MatchesObjectReturnBinding(SqlWriteIntent intent,ISqlWriteAdapter adapter,string? nonce)=>
            adapter is OwnedFirstReceipt receipt && receipt.objectIssue is not null && receipt.Kind==ObjectReturnFixtureKind &&
            ReferenceEquals(intent,receipt.Intent) && SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) &&
            nonce==receipt.FixtureNonce && HasExactObjectReturnIntentShape(intent);

        // No default activation and no inferred first/next adapter admission.
        internal static bool ReviewedObjectReturnNativeShape(SqlConnection conn,SqlTransaction tx)
        {
            if(!ReviewedShape(conn,tx))return false;
            using var audit=new SqlCommand("SELECT CASE WHEN "+NextReceiptAuditKeySql+" THEN 1 ELSE 0 END;",conn,tx){CommandTimeout=5};
            return Equals(audit.ExecuteScalar(),1);
        }

        internal static bool ReviewedObjectReturnShape(SqlConnection conn,SqlTransaction tx)
        {
            if(!ReviewedObjectReturnNativeShape(conn,tx))return false;
            try{_=SqlServerShipments.RequireOrdinaryMovementOwnerRanges(conn,tx);}
            catch(SqlWriteDependencyException){return false;}
            return true;
        }

        internal static bool IsObjectReturnEnabled(SqlConnection conn,SqlTransaction tx)
        {
            using var command=new SqlCommand("SELECT CASE WHEN "+SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate+
                " AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1"+
                " AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind))"+
                " THEN 1 ELSE 0 END;",conn,tx){CommandTimeout=5};
            command.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=ObjectReturnFixtureKind;
            return Equals(command.ExecuteScalar(),1);
        }

        // Historical independent issue has no S-01 receipt to reconstruct.
        // Freeze both physical native rows and their exact owner/stock, then
        // compare the same IDs and bytes under reviewed ranges before/after DML.
        // Only a newly created back movement gets an own durable receipt.
        internal sealed class RetainedObjectIssue
        {
            private readonly MovementMutationOriginal arrival,issue;
            private readonly IndependentMovementLedgerRow arrivalLedger,issueLedger;
            private readonly SqlProcurementFieldOriginal owner;
            private readonly long planned;

            private RetainedObjectIssue(SqlProcurementFieldOriginal owner,long planned,
                IndependentMovementLedgerRow arrivalLedger,IndependentMovementLedgerRow issueLedger,
                MovementMutationOriginal arrival,MovementMutationOriginal issue)
            {
                if(!TryObjectReturnPrior(planned,[arrivalLedger,issueLedger],out var exactArrival,out var exactIssue,out _,out _,out _) ||
                    exactArrival!=arrivalLedger || exactIssue!=issueLedger ||
                    !SameOrdinaryObjectReturnPositionBasis(arrival.PositionBasis,issue.PositionBasis) ||
                    !MatchesOriginal(owner,arrivalLedger,arrival) || !MatchesOriginal(owner,issueLedger,issue) ||
                    issue.Date<arrival.Date || issue.CreatedAt<arrival.CreatedAt)
                    throw ObjectReturnUnavailable();
                this.owner=owner;this.planned=planned;this.arrivalLedger=arrivalLedger;this.issueLedger=issueLedger;
                this.arrival=arrival;this.issue=issue;
            }

            internal static RetainedObjectIssue Capture(SqlConnection conn,SqlTransaction tx,SqlProcurementFieldOriginal owner,
                long planned,IndependentMovementLedgerRow arrival,IndependentMovementLedgerRow issue)
            {
                SqlFeedSnapshot.RequireSnapshot(conn,tx);
                var a=ReadMovementMutationOriginal(conn,tx,checked((int)owner.ContractId),owner.PositionId,arrival.Id,lockRows:false,boundedText:true);
                var b=ReadMovementMutationOriginal(conn,tx,checked((int)owner.ContractId),owner.PositionId,issue.Id,lockRows:false,boundedText:true);
                return new(owner,planned,arrival,issue,a??throw ObjectReturnUnavailable(),b??throw ObjectReturnUnavailable());
            }

            private static bool MatchesOriginal(SqlProcurementFieldOriginal owner,
                IndependentMovementLedgerRow ledger,MovementMutationOriginal native)=>
                PlainObjectReturnOwner(owner) && native.Id==ledger.Id && native.PositionId==owner.PositionId &&
                native.SystemId==owner.Identity.SystemId && native.ObjectId==owner.Identity.ObjectId &&
                native.Kind==ledger.Kind && native.Kind is "in" or "out" && native.ShipmentId is null &&
                ledger.Shipment is null && ledger.QuantityBits==BitConverter.DoubleToInt64Bits(native.Quantity) &&
                NativeReceiptQuantity(ledger.QuantityBits,out _) && native.Date.HasValue && native.CreatedAt.HasValue &&
                native.PositionName is {Length:>0 and <=4096} && native.Document is {Length:<=255} &&
                native.Note is {Length:<=4096} && native.User is {Length:<=64} &&
                UnambiguousPriorText(native.PositionName) && UnambiguousPriorText(native.Document) &&
                UnambiguousPriorText(native.Note) && UnambiguousPriorText(native.User);

            // Bind every raw scalar, including NULL, trailing text, exact FLOAT
            // and native timestamps, not the aggregate or a guessed movement ID.
            internal string Digest=>SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                foreach(var movement in new[]{arrival,issue})
                {
                    foreach(var value in new object?[]{movement.Id,movement.PositionId,movement.Kind,movement.Quantity,
                        movement.Date,movement.Document,movement.Note,movement.User,movement.ShipmentId,movement.PositionName,
                        movement.SystemId,movement.ObjectId,movement.CreatedAt,movement.PositionBasis.ParentId,
                        movement.PositionBasis.StageSource,movement.PositionBasis.Outside,movement.PositionBasis.QuantityBits})
                        SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(value));
                }
            });

            internal bool MatchesRequest(SqlProcurementFieldOriginal current,long? planned,MovementInput row,DateTime? date,
                string doc,string note,string actor,Guid session)=>
                owner.SameOwnership(current) && this.planned==planned && row.PositionId==owner.PositionId &&
                session!=Guid.Empty && date is {} day && day.Date>=issue.Date!.Value.Date &&
                ValidateMovementBatch([row],"back") is null &&
                NativeReceiptQuantity(issueLedger.QuantityBits,out var issued) && FitsReceiptQuantity(row.Quantity,issued) &&
                doc.Length<=255 && note.Length<=4096 && actor.Length is >0 and <=64 &&
                UnambiguousPriorText(doc) && UnambiguousPriorText(note) && UnambiguousPriorText(actor);

            internal bool MatchesCurrent(SqlConnection conn,SqlTransaction tx,IndependentMovementLedgerRow? own,bool lockRows)
            {
                SqlServerShipments.RequireStandaloneMovementOwner(conn,tx,owner.Identity.ObjectId,owner.PositionId,hold:lockRows);
                if(!MatchesObjectReturnLedger(ReadReceiptStock(conn,tx,owner.PositionId,lockRows,firstReceipt:false,thirdReceipt:true),
                    arrivalLedger,issueLedger,own))return false;
                var a=ReadMovementMutationOriginal(conn,tx,checked((int)owner.ContractId),owner.PositionId,arrival.Id,lockRows:lockRows,boundedText:true);
                var b=ReadMovementMutationOriginal(conn,tx,checked((int)owner.ContractId),owner.PositionId,issue.Id,lockRows:lockRows,boundedText:true);
                return a is not null && b is not null && a==arrival && b==issue &&
                    MatchesOriginal(owner,arrivalLedger,a) && MatchesOriginal(owner,issueLedger,b);
            }
        }
    }
}
