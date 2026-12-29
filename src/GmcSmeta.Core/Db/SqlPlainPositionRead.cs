using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal enum SqlPlainPositionField { Note, Numeric }

/// <summary>Shared guarded original reader for the narrow schema28 plain KP candidates.</summary>
internal static class SqlPlainPositionRead
{
    // No meta HOLDLOCK/range lock: v2 state/membership scopes protect absence/eligibility.
    // Unconverted business writers are rejected by the admitted database's DML guards.
    private const string KeyedPositions = "FROM (VALUES {{targets}}) requested(contract_id,position_id,ordinal{{maskColumn}}) " +
        "JOIN dbo.positions p ON p.id=requested.position_id";
    private const string CandidateColumns =
        "SELECT pm.epoch,p.system_id,c.object_id,p.name,p.unit,p.catalog_item_id,{{value}},c.name,sy.name,c.form,requested.ordinal{{extra}}";
    private const string CandidateSql = CandidateColumns + " " + KeyedPositions + " " + """
        JOIN dbo.systems sy ON sy.id=p.system_id
        JOIN dbo.contracts c ON c.id=sy.contract_id JOIN dbo.objects o ON o.id=c.object_id
        CROSS JOIN dbo.gmc_write_protocol pm
        WHERE c.id=requested.contract_id AND pm.id=1 AND pm.protocol_version=2
          AND EXISTS(SELECT 1 FROM dbo.meta sv WHERE sv.[key]=N'schema_version' AND sv.[value]=N'28')
        """ + " " + PlainEligibility + " " + """
        ORDER BY requested.ordinal;
        """;

    // One ownership/eligibility predicate for the current original reader
    // and the read-only schema32 candidate review. No schema32 writer enabled.
    private const string ActiveKpArchive =
        "AND NOT EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)";
    private const string NoAgreementMapping =
        "AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=c.id)";
    private const string PlainOwnerEligibility = """
          AND c.kind=N'kp' AND c.stage_of IS NULL AND c.base_contract_id IS NULL
          AND c.company_id IS NULL AND c.form IN (N'',N'kp')
          {{lockPredicate}} AND ISNULL(c.stage_rest,0)=0 AND o.archived=0
        """ + " " + ActiveKpArchive;
    private const string NoIncomingContract = "NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)";
    private const string NoIncomingPosition = "NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)";
    private const string PlainRootShape = "p.parent_id IS NULL AND p.stage_src IS NULL";
    private const string NoProcurement = "AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)";
    private const string NoShipmentHistory = "NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)";
    private const string NoMovementHistory = "NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)";
    private const string PlainPositionEligibility = $"""
          AND {PlainRootShape}
          AND {NoIncomingContract}
          AND {NoIncomingPosition}
          AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
          AND {NoShipmentHistory}
          AND {NoMovementHistory}
        """ + " " + NoProcurement;
    private const string PlainEligibility = PlainOwnerEligibility + " " + PlainPositionEligibility;

    // NOT EXISTS(A OR B) is the same as both exact absence predicates,
    // including SQL NULLs. On large Snapshot projections this permits the
    // existing separate incoming-edge indexes instead of a correlated full
    // scan. Keep the original write/receipt predicates and lock hints intact.
    private static string SplitIndependentIncomingEdges(string predicate) => predicate
        .Replace(NoIncomingContract,
            "NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id) AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)",StringComparison.Ordinal)
        .Replace(NoIncomingPosition,
            "NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)",StringComparison.Ordinal);

    // The legal plan workbook has its own exact owner and proves the
    // procurement row (or absence) separately in the same XML statement.
    internal static string IndependentRootWithoutProcurement(bool lockAbsence,bool splitIncoming=false)
    {
        var predicate=PlainPositionEligibility.Replace(NoProcurement,"",StringComparison.Ordinal);
        if(splitIncoming) predicate=SplitIndependentIncomingEdges(predicate);
        if (!lockAbsence) return predicate;
        foreach(var alias in new[]{"dbo.contracts d","dbo.positions ch","dbo.act_lines al",
            "dbo.shipment_lines sl","dbo.movements m"})
            predicate=predicate.Replace(alias+" WHERE",alias+" WITH(HOLDLOCK) WHERE",StringComparison.Ordinal);
        return predicate;
    }


    // The reviewed schema has a unique procurement.position_id key. Hold
    // its missing-key range through COMMIT without locking unrelated rows.
    internal const string MaterialPlanMarkupProcurementAbsent =
        "AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WITH (HOLDLOCK, FORCESEEK) WHERE pr.position_id=p.id)";
    internal static readonly string MaterialPlanMarkupReceiptEligibility = PlainPositionEligibility
        .Replace(NoProcurement, MaterialPlanMarkupProcurementAbsent, StringComparison.Ordinal) +
        " " + ActiveKpArchive + " " + NoAgreementMapping;

    // Internal formatting is independent of root quantity/price calculations.
    // Admit only an exact direct child of an ordinary root in the same system;
    // all existing absence checks on the target and document remain in force.
    private const string PlainComponentOwner = """
          (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions cp
              WHERE cp.id=p.parent_id AND cp.system_id=p.system_id
                AND cp.parent_id IS NULL AND cp.stage_src IS NULL AND ISNULL(cp.out_of_kp,0)=0
                AND NOT EXISTS(SELECT 1 FROM dbo.positions linked WHERE linked.stage_src=cp.id)))
        """;
    private static readonly string CostTextPositionEligibility = PlainPositionEligibility.Replace(
        "p.parent_id IS NULL", PlainComponentOwner, StringComparison.Ordinal);

    // Recheck the same eligibility after the audit/UPDATE triggers, including
    // the parent edge; final identity comparison alone cannot prove its owner.
    internal static readonly string CostTextReceiptEligibility = CostTextPositionEligibility + " " +
        ActiveKpArchive + " " + NoAgreementMapping;

    // A material note is independent of valid direct components. The
    // combined component projection still excludes procurement targets:
    // it must not grant unrelated numeric or palette capabilities.
    private static readonly string MaterialNoteComponentEligibility = CostTextPositionEligibility
        .Replace("AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id OR ch.stage_src=p.id)",
            """
            AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id OR
              (ch.parent_id=p.id AND (p.parent_id IS NOT NULL OR ch.system_id<>p.system_id OR ch.stage_src IS NOT NULL)))
            """, StringComparison.Ordinal);
    // Structural save of a proved direct root/component family needs the
    // strict absence rules of the combined projection, not the wider palette.
    internal static readonly string PlainComponentFamilyReceiptEligibility = MaterialNoteComponentEligibility + " " +
        ActiveKpArchive + " " + NoAgreementMapping;
    // The existing unsigned KP palette also admits existing procurement rows,
    // but neither it nor the supplier picker inherits the note-only exception.
    private static readonly string EstimateColorPositionEligibility = MaterialNoteComponentEligibility
        .Replace(NoProcurement, "", StringComparison.Ordinal);
    internal static readonly string EstimateColorReceiptEligibility = EstimateColorPositionEligibility + " " +
        ActiveKpArchive + " " + NoAgreementMapping;

    // Issuance and movement ledgers do not own a root's internal cost_note.
    // Keep component restrictions and all exact owner/stage/act witnesses.
    private static readonly string MaterialNotePositionEligibility = EstimateColorPositionEligibility
        .Replace("AND " + NoShipmentHistory, "AND (p.parent_id IS NULL OR " + NoShipmentHistory + ")", StringComparison.Ordinal)
        .Replace("AND " + NoMovementHistory, "AND (p.parent_id IS NULL OR " + NoMovementHistory + ")", StringComparison.Ordinal);
    internal static readonly string MaterialNoteReceiptEligibility = MaterialNotePositionEligibility + " " +
        ActiveKpArchive + " " + NoAgreementMapping;

    // Numeric components reuse the direct-child owner predicate but not a
    // cost-text original. No linked/derived or procurement target is admitted.
    internal const string ComponentParentExtra =
        "(SELECT cp.extra_json FROM dbo.positions cp WHERE cp.id=p.parent_id)";

    // Recheck the same plain root eligibility after DML/audit/journal.
    // The final identity join already proves owner IDs, membership and lock state.
    internal const string PlainOwnedRootReceiptEligibility = PlainPositionEligibility + " " +
        ActiveKpArchive + " " + NoAgreementMapping;
    internal const string ManualAreaReceiptEligibility = PlainOwnedRootReceiptEligibility;
    // Only the two exact owner metadata PKs, without repeating a graph scan.
    internal const string PlainOwnedRootMarkerReceiptEligibility = ActiveKpArchive + " " + NoAgreementMapping;


    // Customer notes and the ordinary estimate color are scalar fields even
    // on linked/legal documents. Reuse the exact owner/group predicate;
    // a color original is never a financial or stage editor admission.
    private const string EstimateScalarPositionEligibility = """
          AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0
          AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions np
              WHERE np.id=p.parent_id AND np.system_id=p.system_id
                AND np.parent_id IS NULL AND ISNULL(np.out_of_kp,0)=0))
          AND (p.stage_src IS NULL OR (c.stage_of IS NOT NULL AND EXISTS(
              SELECT 1 FROM dbo.positions src JOIN dbo.systems ss ON ss.id=src.system_id
              WHERE src.id=p.stage_src AND ss.contract_id=c.stage_of
                AND sy.stage_sys_src=ss.id AND src.stage_src IS NULL AND ISNULL(src.out_of_kp,0)=0
                AND ((p.parent_id IS NULL AND src.parent_id IS NULL) OR EXISTS(
                    SELECT 1 FROM dbo.positions np WHERE np.id=p.parent_id
                        AND np.stage_src=src.parent_id AND src.parent_id IS NOT NULL)))))
          AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
              WHERE al.position_id=p.id AND a.contract_id<>c.id)
        """;
    // Internal material annotations are not customer notes or financial
    // inputs. Match the canonical legal owner even for locked documents;
    // a physical stage needs its own source-edge and copy proof.
    private const string LegalMaterialNotePositionEligibility = """
          AND c.kind IN (N'main',N'dop') AND c.stage_of IS NULL AND p.stage_src IS NULL
          AND ISNULL(p.out_of_kp,0)=0
          AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions cp
              WHERE cp.id=p.parent_id AND cp.system_id=p.system_id AND cp.parent_id IS NULL
                AND cp.stage_src IS NULL AND ISNULL(cp.out_of_kp,0)=0))
        """;

    // Separate legal and ordinary company owners; retain exact native ranges.
    private static string LegalMaterialNotePositionEligibilityWithCompanyRoot(bool lockAbsence)
    {
        var hold=lockAbsence?" WITH(HOLDLOCK)":"";
        return " AND (("+LegalMaterialNotePositionEligibility.TrimStart()[4..]+") OR ("+
            "c.kind=N'kp' AND c.company_id>0 AND c.form IN(N'',N'kp') AND c.locked=0 AND c.stage_of IS NULL AND c.stage_rest=0 "+
            "AND c.base_contract_id IS NULL AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0 AND sy.stage_sys_src IS NULL AND p.out_of_kp=0 "+
            IndependentRootWithoutProcurement(lockAbsence,splitIncoming:true)+" "+NoAgreementMapping+
            $" AND EXISTS(SELECT 1 FROM dbo.procurement pr{hold} WHERE pr.position_id=p.id AND pr.cost_price IS NULL)))";
    }

    private static readonly string EstimateScalarFrom = SqlSectionOrderOriginal.OwnedIdentityFrom
        .Replace("FROM dbo.contracts c", """
            FROM {{noteFrom}} JOIN dbo.contracts c ON c.id=requested.contract_id
            JOIN dbo.systems sy ON sy.contract_id=c.id
            JOIN dbo.positions p ON p.system_id=sy.id AND p.id=requested.position_id
            """, StringComparison.Ordinal)
        .Replace("c.id=@id", "c.id=requested.contract_id", StringComparison.Ordinal);

    private const int EstimateScalarOwnerOrdinal = 13;
    internal const int EstimateScalarBeforeOrdinal = EstimateScalarOwnerOrdinal + 15;

