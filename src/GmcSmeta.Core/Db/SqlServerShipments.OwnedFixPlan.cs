using System.Buffers.Binary;
using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerShipments
{
    // Bounded proposal only. The normal checkbox remains disabled until a
    // generated Fix writer AND its exact receipt-bound Unfix are registered,
    // reconciled and accepted together. No legacy revision fallback.
    internal const int MaxOwnedDraftFixLines=MaxOwnedDraftAdditionSelection;
    internal const string DraftFixKind="fixture32_shipment_fix";
    private const string DraftFixMismatch="Не подтверждён точный состав, склад или владелец выдачи. Обновите ведомость.";
    internal sealed record DraftFixLine(ShipmentLineSnapshot Line,IssuableRow Candidate,decimal Quantity);

    internal static DraftFixLine[] SelectOwnedDraftFixLines(ShipmentInfo displayed,
        IReadOnlyList<ShipmentLineSnapshot> originals,IReadOnlyList<RowWriteEvidence> evidence)
    {
        if(displayed.Fixed || displayed.Id<=0 || displayed.Lines is <=0 or >MaxOwnedDraftFixLines ||
            evidence.Count!=displayed.Lines)
            throw new SqlWriteDependencyException(DraftFixMismatch);
        var lines=ValidateShipmentLineSnapshot(displayed,originals);
        var byPosition=new Dictionary<long,RowWriteEvidence>();
        foreach(var row in evidence)
            if(!byPosition.TryAdd(row.Candidate.PositionId,row))throw new SqlWriteDependencyException(DraftFixMismatch);
        var selected=new List<DraftFixLine>(lines.Length);
        foreach(var line in lines.OrderBy(row=>row.PositionId))
        {
            if(!byPosition.TryGetValue(line.PositionId,out var row) || row.Line is not {} recorded ||
                line.Kind is not ("main" or "dop") || recorded.ShipmentId!=displayed.Id ||
                recorded.LineId!=line.LineId || recorded.PositionId!=line.PositionId ||
                recorded.ContractId!=line.ContractId || row.Candidate.ContractId!=line.ContractId ||
                row.Candidate.SystemId!=line.SystemId || row.Candidate.IsSub ||
                string.IsNullOrEmpty(row.Candidate.Name) || EstimateStatistics.IsWorkName(row.Candidate.Name) ||
                recorded.Qty<=0m)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            if(recorded.Issued!=0m || row.Candidate.Issued!=0m)
                throw new SqlWriteDependencyException("В S-01 проведение пока доступно только без предыдущей выдачи позиции.");
            var native=BitConverter.Int64BitsToDouble(line.QtyBits);
            if(!double.IsFinite(native) || native<=0 || native>1_000_000_000d)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            var quantity=Money.FromDouble(native);
            // Old Fix uses decimal->FLOAT for movement.qty. Historical FLOAT
            // tails that cannot round-trip are excluded, not silently normalized:
            // the existing fixed-header writer needs precisely equal line/move bits.
            if(quantity<=Eps || !ShipmentQuantityPolicy.IsValidEdit(quantity) ||
                BitConverter.DoubleToInt64Bits((double)quantity)!=line.QtyBits ||
                recorded.Qty!=quantity)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            if(row.Candidate.Received<=0m || quantity>ShipmentQuantityPolicy.FromAvailableStock(row.Candidate.Received,
                ShipmentQuantityPolicy.Remaining(row.Candidate.Qty,row.Candidate.Issued)))
                throw new SqlWriteDependencyException("Выдача сверх складского или сметного остатка пока не допущена в S-01.");
            selected.Add(new(line,row.Candidate,quantity));
        }
        return selected.ToArray();
    }

    private static readonly IReadOnlyList<(string Table,string Key)> DraftFixOwnerRanges=Array.AsReadOnly(
        new (string,string)[]{("contracts","stage_of"),("positions","stage_src"),("positions","parent_id"),
            ("act_lines","position_id"),("acts","contract_id")});
    private static readonly string DraftFixOwnerRangeProof=SqlCatalogFillWorkRanges.BuildLeadingRangeProof(DraftFixOwnerRanges);
    internal sealed record DraftFixIndexes(SqlShipmentDraftAdditionRanges.Indexes Common,
        IReadOnlyDictionary<int,string> OwnerRanges);

    private static DraftFixIndexes RequireDraftFixIndexes(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        var common=SqlShipmentDraftAdditionRanges.Require(conn,tx,token);
        var ranges=SqlCatalogFillWorkRanges.IndexNames(conn,tx,DraftFixOwnerRangeProof,token);
        var missing=Enumerable.Range(1,DraftFixOwnerRanges.Count).Where(slot=>!ranges.ContainsKey(slot))
            .Select(slot=>DraftFixOwnerRanges[slot-1]).Select(field=>$"dbo.{field.Table}({field.Key})").ToArray();
        if(missing.Length!=0)
            throw new SqlWriteDependencyException("Нет проверенных диапазонов выдачи: "+string.Join(", ",missing));
        return new(common,ranges);
    }

    internal static string DraftFixOwnerSql(DraftFixIndexes indexes,int count,bool hold)
    {
        if(count is <=0 or >MaxOwnedDraftFixLines)throw new ArgumentOutOfRangeException(nameof(count));
        var pk=hold?" WITH (HOLDLOCK,ROWLOCK,FORCESEEK)":" WITH (FORCESEEK)";
        string Seek(int slot)=>SqlCatalogFillWorkRanges.Seek(indexes.OwnerRanges[slot],DraftFixOwnerRanges[slot-1].Key,hold);
        var wanted=string.Join(",",Enumerable.Range(0,count).Select(i=>$"(@p{i})"));
        // Unbound ordinary MAIN/DOP only, no signed/legal owner, stage/source
        // or reverse copy/child/act history. Retain the five absence ranges
        // during a future writer transaction; no broad contract/position scan.
        return $"""
            SELECT p.id
            FROM (VALUES {wanted}) wanted(id)
            INNER LOOP JOIN dbo.positions p{pk} ON p.id=wanted.id
            INNER LOOP JOIN dbo.systems sy{pk} ON sy.id=p.system_id
            INNER LOOP JOIN dbo.contracts c{pk} ON c.id=sy.contract_id
            INNER LOOP JOIN dbo.objects o{pk} ON o.id=c.object_id
            WHERE c.object_id=@obj AND ISNULL(o.archived,0)=0
                AND CONVERT(varbinary(128),c.kind) IN(CONVERT(varbinary(128),N'main'),CONVERT(varbinary(128),N'dop'))
                AND {DraftQuantityOrdinaryPositionSql} AND c.agreement_id IS NULL AND c.locked=0
                AND NOT EXISTS(SELECT 1 FROM dbo.contracts x {Seek(1)} WHERE x.stage_of=c.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.positions x {Seek(2)} WHERE x.stage_src=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.positions x {Seek(3)} WHERE x.parent_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.act_lines x {Seek(4)} WHERE x.position_id=p.id)
                AND NOT EXISTS(SELECT 1 FROM dbo.acts x {Seek(5)} WHERE x.contract_id=c.id AND (x.signed<>0 OR x.signed IS NULL))
            ORDER BY p.id OPTION(FORCE ORDER,LOOP JOIN);
            """;
    }

    private static void RequireDraftFixOwners(SqlConnection conn,SqlTransaction tx,long objectId,
        IReadOnlyList<long> positions,DraftFixIndexes indexes,bool hold,CancellationToken token=default)
    {
        using var cmd=new SqlCommand(DraftFixOwnerSql(indexes,positions.Count,hold),conn,tx);
        cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=objectId;
        AddPositionParameters(cmd,positions);
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        foreach(var id in positions)
            if(reader.FieldCount!=1 || !reader.Read() || SqlInteger.ReadInt64(reader,0)!=id)
                throw new SqlWriteDependencyException(DraftFixMismatch);
        if(reader.Read()||reader.NextResult())throw new SqlWriteDependencyException(DraftFixMismatch);
    }

    // Proposed read-only click preflight. Existing IssuableRows and legacy
    // writer's remaining check supply arithmetic; the full raw ledger is only
    // evidence, not a second calculation. A future adapter must re-read these
    // exact locked ranges and compare the captured plan before the first DML.
    internal static Task<OwnedDraftFixPlan> PrepareOwnedDraftFixPlanAsync(string connection,string nonce,
        long objectId,SqlWriteFeedCursor displayed,ShipmentInfo shipment,
        IReadOnlyList<SqlServerShipmentPrintData.NativeLine> displayedLines,IReadOnlyList<RowWriteEvidence> evidence,string objectName,
        CancellationToken token=default)
    {
        if(objectId<=0 || displayed.IsPartial)throw new SqlWriteDependencyException(DraftFixMismatch);
        var originals=CaptureDisplayedShipmentLines(shipment,displayedLines);
        var selected=SelectOwnedDraftFixLines(shipment,originals,evidence);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed,null,null);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                !SqlShipmentFixAdmission.Enabled(conn,tx) ||
                !SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx) ||
                ReadActiveObjectName(conn,tx,objectId,locked:false)!=objectName ||
                ShipmentsOf(conn,objectId,shipment.Id,ct,tx).SingleOrDefault()!=shipment)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            return CaptureOwnedDraftFixPlan(conn,tx,ct,objectId,checkpoint.Cursor,shipment,originals,selected,objectName);
        },token);
    }

    private static OwnedDraftFixPlan CaptureOwnedDraftFixPlan(SqlConnection conn,SqlTransaction tx,CancellationToken ct,
        long objectId,SqlWriteFeedCursor cursor,ShipmentInfo shipment,IReadOnlyList<ShipmentLineSnapshot> originals,
        IReadOnlyList<DraftFixLine> selected,string objectName)
    {
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        if(cursor.IsPartial || !SqlShipmentFixAdmission.Enabled(conn,tx) ||
            !SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx) ||
            ReadActiveObjectName(conn,tx,objectId,locked:false)!=objectName)
            throw new SqlWriteDependencyException(DraftFixMismatch);
        RequireDraftFixNativeShape(conn,tx);
        var indexes=RequireDraftFixIndexes(conn,tx,ct);
        var positions=selected.Select(row=>row.Line.PositionId).ToArray();
        var before=ReadWholeOwnedDraft(conn,tx,shipment.Id,objectId,originals,
            OwnedDraftRemovalSql(indexes.Common.Draft,hold:false));
        RequireDraftFixOwners(conn,tx,objectId,positions,indexes,hold:false,ct);
        // Revalidate the exact addressed displayed stock against the existing
        // authoritative SQL projection, then bind the complete native ledger.
        // No new stock arithmetic or object-wide recomputation is introduced.
        if(!IssuableRows(conn,objectId,positions,ct,tx).OrderBy(row=>row.PositionId)
            .SequenceEqual(selected.Select(row=>row.Candidate)))
            throw new SqlWriteDependencyException(DraftFixMismatch);
        var available=ReadIssuableEvidence(conn,tx,objectId,positions,includeQuantities:true);
        if(selected.Any(row=>!available.TryGetValue(row.Line.PositionId,out var item) || item.Issued!=0m ||
            ShipmentQuantityPolicy.ExceedsRemaining(ShipmentQuantityPolicy.Remaining(item.Qty,item.Issued),row.Quantity)))
            throw new SqlWriteDependencyException(DraftFixMismatch);
        var stock=ReadDraftAdditionNativeWitness(conn,tx,objectId,positions,indexes.Common.PositionMovements,
            hold:false,ct,fullLedger:true);
        return new OwnedDraftFixPlan(objectId,shipment,selected,before,stock,cursor);
    }

    internal sealed record DraftFixOffer(OwnedDraftFixPlan Plan,string ObjectName);
    // Called only for a bounded selected draft from the existing shipment
    // worker's own Snapshot. The UI can keep this exact ready plan; the
    // writer revalidates it under its native ranges after a real confirmation.
    internal static DraftFixOffer ReadOwnedDraftFixOffer(SqlConnection conn,SqlTransaction tx,CancellationToken token,
        long objectId,SqlWriteFeedCursor cursor,ShipmentInfo shipment,IReadOnlyList<SqlServerShipmentPrintData.NativeLine> lines,
        IReadOnlyList<RowWriteEvidence> evidence)
    {
        var originals=CaptureDisplayedShipmentLines(shipment,lines);
        var selected=SelectOwnedDraftFixLines(shipment,originals,evidence);
        var name=ReadActiveObjectName(conn,tx,objectId,locked:false)??throw new SqlWriteDependencyException(DraftFixMismatch);
        return new(CaptureOwnedDraftFixPlan(conn,tx,token,objectId,cursor,shipment,originals,selected,name),name);
    }

    internal sealed record FixAuditNative(long Id,DateTime Time,string Actor,string Action,long ShipmentId,long ObjectId,string Details);
    internal sealed record FixGeneratedProof(IReadOnlyList<long> MovementIds,long AuditId,string NativeDigest);

    // Not a write adapter. A future Fix must obtain native IDs/timestamps via
    // OUTPUT (including audit), record this proof in the existing generated
    // identity slot, and re-read exact graph+stock+owner after the journal.
    internal sealed partial class OwnedDraftFixPlan
    {
        private readonly long objectId;
        private readonly ShipmentInfo original;
        private readonly DraftFixLine[] selected;
        private readonly ShipmentRemovalWitness before;
        private readonly DraftAdditionNativeWitness stock;
        internal SqlWriteFeedCursor Cursor{get;}
        internal OwnedDraftFixPlan(long objectId,ShipmentInfo original,IReadOnlyList<DraftFixLine> selected,
            ShipmentRemovalWitness before,DraftAdditionNativeWitness stock,SqlWriteFeedCursor cursor)
        {
            if(objectId<=0 || cursor.IsPartial || original.Fixed || original.Lines is <=0 or >MaxOwnedDraftFixLines ||
                selected.Count!=original.Lines || !selected.Select(x=>x.Line.PositionId).SequenceEqual(
                    selected.Select(x=>x.Line.PositionId).Distinct().Order()) ||
                before.Header.Length!=ShipmentHeaderCount || !before.Header[0].MatchesNative(objectId) ||
                !before.Header[1].MatchesNative(false) || before.Header[2].Value is not null ||
                before.Header[3].Value is not (null or "") || before.Header[4].Value is not string ||
                before.Header[5].Value is not DateTime || before.Movements.Count!=0 ||
                before.RemovedLineIds.Count!=0 || before.RemovedMovementIds.Count!=0 ||
                before.Lines.Count!=selected.Count || stock.Ledger.Length>MaxDraftAdditionLedgerRows-selected.Count)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            if(selected.Any(row=>row.Quantity<=Eps || !ShipmentQuantityPolicy.IsValidEdit(row.Quantity) ||
                row.Line.Kind is not ("main" or "dop") || row.Line.LineId<=0 ||
                BitConverter.DoubleToInt64Bits((double)row.Quantity)!=row.Line.QtyBits ||
                row.Candidate.PositionId!=row.Line.PositionId || row.Candidate.ContractId!=row.Line.ContractId ||
                row.Candidate.SystemId!=row.Line.SystemId || row.Candidate.IsSub || row.Candidate.Issued!=0m ||
                row.Candidate.Received<=0m || string.IsNullOrEmpty(row.Candidate.Name)||EstimateStatistics.IsWorkName(row.Candidate.Name) ||
                row.Quantity>ShipmentQuantityPolicy.FromAvailableStock(row.Candidate.Received,
                    ShipmentQuantityPolicy.Remaining(row.Candidate.Qty,row.Candidate.Issued))) ||
                selected.Select(row=>row.Line.LineId).Distinct().Count()!=selected.Count ||
                !before.Header[4].MatchesNative(original.Number) || !before.Header[5].MatchesNative(original.Date) ||
                !string.Equals((string?)before.Header[6].Value??"",original.Recipient,StringComparison.Ordinal) ||
                !string.Equals((string?)before.Header[7].Value??"",original.IssuedBy,StringComparison.Ordinal) ||
                !string.Equals((string?)before.Header[8].Value??"",original.Note,StringComparison.Ordinal))
                throw new SqlWriteDependencyException(DraftFixMismatch);
            var expected=selected.OrderBy(row=>row.Line.LineId).Select(row=>new object?[]{
                row.Line.PositionId,row.Line.LineId,BitConverter.Int64BitsToDouble(row.Line.QtyBits),row.Line.Note,
                row.Line.SystemId,row.Line.ContractId,objectId,row.Line.Kind}.Select(SqlWriteValue.From).ToArray()).ToArray();
            if(!before.Lines.Zip(expected).All(pair=>pair.First.SequenceEqual(pair.Second)) ||
                !stock.Sources.Select(row=>row.PositionId).SequenceEqual(selected.Select(x=>x.Line.PositionId)) ||
                !stock.Sources.Zip(selected).All(pair=>pair.First.ParentId is null &&
                    pair.First.ContractId==pair.Second.Line.ContractId && pair.First.SystemId==pair.Second.Line.SystemId &&
                    pair.First.Kind==pair.Second.Line.Kind) ||
                stock.Ledger.Any(row=>row.Length!=10 || row[2].Value is not ("in" or "back_supplier") ||
                    row[3].Value is not null || row[4].Value is not double quantity || quantity<=0 ||
                    row[5].Value is not DateTime || row[9].Value is not DateTime))
                throw new SqlWriteDependencyException(DraftFixMismatch);
            this.objectId=objectId;this.original=original;this.selected=selected.ToArray();
            this.before=FreezeFixedHeaderWitness(before);this.stock=stock.Freeze();Cursor=cursor;
        }

        internal bool MatchesBefore(ShipmentRemovalWitness draft,DraftAdditionNativeWitness ledger)=>
            FixedHeaderWitnessDigest(before)==FixedHeaderWitnessDigest(draft)&&
            draft.RemovedLineIds.Count==0&&draft.RemovedMovementIds.Count==0&&stock.Matches(ledger);

        // Shared locked recheck for a future writer, prior to any DML.
        // Object-name audit evidence must equal the submitted intent; a
        // fresh stock SUM is unnecessary when the full source/ledger match.
        internal DraftFixIndexes RequireLockedBefore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,
            string actor,string objectName)
        {
            if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
                intent.RequestFingerprint!=CreateIntent(intent.OperationId,intent.ClientSessionId,actor,objectName).RequestFingerprint ||
                !SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx))
                throw new SqlWriteDependencyException(DraftFixMismatch);
            var positions=selected.Select(row=>row.Line.PositionId).ToArray();
            var lines=selected.Select(row=>row.Line).OrderBy(row=>row.LineId).ToArray();
            var indexes=RequireDraftFixIndexes(conn,tx);
            var draft=ReadWholeOwnedDraft(conn,tx,original.Id,objectId,lines,OwnedDraftRemovalSql(indexes.Common.Draft,hold:true));
            RequireDraftFixOwners(conn,tx,objectId,positions,indexes,hold:true);
            if(ReadActiveObjectName(conn,tx,objectId,locked:false)!=objectName ||
                !MatchesBefore(draft,ReadDraftAdditionNativeWitness(conn,tx,objectId,positions,
                    indexes.Common.PositionMovements,hold:true,fullLedger:true)))
                throw new SqlWriteDependencyException(DraftFixMismatch);
            return indexes;
        }

        internal string BasisDigest=>SqlWriteFingerprint.ComputeEvidence(writer=>
        {writer.Write(FixedHeaderWitnessDigest(before));writer.Write(stock.Digest());});

        // Exact candidate intent, still unregistered. Its dependencies include
        // the immutable preflight, author and audit text's object name, not a
        // global document revision. The eventual writer must resolve all these
        // facts inside one transaction and only publish after ACK/reconcile.
        internal SqlWriteIntent CreateIntent(Guid operation,Guid session,string actor,string objectName)
        {
            if(string.IsNullOrEmpty(actor)||actor.Length>255||string.IsNullOrEmpty(objectName))
                throw new SqlWriteDependencyException(DraftFixMismatch);
            SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Shipment,original.Id,field);
            return new SqlWriteIntent(operation,session,DraftFixKind,
                [new(Target("fixed"),SqlWriteValue.From(false),SqlWriteValue.From(true))],
                [new(Target("object_id"),SqlWriteValue.From(objectId)),
                 new(Target("lines"),SqlWriteValue.From(selected.Length)),
                 new(Target("fix_basis_digest"),SqlWriteValue.From(BasisDigest)),
                 new(Target("fix_actor"),SqlWriteValue.From(actor)),
                 new(Target("fix_object_name"),SqlWriteValue.From(objectName))],protocolEpoch:Cursor.ProtocolEpoch);
        }

        internal SqlWriteScopePlan CreateScope()
        {
            SqlWriteScopeRequest Scope(SqlWriteEntity entity,long id,SqlWriteScopeRole role,SqlWriteLockMode mode=SqlWriteLockMode.Shared)
                =>new(new(entity,id,role),mode);
            var requests=new List<SqlWriteScopeRequest>{
                Scope(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.State),
                Scope(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.Membership),
                Scope(SqlWriteEntity.Shipment,original.Id,SqlWriteScopeRole.State,SqlWriteLockMode.Exclusive),
                Scope(SqlWriteEntity.Shipment,original.Id,SqlWriteScopeRole.Aggregate,SqlWriteLockMode.Exclusive)
            };
            foreach(var row in selected)
            {
                requests.Add(Scope(SqlWriteEntity.Contract,row.Line.ContractId,SqlWriteScopeRole.State));
                requests.Add(Scope(SqlWriteEntity.Contract,row.Line.ContractId,SqlWriteScopeRole.Membership));
                requests.Add(Scope(SqlWriteEntity.System,row.Line.SystemId,SqlWriteScopeRole.Structure));
                requests.Add(Scope(SqlWriteEntity.Position,row.Line.PositionId,SqlWriteScopeRole.State));
                requests.Add(Scope(SqlWriteEntity.Position,row.Line.PositionId,SqlWriteScopeRole.Structure));
                requests.Add(Scope(SqlWriteEntity.Position,row.Line.PositionId,SqlWriteScopeRole.Aggregate,SqlWriteLockMode.Exclusive));
            }
            return new SqlWriteScopePlan(requests);
        }

        // Authoritative SQL OUTPUT timestamp and movement IDs are supplied by
        // a future writer, never inferred from maximum IDs or wall-clock time.
        internal FixGeneratedProof RequireFixedProof(ShipmentRemovalWitness fixedGraph,DraftAdditionNativeWitness after,
            string actor,string objectName,DateTime fixedAt,IReadOnlyList<long> outputIds,FixAuditNative audit)
        {
            if(outputIds.Count!=selected.Length || outputIds.Any(id=>id<=0) || outputIds.Distinct().Count()!=outputIds.Count ||
                stock.Ledger.Any(row=>outputIds.Any(id=>row[1].MatchesNative(id))) ||
                string.IsNullOrEmpty(actor) || actor.Length>255 || fixedAt.Kind!=DateTimeKind.Unspecified ||
                audit.Id<=0 || audit.Actor!=actor || audit.Action!="fix" || audit.ShipmentId!=original.Id ||
                audit.ObjectId!=objectId || audit.Time.Kind!=DateTimeKind.Unspecified ||
                audit.Details!=$"{objectName}: {TitleOf((string)before.Header[4].Value!)}, строк {selected.Length}")
                throw new DBConcurrencyException(DraftFixMismatch);
            var expected=FreezeFixedHeaderWitness(before);
            expected.Header[1]=SqlWriteValue.From(true);
            expected.Header[2]=SqlWriteValue.From(fixedAt);
            expected.Header[3]=SqlWriteValue.From(actor);
            var fixedInfo=original with{Fixed=true};
            RequireFixedHeaderWitnessShape(fixedGraph,objectId,fixedInfo);
            if(!expected.Header.SequenceEqual(fixedGraph.Header) ||
                !expected.Lines.Zip(fixedGraph.Lines).All(pair=>pair.First.SequenceEqual(pair.Second)))
                throw new DBConcurrencyException(DraftFixMismatch);

            var byPosition=fixedGraph.Movements.ToDictionary(row=>SqlInteger.RequireInt64(row[0].Value));
            var newLedger=new List<SqlWriteValue[]>(selected.Length);
            for(var i=0;i<selected.Length;i++)
            {
                var line=selected[i].Line;
                if(!byPosition.TryGetValue(line.PositionId,out var movement) ||
                    !movement[1].MatchesNative(outputIds[i]) || !movement[2].MatchesNative("out") ||
                    !movement[3].MatchesNative((double)selected[i].Quantity) ||
                    !movement[4].Equals(before.Header[5]) ||
                    !movement[5].MatchesNative(TitleOf((string)before.Header[4].Value!)) ||
                    !movement[6].MatchesNative((string?)before.Header[6].Value??"") ||
                    !movement[7].MatchesNative(actor) || movement[8].Value is not DateTime)
                    throw new DBConcurrencyException(DraftFixMismatch);
                newLedger.Add([movement[0],movement[1],movement[2],SqlWriteValue.From(original.Id),
                    movement[3],movement[4],movement[5],movement[6],movement[7],movement[8]]);
            }
            var expectedLedger=stock.Ledger.Concat(newLedger)
                .OrderBy(row=>SqlInteger.RequireInt64(row[0].Value)).ThenBy(row=>SqlInteger.RequireInt64(row[1].Value)).ToArray();
            if(!new DraftAdditionNativeWitness(stock.Sources,expectedLedger).Matches(after))
                throw new DBConcurrencyException(DraftFixMismatch);
            var digest=SqlWriteFingerprint.ComputeEvidence(writer=>
            {
                writer.Write(FixedHeaderWitnessDigest(fixedGraph));writer.Write(after.Digest());
                writer.Write(audit.Id);SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(audit.Time));
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(audit.Actor));writer.Write(audit.Action);
                writer.Write(audit.ShipmentId);writer.Write(audit.ObjectId);
                SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(audit.Details));
            });
            return new(Array.AsReadOnly(outputIds.ToArray()),audit.Id,digest);
        }

        // Same immutable generated slot format as FirstReceipt: exact movement
        // IDs bound to owner/operation/epoch/request, then audit ID and native digest.
        internal static int ProofBytes(int count)=>SqlWriteGeneratedIds.PayloadBytes(count)+sizeof(long)+32;
        internal static byte[] EncodeProof(SqlWriteIntent intent,string nonce,FixGeneratedProof proof)
        {
            var ids=SqlWriteGeneratedIds.Encode(intent,nonce,proof.MovementIds);
            var digest=Convert.FromHexString(proof.NativeDigest);
            if(proof.AuditId<=0 || proof.MovementIds.Count>MaxOwnedDraftFixLines || digest.Length!=32)
                throw new InvalidDataException(DraftFixMismatch);
            var payload=new byte[ProofBytes(proof.MovementIds.Count)];
            ids.CopyTo(payload,0);BinaryPrimitives.WriteInt64LittleEndian(payload.AsSpan(ids.Length),proof.AuditId);
            digest.CopyTo(payload,ids.Length+sizeof(long));
            return payload;
        }

        internal static FixGeneratedProof DecodeProof(byte[] payload,SqlWriteIntent intent,string nonce,int count)
        {
            if(count is <=0 or >MaxOwnedDraftFixLines || payload.Length!=ProofBytes(count))
                throw new InvalidDataException(DraftFixMismatch);
            var bytes=SqlWriteGeneratedIds.PayloadBytes(count);
            var ids=SqlWriteGeneratedIds.Decode(payload[..bytes],intent,nonce,count);
            var audit=BinaryPrimitives.ReadInt64LittleEndian(payload.AsSpan(bytes));
            if(audit<=0)throw new InvalidDataException(DraftFixMismatch);
            return new(Array.AsReadOnly(ids),audit,Convert.ToHexString(payload[^32..]));
        }

        // Only a positively confirmed own receipt can authorize building the
        // Unfix exact delete plan. Native header, movement IDs/metadata and
        // all stock entries including other incoming receipts must still match.
        internal ShipmentRemovalWitness RequireOwnUnfixPlan(SqlWriteIntent fixIntent,string nonce,Guid session,
            SqlWriteExecutionResult result,byte[] protectedPayload,ShipmentRemovalWitness fixedGraph,
            DraftAdditionNativeWitness after,string actor,string objectName,DateTime fixedAt,FixAuditNative audit)
        {
            if(fixIntent.RequestFingerprint!=CreateIntent(fixIntent.OperationId,session,actor,objectName).RequestFingerprint)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            var receipt=SqlWriteReceipt.RequireConfirmed(session,fixIntent,result);
            if(receipt.GeneratedIdentity is {} existing && !existing.AsSpan().SequenceEqual(protectedPayload))
                throw new InvalidDataException(DraftFixMismatch);
            var proof=DecodeProof(protectedPayload,fixIntent,nonce,selected.Length);
            var current=RequireFixedProof(fixedGraph,after,actor,objectName,fixedAt,proof.MovementIds,audit);
            if(proof.NativeDigest!=current.NativeDigest || proof.AuditId!=current.AuditId)
                throw new SqlWriteDependencyException(DraftFixMismatch);
            var expected=FreezeFixedHeaderWitness(before);
            // Match historical Unfix. Even an old NULL fixed_by becomes "".
            expected.Header[3]=SqlWriteValue.From("");
            return expected with{RemovedMovementIds=proof.MovementIds.Order().ToArray()};
        }

        // The existing RequireShipmentRemovalTerminal checks exact surviving
        // header/lines and GLOBAL absence of the removed movement IDs. This
        // second comparison proves the prior full stock ledger was restored.
        internal bool MatchesUnfixedStock(DraftAdditionNativeWitness ledger)=>stock.Matches(ledger);
    }
}
