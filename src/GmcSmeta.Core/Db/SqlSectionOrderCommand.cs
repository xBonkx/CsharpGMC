using System.Data;
using System.Data.Common;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact complete bounded tree of an unsigned ordinary parent KP.
/// Existing stage copies are not rewritten. Reparenting has separate link guards.</summary>
internal sealed class SqlSectionOrderOriginal
{
    // Section order owns the entire contract structure. The exclusive
    // contract State/Structure/Membership fence is shared by all admitted
    // writers of its systems, positions, stages and acts. Do not acquire
    // thousands of redundant descendant locks. Full native tree proof and
    // the set-based CAS still cover every row; the receipt remains bounded.
    internal const int MaxSections = EstimateDragPlan.MaxPositions;
    internal sealed record Entry(long Id, long? ParentId, int Order, long? StageSource=null, bool? Outside=null);
    internal SqlSectionIdentity Identity { get; }
    internal IReadOnlyList<Entry> Entries { get; }
    internal sealed record CollateralEntry(long Id, string? Name, SqlSectionRenameOriginal.NativeCollateral Values);
    internal IReadOnlyList<CollateralEntry>? Collateral { get; private init; }
    internal static CollateralEntry ReadCollateral(DbDataReader reader) =>
        new(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(7)?null:reader.GetString(7),
            SqlSectionRenameOriginal.ReadCollateral(reader));
    internal long ContractId => Identity.ContractId;
    internal Guid ProtocolEpoch => Identity.ProtocolEpoch;

    private SqlSectionOrderOriginal(SqlSectionIdentity identity, IEnumerable<Entry> entries)
    {
        Identity = identity;
        Entries = CaptureBoundedTree(entries);
    }

    // Use the authoritative displayed Snapshot, not a later read that could
    // silently adopt a peer's native ordering while retaining visible siblings.
    internal static SqlSectionOrderOriginal FromDisplayed(SqlSectionIdentity identity, EstimateDocument document)
    {
        if (!identity.Schema32Fixture || identity.ContractId != document.ContractId || document.Locked ||
            identity.Locked || document.NativeSectionOrders is not { } native ||
            document.NativeSectionSources is not { } sources || sources.Count != native.Count ||
            native.Count is < 2 or > MaxSections)
            throw new SqlWriteDependencyException("Exact displayed section tree is unavailable.");
        var displayed = document.Rows.Where(r => r.IsSystem).Take(MaxSections + 1).ToArray();
        if (displayed.Length != native.Count)
            throw new SqlWriteDependencyException("Displayed section membership is incomplete.");
        var entries = displayed.Select(r => native.TryGetValue(r.SystemId, out var order) && order is int value
            && sources.TryGetValue(r.SystemId,out var stageSource)
            ? new Entry(r.SystemId, r.ParentSystemId, value,stageSource)
            : throw new SqlWriteDependencyException("Exact native section order is unavailable."));
        var original = new SqlSectionOrderOriginal(identity, entries);
        if (!MatchesDisplayedTree(original.Entries, displayed.Select(r => ((long)r.SystemId, (long?)r.ParentSystemId))))
            throw new SqlWriteDependencyException("Displayed section order does not match the SQL snapshot.");
        return original;
    }

    // All structural owners retain at most one excess entry as evidence
    // of an incomplete admission, before sorting/materializing the tree.
    internal static IReadOnlyList<Entry> CaptureBoundedTree(IEnumerable<Entry> entries, int maxEntries = MaxSections, int minEntries = 2)
    {
        var captured = entries.Take(maxEntries + 1).OrderBy(e => e.Id).ToArray();
        RequireTree(captured, maxEntries, minEntries);
        return Array.AsReadOnly(captured);
    }

    internal static void RequireTree(IReadOnlyList<Entry> entries, int maxEntries = MaxSections, int minEntries = 2)
    {
        if (entries.Count < minEntries || entries.Count > maxEntries || entries.Any(e => e.Id <= 0) ||
            entries.Select(e => e.Id).Distinct().Count() != entries.Count)
            throw new SqlWriteDependencyException($"Exact complete tree of {minEntries}–{maxEntries} entries required.");
        var roots = entries.Where(e => e.ParentId is null).Select(e => e.Id).ToHashSet();
        if (entries.Any(e => e.ParentId is long parent && !roots.Contains(parent)))
            throw new SqlWriteDependencyException("Only a two-level section tree is admitted.");
    }

    // The WPF SortKey is a flattened display index, not the native SQL
    // order value. Compare exact membership/parents and sibling ordering,
    // then retain the native values for the command's transaction CAS.
    internal static bool MatchesDisplayedTree(IReadOnlyList<Entry> entries,
        IEnumerable<(long Id, long? ParentId)> displayed, int maxEntries = MaxSections, int minEntries = 2)
    {
        RequireTree(entries, maxEntries, minEntries);
        return InDisplayOrder(entries).Select(e => (e.Id, e.ParentId))
            .SequenceEqual(displayed.Take(maxEntries + 1));
    }

    // Same native sibling ranking for the displayed preimage and a receipt-backed inverse.
    internal static IEnumerable<Entry> InDisplayOrder(IEnumerable<Entry> entries)
    {
        var children = entries.ToLookup(e => e.ParentId);
        return children[null].OrderBy(e => e.Order).ThenBy(e => e.Id)
            .SelectMany(root => new[] { root }.Concat(children[root.Id].OrderBy(e => e.Order).ThenBy(e => e.Id)));
    }

