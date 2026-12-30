using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerShipments
{
    internal const string DraftUnfixKind="fixture32_shipment_unfix";

    // The pair is not registered in this candidate. This exact durable
    // target/expectation shape and count are available for the later single
    // shared registry writer; no arbitrary generated identity count/fields.
    internal static bool HasExactFixIntentShape(SqlWriteIntent intent,bool inverse)
    {
        if(intent.Kind!=(inverse?DraftUnfixKind:DraftFixKind) || intent.ProtocolEpoch is not Guid epoch || epoch==Guid.Empty ||
            intent.AtomicGroupId is not null || intent.Changes.Count!=1 || intent.Expectations.Count!=(inverse?9:6))
            return false;
        var change=intent.Changes[0];
        if(change.Target.Entity!=SqlWriteEntity.Shipment || change.Target.Field!="fixed" ||
            change.Expected.Value is not bool old || old!=inverse || change.Desired.Value is not bool desired || desired==inverse ||
            intent.Expectations.Any(e=>e.Target.Entity!=SqlWriteEntity.Shipment||e.Target.Id!=change.Target.Id))return false;
        var expected=intent.Expectations.ToDictionary(e=>e.Target.Field,e=>e.Expected.Value,StringComparer.Ordinal);
        bool Digest(string key)=>expected.TryGetValue(key,out var value)&&value is string {Length:64} text&&text.All(char.IsAsciiHexDigitUpper);
        return expected.TryGetValue("fixed",out var prior)&&change.Expected.MatchesNative(prior) &&
            expected.TryGetValue("object_id",out var owner)&&owner is long id&&id>0 &&
            expected.TryGetValue("lines",out var count)&&count is int rows&&rows is >0 and <=MaxOwnedDraftFixLines &&
            Digest("fix_basis_digest") &&
            expected.TryGetValue("fix_actor",out var actor)&&actor is string {Length:>0 and <=255} &&
            expected.TryGetValue("fix_object_name",out var name)&&name is string {Length:>0} &&
            (!inverse || expected.TryGetValue("source_fix_operation",out var operation)&&operation is Guid op&&op!=Guid.Empty&&op!=intent.OperationId&&
                Digest("source_fix_request")&&Digest("source_fix_digest"));
    }

    private static readonly string FixAuditKeyProof=SqlAdministrativeLeadingRanges.BuildMissingTypedRangeProof(
        new (string,string,int,bool)[]{("change_log","id",127,true)});
    // The existing draft range admission proves movement identity and
    // shipment/position keys. Fix additionally writes every native movement
    // metadata field, three fixation fields and one native audit identity.
    // Unknown generated columns/defaults/deletion cascades remain refused.
    internal const string DraftFixNativeShapeSql="""
        SELECT CASE WHEN
          (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.movements',N'U'))=10 AND
          (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.shipments',N'U'))=11 AND
          (SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.change_log',N'U'))=9 AND
          NOT EXISTS(SELECT 1 FROM sys.columns c JOIN sys.tables t ON t.object_id=c.object_id
            WHERE t.object_id IN(OBJECT_ID(N'dbo.movements'),OBJECT_ID(N'dbo.shipments'),OBJECT_ID(N'dbo.change_log'))
              AND (c.user_type_id<>c.system_type_id OR c.is_computed<>0 OR c.is_hidden<>0
                OR c.generated_always_type<>0 OR t.is_memory_optimized<>0)) AND
          (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.movements')
            AND ((c.name=N'id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_identity=1 AND c.is_nullable=0)
              OR (c.name=N'position_id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_nullable=0 AND c.is_identity=0)
              OR (c.name=N'shipment_id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_nullable=1 AND c.is_identity=0)
              OR (c.name=N'qty' AND c.system_type_id=TYPE_ID(N'float') AND c.precision=53 AND c.max_length=8 AND c.is_nullable=0)
              OR (c.name IN(N'kind',N'doc',N'note',N'user') AND c.system_type_id=TYPE_ID(N'nvarchar'))
              OR (c.name=N'date' AND (c.system_type_id=TYPE_ID(N'date') OR (c.system_type_id=TYPE_ID(N'datetime2') AND c.scale IN(6,7))))
              OR (c.name=N'created_at' AND c.system_type_id=TYPE_ID(N'datetime2') AND c.scale IN(6,7) AND c.is_nullable=0
                AND EXISTS(SELECT 1 FROM sys.default_constraints d WHERE d.object_id=c.default_object_id
                    AND LOWER(REPLACE(REPLACE(REPLACE(d.definition,N'(',N''),N')',N''),N' ',N'')) IN
                      (N'sysdatetime',N'sysutcdatetime',N'getdate',N'getutcdate')))))=10 AND
          (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.shipments')
            AND ((c.name=N'id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_identity=1 AND c.is_nullable=0)
              OR (c.name=N'object_id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_nullable=0 AND c.is_identity=0)
              OR (c.name IN(N'number',N'recipient',N'issued_by',N'note',N'fixed_by') AND c.system_type_id=TYPE_ID(N'nvarchar'))
              OR (c.name=N'fixed' AND c.system_type_id IN(TYPE_ID(N'bit'),TYPE_ID(N'int'),TYPE_ID(N'bigint'),TYPE_ID(N'tinyint')) AND c.is_nullable=0)
              OR (c.name=N'date' AND (c.system_type_id=TYPE_ID(N'date') OR (c.system_type_id=TYPE_ID(N'datetime2') AND c.scale IN(6,7))))
              OR (c.name=N'fixed_at' AND c.system_type_id=TYPE_ID(N'datetime2') AND c.scale IN(6,7) AND c.is_nullable=1)
              OR (c.name=N'created_at' AND c.system_type_id=TYPE_ID(N'datetime2') AND c.scale IN(6,7) AND c.is_nullable=0)))=11 AND
          (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.change_log')
            AND ((c.name=N'id' AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_nullable=0 AND c.is_identity=1)
              OR (c.name=N'ts' AND c.system_type_id=TYPE_ID(N'datetime2') AND c.scale IN(6,7) AND c.is_nullable=0)
              OR (c.name IN(N'user',N'entity',N'action',N'details') AND c.system_type_id=TYPE_ID(N'nvarchar'))
              OR (c.name IN(N'entity_id',N'object_id',N'contract_id') AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_identity=0
                AND (c.name<>N'contract_id' OR (c.is_nullable=1 AND c.default_object_id=0)))))=9 AND
          NOT EXISTS(SELECT 1 FROM sys.foreign_keys WHERE referenced_object_id=OBJECT_ID(N'dbo.movements')
            AND delete_referential_action<>0)
          THEN 1 ELSE 0 END;
        """;

    private static void RequireDraftFixNativeShape(SqlConnection conn,SqlTransaction tx)
    {
        using(var key=new SqlCommand(FixAuditKeyProof,conn,tx))
            if(key.ExecuteScalar() is not null)throw new SqlWriteDependencyException(DraftFixMismatch);
        using var shape=new SqlCommand(DraftFixNativeShapeSql,conn,tx);
        if(!Equals(shape.ExecuteScalar(),1))throw new SqlWriteDependencyException("Не подтверждена нативная форма движения, фиксации или аудита.");
    }

    // One read-only admission probe for later explicit pair setup and status.
    // No implicit index creation, no adapter activation and no office default.
    internal static void RequireOwnedFixNativeRanges(SqlConnection conn,SqlTransaction tx)
    {
        if(!SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx))
            throw new SqlWriteDependencyException("Сначала необходимы принятые Add/Remove и штатные реквизиты черновика.");
        _=RequireDraftFixIndexes(conn,tx);
        RequireDraftFixNativeShape(conn,tx);
    }

    internal const string ScopedFixMovementSql="""
        DECLARE @created TABLE(position_id bigint,id bigint,kind nvarchar(max),qty float,[date] datetime2(7),
            doc nvarchar(max),note nvarchar(max),[user] nvarchar(max),created_at datetime2(7),shipment_id bigint);
        """ + FixMovementInsertTarget + """
         OUTPUT INSERTED.position_id,INSERTED.id,INSERTED.kind,INSERTED.qty,INSERTED.[date],
            INSERTED.doc,INSERTED.note,INSERTED.[user],INSERTED.created_at,INSERTED.shipment_id INTO @created
        """ + " " + FixMovementInsertValues + """
        ;
        SELECT position_id,id,kind,qty,[date],doc,note,[user],created_at,shipment_id FROM @created;
        """;
    internal const string ScopedFixHeaderSql="""
        DECLARE @marked TABLE(id bigint,object_id bigint,fixed bit,fixed_at datetime2(7),fixed_by nvarchar(max));
        """ + FixHeaderSet + """
         OUTPUT INSERTED.id,INSERTED.object_id,INSERTED.fixed,INSERTED.fixed_at,INSERTED.fixed_by INTO @marked
        """ + " " + FixHeaderWhere + """
        ;
        SELECT id,object_id,fixed,fixed_at,fixed_by FROM @marked;
        """;
    internal const string ScopedUnfixMovementSql=UnfixMovementDelete+
        " AND id=@movement AND position_id=@position AND CONVERT(binary(8),qty)=CONVERT(binary(8),@qty)";
    internal const string ScopedUnfixHeaderSql=UnfixHeaderSet+" AND object_id=@object";
    internal const string ScopedFixAuditSql="""
        DECLARE @audit TABLE(id bigint,ts datetime2(7),[user] nvarchar(max),entity nvarchar(max),
            entity_id bigint,action nvarchar(max),details nvarchar(max),contract_id bigint,object_id bigint);
        """ + FixAuditInsertTarget + """
         OUTPUT INSERTED.id,INSERTED.ts,INSERTED.[user],INSERTED.entity,INSERTED.entity_id,INSERTED.action,
            INSERTED.details,INSERTED.contract_id,INSERTED.object_id INTO @audit
        VALUES (SYSDATETIME(),@user,N'shipment',@id,@action,@details,@object);
        SELECT id,ts,[user],entity,entity_id,action,details,contract_id,object_id FROM @audit;
        """;

    internal static SqlWriteValue[][] ReadFixMovementOutputs(DbDataReader reader,long shipmentId,
        IReadOnlyList<DraftFixLine> selected,DateTime date,string title,string recipient,string actor)
    {
        if(selected.Count is <=0 or >MaxOwnedDraftFixLines)throw new DBConcurrencyException(DraftFixMismatch);
        var rows=new SqlWriteValue[selected.Count][];
        var seen=new HashSet<long>();
        for(var i=0;i<rows.Length;i++)
        {
            if(reader.FieldCount!=10 || !reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1) ||
                SqlInteger.ReadInt64(reader,0)!=selected[i].Line.PositionId ||
                SqlInteger.ReadInt64(reader,1)<=0 || !seen.Add(SqlInteger.ReadInt64(reader,1)) ||
                reader.IsDBNull(9) || SqlInteger.ReadInt64(reader,9)!=shipmentId)
                throw new DBConcurrencyException(DraftFixMismatch);
            var row=ReadNativeRow(reader,9);
            if(!row[2].MatchesNative("out") || !row[3].MatchesNative((double)selected[i].Quantity) ||
                !row[4].MatchesNative(date) || !row[5].MatchesNative(title) || !row[6].MatchesNative(recipient) ||
                !row[7].MatchesNative(actor) || row[8].Value is not DateTime createdAt || createdAt.Kind!=DateTimeKind.Unspecified ||
                reader.Read() || reader.NextResult()!=(i+1<rows.Length))
                throw new DBConcurrencyException(DraftFixMismatch);
            rows[i]=row;
        }
        return rows;
    }

    internal static DateTime ReadFixHeaderOutput(DbDataReader reader,long shipment,long owner,string actor)
    {
        if(reader.FieldCount!=5 || !reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1) ||
            SqlInteger.ReadInt64(reader,0)!=shipment || SqlInteger.ReadInt64(reader,1)!=owner ||
            reader.IsDBNull(2) || !reader.GetBoolean(2) || reader.IsDBNull(3) ||
            reader.GetValue(3) is not DateTime fixedAt || fixedAt.Kind!=DateTimeKind.Unspecified || reader.IsDBNull(4) ||
            reader.GetString(4)!=actor || reader.Read() || reader.NextResult())
            throw new DBConcurrencyException(DraftFixMismatch);
        return fixedAt;
    }

    internal static FixAuditNative ReadFixAuditOutput(DbDataReader reader,long shipment,long objectId,string actor,string action,string details)
    {
        if(reader.FieldCount!=9 || !reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1) ||
            reader.GetValue(1) is not DateTime stamp || stamp.Kind!=DateTimeKind.Unspecified || reader.IsDBNull(2) || reader.GetString(2)!=actor ||
            reader.IsDBNull(3) || reader.GetString(3)!="shipment" || reader.IsDBNull(4) || SqlInteger.ReadInt64(reader,4)!=shipment ||
            reader.IsDBNull(5) || reader.GetString(5)!=action || reader.IsDBNull(6) || reader.GetString(6)!=details ||
            !reader.IsDBNull(7) || reader.IsDBNull(8) || SqlInteger.ReadInt64(reader,8)!=objectId)
            throw new DBConcurrencyException(DraftFixMismatch);
        var id=SqlInteger.ReadInt64(reader,0);
        if(id<=0 || reader.Read() || reader.NextResult())throw new DBConcurrencyException(DraftFixMismatch);
        return new(id,stamp,actor,action,shipment,objectId,details);
    }

    internal sealed partial class OwnedDraftFixPlan
    {
        private string Title=>TitleOf((string)before.Header[4].Value!);
        private DateTime Date=>(DateTime)before.Header[5].Value!;
        private string Recipient=>(string?)before.Header[6].Value??"";
        private long[] PositionIds=>selected.Select(row=>row.Line.PositionId).ToArray();
        private ShipmentLineSnapshot[] NativeLines=>selected.Select(row=>row.Line).OrderBy(row=>row.LineId).ToArray();
        private string AuditDetails(string objectName,bool fix)=>fix?$"{objectName}: {Title}, строк {selected.Length}":$"{objectName}: {Title}";
        internal int Count=>selected.Length;
        private void RequirePair(SqlConnection conn,SqlTransaction tx)
        {
            if(!SqlShipmentFixAdmission.Enabled(conn,tx) || !SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx))
                throw new SqlWriteDependencyException("Проведение и собственная отмена ведомости должны быть допущены вместе.");
            RequireDraftFixNativeShape(conn,tx);
        }

        private void RequireNativeFixedScalar(SqlConnection conn,SqlTransaction tx,bool fixedList)
        {
            using var cmd=new SqlCommand("SELECT id FROM dbo.shipments WHERE id=@id AND object_id=@obj AND fixed=@fixed",conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=original.Id;
            cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=objectId;
            cmd.Parameters.Add("@fixed",SqlDbType.Bit).Value=fixedList;
            using var reader=cmd.ExecuteReader();
            if(reader.FieldCount!=1 || !reader.Read() || SqlInteger.ReadInt64(reader,0)!=original.Id ||
                reader.Read() || reader.NextResult())throw new DBConcurrencyException(DraftFixMismatch);
        }

        private (ShipmentRemovalWitness Graph,DraftAdditionNativeWitness Stock) ReadFixedState(
            SqlConnection conn,SqlTransaction tx,DraftFixIndexes indexes,bool hold,string objectName)
        {
            var graph=ReadShipmentRemovalWitness(conn,tx,original.Id,objectId,true,new HashSet<long>(),NativeLines,
                OwnedShipmentWitnessSql(indexes.Common.Draft,hold,MaxOwnedDraftFixLines+1),retainWholeFixed:true);
            RequireNativeFixedScalar(conn,tx,true);
            RequireFixedHeaderWitnessShape(graph,objectId,original with{Fixed=true});
            RequireDraftFixOwners(conn,tx,objectId,PositionIds,indexes,hold);
            if(ReadActiveObjectName(conn,tx,objectId,locked:false)!=objectName)throw new SqlWriteDependencyException(DraftFixMismatch);
            return(graph,ReadDraftAdditionNativeWitness(conn,tx,objectId,PositionIds,indexes.Common.PositionMovements,hold,fullLedger:true));
        }

        private FixAuditNative WriteAudit(SqlConnection conn,SqlTransaction tx,string actor,string objectName,bool fix)
        {
            using var cmd=new SqlCommand(ScopedFixAuditSql,conn,tx);
            cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=original.Id;
            cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
            cmd.Parameters.Add("@user",SqlDbType.NVarChar,255).Value=actor;
            cmd.Parameters.Add("@action",SqlDbType.NVarChar,32).Value=fix?"fix":"unfix";
            cmd.Parameters.Add("@details",SqlDbType.NVarChar,-1).Value=AuditDetails(objectName,fix);
            using var reader=cmd.ExecuteReader();
            return ReadFixAuditOutput(reader,original.Id,objectId,actor,fix?"fix":"unfix",AuditDetails(objectName,fix));
        }

        private FixAuditNative ReadAudit(SqlConnection conn,SqlTransaction tx,long id,string actor,string objectName,bool fix,bool hold)
        {
            using var cmd=new SqlCommand("SELECT id,ts,[user],entity,entity_id,action,details,contract_id,object_id "+
                "FROM dbo.change_log"+(hold?" WITH(HOLDLOCK,FORCESEEK)":" WITH(FORCESEEK)")+" WHERE id=@audit",conn,tx);
            cmd.Parameters.Add("@audit",SqlDbType.BigInt).Value=id;
            using var reader=cmd.ExecuteReader();
            return ReadFixAuditOutput(reader,original.Id,objectId,actor,fix?"fix":"unfix",AuditDetails(objectName,fix));
        }

        private byte[] ReadProtected(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,string nonce,CancellationToken token=default)
            =>SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(intent),ProofBytes(Count),token)
              ??throw new SqlWriteDependencyException("Нет защищённой квитанции выдачи.");

        private void RequireStoredPayload(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,string nonce,byte[] expected)
        {
            if(!ReadProtected(conn,tx,intent,nonce).AsSpan().SequenceEqual(expected))
                throw new DBConcurrencyException(DraftFixMismatch);
        }

        private static SqlWriteReceipt RecordFixProof(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,string nonce,FixGeneratedProof proof)
        {
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=EncodeProof(intent,nonce,proof)};
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            return receipt;
        }

        internal SqlWriteReceipt ApplyAndRecordFix(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,string nonce,string actor,string objectName)
        {
            RequirePair(conn,tx);
            var indexes=RequireLockedBefore(conn,tx,intent,actor,objectName);
            SqlWriteValue[][] output;
            using(var batch=new SqlBatch(conn,tx))
            {
                foreach(var line in selected)
                {
                    var cmd=new SqlBatchCommand(ScopedFixMovementSql);
                    cmd.Parameters.Add(new SqlParameter("@id",SqlDbType.BigInt){Value=line.Line.PositionId});
                    cmd.Parameters.Add(new SqlParameter("@qty",SqlDbType.Float){Value=(double)line.Quantity});
                    cmd.Parameters.Add(new SqlParameter("@date",SqlDbType.DateTime2){Value=Date});
                    cmd.Parameters.Add(new SqlParameter("@doc",SqlDbType.NVarChar,-1){Value=Title});
                    cmd.Parameters.Add(new SqlParameter("@note",SqlDbType.NVarChar,-1){Value=Recipient});
                    cmd.Parameters.Add(new SqlParameter("@user",SqlDbType.NVarChar,255){Value=actor});
                    cmd.Parameters.Add(new SqlParameter("@shipment",SqlDbType.BigInt){Value=original.Id});
                    batch.BatchCommands.Add(cmd);
                }
                using var reader=batch.ExecuteReader();
                output=ReadFixMovementOutputs(reader,original.Id,selected,Date,Title,Recipient,actor);
            }
            DateTime fixedAt;
            using(var cmd=new SqlCommand(ScopedFixHeaderSql,conn,tx))
            {
                cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=original.Id;
                cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
                cmd.Parameters.Add("@user",SqlDbType.NVarChar,255).Value=actor;
                using var reader=cmd.ExecuteReader();
                fixedAt=ReadFixHeaderOutput(reader,original.Id,objectId,actor);
            }
            var audit=WriteAudit(conn,tx,actor,objectName,fix:true);
            var ids=output.Select(row=>SqlInteger.RequireInt64(row[1].Value)).ToArray();
            FixGeneratedProof Terminal()
            {
                var state=ReadFixedState(conn,tx,indexes,hold:true,objectName);
                if(!state.Graph.Movements.Zip(output.OrderBy(row=>SqlInteger.RequireInt64(row[1].Value)))
                    .All(pair=>pair.First.SequenceEqual(pair.Second)) || state.Graph.Movements.Count!=output.Length ||
                    ReadAudit(conn,tx,audit.Id,actor,objectName,fix:true,hold:true)!=audit)
                    throw new DBConcurrencyException(DraftFixMismatch);
                return RequireFixedProof(state.Graph,state.Stock,actor,objectName,fixedAt,ids,audit);
            }
            var proof=Terminal();var receipt=RecordFixProof(conn,tx,intent,nonce,proof);
            var terminal=Terminal();
            if(proof.NativeDigest!=terminal.NativeDigest || proof.AuditId!=terminal.AuditId ||
                !proof.MovementIds.SequenceEqual(terminal.MovementIds))throw new DBConcurrencyException(DraftFixMismatch);
            RequireStoredPayload(conn,tx,intent,nonce,receipt.GeneratedIdentity!);
            return receipt;
        }

        internal SqlWriteIntent CreateUnfixIntent(Guid operation,SqlWriteIntent source,FixGeneratedProof proof,
            string actor,string objectName,SqlWriteFeedCursor observed)
        {
            if(observed.IsPartial || observed.ProtocolEpoch!=Cursor.ProtocolEpoch || source.RequestFingerprint!=
                CreateIntent(source.OperationId,source.ClientSessionId,actor,objectName).RequestFingerprint ||
                proof.MovementIds.Count!=Count)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Shipment,original.Id,field);
            return new SqlWriteIntent(operation,source.ClientSessionId,DraftUnfixKind,
                [new(Target("fixed"),SqlWriteValue.From(true),SqlWriteValue.From(false))],
                [new(Target("object_id"),SqlWriteValue.From(objectId)),new(Target("lines"),SqlWriteValue.From(Count)),
                 new(Target("fix_basis_digest"),SqlWriteValue.From(BasisDigest)),new(Target("fix_actor"),SqlWriteValue.From(actor)),
                 new(Target("fix_object_name"),SqlWriteValue.From(objectName)),new(Target("source_fix_operation"),SqlWriteValue.From(source.OperationId)),
                 new(Target("source_fix_request"),SqlWriteValue.From(source.RequestFingerprint)),
                 new(Target("source_fix_digest"),SqlWriteValue.From(proof.NativeDigest))],protocolEpoch:observed.ProtocolEpoch);
        }

        private (ShipmentRemovalWitness Expected,FixGeneratedProof Proof,byte[] Payload,ShipmentRemovalWitness Current) ReadOwnUnfix(
            SqlConnection conn,SqlTransaction tx,DraftFixIndexes indexes,bool hold,SqlWriteIntent source,string nonce,
            SqlWriteExecutionResult result,string actor,string objectName,CancellationToken token=default,byte[]? knownProtectedPayload=null)
        {
            var payload=knownProtectedPayload??ReadProtected(conn,tx,source,nonce,token);
            var stored=DecodeProof(payload,source,nonce,Count);
            var fixedState=ReadFixedState(conn,tx,indexes,hold,objectName);
            if(fixedState.Graph.Header[2].Value is not DateTime fixedAt)throw new SqlWriteDependencyException(DraftFixMismatch);
            var audit=ReadAudit(conn,tx,stored.AuditId,actor,objectName,fix:true,hold);
            var expected=RequireOwnUnfixPlan(source,nonce,source.ClientSessionId,result,payload,
                fixedState.Graph,fixedState.Stock,actor,objectName,fixedAt,audit);
            return(expected,stored,payload,fixedState.Graph);
        }

        private FixGeneratedProof RequireUnfixTerminal(SqlConnection conn,SqlTransaction tx,DraftFixIndexes indexes,bool hold,
            ShipmentRemovalWitness expected,FixGeneratedProof source,FixAuditNative audit,string actor,string objectName)
        {
            RequireNativeFixedScalar(conn,tx,false);
            RequireShipmentRemovalTerminal(conn,tx,original.Id,expected,OwnedDraftRemovalSql(indexes.Common.Draft,hold));
            RequireDraftFixOwners(conn,tx,objectId,PositionIds,indexes,hold);
            if(ReadActiveObjectName(conn,tx,objectId,locked:false)!=objectName ||
                !MatchesUnfixedStock(ReadDraftAdditionNativeWitness(conn,tx,objectId,PositionIds,
                    indexes.Common.PositionMovements,hold,fullLedger:true)) ||
                ReadAudit(conn,tx,audit.Id,actor,objectName,fix:false,hold)!=audit)
                throw new DBConcurrencyException(DraftFixMismatch);
            var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                writer.Write(source.NativeDigest);writer.Write(FixedHeaderWitnessDigest(expected));writer.Write(stock.Digest());
                writer.Write(audit.Id);SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(audit.Time));
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(audit.Actor));writer.Write(audit.Action);
                writer.Write(audit.ShipmentId);writer.Write(audit.ObjectId);SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(audit.Details));
            });
            return new(source.MovementIds,audit.Id,digest);
        }

        internal SqlWriteReceipt ApplyAndRecordUnfix(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,string nonce,
            SqlWriteIntent source,SqlWriteExecutionResult fixResult,FixGeneratedProof prepared,byte[] prior,
            string actor,string objectName,SqlWriteFeedCursor observed)
        {
            RequirePair(conn,tx);
            if(!ReferenceEquals(tx.Connection,conn)||tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
                intent.RequestFingerprint!=CreateUnfixIntent(intent.OperationId,source,prepared,actor,objectName,observed).RequestFingerprint)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            var indexes=RequireDraftFixIndexes(conn,tx);
            var own=ReadOwnUnfix(conn,tx,indexes,hold:true,source,nonce,fixResult,actor,objectName);
            if(!own.Payload.AsSpan().SequenceEqual(prior)||own.Proof.NativeDigest!=prepared.NativeDigest)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            var commands=new List<SqlBatchCommand>(Count);
            for(var i=0;i<Count;i++)
            {
                var row=selected[i];var cmd=new SqlBatchCommand(ScopedUnfixMovementSql);
                cmd.Parameters.Add(new SqlParameter("@id",SqlDbType.BigInt){Value=original.Id});
                cmd.Parameters.Add(new SqlParameter("@movement",SqlDbType.BigInt){Value=own.Proof.MovementIds[i]});
                cmd.Parameters.Add(new SqlParameter("@position",SqlDbType.BigInt){Value=row.Line.PositionId});
                cmd.Parameters.Add(new SqlParameter("@qty",SqlDbType.Float){Value=(double)row.Quantity});
                commands.Add(cmd);
            }
            if(SqlDmlCount.ExecuteBatch(conn,tx,commands).Any(count=>count!=1))
                throw new DBConcurrencyException(DraftFixMismatch);
            using(var cmd=new SqlCommand(ScopedUnfixHeaderSql,conn,tx))
            {
                cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=original.Id;
                cmd.Parameters.Add("@object",SqlDbType.BigInt).Value=objectId;
                if(SqlDmlCount.Execute(cmd)!=1)throw new DBConcurrencyException(DraftFixMismatch);
            }
            var audit=WriteAudit(conn,tx,actor,objectName,fix:false);
            var proof=RequireUnfixTerminal(conn,tx,indexes,true,own.Expected,own.Proof,audit,actor,objectName);
            var receipt=RecordFixProof(conn,tx,intent,nonce,proof);
            var terminal=RequireUnfixTerminal(conn,tx,indexes,true,own.Expected,own.Proof,audit,actor,objectName);
            if(proof.NativeDigest!=terminal.NativeDigest||proof.AuditId!=terminal.AuditId)
                throw new DBConcurrencyException(DraftFixMismatch);
            RequireStoredPayload(conn,tx,source,nonce,prior);
            RequireStoredPayload(conn,tx,intent,nonce,receipt.GeneratedIdentity!);
            return receipt;
        }

        // Reconciled terminal receipt may lack the auxiliary generated slot.
        // Hydrate from the immutable exact operation/owner/epoch, never retry
        // DML. A changed live projection is separate from known COMMIT.
        internal sealed record Acknowledgement(SqlWriteExecutionResult Result,SqlWriteFeedCursor Cursor,bool MatchesCurrent);
        private static SqlWriteExecutionResult BindConfirmed(SqlWriteIntent intent,Guid session,SqlWriteExecutionResult result,byte[] payload)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(session,intent,result);
            if(receipt.GeneratedIdentity is {} existing&&!existing.AsSpan().SequenceEqual(payload))
                throw new InvalidDataException(DraftFixMismatch);
            return new(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(intent,receipt.Changes){GeneratedIdentity=payload.ToArray()},result.AlreadyRecorded);
        }

        internal Acknowledgement ReadFixAcknowledgement(SqlConnection conn,SqlTransaction tx,string nonce,SqlWriteIntent intent,
            SqlWriteExecutionResult result,SqlWriteFeedCursor cursor,string actor,string objectName,CancellationToken ct)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(cursor.IsPartial || cursor.ProtocolEpoch!=intent.ProtocolEpoch)throw new SqlWriteDependencyException(DraftFixMismatch);
            var payload=ReadProtected(conn,tx,intent,nonce,ct);
            var hydrated=BindConfirmed(intent,intent.ClientSessionId,result,payload);
            _=DecodeProof(payload,intent,nonce,Count);
            var matches=false;
            try
            {
                RequirePair(conn,tx);
                var current=ReadOwnUnfix(conn,tx,RequireDraftFixIndexes(conn,tx,ct),false,intent,nonce,hydrated,
                    actor,objectName,ct,knownProtectedPayload:payload);
                matches=current.Payload.AsSpan().SequenceEqual(payload);
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or DBConcurrencyException){}
            return new Acknowledgement(hydrated,cursor,matches);
        }

        internal Task<Acknowledgement> ConfirmFixAsync(string connection,string nonce,SqlWriteIntent intent,
            SqlWriteExecutionResult result,SqlWriteFeedCursor observed,string actor,string objectName,CancellationToken token)
        {
            _=SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId,intent,result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
                ReadFixAcknowledgement(conn,tx,nonce,intent,result,
                    SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,observed),actor,objectName,ct),token);
        }

        internal Task<OwnedShipmentUnfix> PrepareUnfixAsync(string connection,string nonce,SqlWriteIntent source,
            SqlWriteExecutionResult result,SqlWriteFeedCursor displayed,Guid operation,string actor,string objectName,CancellationToken token)
        {
            _=SqlWriteReceipt.RequireConfirmed(source.ClientSessionId,source,result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed,null,null);
                if(!checkpoint.Cursor.IsCompletedContinuationOf(displayed) || checkpoint.Cursor.ProtocolEpoch!=source.ProtocolEpoch)throw new SqlWriteDependencyException(DraftFixMismatch);
                RequirePair(conn,tx);
                var own=ReadOwnUnfix(conn,tx,RequireDraftFixIndexes(conn,tx,ct),false,source,nonce,result,actor,objectName,ct);
                return new OwnedShipmentUnfix(this,nonce,source,result,own.Proof,own.Payload,
                    checkpoint.Cursor,operation,actor,objectName);
            },token);
        }

        internal Acknowledgement ReadUnfixAcknowledgement(SqlConnection conn,SqlTransaction tx,string nonce,SqlWriteIntent intent,
            SqlWriteExecutionResult result,SqlWriteIntent source,FixGeneratedProof sourceProof,byte[] prior,
            SqlWriteFeedCursor cursor,string actor,string objectName,CancellationToken ct)
        {
            SqlFeedSnapshot.RequireSnapshot(conn,tx);
            if(cursor.IsPartial || cursor.ProtocolEpoch!=intent.ProtocolEpoch)throw new SqlWriteDependencyException(DraftFixMismatch);
            var payload=ReadProtected(conn,tx,intent,nonce,ct);
            var hydrated=BindConfirmed(intent,intent.ClientSessionId,result,payload);
            var proof=DecodeProof(payload,intent,nonce,Count);
            if(!proof.MovementIds.SequenceEqual(sourceProof.MovementIds) ||
                !ReadProtected(conn,tx,source,nonce,ct).AsSpan().SequenceEqual(prior))
                throw new InvalidDataException(DraftFixMismatch);
            var matches=false;
            try
            {
                RequirePair(conn,tx);
                var expected=FreezeFixedHeaderWitness(before);
                expected.Header[3]=SqlWriteValue.From("");
                expected=expected with{RemovedMovementIds=sourceProof.MovementIds.Order().ToArray()};
                var audit=ReadAudit(conn,tx,proof.AuditId,actor,objectName,fix:false,hold:false);
                var terminal=RequireUnfixTerminal(conn,tx,RequireDraftFixIndexes(conn,tx,ct),false,
                    expected,sourceProof,audit,actor,objectName);
                matches=terminal.NativeDigest==proof.NativeDigest&&terminal.AuditId==proof.AuditId;
            }
            catch(Exception ex) when(ex is SqlWriteDependencyException or DBConcurrencyException){}
            return new Acknowledgement(hydrated,cursor,matches);
        }

        internal Task<Acknowledgement> ConfirmUnfixAsync(string connection,string nonce,SqlWriteIntent intent,SqlWriteExecutionResult result,
            SqlWriteIntent source,FixGeneratedProof sourceProof,byte[] prior,SqlWriteFeedCursor observed,string actor,string objectName,CancellationToken token)
        {
            _=SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId,intent,result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
                ReadUnfixAcknowledgement(conn,tx,nonce,intent,result,source,sourceProof,prior,
                    SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,observed),actor,objectName,ct),token);
        }
    }

    // Existing common executor supplies one operation/transaction, ACK, and
    // journal reconciliation. This candidate deliberately has no registration
    // yet. Apply() cannot take an unprotected alternate route.
    internal static async Task<OwnedShipmentFix> PrepareOwnedShipmentFixAsync(string connection,string nonce,
        long objectId,SqlWriteFeedCursor displayed,ShipmentInfo shipment,
        IReadOnlyList<SqlServerShipmentPrintData.NativeLine> displayedLines,IReadOnlyList<RowWriteEvidence> evidence,
        Guid operation,Guid session,string actor,string objectName,CancellationToken token=default)
    {
        var plan=await PrepareOwnedDraftFixPlanAsync(connection,nonce,objectId,displayed,shipment,displayedLines,evidence,objectName,token)
            .ConfigureAwait(false);
        return new OwnedShipmentFix(plan,nonce,operation,session,actor,objectName);
    }

    internal sealed class OwnedShipmentFix:ISqlWriteAdapter
    {
        internal const string FixtureKind=DraftFixKind;
        internal string FixtureNonce{get;}
        public string Kind=>FixtureKind;
        internal SqlWriteIntent Intent{get;}
        private readonly OwnedDraftFixPlan plan;
        private readonly string actor,objectName;
        internal OwnedShipmentFix(OwnedDraftFixPlan plan,string nonce,Guid operation,Guid session,string actor,string objectName)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))throw new SqlWriteDependencyException(DraftFixMismatch);
            this.plan=plan;FixtureNonce=nonce;this.actor=actor;this.objectName=objectName;
            Intent=plan.CreateIntent(operation,session,actor,objectName);
        }
        private void RequireIntent(SqlWriteIntent intent){if(!ReferenceEquals(Intent,intent)||!HasExactFixIntentShape(intent,false))throw new ArgumentException("Exact fix intent required.");}
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){RequireIntent(intent);return plan.CreateScope();}
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>throw new InvalidOperationException("Protected Fix receipt required.");
        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {RequireIntent(intent);return plan.ApplyAndRecordFix(conn,tx,intent,FixtureNonce,actor,objectName);}
        internal int ProofCount=>plan.Count;
        internal Task<OwnedDraftFixPlan.Acknowledgement> ConfirmAsync(string connection,SqlWriteExecutionResult result,
            SqlWriteFeedCursor observed,CancellationToken token=default)=>plan.ConfirmFixAsync(connection,FixtureNonce,Intent,result,observed,actor,objectName,token);
        internal OwnedDraftFixPlan.Acknowledgement ReadAcknowledgement(SqlConnection conn,SqlTransaction tx,
            SqlWriteExecutionResult result,SqlWriteFeedCursor cursor,CancellationToken ct)
            =>plan.ReadFixAcknowledgement(conn,tx,FixtureNonce,Intent,result,cursor,actor,objectName,ct);

        // Only the current published exact native acknowledgement can seed an
        // explicit own inverse. The inverse repeats the same source-slot and
        // native proof in its locked transaction; no separate write or retry.
        internal OwnedShipmentUnfix CreateUnfixFromAcknowledgement(OwnedDraftFixPlan.Acknowledgement ack,
            SqlWriteFeedCursor displayed,Guid operation,Guid session)
        {
            if(!ack.MatchesCurrent || !displayed.IsCompletedContinuationOf(ack.Cursor) ||
                displayed.ProtocolEpoch!=Intent.ProtocolEpoch || session!=Intent.ClientSessionId)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            var confirmed=SqlWriteReceipt.RequireConfirmed(session,Intent,ack.Result);
            var payload=confirmed.GeneratedIdentity??throw new InvalidDataException(DraftFixMismatch);
            var proof=OwnedDraftFixPlan.DecodeProof(payload,Intent,FixtureNonce,plan.Count);
            return new OwnedShipmentUnfix(plan,FixtureNonce,Intent,ack.Result,proof,payload,displayed,operation,actor,objectName);
        }

        internal Task<OwnedShipmentUnfix> PrepareUnfixAsync(string connection,SqlWriteExecutionResult confirmed,
            SqlWriteFeedCursor displayed,Guid operation,CancellationToken token=default)
            =>plan.PrepareUnfixAsync(connection,FixtureNonce,Intent,confirmed,displayed,operation,actor,objectName,token);
    }

    internal sealed class OwnedShipmentUnfix:ISqlWriteAdapter
    {
        internal const string FixtureKind=DraftUnfixKind;
        internal string FixtureNonce{get;}
        public string Kind=>FixtureKind;
        internal SqlWriteIntent Intent{get;}
        private readonly OwnedDraftFixPlan plan;
        private readonly SqlWriteIntent source;
        private readonly SqlWriteExecutionResult fixResult;
        private readonly FixGeneratedProof proof;
        private readonly byte[] prior;
        private readonly SqlWriteFeedCursor observed;
        private readonly string actor,objectName;
        internal OwnedShipmentUnfix(OwnedDraftFixPlan plan,string nonce,SqlWriteIntent source,SqlWriteExecutionResult result,
            FixGeneratedProof proof,byte[] prior,SqlWriteFeedCursor observed,Guid operation,string actor,string objectName)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))throw new SqlWriteDependencyException(DraftFixMismatch);
            _=SqlWriteReceipt.RequireConfirmed(source.ClientSessionId,source,result);
            var decoded=OwnedDraftFixPlan.DecodeProof(prior,source,nonce,plan.Count);
            if(decoded.NativeDigest!=proof.NativeDigest||decoded.AuditId!=proof.AuditId||!decoded.MovementIds.SequenceEqual(proof.MovementIds))
                throw new InvalidDataException(DraftFixMismatch);
            this.plan=plan;FixtureNonce=nonce;this.source=source;fixResult=result;this.proof=decoded;this.prior=prior.ToArray();
            this.observed=observed;this.actor=actor;this.objectName=objectName;
            Intent=plan.CreateUnfixIntent(operation,source,decoded,actor,objectName,observed);
        }
        private void RequireIntent(SqlWriteIntent intent){if(!ReferenceEquals(Intent,intent)||!HasExactFixIntentShape(intent,true))throw new ArgumentException("Exact Unfix intent required.");}
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){RequireIntent(intent);return plan.CreateScope();}
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>throw new InvalidOperationException("Protected Unfix receipt required.");
        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {RequireIntent(intent);return plan.ApplyAndRecordUnfix(conn,tx,intent,FixtureNonce,source,fixResult,proof,prior,actor,objectName,observed);}
        internal int ProofCount=>plan.Count;
        internal Task<OwnedDraftFixPlan.Acknowledgement> ConfirmAsync(string connection,SqlWriteExecutionResult result,
            SqlWriteFeedCursor cursor,CancellationToken token=default)
            =>plan.ConfirmUnfixAsync(connection,FixtureNonce,Intent,result,source,proof,prior,cursor,actor,objectName,token);
        internal OwnedDraftFixPlan.Acknowledgement ReadAcknowledgement(SqlConnection conn,SqlTransaction tx,
            SqlWriteExecutionResult result,SqlWriteFeedCursor cursor,CancellationToken ct)
            =>plan.ReadUnfixAcknowledgement(conn,tx,FixtureNonce,Intent,result,source,proof,prior,cursor,actor,objectName,ct);
    }
}
