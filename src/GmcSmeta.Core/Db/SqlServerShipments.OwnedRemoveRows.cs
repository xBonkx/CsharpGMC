using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerShipments
{
    internal const int MaxOwnedDraftRemovalSelection = 64;
    internal const int MaxOwnedDraftRemovalLines = MaxIncrementalRows;

    // The full exact membership is one bounded draft, not all the positions
    // of its object. Existing terminal reader checks native survivor values,
    // the unchanged header, no movements and global absence of removed IDs.
    internal static string OwnedDraftRemovalSql(SqlShipmentDraftRemovalRanges.Indexes indexes, bool hold) =>
        OwnedShipmentWitnessSql(indexes, hold, 1);

    private static string OwnedShipmentWitnessSql(SqlShipmentDraftRemovalRanges.Indexes indexes, bool hold, int movementLimit,
        bool oneQuantity = false)
    {
        var pk = hold ? " WITH (HOLDLOCK,ROWLOCK,FORCESEEK)" : " WITH (FORCESEEK)";
        var line = SqlCatalogFillWorkRanges.Seek(indexes.Lines, oneQuantity ? "position_id" : "shipment_id", hold);
        var movement = SqlCatalogFillWorkRanges.Seek(indexes.Movements, "shipment_id", hold);
        return ShipmentRemovalSql
            .Replace("FROM dbo.shipments sh JOIN dbo.objects o ON", "FROM dbo.shipments sh" + pk + " JOIN dbo.objects o" + pk + " ON", StringComparison.Ordinal)
            .Replace("SELECT sl.position_id,", FormattableString.Invariant($"SELECT TOP({(oneQuantity ? 2 : MaxOwnedDraftRemovalLines+1)}) sl.position_id,"), StringComparison.Ordinal)
            .Replace("FROM dbo.shipment_lines sl", "FROM dbo.shipment_lines sl " + line, StringComparison.Ordinal)
            .Replace("JOIN dbo.positions p ON", "JOIN dbo.positions p" + pk + " ON", StringComparison.Ordinal)
            .Replace("JOIN dbo.systems sy ON", "JOIN dbo.systems sy" + pk + " ON", StringComparison.Ordinal)
            .Replace("JOIN dbo.contracts c ON", "JOIN dbo.contracts c" + pk + " ON", StringComparison.Ordinal)
            .Replace("WHERE sl.shipment_id=@id ORDER BY sl.id;", "WHERE sl.shipment_id=@id" + (oneQuantity
                ? " AND sl.position_id=@pid AND " + DraftQuantityOrdinaryPositionSql
                : "") + " ORDER BY sl.id OPTION(FORCE ORDER,LOOP JOIN);", StringComparison.Ordinal)
            .Replace("SELECT m.position_id,", FormattableString.Invariant($"SELECT TOP({movementLimit}) m.position_id,"), StringComparison.Ordinal)
            .Replace("FROM dbo.movements m WHERE", "FROM dbo.movements m " + movement + " WHERE", StringComparison.Ordinal);
    }

    internal static ShipmentLineSnapshot[] SelectOwnedDraftRemovalLines(ShipmentInfo displayed,
        IReadOnlyList<ShipmentLineSnapshot> originals, IReadOnlyList<long> positionIds)
    {
        if (displayed.Fixed || displayed.Lines is <= 0 or > MaxOwnedDraftRemovalLines ||
            positionIds.Count is <= 0 or > MaxOwnedDraftRemovalSelection ||
            positionIds.Any(id => id <= 0) || positionIds.Distinct().Count() != positionIds.Count)
            throw new SqlWriteDependencyException("Выберите от 1 до 64 строк непроведённой ведомости до 256 строк.");
        var ordered = ValidateShipmentLineSnapshot(displayed, originals);
        var selected = positionIds.ToHashSet();
        var rows = ordered.Where(line => selected.Contains(line.PositionId)).ToArray();
        if (rows.Length != positionIds.Count || rows.Any(row => row.Kind is not ("main" or "dop")))
            throw new SqlWriteDependencyException("Не подтверждены выбранные позиции договора или ДС в этой ведомости.");
        return rows;
    }

    internal static Task<OwnedShipmentRemoveRows> PrepareOwnedShipmentRemoveRowsAsync(string connection, string nonce,
        long objectId, SqlWriteFeedCursor displayed, ShipmentInfo shipment,
        IReadOnlyList<SqlServerShipmentPrintData.NativeLine> displayedLines, IReadOnlyList<long> positionIds,
        Guid operation, Guid session, CancellationToken token = default)
    {
        if (objectId<=0 || shipment.Id<=0 || displayed.IsPartial)
            throw new SqlWriteDependencyException("Нет полного исходного снимка ведомости S-01.");
        var positions=positionIds.ToArray();
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed,null,null);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentRemoveRows.FixtureKind) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentHeader.FixtureKind) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentDelete.FixtureKind))
                throw new SqlWriteDependencyException("Изменение состава черновика не включено.");
            var native=CaptureDisplayedShipmentLines(shipment, displayedLines);
            _=SelectOwnedDraftRemovalLines(shipment, native, positions);
            var current=ShipmentsOf(conn,objectId,shipment.Id,ct,tx).SingleOrDefault();
            if(current!=shipment)
                throw new SqlWriteDependencyException("Ведомость изменилась. Обновите выдачу.");
            var indexes=SqlShipmentDraftRemovalRanges.Require(conn,tx,ct);
            var witness=ReadShipmentRemovalWitness(conn,tx,shipment.Id,objectId,false,positions.ToHashSet(),
                native,OwnedDraftRemovalSql(indexes,hold:false));
            return new OwnedShipmentRemoveRows(nonce,checkpoint.Cursor,objectId,shipment,native,positions,
                witness.Header,operation,session);
        },token);
    }

    private static void RecordOwnedDraftMembershipEdit(SqlConnection conn,SqlTransaction tx,long shipmentId,long objectId,string details)
    {
        using(var log=new SqlCommand("""
            INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,object_id)
            VALUES (SYSDATETIME(),@user,N'shipment',@id,N'edit',@details,@obj);
            """,conn,tx))
        {
            log.Parameters.Add("@user",SqlDbType.NVarChar,255).Value=ChangeLog.CurrentUser;
            log.Parameters.Add("@id",SqlDbType.BigInt).Value=shipmentId;
            log.Parameters.Add("@details",SqlDbType.NVarChar,128).Value=details;
            log.Parameters.Add("@obj",SqlDbType.BigInt).Value=objectId;
            if(SqlDmlCount.Execute(log)!=1)throw new DBConcurrencyException("Журнал ведомости не подтверждён.");
        }
    }

    internal sealed class OwnedShipmentRemoveRows : ISqlWriteAdapter
    {
        internal const string FixtureKind="fixture32_shipment_remove_rows";
        internal string FixtureNonce { get; }
        public string Kind=>FixtureKind;
        internal SqlWriteIntent Intent { get; }
        private readonly long objectId;
        private readonly ShipmentInfo original;
        private readonly SqlWriteValue[] header;
        private readonly ShipmentLineSnapshot[] originals, selected, survivors;
        private readonly SqlWriteScopePlan scope;
        private readonly HashSet<long> selectedPositions;

        internal OwnedShipmentRemoveRows(string nonce,SqlWriteFeedCursor cursor,long objectId,ShipmentInfo original,
            IReadOnlyList<ShipmentLineSnapshot> displayedLines,IReadOnlyList<long> positionIds,
            SqlWriteValue[] nativeHeader,Guid operation,Guid session)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial ||
                objectId<=0 || original.Id<=0 || nativeHeader.Length!=ShipmentHeaderCount ||
                !nativeHeader[0].MatchesNative(objectId) || !nativeHeader[1].MatchesNative(false) ||
                nativeHeader[2].Value is not null || nativeHeader[3].Value is not (null or ""))
                throw new SqlWriteDependencyException("Нет подтверждённого черновика ведомости.");
            FixtureNonce=nonce; this.objectId=objectId; this.original=original; header=nativeHeader.ToArray();
            originals=ValidateShipmentLineSnapshot(original,displayedLines);
            selected=SelectOwnedDraftRemovalLines(original,originals,positionIds);
            selectedPositions=selected.Select(row=>row.PositionId).ToHashSet();
            survivors=originals.Where(row=>!selectedPositions.Contains(row.PositionId)).ToArray();
            SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Shipment,original.Id,field);
            var changes=selected.Select(row=>new SqlWriteChange(Target(FormattableString.Invariant($"line_{row.LineId}")),
                SqlWriteValue.From(true),SqlWriteValue.From(false)));
            var dependencies=new[]{
                new SqlWriteExpectation(Target("object_id"),SqlWriteValue.From(objectId)),
                new SqlWriteExpectation(Target("fixed"),SqlWriteValue.From(false)),
                new SqlWriteExpectation(Target("lines"),SqlWriteValue.From(original.Lines)),
                new SqlWriteExpectation(Target("line_digest"),SqlWriteValue.From(ShipmentLinesDigest(originals))),
                new SqlWriteExpectation(Target("header_digest"),SqlWriteValue.From(SqlWriteFingerprint.ComputeEvidence(w=>
                {
                    foreach(var value in header)SqlWriteBinaryCodec.Scalar(w,value);
                })))
            };
            Intent=new SqlWriteIntent(operation,session,FixtureKind,changes,dependencies,protocolEpoch:cursor.ProtocolEpoch);
            scope=new SqlWriteScopePlan(new[]{
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.Membership),SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Shipment,original.Id,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Shipment,original.Id,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)
            }.Concat(selected.SelectMany(row=>new[]{
                new SqlWriteScopeRequest(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.State),SqlWriteLockMode.Shared),
                new SqlWriteScopeRequest(new(SqlWriteEntity.Position,row.PositionId,SqlWriteScopeRole.Structure),SqlWriteLockMode.Shared)
            })));
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if(intent.RequestFingerprint!=Intent.RequestFingerprint)
                throw new ArgumentException("Exact draft removal intent required.",nameof(intent));
        }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){RequireIntent(intent);return scope;}
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
            throw new InvalidOperationException("Draft membership removal requires terminal journal proof.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireIntent(intent);
            if (!SqlShipmentDraftRemovalRanges.RequiredAdaptersEnabled(conn,tx))
                throw new SqlWriteDependencyException("Режим работы с черновиком изменился.");
            var indexes=SqlShipmentDraftRemovalRanges.Require(conn,tx);
            var scopedSql=OwnedDraftRemovalSql(indexes,hold:true);
            var witness=ReadShipmentRemovalWitness(conn,tx,original.Id,objectId,false,selectedPositions,originals,scopedSql);
            if(!witness.Header.SequenceEqual(header) ||
                !witness.RemovedLineIds.SequenceEqual(selected.Select(row=>row.LineId)))
                throw new SqlWriteDependencyException("Реквизиты или состав ведомости изменились. Обновите выдачу.");
            // The locked exact range excludes insertion/removal by another
            // writer. Reuse the old line-delete predicate and exact batch counts.
            using(var batch=new SqlBatch(conn,tx))
            {
                foreach(var row in selected)
                    batch.BatchCommands.Add(ShipmentRemoveLineCommand(original.Id,row.PositionId,objectId,row.LineId));
                if(!ExecuteShipmentWriteBatch(batch))throw new DBConcurrencyException("Состав ведомости изменился.");
            }
            RecordOwnedDraftMembershipEdit(conn,tx,original.Id,objectId,$"Убрано строк из черновика: {selected.Length}");
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            // After the journal, not just DML counts: exact persisted surviving
            // lines and owner, unchanged header, no movements/relocated IDs.
            RequireShipmentRemovalTerminal(conn,tx,original.Id,witness,scopedSql);
            return receipt;
        }

        internal bool MatchesReadback(IReadOnlyList<ShipmentInfo> shipments,
            IReadOnlyList<SqlServerShipmentPrintData.NativeLine>? lines,Guid ownerSession,SqlWriteExecutionResult result)
        {
            _=SqlWriteReceipt.RequireConfirmed(ownerSession,Intent,result);
            if(lines is null || shipments.SingleOrDefault(s=>s.Id==original.Id) is not { } after ||
                after!=(original with{Lines=survivors.Length}))return false;
            try{return CaptureDisplayedShipmentLines(after,lines).SequenceEqual(survivors);}
            catch(SqlWriteDependencyException){return false;}
        }
    }
}
