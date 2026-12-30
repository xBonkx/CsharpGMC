using System.Data.Common;
using System.Threading;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Domain;

/// <summary>Объект (стройка) для списка.</summary>
public sealed record ObjectRow(int Id, string Name, string Customer, string Address, bool Archived, string ArchivedOn)
{
    public string DisplayName => Archived ? Name + "   (архив)" : Name;
    public string CreatedAt { get; init; } = "";
    public string Folder { get; init; } = "";
    public NavigationMode EmptyMode { get; init; } = NavigationMode.Kp;
    // Visibility only, never permission to edit or assume an agreement ID.
    internal bool HasActiveLegalCard { get; init; }
    internal bool EmptyModeOriginalKnown { get; init; }
    internal string? EmptyModeOriginal { get; init; }
}

/// <summary>Explicit schema-32 link; null on DocRow means a legacy schema, not an unlinked card.</summary>
public sealed record DocumentLegalIdentity(long? AgreementId, bool ActiveCard,
    string Number, string Date, long? CompanyId, string AnnexNumber);

/// <summary>Документ объекта для списка — с итогами.</summary>
public sealed record DocRow(
    int Id,
    int ObjectId,
    string Kind,
    string KindTitle,
    string Title,
    string Name,
    string Number,
    string Date,
    bool Locked,
    decimal Materials,
    decimal Smr,
    decimal Total,
    int Positions)
{
    public string KpArchivedOn { get; init; } = "";
    public bool IsKpArchived => Kind == "kp" && KpArchivedOn.Length > 0;
    public int? StageOf { get; init; }
    public int StageNo { get; init; }
    public bool StageRest { get; init; }
    public string KpPhase { get; init; } = "";
    public bool IsStage => StageOf is not null;
    public int? BaseContractId { get; init; }
    public long? CompanyId { get; init; }
    public DocumentLegalIdentity? LegalIdentity { get; init; }
    public int Order { get; init; }
    public string NavigationName => Navigation.DocumentName(this);
    public string NavigationDate => Navigation.ShortDate(Date, DateTime.Today.Year);
    public string PhaseNumber => Kind == "kp" && !IsStage ? Navigation.Phase(KpPhase).Number : "";
    public string PhaseColor => Navigation.Phase(KpPhase).Color;
    public string NavigationTip => Title + AgreementPresentation.LegalContextSuffix(this) + (Kind == "kp" && !IsStage
        ? "\nПодготовка КП: " + Navigation.Phase(KpPhase).Title : "") + $"\nИТОГО: {Total:N2} ₽";
}

public sealed record ObjectDocumentCard(DocRow Document, EstimateCardData Estimate, string BaseTitle, string TagName)
{
    public ObjectDocumentCard(DocRow document, EstimateDocument estimate, string baseTitle, string tagName)
        : this(document, EstimateCardData.FromEstimate(estimate), baseTitle, tagName) { }

    public int Id => Document.Id;
    public string KindTitle => Document.KindTitle;
    public string Title => Document.Title;
    public string DisplayKind => Document.Kind == "main" ? "Приложение" : KindTitle;
    public string DisplayTitle => Document.Kind == "main"
        ? (ShortAgreementTitle ? AgreementPresentation.AnnexTitle(Document) : AgreementPresentation.FullAnnexTitle(Document))
        : Title + (Document.Kind == "dop" ? AgreementPresentation.LegalContextSuffix(Document) : "");
    public bool ShortAgreementTitle { get; init; }
    // BaseTitle retains the original parity value; only the UI caption uses the new projection.
    public string? BaseDisplayTitle { get; init; }
    public string BaseCaption => string.IsNullOrWhiteSpace(BaseDisplayTitle ?? BaseTitle)
        ? "" : BasePrefix + (BaseDisplayTitle ?? BaseTitle);
    public string BasePrefix { get; init; } = "к документу: ";
    public string Meta => $"{Estimate.Systems} сист. · {Estimate.Positions} поз." +
        (Estimate.Company.Length > 0 ? " · " + Estimate.Company : "");
    public decimal Total => Estimate.Totals.Total;
    public string SplitText => Estimate.VatTop
        ? $"без НДС {Money.Format(Estimate.Totals.Net)} · НДС {Estimate.VatRate:0.##}% {Money.Format(Estimate.Totals.Vat)}"
        : $"материалы {Money.Format(Estimate.Statistics.Materials)} · СМР {Money.Format(Estimate.Statistics.Smr)}";
    public bool IsProposal => Document.Kind == "kp";
    public ContractFinance Finance { get; init; } = new();
    public ContractProgress Progress => new(Total, Finance.Signed, Finance.Pending);
    public bool ShowProgress => !IsProposal && Total != 0;
}

