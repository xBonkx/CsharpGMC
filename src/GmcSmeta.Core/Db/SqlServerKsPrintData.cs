using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Read-only snapshot for a multi-sheet KS-2 / KS-3 Excel package.
/// A single selected legal contract defines the scope; no arbitrary act IDs
/// may be used to read data from other objects.
/// </summary>
public static partial class SqlServerKsPrintData
{
    public sealed record Line(long ActId, string Section, string Name, string Unit,
        string PositionNumber, decimal Quantity, decimal Price, decimal WorkPrice,
        bool OutsideKp, string Basis = "", string WorkCode = "", long SystemId = 0)
    {
        internal LineWitness? Witness { get; init; }
    }

    // Financial display conversion can hide a change to the original FLOAT
    // or a replaced physical line. Retain the identity in the existing row.
    internal readonly record struct LineWitness(long PositionId, long ActLineId,
        long? QuantityBits, long? PriceBits, long? WorkPriceBits, string? Formula);

    public sealed record Section(long Id,long ContractId,string Name);
    public sealed record PrintSection(string Name,IReadOnlyList<Line> Lines,decimal Smr,decimal Transport);

    public sealed record Contractor(long DocumentId, string ContractDate,
        string CompanyName, string LegalName, string SignerPosition, string SignerName);

    public sealed record Package(SqlServerKsContractScope.Scope Scope,
        KsGroupReport Report, SqlServerKsRequisites.Values Requisites,
        IReadOnlyList<Line> Lines, IReadOnlyDictionary<long, Contractor> Contractors)
    {
        public IReadOnlyDictionary<long, KsLegalRequisites.Agreement> LegalAgreements { get; init; } = new Dictionary<long, KsLegalRequisites.Agreement>();
        public IReadOnlyList<Section> Sections {get;init;}=Array.Empty<Section>();
        internal SqlWriteFeedCursor? ReadCursor { get; init; }
        internal IReadOnlySet<string>? ReadKinds { get; init; }

        // External cache uses reference identity, so a record 'with' copy with
        // different Lines/Sections/Scope never inherits the original index.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Package, KsPrintPackageIndex>
            Indexes = new();

        private KsPrintPackageIndex Index => Indexes.GetValue(this, static p => new KsPrintPackageIndex(p));

        public IReadOnlyList<Line> LinesFor(long actId) => Index.LinesFor(actId);

        // Resolve by stable ID, not section caption; include sections with no closed positions.
        public IReadOnlyList<PrintSection> SectionsFor(SqlServerActs.ActInfo act)
        {
            return Index.SectionsFor(act);
        }
    }