    private static string EstimateScalarSql(string targets, string field, string evidence = "", bool lockBasisRule = false)
    {
        if (!SqlNoteWriteBaseline.IsEstimateScalarField(field))
            throw new ArgumentException("Exact estimate scalar field required.", nameof(field));
        var basisRule = field == "basis" ? ",(SELECT t.rules FROM dbo.tags t" +
            (lockBasisRule ? " WITH (HOLDLOCK)" : "") + " WHERE t.[key]=c.form)" : "";
        return "SELECT pm.epoch,p.system_id,c.object_id,p.name,p.unit,p.catalog_item_id,p.[" + field +
            "],c.name,sy.name,c.form,requested.ordinal,p.parent_id,p.stage_src," +
            SqlSectionOrderOriginal.OwnedIdentityColumns + evidence + basisRule +
            (field=="cost_note"?",CASE WHEN c.kind=N'kp' THEN p.extra_json END":"") +
            " " + EstimateScalarFrom.Replace("{{noteFrom}}", targets, StringComparison.Ordinal) +
            " " + (field == "cost_note" ? LegalMaterialNotePositionEligibilityWithCompanyRoot(lockBasisRule) : EstimateScalarPositionEligibility) +
            (field == "cost_color" ? " AND c.stage_of IS NULL AND p.stage_src IS NULL" : "") +
            " AND (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ") ORDER BY requested.ordinal;";
    }

    // Final readback is the same query inside the mutation batch. Stable
    // ordinals are assigned to the exact complete @actual set before any
    // identity/eligibility filters; a missing member cannot shift a receipt.
    internal static string EstimateScalarReceiptSql(string field) => EstimateScalarSql(
        "(SELECT q.contract_id,q.id AS position_id,CONVERT(int,ROW_NUMBER() OVER(ORDER BY q.id)-1) AS ordinal," +
        "a.before_value FROM @requested q JOIN @actual a ON a.id=q.id) requested",
        field, ",requested.before_value", lockBasisRule: true);

    internal static SqlNoteWriteBaseline ReadEstimateScalarOriginal(SqlDataReader reader, long contractId,
        long positionId, SqlFeedProjectionBudget budget, string field,
        (SqlNativeValueWitness Witness, SqlWriteValue Expected)? receipt = null)
    {
        return TryReadEstimateScalarOriginal(reader,contractId,positionId,budget,field,receipt,allowIneligibleCompanyRoot:false)!;
    }

    private static SqlNoteWriteBaseline? TryReadEstimateScalarOriginal(SqlDataReader reader,long contractId,long positionId,
        SqlFeedProjectionBudget budget,string field,(SqlNativeValueWitness Witness,SqlWriteValue Expected)? receipt,
        bool allowIneligibleCompanyRoot)
    {
        budget.ChargeIdentity(reader);
        budget.Charge(reader, 6);
        // Keep the native charge even when the receipt can reuse the submitted
        // value. Projection callers still materialize the authoritative value.
        if (receipt is { } proof && !proof.Witness.Matches(reader, 6, proof.Expected))
            throw new InvalidOperationException("Actual receipt does not match the exact submitted command.");
        if (field == "basis" && !BasisAllowed(reader, EstimateScalarBeforeOrdinal + (receipt is null ? 0 : 1), budget))
            throw new SqlWriteDependencyException("У этой формы сметы нет колонки «Обоснование».");
        var owner = SqlSectionIdentity.ReadOwnedRow(reader, contractId, EstimateScalarOwnerOrdinal, budget);
        if(field=="cost_note" && owner.Kind=="kp" && !SqlFinancialGraphCommand.IsOrdinaryQuantityRow(reader,budget,
            EstimateScalarBeforeOrdinal+(receipt is null?0:1)))
        {
            if(allowIneligibleCompanyRoot)return null;
            throw new SqlWriteDependencyException("Изменилась исходная строка пометки КП.");
        }
        return new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture: true,
            field: field, parentOrdinal: 11, estimateScalarOnly: true, noteOwner: owner,
            stageSourceId: reader.IsDBNull(12) ? null : SqlInteger.ReadInt64(reader, 12),
            verifiedValue: receipt?.Expected);
    }

    // Full unsigned documents: project color and only the still-missing
    // customer notes in a single native row/owner layout. A mask rather
    // than NULL decides whether the note column was requested.
    internal static IReadOnlyList<(SqlNoteWriteBaseline Color, SqlNoteWriteBaseline? Note)> ReadSchema32EstimateColors(
        SqlConnection conn, SqlTransaction tx, IReadOnlyList<(long ContractId, long PositionId)> targets,
        IReadOnlySet<long> missingNotes, SqlFeedProjectionBudget budget, CancellationToken token)
    {
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot ||
            targets.Count is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions ||
            targets.Any(t => t.ContractId != targets[0].ContractId || t.ContractId <= 0 || t.PositionId <= 0) ||
            targets.Select(t => t.PositionId).Distinct().Count() != targets.Count)
            throw new ArgumentException("Exact displayed full-document color Snapshot required.");
        var masks = targets.Select(t => missingNotes.Contains(t.PositionId) ? 1 : 0).ToArray();
        return ReadCore<(SqlNoteWriteBaseline Color, SqlNoteWriteBaseline? Note)>(conn, tx, targets,
            EstimatePaletteSql(EstimatePaletteValuesSource),
            (reader, contractId, positionId) => DecodeEstimatePaletteRow(reader, contractId, positionId,
                budget, missingNotes.Contains(positionId)), masks, token, allowIneligible: true);
    }

    internal const int EstimatePaletteLargePacket = 1024;
    internal const string EstimatePaletteValuesSource = "(VALUES {{targets}}) requested(contract_id,position_id,ordinal,mask)";
    internal const string EstimatePaletteJsonSource = "(SELECT @contract AS contract_id,palette.position_id,palette.ordinal,palette.mask FROM OPENJSON(@palette) WITH (position_id bigint 'strict $.position_id',ordinal int 'strict $.ordinal',mask int 'strict $.mask') AS palette) requested";

    private static bool ExactPaletteTargets(IReadOnlyList<(long ContractId,long PositionId)> targets) =>
        targets.Count is >0 and <= GmcSmeta.Core.Domain.EstimateDragPlan.MaxPositions &&
        targets.All(t=>t.ContractId==targets[0].ContractId && t.ContractId>0 && t.PositionId>0) &&
        targets.Select(t=>t.PositionId).Distinct().Count()==targets.Count;

    internal static int EstimatePalettePacketSize(System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,
        Guid? epoch,IReadOnlyList<(long ContractId,long PositionId)> fullTargets,CompanyRootExclusion? company) =>
        fullTargets.Count>=EstimatePaletteLargePacket && ExactPaletteTargets(fullTargets) &&
        company?.Excludes(conn,tx,epoch,fullTargets)==true
            ? EstimatePaletteLargePacket : SqlNoteWriteBaseline.MaxRefreshPositions;

    internal static bool EstimatePaletteUsesJson(int packetSize,int packetCount) =>
        packetSize==EstimatePaletteLargePacket && packetCount>SqlNoteWriteBaseline.MaxRefreshPositions &&
        packetCount<=EstimatePaletteLargePacket;

    // The independently proved parent JOIN is limited to the exact ordinary
    // company palette, not all callers of EstimateScalarSql or the VALUES tail.
    internal static bool CanReadEstimatePaletteParentJoin(System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,
        Guid? epoch,IReadOnlyList<(long ContractId,long PositionId)> fullTargets,CompanyRootExclusion? company) =>
        fullTargets.Count>=EstimatePaletteLargePacket && ExactPaletteTargets(fullTargets) &&
        company?.ExcludesPaletteParentJoin(conn,tx,epoch,fullTargets)==true;

    // A LEFT JOIN preserves EXISTS cardinality only with the native physical
    // positions.id key. Prove it once per exact displayed Snapshot, before
    // choosing the fast query; no cached/cross-transaction metadata and no
    // extra proof RPC on ordinary/small/VALUES reads.
    internal const string EstimatePaletteParentKeySql = """
        SELECT COUNT_BIG(*)
        FROM sys.indexes i
        JOIN sys.index_columns k ON k.object_id=i.object_id AND k.index_id=i.index_id AND k.key_ordinal=1
        JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
        WHERE i.object_id=OBJECT_ID(N'dbo.positions',N'U') AND i.is_primary_key=1 AND i.is_unique=1
            AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0 AND k.is_included_column=0
            AND c.name=N'id' AND c.is_nullable=0 AND c.system_type_id IN(56,127)
            AND NOT EXISTS(SELECT 1 FROM sys.index_columns extra
                WHERE extra.object_id=i.object_id AND extra.index_id=i.index_id AND extra.key_ordinal>1);
        """;

    // The metadata read is optional for the optimized shape, not an
    // additional availability requirement for the existing JSON reader.
    // Only the two known optional-probe failures are candidates for fallback.
    // Other SQL errors, severity >=20, or cancellation are never swallowed.
    internal static bool RecoverableEstimatePaletteParentKeyErrors(
        IReadOnlyCollection<(int Number,byte Severity)> errors,bool cancellationRequested) =>
        !cancellationRequested && errors.Count>0 && errors.All(e=>(e.Number is -2 or 229) && e.Severity<20);

    internal const string EstimatePaletteParentKeyTransactionStateSql =
        "SELECT CONVERT(bit,CASE WHEN XACT_STATE()=1 AND @@TRANCOUNT>0 THEN 1 ELSE 0 END);";

    private static bool CurrentEstimatePaletteParentSnapshot(SqlConnection conn,SqlTransaction tx) =>
        conn.State==ConnectionState.Open && ReferenceEquals(tx.Connection,conn) && tx.IsolationLevel==IsolationLevel.Snapshot;

    private static bool ReadEstimatePaletteParentKey(SqlConnection conn,SqlTransaction tx,CancellationToken token)
    {
        if(!CurrentEstimatePaletteParentSnapshot(conn,tx))
            throw new ArgumentException("Exact same palette Snapshot required.");
        token.ThrowIfCancellationRequested();
        using var timing=GmcSmeta.Core.StartupTrace.MeasureElapsed("estimate_paired_company_palette_parent_key_sql");
        try
        {
            using var command=new SqlCommand(EstimatePaletteParentKeySql,conn,tx){CommandTimeout=5};
            using var cancellation=SqlReadCancellation.Register(command,token);
            return SqlReadCancellation.Scalar(command,token) is long count && count==1;
        }
        catch(SqlException error) when(RecoverableEstimatePaletteParentKeyErrors(
            error.Errors.Cast<SqlError>().Select(e=>(e.Number,e.Class)).ToArray(),token.IsCancellationRequested) &&
            CurrentEstimatePaletteParentSnapshot(conn,tx))
        {
            // The first command and its cancellation registration have been
            // disposed. Prove a live, committable native transaction on that
            // very same connection/transaction before selecting the baseline.
            // If this read fails, or the state is not positive, propagate.
            token.ThrowIfCancellationRequested();
            using var state=new SqlCommand(EstimatePaletteParentKeyTransactionStateSql,conn,tx){CommandTimeout=5};
            using var cancellation=SqlReadCancellation.Register(state,token);
            if(SqlReadCancellation.Scalar(state,token) is not true||!CurrentEstimatePaletteParentSnapshot(conn,tx))
                throw;
            token.ThrowIfCancellationRequested();
            GmcSmeta.Core.StartupTrace.Mark("estimate_paired_company_palette_parent_key_optional_fallback");
            return false;
        }
    }

    // Full-document caller only. The existing per-packet VALUES API above
    // keeps its original cap and eager ownership (including test/direct calls).
    // The same native Snapshot company owner is transport evidence, never
    // permission to edit an additional row or skip a scalar SQL predicate.
    internal static IEnumerable<(SqlNoteWriteBaseline Color, SqlNoteWriteBaseline? Note)> ReadSchema32EstimateColors(
        SqlConnection conn, SqlTransaction tx, IReadOnlyList<(long ContractId,long PositionId)> fullTargets,
        IReadOnlySet<long> missingNotes, SqlFeedProjectionBudget budget, CancellationToken token,
        CompanyRootExclusion? fullCompany, Guid? expectedEpoch, bool materialsPalette=false)
    {
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if(!ReferenceEquals(tx.Connection,conn) || tx.IsolationLevel!=IsolationLevel.Snapshot || !ExactPaletteTargets(fullTargets))
            throw new ArgumentException("Exact displayed full-document color Snapshot required.");
        token.ThrowIfCancellationRequested();
        // Materials has already excluded components. Its remaining roots
        // can fit in one packet even when the estimate spans several.
        bool materialPacket=materialsPalette && fullTargets.Count>SqlNoteWriteBaseline.MaxRefreshPositions &&
            fullCompany?.ExcludesMaterials(conn,tx,expectedEpoch,fullTargets)==true;
        int packetSize=materialPacket ? EstimatePaletteLargePacket :
            EstimatePalettePacketSize(conn,tx,expectedEpoch,fullTargets,fullCompany);
        if(packetSize==EstimatePaletteLargePacket)
            GmcSmeta.Core.StartupTrace.Sample("estimate_paired_company_palette_bound",fullTargets.Count,packetSize);
        bool parentKeyProved=packetSize==EstimatePaletteLargePacket &&
            (materialPacket ? fullCompany!.ExcludesPaletteParentJoin(conn,tx,expectedEpoch,fullTargets) :
                CanReadEstimatePaletteParentJoin(conn,tx,expectedEpoch,fullTargets,fullCompany)) &&
            ReadEstimatePaletteParentKey(conn,tx,token);
        foreach(var chunk in fullTargets.Chunk(packetSize))
        {
            token.ThrowIfCancellationRequested();
            var pairs=EstimatePaletteUsesJson(packetSize,chunk.Length)
                ? ReadEstimatePaletteJsonPacket(conn,tx,chunk,missingNotes,budget,token,fullCompany!,expectedEpoch,parentKeyProved)
                : ReadSchema32EstimateColors(conn,tx,chunk,missingNotes,budget,token);
            foreach(var pair in pairs)yield return pair;
        }
    }

    // Only the transport changes. Preserve exact target ordinals and the
    // distinction between a masked note and the native value SQL NULL.
    internal static void BindEstimatePaletteJson(SqlCommand command,IReadOnlyList<(long ContractId,long PositionId)> targets,int[] masks)
    {
        if(masks.Any(m=>m is not (0 or 1)))
            throw new ArgumentException("Exact bounded paired color targets and masks required.");
        BindPositionMaskJson(command,targets,masks);
    }

    private static void BindPositionMaskJson(SqlCommand command,IReadOnlyList<(long ContractId,long PositionId)> targets,int[] masks)
    {
        if(targets.Count>EstimatePaletteLargePacket || !ExactPaletteTargets(targets) || masks.Length!=targets.Count)
            throw new ArgumentException("Exact bounded position targets and masks required.");
        command.Parameters.Add("@contract",SqlDbType.BigInt).Value=targets[0].ContractId;
        command.Parameters.Add("@palette",SqlDbType.NVarChar,-1).Value=JsonSerializer.Serialize(targets.Select((t,i)=>new
            {position_id=t.PositionId,ordinal=i,mask=masks[i]}));
    }

    private static IReadOnlyList<(SqlNoteWriteBaseline Color, SqlNoteWriteBaseline? Note)> ReadEstimatePaletteJsonPacket(
        SqlConnection conn,SqlTransaction tx,IReadOnlyList<(long ContractId,long PositionId)> targets,IReadOnlySet<long> missingNotes,
        SqlFeedProjectionBudget budget,CancellationToken token,CompanyRootExclusion company,Guid? expectedEpoch,bool parentKeyProved)
    {
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if(!EstimatePaletteUsesJson(EstimatePaletteLargePacket,targets.Count) || !company.Excludes(conn,tx,expectedEpoch,targets))
            throw new SqlWriteDependencyException("Exact native company palette Snapshot changed.");
        token.ThrowIfCancellationRequested();
        bool useJoin=parentKeyProved&&company.ExcludesPaletteParentJoin(conn,tx,expectedEpoch,targets);
        string sql=EstimatePaletteJsonSql(useJoin);
        if(useJoin && VerifiedEstimatePaletteParentJoin.Value is not null)
            GmcSmeta.Core.StartupTrace.Sample("estimate_paired_company_palette_parent_join_packet",targets.Count,EstimatePaletteLargePacket);
        using var command=new SqlCommand(sql,conn,tx);
        BindEstimatePaletteJson(command,targets,targets.Select(t=>missingNotes.Contains(t.PositionId)?1:0).ToArray());
        using var timing=GmcSmeta.Core.StartupTrace.MeasureElapsed("estimate_paired_company_palette_json_sql");
        using var cancellation=SqlReadCancellation.Register(command,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
        if(reader.FieldCount!=EstimateScalarOwnerOrdinal+16)throw new InvalidDataException("Unexpected paired palette field count.");
        return DecodeEligibleRows(reader,targets,(r,contract,id)=>DecodeEstimatePaletteRow(r,contract,id,budget,missingNotes.Contains(id)),token);
    }

    // Only the optional full Materials opening may use this transport. The
    // exact current company owner already excludes the NULL-company leg of
    // the reader; retain the same legal scalar SQL and ineligible-row decoder.
    internal static string CompanyMaterialNoteSql(string targets) => EstimateScalarSql(targets,"cost_note");
    private static SqlNoteWriteBaseline? DecodeCompanyMaterialNote(SqlDataReader reader,long contract,long id,SqlFeedProjectionBudget budget) =>
        TryReadEstimateScalarOriginal(reader,contract,id,budget,"cost_note",null,allowIneligibleCompanyRoot:true);

    internal static bool CanReadCompanyMaterialNotes(System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,
        Guid? epoch,IReadOnlyList<(long ContractId,long PositionId)> targets,CompanyRootExclusion? company) =>
        ExactPaletteTargets(targets) && company?.ExcludesMaterials(conn,tx,epoch,targets)==true;

    // The full exact company proof has already selected the large packet
    // mode. Keep its tail in the same transport; a small opening or another
    // role continues to use its original VALUES policy.
    internal static bool CompanyMaterialNoteUsesJson(int packetSize,int packetCount) =>
        packetSize==EstimatePaletteLargePacket && packetCount is >0 and <=EstimatePaletteLargePacket;

    internal static IEnumerable<SqlNoteWriteBaseline> ReadSchema32CompanyMaterialNotes(
        SqlConnection conn,SqlTransaction tx,IReadOnlyList<(long ContractId,long PositionId)> fullTargets,
        SqlFeedProjectionBudget budget,CancellationToken token,CompanyRootExclusion company,Guid? expectedEpoch)
    {
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if(!CanReadCompanyMaterialNotes(conn,tx,expectedEpoch,fullTargets,company))
            throw new ArgumentException("Exact company Materials note Snapshot required.");
        token.ThrowIfCancellationRequested();
        int packetSize=EstimatePalettePacketSize(conn,tx,expectedEpoch,fullTargets,company);
        foreach(var chunk in fullTargets.Chunk(packetSize))
        {
            token.ThrowIfCancellationRequested();
            if(!CompanyMaterialNoteUsesJson(packetSize,chunk.Length))
            {
                foreach(var note in ReadSchema32Notes(conn,tx,chunk,token,budget,field:"cost_note",
                    estimateScalarOnly:true,allowIneligible:true))yield return note;
                continue;
            }
            // Reuse the bounded typed parameter and ordinal transport. The
            // mask is unused for this field; no display value is inferred.
            using var command=new SqlCommand(CompanyMaterialNoteSql(EstimatePaletteJsonSource),conn,tx);
            BindEstimatePaletteJson(command,chunk,new int[chunk.Length]);
            using var timing=GmcSmeta.Core.StartupTrace.MeasureElapsed("materials_company_note_json_sql");
            using var cancellation=SqlReadCancellation.Register(command,token);
            using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
            if(reader.FieldCount!=EstimateScalarBeforeOrdinal+1)
                throw new InvalidDataException("Unexpected legal material note field count.");
            var notes=DecodeEligibleRows(reader,chunk,(r,contract,id)=>
                DecodeCompanyMaterialNote(r,contract,id,budget),token);
            foreach(var note in notes.OfType<SqlNoteWriteBaseline>())yield return note;
        }
    }

    // Both transports keep exactly the same owner SQL, field layout and decoder.
    internal static string EstimatePaletteSql(string targets) => EstimateScalarSql(targets, "cost_color",
        ",CASE WHEN requested.mask=1 THEN p.note ELSE NULL END");

    // Exact two substitutions independently compared against the native JSON
    // query with the physical parent PK proved. Everything else, including
    // owner/head/tail, stage-source, foreign acts, schema and raw field
    // layout, remains byte-identical. Cache query text only, never key proof.
    // If the shared baseline drifts this optional shape falls back unchanged.
    private static readonly Lazy<string?> VerifiedEstimatePaletteParentJoin=new(BuildEstimatePaletteParentJoinSql);
    internal static string EstimatePaletteJsonSql(bool parentKeyProved) =>
        parentKeyProved ? VerifiedEstimatePaletteParentJoin.Value ?? EstimatePaletteSql(EstimatePaletteJsonSource)
            : EstimatePaletteSql(EstimatePaletteJsonSource);

    private static string? BuildEstimatePaletteParentJoinSql()
    {
        string baseline=EstimatePaletteSql(EstimatePaletteJsonSource);
        const string join="JOIN dbo.positions p ON p.system_id=sy.id AND p.id=requested.position_id";
        const string extraJoin="\nLEFT JOIN dbo.positions paletteParent ON paletteParent.id=p.parent_id AND paletteParent.system_id=p.system_id AND paletteParent.parent_id IS NULL AND ISNULL(paletteParent.out_of_kp,0)=0";
        const string begin="AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions np";
        const string end="AND np.parent_id IS NULL AND ISNULL(np.out_of_kp,0)=0))";
        const string expected="AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions np WHERE np.id=p.parent_id AND np.system_id=p.system_id AND np.parent_id IS NULL AND ISNULL(np.out_of_kp,0)=0))";
        const string replacement="AND (p.parent_id IS NULL OR paletteParent.id IS NOT NULL)";
        static int Once(string text,string fragment)
        {
            int index=text.IndexOf(fragment,StringComparison.Ordinal);
            return index>=0&&index==text.LastIndexOf(fragment,StringComparison.Ordinal)?index:-1;
        }
        int start=Once(baseline,begin),tail=Once(baseline,end);
        if(start<0||tail<start||Once(baseline,join)<0||baseline.Contains("paletteParent",StringComparison.Ordinal)||
            !baseline.Contains("AND c.stage_of IS NULL AND p.stage_src IS NULL",StringComparison.Ordinal))
            return null;
        string original=baseline[start..(tail+end.Length)];
        if(Regex.Replace(original,@"\s+"," ")!=expected)return null;
        string candidate=baseline.Replace(join,join+extraJoin,StringComparison.Ordinal).Replace(original,replacement,StringComparison.Ordinal);
        return Once(candidate,join+extraJoin)>=0&&Once(candidate,replacement)>=0&&
            candidate.Replace(join+extraJoin,join,StringComparison.Ordinal).Replace(replacement,original,StringComparison.Ordinal)==baseline
            ? candidate : null;
    }

    internal static (SqlNoteWriteBaseline Color, SqlNoteWriteBaseline? Note) DecodeEstimatePaletteRow(
        SqlDataReader reader, long contractId, long positionId, SqlFeedProjectionBudget budget, bool requestNote)
    {
        const int noteOrdinal = EstimateScalarOwnerOrdinal + 15;
        var color = ReadEstimateScalarOriginal(reader, contractId, positionId, budget, "cost_color");
        if (!requestNote) return (color, null);
        budget.Charge(reader, noteOrdinal);
        return (color, color.WithPairedEstimateNote(reader, noteOrdinal));
    }

    private const string Schema32NoteEligibility = "AND (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ") " +
        "AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0 " + NoAgreementMapping;

    // Only the separately admitted synthetic schema32 note adapter calls this.
    // Reuse the same result layout, plain ownership predicates and bounded SQL
    // batch. The caller has already checked exact owned fixture provenance.
    internal static IReadOnlyList<SqlNoteWriteBaseline> ReadSchema32Notes(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets, CancellationToken token = default,
        SqlFeedProjectionBudget? budget = null, string field = "note",
        bool estimateScalarOnly = false, bool allowIneligible = false, bool requireUnsignedColor = false)
    {
        field = SqlNoteWriteBaseline.RequireTextField(field, schema32Fixture: true);
        var costText = field is "cost_note" or "cost_color";
        if (requireUnsignedColor && field != "cost_color")
            throw new ArgumentException("Unsigned color policy requires cost_color.");
        if ((estimateScalarOnly && !SqlNoteWriteBaseline.IsEstimateScalarField(field)) ||
            (allowIneligible && ((!estimateScalarOnly && !costText) || tx.IsolationLevel != IsolationLevel.Snapshot)))
            throw new ArgumentException("Only displayed owned note or cost-text Snapshots may omit ineligible targets.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted) ||
            targets.Count is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions)
            throw new InvalidOperationException("Active bounded schema32 fixture read required.");
        if ((estimateScalarOnly || costText) && (targets.Any(t => t.ContractId <= 0 || t.PositionId <= 0) ||
            targets.Select(t => t.PositionId).Distinct().Count() != targets.Count))
            throw new ArgumentException("Exact distinct displayed note targets required.", nameof(targets));
        var textBudget = budget ?? new SqlFeedProjectionBudget();
        if(estimateScalarOnly && costText && field=="cost_note" && allowIneligible)
            return ReadCore(conn,tx,targets,CompanyMaterialNoteSql("(VALUES {{targets}}) requested(contract_id,position_id,ordinal)"),
                (reader,contractId,positionId)=>DecodeCompanyMaterialNote(reader,contractId,positionId,textBudget),
                null,token,allowIneligible:true).OfType<SqlNoteWriteBaseline>().ToArray();
        if (estimateScalarOnly)
            return ReadCore(conn, tx, targets,
                EstimateScalarSql("(VALUES {{targets}}) requested(contract_id,position_id,ordinal)", field,
                    lockBasisRule: tx.IsolationLevel == IsolationLevel.ReadCommitted),
                (reader, contractId, positionId) => ReadEstimateScalarOriginal(reader, contractId, positionId, textBudget, field),
                null, token, allowIneligible: allowIneligible);

        if (costText)
        {
            var ordinary = ReadCore(conn, tx, targets, CostTextSql(field, requireUnsignedColor: requireUnsignedColor),
                (reader, contractId, positionId) => ReadCostTextOriginal(reader, contractId, positionId, field, textBudget),
                null, token, allowIneligible: allowIneligible);
            // Only the optional exact displayed Snapshot can discover a
            // linked original; writes and inverses select their captured route.
            if (!(allowIneligible && field == "cost_note") || ordinary.Count == targets.Count)
                return ordinary;
            var admitted = ordinary.Select(o => o.PositionId).ToHashSet();
            var remaining = targets.Where(t => !admitted.Contains(t.PositionId)).ToArray();
            var linked = ReadSchema32Notes(conn, tx, remaining, token, textBudget, field,
                estimateScalarOnly: true, allowIneligible: true);
            return ordinary.Concat(linked).ToArray();
        }
        var template = GenericSchema32NoteSql(field, tx.IsolationLevel == IsolationLevel.ReadCommitted);
        return ReadCore(conn, tx, targets, template,
            (reader, contractId, positionId) =>
            {
                textBudget.ChargeIdentity(reader);
                textBudget.Charge(reader, 6);
                if (field == "basis" && !BasisAllowed(reader, 11, textBudget))
                    throw new SqlWriteDependencyException("У этой формы сметы нет колонки «Обоснование».");
                return new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture: true, field: field);
            }, null, token);
    }

    internal static string GenericSchema32NoteSql(string field, bool writing)
    {
        if(field is not ("note" or "name" or "unit" or "basis"))
            throw new ArgumentException("Exact generic note field required.",nameof(field));
        // Basis eligibility depends on the current form rule; keep its exact
        // matching rule/range through write commit, not a Snapshot display read.
        var tagHint = writing ? " WITH (HOLDLOCK)" : "";
        var sql = WithSchema32Eligibility(CandidateSql).Replace("{{value}}", "p.[" + field + "]")
            .Replace("{{extra}}", field == "basis" ? $",(SELECT t.rules FROM dbo.tags t{tagHint} WHERE t.[key]=c.form)" : "")
            .Replace("{{lockPredicate}}", "AND ISNULL(p.out_of_kp,0)=0 AND c.locked=0");
        if(!writing) return sql;
        // Both validation and the post-journal native proof use this selected
        // root. Never scan peer positions to locate the requested primary ID.
        // Never scan another writer's X-locked position for an incoming edge
        // after DML. Unnamed seeks allow equivalent indexes; an unsupported
        // plan is refused by the same predicate in validation BEFORE mutation.
        return SplitIndependentIncomingEdges(sql)
            .Replace("dbo.positions ch WHERE", "dbo.positions ch WITH(FORCESEEK) WHERE", StringComparison.Ordinal)
            .Replace("JOIN dbo.positions p ON p.id=requested.position_id",
                "JOIN dbo.positions p WITH(FORCESEEK) ON p.id=requested.position_id",StringComparison.Ordinal)
            .TrimEnd().TrimEnd(';')+" OPTION(FORCE ORDER);";
    }

    private static string CostTextSql(string field, bool includeColor = false, bool requireUnsignedColor = false) => WithSchema32Eligibility(CandidateSql)
        .Replace(PlainPositionEligibility,
            requireUnsignedColor ? EstimateColorPositionEligibility :
                includeColor ? MaterialNoteComponentEligibility :
                field == "cost_note" ? MaterialNotePositionEligibility : CostTextPositionEligibility, StringComparison.Ordinal)
        .Replace("{{value}}", "p.[" + field + "]", StringComparison.Ordinal)
        .Replace("{{extra}}", includeColor ? ",p.parent_id,p.cost_color" : ",p.parent_id", StringComparison.Ordinal)
        .Replace("{{lockPredicate}}", "AND ISNULL(p.out_of_kp,0)=0" +
            (requireUnsignedColor ? " AND c.locked=0" : ""), StringComparison.Ordinal);

    // Component originals from the displayed Snapshot, with both cost
    // columns in one bounded query and one shared text budget. The caller
    // owns fixture provenance and the feed cursor for this transaction.
    internal static IReadOnlyList<(SqlNoteWriteBaseline Note, SqlNoteWriteBaseline Color)> ReadSchema32CostTexts(
        SqlConnection conn, SqlTransaction tx, IReadOnlyList<(long ContractId, long PositionId)> targets,
        CancellationToken token, SqlFeedProjectionBudget budget) =>
        ReadSchema32ComponentValues(conn, tx, targets, token, budget, includeQuantity: false, includeNumeric: false)
            .Select(pair => (pair.Note, pair.Color ??
                throw new SqlWriteDependencyException("Component color requires an exact direct child."))).ToArray();

    internal sealed record ComponentValues(SqlNoteWriteBaseline Note, SqlNoteWriteBaseline? Color,
        IReadOnlyList<SqlPurchasePriceOriginal> Numbers);

    // One bounded result for the material component text and numeric cells.
    // The parent JSON is used only to preserve legacy RefreshAreaParent:
    // quantity on an area-summary child still needs the dependent writer.
    internal static IReadOnlyList<ComponentValues> ReadSchema32ComponentValues(
        SqlConnection conn, SqlTransaction tx, IReadOnlyList<(long ContractId, long PositionId)> targets,
        CancellationToken token, SqlFeedProjectionBudget budget, bool includeQuantity, bool includeNumeric = true)
    {
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot ||
            targets.Count is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions ||
            targets.Any(t => t.ContractId <= 0 || t.PositionId <= 0) ||
            targets.Select(t => t.PositionId).Distinct().Count() != targets.Count)
            throw new ArgumentException("Exact bounded owned component Snapshot required.");
        // Newly admitted roots carry only a note. No color value is read
        // or charged for a root in this bounded component fallback.
        var sql = CostTextSql("cost_note", includeColor: true);
        if (includeNumeric)
            sql = sql.Replace(",p.parent_id,p.cost_color", ",p.parent_id,p.cost_color,p.purchase_price," +
                (includeQuantity ? "p.qty" : "CAST(NULL AS float)") + ",p.formulas," +
                (includeQuantity ? ComponentParentExtra : "CAST(NULL AS nvarchar(max))") +
                ",p.extra_json,c.locked", StringComparison.Ordinal);
        sql = sql.Replace(",p.parent_id,p.cost_color", ",p.parent_id,CASE WHEN p.parent_id IS NOT NULL THEN p.cost_color END",
            StringComparison.Ordinal);
        return ReadCore(conn, tx, targets, sql, (reader, contractId, positionId) =>
        {
            var note = ReadCostTextOriginal(reader, contractId, positionId, "cost_note", budget);
            SqlNoteWriteBaseline? color = null;
            if (note.ParentId is not null)
            {
                budget.Charge(reader, 12);
                color = note.WithProjectedText(reader, "cost_color", 12);
            }
            if (!includeNumeric || note.ParentId is null ||
                !SqlPurchasePriceOriginal.IsPlainManualArea(reader, 17, budget)) return new ComponentValues(note, color, []);
            budget.Charge(reader, 15);
            var identity = new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture: true,
                valueOrdinal: 6, parentOrdinal: 11, componentNumeric: true);

            var map = SqlWriteValue.From(reader.IsDBNull(15) ? null : reader.GetString(15));
            var purchase = new SqlPurchasePriceOriginal(identity,
                SqlWriteValue.From(reader.IsDBNull(13) ? null : reader.GetDouble(13)), map, SqlPositionNumericField.PurchasePrice);
            return new ComponentValues(note, color, includeQuantity && !SqlFlag.Read(reader, 18) &&
                SqlPurchasePriceOriginal.IsPlainManualArea(reader, 16, budget)
                ? [purchase, new(identity, SqlWriteValue.From(reader.IsDBNull(14) ? null : reader.GetDouble(14)),
                    map, SqlPositionNumericField.Quantity)]
                : [purchase]);
        }, null, token, allowIneligible: true);
    }

    private static SqlNoteWriteBaseline ReadCostTextOriginal(SqlDataReader reader, long contractId,
        long positionId, string field, SqlFeedProjectionBudget budget)
    {
        budget.ChargeIdentity(reader);
        budget.Charge(reader, 6);
        return new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture: true,
            field: field, parentOrdinal: 11);
    }

    internal static bool BasisAllowed(IDataRecord reader, int rulesOrdinal, SqlFeedProjectionBudget budget, int formOrdinal = 9)
    {
        budget.Charge(reader, rulesOrdinal);
        return GmcSmeta.Core.Domain.AreaCellPresentation.IsBasisAllowed(reader.IsDBNull(formOrdinal) ? "" : reader.GetString(formOrdinal),
            SqlServerDatabase.BasisRule(reader.IsDBNull(rulesOrdinal) ? null : reader.GetString(rulesOrdinal)));
    }

    // Negative evidence only, from the Materials rows decoded inside this call's Snapshot.
    // A missing child or missing/unknown procurement identity never proves eligibility.
    internal sealed class MaterialRootReview(System.Data.Common.DbTransaction source, long owner, SqlWriteFeedCursor cursor)
    {
        private HashSet<long>? excluded;

        internal long Observe(CostMaterialsPosition row, bool hasChild)
        {
            if (row.ParentId is null && row.Id > 0 && (hasChild || row.NativeProcurementId is > 0))
                (excluded ??= []).Add(row.Id);
            return row.Id;
        }

        internal bool IsCurrent(System.Data.Common.DbConnection conn, System.Data.Common.DbTransaction tx, long contract, Guid? epoch) =>
            owner == contract && cursor.ProtocolEpoch == epoch && !cursor.IsPartial &&
            ReferenceEquals(source, tx) && ReferenceEquals(tx.Connection, conn) && tx.IsolationLevel == IsolationLevel.Snapshot;

        internal IReadOnlyList<(long ContractId, long PositionId)> Remaining(System.Data.Common.DbConnection conn,
            System.Data.Common.DbTransaction tx, IReadOnlyList<(long ContractId, long PositionId)> targets) =>
            !cursor.IsPartial && ReferenceEquals(source, tx) && ReferenceEquals(tx.Connection, conn) &&
            tx.IsolationLevel == IsolationLevel.Snapshot && excluded is { Count: > 0 } ids
                ? targets.Where(t => t.ContractId != owner || !ids.Contains(t.PositionId)).ToArray() : targets;
    }

    // The full Estimate opening already obtained c.company_id in its native
    // identity query. This is negative evidence ONLY: PlainOwnerEligibility
    // requires an SQL NULL, so no strict root original can be returned. Keep
    // the current Snapshot, owner and epoch; never infer scalar note/color or
    // component admission from this exclusion.
    internal sealed class CompanyRootExclusion(System.Data.Common.DbTransaction source,
        SqlSectionIdentity owner,SqlWriteFeedCursor cursor)
    {
        internal bool Excludes(System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,
            Guid? expectedEpoch,IReadOnlyList<(long ContractId,long PositionId)> targets) =>
            owner is {Schema32Fixture:true,Kind:"kp",CompanyId:>0,Locked:false,StageOf:null} &&
            !cursor.IsPartial && cursor.ProtocolEpoch!=Guid.Empty && expectedEpoch==cursor.ProtocolEpoch && owner.ProtocolEpoch==cursor.ProtocolEpoch &&
            ReferenceEquals(source,tx) && ReferenceEquals(tx.Connection,conn) && tx.IsolationLevel==IsolationLevel.Snapshot &&
            targets.Count!=0 && targets.All(t=>t.ContractId==owner.ContractId);

        // Match the exact ordinary company parent role independently exercised.
        // The existing JSON transport is still available for every other owner.
        internal bool ExcludesPaletteParentJoin(System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,
            Guid? expectedEpoch,IReadOnlyList<(long ContractId,long PositionId)> targets) =>
            owner is {AgreementId:null,BaseContractId:null} && Excludes(conn,tx,expectedEpoch,targets);

        // The Materials scalar fallback is narrower than the plain root
        // negative. Keep its exact independent company owner and target
        // validation before omitting any ordinary NULL-company reader.
        internal bool ExcludesMaterials(System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,
            Guid? expectedEpoch,IReadOnlyList<(long ContractId,long PositionId)> targets) =>
            owner is {AgreementId:null,BaseContractId:null,Form:"" or "kp",AnnexNumber:""} &&
            Excludes(conn,tx,expectedEpoch,targets) && targets.All(t=>t.PositionId>0) &&
            targets.Select(t=>t.PositionId).Distinct().Count()==targets.Count;
    }
    // Validate the full selection and its provenance even when every row is
    // excluded by same-Snapshot negative evidence. Both reads reuse this gate.
    internal static IReadOnlyList<(long ContractId, long PositionId)> PrepareReviewTargets(
        SqlConnection conn, SqlTransaction tx, string nonce,
        IReadOnlyList<(long ContractId, long PositionId)> targets, CancellationToken token,
        MaterialRootReview? materialRootReview)
    {
        if (targets.Count is < 1 or > GmcSmeta.Core.Domain.EstimateDragPlan.MaxPositions ||
            targets.Any(t => t.ContractId <= 0 || t.PositionId <= 0) ||
            targets.Select(t => t.PositionId).Distinct().Count() != targets.Count)
            throw new ArgumentException("Exact bounded review target set required.", nameof(targets));
        // Large UI selections belong to one displayed Snapshot. Do not reuse
        // provenance across multiple READ COMMITTED statements.
        if (targets.Count > SqlNoteWriteBaseline.MaxRefreshPositions && tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Large eligibility review requires one Snapshot.");
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce, token);
        // Check the budget, all IDs and fixture provenance before omitting any keyed SELECT.
        return materialRootReview?.Remaining(conn, tx, targets) ?? targets;
    }

    // Review-only query: never returns writable baseline objects or uses
    // a synthetic protocol epoch. Schema32 introduces agreement ownership.
    // Keep linked/mapped contracts outside the first narrow note candidate.
    internal static IReadOnlyList<long> ReviewSchema32NoteTargets(SqlConnection conn, SqlTransaction tx, string nonce,
        IReadOnlyList<(long ContractId, long PositionId)> targets, CancellationToken token = default,
        bool allowSignedPurchase = false, MaterialRootReview? materialRootReview = null,
        CompanyRootExclusion? companyRootExclusion = null, Guid? expectedEpoch = null)
    {
        targets = PrepareReviewTargets(conn, tx, nonce, targets, token, materialRootReview);
        token.ThrowIfCancellationRequested();
        if (companyRootExclusion?.Excludes(conn,tx,expectedEpoch,targets)==true)
        {
            GmcSmeta.Core.StartupTrace.Sample("estimate_strict_company_roots_review_skipped",targets.Count,
                (targets.Count+SqlNoteWriteBaseline.MaxRefreshPositions-1)/SqlNoteWriteBaseline.MaxRefreshPositions);
            return Array.Empty<long>();
        }
        var eligible = new List<long>();
        foreach (var chunk in targets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
        {
            token.ThrowIfCancellationRequested();
            using var command = new SqlCommand { Connection = conn, Transaction = tx, CommandTimeout = 30 };
            command.CommandText = """
                SELECT requested.ordinal,p.id FROM (VALUES {{targets}}) requested(contract_id,position_id,ordinal)
                JOIN dbo.positions p ON p.id=requested.position_id JOIN dbo.systems sy ON sy.id=p.system_id
                JOIN dbo.contracts c ON c.id=sy.contract_id JOIN dbo.objects o ON o.id=c.object_id
                WHERE c.id=requested.contract_id
                """ + " " + Schema32NoteEligibility + " " + PlainEligibility.Replace("{{lockPredicate}}", "AND ISNULL(p.out_of_kp,0)=0" + (allowSignedPurchase ? "" : " AND c.locked=0")) + " ORDER BY requested.ordinal;";
            command.CommandText = command.CommandText.Replace("{{targets}}", BindTargets(command, chunk, null));
            using var cancel = SqlReadCancellation.Register(command, token);
            using var reader = command.ExecuteReader();
            var previous = -1;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                var ordinal = reader.GetInt32(0);
                var id = SqlInteger.ReadInt64(reader, 1);
                if (ordinal <= previous || ordinal >= chunk.Length || id != chunk[ordinal].PositionId)
                    throw new InvalidDataException("Ambiguous review target result.");
                previous = ordinal;
                eligible.Add(id);
            }
            if (reader.NextResult()) throw new InvalidDataException("Unexpected review result.");
        }
        token.ThrowIfCancellationRequested();
        return eligible.AsReadOnly();
    }

    internal static IReadOnlyList<T> Read<T>(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets, SqlPlainPositionField field,
        Func<SqlDataReader, long, long, T> project,
        SqlPositionNumericField numericField = SqlPositionNumericField.PurchasePrice, bool includeMarkupCost = false,
        bool schema32Fixture = false, bool requireInEstimate = false, bool includeComponents = false,
        CancellationToken token = default, bool allowIneligible = false, bool includeComponentQuantity = false,
        bool includeComponentPurchase = false,bool independentMaterialPrice=false,SqlSectionIdentity? numericOwner=null)
    {
        if(independentMaterialPrice && (!schema32Fixture || field!=SqlPlainPositionField.Numeric || !requireInEstimate ||
                includeComponents || includeMarkupCost || numericField is not (SqlPositionNumericField.SalePrice or SqlPositionNumericField.PurchasePrice)) ||
            numericOwner is not null && (!independentMaterialPrice || !SqlNoteWriteBaseline.IsIndependentNumericOwner(numericOwner) ||
                targets.Any(t=>t.ContractId!=numericOwner.ContractId)))
            throw new SqlWriteDependencyException("Exact independent material-price read required.");
        if (includeComponents && (!schema32Fixture || field != SqlPlainPositionField.Numeric ||
            numericField is not (SqlPositionNumericField.Quantity or SqlPositionNumericField.PurchasePrice or SqlPositionNumericField.ManualArea)))
            throw new ArgumentException("Only reviewed owned component numeric originals are supported.");
        if (allowIneligible && (!includeComponents || numericField != SqlPositionNumericField.ManualArea ||
            tx.IsolationLevel != IsolationLevel.Snapshot))
            throw new ArgumentException("Optional component area admission requires the displayed Snapshot.");
        if (includeComponentPurchase && !includeComponentQuantity)
            throw new ArgumentException("Component purchase requires the same unsigned Estimate quantity projection.");
        if (includeComponentQuantity && (!includeComponents || !allowIneligible ||
            numericField != SqlPositionNumericField.ManualArea))
            throw new ArgumentException("Optional component quantity requires the displayed unsigned area projection.");
        if (numericField == SqlPositionNumericField.ManualArea && !schema32Fixture)
            throw new ArgumentException("Manual area requires the reviewed owned schema32 route.");
        if (schema32Fixture && field != SqlPlainPositionField.Numeric)
            throw new ArgumentException("Only reviewed fixture32 numeric fields are admitted.");
        if (includeMarkupCost && (field != SqlPlainPositionField.Numeric || numericField != SqlPositionNumericField.WorkSell))
            throw new ArgumentException("Markup cost is only read with work sell.");
        if (targets.Count is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions)
            throw new ArgumentOutOfRangeException(nameof(targets));
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
            throw new InvalidOperationException("Active original-read transaction required.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        var template = field switch
        {
            SqlPlainPositionField.Note => CandidateSql.Replace("{{value}}", "p.note")
                .Replace("{{extra}}", "").Replace("{{lockPredicate}}", "AND c.locked=0"),
            // Purchase price is editable even in signed documents. All other narrow
            // eligibility/ownership restrictions remain identical. Do not fetch the note.
            SqlPlainPositionField.Numeric => CandidateSql.Replace("{{value}}", "CAST(NULL AS nvarchar(max))")
                .Replace("{{extra}}", ",p.[" + SqlPositionNumericPolicy.Column(numericField) + "]," +
                    (SqlPositionNumericPolicy.HasFormula(numericField) ? "p.formulas" : "CAST(NULL AS nvarchar(max))") +
                    (includeMarkupCost ? ",p.work_cost" : "") +
                    (numericField == SqlPositionNumericField.ManualArea && !includeComponents || independentMaterialPrice ? ",p.extra_json" : "") +
                    (includeComponents ? ",p.parent_id," +
                        (numericField is SqlPositionNumericField.Quantity or SqlPositionNumericField.ManualArea
                            ? ComponentParentExtra : "CAST(NULL AS nvarchar(max))") +
                        ",p.extra_json" + (includeComponentQuantity ? ",p.qty,p.formulas" : "") +
                        (includeComponentPurchase ? ",p.purchase_price" : "") : ""))
                .Replace("{{lockPredicate}}", (SqlPositionNumericPolicy.RequiresUnsigned(numericField) ? "AND c.locked=0 " : "") +
                    (SqlPositionNumericPolicy.HasFormula(numericField) && !requireInEstimate && !includeComponents ? "" : "AND ISNULL(p.out_of_kp,0)=0")),
            _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
        if (schema32Fixture)
            template = WithSchema32Eligibility(template);
        if (includeComponents)
            template = template.Replace(PlainPositionEligibility, CostTextPositionEligibility, StringComparison.Ordinal);
        if(independentMaterialPrice)
        {
            template=template.Replace(PlainPositionEligibility,IndependentMaterialPriceEligibility(numericField,holdFact:true),StringComparison.Ordinal);
            if(numericOwner is not null)template=template.Replace("c.company_id IS NULL",CompanyWorkOwnerPredicate,StringComparison.Ordinal);
        }
        return ReadCore(conn, tx, targets, template, project, null, token, allowIneligible,numericOwner:numericOwner);
    }

    // Absolute retail owns only the native price/key. Plan additionally
    // owns absence of a non-NULL fact (zero is a fact). The unique
    // procurement.position_id key bounds the missing/existing-key range;
    // hold it through the terminal journal read and COMMIT.
    private static string MaterialFactAbsent(bool hold) =>
        "NOT EXISTS(SELECT 1 FROM dbo.procurement pr" +
        (hold ? " WITH(HOLDLOCK,FORCESEEK)" : "") +
        " WHERE pr.position_id=p.id AND pr.cost_price IS NOT NULL)";

    internal static string IndependentMaterialPriceEligibility(SqlPositionNumericField field,bool holdFact) =>
        IndependentRootWithoutProcurement(lockAbsence:false,splitIncoming:true) +
        " AND sy.stage_sys_src IS NULL AND c.locked=0" +
        (field==SqlPositionNumericField.PurchasePrice ? " AND "+MaterialFactAbsent(holdFact) : "");

    internal static string IndependentMaterialPriceReceiptEligibility(SqlPositionNumericField field) =>
        IndependentMaterialPriceEligibility(field,holdFact:true)+" "+ActiveKpArchive+" "+NoAgreementMapping;

    private static readonly string MaterialPricePlanFlag = "CASE WHEN "+MaterialFactAbsent(false)+
        " THEN CAST(1 AS bit) ELSE CAST(0 AS bit) END";

    // Large company Summary openings (and equivalent readback selections)
    // previously repeated the incoming-edge anti scans inside a wide VALUES
    // projection. Materialize only bounded numeric keys and each exact
    // global incoming reference once. None of these edges may be scoped to
    // the displayed contract: a foreign incoming reference still vetoes it.
    private const string MaterialPriceRequestedKeys = """
        DECLARE @materialPriceTargets TABLE (ordinal int PRIMARY KEY CLUSTERED,contract_id bigint NOT NULL,position_id bigint NOT NULL);
        INSERT INTO @materialPriceTargets (ordinal,contract_id,position_id)
        SELECT requested.ordinal,requested.contract_id,requested.position_id
        FROM (VALUES {{targets}}) requested(contract_id,position_id,ordinal);
        DECLARE @materialPriceBlocked TABLE (id bigint PRIMARY KEY);
        INSERT INTO @materialPriceBlocked (id)
        SELECT k.position_id FROM @materialPriceTargets k INNER HASH JOIN dbo.positions ch ON ch.parent_id=k.position_id
        UNION
        SELECT k.position_id FROM @materialPriceTargets k INNER HASH JOIN dbo.positions ch ON ch.stage_src=k.position_id
        UNION
        SELECT k.position_id FROM @materialPriceTargets k JOIN dbo.act_lines al ON al.position_id=k.position_id
        UNION
        SELECT k.position_id FROM @materialPriceTargets k JOIN dbo.shipment_lines sl ON sl.position_id=k.position_id
        UNION
        SELECT k.position_id FROM @materialPriceTargets k JOIN dbo.movements m ON m.position_id=k.position_id;
        DECLARE @materialPriceEligible TABLE (ordinal int PRIMARY KEY CLUSTERED,position_id bigint NOT NULL,epoch uniqueidentifier NULL,plan_allowed bit NOT NULL);
        """;

    // Exposed internally for exact old/new native Snapshot comparison. There
    // is still precisely one returned result and one provider round trip.
    internal static string IndependentMaterialPriceReadSql(bool companyOwner,bool bounded)
    {
        var sql=WithSchema32Eligibility(CandidateSql)
            .Replace(PlainPositionEligibility,IndependentMaterialPriceEligibility(SqlPositionNumericField.SalePrice,false),StringComparison.Ordinal)
            .Replace("{{lockPredicate}}","AND ISNULL(p.out_of_kp,0)=0",StringComparison.Ordinal)
            .Replace("{{value}}","CAST(NULL AS nvarchar(max))",StringComparison.Ordinal)
            .Replace("{{extra}}",",p.price,p.purchase_price,p.formulas,"+MaterialPricePlanFlag+",p.extra_json",StringComparison.Ordinal);
        if(companyOwner)sql=sql.Replace("c.company_id IS NULL",CompanyWorkOwnerPredicate,StringComparison.Ordinal);
        if(!bounded || !companyOwner)return sql;
        const string order="ORDER BY requested.ordinal;";
        int source=sql.IndexOf(KeyedPositions,StringComparison.Ordinal);
        int tail=sql.IndexOf(order,StringComparison.Ordinal);
        if(source<1 || tail<=source)throw new InvalidOperationException("Expected exact material-price read template.");
        // All owner, epoch, schema, archive, contract-link and row-shape
        // predicates remain in the native narrow proof; only these five
        // exact NOT EXISTS tests become a single distinct numeric map.
        var eligibility=sql[source..tail]
            .Replace(KeyedPositions,"FROM @materialPriceTargets requested JOIN dbo.positions p ON p.id=requested.position_id",StringComparison.Ordinal)
            .Replace(SplitIndependentIncomingEdges(NoIncomingPosition),"NOT EXISTS(SELECT 1 FROM @materialPriceBlocked b WHERE b.id=p.id)",StringComparison.Ordinal)
            .Replace("AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)","",StringComparison.Ordinal)
            .Replace("AND "+NoShipmentHistory,"",StringComparison.Ordinal)
            .Replace("AND "+NoMovementHistory,"",StringComparison.Ordinal);
        // The plan bit is captured together with eligibility. SQL NULL fact
        // means absent; zero is still a fact. Do not fetch a formula/text
        // or alter the material-price receipt's independent locking checks.
        var narrow="INSERT INTO @materialPriceEligible (ordinal,position_id,epoch,plan_allowed) "+
            "SELECT requested.ordinal,p.id,pm.epoch,"+MaterialPricePlanFlag+" "+eligibility+";\n";
        // Same immutable Snapshot; these PKs were already proved by the
        // eligibility statement. Fetch native (unconverted) owner and system
        // display names and position values in original ordinal order, with
        // no wide join to history tables or repeated correlated guard.
        var projected=sql[..source]
            .Replace("pm.epoch","requested.epoch AS epoch",StringComparison.Ordinal)
            .Replace(MaterialPricePlanFlag,"CAST(requested.plan_allowed AS bit)",StringComparison.Ordinal);
        return MaterialPriceRequestedKeys+"\n"+narrow+projected+"""
            FROM @materialPriceEligible requested INNER LOOP JOIN dbo.positions p ON p.id=requested.position_id
            INNER LOOP JOIN dbo.systems sy ON sy.id=p.system_id
            INNER LOOP JOIN dbo.contracts c ON c.id=sy.contract_id
            ORDER BY requested.ordinal;
            """;
    }

    // Transport only. Keep the same ordered keys, global incoming-edge map,
    // owner predicates, native price columns and optional plan bit.
    internal static string CompanyMaterialPricePacketSql() =>
        IndependentMaterialPriceReadSql(true,true).Replace(
            "(VALUES {{targets}}) requested(contract_id,position_id,ordinal)",EstimatePaletteJsonSource,StringComparison.Ordinal);

    // Same exact predicates and result columns as the direct <=256-key
    // original; evaluate JSON key transport independently of the global map.
    internal static string CompanyMaterialPriceDirectPacketSql() => IndependentMaterialPriceReadSql(true,false)
        .Replace(KeyedPositions,"FROM "+EstimatePaletteJsonSource+" JOIN dbo.positions p ON p.id=requested.position_id",StringComparison.Ordinal);

    internal static void BindCompanyMaterialPricePacket(SqlCommand command,IReadOnlyList<(long ContractId,long PositionId)> targets)
    {
        if(targets.Count<=SqlNoteWriteBaseline.MaxRefreshPositions || targets.Count>EstimatePaletteLargePacket)
            throw new ArgumentOutOfRangeException(nameof(targets));
        BindPositionMaskJson(command,targets,new int[targets.Count]);
    }

    // One Snapshot query for both missing material price operands (the same
    // CandidateSql identity and logical map, no supplier join). The optional
    // plan is emitted only where the physical fact is absent.
    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadIndependentMaterialPrices(
        SqlConnection conn,SqlTransaction tx,IReadOnlyList<(long ContractId,long PositionId)> targets,
        SqlFeedProjectionBudget budget,CancellationToken token,SqlSectionIdentity? numericOwner)
    {
        if(tx.IsolationLevel!=IsolationLevel.Snapshot || !ReferenceEquals(tx.Connection,conn) ||
            numericOwner is not null && (!SqlNoteWriteBaseline.IsIndependentNumericOwner(numericOwner) ||
                targets.Any(t=>t.ContractId!=numericOwner.ContractId)))
            throw new SqlWriteDependencyException("Exact displayed material-price owner required.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if(targets.Count>SqlNoteWriteBaseline.MaxRefreshPositions)
        {
            if(numericOwner is null)
                throw new ArgumentException("Expected a bounded set of unique company material prices.",nameof(targets));
            token.ThrowIfCancellationRequested();
            using var command=new SqlCommand(CompanyMaterialPriceDirectPacketSql(),conn,tx);
            BindCompanyMaterialPricePacket(command,targets);
            BindCompanyWorkOwner(command,numericOwner);
            using var timing=GmcSmeta.Core.StartupTrace.MeasureElapsed("company_material_prices_json_sql");
            using var cancellation=SqlReadCancellation.Register(command,token);
            using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
            if(reader.FieldCount!=16)throw new InvalidDataException("Unexpected material price projection.");
            return DecodeEligibleRows(reader,targets,Project,token).SelectMany(rows=>rows).ToArray();
        }
        var sql=IndependentMaterialPriceReadSql(numericOwner is not null,targets.Count>64);
        return ReadCore(conn,tx,targets,sql,Project,null,token,allowIneligible:true,numericOwner:numericOwner)
            .SelectMany(rows=>rows).ToArray();

        SqlPurchasePriceOriginal[] Project(SqlDataReader reader,long contract,long position)
        {
            budget.ChargeIdentity(reader);budget.Charge(reader,13);
            if(!SqlPurchasePriceOriginal.IsPlainManualArea(reader,15,budget))return Array.Empty<SqlPurchasePriceOriginal>();
            var identity=new SqlNoteWriteBaseline(reader,contract,position,schema32Fixture:true);
            if(numericOwner is not null)identity=identity.WithNumericOwner(numericOwner);
            SqlWriteValue map=SqlWriteValue.From(reader.IsDBNull(13)?null:reader.GetString(13));
            SqlWriteValue Number(int ordinal)=>SqlWriteValue.From(reader.IsDBNull(ordinal)?null:reader.GetDouble(ordinal));
            var sale=new SqlPurchasePriceOriginal(identity,Number(11),map,SqlPositionNumericField.SalePrice);
            return reader.GetBoolean(14)
                ? new[]{sale,new SqlPurchasePriceOriginal(identity,Number(12),map,SqlPositionNumericField.PurchasePrice)}
                : new[]{sale};
        }
    }

    // Only the standalone actual-cost markup path changes this one admission
    // rule. Other sale readers still reject any procurement row.
    private static readonly string MaterialFactMarkupPositionEligibility = PlainPositionEligibility.Replace(
        NoProcurement, "AND mf.cost_price IS NOT NULL", StringComparison.Ordinal);

    internal static readonly string MaterialFactMarkupReceiptEligibility =
        MaterialFactMarkupPositionEligibility + " " + ActiveKpArchive + " " + NoAgreementMapping;

    internal static readonly string MaterialNullFactPlanPositionEligibility = PlainPositionEligibility.Replace(
        NoProcurement, "AND mf.cost_price IS NULL", StringComparison.Ordinal);
    internal static readonly string MaterialNullFactPlanReceiptEligibility =
        MaterialNullFactPlanPositionEligibility + " " + ActiveKpArchive + " " + NoAgreementMapping;

    internal sealed record MaterialFactMarkupOriginal(SqlPurchasePriceOriginal Sale, long ProcurementId, SqlWriteValue Actual,
        SqlPurchasePriceOriginal? Plan = null);

    internal static MaterialFactMarkupOriginal ReadMaterialFactMarkupSale(
        SqlConnection conn, SqlTransaction tx, (long ContractId, long PositionId) target, CancellationToken token, bool nullFactPlan = false)
    {
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
            throw new ArgumentException("Exact bounded material markup originals required.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        var sql = WithSchema32Eligibility(CandidateSql)
            .Replace(PlainPositionEligibility, nullFactPlan ? MaterialNullFactPlanPositionEligibility :
                MaterialFactMarkupPositionEligibility, StringComparison.Ordinal)
            .Replace("CROSS JOIN dbo.gmc_write_protocol pm",
                "JOIN dbo.procurement mf ON mf.position_id=p.id CROSS JOIN dbo.gmc_write_protocol pm", StringComparison.Ordinal)
            .Replace("{{value}}", "CAST(NULL AS nvarchar(max))", StringComparison.Ordinal)
            .Replace("{{extra}}", ",p.price,p.formulas,mf.id,mf.cost_price,p.extra_json" +
                (nullFactPlan ? ",p.purchase_price" : ""), StringComparison.Ordinal)
            .Replace("{{lockPredicate}}", "AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0", StringComparison.Ordinal);
        var budget = new SqlFeedProjectionBudget();
        return ReadCore(conn, tx, [target], sql, (reader, contractId, positionId) =>
        {
            budget.ChargeIdentity(reader);
            budget.Charge(reader, 12);
            if (!SqlPurchasePriceOriginal.IsPlainManualArea(reader, 15, budget))
                throw new SqlWriteDependencyException("Строка площади требует связанного пересчёта.");
            var sale = new SqlPurchasePriceOriginal(new SqlNoteWriteBaseline(reader, contractId, positionId, schema32Fixture: true),
                SqlWriteValue.From(reader.IsDBNull(11) ? null : reader.GetDouble(11)),
                SqlWriteValue.From(reader.IsDBNull(12) ? null : reader.GetString(12)), SqlPositionNumericField.SalePrice);
            var plan = nullFactPlan
                ? new SqlPurchasePriceOriginal(sale.Identity, SqlWriteValue.From(reader.IsDBNull(16) ? null : reader.GetDouble(16)),
                    sale.Formulas, SqlPositionNumericField.PurchasePrice) : null;
            return new MaterialFactMarkupOriginal(sale, SqlInteger.ReadInt64(reader, 13),
                SqlWriteValue.From(reader.IsDBNull(14) ? null : reader.GetDouble(14)), plan);
        }, null, token).Single();
    }

    // An explicitly selected, unsigned Summary supplier group can edit only
    // position work_cost or work_sell. Procurement identity is verified by its group proof.
    // The global plain eligibility and MaterialFactMarkup remain unchanged.
    private static string SupplierWorkEligibility(string factGuard) => PlainPositionEligibility.Replace(
        NoProcurement, "AND EXISTS(SELECT 1 FROM dbo.procurement sg WHERE sg.position_id=p.id" +
        factGuard + " AND sg.supplier_id IS NOT NULL)", StringComparison.Ordinal);

    private static readonly string SummarySupplierWorkCostEligibility = SupplierWorkEligibility(" AND sg.cost_price IS NULL");
    private static readonly string SummarySupplierWorkSellWithFactEligibility = SupplierWorkEligibility("");
    internal static readonly string MixedOpeningSupplierWorkEligibility =
        SupplierWorkEligibility(" AND (requested.mask=1 OR sg.cost_price IS NULL)");

    internal static readonly string SummarySupplierWorkSellWithFactReceiptEligibility =
        SummarySupplierWorkSellWithFactEligibility + " " + ActiveKpArchive + " " + NoAgreementMapping;

    internal static readonly string SummarySupplierWorkCostReceiptEligibility =
        SummarySupplierWorkCostEligibility + " " + ActiveKpArchive + " " + NoAgreementMapping;

    internal static readonly string IndependentSummaryWorkReceiptEligibility =
        IndependentRootWithoutProcurement(lockAbsence: false) + " " + ActiveKpArchive + " " + NoAgreementMapping;

    // Same exact owner before/after DML and when opening company work cells.
    // All existing root/act/stage/archive predicates remain in the caller.
    internal const string CompanyWorkOwnerPredicate="c.company_id=@workCompany AND c.locked=0 AND sy.stage_sys_src IS NULL AND " +
        "((c.number COLLATE Latin1_General_100_BIN2=@workNumber COLLATE Latin1_General_100_BIN2 AND DATALENGTH(c.number)=DATALENGTH(@workNumber)) OR " +
        "(c.number IS NULL AND @workNumber IS NULL))";

    internal static void BindCompanyWorkOwner(SqlCommand command,SqlSectionIdentity owner)
    {
        if(!SqlNoteWriteBaseline.IsIndependentNumericOwner(owner))throw new SqlWriteDependencyException("Exact company work owner required.");
        command.Parameters.Add("@workCompany",SqlDbType.BigInt).Value=owner.CompanyId!.Value;
        command.Parameters.Add("@workNumber",SqlDbType.NVarChar,-1).Value=(object?)owner.Number??DBNull.Value;
    }

    // ReadCore validates every ordinal, in order, even after an optional overflow.
    // Count actual eligible prefix rows, not requested keys: SQL may omit ineligible rows.
    internal sealed class SupplierOpeningPrefix(int required)
    {
        private int kept;
        private bool overflow;
        internal int Mask(int ordinal) => ordinal < required ? 0 : 1;
        internal bool Charge(IDataRecord row, SqlFeedProjectionBudget budget)
        {
            if (overflow) return false;
            bool optional = Mask(row.GetInt32(10)) == 1;
            try { budget.ChargeIdentity(row); }
            catch (SqlWriteDependencyException) when (optional) { overflow = true; return false; }
            if (!optional) kept++;
            return true;
        }
        internal IEnumerable<T> Complete<T>(IReadOnlyList<T> rows) => overflow ? rows.Take(kept) : rows;
    }

    // One bounded query for the mounted feed; transaction/readback callers
    // request only their own field. Nullable SQL floats never pass through UI conversion.
    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadSummarySupplierWork(
        SqlConnection conn, SqlTransaction tx, IReadOnlyList<(long ContractId, long PositionId)> targets,
        CancellationToken token, SqlFeedProjectionBudget budget, SqlPositionNumericField? field = null,
        bool allowIneligible = false, bool includeMarkupCost = false, bool allowProcurementFact = false,
        int? strictOpeningPrefix = null, bool independentWork = false,SqlSectionIdentity? numericOwner=null)
    {
        if(numericOwner is not null && (!independentWork || !SqlNoteWriteBaseline.IsIndependentNumericOwner(numericOwner) ||
            targets.Any(t=>t.ContractId!=numericOwner.ContractId)))throw new SqlWriteDependencyException("Exact company work selection required.");
        if (independentWork && strictOpeningPrefix is not null)
            throw new ArgumentException("Independent work price requires its own field and root proof.");
        if (allowProcurementFact && field == SqlPositionNumericField.WorkCost)
            throw new ArgumentException("Existing invoice fact is allowed only for a supplier work-sell write or its read operands.");
        if (includeMarkupCost && field != SqlPositionNumericField.WorkSell)
            throw new ArgumentException("Exact markup cost requires a supplier work-sell original.");
        if (field is not (null or SqlPositionNumericField.WorkCost or SqlPositionNumericField.WorkSell))
            throw new ArgumentOutOfRangeException(nameof(field));
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted) ||
            allowIneligible && tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new ArgumentException("Active owned Summary transaction required.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        SupplierOpeningPrefix? prefix = null;
        if (strictOpeningPrefix is int count)
        {
            if (!allowIneligible || !allowProcurementFact || field is not null || includeMarkupCost ||
                count <= 0 || count >= targets.Count || targets.Count > SqlNoteWriteBaseline.MaxRefreshPositions ||
                targets.Any(t => t.ContractId != targets[0].ContractId || t.ContractId <= 0 || t.PositionId <= 0) ||
                targets.Distinct().Count() != targets.Count)
                throw new ArgumentException("Expected one bounded mixed supplier opening.", nameof(strictOpeningPrefix));
            prefix = new(count);
        }
        var primary = field ?? SqlPositionNumericField.WorkCost;
        var sql = SupplierWorkSql(field,includeMarkupCost,allowProcurementFact,prefix is not null,independentWork:independentWork);
        if(numericOwner is not null)sql=SplitIndependentIncomingEdges(sql.Replace("c.company_id IS NULL",CompanyWorkOwnerPredicate,StringComparison.Ordinal));
        var rows = ReadCore(conn, tx, targets, sql, (reader, contract, position) =>
        {
            if (prefix is null) budget.ChargeIdentity(reader);
            else if (!prefix.Charge(reader, budget)) return Array.Empty<SqlPurchasePriceOriginal>();
            var identity = new SqlNoteWriteBaseline(reader, contract, position, schema32Fixture: true);
            if(numericOwner is not null)identity=identity.WithNumericOwner(numericOwner);
            SqlWriteValue Native(int ordinal) => SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetDouble(ordinal));
            SqlPurchasePriceOriginal Read(int ordinal, SqlPositionNumericField selected, SqlWriteValue? cost = null) =>
                new(identity, Native(ordinal), SqlWriteValue.From(null), selected, cost);
            return field is null ? SupplierWorkPair(identity,Native(6),Native(11))
                : new[] { Read(6, primary, includeMarkupCost ? Native(11) : null) };
        }, prefix is null ? null : Enumerable.Range(0,targets.Count).Select(prefix.Mask).ToArray(), token, allowIneligible,numericOwner:numericOwner);
        return (prefix?.Complete(rows) ?? rows).SelectMany(row => row).ToArray();
    }

    // Only the fresh company Summary missing-work pair reads may use the
    // bounded set-based packet. Existing supplier/receipt/locking paths keep
    // ReadSummarySupplierWork and its original <=256-key transport unchanged.
    internal static string CompanyMissingWorkPacketSql() =>
        SplitIndependentIncomingEdges(SupplierWorkSql(null,false,false,false,independentWork:true)
            .Replace("c.company_id IS NULL",CompanyWorkOwnerPredicate,StringComparison.Ordinal))
            .Replace(KeyedPositions,"FROM "+EstimatePaletteJsonSource+" JOIN dbo.positions p ON p.id=requested.position_id",StringComparison.Ordinal);

    internal static IReadOnlyList<SqlPurchasePriceOriginal> ReadCompanyMissingWork(
        SqlConnection conn,SqlTransaction tx,IReadOnlyList<(long ContractId,long PositionId)> targets,
        SqlFeedProjectionBudget budget,CancellationToken token,SqlSectionIdentity owner)
    {
        if(targets.Count<=SqlNoteWriteBaseline.MaxRefreshPositions)
            return ReadSummarySupplierWork(conn,tx,targets,token,budget,allowIneligible:true,independentWork:true,numericOwner:owner);
        if(tx.IsolationLevel!=IsolationLevel.Snapshot || !ReferenceEquals(tx.Connection,conn) ||
            !SqlNoteWriteBaseline.IsIndependentNumericOwner(owner) || !ExactPaletteTargets(targets) ||
            targets.Any(t=>t.ContractId!=owner.ContractId) || targets.Count>EstimatePaletteLargePacket)
            throw new SqlWriteDependencyException("Exact company missing-work Snapshot selection required.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        token.ThrowIfCancellationRequested();
        using var cmd=new SqlCommand(CompanyMissingWorkPacketSql(),conn,tx);
        BindPositionMaskJson(cmd,targets,new int[targets.Count]);
        BindCompanyWorkOwner(cmd,owner);
        using var timing=GmcSmeta.Core.StartupTrace.MeasureElapsed("company_summary_missing_work_json_sql");
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        if(reader.FieldCount!=12)throw new InvalidDataException("Unexpected company missing-work projection.");
        return DecodeEligibleRows(reader,targets,(r,contract,position)=>
        {
            budget.ChargeIdentity(r);
            var identity=new SqlNoteWriteBaseline(r,contract,position,schema32Fixture:true).WithNumericOwner(owner);
            SqlWriteValue Native(int ordinal)=>SqlWriteValue.From(r.IsDBNull(ordinal)?null:r.GetDouble(ordinal));
            return SupplierWorkPair(identity,Native(6),Native(11));
        },token).SelectMany(rows=>rows).ToArray();
    }

    private static string SupplierWorkSql(SqlPositionNumericField? field,bool includeMarkupCost,bool allowProcurementFact,
        bool mixed,bool borrowedOpening=false,bool independentWork=false)
    {
        var primary=field??SqlPositionNumericField.WorkCost;
        return WithSchema32Eligibility(CandidateSql)
            .Replace(PlainPositionEligibility,independentWork?IndependentRootWithoutProcurement(lockAbsence:false):mixed?MixedOpeningSupplierWorkEligibility:
                allowProcurementFact?SummarySupplierWorkSellWithFactEligibility:SummarySupplierWorkCostEligibility,StringComparison.Ordinal)
            .Replace("{{value}}",borrowedOpening?"CAST(NULL AS float)":"p."+SqlPositionNumericPolicy.Column(primary),StringComparison.Ordinal)
            .Replace("{{extra}}",borrowedOpening?",CAST(NULL AS float),p.id":
                field is null?",p.work_sell":includeMarkupCost?",p.work_cost":"",StringComparison.Ordinal)
            .Replace("{{lockPredicate}}",independentWork && field==SqlPositionNumericField.WorkCost
                ? "AND ISNULL(p.out_of_kp,0)=0" : "AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0",StringComparison.Ordinal);
    }

    private static SqlPurchasePriceOriginal[] SupplierWorkPair(SqlNoteWriteBaseline identity,SqlWriteValue cost,SqlWriteValue sell) =>
        [new(identity,cost,SqlWriteValue.From(null),SqlPositionNumericField.WorkCost),
         new(identity,sell,SqlWriteValue.From(null),SqlPositionNumericField.WorkSell)];

    // The second statement uses the same supplier predicate/masks as the
    // independent reader, including the optional fact-bearing suffix. Only
    // native identity/ordinal travels again; the display already owns the work operands.
    internal static void AppendBorrowedSupplierOpening(SqlCommand command,
        IReadOnlyList<(long ContractId,long PositionId)> targets,long contract,int? noFactCount=null)
    {
        int required=noFactCount??targets.Count;
        if(targets.Count is <1 or >SqlNoteWriteBaseline.MaxRefreshPositions ||
            required<0 || required>targets.Count ||
            targets.Any(t=>t.ContractId!=contract || t.ContractId<=0 || t.PositionId<=0) ||
            targets.Distinct().Count()!=targets.Count)
            throw new ArgumentException("Expected one bounded Summary supplier opening.");
        bool mixed=required>0 && required<targets.Count;
        var masks=mixed ? Enumerable.Range(0,targets.Count).Select(i=>i<required ? 0 : 1).ToArray() : null;
        var sql=SupplierWorkSql(null,false,required<targets.Count,mixed,borrowedOpening:true);
        command.CommandText+="\n"+sql.Replace("{{targets}}",BindTargets(command,targets,masks),StringComparison.Ordinal)
            .Replace("{{maskColumn}}",mixed ? ",mask" : "",StringComparison.Ordinal);
    }

    internal static IReadOnlyList<SqlPurchasePriceOriginal> DecodeBorrowedSupplierOpening(IDataReader reader,
        IReadOnlyList<(long ContractId,long PositionId)> targets,
        IReadOnlyDictionary<long,SqlServerCostSummary.SupplierWorkInput> raw,Guid epoch,CancellationToken token,int? noFactCount=null)
    {
        int required=noFactCount??targets.Count;
        if(required<0 || required>targets.Count) throw new ArgumentException("Invalid supplier opening prefix.");
        SupplierOpeningPrefix? prefix=required>0 && required<targets.Count ? new(required) : null;
        var budget=new SqlFeedProjectionBudget();
        var rows=DecodeEligibleRows(reader,targets,(r,contract,position)=>
        {
            if(r.FieldCount!=13 || r.GetGuid(0)!=epoch || SqlInteger.ReadInt64(r,12)!=position || !raw.TryGetValue(position,out var value) ||
                r.GetInt32(10)<required && value.Fact.HasValue)
                throw new SqlWriteDependencyException("Недоступны точные исходные цены СМР Сводной.");
            if(prefix is null) budget.ChargeIdentity(r);
            else if(!prefix.Charge(r,budget)) return Array.Empty<SqlPurchasePriceOriginal>();
            var cost=SqlWriteValue.From(value.Cost);
            var identity=new SqlNoteWriteBaseline(r,contract,position,schema32Fixture:true,verifiedValue:cost);
            return SupplierWorkPair(identity,cost,SqlWriteValue.From(value.Sell));
        },token);
        return (prefix?.Complete(rows)??rows).SelectMany(row=>row).ToArray();
    }

    internal static string WithSchema32Eligibility(string template)
    {
        const string marker="AND EXISTS(SELECT 1 FROM dbo.meta sv WHERE sv.[key]=N'schema_version' AND sv.[value]=N'28')";
        var index=template.IndexOf(marker,StringComparison.Ordinal);
        if(index<0 || template.IndexOf(marker,index+marker.Length,StringComparison.Ordinal)>=0)
            throw new InvalidOperationException("Exact single reviewed schema eligibility predicate required.");
        return template.Replace(marker,Schema32NoteEligibility,StringComparison.Ordinal);
    }

    // The existing-procurement route shares the same narrow identity and
    // eligibility predicates. Only the exact selected field and (for order) stage
    // are read; duplicate or missing procurement rows fail the ordinal check.
    internal static IReadOnlyList<T> ReadProcurement<T>(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets, SqlProcurementField field,
        Func<SqlDataReader, long, long, T> project, bool schema32Fixture = false, bool materialSupplier = false,
        bool materialInvoiceFact = false)
    {
        if (materialInvoiceFact && (!materialSupplier || field != SqlProcurementField.FactCost))
            throw new ArgumentException("Material invoice fact read requires the owned material fact field.");
        if (materialSupplier && (!schema32Fixture || field != SqlProcurementField.Supplier && !materialInvoiceFact))
            throw new ArgumentException("Expanded material originals require the owned supplier field.");
        if (targets.Count is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions)
            throw new ArgumentOutOfRangeException(nameof(targets));
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
            throw new InvalidOperationException("Active original-read transaction required.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        if (SqlProcurementFieldPolicy.IsScreenDetail(field) && !schema32Fixture)
            throw new InvalidOperationException("Details require owned procurement admission.");
        var column = SqlProcurementFieldPolicy.Column(field);
        // A selected fact must still pass its opening mask, including after the
        // journal. In particular a supplier-eligible root may have acquired children.
        var materialTemplate = materialInvoiceFact ? OwnedMaterialSupplierTemplate.Replace(
            "WHERE c.id=requested.contract_id", "WHERE " + MaterialInvoiceFactEligibility +
            " AND c.id=requested.contract_id", StringComparison.Ordinal) : ExistingMaterialSupplierTemplate;
        var template = (materialSupplier ? materialTemplate :
                schema32Fixture ? OwnedProcurementTemplate : ProcurementTemplate)
            .Replace("{{value}}", "CAST(NULL AS nvarchar(max))")
            .Replace("{{extra}}", ",pr.id,pr.[" + column + "]," +
                (SqlProcurementFieldPolicy.CompanionColumn(field) is string companion ? "pr.[" + companion + "]" : "CAST(NULL AS nvarchar(16))") +
                (field == SqlProcurementField.Supplier ? ",(SELECT s.name FROM dbo.suppliers s WHERE s.id=pr.supplier_id)" :
                    schema32Fixture ? ",CAST(NULL AS nvarchar(255))" : "") +
                (schema32Fixture ? ProcurementOwnerColumns + ProcurementBaseColumns : "") +
                (materialSupplier ? ",c.locked,c.locked_by,c.locked_at" : ""))
            .Replace("{{lockPredicate}}", materialSupplier ? "AND ISNULL(p.out_of_kp,0)=0" :
                schema32Fixture ? "AND c.locked=0" : "AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0");
        return ReadCore(conn, tx, targets, template, project, null);
    }

    private static string WithProcurementRow(string template) => template
        .Replace("CROSS JOIN dbo.gmc_write_protocol pm",
            "JOIN dbo.procurement pr ON pr.position_id=p.id CROSS JOIN dbo.gmc_write_protocol pm")
        .Replace("AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id)", "");

    private static readonly string ProcurementTemplate = WithProcurementRow(CandidateSql);

    // Every linked stage copy of the selected source row must be a genuine
    // child stage of this contract with the same system and root/component
    // source mapping. Shared by legal and KP source supplier eligibility.
    internal const string GenuineLinkedStageCopiesSql = """
        AND NOT EXISTS(SELECT 1 FROM dbo.positions linked
            WHERE linked.stage_src=p.id AND NOT EXISTS(
                SELECT 1 FROM dbo.systems dest JOIN dbo.contracts d ON d.id=dest.contract_id
                WHERE dest.id=linked.system_id AND dest.stage_sys_src=p.system_id
                  AND ((sy.parent_id IS NULL AND dest.parent_id IS NULL) OR EXISTS(
                      SELECT 1 FROM dbo.systems root
                      WHERE root.id=dest.parent_id AND root.contract_id=d.id
                        AND root.stage_sys_src=sy.parent_id))
                  AND d.stage_of=c.id AND d.object_id=c.object_id AND d.kind=N'kp'
                  AND d.base_contract_id IS NULL AND DATALENGTH(d.annex_number)=0
                  AND (d.company_id=c.company_id OR (d.company_id IS NULL AND c.company_id IS NULL))
                  AND (d.agreement_id=c.agreement_id OR (d.agreement_id IS NULL AND
                      (c.agreement_id IS NULL OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                      WHERE ml.document_id=c.id AND ml.agreement_id=c.agreement_id))))
                  AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                      WHERE ml.document_id=d.id AND (d.agreement_id IS NULL OR ml.agreement_id<>d.agreement_id))
                  AND ISNULL(linked.out_of_kp,0)=0 AND ISNULL(p.out_of_kp,0)=0
                  AND ((p.parent_id IS NULL AND linked.parent_id IS NULL) OR EXISTS(
                      SELECT 1 FROM dbo.positions parent
                      WHERE parent.id=linked.parent_id AND parent.system_id=linked.system_id
                        AND parent.stage_src=p.parent_id AND parent.parent_id IS NULL))))
        AND NOT EXISTS(SELECT 1 FROM dbo.positions linked JOIN dbo.systems dest ON dest.id=linked.system_id
            WHERE linked.stage_src=p.id GROUP BY dest.contract_id HAVING COUNT(*)>1)
        """;

    // Direct edits of existing legal-document procurement rows are not
    // estimate-price or act writers. Keep the narrow KP branch unchanged;
    // a separate explicit legal branch proves agreement/base ownership.
    private const string LegalProcurementEligibility = """
        c.kind IN (N'main',N'dop') AND c.stage_of IS NULL AND c.stage_rest=0 AND o.archived=0
        AND c.locked=0 AND p.stage_src IS NULL
        AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions parent
            WHERE parent.id=p.parent_id AND parent.system_id=p.system_id
              AND parent.parent_id IS NULL AND parent.stage_src IS NULL))
        AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id
            AND (child.system_id<>p.system_id OR p.parent_id IS NOT NULL))
        -- Existing source procurement is independent of stage quantities.
        -- Require every copy to be a genuine child of this full document,
        -- with the same system and root/component source mapping.
        """ + "\n" + GenuineLinkedStageCopiesSql + "\n" + """
        AND g.id IS NOT NULL AND g.object_id=c.object_id AND g.archived=0
        AND (c.company_id=g.company_id OR (c.company_id IS NULL AND g.company_id IS NULL)
            OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                WHERE ml.document_id=c.id AND ml.agreement_id=g.id))
        -- AGR10 explicitly preserves multiple applications and blank old
        -- numbers. Never infer an agreement or a missing DS base by number.
        AND c.number IS NOT NULL AND c.form IS NOT NULL AND c.annex_number IS NOT NULL
        AND ((c.kind=N'main' AND c.base_contract_id IS NULL)
          OR (c.kind=N'dop' AND (
              (c.base_contract_id IS NULL AND EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                  WHERE ml.document_id=c.id AND ml.agreement_id=g.id))
              OR (b.object_id=c.object_id AND b.base_contract_id IS NULL AND b.stage_of IS NULL
                  AND b.stage_rest=0 AND b.number IS NOT NULL AND b.annex_number IS NOT NULL
                  AND ((b.kind=N'main' AND b.agreement_id=g.id AND
                        (b.company_id=g.company_id OR (b.company_id IS NULL AND g.company_id IS NULL)
                         OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                             WHERE ml.document_id=b.id AND ml.agreement_id=g.id)))
                    OR (b.kind=N'kp' AND (b.agreement_id IS NULL OR b.agreement_id=g.id)
                        AND EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                            WHERE ml.document_id=c.id AND ml.agreement_id=g.id)))))))
        AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
            WHERE ml.document_id IN(c.id,b.id) AND ml.agreement_id<>g.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key] IN
            (N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id),N'gmc_kp_archived:'+CONVERT(nvarchar(32),b.id))
            AND m.[value] IS NOT NULL)
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
            WHERE al.position_id=p.id AND a.contract_id<>c.id)
        """;

    private const string ProcurementOwnerColumns = ",c.kind,c.company_id,c.agreement_id," +
        "c.base_contract_id,c.annex_number," + SqlSectionOrderOriginal.AgreementVersionHexSql +
        ",c.number,b.number,p.parent_id,p.out_of_kp";

    // Keep the existing owner/detail ordinals stable. The native base
    // columns follow the optional screen fields in both readers.
    private const string ProcurementBaseColumns = ",b.kind,b.agreement_id,b.company_id";

    private static readonly string OwnedProcurementTemplate = BuildOwnedProcurementTemplate();
    // Supplier clear is scalar metadata. Reuse the ordinary direct-child/root
    // ownership predicate, preserving the existing absence and legal guards.
    // Supplier (unlike assignment/other fields) is cleared on signed documents;
    // the original carries exact locked/locked_by/locked_at evidence.
    // Material supplier clear stays local scalar metadata also on ordinary KP,
    // genuine linked stage copies and derived stage copy documents. Each row
    // proves its exact stage contract/system/source edge; a wrong link is refused.
    private const string MaterialSupplierKpSourcePosition = """
        AND ISNULL(p.out_of_kp,0)=0
        AND p.stage_src IS NULL
        AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions cp
            WHERE cp.id=p.parent_id AND cp.system_id=p.system_id
              AND cp.parent_id IS NULL AND cp.stage_src IS NULL AND ISNULL(cp.out_of_kp,0)=0))
        AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id AND
            (p.parent_id IS NOT NULL OR ch.system_id<>p.system_id OR ch.stage_src IS NOT NULL))
        """ + " " + MaterialSupplierHistoryAbsent + " " + GenuineLinkedStageCopiesSql;
    private const string MaterialSupplierHistoryAbsent = """
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id)
        """;
    private const string MaterialSupplierDerivedOwner = """
        c.kind=N'kp' AND c.stage_of IS NOT NULL AND c.base_contract_id IS NULL
        AND c.locked IN (0,1) AND ISNULL(c.stage_rest,0)=0 AND o.archived=0
        """ + " " + ActiveKpArchive + " " + """
        AND EXISTS(SELECT 1 FROM dbo.contracts sc WHERE sc.id=c.stage_of
            AND sc.object_id=c.object_id AND sc.stage_of IS NULL
            AND (c.agreement_id IS NULL OR sc.agreement_id=c.agreement_id)
            AND (c.company_id IS NULL OR sc.company_id=c.company_id))
        AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
            WHERE ml.document_id=c.id AND (c.agreement_id IS NULL OR ml.agreement_id<>c.agreement_id))
        """;
    private const string MaterialSupplierDerivedPosition = """
        AND ISNULL(p.out_of_kp,0)=0
        AND p.stage_src IS NOT NULL
        AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions cp
            WHERE cp.id=p.parent_id AND cp.system_id=p.system_id AND cp.parent_id IS NULL
              AND cp.stage_src IS NOT NULL))
        AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id OR
            (ch.parent_id=p.id AND (p.parent_id IS NOT NULL OR ch.system_id<>p.system_id OR ch.stage_src IS NULL)))
        AND EXISTS(SELECT 1 FROM dbo.positions src
            JOIN dbo.systems ss ON ss.id=src.system_id
            JOIN dbo.contracts sc ON sc.id=ss.contract_id
            WHERE src.id=p.stage_src AND ss.contract_id=c.stage_of
              AND sc.id=c.stage_of AND sc.object_id=c.object_id AND sc.stage_of IS NULL
              AND sy.stage_sys_src=ss.id AND ss.stage_sys_src IS NULL
              AND src.stage_src IS NULL AND ISNULL(src.out_of_kp,0)=0
              AND ((p.parent_id IS NULL AND src.parent_id IS NULL) OR
                   (p.parent_id IS NOT NULL AND src.parent_id IS NOT NULL AND EXISTS(
                       SELECT 1 FROM dbo.positions np WHERE np.id=p.parent_id
                         AND np.system_id=p.system_id AND np.parent_id IS NULL
                         AND np.stage_src=src.parent_id))))
        """;
    private static readonly string OwnedMaterialSupplierTemplate = WithProcurementRow(CandidateSql
        .Replace(PlainEligibility, "AND ((1=1 " + PlainOwnerEligibility + " " + MaterialSupplierKpSourcePosition +
            " AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0 " +
            "AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=c.id)) OR (" +
            MaterialSupplierDerivedOwner + " " + MaterialSupplierDerivedPosition + ") OR (" +
            LegalProcurementEligibility + "))")
        .Replace("AND EXISTS(SELECT 1 FROM dbo.meta sv WHERE sv.[key]=N'schema_version' AND sv.[value]=N'28')",
            "AND (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ")")
        .Replace("CROSS JOIN dbo.gmc_write_protocol pm",
            "LEFT JOIN dbo.agreements g ON g.id=c.agreement_id LEFT JOIN dbo.contracts b ON b.id=c.base_contract_id CROSS JOIN dbo.gmc_write_protocol pm"))
        .Replace("AND c.locked=0 AND p.stage_src IS NULL", "AND c.locked IN (0,1) AND p.stage_src IS NULL", StringComparison.Ordinal);
    // Existing supplier metadata belongs to the procurement ID, not to the
    // movement ledger. Never use this branch for creation or invoice edits.
    internal static readonly string ExistingMaterialSupplierTemplate = OwnedMaterialSupplierTemplate.Replace(
        MaterialSupplierHistoryAbsent, """
        AND ((p.parent_id IS NULL AND c.locked=0
            AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al LEFT JOIN dbo.acts a ON a.id=al.act_id
                WHERE al.position_id=p.id AND (a.id IS NULL OR a.contract_id<>c.id))
            AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl LEFT JOIN dbo.shipments sh ON sh.id=sl.shipment_id
                WHERE sl.position_id=p.id AND (sh.id IS NULL OR sh.object_id<>c.object_id))
            AND NOT EXISTS(SELECT 1 FROM dbo.movements m LEFT JOIN dbo.shipments sh ON sh.id=m.shipment_id
                WHERE m.position_id=p.id AND m.shipment_id IS NOT NULL AND (sh.id IS NULL OR sh.object_id<>c.object_id)))
        OR (1=1
        """ + " " + MaterialSupplierHistoryAbsent + "))", StringComparison.Ordinal)
        .Replace(PlainOwnerEligibility, PlainOwnerEligibility.Replace("c.company_id IS NULL",
            "(c.company_id IS NULL OR (c.company_id>0 AND p.parent_id IS NULL AND c.locked=0))",
            StringComparison.Ordinal), StringComparison.Ordinal);

    // Same owned supplier eligibility without an existing procurement row.
    // The LEFT JOIN plus pr.id IS NULL proves absence without inserting a row.
    private static readonly string OwnedMaterialSupplierAbsenceTemplate = OwnedMaterialSupplierTemplate
        .Replace("JOIN dbo.procurement pr ON pr.position_id=p.id",
            "LEFT JOIN dbo.procurement pr ON pr.position_id=p.id", StringComparison.Ordinal)
        .Replace("WHERE c.id=requested.contract_id", "WHERE pr.id IS NULL AND c.id=requested.contract_id", StringComparison.Ordinal);

    // Existing procurement fields do not change estimate quantities, stages,
    // act lines or shipment ledgers. Reuse their exact document/position owner,
    // rather than the numeric writer's unrelated absence predicates.
    private const string ProcurementKpEligibility = """
        c.kind=N'kp' AND c.stage_of IS NULL AND c.base_contract_id IS NULL
        AND c.locked=0 AND ISNULL(c.stage_rest,0)=0 AND o.archived=0
        AND p.stage_src IS NULL AND c.form IS NOT NULL AND c.annex_number IS NOT NULL
        AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions parent
            WHERE parent.id=p.parent_id AND parent.system_id=p.system_id
              AND parent.parent_id IS NULL AND parent.stage_src IS NULL))
        AND NOT EXISTS(SELECT 1 FROM dbo.positions child WHERE child.parent_id=p.id
            AND (child.system_id<>p.system_id OR p.parent_id IS NOT NULL))
        AND (c.agreement_id IS NULL OR (g.id IS NOT NULL AND g.object_id=c.object_id AND g.archived=0
            AND (c.company_id=g.company_id OR (c.company_id IS NULL AND g.company_id IS NULL)
              OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
                  WHERE ml.document_id=c.id AND ml.agreement_id=g.id))))
        AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
            WHERE ml.document_id=c.id AND (c.agreement_id IS NULL OR ml.agreement_id<>c.agreement_id))
        """ + " " + ActiveKpArchive + " " + GenuineLinkedStageCopiesSql;

    private static string BuildOwnedProcurementTemplate() => WithProcurementRow(CandidateSql
        .Replace(PlainEligibility, "AND ((" + ProcurementKpEligibility + ") OR (" +
            LegalProcurementEligibility + "))")
        .Replace("AND EXISTS(SELECT 1 FROM dbo.meta sv WHERE sv.[key]=N'schema_version' AND sv.[value]=N'28')",
            "AND (" + SqlWriteProtocolAdmission.Fixture32SchemaPredicate + ")"))
        .Replace("CROSS JOIN dbo.gmc_write_protocol pm",
            "LEFT JOIN dbo.agreements g ON g.id=c.agreement_id LEFT JOIN dbo.contracts b ON b.id=c.base_contract_id CROSS JOIN dbo.gmc_write_protocol pm");

    internal static readonly string MaterialSupplierCreateOwner = PlainOwnerEligibility
        .Replace("{{lockPredicate}}", "AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0", StringComparison.Ordinal)
        + " AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0 " + NoAgreementMapping +
        " " + PlainPositionEligibility.Replace(NoProcurement, "", StringComparison.Ordinal);

    internal static readonly string MaterialSupplierCreateOwnerWithComponents = MaterialSupplierCreateOwner
        .Replace("p.parent_id IS NULL", PlainComponentOwner, StringComparison.Ordinal);

    // Separate first-creation capability for unsigned independent company roots.
    // Do not widen ordinary/linked, Summary or component readers by default.
    internal static readonly string MaterialSupplierCompanyCreateOwner = MaterialSupplierCreateOwner
        .Replace("c.company_id IS NULL", "c.company_id>0", StringComparison.Ordinal)
        + " AND (c.locked_by IS NULL OR DATALENGTH(c.locked_by)=0) AND c.locked_at IS NULL AND sy.stage_sys_src IS NULL";

    internal static IReadOnlyList<SqlMaterialSupplierAbsence> ReadMaterialSupplierAbsence(SqlConnection conn, SqlTransaction tx,
        long contractId, IReadOnlyList<long> positions, CancellationToken token = default,
        SqlFeedProjectionBudget? budget = null, bool projectFirstAssignment = false, bool projectFirstComponentAssignment = false,
        bool projectFirstCompanyAssignment = false)
    {
        if (projectFirstCompanyAssignment && !projectFirstAssignment)
            throw new ArgumentException("Company first assignment requires explicit creation projection.");
        if (contractId <= 0 || positions.Count is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions ||
            positions.Any(id => id <= 0) || positions.Distinct().Count() != positions.Count)
            throw new ArgumentException("Exact bounded material supplier absence targets required.", nameof(positions));
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Material supplier absence requires active Snapshot.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        return ReadCore(conn,tx,positions.Select(id=>(contractId,id)).ToArray(),
            MaterialSupplierAbsenceSql(projectFirstAssignment,projectFirstComponentAssignment,projectFirstCompanyAssignment,jsonPacket:false),
            (reader,contract,position)=>DecodeMaterialSupplierAbsence(reader,contract,position,budget,projectFirstAssignment,projectFirstCompanyAssignment),
            null,token,allowIneligible:true);
    }

    // Only the explicit full opening may carry the native independent company
    // proof. It selects a packet size, not a row's creation or supplier role.
    internal static int MaterialSupplierAbsencePacketSize(System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,
        Guid? epoch,IReadOnlyList<(long ContractId,long PositionId)> targets,CompanyRootExclusion? company,
        bool projectFirstAssignment,bool projectFirstCompanyAssignment) =>
        projectFirstAssignment && projectFirstCompanyAssignment &&
        targets.Count>SqlNoteWriteBaseline.MaxRefreshPositions && targets.Count<=SqlFeedSnapshot.MaxLargeRows &&
        ExactPaletteTargets(targets) && company?.ExcludesMaterials(conn,tx,epoch,targets)==true
            ? EstimatePaletteLargePacket : SqlNoteWriteBaseline.MaxRefreshPositions;

    // Native negative evidence only, from this same Materials Snapshot. For
    // the proved independent company KP, the ordinary SQL-NULL company
    // branch, linked-stage branch and legal main/dop branches are impossible.
    // Its separate first-creation owner requires p.parent_id IS NULL. Thus
    // confirmed ordinary components cannot return an absence original at all.
    // Scope to the large opening; preserve every original SQL/decoder check
    // on retained roots, and the original full packet whenever proof differs.
    internal static IReadOnlyList<long> CompanyMaterialSupplierAbsenceRootTargets(
        System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,long contract,Guid? epoch,
        IReadOnlyList<long> positions,IReadOnlyDictionary<long,CostMaterialsPosition> nativeRows,
        CompanyRootExclusion? company,bool projectFirstAssignment,bool projectFirstCompanyAssignment)
    {
        if(!projectFirstAssignment||!projectFirstCompanyAssignment||positions.Count<=SqlNoteWriteBaseline.MaxRefreshPositions||
            positions.Count>SqlFeedSnapshot.MaxLargeRows||company is null)return positions;
        var targets=positions.Select(id=>(ContractId:contract,PositionId:id)).ToArray();
        if(!ExactPaletteTargets(targets)||!company.ExcludesMaterials(conn,tx,epoch,targets))return positions;
        var rootIds=new List<long>();
        foreach(var id in positions)
        {
            if(!nativeRows.TryGetValue(id,out var row)||row.Id!=id||row.IsAreaSummary||row.NativeProcurementId is not null||row.Supplier.Length!=0)return positions;
            if(row.ParentId is null){rootIds.Add(id);continue;}
            if(row.Work||row.ParentId is not >0||!nativeRows.TryGetValue(row.ParentId.Value,out var root)||
                root.Id!=row.ParentId.Value||root.ParentId is not null||root.SystemId!=row.SystemId)return positions;
        }
        return rootIds.Count==positions.Count?positions:rootIds.ToArray();
    }
    internal static IEnumerable<SqlMaterialSupplierAbsence> ReadMaterialSupplierAbsenceOpening(SqlConnection conn,SqlTransaction tx,
        long contractId,IReadOnlyList<long> positions,CancellationToken token,SqlFeedProjectionBudget budget,
        bool projectFirstAssignment,bool projectFirstComponentAssignment,bool projectFirstCompanyAssignment,
        CompanyRootExclusion? company,Guid? expectedEpoch)
    {
        if(projectFirstCompanyAssignment&&!projectFirstAssignment)
            throw new ArgumentException("Company first assignment requires explicit creation projection.");
        var targets=positions.Select(id=>(ContractId:contractId,PositionId:id)).ToArray();
        if(targets.Length>SqlFeedSnapshot.MaxLargeRows||!ExactPaletteTargets(targets))
            throw new ArgumentException("Exact bounded full Material supplier absence opening required.");
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        token.ThrowIfCancellationRequested();
        int packetSize=MaterialSupplierAbsencePacketSize(conn,tx,expectedEpoch,targets,company,projectFirstAssignment,projectFirstCompanyAssignment);
        foreach(var chunk in targets.Chunk(packetSize))
        {
            token.ThrowIfCancellationRequested();
            if(!EstimatePaletteUsesJson(packetSize,chunk.Length))
            {
                foreach(var item in ReadMaterialSupplierAbsence(conn,tx,contractId,chunk.Select(t=>t.PositionId).ToArray(),
                    token,budget,projectFirstAssignment,projectFirstComponentAssignment,projectFirstCompanyAssignment))yield return item;
                continue;
            }
            SqlWriteClientAdmission.RequireScopedPilot(conn);
            if(company?.ExcludesMaterials(conn,tx,expectedEpoch,chunk)!=true)
                throw new SqlWriteDependencyException("Exact native company supplier absence Snapshot changed.");
            using var command=new SqlCommand(MaterialSupplierAbsenceSql(projectFirstAssignment,projectFirstComponentAssignment,
                projectFirstCompanyAssignment,jsonPacket:true),conn,tx);
            // The common bounded JSON ordinal/owner transport needs no mask
            // for this original; every native predicate remains in the SQL.
            BindEstimatePaletteJson(command,chunk,new int[chunk.Length]);
            using var timing=GmcSmeta.Core.StartupTrace.MeasureElapsed("materials_supplier_absence_json_sql");
            using var cancellation=SqlReadCancellation.Register(command,token);
            using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
            if(reader.FieldCount!=17)throw new InvalidDataException("Unexpected material supplier absence field count.");
            var items=DecodeEligibleRows(reader,chunk,(r,contract,id)=>DecodeMaterialSupplierAbsence(r,contract,id,budget,
                projectFirstAssignment,projectFirstCompanyAssignment),token);
            foreach(var item in items)yield return item;
        }
    }

    // The existing VALUES and full opening JSON transports share this exact
    // native owner, component, history, absence, and first-creation projection.
    internal static string MaterialSupplierAbsenceSql(bool projectFirstAssignment,bool projectFirstComponentAssignment,
        bool projectFirstCompanyAssignment,bool jsonPacket)
    {
        var createOwner = projectFirstComponentAssignment
            ? MaterialSupplierCreateOwnerWithComponents : MaterialSupplierCreateOwner;
        var companyOwner = projectFirstCompanyAssignment ? MaterialSupplierCompanyCreateOwner : null;
        // Expand only the plain-owner branch. Its existing relationship and
        // history predicates still apply, in addition to the narrower company proof.
        var absenceTemplate = companyOwner is null ? OwnedMaterialSupplierAbsenceTemplate :
            OwnedMaterialSupplierAbsenceTemplate.Replace(PlainOwnerEligibility,
                PlainOwnerEligibility.Replace("c.company_id IS NULL",
                    "(c.company_id IS NULL OR (1=1 " + companyOwner + "))", StringComparison.Ordinal), StringComparison.Ordinal);
        var creationForm = projectFirstAssignment
            ? "CASE WHEN (1=1 " + createOwner + ")" +
                (companyOwner is null ? "" : " OR (1=1 " + companyOwner + ")") + " THEN c.form ELSE NULL END"
            : "CAST(NULL AS nvarchar(32))";
        var companyId = companyOwner is null ? "CAST(NULL AS bigint)" :
            "CASE WHEN 1=1 " + companyOwner + " THEN c.company_id ELSE NULL END";
        var template = absenceTemplate
            .Replace("{{value}}", "CAST(NULL AS nvarchar(max))", StringComparison.Ordinal)
            .Replace("{{extra}}", ",p.parent_id," + creationForm + ",c.locked,c.locked_by,c.locked_at," + companyId, StringComparison.Ordinal)
            .Replace("{{lockPredicate}}", "AND ISNULL(p.out_of_kp,0)=0", StringComparison.Ordinal);
        return jsonPacket ? template.Replace(KeyedPositions,
            "FROM "+EstimatePaletteJsonSource+" JOIN dbo.positions p ON p.id=requested.position_id",StringComparison.Ordinal) : template;
    }

    private static SqlMaterialSupplierAbsence DecodeMaterialSupplierAbsence(SqlDataReader reader,long contract,long position,
        SqlFeedProjectionBudget? budget,bool projectFirstAssignment,bool projectFirstCompanyAssignment)
    {
        budget?.ChargeIdentity(reader);
        if (reader.IsDBNull(3) || reader.IsDBNull(4))
            throw new InvalidDataException("Material supplier absence identity is incomplete.");
        return new SqlMaterialSupplierAbsence(contract, position, reader.GetGuid(0),
            SqlInteger.ReadInt64(reader, 1), SqlInteger.ReadInt64(reader, 2),
            reader.IsDBNull(11) ? null : SqlInteger.ReadInt64(reader, 11),
            reader.GetString(3), reader.GetString(4),
            !reader.IsDBNull(13) && SqlFlag.Read(reader, 13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetDateTime(15))
            {
                OrdinaryRootForm = !projectFirstAssignment || reader.IsDBNull(12) ? null : reader.GetString(12),
                MaterialCompanyId = !projectFirstCompanyAssignment || reader.IsDBNull(16) ? null : SqlInteger.ReadInt64(reader, 16),
                CompanyCatalog = !projectFirstCompanyAssignment || reader.IsDBNull(16) ? null :
                    SqlWriteValue.From(reader.IsDBNull(5) ? (long?)null : SqlInteger.ReadInt64(reader, 5))
            };
    }

    internal static bool CanReadCompanyMaterialsProcurement(System.Data.Common.DbConnection conn,System.Data.Common.DbTransaction tx,
        Guid? epoch,IReadOnlyList<(long ContractId,long PositionId)> targets,SqlPositionFeedFields fields,CompanyRootExclusion? company) =>
        targets.Count<=SqlFeedSnapshot.MaxLargeRows &&
        (fields==SqlPositionFeedFields.Supplier || fields==(SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost)) &&
        CanReadCompanyMaterialNotes(conn,tx,epoch,targets,company);

    internal static void BindCompanyMaterialsProcurementJson(SqlCommand command,
        IReadOnlyList<(long ContractId,long PositionId)> targets,SqlPositionFeedFields fields)
    {
        if(fields!=SqlPositionFeedFields.Supplier && fields!=(SqlPositionFeedFields.Supplier|SqlPositionFeedFields.FactCost))
            throw new ArgumentException("Exact Materials procurement role mask required.");
        BindPositionMaskJson(command,targets,Enumerable.Repeat((int)fields,targets.Count).ToArray());
    }

    internal static IReadOnlyList<T> ReadProcurementProjection<T>(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId, SqlPositionFeedFields Fields)> targets,
        Func<SqlDataReader, long, long, T> project, CancellationToken token = default, bool schema32Fixture = false,
        bool allowIneligible = false, bool materialSupplier = false, bool materialMarkup = false, bool materialPlanMarkup = false,
        CompanyRootExclusion? companyOpening=null,Guid? expectedEpoch=null)
    {
        token.ThrowIfCancellationRequested();
        const SqlPositionFeedFields supplierWithFact = SqlPositionFeedFields.Supplier | SqlPositionFeedFields.FactCost;
        var materialInvoiceFact = materialSupplier && targets.Any(t => t.Fields == supplierWithFact);
        if (materialSupplier && (!schema32Fixture || targets.Any(t => t.Fields != SqlPositionFeedFields.Supplier &&
                (!allowIneligible || t.Fields != supplierWithFact))))
            throw new ArgumentException("Expanded material projection requires owned supplier or optional single-root fact.");
        if (materialPlanMarkup && !materialMarkup ||
            materialMarkup && (!materialInvoiceFact || !allowIneligible || targets.Any(t => t.Fields != supplierWithFact)))
            throw new ArgumentException("Markup capture requires the initial owned material fact projection.");
        if (allowIneligible && !schema32Fixture)
            throw new InvalidOperationException("Only the initial owned procurement view may omit ineligible originals.");
        var allowed = allowIneligible ? SqlPositionFeedFields.ProcurementScreen : SqlPositionFeedFields.ProcurementAll;
        bool jsonPacket=companyOpening is not null;
        int limit=jsonPacket?EstimatePaletteLargePacket:SqlNoteWriteBaseline.MaxRefreshPositions;
        if (targets.Count<1 || targets.Count>limit ||
            targets.Any(t => t.Fields == 0 || (t.Fields & ~allowed) != 0))
            throw new ArgumentOutOfRangeException(nameof(targets));
        var ids=targets.Select(t=>(t.ContractId,t.PositionId)).ToArray();
        if(jsonPacket && (!materialSupplier || !schema32Fixture || !allowIneligible ||
            targets.Any(t=>t.Fields!=targets[0].Fields) ||
            !CanReadCompanyMaterialsProcurement(conn,tx,expectedEpoch,ids,targets[0].Fields,companyOpening)))
            throw new ArgumentException("Exact company Materials procurement opening required.");
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Procurement projection requires active Snapshot.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        var template=ProcurementProjectionSql(schema32Fixture,allowIneligible,materialSupplier,materialMarkup,materialPlanMarkup,materialInvoiceFact,jsonPacket);
        if(!jsonPacket)return ReadCore(conn,tx,ids,template,project,targets.Select(t=>(int)t.Fields).ToArray(),token,allowIneligible);
        using var command=new SqlCommand(template,conn,tx);
        BindCompanyMaterialsProcurementJson(command,ids,targets[0].Fields);
        using var timing=GmcSmeta.Core.StartupTrace.MeasureElapsed("materials_supplier_existing_json_sql");
        using var cancellation=SqlReadCancellation.Register(command,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
        int expectedFields=39+(materialMarkup?2:0)+(materialPlanMarkup?1:0)+3+(materialMarkup?1:0);
        if(reader.FieldCount!=expectedFields)throw new InvalidDataException("Unexpected Materials procurement field count.");
        return DecodeEligibleRows(reader,ids,project,token);
    }

    internal static string ProcurementProjectionSql(bool schema32Fixture,bool allowIneligible,bool materialSupplier,
        bool materialMarkup,bool materialPlanMarkup,bool materialInvoiceFact,bool jsonPacket=false)
    {
        var template = (materialSupplier ? ExistingMaterialSupplierTemplate :
                schema32Fixture ? OwnedProcurementTemplate : ProcurementTemplate).Replace("{{value}}", "CAST(NULL AS nvarchar(max))")
            .Replace("{{extra}}", """
                ,pr.id,requested.mask
                ,CASE WHEN (requested.mask & 128)<>0 THEN pr.cost_price END
                ,CASE WHEN (requested.mask & 256)<>0 THEN pr.note END
                ,CASE WHEN (requested.mask & 512)<>0 THEN pr.order_ref END
                ,CASE WHEN (requested.mask & 1024)<>0 THEN pr.invoice_ref END
                ,CASE WHEN (requested.mask & 2048)<>0 THEN pr.due_date END
                ,CASE WHEN (requested.mask & 4608)<>0 THEN pr.stage END
                ,CASE WHEN (requested.mask & 12288)<>0 THEN pr.source END
                ,CASE WHEN (requested.mask & 8192)<>0 THEN pr.supplier_id END
                ,CASE WHEN (requested.mask & 8192)<>0 THEN (SELECT s.name FROM dbo.suppliers s WHERE s.id=pr.supplier_id) END
                """ + (schema32Fixture ? ProcurementOwnerColumns : "") +
                (allowIneligible ? """
                ,CASE WHEN (requested.mask & 8388608)<>0 THEN pr.replacement END
                ,CASE WHEN (requested.mask & 16777216)<>0 THEN pr.responsible END
                ,CASE WHEN (requested.mask & 33554432)<>0 THEN pr.direct_to_site END
                ,CASE WHEN (requested.mask & 67108864)<>0 THEN pr.paid_date END
                """ : "") + (schema32Fixture ? ProcurementBaseColumns : "") +
                (materialMarkup ? """
                ,CASE WHEN (admitted.mask & 128)<>0 THEN p.price END
                ,CASE WHEN (admitted.mask & 128)<>0 THEN p.formulas END
                """ : "") + (materialPlanMarkup
                    ? ",CASE WHEN (admitted.mask & 128)<>0 AND pr.cost_price IS NULL THEN p.purchase_price END" : "") +
                (materialSupplier ? ",c.locked,c.locked_by,c.locked_at" : "") +
                (materialMarkup ? ",CAST(CASE WHEN (admitted.mask & 128)<>0 " + MaterialSupplierCreateOwner +
                    " THEN 1 ELSE 0 END AS bit)" : ""))
            .Replace("{{lockPredicate}}", materialSupplier ? "AND ISNULL(p.out_of_kp,0)=0" :
                schema32Fixture ? "AND c.locked=0" : "AND c.locked=0 AND ISNULL(p.out_of_kp,0)=0");
        if (materialInvoiceFact) template = WithScopedMaterialInvoiceFactMask(template);
        return jsonPacket ? template.Replace(KeyedPositions,
            "FROM "+EstimatePaletteJsonSource+" JOIN dbo.positions p ON p.id=requested.position_id",StringComparison.Ordinal) : template;
    }

    // The invoice writer still needs its own absence guards even when the
    // existing supplier may be changed on a row with movements.
    private const string MaterialInvoiceFactEligibility = """
        c.kind=N'kp' AND c.stage_of IS NULL AND c.locked=0
        AND c.base_contract_id IS NULL AND c.company_id IS NULL AND ISNULL(c.stage_rest,0)=0
        AND p.stage_src IS NULL AND ISNULL(p.out_of_kp,0)=0
        """ + " " + MaterialSupplierHistoryAbsent + " " + """
        AND NOT EXISTS(SELECT 1 FROM dbo.positions fact_child WHERE fact_child.parent_id=p.id)
        AND (p.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.positions fact_parent
            WHERE fact_parent.id=p.parent_id AND fact_parent.system_id=p.system_id AND fact_parent.parent_id IS NULL
              AND fact_parent.stage_src IS NULL AND ISNULL(fact_parent.out_of_kp,0)=0))
        """;

    private static string WithScopedMaterialInvoiceFactMask(string template) => template
        .Replace(",pr.id,requested.mask", ",pr.id,admitted.mask", StringComparison.Ordinal)
        .Replace("(requested.mask & 128)", "(admitted.mask & 128)", StringComparison.Ordinal)
        .Replace("WHERE c.id=requested.contract_id", "CROSS APPLY (VALUES (CASE WHEN " + MaterialInvoiceFactEligibility +
            " THEN requested.mask ELSE (requested.mask & ~128) END)) admitted(mask) WHERE c.id=requested.contract_id",
            StringComparison.Ordinal);

    // Summary already read the five FLOAT columns in the opening Snapshot. Only
    // fetch identity, formulas and proof. Every eligible row is an in-KP root
    // with no procurement and no children; the caller checks each returned ID.
    private static string WholeOwnerRootProof(string template) => SplitIndependentIncomingEdges(WithSchema32Eligibility(template))
        .Replace(KeyedPositions, "FROM dbo.positions p", StringComparison.Ordinal)
        .Replace("requested.contract_id", "@contract", StringComparison.Ordinal)
        .Replace("requested.ordinal", "p.id", StringComparison.Ordinal)
        .Replace("{{lockPredicate}}", "AND ((@mask & 93)=0 OR c.locked=0) AND ISNULL(p.out_of_kp,0)=0", StringComparison.Ordinal);

    internal static readonly string SummaryRootProofSql = WholeOwnerRootProof(CandidateSql)
        .Replace("{{value}}", "CAST(NULL AS nvarchar(max))", StringComparison.Ordinal)
        .Replace("{{extra}}", ",p.formulas", StringComparison.Ordinal);

    // Materials' opening has already decoded every native operand and cost-text
    // value. This uses exactly the whole-owner root predicate, returning only
    // the eligible IDs and their epoch after the passive table has been offered.
    internal static readonly string MaterialsRootProofSql = WholeOwnerRootProof(
        CandidateSql.Replace(CandidateColumns,"SELECT pm.epoch,p.id",StringComparison.Ordinal));

    internal static IReadOnlyList<long>? ReadMaterialsRootProof(SqlConnection conn,SqlTransaction tx,long contract,
        SqlPositionFeedFields fields,Guid epoch,IReadOnlySet<long> known,CancellationToken token)
    {
        if (fields is not (SqlPositionFeedFields.PurchasePrice or SqlPositionFeedProjection.MaterialsDraftFields))
            throw new ArgumentException("Expected Materials root fields.");
        SqlFeedSnapshot.RequireSnapshot(conn,tx);
        using var command=new SqlCommand(MaterialsRootProofSql,conn,tx);
        command.Parameters.Add("@contract",SqlDbType.BigInt).Value=contract;
        command.Parameters.Add("@mask",SqlDbType.Int).Value=(int)fields;
        using var cancel=SqlReadCancellation.Register(command,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(command,token);
        return DecodeMaterialsRootProof(reader,epoch,known,token);
    }

    internal static IReadOnlyList<long>? DecodeMaterialsRootProof(IDataReader reader,Guid epoch,
        IReadOnlySet<long> known,CancellationToken token)
    {
        var ids=new List<long>();
        long previous=0;
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            long id=SqlInteger.ReadInt64(reader,1);
            if(id<=previous || !known.Contains(id) || reader.GetGuid(0)!=epoch) return null;
            ids.Add(id); previous=id;
        }
        token.ThrowIfCancellationRequested();
        return reader.NextResult() ? null : ids;
    }

    // The projected rows are selected once, even when several fields of the same row
    // have changed. The raw JSON column is fetched at most once per requested row.
    // Reader-local mask bit, not a notification/admission field.
    // Existing native projection ordinals 0..18 stay stable. These additional
    // columns are used solely to build the complete passive literal readback.
    private const string LiteralDisplayPrefix = ",p.purchase_price,p.qty,p.price,p.work_price,p.formulas,requested.mask,";
    private const string LiteralDisplayTail = ",p.id,p.parent_id,p.num,p.out_of_kp,p.[order],p.area_manual,p.basis,p.extra_json,p.cost_color";
    internal const string LiteralDisplayExtra = LiteralDisplayPrefix + "NULL,NULL" + LiteralDisplayTail;
    // Strict plain-root eligibility already proves absence of children and procurement.
    // A mixed financial ACK needs only these extra current fields, not another root query.
    internal const string LiteralFinancialDisplayExtra = LiteralDisplayPrefix + "p.work_cost,p.work_sell" + LiteralDisplayTail + ",p.cost_note";

    internal const int ManualAreaProjectionMask = 1 << 30;

    // The full ordinary Estimate opening and the existing keyed reader use
    // the same native projection columns. Only the exact selection differs.
    private static string WithProjectionColumns(string template,bool includeEstimateFields,bool includeCostNote,
        bool includeManualArea,bool allowIneligible,bool literalDisplay,bool literalFinancial) =>
        template.Replace("{{value}}", literalDisplay ? "p.note" : "CASE WHEN (requested.mask & 1)<>0 THEN p.note END")
            .Replace("{{extra}}", literalDisplay ? (literalFinancial ? LiteralFinancialDisplayExtra : LiteralDisplayExtra) : """
                ,CASE WHEN (requested.mask & 2)<>0 THEN p.purchase_price END
                ,CASE WHEN (requested.mask & 4)<>0 THEN p.qty END
                ,CASE WHEN (requested.mask & 8)<>0 THEN p.price END
                ,CASE WHEN (requested.mask & 16)<>0 THEN p.work_price END
                ,CASE WHEN (requested.mask & 30)<>0 THEN p.formulas END,requested.mask
                ,CASE WHEN (requested.mask & 32)<>0 THEN p.work_cost END
                ,CASE WHEN (requested.mask & 64)<>0 THEN p.work_sell END
                """ + (includeEstimateFields ? ",p.area_manual,p.extra_json,p.cost_color,p.basis,(SELECT t.rules FROM dbo.tags t WHERE t.[key]=c.form)" :
                    includeManualArea ? ",CASE WHEN (requested.mask & " +
                        ManualAreaProjectionMask.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")<>0 THEN p.area_manual END" : "") +
                (includeCostNote ? (includeEstimateFields ? ",p.cost_note" : ",p.cost_note,p.cost_color") : "") +
                (allowIneligible ? ",p.id" : ""));

    // One Snapshot/one result. Materialize only the eligible owner identity and
    // protocol epoch; all document-level absences were checked against this same
    // immutable view. Every remaining relationship is still tested per native root.
    private static readonly string EstimateOpeningOwnerSql = """
        DECLARE @openingOwner TABLE (id bigint NOT NULL PRIMARY KEY,epoch uniqueidentifier NULL);
        INSERT INTO @openingOwner (id,epoch)
        SELECT c.id,pm.epoch FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id
        CROSS JOIN dbo.gmc_write_protocol pm
        WHERE c.id=@contract AND pm.id=1 AND pm.protocol_version=2
        """ + " " + Schema32NoteEligibility + " " +
        PlainOwnerEligibility.Replace("{{lockPredicate}}","AND ((@mask & 93)=0 OR c.locked=0)",StringComparison.Ordinal) +
        " AND " + SplitIndependentIncomingEdges(NoIncomingContract) + ";";

    private static readonly string EstimateOpeningFields = WithProjectionColumns(CandidateColumns,
            includeEstimateFields:true,includeCostNote:false,includeManualArea:false,
            allowIneligible:true,literalDisplay:false,literalFinancial:false)
        .Replace("requested.mask","@mask",StringComparison.Ordinal)
        .Replace("requested.ordinal","p.id",StringComparison.Ordinal)
        .Replace("SELECT pm.epoch,","SELECT TOP (@rootLimit) pm.epoch,",StringComparison.Ordinal);

    private static readonly string EstimateOpeningRootEligibility =
        PlainPositionEligibility.Replace("AND "+NoIncomingContract,"",StringComparison.Ordinal);

    // Keep the previous exact whole-owner SELECT as the sentinel fallback.
    // Candidate counts are normally known from the complete same-Snapshot DTO.
    private const string EstimateOpeningOwnerFrom = """
         FROM @openingOwner pm JOIN dbo.contracts c ON c.id=pm.id
        JOIN dbo.systems sy ON sy.contract_id=c.id JOIN dbo.positions p ON p.system_id=sy.id
        """;
    private static readonly string EstimateOpeningFallbackRows = EstimateOpeningFields + EstimateOpeningOwnerFrom +
        "\nWHERE ISNULL(p.out_of_kp,0)=0 " + SplitIndependentIncomingEdges(EstimateOpeningRootEligibility) + " ORDER BY p.id;";

    // A refused owner or an owner without any candidate roots has the same
    // typed result shape but no rows. Do not scan GLOBAL edges for this case.
    private static readonly string EstimateOpeningEmptyRows = EstimateOpeningFields + EstimateOpeningOwnerFrom +
        " WHERE 1=0 ORDER BY p.id;";

    private static readonly string EstimateOpeningKeys = """
        DECLARE @openingRootKeys TABLE (id bigint NOT NULL PRIMARY KEY);
        DECLARE @openingIncoming TABLE (id bigint NOT NULL PRIMARY KEY);
        DECLARE @openingEligibleKeys TABLE (id bigint NOT NULL PRIMARY KEY CLUSTERED,system_id bigint NOT NULL);
        DECLARE @openingDisplayKeys TABLE (id bigint NOT NULL PRIMARY KEY CLUSTERED,system_name nvarchar(255) NULL);
        DECLARE @openingEligibleCount int;
        DECLARE @openingRootCount int=0;
        IF EXISTS(SELECT 1 FROM @openingOwner) BEGIN
        INSERT INTO @openingRootKeys (id)
        SELECT TOP (@rootLimit) p.id FROM @openingOwner pm JOIN dbo.systems sy ON sy.contract_id=pm.id
        JOIN dbo.positions p ON p.system_id=sy.id WHERE ISNULL(p.out_of_kp,0)=0 AND
        """ + " " + PlainRootShape + ";";

    // Incoming edges are GLOBAL, including other contracts. Each equality join
    // scans its narrow edge once instead of a clustered scan per candidate when
    // a leading edge index is absent. Local hash hints apply only to these two
    // joins; the optimizer is still free to plan all other joins. UNION removes
    // duplicates and SQL equality excludes NULL exactly as both NOT EXISTS did.
    private const string EstimateOpeningIncoming = """
        INSERT INTO @openingIncoming (id)
        SELECT k.id FROM @openingRootKeys k INNER HASH JOIN dbo.positions ch ON ch.parent_id=k.id
        UNION
        SELECT k.id FROM @openingRootKeys k INNER HASH JOIN dbo.positions ch ON ch.stage_src=k.id;
        """;

    private static readonly string EstimateOpeningEligibleFrom = """
         FROM @openingRootKeys k JOIN dbo.positions p ON p.id=k.id
        JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id
        JOIN @openingOwner pm ON pm.id=c.id
        WHERE NOT EXISTS(SELECT 1 FROM @openingIncoming child WHERE child.id=p.id)
        """ + " " + EstimateOpeningRootEligibility
            .Replace("AND "+PlainRootShape,"",StringComparison.Ordinal)
            .Replace("AND "+NoIncomingPosition,"",StringComparison.Ordinal);

    // Keep the successful bounded guard route for an unreviewed metadata type.
    // The following materialization needs only these exact native built-in
    // types (127 = bigint; 231 = nvarchar). Owner MAX text retains every
    // UTF-16 code unit. The display key table has a bounded native system name:
    // prove the source column fits NVARCHAR(255), otherwise keep the old route.
    private const string EstimateOpeningNativeMetadataTypes = """
        NOT EXISTS(
          SELECT 1 FROM (VALUES
            (OBJECT_ID(N'dbo.contracts'),N'object_id',127,NULL),
            (OBJECT_ID(N'dbo.contracts'),N'name',231,NULL),
            (OBJECT_ID(N'dbo.contracts'),N'form',231,NULL),
            (OBJECT_ID(N'dbo.systems'),N'id',127,NULL),
            (OBJECT_ID(N'dbo.systems'),N'name',231,510),
            (OBJECT_ID(N'dbo.tags'),N'rules',231,NULL)
          ) required(object_id,column_name,type_id,max_bytes)
          WHERE NOT EXISTS(SELECT 1 FROM sys.columns native
            WHERE native.object_id=required.object_id AND native.name=required.column_name
              AND native.system_type_id=required.type_id AND native.user_type_id=required.type_id
              AND (required.max_bytes IS NULL OR native.max_length BETWEEN 2 AND required.max_bytes))
        )
        """;

    private static readonly string EstimateOpeningKeyedFallback = EstimateOpeningFields +
        EstimateOpeningEligibleFrom + " ORDER BY p.id;";

    // Keep ALL incoming/act/shipment/movement/procurement checks on numeric
    // keys only. The bounded key set owns the exact native system ID.
    private static readonly string EstimateOpeningEligibleKeys =
        "INSERT INTO @openingEligibleKeys (id,system_id) SELECT p.id,sy.id" +
        EstimateOpeningEligibleFrom + ";";

    // Copy only the proven, size-checked system name AFTER the numeric guards.
    // One scoped equality join, no note/formula/JSON or owner tags in its plan.
    // The following count check also refuses to use an incomplete name map.
    private const string EstimateOpeningDisplayKeys = """
        INSERT INTO @openingDisplayKeys (id,system_name)
        SELECT k.id,sy.name FROM @openingEligibleKeys k INNER HASH JOIN dbo.systems sy ON sy.id=k.system_id
        WHERE sy.contract_id=@contract;
        """;

    // A single admitted owner supplies these exact native values. In particular
    // the scalar tags query still uses the original native c.form comparison:
    // missing tag => NULL, duplicate match => the same SQL scalar refusal.
    // This SELECT assigns variables only and produces no additional result.
    private const string EstimateOpeningOwnerFields = """
        DECLARE @openingEpoch uniqueidentifier,@openingObject bigint,
          @openingName nvarchar(max),@openingForm nvarchar(max),@openingTagRules nvarchar(max);
        SELECT @openingEpoch=pm.epoch,@openingObject=c.object_id,@openingName=c.name,@openingForm=c.form,
          @openingTagRules=(SELECT t.rules FROM dbo.tags t WHERE t.[key]=c.form)
        FROM @openingOwner pm JOIN dbo.contracts c ON c.id=pm.id;
        """;

    // The existing ordered key-fetch shape has only two sources: a clustered
    // exact eligible key set and its native PK row. No sort/merge of wide
    // formula/JSON values by form or system can be required by another join.
    private static readonly string EstimateOpeningKeyedRows = EstimateOpeningFields
        .Replace("pm.epoch,p.system_id,c.object_id,","@openingEpoch AS epoch,p.system_id,@openingObject AS object_id,",StringComparison.Ordinal)
        .Replace(",c.name,sy.name,c.form,p.id,",",@openingName AS name,k.system_name AS name,@openingForm AS form,p.id,",StringComparison.Ordinal)
        .Replace("(SELECT t.rules FROM dbo.tags t WHERE t.[key]=c.form)","CAST(@openingTagRules AS nvarchar(max))",StringComparison.Ordinal) +
        " FROM @openingDisplayKeys k INNER LOOP JOIN dbo.positions p ON p.id=k.id ORDER BY k.id;";

    internal static readonly string EstimateOpeningProjectionSql = EstimateOpeningOwnerSql + "\n" +
        // An absent owner cannot produce a root: skip even the bounded probe
        // rather than rely on the optimizer to start the join from an empty map.
        EstimateOpeningKeys + "\nSET @openingRootCount=@@ROWCOUNT;\nEND;\nIF @openingRootCount=0 BEGIN\n" +
        EstimateOpeningEmptyRows + "\nEND ELSE IF @openingRootCount<@rootLimit BEGIN\n" +
        EstimateOpeningIncoming + "\nIF " + EstimateOpeningNativeMetadataTypes + " BEGIN\n" +
        EstimateOpeningEligibleKeys + "\nSET @openingEligibleCount=@@ROWCOUNT;\nIF @openingEligibleCount>0 BEGIN\n" +
        EstimateOpeningDisplayKeys + "\nIF @@ROWCOUNT=@openingEligibleCount BEGIN\n" +
        EstimateOpeningOwnerFields + "\n" + EstimateOpeningKeyedRows +
        "\nEND ELSE BEGIN\n" + EstimateOpeningKeyedFallback + "\nEND;\n" +
        "END ELSE BEGIN\n" + EstimateOpeningEmptyRows + "\nEND;\n" +
        "END ELSE BEGIN\n" + EstimateOpeningKeyedFallback + "\nEND;\n" +
        "END ELSE BEGIN\n" + EstimateOpeningFallbackRows + "\nEND;";

    internal static IReadOnlyList<T> ReadProjection<T>(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId, SqlPositionFeedFields Fields)> targets,
        Func<SqlDataReader, long, long, T> project, CancellationToken token = default, bool schema32Fixture = false,
        bool includeEstimateFields = false, bool includeCostNote = false, IReadOnlySet<long>? manualAreaIds = null,
        OwnedRootProjection ownedRoots = OwnedRootProjection.Strict, bool literalDisplay = false, bool literalFinancial = false)
    {
        token.ThrowIfCancellationRequested();
        if (literalFinancial && !literalDisplay) throw new ArgumentException("Financial row requires a literal display proof.");
        if (literalDisplay && (!schema32Fixture || includeEstimateFields || includeCostNote || manualAreaIds is not null ||
            ownedRoots != OwnedRootProjection.Strict || targets.Count is <1 or >2 ||
            targets.Any(t=>t.ContractId!=targets[0].ContractId ||
                t.Fields is not (SqlPositionFeedFields.Quantity or SqlPositionFeedFields.SalePrice)) ||
            targets.Select(t=>t.PositionId).Distinct().Count()!=targets.Count))
            throw new ArgumentException("Only one/two independent owned estimate prices or quantities carry their display rows.");
        if (includeCostNote && !schema32Fixture)
            throw new ArgumentException("Cost note requires an owned schema32 projection.");
        if (includeEstimateFields && (!schema32Fixture ||
            targets.Any(t => (t.Fields & SqlPositionFeedFields.Note) == 0)))
            throw new ArgumentException("Additional estimate fields require an unsigned owned estimate projection.");
        var includeManualArea = manualAreaIds is { Count: > 0 };
        if (includeManualArea && (!schema32Fixture || includeEstimateFields || includeCostNote ||
            targets.Any(t => t.Fields != SqlPositionFeedFields.FormulaNumeric)))
            throw new ArgumentException("Manual area requires the ordinary owned numeric estimate projection.");
        if (targets.Count is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions ||
            targets.Any(t => t.Fields == 0 || (t.Fields & ~SqlPositionFeedFields.All) != 0))
            throw new ArgumentOutOfRangeException(nameof(targets));
        // A combined read uses precisely the same native eligibility as the
        // standalone review. Only these exact shapes force both the same
        // unsigned/in-KP predicates. Estimate includes its native note fields.
        bool allowIneligible = ownedRoots != OwnedRootProjection.Strict;
        bool validShape = ownedRoots switch
        {
            OwnedRootProjection.Strict => true,
            OwnedRootProjection.Summary => !includeEstimateFields && !includeCostNote &&
                targets[0].Fields is SqlPositionFeedProjection.SummaryPrivateCostFields or SqlPositionFeedProjection.SummaryDraftFields,
            OwnedRootProjection.Materials => !includeEstimateFields && includeCostNote &&
                targets[0].Fields is SqlPositionFeedFields.PurchasePrice or SqlPositionFeedProjection.MaterialsDraftFields,
            OwnedRootProjection.Estimate => includeEstimateFields && targets[0].Fields == SqlPositionFeedProjection.EstimateDraftFields,
            _ => false
        };
        if (allowIneligible && (!schema32Fixture || includeManualArea || literalDisplay || !validShape ||
            targets.Any(t => t.ContractId <= 0 || t.ContractId != targets[0].ContractId ||
                t.PositionId <= 0 || t.Fields != targets[0].Fields) ||
            targets.Select(t => t.PositionId).Distinct().Count() != targets.Count))
            throw new ArgumentException("Expected one owned root projection.", nameof(targets));
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Projection read requires active Snapshot.");
        SqlWriteClientAdmission.RequireScopedPilot(conn);
        var template = WithProjectionColumns(CandidateSql,includeEstimateFields,includeCostNote,includeManualArea,
                allowIneligible,literalDisplay,literalFinancial)
            .Replace("{{lockPredicate}}", "AND ((requested.mask & 93)=0 OR c.locked=0) " +
                "AND ((requested.mask & 96)=0 OR ISNULL(p.out_of_kp,0)=0)" +
                (includeEstimateFields || includeManualArea ? " AND c.locked=0" : "") +
                (includeEstimateFields || includeManualArea || includeCostNote ? " AND ISNULL(p.out_of_kp,0)=0" :
                    schema32Fixture ? " AND ((requested.mask & 1)=0 OR ISNULL(p.out_of_kp,0)=0)" : ""));
        if (schema32Fixture) template = WithSchema32Eligibility(template);
        // The keyed projection is the same Snapshot proof as the whole-owner
        // projection, not a second source of incoming-edge eligibility.
        template=SplitIndependentIncomingEdges(template);
        return ReadCore(conn, tx, targets.Select(t => (t.ContractId, t.PositionId)).ToArray(),
            template, allowIneligible ? ProjectOwnedRoot : project, targets.Select(t => (int)t.Fields |
                (manualAreaIds?.Contains(t.PositionId) == true ? ManualAreaProjectionMask : 0)).ToArray(), token,
            allowIneligible: allowIneligible);

        T ProjectOwnedRoot(SqlDataReader reader, long contract, long position)
        {
            VerifyOwnedRootRow(reader, position, targets[0].Fields, ownedRoots, includeCostNote);
            return project(reader, contract, position);
        }
    }

    internal static void VerifyOwnedRootRow(IDataRecord reader, long position, SqlPositionFeedFields fields,
        OwnedRootProjection ownedRoots, bool includeCostNote)
    {
        // Position ID is appended after the projection's existing columns.
        int ordinal = ownedRoots switch
        {
            OwnedRootProjection.Summary when !includeCostNote => 19,
            OwnedRootProjection.Materials when includeCostNote => 21,
            OwnedRootProjection.Estimate => includeCostNote ? 25 : 24,
            _ => throw new ArgumentException("Expected an owned root projection.")
        };
        if (reader.FieldCount != ordinal + 1 || SqlInteger.ReadInt64(reader, ordinal) != position ||
            reader.GetInt32(16) != (int)fields)
            throw new InvalidDataException("Unexpected owned root original.");
    }

    private static IReadOnlyList<T> ReadCore<T>(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets, string template,
        Func<SqlDataReader, long, long, T> project, int[]? masks, CancellationToken token = default,
        bool allowIneligible = false,SqlSectionIdentity? numericOwner=null)
    {
        token.ThrowIfCancellationRequested();
        using var command = new SqlCommand { Connection = conn, Transaction = tx };
        command.CommandText = template.Replace("{{targets}}", BindTargets(command, targets, masks))
            .Replace("{{maskColumn}}", masks is null ? "" : ",mask");
        if(numericOwner is not null)BindCompanyWorkOwner(command,numericOwner);
        token.ThrowIfCancellationRequested();
        using var cancellation = SqlReadCancellation.Register(command, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(command, token);
        if (allowIneligible) return DecodeEligibleRows(reader,targets,project,token);
        var result = new T[targets.Count];
        for (var index = 0; index < targets.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (!reader.Read() || reader.GetInt32(10) != index)
                throw new SqlWriteDependencyException("Position is missing, protected, linked or outside the supported original scope.");
            token.ThrowIfCancellationRequested();
            result[index] = project(reader, targets[index].ContractId, targets[index].PositionId);
        }
        token.ThrowIfCancellationRequested();
        if (reader.Read() || reader.NextResult()) throw new InvalidDataException("Ambiguous or unexpected position original result.");
        token.ThrowIfCancellationRequested();
        return Array.AsReadOnly(result);
    }

    private static IReadOnlyList<T> DecodeEligibleRows<T,TReader>(TReader reader,
        IReadOnlyList<(long ContractId,long PositionId)> targets,Func<TReader,long,long,T> project,CancellationToken token)
        where TReader:IDataReader
    {
        var eligible=new List<T>(targets.Count);
        int previous=-1;
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var ordinal=reader.GetInt32(10);
            if (ordinal <= previous || ordinal >= targets.Count)
                throw new InvalidDataException("Ambiguous or unexpected eligible position original.");
            previous=ordinal;
            eligible.Add(project(reader,targets[ordinal].ContractId,targets[ordinal].PositionId));
        }
        if(reader.NextResult())throw new InvalidDataException("Unexpected eligible position result.");
        token.ThrowIfCancellationRequested();
        return eligible.AsReadOnly();
    }

    // Same-size batches with the same uniform/mixed shape reuse SQL text.
    // Bootstrap normally shares both contract and field mask; mixed refreshes
    // retain individual masks. At most 768 parameters, below SQL Server's limit.
    internal static string BindTargets(SqlCommand command,
        IReadOnlyList<(long ContractId, long PositionId)> targets, int[]? masks)
    {
        if (targets.Count is < 1 or > SqlNoteWriteBaseline.MaxRefreshPositions ||
            (masks is not null && masks.Length != targets.Count))
            throw new ArgumentOutOfRangeException(nameof(targets));
        var sharedContract = targets.All(t => t.ContractId == targets[0].ContractId);
        if (sharedContract)
            command.Parameters.Add("@contract", SqlDbType.BigInt).Value = targets[0].ContractId;
        var sharedMask = masks is not null && masks.All(mask => mask == masks[0]);
        if (sharedMask)
            command.Parameters.Add("@mask", SqlDbType.Int).Value = masks![0];
        var values = new string[targets.Count];
        for (var index = 0; index < targets.Count; index++)
        {
            var suffix = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var contract = sharedContract ? "@contract" : "@contract" + suffix;
            values[index] = "(" + contract + ",@position" + suffix + "," + suffix +
                (masks is null ? "" : sharedMask ? ",@mask" : ",@mask" + suffix) + ")";
            command.Parameters.Add("@position" + suffix, SqlDbType.BigInt).Value = targets[index].PositionId;
            if (!sharedContract)
                command.Parameters.Add(contract, SqlDbType.BigInt).Value = targets[index].ContractId;
            if (masks is not null && !sharedMask)
                command.Parameters.Add("@mask" + suffix, SqlDbType.Int).Value = masks[index];
        }
        return string.Join(",", values);
    }

    internal static bool SameIdentityOwner(SqlNoteWriteBaseline before, SqlNoteWriteBaseline now) =>
        now.Schema32Fixture == before.Schema32Fixture && now.EstimateScalarOnly == before.EstimateScalarOnly &&
        (!before.EstimateScalarOnly || now.Field == before.Field) &&
        now.ComponentNumeric == before.ComponentNumeric &&
        now.ParentId == before.ParentId && now.StageSourceId == before.StageSourceId &&
        Equals(now.NoteOwner, before.NoteOwner) && Equals(now.NumericOwner,before.NumericOwner) &&
        now.ProtocolEpoch == before.ProtocolEpoch && now.SystemId == before.SystemId && now.ObjectId == before.ObjectId &&
        now.ContractId == before.ContractId && now.PositionId == before.PositionId && now.Form.Equals(before.Form);

    internal static bool SameIdentity(SqlNoteWriteBaseline before, SqlNoteWriteBaseline now) =>
        SameIdentityOwner(before,now) &&
        (before.Field == "name" || now.Name.Equals(before.Name)) &&
        (before.Field == "unit" || now.Unit.Equals(before.Unit)) &&
        now.CatalogId.Equals(before.CatalogId);

    internal static IEnumerable<SqlWriteScopeRequest> IdentityScopes(SqlNoteWriteBaseline original) => [
        new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.System, original.SystemId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared)];

    internal static SqlWriteScopeRequest FieldScope(SqlWriteTarget target, SqlWriteLockMode mode) =>
        new(new(target.Entity, target.Id, SqlWriteScopeRole.Field, target.Field), mode);
}