public sealed record ObjectDocuments(IReadOnlyList<ObjectDocumentCard> Cards,
    decimal Total, decimal Materials, decimal Smr, decimal VatTop)
{
    public ContractFinance Finance { get; init; } = new();
    public string? AgreementHeading { get; init; }
    public bool ShowProgress { get; init; }
    public ContractProgress Progress => new(Total, Finance.Signed, Finance.Pending);
    public string EarnedText => Finance.Earned(Smr) is decimal value ? Money.Format(value) : "нет данных";
    public string EarnedCaption => "Заработано" + (Finance.Notes(Smr).Length > 0 ? "  ⚠" : "");
    public string EarnedNotes => Finance.Notes(Smr);
}

/// <summary>Чтение того, что нужно для первого экрана: объекты и их документы.</summary>
public static class Workspace
{
    private static readonly Dictionary<string, string> KindTitles = new(StringComparer.Ordinal)
    {
        ["kp"] = "КП",
        ["main"] = "Договор",
        ["dop"] = "Допсоглашение",
    };

    public static List<ObjectRow> Objects(DbConnection conn) => ReadObjects(conn, null);

    private static string ObjectQuery(int? objectId, bool sqlServer = false, bool nativeEmptyMode = false,
        bool legalOwner = false)
    {
        const string key="N'gmc_empty_object_mode:' + CONVERT(nvarchar(32),objects.id)";
        return "SELECT id, name, customer, address, archived, archived_on, created_at, folder" +
            (nativeEmptyMode ? ",CONVERT(nvarchar(32),em.mode_value),"+
                "CONVERT(bit,CASE WHEN em.mode_key IS NULL OR (CONVERT(varbinary(128),em.mode_key)=CONVERT(varbinary(128),"+key+") "+
                "AND DATALENGTH(em.mode_key)=DATALENGTH("+key+") AND DATALENGTH(em.mode_value)<=2000000) THEN 1 ELSE 0 END),"+
                "CASE WHEN DATALENGTH(em.mode_value)<=2000000 THEN em.mode_value END" :
                sqlServer ? ",(SELECT CONVERT(nvarchar(32),m.[value]) FROM dbo.meta m WHERE m.[key]="+key+")" : "") +
            // Only the already-admitted native scoped legal schema projects this bit.
            // One EXISTS in the existing object batch, no card/member materialization.
            (sqlServer && nativeEmptyMode && legalOwner ?
                ",CONVERT(bit,CASE WHEN objects.archived=0 AND EXISTS(SELECT 1 FROM dbo.agreements a WHERE a.object_id=objects.id AND a.archived=0) THEN 1 ELSE 0 END)" : "") +
            " FROM objects " + (nativeEmptyMode ?
                "OUTER APPLY (SELECT m.[key] AS mode_key,m.[value] AS mode_value FROM dbo.meta m WHERE m.[key]="+key+") em " : "") +
            (objectId.HasValue ? "WHERE id=@object " : "") + "ORDER BY archived, name";
    }

    private static List<ObjectRow> ReadObjects(DbConnection conn, int? objectId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = ObjectQuery(objectId, conn is Microsoft.Data.SqlClient.SqlConnection);
        if (objectId is int id) AddObjectParameter(cmd, id);
        using var r = cmd.ExecuteReader();
        return ReadObjectRows(r);
    }

