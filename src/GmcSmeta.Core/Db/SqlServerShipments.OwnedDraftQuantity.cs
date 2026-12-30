using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// Quantity edits retain the existing line identity and never create/delete a
// line or movement. Require the admitted draft Add/Remove ranges plus the
// addressed position-leading line range; do not scan a whole shipment.
internal static class SqlShipmentDraftQuantityRanges
{
    private static readonly string LineRangeProof=SqlCatalogFillWorkRanges.BuildLeadingRangeProof(
        new (string Table,string Key)[]{("shipment_lines","position_id")});
    internal sealed record Indexes(SqlShipmentDraftAdditionRanges.Indexes Common,string PositionLines);
    internal static Indexes Require(SqlConnection conn,SqlTransaction tx,CancellationToken token=default)
    {
        var common=SqlShipmentDraftAdditionRanges.Require(conn,tx,token);
        var lines=SqlCatalogFillWorkRanges.IndexNames(conn,tx,LineRangeProof,token);
        if(!lines.TryGetValue(1,out var index))
            throw new SqlWriteDependencyException("Нет проверенного диапазона строк по позиции выдачи.");
        return new(common,index);
    }
    internal static bool RequiredAdaptersEnabled(SqlConnection conn,SqlTransaction tx)
    {
        if(!SqlShipmentDraftAdditionRanges.RequiredAdaptersEnabled(conn,tx))return false;
        using var cmd=new SqlCommand("""
            SELECT COUNT_BIG(*) FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1
              AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind);
            """,conn,tx);
        cmd.Parameters.Add("@kind",SqlDbType.NVarChar,64).Value=SqlServerShipments.OwnedShipmentAddRows.FixtureKind;
        return SqlInteger.RequireInt64(cmd.ExecuteScalar())==1;
    }
    internal static bool ReviewedShape(SqlConnection conn,SqlTransaction tx)
    {
        try{_=Require(conn,tx);return true;}
        catch(SqlWriteDependencyException){return false;}
    }
    internal sealed record RangeStatus(bool PrerequisitesReady,bool PositionRangeReady)
    {
        internal bool Ready=>PrerequisitesReady&&PositionRangeReady;
    }
    internal static RangeStatus ReadRangeStatus(SqlConnection conn,SqlTransaction tx)=>new(
        RequiredAdaptersEnabled(conn,tx)&&SqlShipmentDraftAdditionRanges.ReviewedShape(conn,tx),
        SqlAdministrativeLeadingRanges.ReadMissing(conn,tx,1,LineRangeProof).Length==0);

    // Explicit, idle administrative range preparation only. Reuse the same
    // reviewed position-leading index as FirstReceipt; never enable a kind or
    // prepare other catalog ranges as a side effect of quantity admission.
    internal static bool EnsurePositionRange(SqlConnection conn,SqlTransaction tx)
    {
        if(!RequiredAdaptersEnabled(conn,tx)||!SqlShipmentDraftAdditionRanges.ReviewedShape(conn,tx))
            throw new SqlWriteDependencyException("Сначала подтвердите штатные Add/Remove и нативные диапазоны черновика.");
        var added=SqlAdministrativeLeadingRanges.Ensure(conn,tx,1,LineRangeProof,slot=>
            slot==1?SqlRuntimeObjectCreateUpgrade.FirstReceiptPositionIndexDdl(movements:false):throw new ArgumentOutOfRangeException(nameof(slot)));
        _=Require(conn,tx);
        return added;
    }
}

public static partial class SqlServerShipments
{
    private const string DraftQuantityMismatch="Изменились строка, реквизиты или остаток выдачи. Обновите ведомость.";
    private const string DraftQuantityOrdinaryPositionSql="p.parent_id IS NULL AND p.stage_src IS NULL AND c.stage_of IS NULL AND c.stage_rest=0";

    internal static bool ValidOwnedDraftQuantity(decimal original, decimal remaining,decimal quantity)=>
        original>Eps && quantity>Eps && quantity!=original && ShipmentQuantityPolicy.IsValidEdit(quantity) &&
        !ShipmentQuantityPolicy.ExceedsRemaining(remaining,quantity);

