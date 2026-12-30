using System.Buffers.Binary;
using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    internal static bool CanSelectFirstReceipt(ScopedBuySnapshot displayed,long position) =>
        FirstReceiptOriginal(displayed,position) is not null;

    internal static bool CanSelectNextReceipt(ScopedBuySnapshot displayed,long position) =>
        ReceiptOriginal(displayed,position,subsequent:true) is not null;

    private static SqlProcurementFieldOriginal? FirstReceiptOriginal(ScopedBuySnapshot displayed,long position) =>
        ReceiptOriginal(displayed,position,subsequent:false);

    private static SqlProcurementFieldOriginal? ReceiptOriginal(ScopedBuySnapshot displayed,long position,bool subsequent,bool third=false)
    {
        if (!displayed.FirstReceiptRegistered || subsequent && !displayed.NextReceiptRegistered ||
            third && !displayed.ThirdReceiptRegistered || !displayed.WriteScope || !displayed.ProjectionAdmitted ||
            displayed.HistoryLost || displayed.Cursor.IsPartial ||
            !displayed.Originals.TryGetValue((position,SqlProcurementField.Note),out var original) ||
            original.ContractId != displayed.ContractId || original.ProtocolEpoch != displayed.Cursor.ProtocolEpoch ||
            !PlainFirstReceiptOwner(original)) return null;
        return displayed.Snapshot.Rows.SingleOrDefault(r=>r.PositionId==position) is
            { Work:false, OutOfKp:false, Issued:0m, ParentPositionId:null } row &&
            (subsequent?(third ? row.TwoIndependentArrivals && !row.SingleIndependentArrival : row.SingleIndependentArrival) &&
                row.Received>0m && row.Received<row.Qty:!third && row.Received==0m) &&
            row.ProcurementId==original.ProcurementId && row.SystemId==original.Identity.SystemId ? original : null;
    }

    private static bool PlainFirstReceiptOwner(SqlProcurementFieldOriginal row) =>
        row is { Identity.ParentId:null, NativeParentId:null, LegalOutOfKp:false, LegalBase:null, DocumentLocked:false,
            LegalOwner:{Kind:"kp",StageOf:null,AgreementId:null,BaseContractId:null,Locked:false} };

    internal static Task<OwnedFirstReceipt> PrepareFirstReceiptAsync(string cs,string nonce,ScopedBuySnapshot displayed,
        SqlWriteFeedCursor observed,MovementInput row,DateTime? date,string doc,string note,Guid session,
        CancellationToken token=default)
    {
        var invalid=ValidateMovementBatch([row],"in");
        if (invalid is not null || doc.Length>255 || note.Length>4096)
            throw new SqlWriteDependencyException(invalid ?? "Слишком длинные реквизиты прихода.");
        if (!observed.IsCompletedContinuationOf(displayed.Cursor) || FirstReceiptOriginal(displayed,row.PositionId) is not { } original)
            throw new SqlWriteDependencyException("Выберите одну исходную закупочную позицию самостоятельного КП без движений.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            _=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,observed);
            if (!OwnedFirstReceipt.IsEnabled(conn,tx) || !OwnedFirstReceipt.ReviewedShape(conn,tx))
                throw new SqlWriteDependencyException("Первый приход не допущен на этом сервере S-01.");
            OwnedFirstReceipt.RequireOwner(conn,tx,original);
            if (!MatchesFirstReceiptStock(conn,tx,row.PositionId,null,lockRows:false))
                throw new SqlWriteDependencyException("У позиции уже есть движение или ведомость.");
            var bits=OwnedFirstReceipt.ReadPlannedQuantity(conn,tx,row.PositionId);
            var quantity=bits is long value ? Money.FromDouble(BitConverter.Int64BitsToDouble(value)) : 0m;
            if (displayed.Snapshot.Rows.Single(r=>r.PositionId==row.PositionId).Qty!=quantity)
                throw new SqlWriteDependencyException("Изменилось исходное количество закупки. Обновите список.");
            // Only newly enrolled, positive partial receipts carry a durable origin.
            // Full deliveries and older first-only installations keep their v1 envelope.
            var actor=ChangeLog.CurrentUser;
            var origin=displayed.NextReceiptRegistered && OwnedFirstReceipt.CanRecordInitialOrigin(bits,row.Quantity,doc,note,actor);
            if (origin && !OwnedFirstReceipt.IsNextEnabled(conn,tx)) throw NextReceiptUnavailable();
            return new OwnedFirstReceipt(nonce,original,row,bits,date?.Date,doc,note,actor,session,
                Guid.NewGuid(),initialOrigin:origin);
        },token);
    }

    internal static Task<ScopedBuySnapshot> ReadOwnedFirstReceiptAsync(string cs,string nonce,int contract,
        OwnedFirstReceipt receipt,SqlWriteExecutionResult result,CancellationToken token=default,
        SqlWriteFeedCursor? displayed=null,SqlWriteFeedCursor? historyBasis=null,BuyEditScope? reviewedRows=null)
    {
        if (receipt.ContractId!=contract || receipt.FixtureNonce!=nonce) throw new SqlWriteDependencyException("Квитанция относится к другому договору.");
        var confirmed=SqlWriteReceipt.RequireConfirmed(receipt.Intent.ClientSessionId,receipt.Intent,result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var snapshot=CaptureOwnedBuySnapshot(conn,tx,contract,ct,displayed,historyBasis,reviewedRows);
            return snapshot with { ConfirmedFirstReceipt=receipt.ReadAcknowledgement(conn,tx,snapshot.Cursor,confirmed.GeneratedIdentity,ct) };
        },token);
    }

    internal sealed partial class OwnedFirstReceipt : ISqlWriteAdapter
    {
        internal const string FixtureKind="fixture32_procurement_first_receipt";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => objectIssue is not null ? ObjectReturnFixtureKind : retainedPair is not null ? ThirdFixtureKind : retained is null ? FixtureKind : NextFixtureKind;
        internal long PositionId => row.PositionId;
        internal int ContractId => checked((int)original.ContractId);
        internal bool IsUndo { get; }
        private readonly SqlProcurementFieldOriginal original;
        private readonly MovementInput row;
        private readonly long? plannedQuantityBits;
        private readonly DateTime? date;
        private readonly string doc,note,user;
        private readonly SqlWriteScopePlan scope;
        private readonly Source? source;
        // Only an opt-in original ADD gets a durable origin suffix. Its
        // immediate own inverse carries the exact source copy for verification,
        // never as origin for another arrival. Historical envelopes stay v1.
        private readonly byte[]? initialOriginBytes;
        private readonly byte[]? nextOriginBytes;
        private byte[]? CurrentOriginBytes=>initialOriginBytes ?? nextOriginBytes;
        private readonly byte[]? sourceOriginBytes;
        internal sealed record Proof(long MovementId,long AuditId,string NativeDigest);
        internal sealed record Acknowledgement(Guid OperationId,long MovementId,bool MatchesCurrent,SqlWriteFeedCursor Cursor,Proof Proof);
        internal sealed record Source(SqlWriteGeneratedIds.RequestIdentity Request,Proof Proof);

        // This is an additive evidence format; an otherwise valid FIRST still
        // uses the existing typed v1 route if a durable continuation is not supported.
        internal static bool CanRecordInitialOrigin(long? plannedBits,decimal quantity,string doc,string note,string actor)=>
            NativeReceiptQuantity(plannedBits,out var planned) && quantity>0m && quantity<planned &&
            NativeReceiptQuantity(BitConverter.DoubleToInt64Bits((double)quantity),out var normalized) && normalized==quantity &&
            UnambiguousPriorText(doc) && UnambiguousPriorText(note) && UnambiguousPriorText(actor);

        internal OwnedFirstReceipt(string nonce,SqlProcurementFieldOriginal original,MovementInput row,long? plannedQuantityBits,
            DateTime? date,string doc,string note,string user,Guid session,Guid operation,bool undo=false,Source? source=null,RetainedFirstArrival? retained=null,
            bool initialOrigin=false,byte[]? sourceOrigin=null,bool nextOrigin=false,RetainedArrivalPair? retainedPair=null,RetainedObjectIssue? objectIssue=null)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !PlainFirstReceiptOwner(original) ||
                user.Length>64 || original.PositionId!=row.PositionId || undo && source is null)
                throw new SqlWriteDependencyException("Нет точного исходного владельца движения.");
            if(objectIssue is not null && (retained is not null || retainedPair is not null || initialOrigin || nextOrigin ||
                sourceOrigin is not null || !objectIssue.MatchesRequest(original,plannedQuantityBits,row,date,doc,note,user,session) ||
                source is {} returnedSource && (returnedSource.Request.ClientSessionId!=session ||
                    returnedSource.Request.ProtocolEpoch!=original.ProtocolEpoch || returnedSource.Request.OperationId==operation ||
                    returnedSource.Request.OperationId==Guid.Empty || returnedSource.Proof.MovementId<=0 || returnedSource.Proof.AuditId<=0)))
                throw ObjectReturnUnavailable();
            if(objectIssue is not null)date=DateTime.SpecifyKind(date!.Value.Date,DateTimeKind.Unspecified);
            if (retainedPair is not null && (retained is not null || initialOrigin || nextOrigin || sourceOrigin is not null ||
                !retainedPair.MatchesRequest(nonce,original,plannedQuantityBits,session,row.Quantity)))
                throw ThirdReceiptUnavailable();
            if (initialOrigin)
            {
                if (undo || source is not null || retained is not null || sourceOrigin is not null || nextOrigin ||
                    !CanRecordInitialOrigin(plannedQuantityBits,row.Quantity,doc,note,user))
                    throw NextReceiptUnavailable();
                // SQL stores a date, not an instant. Fix the v2 request at
                // admission; another workstation never guesses a local zone.
                date=date is { } day ? DateTime.SpecifyKind(day.Date,DateTimeKind.Unspecified) : null;
                initialOriginBytes=EncodeInitialOrigin(original,plannedQuantityBits!.Value,row,date);
            }
            if (nextOrigin)
            {
                if (undo || source is not null || retained is null || sourceOrigin is not null ||
                    !retained.CanRecordNextOrigin(nonce,original,plannedQuantityBits,session,row.Quantity,doc,note,user))
                    throw NextReceiptUnavailable();
                date=date is { } day ? DateTime.SpecifyKind(day.Date,DateTimeKind.Unspecified) : null;
                nextOriginBytes=EncodeNextOrigin(original,plannedQuantityBits!.Value,row,date,retained);
            }
            if (sourceOrigin is not null)
            {
                if(retained is not null)
                    date=date is { } sourceDay ? DateTime.SpecifyKind(sourceDay.Date,DateTimeKind.Unspecified) : null;
                if (!undo || source is null || (retained is null ? sourceOrigin.Length!=InitialOriginBytes :
                    plannedQuantityBits is not long bits ||
                    !retained.CanRecordNextOrigin(nonce,original,bits,session,row.Quantity,doc,note,user) ||
                    !sourceOrigin.AsSpan().SequenceEqual(EncodeNextOrigin(original,bits,row,date,retained))))
                    throw NextReceiptUnavailable();
            }
            sourceOriginBytes=sourceOrigin?.ToArray();
            FixtureNonce=nonce; this.original=original; this.row=row; this.date=date; this.doc=doc; this.note=note; this.user=user;
            this.source=source; this.plannedQuantityBits=plannedQuantityBits; IsUndo=undo; this.retained=retained;
            this.retainedPair=retainedPair;this.objectIssue=objectIssue;
            if(retained is not null && !retained.MatchesRequest(nonce,original,plannedQuantityBits,session,row.Quantity))
                throw new SqlWriteDependencyException("Для следующего прихода нет точного исходного частичного прихода и остатка.");
            var target=new SqlWriteTarget(SqlWriteEntity.Position,row.PositionId,objectIssue is not null ? "procurement_object_return" :
                retainedPair is not null ? "procurement_third_receipt" : retained is null ? "procurement_first_receipt" : "procurement_next_receipt");
            var value=ReceiptValue(row,date,doc,note,user);
            var empty=SqlWriteValue.From(null);
            var dependencies=original.Dependencies().Append(new(
                new(SqlWriteEntity.Position,row.PositionId,"procurement_receipt_planned_qty"),SqlWriteValue.From(plannedQuantityBits)));
            if(objectIssue is not null)
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Position,row.PositionId,"procurement_return_basis"),SqlWriteValue.From(objectIssue.Digest)));
            if (initialOriginBytes is not null)
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Position,row.PositionId,"procurement_receipt_origin_v2"),
                    SqlWriteValue.From(Convert.ToHexString(initialOriginBytes))));
            if (nextOriginBytes is not null)
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Position,row.PositionId,"procurement_receipt_origin_v3"),
                    SqlWriteValue.From(Convert.ToHexString(nextOriginBytes))));
            if (source is not null)
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Position,row.PositionId,"procurement_receipt_source"),
                    SqlWriteValue.From(SqlWriteFingerprint.ComputeJsonEvidence(source))));
            if(retained is not null)
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Position,row.PositionId,"procurement_receipt_retained"),
                    SqlWriteValue.From(SqlWriteFingerprint.ComputeJsonEvidence(retained.Evidence))));
            if(retainedPair is not null)
                dependencies=dependencies.Append(new(new(SqlWriteEntity.Position,row.PositionId,"procurement_receipt_retained"),
                    SqlWriteValue.From(SqlWriteFingerprint.ComputeJsonEvidence(retainedPair.First.Evidence))))
                    .Append(new(new(SqlWriteEntity.Position,row.PositionId,"procurement_receipt_retained_second"),
                        SqlWriteValue.From(SqlWriteFingerprint.ComputeJsonEvidence(retainedPair.Second.Evidence))));
            Intent=new(operation,session,Kind,[new(target,undo?value:empty,undo?empty:value)],dependencies,
                protocolEpoch:original.ProtocolEpoch);
            if(objectIssue is not null&&!HasExactObjectReturnIntentShape(Intent))throw ObjectReturnUnavailable();
            scope=new(new[]
            {
                new SqlWriteScopeRequest(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Procurement,original.ProcurementId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Shared),
                SqlPlainPositionRead.FieldScope(target,SqlWriteLockMode.Exclusive)
            }.Concat(original.LegalOwner!.IdentityScopes(exclusiveContract:false)));
        }

        private static SqlWriteValue ReceiptValue(MovementInput row,DateTime? date,string doc,string note,string user)=>
            SqlWriteValue.From(SqlWriteFingerprint.ComputeJsonEvidence(new {row,date,doc,note,user}));

        internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)
        {
            if (ReadFirstReceiptIndex(conn,tx,IndependentMovementIndexSql) is null ||
                ReadFirstReceiptIndex(conn,tx,FirstReceiptShipmentIndexSql) is null) return false;
            using var command=new SqlCommand("""
                SELECT CASE WHEN EXISTS(
                  SELECT 1 FROM sys.columns c JOIN sys.index_columns k ON k.object_id=c.object_id AND k.column_id=c.column_id
                  JOIN sys.indexes i ON i.object_id=k.object_id AND i.index_id=k.index_id
                  WHERE c.object_id=OBJECT_ID(N'dbo.movements',N'U') AND c.name=N'id'
                    AND c.is_identity=1 AND c.is_nullable=0 AND c.is_computed=0
                    AND c.user_type_id=c.system_type_id AND c.system_type_id IN (TYPE_ID(N'int'),TYPE_ID(N'bigint'))
                    AND i.is_primary_key=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                    AND i.type IN(1,2) AND i.data_space_id>0 AND k.key_ordinal=1 AND NOT EXISTS(
                        SELECT 1 FROM sys.index_columns z WHERE z.object_id=i.object_id AND z.index_id=i.index_id AND z.key_ordinal>1))
                  AND EXISTS(SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.movements',N'U') AND c.name=N'qty'
                    AND c.user_type_id=c.system_type_id AND c.system_type_id=TYPE_ID(N'float')
                    AND c.max_length=8 AND c.precision=53 AND c.is_nullable=0 AND c.is_computed=0)
                  AND (SELECT COUNT(*) FROM sys.columns c
                    WHERE c.object_id=OBJECT_ID(N'dbo.movements',N'U') AND c.user_type_id=c.system_type_id AND c.is_computed=0
                      AND ((c.name=N'date' AND c.system_type_id=TYPE_ID(N'date') AND c.is_nullable=1)
                        OR (c.name=N'shipment_id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_nullable=1)
                        OR (c.name=N'created_at' AND c.system_type_id=TYPE_ID(N'datetime2') AND c.is_nullable=0)
                        OR (c.name IN(N'kind',N'doc',N'note',N'user') AND c.system_type_id=TYPE_ID(N'nvarchar')
                            AND c.is_nullable=0 AND (c.max_length=-1 OR
                                c.max_length>=CASE c.name WHEN N'doc' THEN 510 WHEN N'note' THEN 8192
                                    WHEN N'user' THEN 128 ELSE 4 END))))=7
                  THEN 1 ELSE 0 END;
                """,conn,tx);
            return Equals(command.ExecuteScalar(),1);
        }

        internal static string BindEnabledPredicate(SqlCommand command)
        {
            command.Parameters.Add("@firstReceiptKind",SqlDbType.NVarChar,64).Value=FixtureKind;
            return SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate+
                " AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1"+
                " AND DATALENGTH(kind)=DATALENGTH(@firstReceiptKind)"+
                " AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@firstReceiptKind))";
        }

        internal static bool IsEnabled(SqlConnection conn,SqlTransaction tx)
        {
            using var command=new SqlCommand { Connection=conn, Transaction=tx };
            command.CommandText="SELECT CASE WHEN "+BindEnabledPredicate(command)+" THEN 1 ELSE 0 END;";
            return Equals(command.ExecuteScalar(),1);
        }

        internal static void RequireOwner(SqlConnection conn,SqlTransaction tx,SqlProcurementFieldOriginal original)
        {
            // Compare the published native owner, not the current value of Note.
            var current=SqlProcurementFieldOriginal.ReadCurrent(conn,tx,[(original.ContractId,original.PositionId)],
                SqlProcurementField.Note,schema32Fixture:true);
            if (current is not [{ } one] || !PlainFirstReceiptOwner(one) || !original.SameOwnership(one))
                throw new SqlWriteDependencyException("Изменилась принадлежность закупочной позиции.");
        }

        internal static long? ReadPlannedQuantity(SqlConnection conn,SqlTransaction tx,long position)
        {
            using var command=new SqlCommand("SELECT qty FROM dbo.positions WHERE id=@id;",conn,tx);
            command.Parameters.Add("@id",SqlDbType.BigInt).Value=position;
            return command.ExecuteScalar() switch
            {
                double d when double.IsFinite(d)=>BitConverter.DoubleToInt64Bits(d),
                DBNull=>null,
                _=>throw new SqlWriteDependencyException("Не подтверждено исходное количество закупки.")
            };
        }

        private void RequirePlannedQuantity(SqlConnection conn,SqlTransaction tx)
        {
            if (ReadPlannedQuantity(conn,tx,PositionId)!=plannedQuantityBits)
                throw new SqlWriteDependencyException("Изменилось исходное количество закупки.");
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint!=Intent.RequestFingerprint || objectIssue is not null && !ReferenceEquals(intent,Intent))
                throw new SqlWriteDependencyException("Изменилось исходное движение.");
        }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireIntent(intent);
            if (tx.Connection!=conn || tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
                !(objectIssue is null?ReviewedShape(conn,tx):ReviewedObjectReturnNativeShape(conn,tx)))
                throw new SqlWriteDependencyException("Не подтверждён адресный складской допуск.");
            // Hold the exact physical position/procurement identity through the write.
            using (var own=new SqlCommand("""
                SELECT pr.id FROM dbo.positions p WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.procurement pr WITH(UPDLOCK,HOLDLOCK) ON pr.id=@key AND pr.position_id=p.id
                WHERE p.id=@position;
                """,conn,tx))
            {
                own.Parameters.Add("@key",SqlDbType.BigInt).Value=original.ProcurementId;
                own.Parameters.Add("@position",SqlDbType.BigInt).Value=PositionId;
                if (own.ExecuteScalar() is not (int or long))
                    throw new SqlWriteDependencyException("Исходная закупочная строка изменена.");
            }
            RequireOwner(conn,tx,original);
            RequirePlannedQuantity(conn,tx);
            if (initialOriginBytes is not null && !IsNextEnabled(conn,tx) ||
                nextOriginBytes is not null && !IsThirdEnabled(conn,tx)) throw NextReceiptUnavailable();
            if (source is { } prior)
            {
                if (ReadProtected(conn,tx,prior.Request,default)!=prior.Proof ||
                    !IsUndo && (MovementExists(conn,tx,prior.Proof.MovementId,locked:true) ||
                        ReadAudit(conn,tx,prior.Proof.AuditId,prior.Proof.MovementId,"delete")!=prior.Proof.NativeDigest))
                    throw new SqlWriteDependencyException("Точная квитанция своего движения не найдена или изменена.");
            }
            var proof=IsUndo ? source!.Proof : null;
            RequireReceiptStock(conn,tx,Ledger(proof));
            if (proof is not null && ReadNativeProof(conn,tx,proof.MovementId,proof.AuditId,true)!=proof)
                throw new SqlWriteDependencyException("Собственное движение уже изменилось.");
        }

        private IndependentMovementLedgerRow? Ledger(Proof? proof) => proof is null ? null :
            new(proof.MovementId,MovementKind,null,BitConverter.DoubleToInt64Bits((double)row.Quantity));

        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
            throw new InvalidOperationException("Первый приход требует защищённой квитанции.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireIntent(intent);
            Proof proof;
            MovementMutationOriginal? removed=null;
            if (IsUndo)
            {
                var move=source!.Proof.MovementId;
                long? undoAudit=null;
                var error=ApplyIndependentMovementDeletion(conn,tx,ContractId,PositionId,move,
                    out removed,out _, auditId=>undoAudit=auditId);
                if (error is not null || removed is null || undoAudit is null)
                    throw new SqlWriteDependencyException(error ?? "Собственная отмена не подтверждена.");
                proof=new(move,undoAudit.Value,ReadAudit(conn,tx,undoAudit.Value,move,"delete"));
            }
            else
            {
                if (ApplyIndependentMovementBatch(conn,tx,ContractId,[row],MovementKind,date,doc,note,user) is { } error)
                    throw new SqlWriteDependencyException(error);
                using var ids=new SqlCommand("""
                    SELECT m.id,a.id FROM #gmc_independent_movements m
                    JOIN #gmc_independent_movement_audit a ON m.position_id=a.position_id WHERE m.position_id=@position;
                    """,conn,tx);
                ids.Parameters.Add("@position",SqlDbType.BigInt).Value=PositionId;
                long move,audit;
                using (var r=ids.ExecuteReader())
                {
                    if(!r.Read()) throw new DBConcurrencyException("Не назначен ID движения и аудита.");
                    move=SqlInteger.ReadInt64(r,0); audit=SqlInteger.ReadInt64(r,1);
                    if(r.Read() || r.NextResult()) throw new DBConcurrencyException("Найден неоднозначный приход.");
                }
                proof=ReadNativeProof(conn,tx,move,audit,true) ??
                    throw new DBConcurrencyException("Не подтверждён точный приход.");
            }
            var generated=EncodeCurrentProof(proof);
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(x=>new SqlWriteAppliedChange(x.Target,x.Expected,x.Desired)))
                { GeneratedIdentity=generated };
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            // After the final audit AND operation journal, prove the exact affected rows.
            if (removed is not null)
            {
                VerifyIndependentMovementDeletion(conn,tx,ContractId,PositionId,proof.MovementId,removed);
                if (ReadAudit(conn,tx,proof.AuditId,proof.MovementId,"delete")!=proof.NativeDigest)
                    throw new DBConcurrencyException("Изменился аудит отмены.");
            }
            else
            {
                VerifyIndependentMovementBatch(conn,tx,ContractId,1,MovementKind,date,doc,note,user,null);
                if (ReadNativeProof(conn,tx,proof.MovementId,proof.AuditId,true)!=proof)
                    throw new DBConcurrencyException("После квитанции приход изменился.");
            }
            RequireOwner(conn,tx,original);
            RequirePlannedQuantity(conn,tx);
            RequireReceiptStock(conn,tx,IsUndo ? null : Ledger(proof));
            if (ReadProtected(conn,tx,new(intent),default)!=proof)
                throw new DBConcurrencyException("Журнал не подтвердил точный приход.");
            return receipt;
        }

        private static bool MovementExists(SqlConnection conn,SqlTransaction tx,long id,bool locked)
        {
            using var command=new SqlCommand("SELECT id FROM dbo.movements"+(locked?" WITH(HOLDLOCK)":"")+
                " WHERE id=@id;",conn,tx);
            command.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            return command.ExecuteScalar() is not null;
        }

        private string ReadAudit(SqlConnection conn,SqlTransaction tx,long id,long expectedEntity,string action,bool retainedText=false,bool lockRows=false)
        {
            using var command=new SqlCommand($"""
                SELECT ts,[user],details,object_id FROM dbo.change_log{(lockRows ? " WITH(HOLDLOCK,FORCESEEK)" : "")}
                WHERE id=@id AND contract_id=@contract AND entity_id=@entity
                  AND entity COLLATE Latin1_General_100_BIN2=N'movement' AND DATALENGTH(entity)=DATALENGTH(N'movement')
                  AND action COLLATE Latin1_General_100_BIN2=@action AND DATALENGTH(action)=DATALENGTH(@action);
                """,conn,tx);
            command.Parameters.Add("@id",SqlDbType.BigInt).Value=id;
            command.Parameters.Add("@contract",SqlDbType.BigInt).Value=ContractId;
            command.Parameters.Add("@entity",SqlDbType.BigInt).Value=expectedEntity;
            command.Parameters.Add("@action",SqlDbType.NVarChar,32).Value=action;
            using var r=command.ExecuteReader();
            if (!r.Read()) throw new DBConcurrencyException("Не подтверждён аудит движения.");
            if(objectIssue is not null)
            {
                var budget=new SqlFeedProjectionBudget();budget.Charge(r,1);budget.Charge(r,2);
            }
            var actor=r.GetString(1); var details=r.GetString(2);
            if(retainedText && (!UnambiguousPriorText(actor) || !UnambiguousPriorText(details)))
                throw NextReceiptUnavailable();
            var digest=SqlWriteFingerprint.ComputeJsonEvidence(new
            { ts=r.GetDateTime(0),Actor=actor,Details=details,Object=r.IsDBNull(3)?(long?)null:SqlInteger.ReadInt64(r,3) });
            if (r.Read() || r.NextResult()) throw new DBConcurrencyException("Аудит движения неоднозначен.");
            return digest;
        }

        private Proof? ReadNativeProof(SqlConnection conn,SqlTransaction tx,long movement,long audit,bool locked,bool retainedText=false)
        {
            var native=ReadMovementMutationOriginal(conn,tx,ContractId,PositionId,movement,lockRows:locked,boundedText:objectIssue is not null);
            return native is null ? null : ReadNativeProof(conn,tx,native,audit,locked,retainedText);
        }

        private Proof? ReadNativeProof(SqlConnection conn,SqlTransaction tx,MovementMutationOriginal native,long audit,bool locked,bool retainedText)
        {
            if (native.Kind!=MovementKind || native.ShipmentId is not null ||
                native.CreatedAt is null || native.Date!=date || native.Document!=doc || native.Note!=note || native.User!=user ||
                BitConverter.DoubleToInt64Bits(native.Quantity)!=BitConverter.DoubleToInt64Bits((double)row.Quantity))
                return null;
            if(retainedText && (!UnambiguousPriorText(native.PositionName) || !UnambiguousPriorText(native.Document) ||
                !UnambiguousPriorText(native.Note) || !UnambiguousPriorText(native.User)))return null;
            var basis=native.PositionBasis;
            return new(native.Id,audit,SqlWriteFingerprint.ComputeJsonEvidence(new
            {
                native,basis.ParentId,basis.StageSource,basis.Outside,basis.QuantityBits,
                Audit=ReadAudit(conn,tx,audit,PositionId,MovementKind,retainedText,lockRows:retainedText && locked)
            }));
        }

        private static int ProofBytes => SqlWriteGeneratedIds.PayloadBytes(1)+sizeof(long)+32;
        internal static byte[] EncodeProof(SqlWriteIntent intent,string nonce,Proof proof)
        {
            var ids=SqlWriteGeneratedIds.Encode(intent,nonce,[proof.MovementId]);
            var digest=Convert.FromHexString(proof.NativeDigest);
            if (digest.Length!=32 || proof.AuditId<=0) throw new InvalidDataException("Нет нативного подтверждения прихода.");
            var payload=new byte[ProofBytes];
            ids.CopyTo(payload,0);
            BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(ids.Length),proof.AuditId);
            digest.CopyTo(payload,ids.Length+sizeof(long));
            return payload;
        }
        internal static Proof DecodeProof(byte[] payload,SqlWriteGeneratedIds.RequestIdentity source,string nonce)
        {
            if (payload.Length!=ProofBytes) throw new InvalidDataException("Неизвестный формат защищённого прихода.");
            var header=SqlWriteGeneratedIds.PayloadBytes(1);
            var ids=SqlWriteGeneratedIds.Decode(payload[..header],source,nonce,1);
            var audit=BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(header));
            if(audit<=0) throw new InvalidDataException("Нет ID аудита прихода.");
            return new(ids[0],audit,Convert.ToHexString(payload[^32..]));
        }
        private Proof ReadProtected(SqlConnection conn,SqlTransaction tx,SqlWriteGeneratedIds.RequestIdentity source,CancellationToken ct)
        {
            var origin=ExpectedOrigin(source);
            var data=SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,source,ProofBytes+(origin?.Length??0),ct)
                ?? throw new SqlWriteDependencyException("Не найден защищённый ID прихода.");
            return DecodeBoundProof(data,source,origin);
        }

        private byte[]? ExpectedOrigin(SqlWriteGeneratedIds.RequestIdentity request)=>
            request==new SqlWriteGeneratedIds.RequestIdentity(Intent) ? CurrentOriginBytes :
            source?.Request==request ? sourceOriginBytes : throw NextReceiptUnavailable();

        internal Proof VerifyGeneratedProof(byte[] payload,SqlWriteGeneratedIds.RequestIdentity request)=>
            DecodeBoundProof(payload,request,ExpectedOrigin(request));

        internal byte[] EncodeCurrentProof(Proof proof)
        {
            var v1=EncodeProof(Intent,FixtureNonce,proof);
            return CurrentOriginBytes is { } origin ? [..v1,..origin] : v1;
        }

        private Proof DecodeBoundProof(byte[] payload,SqlWriteGeneratedIds.RequestIdentity request,byte[]? origin)
        {
            if(origin is null)return DecodeProof(payload,request,FixtureNonce);
            if(payload.Length!=ProofBytes+origin.Length || !payload.AsSpan(ProofBytes).SequenceEqual(origin))
                throw new InvalidDataException("Исходные данные поставки не совпадают с её квитанцией.");
            return DecodeProof(payload[..ProofBytes],request,FixtureNonce);
        }

        internal Task<Acknowledgement> ConfirmAsync(string cs,SqlWriteExecutionResult result,SqlWriteFeedCursor observed,
            CancellationToken token=default)
        {
            var confirmed=SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId,Intent,result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(cs,FixtureNonce,(conn,tx,ct)=>
                ReadAcknowledgement(conn,tx,SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,observed),
                    confirmed.GeneratedIdentity,ct),token);
        }

        internal Acknowledgement ReadAcknowledgement(SqlConnection conn,SqlTransaction tx,SqlWriteFeedCursor cursor,
            byte[]? emitted,CancellationToken ct)
        {
            if(cursor.IsPartial || cursor.ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Журнал прихода относится к другому поколению.");
            var proof=ReadProtected(conn,tx,new(Intent),ct);
            if(emitted is not null && VerifyGeneratedProof(emitted,new(Intent))!=proof)
                throw new SqlWriteDependencyException("Защищённая запись прихода не совпала с квитанцией.");
            var matches=false;
            try
            {
                RequireOwner(conn,tx,original);
                RequirePlannedQuantity(conn,tx);
                matches=MatchesReceiptStock(conn,tx,IsUndo ? null : Ledger(proof),lockRows:false) &&
                    (IsUndo ? !MovementExists(conn,tx,proof.MovementId,locked:false) &&
                        ReadAudit(conn,tx,proof.AuditId,proof.MovementId,"delete")==proof.NativeDigest :
                        ReadNativeProof(conn,tx,proof.MovementId,proof.AuditId,false)==proof);
            }
            catch (Exception ex) when (ex is SqlWriteDependencyException or DBConcurrencyException) { }
            return new(Intent.OperationId,proof.MovementId,matches,cursor,proof);
        }

        internal bool MatchesReadback(ScopedBuySnapshot current,Guid owner,SqlWriteExecutionResult result) =>
            SqlWriteReceipt.IsConfirmed(owner,Intent,result) && current.ContractId==ContractId &&
            current.ConfirmedFirstReceipt is { MatchesCurrent:true } ack && ack.OperationId==Intent.OperationId &&
            ReferenceEquals(ack.Cursor,current.Cursor);

        internal OwnedFirstReceipt CreateInverse(Guid owner,SqlWriteExecutionResult result,Acknowledgement acknowledgement,Guid operation)
        {
            _=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
            if (!acknowledgement.MatchesCurrent || acknowledgement.OperationId!=Intent.OperationId ||
                acknowledgement.Cursor.ProtocolEpoch!=Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Для отмены нужен подтверждённый собственный приход.");
            return new(FixtureNonce,original,row,plannedQuantityBits,date,doc,note,user,owner,operation,!IsUndo,new(new(Intent),acknowledgement.Proof),retained,sourceOrigin:CurrentOriginBytes,retainedPair:retainedPair,objectIssue:objectIssue);
        }
    }
}