    private static List<ObjectRow> ReadObjectRows(DbDataReader r, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var list = new List<ObjectRow>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            list.Add(new ObjectRow(
                SqlInteger.ReadInt32(r, 0),
                Str(r, 1),
                Str(r, 2),
                Str(r, 3),
                !r.IsDBNull(4) && Convert.ToBoolean(r.GetValue(4)),
                Str(r, 5)) { CreatedAt = Str(r, 6), Folder = Str(r, 7),
                    EmptyMode = r.FieldCount > 8 && Str(r, 8) == "contracts" ? NavigationMode.Contracts : NavigationMode.Kp,
                    EmptyModeOriginalKnown = r.FieldCount > 10 && r.GetBoolean(9),
                    EmptyModeOriginal = r.FieldCount > 10 && r.GetBoolean(9) && !r.IsDBNull(10) ? r.GetString(10) : null,
                    HasActiveLegalCard = r.FieldCount > 11 && r.GetBoolean(11) });
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    public static List<DocRow> Documents(DbConnection conn) => ReadDocuments(conn, null, true);

    public static List<DocRow> ReadAllDocumentMetadata(DbConnection conn) => ReadDocuments(conn, null, false);

    public static List<DocRow> ReadObjectDocumentMetadata(DbConnection conn, int objectId) =>
        ReadDocuments(conn, objectId, false);

    internal static List<DocRow> ReadObjectDocumentMetadata(Microsoft.Data.SqlClient.SqlConnection conn, int objectId,
        Microsoft.Data.SqlClient.SqlTransaction? tx, CancellationToken token) =>
        ReadDocuments(conn, objectId, false, tx, token);

    /// <summary>Single print header, without unrelated contract totals.</summary>
    public static DocRow? ReadDocumentMetadata(DbConnection conn, int contractId, CancellationToken token = default,
        Microsoft.Data.SqlClient.SqlTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        AppendDocumentMetadataQuery(cmd, conn, contractId, transaction, token);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadSingleDocumentMetadata(reader, token);
    }

    // Same exact legal/header projection whether stand-alone or the last result of an estimate batch.
    internal static void AppendDocumentMetadataQuery(DbCommand cmd, DbConnection conn, int contractId,
        Microsoft.Data.SqlClient.SqlTransaction? transaction, CancellationToken token)
    {
        var legal = transaction is null ? LegalMetadataEnabled(conn, token) :
            SqlServerAgreements.Enabled((Microsoft.Data.SqlClient.SqlConnection)conn, transaction, token);
        cmd.CommandText += (cmd.CommandText.Length == 0 ? "" : ";") + DocumentQuery(null, contractId, legal, conn is Microsoft.Data.SqlClient.SqlConnection);
        var parameter = cmd.CreateParameter();
        parameter.ParameterName = "@contract";
        parameter.DbType = System.Data.DbType.Int32;
        parameter.Value = contractId;
        cmd.Parameters.Add(parameter);
    }

    internal static DocRow? ReadSingleDocumentMetadata(DbDataReader reader, CancellationToken token) =>
        ReadDocumentRows(reader, null, token).SingleOrDefault();

    private static bool LegalMetadataEnabled(DbConnection conn, CancellationToken token = default) =>
        conn is Microsoft.Data.SqlClient.SqlConnection sql && SqlServerAgreements.Enabled(sql, token: token);

    private static string DocumentQuery(int? objectId, int? contractId = null, bool legal = false, bool sqlServer = false,
        bool includeFull = false)
    {
        // Selected stage and its exact expected root of the same object. No other
        // document is needed, and both rows use the same legal metadata branch.
        var sqlScope = contractId.HasValue
            ? includeFull ? "WHERE c.object_id=@object AND c.id IN (@contract,@full) " : "WHERE c.id=@contract "
            : objectId.HasValue ? "WHERE c.object_id=@object " : "";
        var archive = sqlServer ? ",(SELECT CONVERT(nvarchar(32),m.[value]) FROM dbo.meta m WHERE m.[key]=" +
            "N'gmc_kp_archived:' + CONVERT(nvarchar(32),c.id))" : "";
        if (legal)
            return "SELECT c.id,c.object_id,c.kind,c.number,c.[date],c.name,c.locked,c.stage_of,c.stage_no,c.stage_rest,c.kp_phase,c.base_contract_id,c.[order],c.company_id," +
                "c.agreement_id,a.id,a.number,a.agreement_date,a.company_id,c.annex_number" + archive + " " +
                "FROM dbo.contracts c LEFT JOIN dbo.agreements a ON a.id=c.agreement_id AND a.object_id=c.object_id AND a.archived=0 " +
                sqlScope + "ORDER BY c.object_id,c.[order],c.id";
        if (sqlServer)
            return "SELECT c.id,c.object_id,c.kind,c.number,c.[date],c.name,c.locked,c.stage_of,c.stage_no,c.stage_rest,c.kp_phase,c.base_contract_id,c.[order],c.company_id" + archive +
                " FROM dbo.contracts c " + sqlScope + "ORDER BY c.object_id,c.[order],c.id";
        return "SELECT id, object_id, kind, number, [date], name, locked, stage_of, stage_no, stage_rest, kp_phase, base_contract_id, \"order\", company_id FROM contracts " +
            (contractId.HasValue ? "WHERE id=@contract " : objectId.HasValue ? "WHERE object_id=@object " : "") +
            "ORDER BY object_id, \"order\", id";
    }

    private static List<DocRow> ReadDocuments(DbConnection conn, int? objectId, bool includeTotals,
        Microsoft.Data.SqlClient.SqlTransaction? tx = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (tx is not null && includeTotals) throw new ArgumentException("Use scoped financial projection for totals.");
        var totals = includeTotals ? Totals.ReadAll(conn).ToDictionary(t => t.Id) : null;
        var legal = tx is null ? LegalMetadataEnabled(conn, token) :
            SqlServerAgreements.Enabled((Microsoft.Data.SqlClient.SqlConnection)conn, tx, token);
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = DocumentQuery(objectId, legal: legal, sqlServer: conn is Microsoft.Data.SqlClient.SqlConnection);
        if (objectId is int scopeId) AddObjectParameter(cmd, scopeId);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        return ReadDocumentRows(reader, totals, token);
    }

    private static List<DocRow> ReadDocumentRows(DbDataReader reader, IReadOnlyDictionary<int, ContractTotals>? totals,
        CancellationToken token = default)
    {
        var list = new List<DocRow>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = SqlInteger.ReadInt32(reader, 0);
            var kind = Str(reader, 2);
            var kindTitle = KindTitles.GetValueOrDefault(kind, "КП");
            var t = totals?.GetValueOrDefault(id);
            list.Add(new DocRow(
                id,
                SqlInteger.ReadInt32(reader, 1),
                kind,
                kindTitle,
                AgreementPresentation.FormatDocumentTitle(kindTitle, Str(reader, 3), Str(reader, 4), Str(reader, 5)),
                Str(reader, 5),
                Str(reader, 3),
                Str(reader, 4),
                !reader.IsDBNull(6) && Convert.ToBoolean(reader.GetValue(6)),
                t?.Materials ?? 0m,
                t?.Smr ?? 0m,
                t?.Total ?? 0m,
                t?.Positions ?? 0)
            {
                StageOf = reader.IsDBNull(7) ? null : SqlInteger.ReadInt32(reader, 7),
                StageNo = reader.IsDBNull(8) ? 0 : SqlInteger.ReadInt32(reader, 8),
                StageRest = !reader.IsDBNull(9) && Convert.ToBoolean(reader.GetValue(9)),
                KpPhase = Str(reader, 10),
                BaseContractId = reader.IsDBNull(11) ? null : SqlInteger.ReadInt32(reader, 11),
                Order = reader.IsDBNull(12) ? 0 : SqlInteger.ReadInt32(reader, 12),
                CompanyId = reader.IsDBNull(13) ? null : SqlInteger.ReadInt64(reader, 13),
                KpArchivedOn = reader.FieldCount is 15 or 21 ? Str(reader, reader.FieldCount - 1) : "",
                LegalIdentity = reader.FieldCount >= 20
                    ? new DocumentLegalIdentity(
                        reader.IsDBNull(14) ? null : SqlInteger.ReadInt64(reader, 14),
                        !reader.IsDBNull(15), Str(reader, 16), Str(reader, 17),
                        reader.IsDBNull(18) ? null : SqlInteger.ReadInt64(reader, 18), Str(reader, 19))
                    : null
            });
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    /// <summary>One metadata batch plus the existing financial batch; no MARS required.</summary>
    public static (List<ObjectRow> Objects, List<DocRow> Documents) ReadNavigation(
        Microsoft.Data.SqlClient.SqlConnection conn, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var totalsTiming = StartupTrace.Measure("navigation_sql_totals");
        var totals = Totals.ReadSqlBatch(conn, null, out _, token: token).ToDictionary(t => t.Id);
        totalsTiming?.Dispose();
        return ReadNavigationMetadata(conn, null, totals, token);
    }

    // Manual refresh uses an independent read connection. Do not mix list
    // metadata and monetary totals from two different server revisions.
    public static (List<ObjectRow> Objects, List<DocRow> Documents) ReadConsistentNavigation(
        Microsoft.Data.SqlClient.SqlConnection conn, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var before = SqlReadCancellation.Revision(conn, token);
        if (string.IsNullOrWhiteSpace(before))
            throw new InvalidOperationException("Не удалось прочитать ревизию SQL Server.");
        var data = ReadNavigation(conn, token);
        if (!string.Equals(before, SqlReadCancellation.Revision(conn, token), StringComparison.Ordinal))
            throw new InvalidOperationException("Данные изменились во время обновления списка.");
        token.ThrowIfCancellationRequested();
        return data;
    }

    // Startup and explicit shell refresh need the whole navigation list.
    // Reuse one projection within the caller's admitted owned Snapshot.
    internal static (List<ObjectRow> Objects, List<DocRow> Documents) ReadOwnedNavigationProjection(
        Microsoft.Data.SqlClient.SqlConnection conn, Microsoft.Data.SqlClient.SqlTransaction tx,
        CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        var totals = Totals.ReadSqlBatch(conn, null, out _, rehearsalSchema: 32, token: token, transaction: tx)
            .ToDictionary(t => t.Id);
        return ReadNavigationMetadata(conn, null, totals, token, tx);
    }

    internal static Task<(List<ObjectRow> Objects, List<DocRow> Documents, SqlWriteFeedCursor Cursor)> ReadOwnedNavigationAsync(
        string connection, string nonce, CancellationToken token = default, SqlWriteFeedCursor? displayed = null)
    {
        ArgumentNullException.ThrowIfNull(displayed);
        return SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var navigation = ReadOwnedNavigationProjection(conn, tx, ct);
            return (navigation.Objects, navigation.Documents, cursor);
        }, token);
    }