    internal static ShipmentLineSnapshot SelectOwnedDraftQuantityLine(ShipmentInfo shipment,
        IReadOnlyList<ShipmentLineSnapshot> displayed,RowWriteEvidence evidence,decimal quantity)
    {
        if(shipment.Fixed || shipment.Id<=0 || shipment.Lines is <=0 or >MaxOwnedDraftRemovalLines ||
            evidence.Line is not {} recorded || recorded.ShipmentId!=shipment.Id || recorded.Qty<=Eps ||
            recorded.PositionId!=evidence.Candidate.PositionId || recorded.ContractId!=evidence.Candidate.ContractId ||
            evidence.Candidate.IsSub || EstimateStatistics.IsWorkName(evidence.Candidate.Name) ||
            !ValidOwnedDraftQuantity(recorded.Qty,ShipmentQuantityPolicy.Remaining(evidence.Candidate.Qty,evidence.Candidate.Issued),quantity))
            throw new SqlWriteDependencyException(DraftQuantityMismatch);
        var exact=ValidateShipmentLineSnapshot(shipment,displayed).SingleOrDefault(row=>row.PositionId==recorded.PositionId);
        if(exact is null || exact.LineId!=recorded.LineId || exact.ContractId!=recorded.ContractId ||
            exact.SystemId!=evidence.Candidate.SystemId || exact.Kind is not ("main" or "dop") ||
            !double.IsFinite(BitConverter.Int64BitsToDouble(exact.QtyBits)) ||
            Money.FromDouble(BitConverter.Int64BitsToDouble(exact.QtyBits))!=recorded.Qty)
            throw new SqlWriteDependencyException(DraftQuantityMismatch);
        return exact;
    }

