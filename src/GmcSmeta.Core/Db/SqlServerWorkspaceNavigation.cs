using System.Data;
using System.Data.SqlTypes;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Read-only SQL Server queries for the top-level workspace. Each call owns its connection,
/// so it cannot concurrently use the MainWindow reader while estimates are being edited.
/// </summary>
public static class SqlServerWorkspaceNavigation
{
    public sealed record SearchHit(string Kind, long ObjectId, long ContractId, long PositionId,
        string Title, string Context)
    {
        public long? AgreementId { get; init; }
        public string KindTitle => Kind switch
        {
            "object" => "Объект", "agreement" => "Юридический договор",
            "contract" => "КП / приложение / ДС", _ => "Позиция"
        };
        public string Display => Title + (Context.Length > 0 ? "   ·   " + Context : "");
    }

    public sealed record CatalogEntry(long Id, string Name, string Unit,
        decimal Price, decimal PurchasePrice, long Uses)
    {
        // Only the scoped one-row insertion picker asks for native evidence.
        // The display decimals are still suitable for browsing, not for write admission.
        internal (long? DonorId, SqlWriteValue Price, SqlWriteValue PurchasePrice)? EstimateOffer { get; init; }

        public string PriceText => Price.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));
        public string PurchaseText => EstimateOffer is { } offer && offer.PurchasePrice.Value is null
            ? "—" : PurchasePrice.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));

        internal bool MatchesEstimateOffer(SqlCatalogRootPick current) => EstimateOffer is { } offer &&
            Id == current.CatalogId && Name == current.Name && Unit == current.Unit &&
            offer.DonorId == current.DonorId && offer.Price.Equals(current.Price) &&
            offer.PurchasePrice.Equals(current.PurchasePrice);
    }

    public sealed record PriceHistoryEntry(long Id, string Object, string Contract,
        string Date, string System, decimal Qty, decimal Price, decimal PurchasePrice)
    {
        public string QtyText => Qty.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU"));
        public string PriceText => Price.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));
        public string PurchaseText => PurchasePrice.ToString("N2", CultureInfo.GetCultureInfo("ru-RU"));
    }

    public sealed record CompanyEntry(long Id, string Name, string Address, string InnKpp,
        string Phone, string Email, decimal VatRate, string LegalFull,
        string SignerPost, string SignerName, int Order, long Uses)
    {
        public byte[]? Logo { get; init; }
        public long AgreementUses { get; init; }
        internal SqlDouble? NativeVatRate { get; init; }
        internal SqlCompanyContactCommand.NativeRow? NativeContacts { get; init; }
    }

    public sealed record TagEntry(long Id, string Key, string Name, string Rules,
        string Note, long Documents, long Objects);

    /// <summary>Literal LIKE pattern: %, _, [, and escape marker are not interpreted as wildcards.</summary>
    public static string LikePattern(string word) => WorkspaceSearchPolicy.LikePattern(word);

    public static string[] Words(string? query) => WorkspaceSearchPolicy.Words(query);

    // All column names and generated parameter names below are hard-coded by callers.
    private static string MatchSql(string[] columns, string[] words)
    {
        if (words.Length == 0) return "1=1";
        return string.Join(" AND ", Enumerable.Range(0, words.Length).Select(i =>
            "(" + string.Join(" OR ", columns.Select(col =>
                "LOWER(COALESCE(" + col + ",N'')) LIKE LOWER(@w" + i + ") ESCAPE N'~'")) + ")"));
    }

    private static void AddWords(SqlCommand cmd, string[] words)
    {
        for (var i = 0; i < words.Length; i++)
            cmd.Parameters.Add("@w" + i, SqlDbType.NVarChar, 256).Value = LikePattern(words[i]);
    }

    /// <summary>Bounded, cancellable database search. No materialized all-position cache.</summary>
    public static async Task<IReadOnlyList<SearchHit>> SearchAsync(
        string connectionString, string? query, CancellationToken cancellationToken = default)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = await SqlServerDatabase.OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
        return await SearchOnConnectionAsync(conn, null, query, cancellationToken).ConfigureAwait(false);
    }

    internal static Task<(IReadOnlyList<SearchHit> Hits, SqlWriteFeedCursor Cursor)> SearchOwnedAsync(string connectionString, string nonce,
        SqlWriteFeedCursor? displayed, string? query, CancellationToken token) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            return (SearchOnConnectionAsync(conn, tx, query, ct).GetAwaiter().GetResult(), cursor);
        }, token);

    private static async Task<IReadOnlyList<SearchHit>> SearchOnConnectionAsync(SqlConnection conn,
        SqlTransaction? tx, string? query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var words = Words(query);
        var hits = new List<SearchHit>(240);
        var objectSql = "SELECT TOP (60) id,name,archived FROM dbo.objects WHERE " +
            (words.Length == 0 ? "archived=0" : MatchSql(["name", "customer", "address"], words)) +
            " ORDER BY archived,name,id";

        // Empty search and legacy connections retain the original independent
        // object query. Owned nonempty searches use one consistent hit batch.
        if (tx is null || words.Length == 0)
            await ReadOne(objectSql, 15, ReadObjects).ConfigureAwait(false);
        if (words.Length == 0) return hits;

        // The independent legal card is searchable even before its first annex.
        // Legacy schemas never reference agreement tables or annex_number.
        var legalEnabled = await AgreementSearchEnabledAsync(conn, tx, cancellationToken).ConfigureAwait(false);
        var contractSql = "SELECT TOP (60) c.id,c.object_id,c.kind,c.name,c.number,c.[date],o.name," +
            (legalEnabled ? "COALESCE(c.annex_number,N'') " : "N'' ") +
            "FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id WHERE " +
            MatchSql(legalEnabled ? ["c.name", "c.number", "c.[date]", "o.name", "c.annex_number"] :
                ["c.name", "c.number", "c.[date]", "o.name"], words) +
            " ORDER BY c.id DESC";
        var positionSql = "SELECT TOP (60) p.id,p.name,s.contract_id,c.object_id,s.name,c.name,o.name " +
            "FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
            "JOIN dbo.contracts c ON c.id=s.contract_id JOIN dbo.objects o ON o.id=c.object_id " +
            "WHERE NULLIF(LTRIM(RTRIM(p.name)),N'') IS NOT NULL AND " +
            MatchSql(["p.name"], words) + " ORDER BY p.id DESC";

        if (tx is not null)
        {
            SqlFeedSnapshot.RequireSnapshot(conn, tx);
            using var cmd = new SqlCommand(objectSql + ";" +
                (legalEnabled ? AgreementSearchSql(words) + ";" : "") +
                contractSql + ";" + positionSql + ";", conn, tx) { CommandTimeout = 20 };
            AddWords(cmd, words);
            using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            async Task Next()
            {
                if (!await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Неполный пакет поиска SQL Server.");
            }
            await ReadObjects(reader).ConfigureAwait(false);
            if (legalEnabled)
            {
                await Next().ConfigureAwait(false);
                await AppendAgreementHitsAsync(reader, hits, cancellationToken).ConfigureAwait(false);
            }
            await Next().ConfigureAwait(false);
            await ReadContracts(reader).ConfigureAwait(false);
            await Next().ConfigureAwait(false);
            await ReadPositions(reader).ConfigureAwait(false);
            if (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Лишний результат пакета поиска SQL Server.");
        }
        else
        {
            if (legalEnabled)
                await ReadAgreementHitsAsync(conn, tx, words, hits, cancellationToken).ConfigureAwait(false);
            await ReadOne(contractSql, 15, ReadContracts).ConfigureAwait(false);
            await ReadOne(positionSql, 20, ReadPositions).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return hits;

        async Task ReadOne(string sql, int timeout, Func<SqlDataReader, Task> read)
        {
            using var cmd = new SqlCommand(sql, conn, tx) { CommandTimeout = timeout };
            AddWords(cmd, words);
            using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await read(reader).ConfigureAwait(false);
        }

        async Task ReadObjects(SqlDataReader reader)
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                hits.Add(new SearchHit("object", Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), 0, 0,
                    reader.GetString(1), SqlFlag.Read(reader, 2) ? "Архив" : ""));
        }

        async Task ReadContracts(SqlDataReader reader)
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var kind = reader.IsDBNull(2) ? "" : reader.GetString(2);
                var number = reader.IsDBNull(4) ? "" : reader.GetString(4);
                var date = reader.IsDBNull(5) ? "" : reader.GetString(5);
                var name = reader.IsDBNull(3) ? "" : reader.GetString(3);
                var annex = reader.GetString(7);
                hits.Add(new SearchHit("contract", Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture), Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), 0,
                    WorkspaceSearchPolicy.DocumentTitle(kind, legalEnabled, annex, number, date, name),
                    reader.GetString(6)));
            }
        }

        async Task ReadPositions(SqlDataReader reader)
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                hits.Add(new SearchHit("position", Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture), Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), reader.GetString(1),
                    reader.GetString(6) + " › " + reader.GetString(5) + " › " + reader.GetString(4)));
        }
    }

    private static async Task<bool> AgreementSearchEnabledAsync(SqlConnection conn, SqlTransaction? tx, CancellationToken token)
    {
        using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.agreements',N'U') IS NOT NULL " +
            "AND COL_LENGTH(N'dbo.contracts',N'agreement_id') IS NOT NULL " +
            "AND COL_LENGTH(N'dbo.contracts',N'annex_number') IS NOT NULL THEN 1 ELSE 0 END", conn, tx)
            { CommandTimeout = 15 };
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false),
            CultureInfo.InvariantCulture) == 1;
    }

    private static string AgreementSearchSql(string[] words) =>
        "SELECT TOP (60) a.id,a.object_id,a.number,CONVERT(nvarchar(10),a.agreement_date,104),a.subject,o.name " +
        "FROM dbo.agreements a JOIN dbo.objects o ON o.id=a.object_id " +
        "WHERE a.archived=0 AND o.archived=0 AND " +
        MatchSql(["a.number", "CONVERT(nvarchar(10),a.agreement_date,104)", "a.subject",
            "a.customer_full", "a.cust_org", "a.contractor_full", "o.name"], words) +
        " ORDER BY a.id DESC";

    private static async Task ReadAgreementHitsAsync(SqlConnection conn, SqlTransaction? tx, string[] words,
        List<SearchHit> hits, CancellationToken token)
    {
        using var cmd = new SqlCommand(AgreementSearchSql(words), conn, tx) { CommandTimeout = 15 };
        AddWords(cmd, words);
        using var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
        await AppendAgreementHitsAsync(reader, hits, token).ConfigureAwait(false);
    }

    private static async Task AppendAgreementHitsAsync(SqlDataReader reader, List<SearchHit> hits,
        CancellationToken token)
    {
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            string S(int i) => reader.IsDBNull(i) ? "" : reader.GetString(i);
            var id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            hits.Add(new SearchHit("agreement", Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                0, 0, AgreementSearchTitle(id, S(2), S(3), S(4)), S(5)) { AgreementId = id });
        }
    }

    public static string AgreementSearchTitle(long id, string number, string date, string subject) =>
        WorkspaceSearchPolicy.AgreementSearchTitle(id, number, date, subject);

    public static IReadOnlyList<CatalogEntry> Catalog(string connectionString, string? query, int skip = 0, int take = 200) =>
        CatalogSnapshot(connectionString, query, skip, take).Rows;

    /// <summary>One guarded connection for the page and both revision checks.
    /// The picker does not need the usage count; management still displays it.</summary>
    public static (IReadOnlyList<CatalogEntry> Rows, string Revision) CatalogSnapshot(
        string connectionString, string? query, int skip, int take,
        string? expectedRevision = null, bool includeUsageCount = true, CancellationToken token = default)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (skip < 0 || take is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(take));
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => SqlReadCancellation.Revision(conn, token);
        var before = Revision();
        if (string.IsNullOrWhiteSpace(before) || (expectedRevision is not null && before != expectedRevision))
            throw new DBConcurrencyException("Смета или каталог изменились. Обновите данные и повторите поиск.");
        var rows = ReadCatalogPage(conn, query, skip, take, includeUsageCount, token);
        if (before != Revision())
            throw new DBConcurrencyException("Каталог обновлён другим сотрудником. Повторите поиск.");
        token.ThrowIfCancellationRequested();
        return (rows, before);
    }

    internal static Task<(IReadOnlyList<CatalogEntry> Rows,SqlWriteFeedCursor Cursor)> CatalogOwnedPageAsync(
        string cs,string nonce,string? query,int skip,int take,SqlWriteFeedCursor? displayed,CancellationToken token,
        bool includeEstimateOffer = false)
    {
        if(skip<0 || take is <1 or >500) throw new ArgumentOutOfRangeException(nameof(take));
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,displayed);
            return (ReadCatalogPage(conn,query,skip,take,true,ct,tx,includeEstimateOffer:includeEstimateOffer),cursor);
        },token);
    }

    internal sealed record CatalogPageBasis(string? Query,int Skip,int Take,IReadOnlyList<CatalogEntry> Rows)
    {
        internal bool Matches(IReadOnlyList<CatalogEntry> current,CatalogEntry displayed) =>
            current.SequenceEqual(Rows) && current.Contains(displayed);
    }

    internal static Task<(IReadOnlyList<PriceHistoryEntry> Rows,SqlWriteFeedCursor Cursor,SqlCatalogRenameCommand.Basis? Rename)> CatalogOwnedHistoryAsync(string cs,string nonce,
        CatalogEntry displayed,CatalogPageBasis page,SqlWriteFeedCursor verifiedAt,SqlWriteFeedCursor cursor,CancellationToken token,
        bool inspectRename = false)
    {
        if(displayed.Id<=0) throw new ArgumentOutOfRangeException(nameof(displayed));
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var actual=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct,cursor);
            var includeEstimateOffer = displayed.EstimateOffer is not null;
            if(!actual.IsCompletedContinuationOf(verifiedAt))
                throw new DBConcurrencyException("Снимок справочника устарел.");
            SqlCatalogRenameCommand.Basis? ReadRename() =>
                SqlCatalogRenameCommand.ForSelection(conn,tx,nonce,actual,displayed,ct);
            // An unused item's complete rename witness contains all selected-row inputs.
            // Try it once, only on the unchanged management page; never use it for the picker.
            var tryUnused = inspectRename && !includeEstimateOffer && displayed.Uses==0 && actual.Version==verifiedAt.Version;
            var rename = tryUnused ? ReadRename() : null;
            if(actual.Version>verifiedAt.Version)
            {
                // A selected row can remain unchanged while a peer changes another
                // visible row or the look-ahead. Replace the exact-ID read with the
                // original bounded page query inside the same history snapshot.
                var current=ReadCatalogPage(conn,page.Query,page.Skip,page.Take,true,ct,tx,
                    includeEstimateOffer:includeEstimateOffer);
                if(!page.Matches(current,displayed))
                    throw new DBConcurrencyException("Каталог изменился. Обновите страницу.");
            }
            else if (rename?.ConfirmsUnusedSelection(nonce,actual,displayed)!=true)
            {
                var current=ReadCatalogPage(conn,null,0,1,true,ct,tx,displayed.Id,includeEstimateOffer);
                if(current.Count!=1 || current[0]!=displayed)
                    throw new DBConcurrencyException("Каталог изменился. Обновите страницу.");
            }
            if (inspectRename && !tryUnused) rename=ReadRename();
            // All three branches above verified the physical position count in this snapshot.
            // History starts from those same positions, not from dbo.price_history.
            ct.ThrowIfCancellationRequested();
            var history = displayed.Uses==0 ? Array.Empty<PriceHistoryEntry>() : ReadPriceHistory(conn,tx,displayed.Id,ct);
            return (history,actual,rename);
        },token);
    }

    // Resolve the stable catalog page before calculating its position-dependent
    // projections. Preserve both prices from the same latest priced position.
    internal static string CatalogPageSql(string[] words, bool includeUsageCount,bool exactItem=false,
        bool includeEstimateOffer=false) =>
        ";WITH catalog_page AS (SELECT c.id,c.name,c.unit FROM dbo.catalog_items c WHERE " +
        MatchSql(["c.name"], words) +
        (exactItem ? " AND c.id=@catalog_id" : "") +
        " ORDER BY c.name,c.id OFFSET @skip ROWS FETCH NEXT @take ROWS ONLY) " +
        "SELECT c.id,c.name,c.unit," +
        (includeEstimateOffer ? "latest.price,latest.purchase_price," : "COALESCE(latest.price,0),COALESCE(latest.purchase_price,0),") +
        (includeUsageCount ? "(SELECT COUNT_BIG(*) FROM dbo.positions p WHERE p.catalog_item_id=c.id)" : "CAST(0 AS bigint)") +
        (includeEstimateOffer ? ",latest.id " : " ") +
        "FROM catalog_page c OUTER APPLY " +
        "(SELECT TOP (1) " + (includeEstimateOffer ? "p.id," : "") + "p.price,p.purchase_price FROM dbo.positions p " +
        " WHERE p.catalog_item_id=c.id AND p.price>0 ORDER BY p.id DESC) latest " +
        "ORDER BY c.name,c.id";

    private static IReadOnlyList<CatalogEntry> ReadCatalogPage(SqlConnection conn, string? query,
        int skip, int take, bool includeUsageCount, CancellationToken token,SqlTransaction? tx=null,long? exactItem=null,
        bool includeEstimateOffer=false)
    {
        token.ThrowIfCancellationRequested();
        var words = Words(query);
        using var cmd = new SqlCommand(CatalogPageSql(words, includeUsageCount,exactItem.HasValue,includeEstimateOffer),
            conn,tx) { CommandTimeout = 30 };
        if(exactItem is long id) cmd.Parameters.Add("@catalog_id",SqlDbType.BigInt).Value=id;
        AddWords(cmd, words);
        cmd.Parameters.Add("@skip", SqlDbType.Int).Value = skip;
        cmd.Parameters.Add("@take", SqlDbType.Int).Value = take;
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<CatalogEntry>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var entry = new CatalogEntry(Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2),
                r.IsDBNull(3) ? 0m : Convert.ToDecimal(r.GetValue(3), CultureInfo.InvariantCulture),
                r.IsDBNull(4) ? 0m : Convert.ToDecimal(r.GetValue(4), CultureInfo.InvariantCulture),
                Convert.ToInt64(r.GetValue(5), CultureInfo.InvariantCulture));
            if (includeEstimateOffer)
                entry = entry with
                {
                    EstimateOffer = (r.IsDBNull(6) ? null : SqlInteger.ReadInt64(r,6),
                        SqlWriteValue.From(r.IsDBNull(3) ? 0d : r.GetDouble(3)),
                        SqlWriteValue.From(r.IsDBNull(4) ? null : r.GetDouble(4)))
                };
            rows.Add(entry);
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }

    /// <summary>
    /// Python builder.price_history uses currently linked estimate positions, not
    /// the separate price_history cache. This preserves system/quantity and current prices.
    /// </summary>
    public static IReadOnlyList<PriceHistoryEntry> PriceHistory(string connectionString, long catalogId,
        CancellationToken token = default) =>
        PriceHistory(connectionString, catalogId, null, token);

    public static IReadOnlyList<PriceHistoryEntry> PriceHistory(string connectionString, long catalogId,
        string? expectedRevision, CancellationToken token = default)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => SqlReadCancellation.Revision(conn, token);
        var before = Revision();
        if (string.IsNullOrWhiteSpace(before) || (expectedRevision is not null && before != expectedRevision))
            throw new DBConcurrencyException("Каталог изменился. Обновите страницу.");
        var rows=ReadPriceHistory(conn,null,catalogId,token);
        if (before != Revision())
            throw new DBConcurrencyException("История цен изменилась. Обновите страницу.");
        token.ThrowIfCancellationRequested();
        return rows;
    }

    private static IReadOnlyList<PriceHistoryEntry> ReadPriceHistory(SqlConnection conn,SqlTransaction? tx,
        long catalogId,CancellationToken token)
    {
        using var cmd = new SqlCommand(
            "SELECT TOP (500) p.id,COALESCE(o.name,N'')," +
            "CONCAT(CASE c.kind WHEN N'main' THEN N'Договор' WHEN N'dop' THEN N'ДС' ELSE N'КП' END," +
            " CASE WHEN COALESCE(c.number,N'')=N'' THEN N'' ELSE N' № ' + c.number END," +
            " CASE WHEN COALESCE(c.name,N'')=N'' THEN N'' ELSE N' — ' + c.name END)," +
            "COALESCE(NULLIF(c.[date],N''),CONVERT(NVARCHAR(10),c.created_at,104))," +
            "COALESCE(s.name,N''),p.qty,COALESCE(p.price,0),COALESCE(p.purchase_price,0) " +
            "FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id " +
            "JOIN dbo.contracts c ON c.id=s.contract_id JOIN dbo.objects o ON o.id=c.object_id " +
            "WHERE p.catalog_item_id=@id ORDER BY p.id DESC", conn,tx) { CommandTimeout = 30 };
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = catalogId;
        using var registration = SqlReadCancellation.Register(cmd, token);
        var rows = new List<PriceHistoryEntry>();
        using (var r = SqlReadCancellation.ExecuteReader(cmd, token))
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            rows.Add(new PriceHistoryEntry(
                Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture), r.GetString(1), r.GetString(2),
                r.GetString(3), r.GetString(4),
                Convert.ToDecimal(r.GetValue(5), CultureInfo.InvariantCulture),
                Convert.ToDecimal(r.GetValue(6), CultureInfo.InvariantCulture),
                Convert.ToDecimal(r.GetValue(7), CultureInfo.InvariantCulture)));
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }

    public static IReadOnlyList<CompanyEntry> Companies(string connectionString) =>
        ReadFreshReference(connectionString, ReadCompanies);

    // Usage counts, current rules and mutable logo bytes depend on database
    // state, not just reference IDs. Do not retain a process-wide cache.
    private static IReadOnlyList<T> ReadFreshReference<T>(string connectionString,
        Func<SqlConnection, IReadOnlyList<T>> read)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        var before = SqlWriteClientAdmission.ReadLegacyRevision(conn);
        if (string.IsNullOrWhiteSpace(before))
            throw new DBConcurrencyException("Ревизия справочника отсутствует.");
        var rows = read(conn);
        if (before != SqlWriteClientAdmission.ReadLegacyRevision(conn))
            throw new DBConcurrencyException("Справочник изменён другим сотрудником. Повторите загрузку.");
        return rows;
    }

    // Caller owns the already guarded connection and revision fence.
    public static IReadOnlyList<CompanyEntry> ReadCompanies(SqlConnection conn) =>
        ReadCompanies(conn, CancellationToken.None);

    internal sealed record OwnedCompanySnapshot(IReadOnlyList<CompanyEntry> Rows,SqlWriteFeedCursor Cursor,
        bool ContactEditable,bool CreateEditable,bool DeleteEditable,bool MetadataEditable,long? CreatedId);
    internal static Task<OwnedCompanySnapshot> ReadOwnedCompaniesAsync(
        string connectionString, string nonce, SqlWriteFeedCursor floor, CancellationToken token,bool verifyContactReceipt=false,
        SqlCompanyCreateCommand? creation=null,SqlWriteReceipt? creationReceipt=null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(connectionString, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, floor);
            var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,ct);
            var enabled=kinds.Contains(SqlCompanyContactCommand.FixtureKind);
            var create=kinds.Contains(SqlCompanyCreateCommand.FixtureKind);
            var delete=kinds.Contains(SqlCompanyDeleteCommand.FixtureKind);
            var metadata=kinds.Contains(SqlCompanyMetadataCommand.FixtureKind);
            var native=(enabled||create||delete||metadata||verifyContactReceipt) && SqlCompanyContactCommand.ReviewedShape(conn,tx);
            var indexed=(delete||metadata) && native &&
                SqlCompanyReferenceRanges.Indexed(SqlCompanyReferenceRanges.ReadProof(conn,tx,requireIndexes:true));
            var deleteReady=delete && indexed;
            var metadataReady=metadata && indexed &&
                SqlCompanyCreateCommand.ReviewedColumns(conn,tx,contactShapeProven:true);
            // Same Snapshot: the exact indexed owner ranges and native full
            // form shape also satisfy creation, without another proof.
            var createReady=create && native && SqlCompanyCreateCommand.ReviewedShape(conn,tx,contactShapeProven:true,
                inboundIndexesProven:indexed,formColumnsProven:metadataReady);
            long? created=creation is not null && creationReceipt is not null
                ? creation.ReadConfirmedId(conn,tx,creationReceipt,ct):null;
            return new OwnedCompanySnapshot(ReadCompanies(conn, ct, tx,captureContacts:native),cursor,enabled&&native,createReady,deleteReady,metadataReady,created);
        }, token);

    public static IReadOnlyList<CompanyEntry> ReadCompanies(SqlConnection conn, CancellationToken token) =>
        ReadCompanies(conn, token, null);

    internal const string CompanyNativeColumns="c.id,c.name,c.address,c.inn_kpp,c.phone,c.email,c.vat_rate,c.legal_full,c.signer_post,c.signer_name,c.[order]";

    private static IReadOnlyList<CompanyEntry> ReadCompanies(SqlConnection conn, CancellationToken token, SqlTransaction? transaction,bool captureContacts=false)
    {
        token.ThrowIfCancellationRequested();
        var legalUses = SqlServerAgreements.Enabled(conn, transaction, token)
            ? "(SELECT COUNT_BIG(*) FROM dbo.agreements WHERE company_id=c.id)"
            : "CAST(0 AS bigint)";
        using var cmd = new SqlCommand(
            "SELECT "+CompanyNativeColumns+"," +
            "(SELECT COUNT_BIG(*) FROM dbo.contracts WHERE company_id=c.id),c.logo," + legalUses + " " +
            "FROM dbo.companies c ORDER BY c.[order],c.id", conn, transaction);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<CompanyEntry>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var entry=ReadCompany(r);
            rows.Add(captureContacts?entry with { NativeContacts=SqlCompanyContactCommand.CaptureNative(r,entry.Logo) }:entry);
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }

    // The existing SQL Server databases may expose [order] as INT or BIGINT.
    internal static CompanyEntry ReadCompany(IDataRecord r)
    {
        string S(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
        var nativeVat = r.IsDBNull(6) ? SqlDouble.Null :
            new SqlDouble(Convert.ToDouble(r.GetValue(6), CultureInfo.InvariantCulture));
        return new CompanyEntry(Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture), S(1), S(2), S(3), S(4), S(5),
            nativeVat.IsNull ? 0 : Convert.ToDecimal(nativeVat.Value, CultureInfo.InvariantCulture),
            S(7), S(8), S(9), r.IsDBNull(10) ? 0 : Convert.ToInt32(r.GetValue(10), CultureInfo.InvariantCulture),
            Convert.ToInt64(r.GetValue(11), CultureInfo.InvariantCulture))
            {
                Logo = r.IsDBNull(12) ? null : (byte[])r.GetValue(12),
                NativeVatRate = nativeVat,
                AgreementUses = r.FieldCount > 13 ? SqlInteger.ReadInt64(r, 13) : 0
            };
    }

    public static IReadOnlyList<TagEntry> Tags(string connectionString) =>
        ReadFreshReference(connectionString, ReadTags);

    public static IReadOnlyList<TagEntry> ReadTags(SqlConnection conn) =>
        ReadTags(conn, CancellationToken.None);

    public static IReadOnlyList<TagEntry> ReadTags(SqlConnection conn, CancellationToken token) =>
        ReadTags(conn,null,token);

    internal static IReadOnlyList<TagEntry> ReadTags(SqlConnection conn,SqlTransaction? tx,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(
            "SELECT t.id,t.[key],t.name,t.rules,t.note," +
            "(SELECT COUNT_BIG(*) FROM dbo.contracts WHERE form=t.[key])," +
            "(SELECT COUNT_BIG(*) FROM dbo.objects WHERE form=t.[key]) FROM dbo.tags t ORDER BY t.name,t.id", conn,tx);
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var r = SqlReadCancellation.ExecuteReader(cmd, token);
        var rows = new List<TagEntry>();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            string S(int i) => r.IsDBNull(i) ? "" : r.GetString(i);
            if (tx is not null && (r.IsDBNull(1) || r.IsDBNull(2) || r.IsDBNull(3) || r.IsDBNull(4)))
                throw new InvalidDataException("Нативные значения тега недоступны.");
            rows.Add(new TagEntry(Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture), S(1), S(2), S(3), S(4), Convert.ToInt64(r.GetValue(5), CultureInfo.InvariantCulture), Convert.ToInt64(r.GetValue(6), CultureInfo.InvariantCulture)));
        }
        token.ThrowIfCancellationRequested();
        return rows;
    }
}