    internal static long[] RequirePermutation(IReadOnlyList<Entry> entries, IEnumerable<long> requested,
        int maxEntries = MaxSections)
    {
        RequireTree(entries, maxEntries);
        ArgumentNullException.ThrowIfNull(requested);
        var ids = requested.Take(maxEntries + 1).ToArray();
        if (ids.Length != entries.Count || ids.Distinct().Count() != ids.Length ||
            !ids.ToHashSet().SetEquals(entries.Select(e => e.Id)))
            throw new ArgumentException("Reorder must include every existing section exactly once.", nameof(requested));
        var byId = entries.ToDictionary(e => e.Id);
        long? root = null;
        foreach (var id in ids)
        {
            if (byId[id].ParentId is null) root = id;
            else if (byId[id].ParentId != root)
                throw new ArgumentException("Subsections must stay together after their existing root.", nameof(requested));
        }
        return ids;
    }

    internal static Task<SqlSectionOrderOriginal> CaptureOwnedSchema32Async(string cs,string nonce,long contractId,
        CancellationToken token=default) => SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>Read(conn,tx,contractId,ct),token);

    // Structural operations change only native names/order, not totals or
    // allocations. Use one identity projection for KP, main, dop and their
    // ordinary stages, independent of financial form/discount eligibility.
    // The agreement and base-document shape follows the legal act policy;
    // stage membership follows the existing stage creation/rename policy.
    // R39 has a separate live-label opt-in below; financial/structural
    // callers of OwnedIdentitySql keep their existing signed-act guards.
    // SQL Server timestamp/rowversion needs an explicit binary(8) cast
    // before style 2; converting timestamp straight to varchar emits 8 raw
    // characters instead of the exact 16 hex digits (including leading zeros).
    private const string HexPrefix = "CONVERT(varchar(16),CONVERT(binary(8),";
    private const string HexSuffix = ".row_version),2)";
    internal const string AgreementVersionHexSql = HexPrefix + "g" + HexSuffix;
    internal const string AgreementVersionHexSqlForA = HexPrefix + "a" + HexSuffix;
    internal const string OwnedIdentityColumns = $"""
        pm.epoch,c.object_id,c.form,c.kind,c.company_id,c.agreement_id,c.base_contract_id,c.annex_number,
               {AgreementVersionHexSql},c.number,b.number,c.locked,c.stage_of,
               CASE WHEN c.stage_of IS NOT NULL THEN r.kind END,
               CASE WHEN c.stage_of IS NOT NULL THEN r.base_contract_id END
        """;

    // Contract/group ownership only. Scalar internal expenses do not mutate
    // positions, allocations or historical print names and must not scan
    // those graphs. Keep signature/target and structural constraints in the
    // structural caller, while sharing the same exact legal/group identity.
    internal const string OwnedIdentityFrom = OwnedIdentityHead + " AND " + OwnedDocumentShape + OwnedIdentityTail;

    // Alternative for a single price in an unsigned numbered MAIN, never for a stage or ДС.
    internal static readonly string NumberedMainPriceIdentityFrom = OwnedIdentityHead + " AND " +
        OwnedDocumentShape.Replace(MainWithEmptyAnnex,
            MainWithEmptyAnnex + " OR (r.kind=N'main' AND r.id=c.id AND r.base_contract_id IS NULL" +
            " AND c.locked=0 AND DATALENGTH(r.annex_number) BETWEEN 2 AND 400)", StringComparison.Ordinal) +
        OwnedIdentityTail;

    private const string MainWithEmptyAnnex =
        "(r.kind=N'main' AND r.base_contract_id IS NULL AND DATALENGTH(r.annex_number)=0)";

    private const string OwnedIdentityHead = """
        FROM dbo.contracts c
        JOIN dbo.contracts r ON r.id=COALESCE(c.stage_of,c.id) AND r.object_id=c.object_id
        JOIN dbo.objects o ON o.id=c.object_id
        LEFT JOIN dbo.agreements g ON g.id=c.agreement_id AND g.object_id=c.object_id
        LEFT JOIN dbo.contracts b ON b.id=r.base_contract_id
        CROSS JOIN dbo.gmc_write_protocol pm
        WHERE c.id=@id AND pm.id=1 AND pm.protocol_version=2
          AND c.stage_rest=0 AND o.archived=0
          AND c.form IS NOT NULL AND c.annex_number IS NOT NULL
          AND r.stage_of IS NULL AND r.stage_rest=0
          AND (c.agreement_id IS NULL OR (g.id IS NOT NULL AND g.archived=0))
          AND (c.stage_of IS NULL OR (c.kind=N'kp' AND c.base_contract_id IS NULL
              AND DATALENGTH(c.annex_number)=0 AND r.locked=0
              AND ISNULL(c.company_id,0)=ISNULL(r.company_id,0)
              AND ISNULL(c.agreement_id,0)=ISNULL(r.agreement_id,0)))
        """ + "\n";

    private const string OwnedDocumentShape = $"""
          ((r.kind=N'kp' AND r.base_contract_id IS NULL AND DATALENGTH(r.annex_number)=0)
            OR (r.kind IN(N'main',N'dop') AND g.id IS NOT NULL
              AND DATALENGTH(r.number)>0 AND ISNULL(r.company_id,0)=ISNULL(g.company_id,0)
              AND ({MainWithEmptyAnnex}
                OR (r.kind=N'dop' AND b.kind=N'main' AND b.object_id=r.object_id
                    AND b.agreement_id=g.id AND b.base_contract_id IS NULL AND b.stage_of IS NULL
                    AND b.stage_rest=0 AND DATALENGTH(b.number)>0 AND DATALENGTH(b.annex_number)=0
                    AND ISNULL(b.company_id,0)=ISNULL(g.company_id,0)))
              AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.agreement_id=g.id
                  AND d.kind=N'main' AND d.id<>COALESCE(b.id,r.id))))
        """ + "\n";

    private const string OwnedIdentityTail = """
          AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml
              WHERE ml.document_id IN(c.id,r.id,b.id)
                AND (c.agreement_id IS NULL OR ml.agreement_id<>c.agreement_id))
          AND NOT EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key] IN
              (N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id),
               N'gmc_kp_archived:'+CONVERT(nvarchar(32),r.id),
               N'gmc_kp_archived:'+CONVERT(nvarchar(32),b.id)) AND m.[value] IS NOT NULL)
          AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id AND c.kind<>N'main')
          AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id AND (
              c.stage_of IS NOT NULL OR d.object_id<>c.object_id OR d.kind<>N'kp'
              OR d.base_contract_id IS NOT NULL OR DATALENGTH(d.annex_number)<>0
              OR ISNULL(d.company_id,0)<>ISNULL(c.company_id,0)
              OR ISNULL(d.agreement_id,0)<>ISNULL(c.agreement_id,0)
              OR EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=d.id
                  AND (c.agreement_id IS NULL OR ml.agreement_id<>c.agreement_id))
              OR EXISTS(SELECT 1 FROM dbo.meta m WHERE m.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),d.id)
                  AND m.[value] IS NOT NULL)
              OR EXISTS(SELECT 1 FROM dbo.contracts nested WHERE nested.stage_of=d.id OR nested.base_contract_id=d.id)))
        """;

    private const string UnsignedStructureOwner = """
          AND c.locked=0 AND (c.stage_of IS NULL OR c.stage_sum IS NULL)
          AND NOT EXISTS(SELECT 1 FROM dbo.acts a
              WHERE a.contract_id=c.id AND (a.signed<>0 OR c.kind=N'kp'))
        """;

    internal static readonly string OwnedIdentitySql = "SELECT " + OwnedIdentityColumns + " " + OwnedIdentityFrom +
        UnsignedStructureOwner + "\n" + OwnedStructureGraphSql;

    // Source-only authority for copying physical stage values into a NEW unsigned
    // standalone KP. A fixed target or a signed local act must not be edited or
    // re-valued. The copy separately proves their immutable native contents.
    // Keep every structural/foreign check; only this read-only route admits a
    // protected document/parent. OwnedIdentitySql remains the mutating guard.
    internal static readonly string RegularStageCopyIdentitySql = "SELECT " + OwnedIdentityColumns + " " +
        OwnedIdentityFrom.Replace("AND r.locked=0", "AND r.locked IN (0,1)", StringComparison.Ordinal) + """
          AND c.kind=N'kp' AND r.kind=N'kp' AND c.agreement_id IS NULL AND r.agreement_id IS NULL
          AND c.locked IN (0,1) AND r.locked IN (0,1) AND (c.stage_of IS NULL OR c.stage_no>0)
        """ + "\n" + OwnedStructureGraphBeforeAct + OwnedStructureGraphAfterAct;

    // Read-only witness for a retained signed ordinary DS. No writer
    // consumes this identity, and local signed acts remain allowed. The
    // normal graph's exact legal owner and foreign-stage/act guards stay.
    internal static readonly string RetainedSignedDopIdentitySql =
        "SELECT " + OwnedIdentityColumns + " " + OwnedIdentityFrom +
        "\n AND c.kind=N'dop' AND c.locked=1 AND c.stage_of IS NULL\n" + RetainedLegalIndependentGraph;

    // Only reversible empty-DS operations consume these read-only identities.
    // Numbered MAIN and its direct retained DS share the exact same legal graph.
    private static readonly string RetainedLegalNumberedIdentityFrom = OwnedIdentityHead + " AND " +
        OwnedDocumentShape.Replace(MainWithEmptyAnnex, MainWithEmptyAnnex +
            " OR (r.kind=N'main' AND r.id=c.id AND r.base_contract_id IS NULL" +
            " AND DATALENGTH(r.annex_number) BETWEEN 2 AND 400)", StringComparison.Ordinal)
        .Replace("DATALENGTH(b.annex_number)=0", "DATALENGTH(b.annex_number) BETWEEN 0 AND 400", StringComparison.Ordinal) + OwnedIdentityTail;

    internal static readonly string RetainedDopIdentitySql =
        "SELECT " + OwnedIdentityColumns + " " + RetainedLegalNumberedIdentityFrom + """
          AND c.kind=N'dop' AND c.locked IN (0,1) AND c.stage_of IS NULL
          AND c.stage_no IS NULL AND c.stage_sum IS NULL AND DATALENGTH(c.annex_number)=0
        """ + "\n" + RetainedLegalIndependentGraph;

    // Section deletion only retains a historical direct DS without a modern
    // agreement mapping. Its exact native base/owner is read-only; none of the
    // mutating identity statements acquires this legacy authority.
    internal static readonly string RetainedUnmappedDopIdentitySql =
        "SELECT " + OwnedIdentityColumns + " " + OwnedIdentityHead + """
          AND c.kind=N'dop' AND c.locked IN (0,1) AND c.stage_of IS NULL
          AND c.stage_no IS NULL AND c.stage_sum IS NULL AND DATALENGTH(c.annex_number)=0
          AND c.agreement_id IS NULL AND b.kind=N'main' AND b.object_id=c.object_id
          AND b.agreement_id IS NULL AND b.base_contract_id IS NULL AND b.stage_of IS NULL AND b.stage_rest=0
          AND (b.company_id=c.company_id OR (b.company_id IS NULL AND c.company_id IS NULL))
        """ + "\n" + OwnedIdentityTail + "\n" + RetainedLegalIndependentGraph;

    // Only the explicit section-delete preservation may retain a direct DS
    // with an enumerated stage group. All native owner, archive, structure and
    // foreign act/link predicates remain identical to the independent reader.
    internal static string RetainedSectionDeletionDopIdentitySql(bool unmapped) =>
        (unmapped?RetainedUnmappedDopIdentitySql:RetainedDopIdentitySql).Replace(
            "AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id)","",StringComparison.Ordinal);

    internal static readonly string RetainedMainIdentitySql =
        "SELECT " + OwnedIdentityColumns + " " + RetainedLegalNumberedIdentityFrom + """
          AND c.kind=N'main' AND c.locked IN (0,1) AND c.stage_of IS NULL
          AND c.base_contract_id IS NULL AND c.stage_no IS NULL AND c.stage_sum IS NULL
        """ + "\n" + RetainedLegalIndependentGraph;

    private const string RetainedLegalIndependentGraph = """
          AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.systems sy
              LEFT JOIN dbo.systems parent ON parent.id=sy.parent_id
              WHERE sy.contract_id=c.id AND sy.parent_id IS NOT NULL AND
                (parent.id IS NULL OR parent.contract_id<>c.id))
          AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
              LEFT JOIN dbo.positions parent ON parent.id=p.parent_id
              LEFT JOIN dbo.systems parentSy ON parentSy.id=parent.system_id
              WHERE sy.contract_id=c.id AND p.parent_id IS NOT NULL AND
                (parentSy.id IS NULL OR parentSy.contract_id<>c.id))
          AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
              JOIN dbo.positions child ON child.parent_id=p.id
              JOIN dbo.systems childSy ON childSy.id=child.system_id
              WHERE sy.contract_id=c.id AND childSy.contract_id<>c.id)
        """ + "\n" + OwnedStructureGraphBeforeAct + OwnedStructureGraphAfterAct;

    // R39 only: section labels/order in an unlocked estimate remain editable
    // with signed KS. Their next print intentionally uses the live sections,
    // exactly as legacy (owner decision 18.12.2026). Other structural writers
    // retain OwnedIdentitySql and its signed-act/financial-stage restrictions.
    private const string StructuralLegalIdentityFrom =
        OwnedIdentityHead + " AND (" + OwnedDocumentShape + " OR " +
        "(r.kind IN(N'main',N'dop') AND r.agreement_id IS NULL AND r.base_contract_id IS NULL))\n" +
        OwnedIdentityTail;
    internal static readonly string RenameOrderIdentitySql = "SELECT " + OwnedIdentityColumns + " " +
        StructuralLegalIdentityFrom + " AND c.locked=0\n" +
        IndependentExtraDeleteBeforeAct + IndependentExtraDeleteStructureGraph;

    // Estimate cells use the same legal/group provenance as rename/order, including
    // independent historical MAIN/DOP documents and numbered MAIN applications.
    // Financial effects are protected separately by the complete native graph.
    private static string WithNumberedMainIdentity(string sql) => sql.Replace(
        OwnedDocumentShape, OwnedDocumentShape.Replace(MainWithEmptyAnnex,
            MainWithEmptyAnnex + " OR (r.kind=N'main' AND r.id=c.id AND r.base_contract_id IS NULL" +
            " AND DATALENGTH(r.annex_number) BETWEEN 2 AND 400)", StringComparison.Ordinal), StringComparison.Ordinal)
        .Replace("DATALENGTH(b.annex_number)=0", "DATALENGTH(b.annex_number) BETWEEN 0 AND 400", StringComparison.Ordinal);
    internal static readonly string EstimateCellIdentitySql = WithNumberedMainIdentity(RenameOrderIdentitySql);

    // Permanent ordinary section deletion admits the same exact legal/group
    // identity as displayed estimate cells, NOT the live-label permission to
    // edit signed/foreign act graphs. Physical stages have their own route.
    internal static readonly string SectionDeletionIdentitySql = WithNumberedMainIdentity(
        "SELECT " + OwnedIdentityColumns + " " + StructuralLegalIdentityFrom + UnsignedStructureOwner +
        "\n AND c.stage_of IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=c.id AND a.signed IS NULL)\n" +
        OwnedStructureGraphSql);

    // A physical stage can belong to a numbered MAIN. Only the plan-clear
    // reader also captures the exact parent and base numbers for its CAS.
    internal static readonly string SummaryPlanIdentitySql = EstimateCellIdentitySql
        .Replace(OwnedIdentityColumns, OwnedIdentityColumns + ",r.number,r.annex_number,b.annex_number ", StringComparison.Ordinal)
        .Replace("r.id=c.id AND r.base_contract_id IS NULL", "r.base_contract_id IS NULL", StringComparison.Ordinal);

    // Independent extra deletion also opts into local signed acts and exact
    // cross-owner KS lines of a linked parent/physical stage. R39 above reuses
    // only this exact graph eligibility for labels/order, never its DML.
    // Both are separate native proofs before DML and after the journal INSERT.
    // All other structural readers still use the original signed-act and graph
    // guards, and malformed cross-owner references stay rejected everywhere.
    internal static readonly string IndependentExtraDeleteIdentitySql = "SELECT " + OwnedIdentityColumns +
        ",c.stage_sum,CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.acts a " +
        "WHERE a.contract_id=c.id AND a.signed<>0) THEN 1 ELSE 0 END) AS has_signed_acts," +
        "CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.act_lines al " +
        "JOIN dbo.acts a ON a.id=al.act_id JOIN dbo.contracts owner ON owner.id=a.contract_id " +
        "JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id " +
        "JOIN dbo.contracts d ON d.id=sy.contract_id " +
        "WHERE a.contract_id<>d.id AND (a.contract_id=c.id OR d.id=c.id OR owner.stage_of=c.id OR d.stage_of=c.id)) " +
        "THEN 1 ELSE 0 END) AS has_foreign_act_lines " +
        OwnedIdentityFrom + """
          AND c.locked=0
        """ + "\n" + IndependentExtraDeleteBeforeAct + IndependentExtraDeleteStructureGraph;

    internal const string OwnedStructureGraphSql =
        OwnedStructureGraphBeforeAct + " OR a.signed<>0" + OwnedStructureGraphAfterAct;

    private const string LocalActOwnerScope = "\n      WHERE sy.contract_id=c.id";
    private const string OwnedStructureGraphBeforeAct =
        OwnedStructureGraphBeforeForeignAct + LocalActOwnerScope + " AND (a.contract_id<>c.id";

    // Check distinct sources of a structural violation in separate anti-joins.
    // SQL can then start at an actual link or act line instead of probing
    // the same relations once per owned position or section.
    private const string OwnedStructureGraphBeforeForeignAct = """
          AND NOT EXISTS(SELECT 1 FROM dbo.systems sy
              LEFT JOIN dbo.systems src ON src.id=sy.stage_sys_src
              LEFT JOIN dbo.systems parent ON parent.id=sy.parent_id
              WHERE sy.contract_id=c.id AND sy.stage_sys_src IS NOT NULL AND (c.stage_of IS NULL OR src.id IS NULL
                    OR src.contract_id<>r.id OR src.stage_sys_src IS NOT NULL
                    OR (sy.parent_id IS NULL AND src.parent_id IS NOT NULL)
                    OR (sy.parent_id IS NOT NULL AND (parent.id IS NULL OR parent.contract_id<>c.id
                        OR parent.stage_sys_src IS NULL OR src.parent_id IS NULL OR parent.stage_sys_src<>src.parent_id))))
          AND NOT EXISTS(SELECT 1 FROM dbo.systems child JOIN dbo.systems sy ON sy.id=child.parent_id
              WHERE sy.contract_id=c.id AND child.contract_id<>c.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.systems linked JOIN dbo.systems sy ON sy.id=linked.stage_sys_src
              JOIN dbo.contracts d ON d.id=linked.contract_id
              WHERE sy.contract_id=c.id AND (d.stage_of IS NULL OR d.stage_of<>c.id))
          AND NOT EXISTS(SELECT stage_sys_src FROM dbo.systems WHERE contract_id=c.id AND stage_sys_src IS NOT NULL
              GROUP BY stage_sys_src HAVING COUNT(*)>1)
          AND NOT EXISTS(SELECT 1 FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
              LEFT JOIN dbo.positions src ON src.id=p.stage_src
              LEFT JOIN dbo.systems srcsys ON srcsys.id=src.system_id
              WHERE sy.contract_id=c.id AND p.stage_src IS NOT NULL AND (c.stage_of IS NULL OR src.id IS NULL OR srcsys.id IS NULL
                    OR srcsys.contract_id<>r.id OR sy.stage_sys_src IS NULL OR src.system_id<>sy.stage_sys_src))
          AND NOT EXISTS(SELECT 1 FROM dbo.positions linked JOIN dbo.positions p ON p.id=linked.stage_src
              JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.systems dest ON dest.id=linked.system_id
              JOIN dbo.contracts d ON d.id=dest.contract_id WHERE sy.contract_id=c.id AND linked.stage_src IS NOT NULL
                AND (d.stage_of IS NULL OR d.stage_of<>c.id OR dest.stage_sys_src IS NULL OR dest.stage_sys_src<>sy.id))
          AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
              JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id
        """;

    private const string OwnedStructureGraphAfterAct = """
        ))
          -- Stage acts print their own sections, never the source KP's names
          -- or order. Admit local lines, but reject cross-owner references
          -- in either direction throughout the affected parent/stage group.
          AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
              JOIN dbo.contracts owner ON owner.id=a.contract_id
              JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id
              JOIN dbo.contracts d ON d.id=sy.contract_id
              WHERE a.contract_id<>d.id
                AND (a.contract_id=c.id OR d.id=c.id OR owner.stage_of=c.id OR d.stage_of=c.id))
          AND (
        """+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+");";

    // Exact pair tail of the shared structure head. A root line on the
    // selected contract may belong to its exact direct parent/physical-stage
    // counterpart; every other stage/system/position mismatch remains rejected.
    // Resolve the unique act-owner contract once in the relational join.
    // The old correlated EXISTS repeated that PK probe for every act line.
    // A missing child or NULL stage_of is explicitly false, exactly as EXISTS;
    // a bare equality here would incorrectly turn the outer NOT into UNKNOWN.
    private const string IndependentExtraDeleteBeforeAct =
        OwnedStructureGraphBeforeForeignAct +
        "\n      LEFT JOIN dbo.contracts child ON child.id=a.contract_id" +
        LocalActOwnerScope + " AND a.contract_id<>c.id" + """
                      AND NOT (p.parent_id IS NULL AND (
                        (c.stage_of IS NULL AND child.stage_of IS NOT NULL AND child.stage_of=c.id)
                        OR (c.stage_of IS NOT NULL AND a.contract_id=c.stage_of)))
        """;

    // Exact pair suffix shared with live section labels/order. An exact direct
    // physical-stage pair (parent<->stage) may contain a cross-owner root act
    // line only when one side is the selected contract and the other is its
    // direct stage_of counterpart. Both contracts are already validated by
    // OwnedIdentityFrom; the bounded foreign proof keeps these rows native.
    private const string IndependentExtraDeleteStructureGraph = """
        )
          AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
              JOIN dbo.contracts owner ON owner.id=a.contract_id
              JOIN dbo.positions p ON p.id=al.position_id JOIN dbo.systems sy ON sy.id=p.system_id
              JOIN dbo.contracts d ON d.id=sy.contract_id
              WHERE a.contract_id<>d.id
                AND (a.contract_id=c.id OR d.id=c.id OR owner.stage_of=c.id OR d.stage_of=c.id)
                AND NOT (p.parent_id IS NULL AND (
                    (owner.stage_of=d.id AND (owner.id=c.id OR d.id=c.id))
                    OR (d.stage_of=owner.id AND (owner.id=c.id OR d.id=c.id)))))
          AND (
        """+SqlWriteProtocolAdmission.Fixture32SchemaPredicate+");";

    internal static SqlSectionIdentity ReadOwnedIdentity(SqlConnection conn,SqlTransaction tx,long contractId,
        CancellationToken token=default, bool renameAndOrder=false)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        using var cmd=new SqlCommand(renameAndOrder ? RenameOrderIdentitySql : OwnedIdentitySql,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var identity=SqlSectionIdentity.ReadOwned(reader,contractId,token);
        if (identity.Locked || reader.NextResult())
            throw new SqlWriteDependencyException("Signed or ineligible section document.");
        return identity;
    }

    // Owned sparse ACK needs both exact generated-slot shape and the existing
    // rename/order owner. Keep both native SELECTs in the same Snapshot and
    // decode them independently; only their provider round trip is shared.
    internal static SqlSectionIdentity? ReadRenameOrderIdentityWithGeneratedSlot(SqlConnection conn,SqlTransaction tx,
        long contractId,CancellationToken token=default)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        if(tx.IsolationLevel!=IsolationLevel.Snapshot)
            throw new InvalidOperationException("The batched readback requires an active Snapshot.");
        using var cmd=new SqlCommand(SqlWriteGeneratedIds.FixtureColumnProbeSql+"\n"+RenameOrderIdentitySql,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        return DecodeRenameOrderIdentityWithGeneratedSlot(reader,contractId,token);
    }

    internal static SqlSectionIdentity? DecodeRenameOrderIdentityWithGeneratedSlot(DbDataReader reader,long contractId,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(reader.FieldCount!=1 || !reader.Read()) throw new InvalidDataException("Missing generated identity slot probe.");
        var installed=SqlWriteGeneratedIds.DecodeFixtureColumnState(reader.GetValue(0));
        if(reader.Read() || !reader.NextResult())
            throw new InvalidDataException("Unexpected generated identity slot probe.");
        token.ThrowIfCancellationRequested();
        if(!installed)return null; // No native generated slot: keep the old refusal.
        if(reader.FieldCount!=15)throw new InvalidDataException("Unexpected native section identity shape.");
        var identity=SqlSectionIdentity.ReadOwned(reader,contractId,token);
        if(identity.Locked || reader.NextResult())
            throw new SqlWriteDependencyException("Signed or ineligible section document.");
        return identity;
    }

    internal static SqlSectionOrderOriginal Read(SqlConnection conn,SqlTransaction tx,long contractId,
        CancellationToken token=default, bool readCollateral=false,bool estimateCells=false)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn,tx,contractId,token);
        var collateralColumns = readCollateral ? ",sy.smr_amount,sy.heading,sy.source_num,sy.name" : "";
        using var cmd=new SqlCommand((estimateCells?EstimateCellIdentitySql:RenameOrderIdentitySql) + "\n" + $$"""
            SELECT TOP(@limit) sy.id,sy.parent_id,sy.[order],sy.stage_sys_src{{collateralColumns}} FROM dbo.systems sy
            WHERE sy.contract_id=@id
            ORDER BY sy.id;
            """,conn,tx);
        cmd.Parameters.Add("@id",SqlDbType.BigInt).Value=contractId;
        cmd.Parameters.Add("@limit",SqlDbType.Int).Value=MaxSections+1;
        using var cancellation=SqlReadCancellation.Register(cmd,token);
        using var reader=(SqlDataReader)SqlReadCancellation.ExecuteReader(cmd,token);
        var identity=SqlSectionIdentity.ReadOwned(reader,contractId,token);
        if (identity.Locked || !reader.NextResult())
            throw new SqlWriteDependencyException("Signed or ineligible section tree.");
        var entries=new List<Entry>(Math.Min(256,MaxSections));
        var collateral=readCollateral ? new List<CollateralEntry>() : null;
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.IsDBNull(2)) throw new SqlWriteDependencyException("Exact native section order is unavailable.");
            entries.Add(new(SqlInteger.ReadInt64(reader,0),reader.IsDBNull(1)?null:SqlInteger.ReadInt64(reader,1),
                SqlInteger.ReadInt32(reader,2),reader.IsDBNull(3)?null:SqlInteger.ReadInt64(reader,3)));
            collateral?.Add(ReadCollateral(reader));
            if(entries.Count>MaxSections) throw new SqlWriteDependencyException("Section tree exceeds bounded reorder scope.");
        }
        if(reader.NextResult()) throw new InvalidDataException("Unexpected section tree result.");
        token.ThrowIfCancellationRequested();
        return new(identity,entries) { Collateral = collateral?.AsReadOnly() };
    }

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach(var dependency in Identity.Dependencies()) yield return dependency;
        yield return new(new(SqlWriteEntity.Contract,ContractId,"locked"),SqlWriteValue.From(false));
        foreach(var entry in Entries)
        {
            yield return new(new(SqlWriteEntity.System,entry.Id,"contract_id"),SqlWriteValue.From(ContractId));
            yield return new(new(SqlWriteEntity.System,entry.Id,"parent_id"),SqlWriteValue.From(entry.ParentId));
            yield return new(new(SqlWriteEntity.System,entry.Id,"stage_sys_src"),SqlWriteValue.From(entry.StageSource));
        }
    }

    internal bool SameScope(SqlSectionOrderOriginal other) => Identity==other.Identity &&
        Entries.SequenceEqual(other.Entries);

    internal SqlSectionOrderOriginal Advance(SqlWriteReceipt receipt)
    {
        var orders=receipt.Changes.Where(c=>c.Target.Field=="order")
            .ToDictionary(c=>c.Target.Id,c=>checked(Convert.ToInt32(c.After.Value)));
        var parents=receipt.Changes.Where(c=>c.Target.Field=="parent_id")
            .ToDictionary(c=>c.Target.Id,c=>c.After.Value switch
            {
                null => (long?)null,
                long id when id>0 => id,
                _ => throw new InvalidDataException("Invalid confirmed section parent.")
            });
        return new(Identity,Entries.Select(e=>e with { Order=orders[e.Id],
            ParentId=parents.TryGetValue(e.Id,out var parent)?parent:e.ParentId }));
    }
}