    // Keep the initial cursor with the exact projection. Startup must prove
    // its requested epoch before reading data, not just open the connection.
    internal static Task<(List<ObjectRow> Objects, List<DocRow> Documents, SqlWriteFeedCursor Cursor)>
        ReadOwnedStartupNavigationAsync(string connection, string nonce, Guid expectedEpoch, CancellationToken token) =>
        SqlWorkspaceStartupAdmission.ReadOwnedSchema32Async(connection, nonce, expectedEpoch, (conn, tx, cursor, ct) =>
        {
            var navigation = ReadOwnedNavigationProjection(conn, tx, ct);
            return (navigation.Objects, navigation.Documents, cursor);
        }, token);

    internal sealed record ScopedObjectNavigation(ObjectRow Object, IReadOnlyList<DocRow> Documents,
        int? RestoredDocumentId, SqlWriteFeedCursor Cursor,
        ObjectDocuments? Cards = null, NavigationMode? CardMode = null);

    // Reuse the canonical navigation projection inside the caller's owned
    // Snapshot. Only the affected object's documents/totals are read.
    internal static ScopedObjectNavigation ReadScopedObjectNavigation(
        Microsoft.Data.SqlClient.SqlConnection conn, Microsoft.Data.SqlClient.SqlTransaction tx,
        int objectId, int? restoredDocumentId, SqlWriteFeedCursor cursor, CancellationToken token,
        NavigationMode? requestedMode = null)
    {
        if (tx.IsolationLevel != System.Data.IsolationLevel.Snapshot || cursor.IsPartial ||
            !ReferenceEquals(tx.Connection, conn) || objectId <= 0)
            throw new InvalidOperationException("Требуется подтверждённый снимок навигации S-01.");
        var metadata = ReadNavigationMetadata(conn, objectId, null, token, tx);
        var obj = metadata.Objects.SingleOrDefault() ??
            throw new SqlWriteDependencyException("Восстановленный объект недоступен.");
        if ((obj.Archived && requestedMode is null) || (restoredDocumentId is int target &&
            !metadata.Documents.Any(d => d.Id == target && d.ObjectId == objectId && !d.IsKpArchived)))
            throw new SqlWriteDependencyException("Восстановленный документ или объект изменился.");
        // Whole-object restoration opens the existing card page. Reuse its
        // totals for navigation; only read totals of documents outside the
        // visible card mode separately.
        var cardMode = restoredDocumentId is null
            ? requestedMode ?? WorkspaceNavigationPolicy.ForObject(false, NavigationMode.Kp,
                metadata.Documents.Select(d => d.Kind), obj.EmptyMode)
            : (NavigationMode?)null;
        var cards = cardMode is { } mode
            ? ReadObjectDocuments(conn, obj, metadata.Documents, mode, token, tx, rehearsalSchema: 32)
            : null;
        var totals = cards?.Cards.ToDictionary(c => c.Id, c => c.Estimate.Totals)
            ?? new Dictionary<int, ContractTotals>();
        foreach (var total in Totals.ReadSelected(conn,
            metadata.Documents.Where(d => !totals.ContainsKey(d.Id)).Select(d => d.Id),
            token, tx, rehearsalSchema: 32))
            totals.Add(total.Id, total);
        if (totals.Count != metadata.Documents.Count)
            throw new SqlWriteDependencyException("Не подтверждён состав восстановленного объекта.");
        var documents = metadata.Documents.Select(d =>
        {
            var t = totals[d.Id];
            return d with { Materials = t.Materials, Smr = t.Smr, Total = t.Total, Positions = t.Positions };
        }).ToArray();
        if (cards is not null)
        {
            var byId = documents.ToDictionary(d => d.Id);
            cards = cards with { Cards = cards.Cards.Select(card => card with { Document = byId[card.Id] }).ToArray() };
        }
        return new(obj, documents, restoredDocumentId, cursor, cards, cardMode);
    }

