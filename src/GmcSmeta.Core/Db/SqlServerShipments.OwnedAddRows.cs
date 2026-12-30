using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerShipments
{
    internal const int MaxOwnedDraftAdditionSelection = MaxOwnedDraftRemovalSelection;
    internal const int MaxOwnedDraftAdditionLines = MaxOwnedDraftRemovalLines;
    internal const int MaxDraftAdditionLedgerRows = 4096;
    private const string DraftAdditionMismatch = "The selected draft or its material/stock evidence changed. Refresh the shipment.";

    internal sealed record DraftAddition(IssuableRow Candidate, decimal Quantity)
    {
        internal double NativeQuantity => (double)Quantity;
    }

    // Only explicitly frozen, absent ordinary materials (selected rows or a
    // confirmed displayed filter). No SQL-side implicit selection, fixed shipment,
    // partial write or new quantity rule: legacy AddVisibleRows uses this suggestion.
    internal static DraftAddition[] SelectOwnedDraftAdditions(ShipmentInfo displayed,
        IReadOnlyList<ShipmentLineSnapshot> originals, IReadOnlyList<RowWriteEvidence> selected)
    {
        if(displayed.Id<=0 || displayed.Fixed || displayed.Lines<0 || displayed.Lines>MaxOwnedDraftAdditionLines ||
            selected.Count is <=0 or >MaxOwnedDraftAdditionSelection ||
            displayed.Lines+selected.Count>MaxOwnedDraftAdditionLines)
            throw new SqlWriteDependencyException(DraftAdditionMismatch);
        var ordered=ValidateShipmentLineSnapshot(displayed,originals);
        if(ordered.Any(row=>row.Kind is not ("main" or "dop")))
            throw new SqlWriteDependencyException(DraftAdditionMismatch);
        var present=ordered.Select(row=>row.PositionId).ToHashSet();
        var entries=new List<DraftAddition>(selected.Count);
        foreach(var evidence in selected)
        {
            var item=evidence.Candidate;
            if(evidence.Line is not null || item.PositionId<=0 || item.ContractId<=0 || item.SystemId<=0 ||
                !present.Add(item.PositionId) || string.IsNullOrEmpty(item.Name) || EstimateStatistics.IsWorkName(item.Name))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            var quantity=ShipmentQuantityPolicy.SuggestedFromStock(item.Qty,item.Issued,item.Received);
            if(quantity<=Eps || !ShipmentQuantityPolicy.IsValidEdit(quantity) ||
                ShipmentQuantityPolicy.ExceedsRemaining(ShipmentQuantityPolicy.Remaining(item.Qty,item.Issued),quantity))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            entries.Add(new(item,quantity));
        }
        return entries.OrderBy(row=>row.Candidate.PositionId).ToArray();
    }

    // Source and ledger witness is separate from the displayed aggregate:
    // two peer movements with unchanged net quantity are not the same stock.
    // The existing IssuableRows decoder and SQL SUM/rounding supply quantities
    // once at preparation, rather than performing a second calculation here.
    internal sealed record DraftAdditionNativeSource(SqlWriteValue[] Values)
    {
        internal long PositionId=>SqlInteger.RequireInt64(Values[0].Value);
        internal long ContractId=>SqlInteger.RequireInt64(Values[1].Value);
        internal long SystemId=>SqlInteger.RequireInt64(Values[2].Value);
        internal long? ParentId=>Values[9].Value is null?null:SqlInteger.RequireInt64(Values[9].Value);
        internal string Kind=>(string)Values[11].Value!;
    }

    internal sealed record DraftAdditionNativeWitness(DraftAdditionNativeSource[] Sources,SqlWriteValue[][] Ledger)
    {
        internal string Digest()=>SqlWriteFingerprint.ComputeEvidence(w=>
        {
            w.Write(Sources.Length);
            foreach(var source in Sources)
                foreach(var value in source.Values)SqlWriteBinaryCodec.Scalar(w,value);
            w.Write(Ledger.Length);
            foreach(var row in Ledger)
                foreach(var value in row)SqlWriteBinaryCodec.Scalar(w,value);
        });
        internal bool Matches(DraftAdditionNativeWitness other)=>Sources.Length==other.Sources.Length &&
            Ledger.Length==other.Ledger.Length && Sources.Zip(other.Sources).All(pair=>pair.First.Values.SequenceEqual(pair.Second.Values)) &&
            Ledger.Zip(other.Ledger).All(pair=>pair.First.SequenceEqual(pair.Second));
        internal DraftAdditionNativeWitness Freeze()=>new(Sources.Select(row=>new DraftAdditionNativeSource(row.Values.ToArray())).ToArray(),
            Ledger.Select(row=>row.ToArray()).ToArray());
    }

    internal static string DraftAdditionNativeSql(string movementIndex,int count,bool hold,bool fullLedger=false)
    {
        if(count is <=0 or >MaxOwnedDraftAdditionSelection)throw new ArgumentOutOfRangeException(nameof(count));
        var pk=hold?" WITH (HOLDLOCK,ROWLOCK,FORCESEEK)":" WITH (FORCESEEK)";
        var values=string.Join(",",Enumerable.Range(0,count).Select(i=>$"(@p{i})"));
        // Force one addressed seek per selected position and its actual parent;
        // the full stock range is captured (including an empty ledger), with a
        // hard cap that refuses an oversized operation before any DML.
        return $"""
            SELECT p.id,sy.contract_id,p.system_id,sy.name,p.name,p.unit,p.qty,p.price,p.out_of_kp,
                   p.parent_id,sy.parent_id,c.kind,parent.id,parent.system_id,parent.parent_id
            FROM (VALUES {values}) wanted(id)
            INNER LOOP JOIN dbo.positions p{pk} ON p.id=wanted.id
            INNER LOOP JOIN dbo.systems sy{pk} ON sy.id=p.system_id
            INNER LOOP JOIN dbo.contracts c{pk} ON c.id=sy.contract_id
            LEFT JOIN dbo.positions parent{pk} ON parent.id=p.parent_id AND parent.system_id=p.system_id
            WHERE c.object_id=@obj AND c.kind IN (N'main',N'dop') AND {IssuableHierarchy}
            ORDER BY p.id OPTION(FORCE ORDER,LOOP JOIN);
            SELECT TOP(@take) wanted.id,m.id,m.kind,m.shipment_id,m.qty{(fullLedger?",m.[date],m.doc,m.note,m.[user],m.created_at":"")}
            FROM (VALUES {values}) wanted(id)
            INNER LOOP JOIN dbo.movements m {SqlCatalogFillWorkRanges.Seek(movementIndex,"position_id",hold)}
                ON m.position_id=wanted.id
            ORDER BY wanted.id,m.id OPTION(FORCE ORDER,LOOP JOIN);
            """;
    }

    private static DraftAdditionNativeWitness ReadDraftAdditionNativeWitness(SqlConnection conn,SqlTransaction tx,
        long objectId,IReadOnlyList<long> positionIds,string movementIndex,bool hold,CancellationToken token=default,bool fullLedger=false)
    {
        using var command=new SqlCommand(DraftAdditionNativeSql(movementIndex,positionIds.Count,hold,fullLedger),conn,tx);
        command.Parameters.Add("@obj",SqlDbType.BigInt).Value=objectId;
        command.Parameters.Add("@take",SqlDbType.Int).Value=MaxDraftAdditionLedgerRows+1;
        AddPositionParameters(command,positionIds);
        using var cancel=SqlReadCancellation.Register(command,token);
        using var reader=SqlReadCancellation.ExecuteReader(command,token);
        return CaptureDraftAdditionNativeWitness(reader,positionIds,fullLedger);
    }

    internal static DraftAdditionNativeWitness CaptureDraftAdditionNativeWitness(DbDataReader reader,IReadOnlyList<long> positionIds,bool fullLedger=false)
    {
        if(positionIds.Count is <=0 or >MaxOwnedDraftAdditionSelection || reader.FieldCount!=15 ||
            positionIds.Any(id=>id<=0) || !positionIds.SequenceEqual(positionIds.Distinct().Order()))
            throw new DBConcurrencyException(DraftAdditionMismatch);
        var sources=new List<DraftAdditionNativeSource>(positionIds.Count);
        foreach(var id in positionIds)
        {
            if(!reader.Read() || SqlInteger.ReadInt64(reader,0)!=id || reader.IsDBNull(4) ||
                EstimateStatistics.IsWorkName(reader.GetString(4)) || reader.IsDBNull(11) ||
                reader.GetString(11) is not ("main" or "dop"))
                throw new DBConcurrencyException(DraftAdditionMismatch);
            var source=new DraftAdditionNativeSource(ReadNativeRow(reader,15));
            if(source.ContractId<=0 || source.SystemId<=0 ||
                (source.ParentId is long parent ? parent<=0 || !source.Values[12].MatchesNative(parent) ||
                    !source.Values[13].MatchesNative(source.SystemId) || source.Values[14].Value is not null
                    : source.Values.Skip(12).Any(value=>value.Value is not null)))
                throw new DBConcurrencyException(DraftAdditionMismatch);
            sources.Add(source);
        }
        if(reader.Read() || !reader.NextResult() || reader.FieldCount!=(fullLedger?10:5))
            throw new DBConcurrencyException(DraftAdditionMismatch);
        var requested=positionIds.ToHashSet();
        var seen=new HashSet<long>();
        var ledger=new List<SqlWriteValue[]>();
        var budget=fullLedger?new SqlFeedProjectionBudget():null;
        long priorPosition=0,priorMovement=0;
        while(reader.Read())
        {
            var position=SqlInteger.ReadInt64(reader,0);
            var movement=SqlInteger.ReadInt64(reader,1);
            if(ledger.Count==MaxDraftAdditionLedgerRows || !requested.Contains(position) || movement<=0 ||
                !seen.Add(movement) || position<priorPosition || position==priorPosition && movement<=priorMovement)
                throw new DBConcurrencyException(DraftAdditionMismatch);
            priorPosition=position;priorMovement=movement;
            if(budget is not null)
                foreach(var ordinal in new[]{2,6,7,8})budget.Charge(reader,ordinal);
            ledger.Add(ReadNativeRow(reader,fullLedger?10:5));
        }
        if(reader.NextResult())throw new DBConcurrencyException(DraftAdditionMismatch);
        return new(sources.ToArray(),ledger.ToArray());
    }

    private static ShipmentRemovalWitness ReadWholeOwnedDraft(SqlConnection conn,SqlTransaction tx,
        long shipmentId,long objectId,IReadOnlyList<ShipmentLineSnapshot> originals,string sql)=>
        ReadShipmentRemovalWitness(conn,tx,shipmentId,objectId,false,new HashSet<long>(),originals,sql,retainWholeDraft:true);

    internal static Task<OwnedShipmentAddRows> PrepareOwnedShipmentAddRowsAsync(string connection,string nonce,
        long objectId,SqlWriteFeedCursor displayed,ShipmentInfo shipment,
        IReadOnlyList<SqlServerShipmentPrintData.NativeLine> displayedLines,IReadOnlyList<RowWriteEvidence> selected,
        Guid operation,Guid session,CancellationToken token=default)
    {
        if(objectId<=0 || displayed.IsPartial)throw new SqlWriteDependencyException(DraftAdditionMismatch);
        var originals=CaptureDisplayedShipmentLines(shipment,displayedLines);
        var entries=SelectOwnedDraftAdditions(shipment,originals,selected);
        var positionIds=entries.Select(row=>row.Candidate.PositionId).ToArray();
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed,null,null);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentAddRows.FixtureKind) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentRemoveRows.FixtureKind) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentHeader.FixtureKind) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentDelete.FixtureKind))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            if(ShipmentsOf(conn,objectId,shipment.Id,ct,tx).SingleOrDefault()!=shipment)
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            var indexes=SqlShipmentDraftAdditionRanges.Require(conn,tx,ct);
            var before=ReadWholeOwnedDraft(conn,tx,shipment.Id,objectId,originals,OwnedDraftRemovalSql(indexes.Draft,hold:false));
            // Exactly the same displayed arithmetic as the legacy AddVisibleRows,
            // on the same completed preparation snapshot, never a recomputed
            // quantity submitted in place of the confirmed user's choice.
            if(!IssuableRows(conn,objectId,positionIds,ct,tx).OrderBy(row=>row.PositionId)
                .SequenceEqual(entries.Select(row=>row.Candidate)))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            // Preserve the narrower legacy writer's separate remaining-quantity
            // guard as well (its SQL SUM plan is not a new rounding algorithm).
            // Native source/ledger equality then proves it again without
            // recomputing either displayed or legacy totals in the write.
            var available=ReadIssuableEvidence(conn,tx,objectId,positionIds,includeQuantities:true);
            if(entries.Any(row=>!available.TryGetValue(row.Candidate.PositionId,out var item) ||
                ShipmentQuantityPolicy.ExceedsRemaining(ShipmentQuantityPolicy.Remaining(item.Qty,item.Issued),row.Quantity)))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            var witness=ReadDraftAdditionNativeWitness(conn,tx,objectId,positionIds,indexes.PositionMovements,hold:false,ct);
            return new OwnedShipmentAddRows(nonce,checkpoint.Cursor,objectId,shipment,originals,entries,before.Header,witness,operation,session);
        },token);
    }

    // Same insert target and absence predicate as AddRowsBatch, one statement
    // per selected position. OUTPUT INTO is required under the protected guard.
    // The full draft range has already proved absence and remains locked.
    internal static string DraftAdditionInsertSql(string lineIndex)=>$"""
        DECLARE @created TABLE(id bigint NOT NULL,shipment_id bigint NOT NULL,position_id bigint NOT NULL,qty float NOT NULL,note nvarchar(max) NULL);
        INSERT dbo.shipment_lines (shipment_id,position_id,qty,note)
        OUTPUT INSERTED.id,INSERTED.shipment_id,INSERTED.position_id,INSERTED.qty,INSERTED.note INTO @created
        SELECT @sid,@pid,@qty,N'' WHERE NOT EXISTS
            (SELECT 1 FROM dbo.shipment_lines {SqlCatalogFillWorkRanges.Seek(lineIndex,"shipment_id",true)}
             WHERE shipment_id=@sid AND position_id=@pid);
        SELECT id,shipment_id,position_id,qty,note FROM @created;
        """;

    internal static long[] ReadCreatedDraftAdditions(DbDataReader reader,long shipmentId,IReadOnlyList<DraftAddition> selected,
        IReadOnlyList<ShipmentLineSnapshot> originals)
    {
        if(selected.Count is <=0 or >MaxOwnedDraftAdditionSelection || shipmentId<=0)
            throw new DBConcurrencyException(DraftAdditionMismatch);
        var seen=originals.Select(row=>row.LineId).ToHashSet();
        var ids=new long[selected.Count];
        for(var i=0;i<ids.Length;i++)
        {
            if(reader.FieldCount!=5 || !reader.Read() || reader.IsDBNull(0) ||
                (ids[i]=SqlInteger.ReadInt64(reader,0))<=0 || !seen.Add(ids[i]) ||
                SqlInteger.ReadInt64(reader,1)!=shipmentId || SqlInteger.ReadInt64(reader,2)!=selected[i].Candidate.PositionId ||
                reader.IsDBNull(3) || BitConverter.DoubleToInt64Bits(reader.GetDouble(3))!=BitConverter.DoubleToInt64Bits(selected[i].NativeQuantity) ||
                reader.IsDBNull(4) || reader.GetString(4)!=string.Empty || reader.Read() || reader.NextResult()!=(i+1<ids.Length))
                throw new DBConcurrencyException(DraftAdditionMismatch);
        }
        return ids;
    }

    internal static ShipmentRemovalWitness ExpectedDraftAdditionGraph(ShipmentRemovalWitness before,long objectId,
        IReadOnlyList<ShipmentLineSnapshot> additions)=>before with
    {
        Lines=before.Lines.Concat(additions.Select(row=>
            new object?[]{row.PositionId,row.LineId,BitConverter.Int64BitsToDouble(row.QtyBits),row.Note,row.SystemId,row.ContractId,objectId,row.Kind}
                .Select(SqlWriteValue.From).ToArray())).OrderBy(row=>SqlInteger.RequireInt64(row[1].Value)).ToArray()
    };

    internal static void RequireDraftAdditionTerminal(DbDataReader reader,ShipmentRemovalWitness expected)
    {
        RequireNativeShipmentGraph(reader,expected,DraftAdditionMismatch);
        if(reader.NextResult())throw new DBConcurrencyException(DraftAdditionMismatch);
    }

    internal sealed class OwnedShipmentAddRows : ISqlWriteAdapter
    {
        internal const string FixtureKind="fixture32_shipment_add_rows";
        internal string FixtureNonce{get;}
        public string Kind=>FixtureKind;
        internal SqlWriteIntent Intent{get;}
        private readonly long objectId;
        private readonly ShipmentInfo original;
        private readonly ShipmentLineSnapshot[] originals;
        private readonly DraftAddition[] selected;
        private readonly long[] positions;
        private readonly SqlWriteValue[] header;
        private readonly DraftAdditionNativeWitness witness;
        private readonly SqlWriteScopePlan scope;

        internal OwnedShipmentAddRows(string nonce,SqlWriteFeedCursor cursor,long objectId,ShipmentInfo original,
            IReadOnlyList<ShipmentLineSnapshot> displayedLines,IReadOnlyList<DraftAddition> additions,
            SqlWriteValue[] nativeHeader,DraftAdditionNativeWitness nativeWitness,Guid operation,Guid session)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial || objectId<=0 ||
                nativeHeader.Length!=ShipmentHeaderCount || !nativeHeader[0].MatchesNative(objectId) ||
                !nativeHeader[1].MatchesNative(false) || nativeHeader[2].Value is not null || nativeHeader[3].Value is not (null or ""))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            FixtureNonce=nonce;this.objectId=objectId;this.original=original;header=nativeHeader.ToArray();
            originals=ValidateShipmentLineSnapshot(original,displayedLines);
            selected=SelectOwnedDraftAdditions(original,originals,additions.Select(row=>new RowWriteEvidence(row.Candidate,null)).ToArray());
            if(!selected.SequenceEqual(additions))throw new SqlWriteDependencyException(DraftAdditionMismatch);
            positions=selected.Select(row=>row.Candidate.PositionId).ToArray();
            witness=nativeWitness.Freeze();
            if(!positions.SequenceEqual(witness.Sources.Select(row=>row.PositionId)) ||
                !witness.Sources.Zip(selected).All(pair=>pair.First.ContractId==pair.Second.Candidate.ContractId &&
                    pair.First.SystemId==pair.Second.Candidate.SystemId && pair.First.Kind is "main" or "dop"))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Shipment,original.Id,field);
            var changes=selected.Select(row=>new SqlWriteChange(Target(FormattableString.Invariant($"add_position_{row.Candidate.PositionId}")),
                SqlWriteValue.From(null),SqlWriteValue.From(row.NativeQuantity)));
            var dependencies=new[]{
                new SqlWriteExpectation(Target("object_id"),SqlWriteValue.From(objectId)),
                new SqlWriteExpectation(Target("fixed"),SqlWriteValue.From(false)),
                new SqlWriteExpectation(Target("lines"),SqlWriteValue.From(original.Lines)),
                new SqlWriteExpectation(Target("line_digest"),SqlWriteValue.From(ShipmentLinesDigest(originals))),
                new SqlWriteExpectation(Target("header_digest"),SqlWriteValue.From(SqlWriteFingerprint.ComputeEvidence(w=>
                { foreach(var value in header)SqlWriteBinaryCodec.Scalar(w,value); }))),
                new SqlWriteExpectation(Target("selected_source_digest"),SqlWriteValue.From(witness.Digest()))
            };
            Intent=new SqlWriteIntent(operation,session,FixtureKind,changes,dependencies,protocolEpoch:cursor.ProtocolEpoch);
            SqlWriteScopeRequest Shared(SqlWriteEntity e,long id,SqlWriteScopeRole r)=>new(new(e,id,r),SqlWriteLockMode.Shared);
            var requests=new List<SqlWriteScopeRequest>{
                Shared(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.Membership),Shared(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.State),
                new(new(SqlWriteEntity.Shipment,original.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Shipment,original.Id,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)
            };
            foreach(var row in witness.Sources)
            {
                requests.Add(Shared(SqlWriteEntity.Contract,row.ContractId,SqlWriteScopeRole.Membership));
                requests.Add(Shared(SqlWriteEntity.Contract,row.ContractId,SqlWriteScopeRole.State));
                requests.Add(Shared(SqlWriteEntity.System,row.SystemId,SqlWriteScopeRole.Structure));
                requests.Add(Shared(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.State));
                requests.Add(Shared(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Structure));
                requests.Add(Shared(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Aggregate));
                if(row.ParentId is long parent)requests.Add(Shared(SqlWriteEntity.Position,parent,SqlWriteScopeRole.Structure));
            }
            scope=new SqlWriteScopePlan(requests);
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if(!ReferenceEquals(intent,Intent))throw new ArgumentException("Exact draft addition intent required.",nameof(intent));
        }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){RequireIntent(intent);return scope;}
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
            throw new InvalidOperationException("Draft addition requires terminal journal proof.");

        private ShipmentLineSnapshot[] ExpectedAddedLines(IReadOnlyList<long> ids)=>selected.Select((row,i)=>
            new ShipmentLineSnapshot(ids[i],row.Candidate.PositionId,BitConverter.DoubleToInt64Bits(row.NativeQuantity),string.Empty,
                row.Candidate.ContractId,row.Candidate.SystemId,witness.Sources[i].Kind)).ToArray();

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireIntent(intent);
            if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
                !SqlShipmentDraftAdditionRanges.RequiredAdaptersEnabled(conn,tx))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            var indexes=SqlShipmentDraftAdditionRanges.Require(conn,tx);
            var scopedSql=OwnedDraftRemovalSql(indexes.Draft,hold:true);
            var before=ReadWholeOwnedDraft(conn,tx,original.Id,objectId,originals,scopedSql);
            if(!before.Header.SequenceEqual(header) ||
                !witness.Matches(ReadDraftAdditionNativeWitness(conn,tx,objectId,positions,indexes.PositionMovements,hold:true)))
                throw new SqlWriteDependencyException(DraftAdditionMismatch);
            long[] ids;
            using(var batch=new SqlBatch(conn,tx))
            {
                var insertSql=DraftAdditionInsertSql(indexes.Draft.Lines);
                foreach(var row in selected)
                {
                    var insert=ShipmentTargetCommand(insertSql,original.Id,row.Candidate.PositionId);
                    insert.Parameters.Add(new SqlParameter("@qty",SqlDbType.Float){Value=row.NativeQuantity});
                    batch.BatchCommands.Add(insert);
                }
                using var reader=batch.ExecuteReader();
                ids=ReadCreatedDraftAdditions(reader,original.Id,selected,originals);
            }
            RecordOwnedDraftMembershipEdit(conn,tx,original.Id,objectId,$"Добавлено строк в черновик: {selected.Length}");
            // Encode generated IDs in numeric selected-position order, not
            // the lexicographic target-field ordering of canonical intents.
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                {GeneratedIdentity=SqlWriteGeneratedIds.Encode(intent,FixtureNonce,ids)};
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            var expected=ExpectedDraftAdditionGraph(before,objectId,ExpectedAddedLines(ids));
            using(var query=new SqlCommand(scopedSql,conn,tx))
            {
                query.Parameters.Add("@id",SqlDbType.BigInt).Value=original.Id;
                using var reader=query.ExecuteReader(CommandBehavior.SequentialAccess);
                RequireDraftAdditionTerminal(reader,expected);
            }
            // The after-journal proof retains every selected position and stock
            // entry, not merely an unchanged SUM or line-count.
            if(!witness.Matches(ReadDraftAdditionNativeWitness(conn,tx,objectId,positions,indexes.PositionMovements,hold:true)))
                throw new DBConcurrencyException(DraftAdditionMismatch);
            return receipt;
        }

        internal long[] ConfirmedLineIds(Guid ownerSession,SqlWriteExecutionResult result)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(ownerSession,Intent,result);
            var data=receipt.GeneratedIdentity??throw new InvalidDataException("Missing confirmed draft line IDs.");
            var ids=SqlWriteGeneratedIds.Decode(data,Intent,FixtureNonce,selected.Length);
            var prior=originals.Select(row=>row.LineId).ToHashSet();
            if(ids.Any(prior.Contains))throw new InvalidDataException("Generated draft line already existed.");
            return ids;
        }

        internal SqlWriteExecutionResult BindConfirmedGeneratedIdentity(Guid ownerSession,SqlWriteExecutionResult result,byte[] payload)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(ownerSession,Intent,result);
            if(receipt.GeneratedIdentity is { } existing && !existing.AsSpan().SequenceEqual(payload))
                throw new InvalidDataException("Confirmed draft line IDs changed.");
            var hydrated=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(Intent,receipt.Changes){GeneratedIdentity=payload.ToArray()},result.AlreadyRecorded);
            _=ConfirmedLineIds(ownerSession,hydrated);
            return hydrated;
        }

        internal Task<SqlWriteExecutionResult> HydrateConfirmedAsync(string connection,Guid ownerSession,SqlWriteExecutionResult result,
            CancellationToken token=default)
        {
            var receipt=SqlWriteReceipt.RequireConfirmed(ownerSession,Intent,result);
            if(receipt.GeneratedIdentity is not null)
            { _=ConfirmedLineIds(ownerSession,result);return Task.FromResult(result); }
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection,FixtureNonce,(conn,tx,ct)=>
            {
                var payload=SqlWriteGeneratedIds.ReadRequiredPayload(conn,tx,new(Intent),SqlWriteGeneratedIds.PayloadBytes(selected.Length),ct)
                    ??throw new InvalidDataException("Missing confirmed draft line IDs in journal.");
                return BindConfirmedGeneratedIdentity(ownerSession,result,payload);
            },token);
        }

        internal bool MatchesReadback(IReadOnlyList<ShipmentInfo> shipments,IReadOnlyList<SqlServerShipmentPrintData.NativeLine>? lines,
            Guid ownerSession,SqlWriteExecutionResult result)
        {
            var ids=ConfirmedLineIds(ownerSession,result);
            if(lines is null || shipments.SingleOrDefault(row=>row.Id==original.Id) is not { } after ||
                after!=(original with{Lines=original.Lines+selected.Length}))return false;
            try{return CaptureDisplayedShipmentLines(after,lines).SequenceEqual(originals.Concat(ExpectedAddedLines(ids)).OrderBy(row=>row.LineId));}
            catch(SqlWriteDependencyException){return false;}
        }
    }
}