/// <summary>One atomic reorder of the exact full tree, with complete original
/// membership/order proof under the common contract-local structure barrier.
/// Only owned synthetic schema32; no insert, delete or legacy route.</summary>
internal sealed partial class SqlSectionOrderCommand : ISqlWriteAdapter
{
    internal const string FixtureKind="fixture32_section_order";
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    public string Kind=>FixtureKind;
    private readonly SqlSectionOrderOriginal original;
    private readonly SqlWriteScopePlan scope;

    private SqlSectionOrderCommand(string nonce,SqlSectionOrderOriginal original,SqlWriteIntent intent)
    {
        FixtureNonce=nonce; this.original=original; Intent=intent;
        scope=new(original.Identity.IdentityScopes()
            // Rename, position order, system SMR, cell and stage/act writers
            // take at least one of these contract scopes. A future adapter
            // touching this document must respect the same parent fence.
            // Keep every descendant expectation in the immutable intent;
            // it is checked by the complete tree read under that fence.
            .Concat(intent.Expectations.Where(e=>e.Target.Entity!=SqlWriteEntity.System)
                .Select(e=>SqlPlainPositionRead.FieldScope(e.Target,SqlWriteLockMode.Shared))));
        if(scope.Requests.Count+2>SqlWriteScopeLocks.MaxRequests)
            throw new SqlWriteDependencyException("Complete reorder exceeds the transaction scope budget.");
    }