    public static Package Read(string connectionString, long contractId, string groupKey, CancellationToken token = default, string? expectedRevision = null)
    {
        using var conn = SqlReadCancellation.Open(connectionString, token);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var before = SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
            if (expectedRevision is not null && (string.IsNullOrWhiteSpace(before) || before != expectedRevision))
                throw new InvalidOperationException("КС изменились. Обновите акт перед выгрузкой.");
            var scope = SqlServerKsContractScope.Read(conn, contractId, token: token);
            var package = ReadGroupCore(conn,contractId,scope,groupKey,token);
            if (!string.IsNullOrWhiteSpace(before) && before == SqlWriteClientAdmission.ReadLegacyRevision(conn, token))
                return package;
        }
        throw new InvalidOperationException("КС изменились во время подготовки экспорта. Повторите выгрузку.");
    }

    public static Package ReadSelected(string connectionString, long contractId, string groupKey,
        IReadOnlyList<long> selectedActIds, string? expectedRevision, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(expectedRevision))
            throw new InvalidOperationException("Обновите список КС перед объединением.");
        using var conn = SqlReadCancellation.Open(connectionString, token);
        var before = SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
        if (before != expectedRevision)
            throw new InvalidOperationException("КС изменились. Обновите список.");
        var scope = SqlServerKsContractScope.Read(conn, contractId, token: token);
        var package=ReadGroupCore(conn,contractId,scope,groupKey,token,selectedActIds:selectedActIds);
        if (before != SqlWriteClientAdmission.ReadLegacyRevision(conn, token))
            throw new InvalidOperationException("КС изменились во время подготовки объединения.");
        return package;
    }

    public static Package ReadSingle(string connectionString, long contractId, long actId, string expectedRevision, CancellationToken token = default)
    {
        using var conn = SqlReadCancellation.Open(connectionString, token);
        var before = SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
        if (string.IsNullOrWhiteSpace(before) || before != expectedRevision)
            throw new InvalidOperationException("КС изменились. Обновите акт перед выгрузкой.");
        var scope = SqlServerKsContractScope.Read(conn, contractId, token: token);
        var package = ReadSingleCore(conn, contractId, actId, scope, token);
        if (before != SqlWriteClientAdmission.ReadLegacyRevision(conn, token))
            throw new InvalidOperationException("КС изменились во время подготовки экспорта. Обновите акт.");
        return package;
    }

    // Resolve membership by act ID after an authoritative read. Individual
    // VOR/PTO callers keep ReadSingle; the combined KS-2/KS-3 export uses this.
    public static Package ReadForAct(string connectionString, long contractId, long actId, string expectedRevision,
        CancellationToken token = default, bool forceGroup = false)
    {
        using var conn = SqlReadCancellation.Open(connectionString, token);
        var before = SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
        if (string.IsNullOrWhiteSpace(before) || before != expectedRevision)
            throw new InvalidOperationException("КС изменились. Обновите акт.");
        var scope = SqlServerKsContractScope.Read(conn, contractId, token: token);
        var package = ReadForActCore(conn, contractId, actId, scope, token, forceGroup);
        if (before != SqlWriteClientAdmission.ReadLegacyRevision(conn, token))
            throw new InvalidOperationException("КС изменились во время подготовки экспорта.");
        return package;
    }

    // Export all local acts; explicit groups include their entire cross-document membership.
    // Read once under the same revision, while keeping the legal scope for cumulative KS-3.
    public static IReadOnlyList<Package> ReadAll(string connectionString, long contractId,
        string expectedRevision, CancellationToken token = default)
    {
        using var conn = SqlReadCancellation.Open(connectionString, token);
        var before = SqlWriteClientAdmission.ReadLegacyRevision(conn, token);
        if (string.IsNullOrWhiteSpace(before) || before != expectedRevision)
            throw new InvalidOperationException("КС изменились. Обновите акт перед выгрузкой.");
        var scope = SqlServerKsContractScope.Read(conn, contractId, token: token);
        var packages = ReadAllCore(conn, contractId, scope, token);
        if (before != SqlWriteClientAdmission.ReadLegacyRevision(conn, token))
            throw new InvalidOperationException("КС изменились во время подготовки экспорта. Обновите акт.");
        return packages;
    }

    private static Package ReadGroupCore(SqlConnection conn,long contractId,
        SqlServerKsContractScope.Scope scope,string groupKey,CancellationToken token,
        SqlTransaction? transaction=null,IReadOnlyList<long>? selectedActIds=null)
    {
        if(selectedActIds is not null)
        {
            var ownership=SqlServerKsContractScope.ReadLegalOwnership(conn,scope,token,transaction);
            if(ownership is not null) KsLegalScopePolicy.RequireOverview(scope,ownership);
            scope=KsSelectedGroupPreview.Create(scope,selectedActIds,groupKey);
        }
        return ReadPackage(conn,contractId,scope,KsGroupReport.Calculate(scope,groupKey),
            groupReport:true,token:token,transaction:transaction);
    }

    // Saved groups and draft previews share exactly the old grouping, legal
    // checks and renderer; the preview never writes group metadata.
    internal static Task<Package> ReadOwnedGroupAsync(string cs,string nonce,SqlWriteFeedCursor displayed,
        long contractId,string groupKey,IReadOnlyList<long>? selectedActIds=null,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(displayed);
        var selected=selectedActIds?.ToArray();
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            var scope=SqlServerKsContractScope.Read(conn,contractId,32,ct,tx);
            var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct);
            return ReadGroupCore(conn,contractId,scope,groupKey,ct,tx,selected) with { ReadCursor = cursor, ReadKinds = kinds };
        },token);
    }

    private static Package ReadSingleCore(SqlConnection conn,long contractId,long actId,
        SqlServerKsContractScope.Scope scope,CancellationToken token,SqlTransaction? transaction=null)
    {
        return ReadPackage(conn,contractId,scope,KsGroupReport.CalculateSingle(scope,actId),
            token:token,transaction:transaction);
    }

    private static Package ReadForActCore(SqlConnection conn,long contractId,long actId,
        SqlServerKsContractScope.Scope scope,CancellationToken token,bool forceGroup=false,SqlTransaction? transaction=null)
    {
        var act = scope.Acts.SingleOrDefault(a => a.Id == actId && a.ContractId == contractId)
            ?? throw new InvalidOperationException("Акт не принадлежит выбранному документу.");
        var grouped = forceGroup || act.ExplicitKs3Group is not null;
        var report = grouped ? KsGroupReport.Calculate(scope, KsWorkspaceProjection.GroupKey(act))
            : KsGroupReport.CalculateSingle(scope, actId);
        return ReadPackage(conn, contractId, scope, report, groupReport: grouped, token: token,transaction:transaction);
    }

    // One fresh coherent print snapshot, not an equality check against the
    // global change watermark. Other contracts may commit independently.
    // The displayed act identity/date are required to keep the chosen file
    // name and target meaningful; all export amounts come from this snapshot.
    internal delegate void EditorExportReadCheck(SqlConnection conn, SqlTransaction tx,
        SqlWriteFeedCursor cursor, IReadOnlySet<string> kinds, CancellationToken token);

    internal enum EditorExport { Customer, Vor, All }

    internal static Task<Package> ReadOwnedActAsync(string cs,string nonce,SqlWriteFeedCursor displayed,
        long contractId,long actId,string number,DateTime date,bool single,CancellationToken token=default,bool forceGroup=false,
        string? expectedGroup=null, EditorExportReadCheck? requiredEditorDisplay=null) =>
        ReadOwnedAsync(cs,nonce,displayed,contractId,actId,number,date,(conn,tx,scope,cursor,kinds,ct)=>
            (single ? ReadSingleCore(conn,contractId,actId,scope,ct,tx) :
                ReadForActCore(conn,contractId,actId,scope,ct,forceGroup,tx)) with { ReadCursor = cursor, ReadKinds = kinds },token,expectedGroup,requiredEditorDisplay);

    internal static Task<IReadOnlyList<Package>> ReadOwnedAllAsync(string cs,string nonce,SqlWriteFeedCursor displayed,
        long contractId,long actId,string number,DateTime date,CancellationToken token=default,
        EditorExportReadCheck? requiredEditorDisplay=null) =>
        ReadOwnedAsync(cs,nonce,displayed,contractId,actId,number,date,
            (conn,tx,scope,cursor,kinds,ct)=>ReadAllCore(conn,contractId,scope,ct,tx,cursor,kinds),token,requiredEditorDisplay:requiredEditorDisplay);

    private static Task<T> ReadOwnedAsync<T>(string cs,string nonce,SqlWriteFeedCursor displayed,
        long contractId,long actId,string number,DateTime date,
        Func<SqlConnection,SqlTransaction,SqlServerKsContractScope.Scope,SqlWriteFeedCursor,IReadOnlySet<string>,CancellationToken,T> read,
        CancellationToken token,string? expectedGroup=null,EditorExportReadCheck? requiredEditorDisplay=null)
    {
        ArgumentNullException.ThrowIfNull(displayed);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed,out var minimum);
            if(requiredEditorDisplay is not null && SqlFeedSnapshot.CannotRetainHistory(cursor,displayed,minimum))
                throw new SqlWriteDependencyException("Отображённый снимок КС устарел. Обновите редактор перед экспортом.");
            var scope=SqlServerKsContractScope.Read(conn,contractId,32,ct,tx);
            var act=scope.Acts.SingleOrDefault(a=>a.Id==actId && a.ContractId==contractId);
            if(act is null || act.Number!=number || act.Date!=date)
                throw new InvalidOperationException("Акт изменился. Обновите КС перед выгрузкой.");
            if(expectedGroup is not null &&
                !string.Equals(KsWorkspaceProjection.GroupKey(act),expectedGroup,StringComparison.Ordinal))
                throw new InvalidOperationException("КС-2 перенесена в другую КС-3. Обновите список актов.");
            var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct);
            requiredEditorDisplay?.Invoke(conn,tx,cursor,kinds,ct);
            return read(conn,tx,scope,cursor,kinds,ct);
        },token);
    }

    internal static Task<SqlWriteFeedCursor> ProveOwnedEditorExportAsync(string cs, string nonce,
        long contractId, long actId, string number, DateTime date, EditorExport route,
        IReadOnlyList<Package> rendered, SqlWriteFeedCursor? renderedCursor,
        IReadOnlySet<string>? renderedKinds, CancellationToken token)
    {
        if (!Enum.IsDefined(route) || rendered.Count == 0 || route != EditorExport.All && rendered.Count != 1 ||
            rendered.Any(p => p.Scope.SelectedDocumentId != contractId))
            throw new SqlWriteDependencyException("Экспорт КС не относится к открытому документу.");
        return SqlKpExportProjection.VerifyAsync<IReadOnlyList<Package>>(cs, nonce, renderedCursor, renderedKinds,
            (conn, tx, ct) =>
            {
                var scope = SqlServerKsContractScope.Read(conn, contractId, 32, ct, tx);
                var act = scope.Acts.SingleOrDefault(a => a.Id == actId && a.ContractId == contractId);
                if (act is null || act.Number != number || act.Date != date)
                    throw new SqlWriteDependencyException("Акт изменился. Обновите КС перед выгрузкой.");
                return route switch
                {
                    EditorExport.Customer => [ReadForActCore(conn, contractId, actId, scope, ct, transaction: tx)],
                    EditorExport.Vor => [ReadSingleCore(conn, contractId, actId, scope, ct, tx)],
                    EditorExport.All => ReadAllCore(conn, contractId, scope, ct, tx),
                    _ => throw new ArgumentOutOfRangeException(nameof(route))
                };
            }, fresh => SameEditorExport(rendered, fresh, token), token);
    }

    internal static bool SameEditorExport(IReadOnlyList<Package> rendered, IReadOnlyList<Package> fresh,
        CancellationToken token)
    {
        if (rendered.Count != fresh.Count) return false;
        for (var i = 0; i < rendered.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!SameGroupExport(rendered[i], fresh[i])) return false;
        }
        return true;
    }

    internal static bool SameEditorSheet(SqlServerActs.ActSheetData expected, SqlServerActs.ActSheetData fresh) =>
        expected.Form == fresh.Form && expected.NumManual == fresh.NumManual &&
        expected.Systems.SequenceEqual(fresh.Systems) && expected.Positions.SequenceEqual(fresh.Positions) &&
        SamePrintMap(expected.RefNumbers, fresh.RefNumbers) && SamePrintMap(expected.RefDisplay, fresh.RefDisplay);

    // Only the read-only KS-3 modal supplies this frozen launch target.
    // Saved, selected/ad hoc, and opened-from-member reports retain their
    // existing builders and legal/financial admission.
    internal static Task<SqlWriteFeedCursor> ProveOwnedGroupExportAsync(string cs, string nonce,
        long contractId, string groupKey, IReadOnlyList<long>? selected, long? memberId,
        Package rendered, CancellationToken token)
    {
        if (rendered.Scope.SelectedDocumentId != contractId || selected is not null && memberId is not null)
            throw new SqlWriteDependencyException("Изменился исходный документ отчёта КС.");
        var member = memberId is long id ? rendered.Scope.Acts.SingleOrDefault(a => a.Id == id && a.ContractId == contractId)
            ?? throw new SqlWriteDependencyException("Исходный акт отчёта КС недоступен.") : null;
        return SqlKpExportProjection.VerifyAsync(cs, nonce, rendered.ReadCursor, rendered.ReadKinds,
            (conn, tx, ct) =>
            {
                var scope = SqlServerKsContractScope.Read(conn, contractId, 32, ct, tx);
                if (member is null)
                    return ReadGroupCore(conn, contractId, scope, groupKey, ct, tx, selected);
                var actual = scope.Acts.SingleOrDefault(a => a.Id == member.Id && a.ContractId == contractId);
                if (actual is null || actual.Number != member.Number || actual.Date != member.Date ||
                    !string.Equals(KsWorkspaceProjection.GroupKey(actual), groupKey, StringComparison.Ordinal))
                    throw new SqlWriteDependencyException("Исходный акт изменился или перенесён. Откройте отчёт заново.");
                return ReadForActCore(conn, contractId, actual.Id, scope, ct, forceGroup: true, transaction: tx);
            }, fresh => SameGroupExport(rendered, fresh), token);
    }

    internal static bool SameGroupExport(Package rendered, Package fresh) =>
        rendered.Scope.Revision == fresh.Scope.Revision && rendered.Scope.Storage == fresh.Scope.Storage &&
        SqlServerKsContractScope.MatchesGroupWrite(rendered.Scope, fresh.Scope) &&
        rendered.Report.Acts.SequenceEqual(fresh.Report.Acts) &&
        rendered.Report.Previous.SequenceEqual(fresh.Report.Previous) &&
        rendered.Report == fresh.Report with { Acts = rendered.Report.Acts, Previous = rendered.Report.Previous } &&
        rendered.Requisites == fresh.Requisites &&
        rendered.Lines.SequenceEqual(fresh.Lines) && rendered.Sections.SequenceEqual(fresh.Sections) &&
        SamePrintMap(rendered.Contractors, fresh.Contractors) &&
        SamePrintMap(rendered.LegalAgreements, fresh.LegalAgreements);

    private static bool SamePrintMap<T>(IReadOnlyDictionary<long, T> rendered, IReadOnlyDictionary<long, T> fresh) =>
        rendered.Count == fresh.Count && rendered.All(pair => fresh.TryGetValue(pair.Key, out var value) &&
            EqualityComparer<T>.Default.Equals(pair.Value, value));

    private static IReadOnlyList<Package> ReadAllCore(SqlConnection conn,long contractId,
        SqlServerKsContractScope.Scope scope,CancellationToken token,SqlTransaction? transaction=null,
        SqlWriteFeedCursor? readCursor=null,IReadOnlySet<string>? readKinds=null)
    {
        var local = scope.Acts.Where(a => a.ContractId == contractId)
            .OrderBy(a => a.Date).ThenBy(a => a.Id).ToArray();
        if (local.Length == 0 || local.Length > 500)
            throw new InvalidOperationException("Неверное число актов для экспорта.");
        var prepared = new KsGroupReport.Prepared(scope);
        var explicitKeys = local.Where(a => a.ExplicitKs3Group is not null)
            .Select(a => a.ExplicitKs3Group!).ToHashSet(StringComparer.Ordinal);
        var exportActs = scope.Acts.Where(a => a.ContractId == contractId ||
            (a.ExplicitKs3Group is { } key && explicitKeys.Contains(key))).ToArray();
        var firstReport = local[0].ExplicitKs3Group is { } firstKey
            ? prepared.Group(firstKey) : prepared.Single(local[0].Id);
        var snapshot = ReadPackage(conn, contractId, scope, firstReport, exportActs,
            groupReport: firstReport.Acts.Count > 1, token: token,transaction:transaction);
        var document = scope.Documents.Single(d => d.Id == contractId);
        var objectName = snapshot.Requisites.ObjectName.Trim().ToLowerInvariant();
        var grouped = document.Form.Trim().Equals("r4", StringComparison.OrdinalIgnoreCase) &&
            objectName is ("р4" or "p4" or "r4");
        var legacy = local.Where(a => a.ExplicitKs3Group is null).ToArray();
        var reports = (grouped
            ? legacy.GroupBy(KsWorkspaceProjection.GroupKey)
                .Select(g => prepared.Group(g.Key, selectedDocumentOnly: true))
            : legacy.Select(a => prepared.Single(a.Id)))
            .Concat(explicitKeys.Select(key => prepared.Group(key)))
            .OrderBy(r => r.Date).ThenBy(r => r.Acts.Min(a => a.Id)).ToArray();
        // The first package's guard is not sufficient for later reports in a
        // batch: their previous groups and opening-balance usage can differ.
        if (snapshot.LegalAgreements.Count != 0)
            foreach (var report in reports)
                KsLegalRequisites.RequirePrintAgreement(scope, report, snapshot.LegalAgreements, grouped || report.Acts.Count > 1);
        token.ThrowIfCancellationRequested();
        return ScopeReports(readCursor is null ? snapshot : snapshot with { ReadCursor = readCursor, ReadKinds = readKinds }, reports, token);
    }

    /// <summary>
    /// Partition an already read export snapshot by report membership in one
    /// pass. Preserve the original line order and full legal/report context.
    /// No SQL reads, monetary calculations, or changes to the input package.
    /// </summary>
    public static IReadOnlyList<Package> ScopeReports(Package snapshot,
        IEnumerable<KsGroupReport> reports, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var ordered = reports.ToArray();
        var reportIndexesByAct = ordered.SelectMany((report, index) =>
            report.Acts.Select(act => act.Id).Distinct().Select(id => (Id: id, Index: index)))
            .ToLookup(x => x.Id, x => x.Index);
        var lines = ordered.Select(_ => new List<Line>()).ToArray();
        foreach (var line in snapshot.Lines)
        {
            token.ThrowIfCancellationRequested();
            foreach (var index in reportIndexesByAct[line.ActId]) lines[index].Add(line);
        }
        token.ThrowIfCancellationRequested();
        return ordered.Select((report, index) =>
            snapshot with { Report = report, Lines = lines[index].AsReadOnly() }).ToArray();
    }

    private static Package ReadPackage(SqlConnection conn, long contractId,
        SqlServerKsContractScope.Scope scope, KsGroupReport report,
        IReadOnlyList<SqlServerActs.ActInfo>? readActs = null, bool groupReport = false, CancellationToken token = default,
        SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        var requisites = SqlServerKsRequisites.Read(conn, contractId, token, transaction);
        if (requisites.ObjectId != scope.Documents[0].ObjectId)
            throw new InvalidOperationException("Реквизиты не относятся к объекту выбранной КС-3.");
        var selectedActs = readActs ?? report.Acts;
        if (selectedActs.Count == 0 || selectedActs.Count > 500)
            throw new InvalidOperationException("Неверное число актов для экспорта.");

        var contractors = ReadContractors(conn, scope.Documents, token, transaction);

        var scopeIds = scope.Documents.Select(d => d.Id).ToHashSet();
        var docIds = selectedActs.Select(a => a.ContractId).Distinct().ToArray();
        if (docIds.Any(id => !scopeIds.Contains(id)))
            throw new InvalidOperationException("Акты не относятся к выбранному договору.");
        var ids = selectedActs.Select(a => a.Id).ToList();
        var (lines, sections) = ReadPrintRows(conn, ids, docIds, true, token, transaction);
        var legalSources = new Dictionary<long, KsLegalRequisites.Agreement>();
        if (SqlServerAgreements.Enabled(conn, transaction, token))
        {
            var objectId = scope.Documents[0].ObjectId;
            var cards = SqlServerAgreements.ReadEnabled(conn, objectId, transaction, token).ToDictionary(c => c.Id);
            var companies = SqlServerAgreements.CompaniesForLegalCards(conn, transaction, cards.Values, token)
                .ToDictionary(c => c.Id);
            // Keep the full object's legal map for the completeness guard.
            // Report rows and money still use the original scope.
            using (var mapping = new SqlCommand("SELECT id,agreement_id FROM dbo.contracts WHERE object_id=@object AND kind IN (N'main',N'dop') AND agreement_id IS NOT NULL", conn, transaction))
            {
                mapping.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
                using var registration = SqlReadCancellation.Register(mapping, token);
                using var reader = SqlReadCancellation.ExecuteReader(mapping, token);
                while (reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    var id = Convert.ToInt64(reader.GetValue(0));
                    // Missing/archived cards are rejected by the guard only when relevant to this report.
                    if (!cards.TryGetValue(Convert.ToInt64(reader.GetValue(1)), out var legal)) continue;
                    legalSources[id] = KsLegalRequisites.FromLegalCard(id, legal, companies);
                }
            }
            var legalId = KsLegalRequisites.RequirePrintAgreement(scope, report, legalSources, groupReport);
            requisites = cards[legalId].Print with { SitePart = requisites.SitePart };
        }
        token.ThrowIfCancellationRequested();
        return new Package(scope,report,requisites,lines,contractors)
            {Sections=sections, LegalAgreements=legalSources};
    }
    // The report-to-editor admission rereads just the selected act's print
    // rows. Use the same projection, ordering and conversions as the report,
    // without rereading legal cards, contractors or unrelated act sections.
    internal static void RequireLinkedReportLines(SqlConnection conn, SqlTransaction tx,
        long contractId, long actId, IReadOnlyList<Line> expected, CancellationToken token)
    {
        if (tx.IsolationLevel != IsolationLevel.Snapshot || contractId <= 0 || actId <= 0)
            throw new SqlWriteDependencyException("Недоступен точный снимок строк КС-2.");
        var (actual, _) = ReadPrintRows(conn, new[] { actId }, new[] { contractId }, false, token, tx);
        if (!SameLinkedReportLines(actId, expected, actual))
            throw new SqlWriteDependencyException("Строки КС-2 изменились после открытия КС-3. Откройте КС-3 заново.");
    }

    internal static bool SameLinkedReportLines(long actId, IReadOnlyList<Line> expected,
        IReadOnlyList<Line> actual)
    {
        if (actId <= 0 || expected.Count != actual.Count) return false;
        for (var i = 0; i < expected.Count; i++)
            if (expected[i].ActId != actId ||
                expected[i].Witness is not { PositionId: > 0, ActLineId: > 0 } ||
                expected[i] != actual[i])
                return false;
        return true;
    }

    // The print query can still return a line for a position that has become a
    // component; ActSheet only displays root positions. Prove the same closed
    // rows in the actual editor projection, skipping unclosed estimate rows.
    // Numbering and section captions intentionally belong to each view.
    internal static bool SameLinkedReportSheet(IReadOnlyList<Line> expected,
        IReadOnlyList<SqlServerActs.ActSheetRow> positions, CancellationToken token)
    {
        var remaining = new Dictionary<long, Line>(expected.Count);
        foreach (var line in expected)
        {
            token.ThrowIfCancellationRequested();
            if (line.Witness is not { PositionId: > 0, ActLineId: > 0 } witness ||
                !remaining.TryAdd(witness.PositionId, line))
                return false;
        }
        foreach (var row in positions)
        {
            token.ThrowIfCancellationRequested();
            if (row.LineId is not long id) continue;
            if (!remaining.Remove(row.PositionId, out var line) || line.Witness!.Value.ActLineId != id ||
                line.SystemId != row.SystemId || line.OutsideKp != row.OutOfKp ||
                line.Quantity != row.LineQty || line.Price != row.LinePrice || line.WorkPrice != row.LineWorkPrice)
                return false;
        }
        return remaining.Count == 0;
    }

    private static (IReadOnlyList<Line> Lines, IReadOnlyList<Section> Sections) ReadPrintRows(
        SqlConnection conn, IReadOnlyList<long> ids, long[] docIds, bool readSections,
        CancellationToken token, SqlTransaction? transaction)
    {
        var parameters = ids.Select((id, i) => "@act" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        var lines = new List<Line>();
        var sections = new List<Section>();
        var docParameters = string.Join(",", docIds.Select((_, i) => "@doc" + i));
        var sectionQuery = "SELECT id,contract_id,name FROM dbo.systems WHERE contract_id IN (" +
            docParameters + ") ORDER BY contract_id,[order],id";
        var lineQuery =
            "SELECT al.act_id,sy.name,p.name,p.unit,p.num,al.qty,al.price,al.work_price,p.out_of_kp,p.basis,p.extra_json,sy.id,p.id,al.id,al.qty_formula " +
            "FROM dbo.act_lines al " +
            "JOIN dbo.acts a ON a.id=al.act_id " +
            "JOIN dbo.positions p ON p.id=al.position_id " +
            "JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE al.act_id IN (" + string.Join(",",parameters) + ") " +
            "AND sy.contract_id=a.contract_id AND a.contract_id IN (" +
            docParameters + ") " +
            "ORDER BY a.id,sy.[order],sy.id,p.[order],p.id,al.id";
        // Same rows, scope and ordering; one fewer command on the owned
        // read-only Snapshot path. Legacy retains separate executions.
        var batched = readSections && transaction?.IsolationLevel == IsolationLevel.Snapshot;
        using (var command = new SqlCommand(batched ? lineQuery + "; " + sectionQuery : lineQuery,
            conn, transaction))
        {
            for (var i=0;i<ids.Count;i++)
                command.Parameters.Add(parameters[i], SqlDbType.BigInt).Value = ids[i];
            for (var i=0;i<docIds.Length;i++)
                command.Parameters.Add("@doc"+i,SqlDbType.BigInt).Value = docIds[i];
            using var registration = SqlReadCancellation.Register(command, token);
            using var r = SqlReadCancellation.ExecuteReader(command, token);
            string S(int i) => r.IsDBNull(i) ? "" :
                Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            double? Native(int i) => r.IsDBNull(i) ? null :
                Convert.ToDouble(r.GetValue(i),CultureInfo.InvariantCulture);
            static long? Bits(double? value) => value.HasValue
                ? BitConverter.DoubleToInt64Bits(value.Value) : null;
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();
                var basis=S(9);
                var workCode=basis;
                if(string.IsNullOrWhiteSpace(workCode))
                {
                    var extra = S(10);
                    if (!string.IsNullOrWhiteSpace(extra))
                    {
                        try
                        {
                            using var json=JsonDocument.Parse(extra);
                            if(json.RootElement.ValueKind==JsonValueKind.Object &&
                               json.RootElement.TryGetProperty("B",out var code) &&
                               code.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                                workCode=code.ToString();
                        }
                        catch(JsonException) { /* The original basis remains usable. */ }
                    }
                }
                var qty=Native(5);
                var price=Native(6);
                var work=Native(7);
                lines.Add(new Line(
                    Convert.ToInt64(r.GetValue(0),CultureInfo.InvariantCulture),
                    S(1),S(2),S(3),S(4),Money.FromDouble(qty.GetValueOrDefault()),
                    Money.FromDouble(price.GetValueOrDefault()),Money.FromDouble(work.GetValueOrDefault()),
                    !r.IsDBNull(8) && Convert.ToBoolean(r.GetValue(8),CultureInfo.InvariantCulture),
                    basis,workCode,Convert.ToInt64(r.GetValue(11),CultureInfo.InvariantCulture))
                {
                    Witness = new LineWitness(SqlInteger.ReadInt64(r,12),SqlInteger.ReadInt64(r,13),
                        Bits(qty),Bits(price),Bits(work),r.IsDBNull(14) ? null : S(14))
                });
            }
            token.ThrowIfCancellationRequested();
            if (batched)
            {
                var hasSections = r.NextResult();
                token.ThrowIfCancellationRequested();
                if (!hasSections)
                    throw new InvalidDataException("Не получены разделы КС.");
                ReadSections(r);
                var hasMore = r.NextResult();
                token.ThrowIfCancellationRequested();
                if (hasMore)
                    throw new InvalidDataException("Получен лишний набор разделов КС.");
            }
        }

        if (readSections && !batched)
        {
            using var cmd = new SqlCommand(sectionQuery, conn, transaction);
            for (var i = 0; i < docIds.Length; i++)
                cmd.Parameters.Add("@doc" + i, SqlDbType.BigInt).Value = docIds[i];
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            ReadSections(reader);
        }

        void ReadSections(DbDataReader reader)
        {
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                sections.Add(new(Convert.ToInt64(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)),
                    reader.IsDBNull(2) ? "" : reader.GetString(2)));
            }
            token.ThrowIfCancellationRequested();
        }
        return (lines.AsReadOnly(), sections.AsReadOnly());
    }

}