    // A link or workspace entry needs only the selected object and document
    // metadata, never the other documents or monetary totals of the object.
    internal static Task<(ObjectRow? Object, DocRow? Document, SqlWriteFeedCursor Cursor, DocRow? FullDocument)>
        ReadOwnedDocumentLinkMetadataAsync(string connection, string nonce, int objectId, int contractId,
            SqlWriteFeedCursor? displayed, int? fullId = null, CancellationToken token = default) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var metadata = ReadNavigationMetadata(conn, objectId, null, ct, tx, contractId, fullId);
            var parent = metadata.Objects.SingleOrDefault();
            var (document, full) = ResolveDocumentLink(parent, metadata.Documents, contractId, fullId);
            return (parent, document, cursor, full);
        }, token);

    // Check exactly the same membership after the single native result set.
    // In particular a candidate root is not permission evidence by itself.
    internal static (DocRow? Document, DocRow? FullDocument) ResolveDocumentLink(ObjectRow? parent,
        IReadOnlyList<DocRow> documents, int contractId, int? fullId)
    {
        var document = documents.SingleOrDefault(d => d.Id == contractId);
        if (parent is null || document?.ObjectId != parent.Id) document = null;
        DocRow? full = null;
        if (fullId is int id && document is { Kind: "kp", IsKpArchived: false } &&
            (document.StageOf ?? document.Id) == id)
        {
            full = id == contractId ? document : documents.SingleOrDefault(d => d.Id == id);
            if (full is not { Kind: "kp", IsStage: false, StageRest: false, IsKpArchived: false } ||
                full.ObjectId != document.ObjectId) full = null;
        }
        return (document, full);
    }

    private static (List<ObjectRow> Objects, List<DocRow> Documents) ReadNavigationMetadata(
        Microsoft.Data.SqlClient.SqlConnection conn, int? objectId,
        IReadOnlyDictionary<int, ContractTotals>? totals, CancellationToken token = default,
        Microsoft.Data.SqlClient.SqlTransaction? tx = null, int? contractId = null, int? fullId = null)
    {
        token.ThrowIfCancellationRequested();
        using var timing = StartupTrace.Measure("navigation_sql_metadata");
        var includeFull = objectId.HasValue && contractId.HasValue && fullId is > 0 && fullId != contractId;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        var legal = tx is null ? LegalMetadataEnabled(conn, token) : SqlServerAgreements.Enabled(conn, tx, token);
        cmd.CommandText = ObjectQuery(objectId, sqlServer: true,
            nativeEmptyMode: tx?.IsolationLevel == System.Data.IsolationLevel.Snapshot, legalOwner: legal) + ";" +
            DocumentQuery(objectId, contractId, legal: legal, sqlServer: true, includeFull: includeFull);
        if (objectId is int id) AddObjectParameter(cmd, id);
        if (contractId is int selected)
            cmd.Parameters.Add("@contract", System.Data.SqlDbType.Int).Value = selected;
        if (includeFull)
            cmd.Parameters.Add("@full", System.Data.SqlDbType.Int).Value = fullId!.Value;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var objects = ReadObjectRows(reader, token);
        token.ThrowIfCancellationRequested();
        var next = reader.NextResult();
        token.ThrowIfCancellationRequested();
        if (!next) throw new InvalidOperationException("Неполный пакет навигации SQL Server.");
        var documents = ReadDocumentRows(reader, totals, token);
        StartupTrace.Sample("navigation_metadata_rows", objects.Count, documents.Count);
        return (objects, documents);
    }

    private static void AddObjectParameter(DbCommand command, int id)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@object";
        parameter.DbType = System.Data.DbType.Int32;
        parameter.Value = id;
        command.Parameters.Add(parameter);
    }

    // Compare navigation metadata without re-reading totals for the whole workspace.
    // Money and row counts are read afresh by the card projection.
    public static bool ObjectCardMetadataMatches(DbConnection conn, ObjectRow obj,
        IReadOnlyList<DocRow> navigationDocuments, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        // The surrounding caller still checks the revision before and after the read.
        var metadata = conn is Microsoft.Data.SqlClient.SqlConnection sql
            ? ReadNavigationMetadata(sql, obj.Id, null, token)
            : (Objects: ReadObjects(conn, obj.Id), Documents: ReadDocuments(conn, obj.Id, false));
        if (metadata.Objects.SingleOrDefault() != obj) return false;
        static DocRow Metadata(DocRow d) => d with { Materials = 0m, Smr = 0m, Total = 0m, Positions = 0 };
        var expected = navigationDocuments.Where(d => d.ObjectId == obj.Id)
            .OrderBy(d => d.Id).Select(Metadata);
        // Both metadata readers already return zero financial columns.
        var actual = metadata.Documents.OrderBy(d => d.Id);
        token.ThrowIfCancellationRequested();
        return expected.SequenceEqual(actual);
    }

    public static ObjectDocuments ReadObjectDocuments(DbConnection conn, ObjectRow obj,
        IReadOnlyList<DocRow> allDocuments, NavigationMode mode) =>
        ReadObjectDocuments(conn, obj, allDocuments, mode, CancellationToken.None);

    public static ObjectDocuments ReadObjectDocuments(DbConnection conn, ObjectRow obj,
        IReadOnlyList<DocRow> allDocuments, NavigationMode mode, CancellationToken token) =>
        ReadObjectDocuments(conn, obj, allDocuments, mode, token, null, null);

    private static ObjectDocuments ReadObjectDocuments(DbConnection conn, ObjectRow obj,
        IReadOnlyList<DocRow> allDocuments, NavigationMode mode, CancellationToken token,
        Microsoft.Data.SqlClient.SqlTransaction? transaction, int? rehearsalSchema)
    {
        token.ThrowIfCancellationRequested();
        if (transaction is not null && (!ReferenceEquals(transaction.Connection, conn) || rehearsalSchema is null))
            throw new InvalidOperationException("Transaction-bound cards require an explicitly validated schema.");
        // VisibleDocuments already checks ObjectId; no second filtered list.
        var docs = Navigation.VisibleDocuments(obj, allDocuments, mode).ToList();
        var counted = CountedDocumentIds(docs, mode);
        IReadOnlyDictionary<int, ContractFinance> finances;
        IReadOnlyDictionary<int, EstimateCardData>? estimates = null;
        Dictionary<string, string> tags;
        if (conn is Microsoft.Data.SqlClient.SqlConnection sql)
        {
            TagRules rules;
            using (StartupTrace.Measure("object_cards_tags"))
                rules = TagRules.LoadWithNames(sql, out tags, token, transaction);
            token.ThrowIfCancellationRequested();
            using (StartupTrace.Measure("object_cards_estimate_projection"))
                estimates = EstimateReader.LoadCardsSql(sql, docs.Select(doc => doc.Id), rules, token, transaction, rehearsalSchema,
                    mode == NavigationMode.Contracts ? docs.Where(d => AgreementPositionSearch.Searchable(d, obj.Id)).Select(d => d.Id).ToHashSet() : null);
            token.ThrowIfCancellationRequested();
            using (StartupTrace.Measure("object_cards_finance_projection"))
                finances = FinanceReader.ReadForCards(sql, estimates.Values.Select(e => e.Totals).ToArray(), rules, token, transaction, rehearsalSchema);
        }
        else
        {
            // Preserve the existing offline fixture route.
            finances = FinanceReader.ReadAll(conn);
            tags = new Dictionary<string, string>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT [key], name FROM tags";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) tags[Str(reader, 0)] = Str(reader, 1);
        }
        token.ThrowIfCancellationRequested();
        using var projectionTiming = StartupTrace.Measure("object_cards_prepare");
        var docsById = docs.ToDictionary(d => d.Id);
        var cards = new List<ObjectDocumentCard>(docs.Count);
        foreach (var doc in OrderDocumentCards(docs, docsById))
        {
            token.ThrowIfCancellationRequested();
            var estimate = estimates is null
                ? EstimateCardData.FromEstimate(EstimateReader.Load(conn, doc.Id))
                : estimates[doc.Id];
            var candidateBase = doc.BaseContractId is int baseId ? docsById.GetValueOrDefault(baseId) : null;
            var baseDoc = candidateBase is not null && AgreementPresentation.IsSupplementOf(doc, candidateBase)
                ? candidateBase : null;
            var baseTitle = baseDoc is null ? "" : baseDoc.Title.Split(" — ", 2)[^1];
            cards.Add(new ObjectDocumentCard(doc, estimate, doc.Kind == "dop" ? baseTitle : "",
                tags.GetValueOrDefault(estimate.Form, estimate.Form)) { Finance = finances[doc.Id],
                    BasePrefix = baseDoc?.Kind == "main" ? "к приложению: " : "к документу: ",
                    BaseDisplayTitle = doc.Kind == "dop" ? AgreementPresentation.LinkedDocumentTitle(baseDoc) : "" });
        }
        var heading = mode == NavigationMode.Kp ? null : AgreementPresentation.Heading(
            cards.Select(c => (c.Document, c.Estimate.Company)));
        if (heading is not null)
            for (var i = 0; i < cards.Count; i++)
                if (cards[i].Document.Kind == "main")
                    cards[i] = cards[i] with { ShortAgreementTitle = true };
        var totals = cards.Where(c => counted.Contains(c.Id)).ToList();
        return new ObjectDocuments(cards, totals.Sum(c => c.Total), totals.Sum(c => c.Estimate.Statistics.Materials),
            totals.Sum(c => c.Estimate.Statistics.Smr), totals.Where(c => c.Estimate.VatTop).Sum(c => c.Estimate.Totals.Vat))
        {
            Finance = ContractFinance.Sum(totals.Select(c => c.Finance)),
            AgreementHeading = heading,
            ShowProgress = mode != NavigationMode.Kp && docs.Any(d => d.Kind is "main" or "dop")
        };
    }

    public static HashSet<int> CountedDocumentIds(IReadOnlyList<DocRow> documents, NavigationMode mode)
    {
        var counted = new HashSet<int>();
        DocRow? latest = null;
        foreach (var doc in documents)
        {
            if (mode == NavigationMode.Kp)
            {
                if (doc.Kind != "kp" || doc.IsKpArchived || doc.StageOf is not null)
                    continue;
            }
            else if (doc.Kind is "main" or "dop")
                counted.Add(doc.Id);

            // Equivalent to OrderBy(Order).ThenBy(Id).TakeLast(1).
            if (latest is null || doc.Order > latest.Order ||
                (doc.Order == latest.Order && doc.Id >= latest.Id))
                latest = doc;
        }
        if (counted.Count == 0 && latest is not null) counted.Add(latest.Id);
        return counted;
    }

    public static IReadOnlyList<DocRow> OrderDocumentCards(IReadOnlyList<DocRow> documents) =>
        OrderDocumentCards(documents, documents.ToDictionary(d => d.Id));

    private static IReadOnlyList<DocRow> OrderDocumentCards(IReadOnlyList<DocRow> documents,
        IReadOnlyDictionary<int, DocRow> byId)
    {
        var roots = new List<DocRow>();
        var supplements = new Dictionary<int, List<DocRow>>();
        foreach (var doc in documents)
        {
            if (doc.BaseContractId is int id && byId.TryGetValue(id, out var parent)
                && AgreementPresentation.IsSupplementOf(doc, parent))
            {
                if (!supplements.TryGetValue(id, out var children))
                    supplements.Add(id, children = new List<DocRow>());
                children.Add(doc);
            }
            else roots.Add(doc);
        }
        if (supplements.Count == 0) return roots;

        // A valid supplement always belongs to a root main document.
        // Match the old insert-after-siblings rule, even when an invalid
        // legal link left a consecutive dop with the same base among roots.
        var ordered = new List<DocRow>(documents.Count);
        for (var i = 0; i < roots.Count; i++)
        {
            var doc = roots[i];
            ordered.Add(doc);
            if (!supplements.TryGetValue(doc.Id, out var children)) continue;
            while (i + 1 < roots.Count && roots[i + 1].Kind == "dop" &&
                roots[i + 1].BaseContractId == doc.Id)
                ordered.Add(roots[++i]);
            ordered.AddRange(children);
        }
        return ordered;
    }

    private static string Str(DbDataReader r, int i) => r.IsDBNull(i) ? "" :
        r.GetValue(i) is DateTime d ? d.ToString("yyyy-MM-dd HH:mm:ss") : Convert.ToString(r.GetValue(i)) ?? "";
}