    internal static SqlSectionOrderCommand CreateOwnedSchema32(string nonce,SqlSectionOrderOriginal original,
        Guid operation,Guid session,Guid group,IEnumerable<long> requested)
    {
        ArgumentNullException.ThrowIfNull(original);
        if(!Guid.TryParseExact(nonce,"N",out _) || group==Guid.Empty || !original.Identity.Schema32Fixture)
            throw new InvalidOperationException("Exact owned reorder and group required.");
        var ids=SqlSectionOrderOriginal.RequirePermutation(original.Entries,requested);
        var orders=ids.Select((id,index)=>(id,index)).ToDictionary(x=>x.id,x=>x.index);
        return new(nonce,original,new(operation,session,FixtureKind,
            original.Entries.Select(e=>new SqlWriteChange(new(SqlWriteEntity.System,e.Id,"order"),
                SqlWriteValue.From(e.Order),SqlWriteValue.From(orders[e.Id]))),original.Dependencies(),group,original.ProtocolEpoch));
    }

    internal SqlSectionOrderCommand CreateInverse(Guid owner,SqlWriteExecutionResult result,Guid operation)
    {
        var receipt=SqlWriteReceipt.RequireConfirmed(owner,Intent,result);
        return new(FixtureNonce,original.Advance(receipt),
            SqlWriteUndoStep.FromConfirmed(owner,Intent,result).CreateInverse(operation,FixtureKind));
    }

