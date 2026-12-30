using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// SQL Server pilot. Unlike the SQLite writer, updates here lock meta.rev and the position
/// inside one SERIALIZABLE transaction. qty/price/purchase_price/work_price (with formulas and catalog) plus name/unit/note are enabled;
/// other edit commands must be ported together with their related SQL Server tables.
/// </summary>
public static partial class SqlServerDatabase
{
    private static readonly JsonSerializerOptions FormulaOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public sealed record SaveResult(bool Saved, string? Error, string Revision)
    {
        public CellWriteBaseline? CellBaseline { get; init; }
        public CellWriteBaseline? CommittedDocumentBaseline { get; init; }
        public UndoSnapshot? CellBefore { get; init; }
        public UndoSnapshot? CellAfter { get; init; }
        public bool MergedConcurrentChanges { get; init; }
        public bool IsolatedCellConflict { get; init; }
        // Populated only by a confirmed batch insert, in source row/child order.
        public IReadOnlyList<long> InsertedPositionIds { get; init; } = Array.Empty<long>();
        public static SaveResult Fail(string error, string revision) => new(false, error, revision);
    }

    // Revalidate schema on each logical open. A release can change it during the lifetime of a client.

    public static SqlConnection Open(string connectionString)
    {
        var builder = BuildGuardedConnectionString(connectionString);
        var conn = new SqlConnection(builder.ConnectionString);
        try
        {
            // Open itself may throw (login, timeout, network). Own the connection
            // until all validation has succeeded and ownership passes to the caller.
            using var openTiming = StartupTrace.Measure("sql_guarded_open_transport");
            conn.Open();
            openTiming?.Dispose();
            using var validationTiming = StartupTrace.Measure("sql_guarded_open_validation");
            GmcSmeta.Core.Demo.DemoMode.VerifyDatabase(conn);
            SqlSchemaCompatibility.RejectProduction(conn.Database, builder.DataSource);
            if (SqlSchemaCompatibility.IsLocalTestCutover(conn.Database, builder.DataSource))
            {
                using var identity = conn.CreateCommand();
                identity.CommandText = "SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ComputerNamePhysicalNetBIOS'))";
                var machine = Convert.ToString(identity.ExecuteScalar(), CultureInfo.InvariantCulture);
                if (!string.Equals(machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Исключение Cutover действует только на локальном SQL Server этого компьютера.");
            }
            var approvedCutover = SqlSchemaCompatibility.IsApprovedCutover(conn.Database, builder.DataSource);
            if (approvedCutover)
            {
                using var identity = conn.CreateCommand();
                identity.CommandText = CutoverIdentitySql;
                identity.Parameters.Add("@transport", SqlDbType.NVarChar, 30).Value =
                    SqlSchemaCompatibility.IsNetworkCutover(conn.Database, builder.DataSource) ? "TCP" : "Shared memory";
                if (SqlInteger.RequireInt32(identity.ExecuteScalar()) != 1)
                    throw new InvalidOperationException("Подключение открыло другой экземпляр SQL Server или транспорт.");
            }
            // Preview must be verified on EVERY connection; never cache a read-only check.
            var preview = SqlSchemaCompatibility.IsPreviewDatabase(conn.Database)
                || SqlSchemaCompatibility.IsOrdinarySchema31TestDatabase(conn.Database, builder.DataSource)
                || SqlSchemaCompatibility.IsAgreementTestDatabase(conn.Database, builder.DataSource);
            using var cmd = conn.CreateCommand();
            if (preview || approvedCutover || SqlSchemaCompatibility.OrdinarySchema31Enabled)
            {
                cmd.CommandText = PreviewValidationSql;
                using var reader = cmd.ExecuteReader();
                if (!reader.Read()) throw new InvalidOperationException("Не удалось проверить тестовую базу.");
                ValidatePreviewResult(reader, conn.Database, builder.DataSource);
            }
            else
            {
                cmd.CommandText = SchemaVersionSql;
                var version = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                SqlSchemaCompatibility.Validate(version, conn.Database, null, false, builder.DataSource);
            }
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    internal const string RevisionSql = "SELECT [value] FROM dbo.meta WHERE [key] = N'rev'";

    public static string Revision(DbConnection conn)
    {
        SqlWriteClientAdmission.RequireLegacyProcess();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = SqlWriteClientAdmission.LegacyRevisionSql;
        return SqlWriteClientAdmission.DecodeLegacyRevision(cmd.ExecuteScalar());
    }

    /// <summary>Read the same global revision, with cancellation of the SQL command.</summary>
    public static async Task<string> RevisionAsync(DbConnection conn, System.Threading.CancellationToken token,
        DbTransaction? transaction = null)
    {
        token.ThrowIfCancellationRequested();
        SqlWriteClientAdmission.RequireLegacyProcess();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = SqlWriteClientAdmission.LegacyRevisionSql;
        var value = await cmd.ExecuteScalarAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return SqlWriteClientAdmission.DecodeLegacyRevision(value);
    }

    /// <summary>Open a guarded SQL connection with cancellation through login and schema checks.</summary>
    public static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var builder = BuildGuardedConnectionString(connectionString);
        var conn = new SqlConnection(builder.ConnectionString);
        try
        {
            // Open itself may throw (login, timeout, network). Own the connection
            // until all validation has succeeded and ownership passes to the caller.
            using var openTiming = StartupTrace.MeasureElapsed("sql_guarded_open_transport");
            await conn.OpenAsync(token).ConfigureAwait(false);
            openTiming?.Dispose();
            using var validationTiming = StartupTrace.MeasureElapsed("sql_guarded_open_validation");
            await GmcSmeta.Core.Demo.DemoMode.VerifyDatabaseAsync(conn, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            SqlSchemaCompatibility.RejectProduction(conn.Database, builder.DataSource);
            if (SqlSchemaCompatibility.IsLocalTestCutover(conn.Database, builder.DataSource))
            {
                using var identity = conn.CreateCommand();
                identity.CommandText = "SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ComputerNamePhysicalNetBIOS'))";
                var machine = Convert.ToString(await identity.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture);
                if (!string.Equals(machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Исключение Cutover действует только на локальном SQL Server этого компьютера.");
            }
            var approvedCutover = SqlSchemaCompatibility.IsApprovedCutover(conn.Database, builder.DataSource);
            if (approvedCutover)
            {
                using var identity = conn.CreateCommand();
                identity.CommandText = CutoverIdentitySql;
                identity.Parameters.Add("@transport", SqlDbType.NVarChar, 30).Value =
                    SqlSchemaCompatibility.IsNetworkCutover(conn.Database, builder.DataSource) ? "TCP" : "Shared memory";
                if (Convert.ToInt32(await identity.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException("Подключение открыло другой экземпляр SQL Server или транспорт.");
            }
            // Preview must be verified on EVERY connection; never cache a read-only check.
            var preview = SqlSchemaCompatibility.IsPreviewDatabase(conn.Database)
                || SqlSchemaCompatibility.IsOrdinarySchema31TestDatabase(conn.Database, builder.DataSource)
                || SqlSchemaCompatibility.IsAgreementTestDatabase(conn.Database, builder.DataSource);
            token.ThrowIfCancellationRequested();
            using var cmd = conn.CreateCommand();
            if (preview || approvedCutover || SqlSchemaCompatibility.OrdinarySchema31Enabled)
            {
                cmd.CommandText = PreviewValidationSql;
                using var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
                if (!await reader.ReadAsync(token).ConfigureAwait(false)) throw new InvalidOperationException("Не удалось проверить тестовую базу.");
                token.ThrowIfCancellationRequested();
                ValidatePreviewResult(reader, conn.Database, builder.DataSource);
            }
            else
            {
                cmd.CommandText = SchemaVersionSql;
                var version = Convert.ToString(await cmd.ExecuteScalarAsync(token).ConfigureAwait(false), CultureInfo.InvariantCulture);
                token.ThrowIfCancellationRequested();
                SqlSchemaCompatibility.Validate(version, conn.Database, null, false, builder.DataSource);
            }
            token.ThrowIfCancellationRequested();
            return conn;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    private static SqlConnectionStringBuilder BuildGuardedConnectionString(string connectionString)
    {
        if (GmcSmeta.Core.Demo.DemoMode.OwnedShellActive)
            throw new InvalidOperationException("The legacy SQL opener is unavailable in the owned S-01 shell.");
        var builder = new SqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = "GMC-Smeta C# Pilot",
            ConnectTimeout = 5,
        };
        GmcSmeta.Core.Demo.DemoMode.ValidateConnection(builder, Environment.GetCommandLineArgs().Skip(1));
        if (string.IsNullOrWhiteSpace(builder.InitialCatalog) ||
            builder.InitialCatalog.Equals("master", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Выбери конкретную тестовую базу SQL Server, не master.");
        SqlSchemaCompatibility.RejectProduction(builder.InitialCatalog, builder.DataSource);
        if (SqlSchemaCompatibility.IsNetworkCutover(builder.InitialCatalog, builder.DataSource))
        {
            if (!builder.IntegratedSecurity || builder.TrustServerCertificate ||
                !string.IsNullOrWhiteSpace(builder.ServerCertificate) ||
                !string.IsNullOrWhiteSpace(builder.HostNameInCertificate) ||
                builder.Encrypt != SqlConnectionEncryptOption.Mandatory)
                throw new InvalidOperationException("Рабочий SQL Server по сети требует вход Windows и проверяемый TLS.");
            builder.ConnectTimeout = 20;
        }
        if (SqlSchemaCompatibility.IsWriteTestDatabase(builder.InitialCatalog))
            throw new InvalidOperationException("Специальная база теста записи v31 недоступна обычному приложению.");
        return builder;
    }

    private const string CutoverIdentitySql = """
        SELECT CASE WHEN CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')) = N'DIMA\SQLEXPRESS'
                    AND CONVERT(nvarchar(30), CONNECTIONPROPERTY('net_transport')) = @transport
                    THEN 1 ELSE 0 END
        """;

    internal const string SchemaVersionSql =
        "SET QUOTED_IDENTIFIER ON; SELECT [value] FROM dbo.meta WHERE [key] = N'schema_version'";

    // Read the version and the existing mandatory compatibility checks in
    // one statement on every logical open. Never cache approval or identity.
    private const string PreviewValidationSql = """
                    SET QUOTED_IDENTIFIER ON;
                    SELECT (SELECT [value] FROM dbo.meta WHERE [key]=N'schema_version'),
                    CONVERT(nvarchar(32), DATABASEPROPERTYEX(DB_NAME(), 'Updateability')),
                    CASE WHEN COL_LENGTH(N'dbo.contracts', N'discount_percent') IS NOT NULL
                          AND COL_LENGTH(N'dbo.acts', N'discount_percent') IS NOT NULL
                          AND COL_LENGTH(N'dbo.acts', N'section_amounts_json') IS NOT NULL
                          AND COL_LENGTH(N'dbo.acts', N'discount_override') IS NOT NULL
                          AND COL_LENGTH(N'dbo.acts', N'manual_total_cents') IS NOT NULL
                          AND ((SELECT CONVERT(nvarchar(32),[value]) FROM dbo.meta WHERE [key]=N'schema_version')<>N'32'
                            OR (OBJECT_ID(N'dbo.agreements',N'U') IS NOT NULL AND OBJECT_ID(N'dbo.agreement_files',N'U') IS NOT NULL
                                AND COL_LENGTH(N'dbo.contracts',N'agreement_id') IS NOT NULL AND COL_LENGTH(N'dbo.agreements',N'contractor_full') IS NOT NULL
                                AND EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'agr10_schema_manifest' AND [value]=N'AGR10-expand-1')))
                         THEN 1 ELSE 0 END
                    """
        ;

    internal static void ValidatePreviewResult(IDataRecord reader, string database, string dataSource) =>
        SqlSchemaCompatibility.Validate(
            Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture), database,
            Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture) == 1, dataSource);

    /// <summary>Save a single cell, including text and catalog bookkeeping, in one SQL transaction.</summary>
    public static SaveResult SaveCell(string connectionString, long positionId, string field,
                                      string input, string expectedRevision, long? expectedContractId = null,
                                      CellWriteBaseline? baseline = null, bool afterIsolatedConflict = false,
                                      CellWriteBaseline? currentDocument = null, string? currentDocumentRevision = null)
    {
        if (afterIsolatedConflict && (baseline is null || !CellWriteBaseline.SupportsQueueContinuation(field)))
            return SaveResult.Fail("Нет исходных данных для продолжения очереди.", expectedRevision);
        if (positionId <= 0 || expectedContractId is <= 0)
            return SaveResult.Fail("Некорректная позиция или договор.", expectedRevision);
        if (field is "area_manual" or "basis")
            return SaveSpecialCell(connectionString, positionId, field, input, expectedRevision, expectedContractId, baseline);
        var problem = ValidateCellInput(field, input, out var numeric, out var trimmed, out var value);
        if (problem is not null) return SaveResult.Fail(problem, expectedRevision);
        SqlServerWorkspace.RequirePilotDatabase(connectionString);

        using var operation = StartupTrace.BeginOperation();
        using var conn = Open(connectionString);
        using var transactionTiming = StartupTrace.Measure("save_cell_serializable_transaction");
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        string? currentRev;
        using (StartupTrace.Measure("save_cell_revision_lock"))
            currentRev = LockRevision(conn, tx);
        if (currentRev is null)
            return SaveResult.Fail("Нет метки ревизии в SQL Server.", expectedRevision);
        var merged = !string.Equals(currentRev, expectedRevision, StringComparison.Ordinal);
        CellWriteBaseline? before = null;
        if (baseline is not null && CellWriteBaseline.Supports(field))
        {
            // Keep the original queued comparison baseline separate from the
            // authoritative document image. Only the locked revision can certify reuse.
            var fenced = FreshImage(currentDocument, currentDocumentRevision, baseline.ContractId, currentRev);
            var conflict = CheckCellBaseline(conn, tx, baseline, positionId, expectedContractId,
                field, input, currentRev, out before, afterIsolatedConflict, current: fenced);
            if (conflict is not null) return conflict;
        }
        else if (merged)
            return SaveResult.Fail("Данные на сервере изменились. Смета будет перечитана; повтори правку.", currentRev);

        var saved = SaveCellCore(conn, tx, positionId, expectedContractId, field, input, numeric, trimmed, value,
            currentRev, out var changed);
        if (!saved.Saved) return saved;
        if (!changed)
        {
            using (StartupTrace.Measure("save_cell_commit")) tx.Commit();
            return saved with { CellBaseline = baseline, CommittedDocumentBaseline = before, MergedConcurrentChanges = merged };
        }
        var identity = $"{Environment.UserName}@{Environment.MachineName}#{Environment.ProcessId}";
        var newRev = $"{identity}|{Guid.NewGuid():N}|{DateTime.Now:HH:mm:ss}";
        using (var updateRev = new SqlCommand(
            "UPDATE dbo.meta SET [value]=@revision WHERE [key]=N'rev'", conn, tx))
        {
            updateRev.Parameters.Add("@revision", SqlDbType.NVarChar, -1).Value = newRev;
            if (updateRev.ExecuteNonQuery() != 1)
                throw new DBConcurrencyException("Пропала строка ревизии meta.rev.");
        }
        var after = before is null ? null : ReadCellReceiptBaseline(conn, tx, before, positionId, field);
        // Build the complete receipt before COMMIT. A local projection or
        // serialization failure must roll back, not masquerade as an unknown
        // outcome of a transaction that has already committed.
        var receipt = new SaveResult(true, null, newRev)
        {
            CellBaseline = after is null ? null : baseline!.MatchesDocument(before) ? after : baseline.Advance(after, positionId, field),
            CommittedDocumentBaseline = after,
            CellBefore = before?.Snapshot, CellAfter = after?.Snapshot,
            MergedConcurrentChanges = merged
        };
        using (StartupTrace.Measure("save_cell_commit")) tx.Commit();
        return receipt;
    }


    internal static string? ValidateCellInput(string field, string input,
        out bool numeric, out string trimmed, out decimal? value)
    {
        numeric = field is "qty" or "price" or "purchase_price" or "work_price";
        trimmed = (input ?? "").Trim();
        value = null;
        var textual = field is "name" or "unit" or "note";
        if (!numeric && !textual)
            return "Эта колонка пока не перенесена для SQL Server.";

        if (numeric)
        {
            value = trimmed.Length == 0 ? null : NumberText.Parse(trimmed);
            if (trimmed.Length > 0 && value is null)
                return "Недопустимое число или формула: " + trimmed;
            if (value < 0)
                return "Отрицательное значение недопустимо.";
            if (value is null && field != "purchase_price") value = 0m;
        }
        if (field == "unit" && trimmed.Length > 32)
            return "Единица измерения длиннее 32 символов.";

        return null;
    }

    // Caller owns transaction and revision. No COMMIT or revision bump inside this
    // method: multi-row cost operations can reuse the exact single-cell semantics.
    internal static SaveResult SaveCellCore(SqlConnection conn, SqlTransaction tx,
        long positionId, long? expectedContractId, string field, string input,
        bool numeric, string trimmed, decimal? value, string currentRev, out bool changed,
        ICollection<long>? linkedPriceSources = null, IDictionary<long, long?>? assignedCatalogs = null,
        (SqlWriteValue Value, SqlWriteValue Formula)? scopedQuantity = null,
        IDictionary<long, SqlWriteValue>? assignedCatalogKeys = null, long? requiredCatalogId = null,bool requireNewCatalog=false)
    {
        changed = false;
        if(requireNewCatalog&&(field!="name"||numeric||expectedContractId is null||assignedCatalogs is null||assignedCatalogKeys is null||
            requiredCatalogId is not null||tx.IsolationLevel!=IsolationLevel.ReadCommitted))
            throw new ArgumentException("Exact owned new catalog name required.",nameof(requireNewCatalog));
        if (scopedQuantity is not null && field != "qty") throw new ArgumentException("Quantity override requires qty.");
        using var read = new SqlCommand(
            "SELECT p.qty, p.price, p.purchase_price, p.formulas, c.locked, c.id, c.object_id, " +
            "       c.name, sy.name, p.name, p.unit, p.note, p.work_price, c.smr_mode, " +
            "CASE WHEN " + SqlServerWorkspace.KpArchiveExistsForContractSql + " THEN 1 ELSE 0 END,p.parent_id " +
            "FROM dbo.positions p WITH (UPDLOCK, HOLDLOCK) " +
            "JOIN dbo.systems sy ON sy.id = p.system_id JOIN dbo.contracts c ON c.id = sy.contract_id " +
            "JOIN dbo.objects o ON o.id=c.object_id " +
            "WHERE p.id = @id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", conn, tx);
        read.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
        decimal? oldNumber;
        string? oldFormulas;
        bool locked, archivedKp, hasParent;
        long contractId, objectId;
        string title, systemName, positionName, oldUnit, oldNote;
        using (var r = read.ExecuteReader())
        {
            if (!r.Read()) return SaveResult.Fail("Позиция удалена на сервере.", currentRev);
            var index = field switch { "qty" => 0, "price" => 1, "purchase_price" => 2, _ => 12 };
            oldNumber = !numeric || r.IsDBNull(index) ? null :
                Convert.ToDecimal(r.GetValue(index), CultureInfo.InvariantCulture);
            oldFormulas = r.IsDBNull(3) ? null : r.GetString(3);
            locked = !r.IsDBNull(4) && Convert.ToBoolean(r.GetValue(4), CultureInfo.InvariantCulture);
            contractId = Convert.ToInt64(r.GetValue(5), CultureInfo.InvariantCulture);
            objectId = Convert.ToInt64(r.GetValue(6), CultureInfo.InvariantCulture);
            title = r.IsDBNull(7) ? "" : r.GetString(7);
            systemName = r.IsDBNull(8) ? "" : r.GetString(8);
            positionName = r.IsDBNull(9) ? "" : r.GetString(9);
            oldUnit = r.IsDBNull(10) ? "" : r.GetString(10);
            oldNote = r.IsDBNull(11) ? "" : r.GetString(11);
            archivedKp = SqlFlag.Read(r, 14);
            hasParent = !r.IsDBNull(15);
        }
        if (expectedContractId.HasValue && contractId != expectedContractId.Value)
            return SaveResult.Fail("Позиция не принадлежит этому договору.", currentRev);
        if (archivedKp)
            return SaveResult.Fail("КП в архиве. Сначала верните его в работу.", currentRev);
        if (locked && field != "purchase_price")
            return SaveResult.Fail("Документ подписан; менять цены и количество нельзя.", currentRev);

        var oldText = field switch { "name" => positionName, "unit" => oldUnit, "note" => oldNote, _ => "" };
        JsonObject? formulas = null;
        string? newFormulas = null;
        if (numeric)
        {
            try
            {
                formulas = string.IsNullOrWhiteSpace(oldFormulas) ? new JsonObject() :
                    JsonNode.Parse(oldFormulas) as JsonObject ?? throw new FormatException("Некорректный JSON формул.");
            }
            catch (Exception ex) when (ex is JsonException or FormatException)
            {
                return SaveResult.Fail("Нельзя безопасно обновить сохранённые формулы: " + ex.Message, currentRev);
            }
            var formulaText = NumberText.FormulaText(input);
            if (formulaText is null) formulas.Remove(field);
            else formulas[field] = formulaText;
            newFormulas = formulas.ToJsonString(FormulaOptions);
            if (scopedQuantity is { } quantity)
                newFormulas = (string?)SqlFormulaKeyEvidence.Patch(SqlWriteValue.From(oldFormulas), "qty",
                    SqlFormulaKeyEvidence.Read(SqlWriteValue.From(oldFormulas), "qty"), quantity.Formula).Value;
            if (oldNumber == value && JsonEquivalent(oldFormulas, newFormulas))
            {
                return new SaveResult(true, null, currentRev);
            }
        }
        else if (string.Equals(oldText, trimmed, StringComparison.Ordinal))
        {
            return new SaveResult(true, null, currentRev);
        }

        long? catalogId = null;
        if (field is "name" or "unit")
        {
            var newName = field == "name" ? trimmed : positionName;
            var newUnit = field == "unit" ? trimmed : oldUnit;
            if (!string.IsNullOrWhiteSpace(newName))
            {
                var key = Catalog.Key(newName, newUnit);
                if (key.Length > 600)
                    return SaveResult.Fail("Слишком длинное название для справочника.", currentRev);
                catalogId = ResolveCellCatalog(conn, tx, key, newName, newUnit, owned: assignedCatalogs is not null,
                    resolvedKeys: assignedCatalogKeys, requiredId: requiredCatalogId,requireNew:requireNewCatalog);
            }
        }

        // Field is hard-coded by the whitelist above; never interpolate arbitrary user input.
        using (var update = new SqlCommand(numeric
            ? $"UPDATE dbo.positions SET [{field}]=@v, formulas=@formulas WHERE id=@id"
            : field == "note"
                ? "UPDATE dbo.positions SET note=@v WHERE id=@id"
                : $"UPDATE dbo.positions SET [{field}]=@v, catalog_item_id=@catalog WHERE id=@id", conn, tx))
        {
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
            if (numeric)
            {
                update.Parameters.Add("@v", SqlDbType.Float).Value = scopedQuantity is { } nativeQuantity
                    ? nativeQuantity.Value.Value ?? DBNull.Value
                    : value is null ? DBNull.Value : (object)(double)value.Value;
                update.Parameters.Add("@formulas", SqlDbType.NVarChar, -1).Value = (object?)newFormulas ?? DBNull.Value;
            }
            else
            {
                update.Parameters.Add("@v", SqlDbType.NVarChar, field == "unit" ? 32 : -1).Value = trimmed;
                if (field != "note")
                    update.Parameters.Add("@catalog", SqlDbType.BigInt).Value =
                        catalogId is null ? DBNull.Value : (object)catalogId.Value;
            }
            if (update.ExecuteNonQuery() != 1)
                throw new DBConcurrencyException("Позиция исчезла во время записи.");
        }

        if (field is "name" or "unit" && assignedCatalogs is not null)
            assignedCatalogs.Add(positionId, catalogId);

        if (field == "price")
        {
            using var acts = new SqlCommand(
                "UPDATE dbo.act_lines SET price=@v WHERE position_id=@id " +
                "AND act_id IN (SELECT id FROM dbo.acts WHERE signed=0)", conn, tx);
            acts.Parameters.Add("@v", SqlDbType.Float).Value = (double)(value ?? 0m);
            acts.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
            acts.ExecuteNonQuery();
            if (oldNumber != value)
            {
                if (linkedPriceSources is null)
                    SqlServerStages.RefreshLinkedPrices(conn, tx, contractId, [positionId]);
                else
                    linkedPriceSources.Add(positionId);
            }
        }

        // Scoped writers verify the final native parent; the held source row
        // cannot be reparented by a peer, and this DML does not assign parent_id.
        // Keep the post-write lookup for children and unscoped/legacy writers.
        bool scopedArea = assignedCatalogs is not null || scopedQuantity is not null;
        if ((hasParent || !scopedArea) && field is ("qty" or "name" or "unit"))
            RefreshAreaParent(conn, tx, positionId, contractId, objectId, title, systemName, scoped: scopedArea);

        if (field == "work_price")
        {
            using var acts = new SqlCommand(
                "UPDATE dbo.act_lines SET work_price=@v WHERE position_id=@id " +
                "AND act_id IN (SELECT id FROM dbo.acts WHERE signed=0)", conn, tx);
            acts.Parameters.Add("@v", SqlDbType.Float).Value = (double)(value ?? 0m);
            acts.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
            acts.ExecuteNonQuery();
            SyncActWork(conn, tx, TouchedUnsignedActs(conn, tx, positionId, contractId));
        }

        using (var log = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'position',@id,N'update',@details,@contract,@object)", conn, tx))
        {
            log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
            log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            log.Parameters.Add("@id", SqlDbType.BigInt).Value = positionId;
            var before = numeric ? oldNumber?.ToString(CultureInfo.InvariantCulture) ?? "" : oldText;
            var after = numeric ? value?.ToString(CultureInfo.InvariantCulture) ?? "" : trimmed;
            log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                title+CellUpdateAuditSeparator+systemName+CellUpdateAuditSeparator+CellUpdateAuditTail(positionName,field,before,after);
            log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
            log.ExecuteNonQuery();
        }
        changed = true;
        return new SaveResult(true, null, currentRev);
    }

    // Common audit wording for ordinary inline writes and their bounded
    // statement-preserving group variant. The latter reads actual owner and
    // section names on the server immediately before each UPDATE.
    internal const string CellUpdateAuditSeparator=" / ";
    internal static string CellUpdateAuditTail(string positionName,string field,string before,string after) =>
        $"{positionName}: {field}: «{before}» → «{after}»";

    // Caller owns the existing transaction. Legacy retains its two-command
    // lookup-or-insert; scoped requires an exact unique leading key and uses
    // OUTPUT INTO, which remains valid for a guarded business table.
    internal static long ResolveCellCatalog(SqlConnection conn, SqlTransaction tx, string key, string name, string unit,
        bool owned = false, IDictionary<long, SqlWriteValue>? resolvedKeys = null, long? requiredId = null,bool requireNew=false)
    {
        if (requiredId.HasValue && (!owned || requiredId<=0))
            throw new ArgumentException("Expected an owned catalog binding.",nameof(requiredId));
        if(requireNew&&(!owned||requiredId.HasValue||resolvedKeys is null||tx.IsolationLevel!=IsolationLevel.ReadCommitted))
            throw new ArgumentException("Exact owned absent catalog key required.",nameof(requireNew));
        const string RequireUniqueKeySql = """
            IF NOT EXISTS(SELECT 1 FROM sys.indexes i
               JOIN sys.index_columns ix ON ix.object_id=i.object_id AND ix.index_id=i.index_id AND ix.key_ordinal=1
               JOIN sys.columns col ON col.object_id=ix.object_id AND col.column_id=ix.column_id
               WHERE i.object_id=OBJECT_ID(N'dbo.catalog_items',N'U') AND i.type IN(1,2)
                 AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                 AND i.ignore_dup_key=0 AND col.name=N'key' AND col.system_type_id=TYPE_ID(N'nvarchar')
                 AND col.user_type_id=col.system_type_id AND col.max_length=1200 AND col.is_nullable=0
                 AND NOT EXISTS(SELECT 1 FROM sys.index_columns tail WHERE tail.object_id=i.object_id
                   AND tail.index_id=i.index_id AND tail.key_ordinal>1))
               THROW 51006,'Native unique catalog key required',1;
            """;
        using (var catalog = new SqlCommand((owned ? RequireUniqueKeySql : "") +
            "SELECT id" + (resolvedKeys is null ? "" : ",[key]") + " FROM dbo.catalog_items WITH (UPDLOCK,HOLDLOCK" +
            (owned ? ",FORCESEEK" : "") + ") WHERE [key]=@key;", conn, tx))
        {
            catalog.Parameters.Add("@key", SqlDbType.NVarChar, 600).Value = key;
            if (owned)
            {
                using var reader = catalog.ExecuteReader();
                var found = reader.Read() ? SqlInteger.ReadInt64(reader, 0) : (long?)null;
                var nativeKey = found.HasValue && resolvedKeys is not null ? SqlWriteValue.From(reader.GetString(1)) : null;
                if (found is <= 0 || found.HasValue && reader.Read() || reader.NextResult())
                    throw new InvalidDataException("Ambiguous native catalog key.");
                // The new-key writer already holds the named absent range. Recheck
                // here as well: finding any row is never permission to reuse it.
                if(requireNew&&found.HasValue)
                    throw new SqlWriteDependencyException("New catalog key is no longer absent.");
                // A spelling-only handoff may neither create a catalog item nor relink the position.
                // Compare under the same unique-key lock used by normal name/unit saves.
                if (requiredId.HasValue && found!=requiredId)
                    throw new SqlWriteDependencyException("Изменилась привязка позиции к справочнику.");
                if (found is long id)
                {
                    RememberKey(id, nativeKey);
                    return id;
                }
            }
            else if (catalog.ExecuteScalar() is { } found && found is not DBNull)
                return Convert.ToInt64(found, CultureInfo.InvariantCulture);
        }

        using var insert = new SqlCommand(owned
            ? "DECLARE @created TABLE(id bigint NOT NULL PRIMARY KEY); " +
              "INSERT INTO dbo.catalog_items ([key],name,unit) OUTPUT inserted.id INTO @created " +
              "VALUES (@key,@name,@unit); SELECT id FROM @created;"
            : "INSERT INTO dbo.catalog_items ([key],name,unit) OUTPUT INSERTED.id VALUES (@key,@name,@unit)", conn, tx);
        insert.Parameters.Add("@key", SqlDbType.NVarChar, 600).Value = key;
        insert.Parameters.Add("@name", SqlDbType.NVarChar, -1).Value = name;
        insert.Parameters.Add("@unit", SqlDbType.NVarChar, 32).Value = unit;
        if (!owned) return SqlInteger.RequireInt64(insert.ExecuteScalar());
        using var created = insert.ExecuteReader();
        var result = created.Read() ? SqlInteger.ReadInt64(created, 0) : 0L;
        if (result <= 0 || created.Read() || created.NextResult())
            throw new InvalidDataException("Missing exact catalog identity.");
        RememberKey(result, SqlWriteValue.From(key));
        return result;

        void RememberKey(long id, SqlWriteValue? nativeKey)
        {
            if (resolvedKeys is null || nativeKey is null) return;
            if (resolvedKeys.TryGetValue(id, out var previous) && !previous.Equals(nativeKey))
                throw new DBConcurrencyException("Изменился выбранный ключ каталога.");
            resolvedKeys[id] = nativeKey;
        }
    }

    /// <summary>Неподписанные акты, содержащие строку (для пересчёта СМР «по поз.»).</summary>
    internal static List<long> TouchedUnsignedActs(SqlConnection conn, SqlTransaction tx,
        long positionId, long contractId) =>
        TouchedUnsignedActs(conn, tx, new[] { positionId }, contractId);

    internal static List<long> TouchedUnsignedActs(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<long> positionIds, long contractId)
    {
        var ids = new List<long>();
        if (positionIds.Count == 0) return ids;
        if (positionIds.Count > 500) throw new ArgumentOutOfRangeException(nameof(positionIds));
        using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
        cmd.Parameters.Add("@cid", SqlDbType.BigInt).Value = contractId;
        var names = new string[positionIds.Count];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = "@p" + i.ToString(CultureInfo.InvariantCulture);
            cmd.Parameters.Add(names[i], SqlDbType.BigInt).Value = positionIds[i];
        }
        cmd.CommandText = "SELECT DISTINCT act_id FROM dbo.act_lines WHERE position_id IN (" +
            string.Join(",", names) + ") AND act_id IN " +
            "(SELECT id FROM dbo.acts WHERE contract_id=@cid AND signed=0)";
        using var r = cmd.ExecuteReader();
        while (r.Read())
            ids.Add(Convert.ToInt64(r.GetValue(0), CultureInfo.InvariantCulture));
        return ids;
    }

    /// <summary>
    /// СМР «по позициям» (acts.sync_work): у неподписанных актов смр-сумма — работы их строк.
    /// Округление каждой строки и суммы — как Python round (half-even).
    /// </summary>
    // One deterministic calculation for the ordinary SQL sync and scoped
    // exact receipt planning. Callers supply rows in stable position order.
    internal static double CalculateActWork(IEnumerable<(double Qty,double WorkPrice)> lines)
    {
        double sum=0;
        foreach(var (qty,work) in lines) sum+=FinanceReader.PythonRound(qty*work);
        return FinanceReader.PythonRound(sum);
    }

    internal static void SyncActWork(SqlConnection conn, SqlTransaction tx, IEnumerable<long> actIds)
    {
        foreach (var actId in actIds.Distinct())
        {
            double amount;
            // Keep the original line scan and Python per-line/final rounding.
            // Read the mode and its conditional lines in one provider command;
            // the binary/length check preserves the exact C# "pos" comparison.
            using (var read = new SqlCommand("""
                DECLARE @mode nvarchar(max);
                SELECT @mode=c.smr_mode FROM dbo.acts a JOIN dbo.contracts c ON c.id=a.contract_id
                    WHERE a.id=@id AND a.signed=0;
                SELECT @mode;
                IF @mode COLLATE Latin1_General_100_BIN2=N'pos' AND DATALENGTH(@mode)=DATALENGTH(N'pos')
                    SELECT qty, work_price FROM dbo.act_lines WHERE act_id=@id ORDER BY position_id,id;
                """, conn, tx))
            {
                read.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
                using var r = read.ExecuteReader();
                if (!r.Read()) throw new InvalidDataException("Missing act work mode result.");
                var positional = !r.IsDBNull(0) && r.GetString(0) == "pos";
                if (r.Read() || r.NextResult() != positional)
                    throw new InvalidDataException("Unexpected act work mode result.");
                if (!positional) continue;
                amount=CalculateActWork(ReadRows());
                if (r.NextResult()) throw new InvalidDataException("Unexpected act work lines result.");

                IEnumerable<(double Qty,double WorkPrice)> ReadRows()
                {
                    while(r.Read())
                        yield return (r.IsDBNull(0)?0d:Convert.ToDouble(r.GetValue(0),CultureInfo.InvariantCulture),
                            r.IsDBNull(1)?0d:Convert.ToDouble(r.GetValue(1),CultureInfo.InvariantCulture));
                }
            }
            using var update = new SqlCommand(
                "UPDATE dbo.acts SET smr_amount=@v WHERE id=@id AND signed=0", conn, tx);
            update.Parameters.Add("@v", SqlDbType.Float).Value = amount;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = actId;
            if (SqlDmlCount.Execute(update) != 1)
                throw new DBConcurrencyException("Акт изменился во время пересчёта СМР.");
        }
    }

    /// <summary>
    /// Одна цена работы для выделенных строк (kp_editor.set_work_selected): сброс формулы
    /// work_price, запись цены, синхронизация строк неподписанных актов и их СМР. Меняются
    /// только верхние строки; подписанные документы пропускаются; журнал — по записи на
    /// позицию, как update_position. Возвращает число изменённых позиций.
    /// </summary>
    public sealed record WorkPriceBatchResult(int Updated, string Revision);

    /// <summary>
    /// Set a batch of per-position work prices atomically in one SQL Server
    /// contract. Reject foreign, missing, locked or component positions instead
    /// of silently skipping them. Return the revision from the committed
    /// transaction so the WPF editor can immediately queue its next edit.
    /// </summary>
    public static WorkPriceBatchResult SetWorkPrice(string connectionString, long contractId,
        IReadOnlyList<long> positionIds, decimal value, string expectedRevision)
    {
        WorkPriceBatchPolicy.ValidateSelection(contractId, positionIds, value);

        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var revision = LockRevision(conn, tx);
        if (revision is null)
            throw new InvalidOperationException("Нет метки ревизии в SQL Server.");
        if (!string.Equals(revision, expectedRevision, StringComparison.Ordinal))
            throw new DBConcurrencyException("Данные на сервере изменились. Обнови смету и повтори.");

        var touchedActs = new HashSet<long>();
        var changed = 0;
        foreach (var id in positionIds)
        {
            string oldFormulas, title, systemName, positionName;
            decimal oldPrice;
            long actualContractId, objectId;
            bool isTop, locked;
            string smrMode;
            using (var read = new SqlCommand(
                "SELECT p.formulas,p.work_price,p.parent_id,c.locked,c.id,c.name," +
                "sy.name,p.name,c.object_id,c.smr_mode " +
                "FROM dbo.positions p WITH (UPDLOCK,HOLDLOCK) " +
                "JOIN dbo.systems sy ON sy.id=p.system_id " +
                "JOIN dbo.contracts c ON c.id=sy.contract_id WHERE p.id=@id", conn, tx))
            {
                read.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                using var row = read.ExecuteReader();
                if (!row.Read())
                    throw new DBConcurrencyException("Одна из выделенных позиций удалена. Вся операция отменена.");
                oldFormulas = row.IsDBNull(0) ? "" : row.GetString(0);
                oldPrice = row.IsDBNull(1) ? 0m :
                    Convert.ToDecimal(row.GetValue(1), CultureInfo.InvariantCulture);
                isTop = row.IsDBNull(2);
                locked = !row.IsDBNull(3) &&
                    Convert.ToBoolean(row.GetValue(3), CultureInfo.InvariantCulture);
                actualContractId = Convert.ToInt64(row.GetValue(4), CultureInfo.InvariantCulture);
                title = row.IsDBNull(5) ? "" : row.GetString(5);
                systemName = row.IsDBNull(6) ? "" : row.GetString(6);
                positionName = row.IsDBNull(7) ? "" : row.GetString(7);
                objectId = Convert.ToInt64(row.GetValue(8), CultureInfo.InvariantCulture);
                smrMode = row.IsDBNull(9) ? "" : row.GetString(9);
            }
            WorkPriceBatchPolicy.EnsureWritable(contractId, actualContractId,
                isTop, locked, smrMode);

            JsonObject formulas;
            try
            {
                formulas = string.IsNullOrWhiteSpace(oldFormulas) ? new JsonObject() :
                    JsonNode.Parse(oldFormulas) as JsonObject ??
                    throw new FormatException("Некорректный JSON формул.");
            }
            catch (Exception ex) when (ex is JsonException or FormatException)
            {
                throw new InvalidOperationException(
                    "Нельзя безопасно обновить формулы позиции: " + ex.Message, ex);
            }
            formulas.Remove("work_price");
            using (var update = new SqlCommand(
                "UPDATE dbo.positions SET work_price=@v,formulas=@formulas WHERE id=@id",
                conn, tx))
            {
                update.Parameters.Add("@v", SqlDbType.Float).Value = (double)value;
                update.Parameters.Add("@formulas", SqlDbType.NVarChar, -1).Value =
                    formulas.ToJsonString(FormulaOptions);
                update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                if (update.ExecuteNonQuery() != 1)
                    throw new DBConcurrencyException("Позиция исчезла во время записи. Вся операция отменена.");
            }
            using (var acts = new SqlCommand(
                "UPDATE dbo.act_lines SET work_price=@v WHERE position_id=@id " +
                "AND act_id IN (SELECT id FROM dbo.acts WHERE signed=0)", conn, tx))
            {
                acts.Parameters.Add("@v", SqlDbType.Float).Value = (double)value;
                acts.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                acts.ExecuteNonQuery();
            }
            foreach (var actId in TouchedUnsignedActs(conn, tx, id, contractId))
                touchedActs.Add(actId);

            using (var log = new SqlCommand(
                "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
                "VALUES (@ts,@user,N'position',@id,N'update',@details,@contract,@object)", conn, tx))
            {
                log.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
                log.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
                log.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                log.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value =
                    $"{title} / {systemName} / {positionName}: work_price: " +
                    $"«{oldPrice.ToString(CultureInfo.InvariantCulture)}» → «{value.ToString(CultureInfo.InvariantCulture)}»";
                log.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
                log.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
                log.ExecuteNonQuery();
            }
            changed++;
        }

        SyncActWork(conn, tx, touchedActs);
        var committedRevision = SqlServerTransactionFinalizer.BumpAndCommit(
            () => BumpPositionRevision(conn, tx), tx.Commit);
        return new WorkPriceBatchResult(changed, committedRevision);
    }

    public sealed record InsertPositionResult(bool Saved, long? PositionId, string? Error, string Revision)
    {
        public SaveResult? WriteReceipt { get; init; }
        public static InsertPositionResult Fail(string error, string revision) =>
            new(false, null, error, revision);
    }

    /// <summary>
    /// Port of builder.add_position for the SQL Server pilot. A blank new row has no catalog entry;
    /// the user edits its name afterward. Includes revision guard, signed-document guard, history,
    /// order shift and revision update in one transaction.
    /// </summary>
    public static InsertPositionResult AddPosition(string connectionString, long contractId, long systemId,
                                                   long? afterId, long? parentId, string expectedRevision, CellWriteBaseline? documentBaseline = null) =>
        AddPositionCore(connectionString, contractId, systemId, afterId, parentId, expectedRevision, false, documentBaseline);

    /// <summary>Create the first section and its first ordinary position atomically.</summary>
    public static InsertPositionResult AddFirstPosition(string connectionString, long contractId,
        string expectedRevision, CellWriteBaseline? documentBaseline = null) =>
        AddPositionCore(connectionString, contractId, 0, null, null, expectedRevision, true, documentBaseline);

    private static InsertPositionResult AddPositionCore(string connectionString, long contractId, long systemId,
        long? afterId, long? parentId, string expectedRevision, bool createFirstSection, CellWriteBaseline? documentBaseline)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (contractId is <= 0 or > int.MaxValue || (!createFirstSection && systemId <= 0) || afterId is <= 0 || parentId is <= 0 ||
            string.IsNullOrWhiteSpace(expectedRevision))
            return InsertPositionResult.Fail("Некорректная цель вставки или ревизия.", expectedRevision);
        using var conn = Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);

        // Keep the same lock order as SaveCell and Python: meta.rev -> document -> positions.
        var currentRev = LockRevision(conn, tx);
        if (currentRev is null)
            return InsertPositionResult.Fail("Отсутствует meta.rev.", expectedRevision);
        CellWriteBaseline? before;
        try { before = RequireDocumentBaseline(conn, tx, (int)contractId, expectedRevision, currentRev, documentBaseline); }
        catch (DBConcurrencyException ex) { return InsertPositionResult.Fail(ex.Message, currentRev); }
        var inserted = ApplyAddPosition(conn, tx, contractId, systemId, afterId, parentId, createFirstSection);
        if (inserted.Error is { } error)
            return InsertPositionResult.Fail(error, currentRev);
        var id = inserted.PositionId;

        var identity = $"{Environment.UserName}@{Environment.MachineName}#{Environment.ProcessId}";
        var newRev = $"{identity}|{Guid.NewGuid():N}|{DateTime.Now:HH:mm:ss}";
        using (var update = new SqlCommand(
            "UPDATE dbo.meta SET [value]=@revision WHERE [key]=N'rev'", conn, tx))
        {
            update.Parameters.Add("@revision", SqlDbType.NVarChar, -1).Value = newRev;
            if (update.ExecuteNonQuery() != 1)
                throw new DBConcurrencyException("Не удалось обновить meta.rev.");
        }
        var receipt = DocumentWriteReceipt(conn, tx, (int)contractId, expectedRevision, currentRev, newRev, before);
        tx.Commit();
        return new InsertPositionResult(true, id, null, newRev) { WriteReceipt = receipt };
    }
    internal static bool JsonEquivalent(string? oldJson, string normalized)
    {
        try
        {
            var old = string.IsNullOrWhiteSpace(oldJson) ? new JsonObject() : JsonNode.Parse(oldJson);
            return JsonNode.DeepEquals(old, JsonNode.Parse(normalized));
        }
        catch (JsonException) { return false; }
    }
}