    // Only the current bounded draft's actual ordinary root rows get an
    // editable cell. The write repeats the same stage/owner/movement fences.
    internal static IReadOnlySet<long> ReadOwnedDraftQuantityCandidates(SqlConnection conn,SqlTransaction tx,
        long objectId,ShipmentInfo shipment,CancellationToken token)
    {
        var ids=new HashSet<long>();
        if(shipment.Fixed || shipment.Lines is <=0 or >MaxOwnedDraftRemovalLines)return ids;
        using var cmd=new SqlCommand("""
            SELECT TOP(257) sl.position_id FROM dbo.shipment_lines sl
            JOIN dbo.shipments sh ON sh.id=sl.shipment_id
            JOIN dbo.objects o ON o.id=sh.object_id
            JOIN dbo.positions p ON p.id=sl.position_id
            JOIN dbo.systems sy ON sy.id=p.system_id
            JOIN dbo.contracts c ON c.id=sy.contract_id
            WHERE sh.id=@id AND sh.object_id=@obj AND c.object_id=@obj AND ISNULL(o.archived,0)=0
                AND sh.fixed=0 AND sh.fixed_at IS NULL AND (sh.fixed_by IS NULL OR DATALENGTH(sh.fixed_by)=0)
                AND sl.qty>0.000001 AND CONVERT(varbinary(128),c.kind) IN(CONVERT(varbinary(128),N'main'),CONVERT(varbinary(128),N'dop')) AND
            """ + " " + DraftQuantityOrdinaryPositionSql + " " + """
                AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.shipment_id=sh.id);
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=shipment.Id;
        cmd.Parameters.Add("@obj",SqlDbType.BigInt).Value=objectId;
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        while(reader.Read())if(!ids.Add(SqlInteger.ReadInt64(reader,0)) || ids.Count>shipment.Lines)return new HashSet<long>();
        return ids;
    }

    internal static string OwnedDraftQuantitySql(SqlShipmentDraftQuantityRanges.Indexes indexes,bool hold)=>
        OwnedShipmentWitnessSql(new(indexes.PositionLines,indexes.Common.Draft.Movements),hold,1,oneQuantity:true);

    private static ShipmentRemovalWitness ReadDraftQuantityWitness(SqlConnection conn,SqlTransaction tx,
        long shipmentId,long objectId,ShipmentLineSnapshot line,string sql)
    {
        using var query=new SqlCommand(sql,conn,tx);
        query.Parameters.Add("@id",SqlDbType.BigInt).Value=shipmentId;
        query.Parameters.Add("@pid",SqlDbType.BigInt).Value=line.PositionId;
        using var reader=query.ExecuteReader();
        return CaptureShipmentRemovalWitness(reader,objectId,false,new HashSet<long>(),[line],retainWholeDraft:true);
    }

    internal static Task<OwnedShipmentDraftQuantity> PrepareOwnedShipmentDraftQuantityAsync(string connection,string nonce,
        long objectId,SqlWriteFeedCursor displayed,ShipmentInfo shipment,
        IReadOnlyList<SqlServerShipmentPrintData.NativeLine> displayedLines,RowWriteEvidence evidence,decimal quantity,
        Guid operation,Guid session,CancellationToken token=default)
    {
        if(objectId<=0 || displayed.IsPartial)throw new SqlWriteDependencyException(DraftQuantityMismatch);
        var line=SelectOwnedDraftQuantityLine(shipment,CaptureDisplayedShipmentLines(shipment,displayedLines),evidence,quantity);
        long[] positions=[line.PositionId];
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection,nonce,(conn,tx,ct)=>
        {
            var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed,null,null);
            if(!checkpoint.Cursor.IsCompletedContinuationOf(displayed) ||
                !checkpoint.EnabledKinds.Contains(OwnedShipmentDraftQuantity.FixtureKind) ||
                !SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx) ||
                !MatchesRowWriteScope(conn,tx,shipment.Id,objectId,positions,new(objectId,shipment,[evidence])))
                throw new SqlWriteDependencyException(DraftQuantityMismatch);
            var available=ReadIssuableEvidence(conn,tx,objectId,positions,includeQuantities:true);
            if(!available.TryGetValue(line.PositionId,out var item) ||
                ShipmentQuantityPolicy.ExceedsRemaining(ShipmentQuantityPolicy.Remaining(item.Qty,item.Issued),quantity))
                throw new SqlWriteDependencyException(DraftQuantityMismatch);
            var indexes=SqlShipmentDraftQuantityRanges.Require(conn,tx,ct);
            var before=ReadDraftQuantityWitness(conn,tx,shipment.Id,objectId,line,OwnedDraftQuantitySql(indexes,hold:false));
            var native=ReadDraftAdditionNativeWitness(conn,tx,objectId,positions,indexes.Common.PositionMovements,hold:false,ct);
            return new OwnedShipmentDraftQuantity(nonce,checkpoint.Cursor,objectId,shipment,line,evidence,quantity,
                before.Header,native,operation,session);
        },token);
    }

    // Same physical row as the legacy positive SetQty update, narrowed to the
    // exact native identity and old FLOAT bits. No generated identities or
    // membership change; zero remains the explicit Remove command.
    internal const string DraftQuantityUpdateSql="""
        UPDATE dbo.shipment_lines SET qty=@qty
        WHERE id=@line AND shipment_id=@sid AND position_id=@pid
          AND CONVERT(binary(8),qty)=CONVERT(binary(8),@old);
        """;

    internal sealed class OwnedShipmentDraftQuantity : ISqlWriteAdapter
    {
        internal const string FixtureKind="fixture32_shipment_draft_qty";
        internal string FixtureNonce{get;}
        public string Kind=>FixtureKind;
        internal SqlWriteIntent Intent{get;}
        private readonly long objectId;
        private readonly ShipmentInfo original;
        private readonly ShipmentLineSnapshot line,desired;
        private readonly SqlWriteValue[] header;
        private readonly DraftAdditionNativeWitness witness;
        private readonly SqlWriteScopePlan scope;
        private readonly long[] positions;

        internal OwnedShipmentDraftQuantity(string nonce,SqlWriteFeedCursor cursor,long objectId,ShipmentInfo original,
            ShipmentLineSnapshot line,RowWriteEvidence evidence,decimal quantity,SqlWriteValue[] nativeHeader,
            DraftAdditionNativeWitness nativeWitness,Guid operation,Guid session)
        {
            if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || cursor.IsPartial || objectId<=0 ||
                original.Lines is <=0 or >MaxOwnedDraftRemovalLines ||
                nativeHeader.Length!=ShipmentHeaderCount || !nativeHeader[0].MatchesNative(objectId) ||
                !nativeHeader[1].MatchesNative(false) || nativeHeader[2].Value is not null ||
                nativeHeader[3].Value is not (null or "") ||
                SelectOwnedDraftQuantityLine(original with{Lines=1},[line],evidence,quantity)!=line)
                throw new SqlWriteDependencyException(DraftQuantityMismatch);
            FixtureNonce=nonce;this.objectId=objectId;this.original=original;this.line=line;
            desired=line with{QtyBits=BitConverter.DoubleToInt64Bits((double)quantity)};
            header=nativeHeader.ToArray();witness=nativeWitness.Freeze();positions=[line.PositionId];
            if(witness.Sources is not [var source] || source.PositionId!=line.PositionId ||
                source.ContractId!=line.ContractId || source.SystemId!=line.SystemId || source.ParentId is not null ||
                source.Kind!=line.Kind)
                throw new SqlWriteDependencyException(DraftQuantityMismatch);
            SqlWriteTarget Target(string field)=>new(SqlWriteEntity.Shipment,original.Id,field);
            var field=Target(FormattableString.Invariant($"line_qty_{line.LineId}"));
            Intent=new SqlWriteIntent(operation,session,FixtureKind,
                [new(field,SqlWriteValue.From(BitConverter.Int64BitsToDouble(line.QtyBits)),SqlWriteValue.From((double)quantity))],
                [new(Target("object_id"),SqlWriteValue.From(objectId)),new(Target("fixed"),SqlWriteValue.From(false)),
                    new(Target("line_digest"),SqlWriteValue.From(ShipmentLinesDigest([line]))),
                    new(Target("header_digest"),SqlWriteValue.From(SqlWriteFingerprint.ComputeEvidence(w=>
                    {foreach(var value in header)SqlWriteBinaryCodec.Scalar(w,value);}))),
                    new(Target("selected_source_digest"),SqlWriteValue.From(witness.Digest()))],protocolEpoch:cursor.ProtocolEpoch);
            SqlWriteScopeRequest Shared(SqlWriteEntity e,long id,SqlWriteScopeRole r)=>new(new(e,id,r),SqlWriteLockMode.Shared);
            scope=new SqlWriteScopePlan(new[]{Shared(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.Membership),
                Shared(SqlWriteEntity.Object,objectId,SqlWriteScopeRole.State),
                Shared(SqlWriteEntity.Shipment,original.Id,SqlWriteScopeRole.State),
                Shared(SqlWriteEntity.Shipment,original.Id,SqlWriteScopeRole.Aggregate),
                new SqlWriteScopeRequest(SqlWriteScopeKey.ForField(field),SqlWriteLockMode.Exclusive),
                Shared(SqlWriteEntity.Contract,line.ContractId,SqlWriteScopeRole.Membership),
                Shared(SqlWriteEntity.Contract,line.ContractId,SqlWriteScopeRole.State),
                Shared(SqlWriteEntity.System,line.SystemId,SqlWriteScopeRole.Structure),
                Shared(SqlWriteEntity.Position,line.PositionId,SqlWriteScopeRole.State),
                Shared(SqlWriteEntity.Position,line.PositionId,SqlWriteScopeRole.Structure),
                Shared(SqlWriteEntity.Position,line.PositionId,SqlWriteScopeRole.Aggregate)});
        }
        internal static bool HasExactIntentShape(SqlWriteIntent intent)
        {
            if(intent.Kind!=FixtureKind || intent.ProtocolEpoch is not Guid epoch || epoch==Guid.Empty ||
                intent.AtomicGroupId is not null || intent.Changes.Count!=1 || intent.Expectations.Count!=6)return false;
            var change=intent.Changes[0];
            const string prefix="line_qty_";
            if(change.Target.Entity!=SqlWriteEntity.Shipment || !change.Target.Field.StartsWith(prefix,StringComparison.Ordinal) ||
                !long.TryParse(change.Target.Field.AsSpan(prefix.Length),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out var id) || id<=0 ||
                change.Target.Field!=FormattableString.Invariant($"{prefix}{id}") ||
                change.Expected.Value is not double old || change.Desired.Value is not double qty ||
                !double.IsFinite(old) || !double.IsFinite(qty) || old<=0.000001d || qty<=0.000001d ||
                qty>1_000_000_000d || qty==old ||
                !decimal.TryParse(qty.ToString("R",System.Globalization.CultureInfo.InvariantCulture),System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,out var amount) || !ShipmentQuantityPolicy.IsValidEdit(amount))return false;
            if(intent.Expectations.Any(e=>e.Target.Entity!=SqlWriteEntity.Shipment || e.Target.Id!=change.Target.Id))return false;
            var expected=intent.Expectations.ToDictionary(e=>e.Target.Field,e=>e.Expected.Value,StringComparer.Ordinal);
            bool Digest(string key)=>expected.TryGetValue(key,out var value) && value is string {Length:64} text &&
                text.All(c=>c is >= '0' and <= '9' or >= 'A' and <= 'F');
            // SqlWriteIntent also canonicalizes the changed field's original
            // into Expectations: require it in addition to the five explicit
            // dependencies, with the exact native old FLOAT bits.
            return expected.TryGetValue(change.Target.Field,out var original) && change.Expected.MatchesNative(original) &&
                expected.TryGetValue("object_id",out var owner) && owner is long number && number>0 &&
                expected.TryGetValue("fixed",out var fixedValue) && fixedValue is false &&
                Digest("line_digest") && Digest("header_digest") && Digest("selected_source_digest");
        }
        private void RequireIntent(SqlWriteIntent intent)
        {if(!ReferenceEquals(intent,Intent) || !HasExactIntentShape(intent))throw new ArgumentException("Exact draft quantity intent required.",nameof(intent));}
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent){RequireIntent(intent);return scope;}
        public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>RequireIntent(intent);
        public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)=>
            throw new InvalidOperationException("Draft quantity requires terminal journal proof.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent)
        {
            RequireIntent(intent);
            if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.ReadCommitted ||
                !SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx))throw new SqlWriteDependencyException(DraftQuantityMismatch);
            var indexes=SqlShipmentDraftQuantityRanges.Require(conn,tx);
            var sql=OwnedDraftQuantitySql(indexes,hold:true);
            void Require(ShipmentLineSnapshot expected)
            {
                var current=ReadDraftQuantityWitness(conn,tx,original.Id,objectId,expected,sql);
                if(!current.Header.SequenceEqual(header) ||
                    !witness.Matches(ReadDraftAdditionNativeWitness(conn,tx,objectId,positions,indexes.Common.PositionMovements,hold:true)))
                    throw new SqlWriteDependencyException(DraftQuantityMismatch);
            }
            Require(line);
            using(var update=new SqlCommand(DraftQuantityUpdateSql,conn,tx))
            {
                update.Parameters.Add("@line",SqlDbType.BigInt).Value=line.LineId;
                update.Parameters.Add("@sid",SqlDbType.BigInt).Value=original.Id;
                update.Parameters.Add("@pid",SqlDbType.BigInt).Value=line.PositionId;
                update.Parameters.Add("@old",SqlDbType.Float).Value=BitConverter.Int64BitsToDouble(line.QtyBits);
                update.Parameters.Add("@qty",SqlDbType.Float).Value=BitConverter.Int64BitsToDouble(desired.QtyBits);
                if(SqlDmlCount.Execute(update)!=1)throw new DBConcurrencyException(DraftQuantityMismatch);
            }
            RecordOwnedDraftMembershipEdit(conn,tx,original.Id,objectId,"Изменено количество одной строки черновика");
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
            Require(desired);
            return receipt;
        }

        internal bool MatchesReadback(IReadOnlyList<ShipmentInfo> shipments,
            IReadOnlyList<SqlServerShipmentPrintData.NativeLine>? lines,Guid ownerSession,SqlWriteExecutionResult result)
        {
            _=SqlWriteReceipt.RequireConfirmed(ownerSession,Intent,result);
            if(lines is null || shipments.SingleOrDefault(s=>s.Id==original.Id) is not {} after ||
                (after with{Lines=0})!=(original with{Lines=0}))return false;
            try{return CaptureDisplayedShipmentLines(after,lines).SingleOrDefault(row=>row.PositionId==line.PositionId)==desired;}
            catch(SqlWriteDependencyException){return false;}
        }
    }
}