    // A reparent command has an extra parent_id target besides all native ranks.
    internal bool IsSiblingOrder => Intent.Changes.Count == original.Entries.Count;

    // Display only. Use this inverse's native ranks, not an earlier WPF snapshot.
    internal EstimateDocument? PreviewSiblingOrder(EstimateDocument document, SqlSectionIdentity identity)
    {
        if (original.Identity != identity || !IsSiblingOrder)
            return null; // Reparenting also changes section totals.
        try
        {
            if (!original.SameScope(SqlSectionOrderOriginal.FromDisplayed(identity, document))) return null;
            var desired = Intent.Changes.ToDictionary(c => c.Target.Id, c => (int)c.Desired.Value!);
            var order = SqlSectionOrderOriginal.InDisplayOrder(original.Entries.Select(e =>
                e with { Order = desired[e.Id] })).Select(e => e.Id).ToArray();
            return EstimateMovePreview.TryCreateSectionOrder(document, order);
        }
        catch (SqlWriteDependencyException) { return null; }
    }

    // The common receipt comparison checks actual order values. Also prove
    // unchanged membership, owner and stage-source/parent dependencies in the
    // same readback, without issuing another SQL query or rebuilding a tree.
    internal bool MatchesReadbackScope(SqlSectionOrderOriginal current)
    {
        if(current.Identity!=original.Identity || current.Entries.Count!=original.Entries.Count) return false;
        var parentChange=Intent.Changes.SingleOrDefault(c=>c.Target.Field=="parent_id");
        for(var i=0;i<original.Entries.Count;i++)
        {
            var before=original.Entries[i];
            var after=current.Entries[i];
            var parent=parentChange is not null && parentChange.Target.Id==before.Id
                ? (long?)parentChange.Desired.Value : before.ParentId;
            if(after.Id!=before.Id || after.ParentId!=parent || after.StageSource!=before.StageSource) return false;
        }
        return true;
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if(intent.RequestFingerprint!=Intent.RequestFingerprint) throw new ArgumentException("Exact section order intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,recordBeforeTerminalProof:false);

    internal SqlWriteReceipt ApplyAndRecordOwned(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent) =>
        ApplyCore(conn,tx,intent,recordBeforeTerminalProof:true);

    private SqlWriteReceipt ApplyCore(SqlConnection conn,SqlTransaction tx,SqlWriteIntent intent,
        bool recordBeforeTerminalProof)
    {
        RequireIntent(intent);
        var current=SqlSectionOrderOriginal.Read(conn,tx,original.ContractId,readCollateral:recordBeforeTerminalProof);
        if(!original.SameScope(current)) throw new SqlWriteDependencyException("Section membership, parent or order changed.");
        var receipt=intent.Changes.Any(c=>c.Target.Field=="parent_id") ? ApplyReparent(conn,tx,intent) :
            SqlScopedOrderWrite.Apply(conn,tx,intent,SqlWriteEntity.System,original.ContractId,
                original.ContractId,original.Identity.ObjectId);
        if(recordBeforeTerminalProof) SqlWriteReceiptStore.Record(conn,tx,intent,receipt);
        // No-op commands already proved the complete original and ran no DML.
        // For real writes, prove all native rows including unchanged siblings.
        if(recordBeforeTerminalProof || receipt.Changes.Any(c=>!c.Before.Equals(c.After)))
        {
            var confirmed=SqlSectionOrderOriginal.Read(conn,tx,original.ContractId,readCollateral:recordBeforeTerminalProof);
            if(!original.Advance(receipt).SameScope(confirmed) ||
                recordBeforeTerminalProof && !current.Collateral!.SequenceEqual(confirmed.Collateral!))
                throw new SqlWriteDependencyException("Exact section order readback failed.");
            if(intent.Changes.Any(c=>c.Target.Field=="parent_id") &&
                SqlSectionOrderOriginal.ReadOwnedIdentity(conn,tx,original.ContractId)!=original.Identity)
                throw new SqlWriteDependencyException("Section reparent owner changed after the journal.");
            if(intent.Changes.SingleOrDefault(c=>c.Target.Field=="parent_id") is { } parent)
            {
                RequireNoReparentLinks(conn,tx,parent.Target.Id);
                RequireReparentMembership(conn,tx,parent.Target.Id);
            }
        }
        return receipt;
    }
}
