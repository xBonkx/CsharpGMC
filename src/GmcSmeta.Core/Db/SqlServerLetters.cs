using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public sealed class LetterCommitUncertainException(string message, Exception inner)
    : InvalidOperationException(message, inner)
{
    internal LetterSaveAttempt? SaveAttempt { get; init; }
}

/// <summary>Original write evidence from the verified transaction, not a reconstruction from the editor.</summary>
internal sealed class LetterSaveAttempt(object owner, Guid letterId, long historyId, long revision, string payload)
{
    internal bool IsExactHistory(object readerOwner, Guid id, long rowId, long rowRevision, string rawPayload) =>
        ReferenceEquals(owner, readerOwner) && letterId == id && historyId == rowId && revision == rowRevision &&
        string.Equals(payload, rawPayload, StringComparison.Ordinal);
}

/// <summary>
/// Independent SQL Server letter archive. No SQLite connection, provider or migration.
/// All writes, including DDL, are forbidden outside a verified GmcSmetaPilot_* catalog.
/// </summary>
public sealed partial class SqlServerLetters
{
    private readonly string _connectionString;
    private readonly object _attemptOwner = new();

    public SqlServerLetters(string connectionString)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        _connectionString = connectionString;
        EnsureSchema();
    }

    private SqlConnection Open() => RequirePilotConnection(SqlServerDatabase.Open(_connectionString));

    private async Task<SqlConnection> OpenReadAsync(CancellationToken token) =>
        RequirePilotConnection(await SqlServerDatabase.OpenAsync(_connectionString, token).ConfigureAwait(false));

    private static SqlConnection RequirePilotConnection(SqlConnection connection)
    {
        if (!connection.Database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
        {
            connection.Dispose();
            throw new InvalidOperationException("Реальная SQL Server база не GmcSmetaPilot_*; запись запрещена.");
        }
        return connection;
    }

    // The same existence requirements as the legacy idempotent installer.
    // This is a readiness check, not a full schema/guard admission check.
    private const string SchemaReadyPredicate = """
        OBJECT_ID(N'dbo.gmc_letters', N'U') IS NOT NULL
        AND OBJECT_ID(N'dbo.gmc_letter_files', N'U') IS NOT NULL
        AND OBJECT_ID(N'dbo.gmc_letter_history', N'U') IS NOT NULL
        AND OBJECT_ID(N'dbo.gmc_letter_releases', N'U') IS NOT NULL
        AND OBJECT_ID(N'dbo.gmc_letter_sending', N'U') IS NOT NULL
        AND EXISTS(SELECT 1 FROM sys.indexes
            WHERE object_id=OBJECT_ID(N'dbo.gmc_letters') AND name=N'UX_gmc_letters_year_number')
        """;

    /// <summary>Read-only fast path; legacy pilot-only installation when genuinely absent.</summary>
    public void EnsureSchema()
    {
        using var conn = Open();
        using (var ready = new SqlCommand("SELECT CASE WHEN " + SchemaReadyPredicate +
            " THEN 1 ELSE 0 END", conn))
            if (SqlInteger.RequireInt64(ready.ExecuteScalar()) == 1) return;

        using var tx = conn.BeginTransaction();
        // Serialize the missing-schema branch with protocol installation.
        // Ready archive reads do not enter either installer lock.
        Lock(conn, tx, SqlWriteScopeKey.ForProtocol().Resource);
        Lock(conn, tx, "GMC.Letters.Schema");
        // Recheck after the installer lock. Once the write protocol exists,
        // new tables would invalidate its guard manifest; only the explicitly
        // authorized schema migration may install them. Hidden metadata is
        // not proof that the protocol is absent.
        using var command = new SqlCommand(
            "IF (" + SchemaReadyPredicate + ") RETURN; " +
            "IF NOT (" + SqlWriteProtocolAdmission.MetadataVisiblePredicate + ") " +
            "OR " + SqlWriteClientAdmission.ProtocolFootprintPresentPredicate + " " +
            "THROW 51006,'Letter schema requires explicit migration',1; " + Schema, conn, tx);
        command.CommandTimeout = 30;
        command.ExecuteNonQuery();
        tx.Commit();
    }

    private const string Schema = """
IF OBJECT_ID(N'dbo.gmc_letters', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.gmc_letters(
        id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_gmc_letters PRIMARY KEY,
        outgoing_number NVARCHAR(128) NOT NULL DEFAULT N'',
        letter_date DATE NOT NULL,
        letter_year AS DATEPART(year, letter_date) PERSISTED,
        normalized_number AS UPPER(LTRIM(RTRIM(outgoing_number))) PERSISTED,
        subject NVARCHAR(400) NOT NULL DEFAULT N'',
        object_name NVARCHAR(400) NOT NULL DEFAULT N'',
        recipient NVARCHAR(4000) NOT NULL DEFAULT N'',
        status NVARCHAR(20) NOT NULL CONSTRAINT CK_gmc_letters_status CHECK(status IN (N'Черновик', N'Отправлено')),
        payload_json NVARCHAR(MAX) NOT NULL,
        revision BIGINT NOT NULL CONSTRAINT DF_gmc_letters_revision DEFAULT(1),
        created_utc DATETIME2(7) NOT NULL CONSTRAINT DF_gmc_letters_created DEFAULT SYSUTCDATETIME(),
        updated_utc DATETIME2(7) NOT NULL CONSTRAINT DF_gmc_letters_updated DEFAULT SYSUTCDATETIME()
    );
END;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.gmc_letters') AND name=N'UX_gmc_letters_year_number')
    CREATE UNIQUE INDEX UX_gmc_letters_year_number
        ON dbo.gmc_letters(letter_year, normalized_number)
        WHERE outgoing_number <> N'';
IF OBJECT_ID(N'dbo.gmc_letter_files', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.gmc_letter_files(
        id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_gmc_letter_files PRIMARY KEY,
        letter_id UNIQUEIDENTIFIER NOT NULL REFERENCES dbo.gmc_letters(id),
        title NVARCHAR(255) NOT NULL,
        kind NVARCHAR(64) NOT NULL,
        relative_path NVARCHAR(450) NOT NULL,
        pages INT NOT NULL,
        sha256 CHAR(64) NOT NULL,
        included BIT NOT NULL,
        position INT NOT NULL
    );
END;
IF OBJECT_ID(N'dbo.gmc_letter_history', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.gmc_letter_history(
        id BIGINT IDENTITY PRIMARY KEY,
        letter_id UNIQUEIDENTIFIER NOT NULL REFERENCES dbo.gmc_letters(id),
        revision BIGINT NOT NULL,
        payload_json NVARCHAR(MAX) NOT NULL,
        saved_utc DATETIME2(7) NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
IF OBJECT_ID(N'dbo.gmc_letter_releases', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.gmc_letter_releases(
        id BIGINT IDENTITY PRIMARY KEY,
        letter_id UNIQUEIDENTIFIER NOT NULL REFERENCES dbo.gmc_letters(id),
        relative_path NVARCHAR(450) NOT NULL UNIQUE,
        fingerprint CHAR(64) NOT NULL,
        manifest_sha256 CHAR(64) NOT NULL,
        combined BIT NOT NULL,
        created_utc DATETIME2(7) NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
IF OBJECT_ID(N'dbo.gmc_letter_sending', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.gmc_letter_sending(
        letter_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_gmc_letter_sending PRIMARY KEY
            REFERENCES dbo.gmc_letters(id),
        date_sent DATE NOT NULL,
        channel NVARCHAR(120) NOT NULL,
        destination NVARCHAR(4000) NOT NULL,
        release_path NVARCHAR(450) NOT NULL,
        recorded_utc DATETIME2(7) NOT NULL DEFAULT SYSUTCDATETIME()
    );
END;
""";

    private static void Lock(SqlConnection conn, SqlTransaction tx, string name)
    {
        using var cmd = new SqlCommand(
            "DECLARE @result int; EXEC @result=sys.sp_getapplock " +
            "@Resource=@name,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=12000; SELECT @result;", conn, tx);
        cmd.Parameters.Add("@name", SqlDbType.NVarChar, 255).Value = name;
        if (SqlInteger.RequireInt64(cmd.ExecuteScalar()) < 0)
            throw new TimeoutException("Не удалось получить блокировку архива писем.");
    }

    private static LetterDocument? Read(SqlConnection conn, SqlTransaction? tx, Guid id, bool forUpdate) =>
        Read(conn, tx, id, forUpdate, out _);

    private static LetterDocument? Read(SqlConnection conn, SqlTransaction? tx, Guid id, bool forUpdate, out string? payload)
    {
        payload = null;
        using var cmd = new SqlCommand(
            "SELECT payload_json,revision FROM dbo.gmc_letters " +
            (forUpdate ? "WITH (UPDLOCK,HOLDLOCK) " : "") + "WHERE id=@id", conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        payload = reader.GetString(0);
        var data = ReadNativeLetter(payload, id) ?? throw InvalidPayload();
        data.Revision = SqlInteger.ReadInt64(reader, 1);
        return data;
    }

    private static InvalidDataException InvalidPayload() =>
        new("Снимок письма не соответствует идентификатору записи.");

    internal static LetterDocument? ReadNativeLetter(string payload, Guid letterId)
    {
        if (letterId == Guid.Empty) return null;
        var letter = JsonSerializer.Deserialize<LetterDocument>(payload, LettersRules.Json);
        return letter?.Id == letterId ? letter : null;
    }

    public LetterDocument Get(Guid id)
    {
        using var conn = Open();
        return Read(conn, null, id, false) ?? throw new KeyNotFoundException("Письмо не найдено.");
    }

    internal const string ListSql =
        "SELECT payload_json,revision,id FROM dbo.gmc_letters ORDER BY updated_utc DESC,id DESC";

    public IReadOnlyList<LetterDocument> List(string query = "", string status = "Все")
    {
        using var conn = Open();
        using var cmd = new SqlCommand(ListSql, conn);
        using var reader = cmd.ExecuteReader();
        return ReadList(reader, query, status);
    }

    internal static IReadOnlyList<LetterDocument> ReadList(SqlDataReader reader, string query = "", string status = "Все")
    {
        var list = new List<LetterDocument>();
        while (reader.Read())
        {
            var item = ReadListItem(reader);
            if (MatchesList(item, query, status)) list.Add(item);
        }
        return list;
    }

    private static LetterDocument ReadListItem(SqlDataReader reader)
    {
        var item = ReadNativeLetter(reader.GetString(0), reader.GetGuid(2)) ?? throw InvalidPayload();
        item.Revision = SqlInteger.ReadInt64(reader, 1);
        return item;
    }

    // Keep the original payload and culture-based filtering semantics. Scope is applied
    // while reading rather than building a second full list on the caller's thread.
    public async Task<IReadOnlyList<LetterDocument>> ListAsync(string query, string status,
        CancellationToken token, Func<LetterDocument, bool>? belongs = null)
    {
        token.ThrowIfCancellationRequested();
        using var conn = await OpenReadAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        using var cmd = new SqlCommand(ListSql, conn);
        using var reader = await cmd.ExecuteReaderAsync(token).ConfigureAwait(false);
        var list = new List<LetterDocument>();
        while (await reader.ReadAsync(token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            var item = ReadListItem(reader);
            if (MatchesList(item, query, status) && (belongs is null || belongs(item)))
                list.Add(item);
        }
        token.ThrowIfCancellationRequested();
        return list;
    }

    private static bool MatchesList(LetterDocument item, string query, string status) =>
        (status == "Все" || item.Status == status) &&
        (string.IsNullOrWhiteSpace(query) ||
            item.Number.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            item.Subject.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            item.Object.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            item.Recipient.Contains(query, StringComparison.CurrentCultureIgnoreCase));

    private static string Allocate(SqlConnection conn, SqlTransaction? tx, DateTime date, Guid exclude,
        bool nativeYearRange=false,bool holdNativeRange=false,CancellationToken token=default)
    {
        var prefix = date.ToString("dd.MM-", CultureInfo.InvariantCulture);
        if(holdNativeRange && (!nativeYearRange || tx is null || tx.IsolationLevel!=IsolationLevel.ReadCommitted))
            throw new InvalidOperationException("Native letter number allocation requires its writer transaction.");
        var from=nativeYearRange
            ?"dbo.gmc_letters WITH (INDEX(UX_gmc_letters_year_number),FORCESEEK"+(holdNativeRange?",HOLDLOCK":"")+")"
            :"dbo.gmc_letters";
        using var cmd = new SqlCommand(
            "SELECT outgoing_number FROM "+from+" WHERE letter_year=@year " +
            (nativeYearRange?"AND outgoing_number<>N'' ":"")+
            "AND outgoing_number LIKE @pattern AND id<>@exclude", conn, tx);
        cmd.Parameters.Add("@year", SqlDbType.Int).Value = date.Year;
        cmd.Parameters.Add("@pattern", SqlDbType.NVarChar, 140).Value = prefix + "%";
        cmd.Parameters.Add("@exclude", SqlDbType.UniqueIdentifier).Value = exclude;
        var existing = new List<string>();
        using var cancel=SqlReadCancellation.Register(cmd,token);
        using var reader=SqlReadCancellation.ExecuteReader(cmd,token);
        while(reader.Read())
        {
            token.ThrowIfCancellationRequested();
            existing.Add(reader.GetString(0));
        }
        return LettersRules.NextNumber(date, existing);
    }

    /// <summary>A suggested number is not a reservation; Save atomically assigns it.</summary>
    public string SuggestNumber(string date, Guid exclude)
    {
        var day = LettersRules.ParseDate(date);
        using var conn = Open();
        // This is a preview, not a reservation. SaveCore still allocates
        // inside its serializable write transaction and per-year lock.
        return Allocate(conn, null, day, exclude);
    }

    public LetterDocument Create(LetterDocument? source = null)
    {
        var result = source is null ? new LetterDocument() :
            LettersRules.CopyDraft(source, DateTime.Today);
        SaveCore(result, null, false, false, preserveHistoricalContext: source is not null, copySource: source);
        return result;
    }

    public LetterDocument Copy(Guid id) => Create(Get(id));

    private static bool SameFilesExceptNewReceipts(LetterDocument old, LetterDocument current)
    {
        if (current.Files.Count < old.Files.Count) return false;
        for (var i = 0; i < old.Files.Count; i++)
        {
            if (JsonSerializer.Serialize(old.Files[i], LettersRules.Json) !=
                JsonSerializer.Serialize(current.Files[i], LettersRules.Json)) return false;
        }
        return current.Files.Skip(old.Files.Count).All(x => x.Kind == "Подтверждение отправки");
    }

    private const string UncertainSaveMessage =
        "Исход COMMIT архива писем неизвестен. Не повторяйте запись до сверки SQL и файлов.";

    internal static void RunWithCommitBoundary(Action<Action> write, string uncertaintyMessage)
    {
        var commitStarted = false;
        try { write(() => commitStarted = true); }
        catch (Exception ex) when (commitStarted && ex is not LetterCommitUncertainException)
        {
            // Provider disposal can fail after COMMIT. Preserve any published
            // files until SQL and files have been reconciled.
            throw new LetterCommitUncertainException(uncertaintyMessage, ex);
        }
    }

    internal static void CommitPreservingArchive(SqlTransaction tx)
    {
        try { tx.Commit(); }
        catch (Exception ex)
        {
            throw new LetterCommitUncertainException(UncertainSaveMessage, ex);
        }
    }

    public void Save(LetterDocument document, LetterRelease? release = null, bool validateContext = false,
        bool useAgreementRecipient = false) =>
        SaveCore(document, release, validateContext, useAgreementRecipient, preserveHistoricalContext: false);

    /// <summary>
    /// Serializable, per-year SQL application lock and a unique index enforce race-free allocation.
    /// A release and/or sending record is committed in the same transaction as the letter revision.
    /// </summary>
    private void SaveCore(LetterDocument original, LetterRelease? release, bool validateContext,
        bool useAgreementRecipient, bool preserveHistoricalContext, LetterDocument? copySource = null)
    {
        LetterSaveAttempt? attempt = null;
        try
        {
            RunWithCommitBoundary(markCommitStarted =>
                SaveOnce(original, release, validateContext, useAgreementRecipient, preserveHistoricalContext, copySource, markCommitStarted,
                    (id, history, rev, payload) => attempt = new(_attemptOwner, id, history, rev, payload)), UncertainSaveMessage);
        }
        catch (LetterCommitUncertainException ex) when (attempt is not null)
        {
            throw new LetterCommitUncertainException(ex.Message, ex) { SaveAttempt = attempt };
        }
    }

    private void SaveOnce(LetterDocument original, LetterRelease? release, bool validateContext,
        bool useAgreementRecipient, bool preserveHistoricalContext, LetterDocument? copySource,
        Action markCommitStarted, Action<Guid, long, long, string> retainAttempt)
    {
        LettersRules.Validate(original);
        var document = original.PrepareSave(release is not null);
        using var conn = Open();
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        SqlWriteClientAdmission.RequireLegacyWriteAdmission(conn, tx);
        var day = LettersRules.ParseDate(document.Date);
        Lock(conn, tx, "GMC.Letters.Number." + day.Year);
        CopySourceEvidence? copyBefore = null;
        if (copySource is not null)
        {
            var current = Read(conn, tx, copySource.Id, true, out var sourceJson);
            if (current is null || sourceJson is null || current.Id != copySource.Id || copySource.Revision <= 0 ||
                current.Revision != copySource.Revision || current.ObjectId != copySource.ObjectId ||
                current.ContractId != copySource.ContractId || current.AgreementId != copySource.AgreementId)
                throw new DBConcurrencyException("Исходное письмо изменилось. Повторите выбор.");
            copyBefore = new(current.Id, current.Revision, sourceJson);
        }
        var existing = Read(conn, tx, document.Id, true);
        if (existing is not null && existing.Revision != document.Revision)
            throw new DBConcurrencyException("Письмо изменено другим сотрудником. Откройте его заново.");
        if (existing is null && document.Revision != 0)
            throw new DBConcurrencyException("Не найдено сохранённое письмо.");
        var attach = existing is not null && LetterContext.RequireContextUpdate(existing, document, validateContext);
        if (existing is null && !preserveHistoricalContext &&
            (document.AgreementId is not null || (!validateContext && document.ContractId is not null)))
            throw new InvalidOperationException("Новая привязка требует проверки юридического контекста.");
        if (existing is null && !preserveHistoricalContext && document.ObjectId is not null)
            validateContext = true;
        if (attach) validateContext = true;
        if (existing?.Sent is not null &&
            (LettersRules.Fingerprint(existing) != LettersRules.Fingerprint(document) ||
             !SameFilesExceptNewReceipts(existing, document) ||
             document.Status != "Отправлено" ||
             JsonSerializer.Serialize(existing.Sent, LettersRules.Json) !=
             JsonSerializer.Serialize(document.Sent, LettersRules.Json)))
            throw new InvalidOperationException("Отправленное письмо нельзя изменять. Создайте копию.");
        // The scoped document-picker path validates the association in the
        // very same transaction as the letter revision and history update.
        if (useAgreementRecipient && (!validateContext || existing is not null || release is not null))
            throw new InvalidOperationException("Автозаполнение получателя допустимо только для нового письма.");
        long? validatedObjectId = null;
        long? validatedContractId = null;
        AgreementOwner? agreementOwner = null;
        if (validateContext)
        {
            if (document.ObjectId is not long objectId || objectId <= 0)
                throw new InvalidOperationException("Не указан объект письма.");
            if (existing is not null && (!attach || !LetterContext.CanAttach(existing)))
                throw new InvalidOperationException("Письмо уже привязано или опубликовано.");
            using var scope = new SqlCommand(
                "SELECT COUNT_BIG(*) " + ValidatedLetterOwner, conn, tx);
            scope.Parameters.Add("@object_id", SqlDbType.BigInt).Value = objectId;
            scope.Parameters.Add("@contract", SqlDbType.BigInt).Value = document.ContractId is long contractId ? contractId : DBNull.Value;
            if (SqlInteger.RequireInt64(scope.ExecuteScalar()) != 1)
                throw new InvalidOperationException("Объект или договор больше не существует либо не соответствует привязке.");
            validatedObjectId = objectId;
            validatedContractId = document.ContractId;
            agreementOwner = ApplyAgreementContext(conn, tx, document, objectId, useAgreementRecipient);
        }
        if (existing is not null && !existing.Releases.SequenceEqual(document.Releases))
            throw new InvalidOperationException("Историю выпусков нельзя редактировать.");
        if (existing?.Sent is not null && release is not null)
            throw new InvalidOperationException("Для отправленного письма выпуск уже закреплён.");
        if (document.NumberAuto && document.Sent is null &&
            (existing is null || existing.Date != document.Date ||
             !string.Equals(existing.Number, document.Number, StringComparison.Ordinal)))
            document.Number = Allocate(conn, tx, day, document.Id);
        // Applying release is an internal operation, never an editor-side arbitrary list edit.
        if (release is not null)
        {
            LettersRules.SafeArchiveRelative(release.Path, "exports");
            if (release.Fingerprint != LettersRules.Fingerprint(document))
                throw new InvalidOperationException("Письмо изменилось после формирования выпуска.");
            if (release.Path.Length > 450 || release.ManifestSha256 is not { Length: 64 } ||
                !release.ManifestSha256.All(Uri.IsHexDigit))
                throw new ArgumentException("Некорректный путь или контрольная сумма выпуска.");
            document.Releases.Add(release.Path);
        }
        LettersRules.Validate(document);
        if (existing?.Sent is null && document.Sent is not null)
        {
            if (existing is null || release is not null || !existing.Releases.Contains(document.Sent.Release))
                throw new InvalidOperationException("Нельзя отметить отправку без ранее собранного выпуска.");
            // The release receipt, revision and sending update belong to this transaction.
            // Generic Save must not bypass the same fingerprint check as MarkSent.
            using var receipt = new SqlCommand(
                "SELECT fingerprint FROM dbo.gmc_letter_releases WITH (UPDLOCK,HOLDLOCK) WHERE letter_id=@id AND relative_path=@path", conn, tx);
            receipt.Parameters.AddWithValue("@id", document.Id);
            receipt.Parameters.AddWithValue("@path", document.Sent.Release);
            var fingerprint = receipt.ExecuteScalar() as string;
            if (fingerprint is null || fingerprint.TrimEnd() != LettersRules.Fingerprint(document))
                throw new InvalidOperationException("Письмо изменилось после выпуска. Соберите его заново.");
        }
        var json = JsonSerializer.Serialize(document, LettersRules.Json);
        if (existing is not null &&
            JsonSerializer.Serialize(existing, LettersRules.Json) == json && release is null)
        {
            tx.Commit();
            original.AcceptSaved(document);
            return;
        }
        var rev = (existing?.Revision ?? 0) + 1;
        var historyId=WriteLetterAndHistory(conn,tx,document,day,rev,json,existing?.Revision);
        using (var purge = new SqlCommand("DELETE FROM dbo.gmc_letter_files WHERE letter_id=@id", conn, tx))
        {
            purge.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = document.Id;
            purge.ExecuteNonQuery();
        }
        for (var i = 0; i < document.Files.Count; i++)
        {
            var file = document.Files[i];
            using var cmd = InsertLetterFile(conn,tx,document.Id,file,i);
            cmd.ExecuteNonQuery();
        }
        if (existing?.Sent is null && document.Sent is { } sent)
        {
            var sentDay = LettersRules.ParseDate(sent.Date);
            using var cmd = new SqlCommand("INSERT INTO dbo.gmc_letter_sending " +
                "(letter_id,date_sent,channel,destination,release_path) " +
                "VALUES (@id,@date,@channel,@destination,@release)", conn, tx);
            cmd.Parameters.AddWithValue("@id", document.Id);
            cmd.Parameters.Add("@date", SqlDbType.Date).Value = sentDay;
            cmd.Parameters.AddWithValue("@channel", sent.Channel);
            cmd.Parameters.AddWithValue("@destination", sent.Destination);
            cmd.Parameters.AddWithValue("@release", sent.Release);
            cmd.ExecuteNonQuery();
        }
        // Release and first sending status are mutually exclusive above.
        // On the release route, its former final INSERT is now in the verifier batch.
        VerifySavedLetterAfterImage(conn, tx, document, day, rev, historyId, json, release, copyBefore, agreementOwner,
            validatedObjectId, validatedContractId, existing?.Sent ?? document.Sent);
        retainAttempt(document.Id, historyId, rev, json);
        markCommitStarted();
        CommitPreservingArchive(tx);
        document.Revision = rev;
        original.AcceptSaved(document);
    }

    // Same physical child DML for legacy archive saves and a single scoped append.
    private static SqlCommand InsertLetterFile(SqlConnection conn,SqlTransaction tx,Guid letter,LetterAttachment file,int position)
    {
        var cmd=new SqlCommand(
            "INSERT INTO dbo.gmc_letter_files(id,letter_id,title,kind,relative_path,pages,sha256,included,position) " +
            "VALUES(@id,@letter,@title,@kind,@path,@pages,@hash,@included,@position)",conn,tx);
        cmd.Parameters.AddWithValue("@id",file.Id);
        cmd.Parameters.AddWithValue("@letter",letter);
        cmd.Parameters.AddWithValue("@title",file.Title);
        cmd.Parameters.AddWithValue("@kind",file.Kind);
        cmd.Parameters.AddWithValue("@path",file.Path);
        cmd.Parameters.AddWithValue("@pages",file.Pages);
        cmd.Parameters.AddWithValue("@hash",file.Sha256);
        cmd.Parameters.AddWithValue("@included",file.Included);
        cmd.Parameters.AddWithValue("@position",position);
        return cmd;
    }

    // Same physical root DML and BIGINT history OUTPUT for legacy and S-01.
    private static long WriteLetterAndHistory(SqlConnection conn,SqlTransaction tx,LetterDocument document,
        DateTime day,long rev,string json,long? previousRevision)
    {
        using (var cmd = new SqlCommand(previousRevision is null
            ? """
              INSERT INTO dbo.gmc_letters
              (id,outgoing_number,letter_date,subject,object_name,recipient,status,payload_json,revision)
              VALUES (@id,@number,@date,@subject,@object,@recipient,@status,@json,@rev)
              """
            : """
              UPDATE dbo.gmc_letters
              SET outgoing_number=@number,letter_date=@date,subject=@subject,
                  object_name=@object,recipient=@recipient,status=@status,
                  payload_json=@json,revision=@rev,updated_utc=SYSUTCDATETIME()
              WHERE id=@id AND revision=@previous
              """, conn, tx))
        {
            BindLetterAfterImage(cmd, document, day, rev, json);
            if (previousRevision is not null)
                cmd.Parameters.Add("@previous", SqlDbType.BigInt).Value = previousRevision.Value;
            try
            {
                if (cmd.ExecuteNonQuery() != 1)
                    throw new DBConcurrencyException("Письмо уже изменено другим клиентом.");
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                throw new InvalidOperationException("Этот исходящий номер уже используется в выбранном году.", ex);
            }
        }
        long historyId;
        using (var history = new SqlCommand("""
            DECLARE @written table(id bigint NOT NULL);
            INSERT INTO dbo.gmc_letter_history(letter_id,revision,payload_json)
                OUTPUT INSERTED.id INTO @written VALUES(@id,@rev,@json);
            SELECT id AS history_id FROM @written;
            """, conn, tx))
        {
            history.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = document.Id;
            history.Parameters.Add("@rev", SqlDbType.BigInt).Value = rev;
            history.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = json;
            using var reader = history.ExecuteReader();
            if (reader.FieldCount != 1 || reader.GetName(0) != "history_id" ||
                reader.GetFieldType(0) != typeof(long) || !reader.Read() || reader.IsDBNull(0))
                throw new DBConcurrencyException("Не подтверждён ID новой записи истории письма.");
            historyId = SqlInteger.ReadInt64(reader, 0);
            if (historyId <= 0 || reader.Read() || reader.NextResult())
                throw new DBConcurrencyException("Неоднозначная новая запись истории письма.");
        }
        return historyId;
    }

    private static void BindLetterAfterImage(SqlCommand cmd, LetterDocument document, DateTime day, long rev, string json)
    {
        cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = document.Id;
        cmd.Parameters.Add("@number", SqlDbType.NVarChar, 128).Value = document.Number.Trim();
        cmd.Parameters.Add("@date", SqlDbType.Date).Value = day;
        cmd.Parameters.Add("@subject", SqlDbType.NVarChar, 400).Value = document.Subject;
        cmd.Parameters.Add("@object", SqlDbType.NVarChar, 400).Value = document.Object;
        cmd.Parameters.Add("@recipient", SqlDbType.NVarChar, 4000).Value = document.Recipient;
        cmd.Parameters.Add("@status", SqlDbType.NVarChar, 20).Value = document.Status;
        cmd.Parameters.Add("@json", SqlDbType.NVarChar, -1).Value = json;
        cmd.Parameters.Add("@rev", SqlDbType.BigInt).Value = rev;
    }

    private const string ValidatedLetterOwner =
        "FROM dbo.objects WITH(HOLDLOCK) WHERE id=@object_id AND " +
        "(@contract IS NULL OR EXISTS(SELECT 1 FROM dbo.contracts WITH(HOLDLOCK) " +
        "WHERE id=@contract AND object_id=@object_id AND kind IN(N'main',N'dop')))";

    private sealed record CopySourceEvidence(Guid Id, long Revision, string Json);

    private static void VerifySavedLetterAfterImage(SqlConnection conn, SqlTransaction tx,
        LetterDocument document, DateTime day, long rev, long historyId, string json, LetterRelease? release = null,
        CopySourceEvidence? copyBefore = null, AgreementOwner? agreementOwner = null,
        long? validatedObjectId = null, long? validatedContractId = null, LetterSending? sending = null)
    {
        // OUTPUT establishes identity, not proof: triggers can still modify
        // the release, letter or history before the final native checks.
        const string insertRelease = """
            DECLARE @written_release table(id bigint NOT NULL);
            INSERT INTO dbo.gmc_letter_releases (letter_id,relative_path,fingerprint,manifest_sha256,combined)
              OUTPUT INSERTED.id INTO @written_release VALUES (@id,@path,@hash,@manifest,@combined);
            """;
        const string verifyRelease = """
             AND (SELECT COUNT_BIG(*) FROM @written_release)=1 AND EXISTS (
                SELECT 1 FROM @written_release AS w
                JOIN dbo.gmc_letter_releases AS r ON r.id=w.id
                WHERE w.id>0 AND r.letter_id=@id AND r.combined=@combined
                  AND DATALENGTH(r.relative_path)=DATALENGTH(@path)
                  AND CONVERT(varbinary(max),r.relative_path)=CONVERT(varbinary(max),@path)
                  AND DATALENGTH(r.fingerprint)=DATALENGTH(@hash)
                  AND CONVERT(varbinary(max),r.fingerprint)=CONVERT(varbinary(max),@hash)
                  AND DATALENGTH(r.manifest_sha256)=DATALENGTH(@manifest)
                  AND CONVERT(varbinary(max),r.manifest_sha256)=CONVERT(varbinary(max),@manifest)
            )
            """;
        // The source is not a write target. Prove that the exact locked
        // source payload (including its legal links) survived copy triggers.
        const string verifyCopySource = """
             AND EXISTS (
                SELECT 1 FROM dbo.gmc_letters AS s
                WHERE s.id=@source_id AND s.revision=@source_rev
                  AND DATALENGTH(s.payload_json)=DATALENGTH(@source_json)
                  AND CONVERT(varbinary(max),s.payload_json)=CONVERT(varbinary(max),@source_json)
            )
            """;
        // A DML trigger can change the legal owner within our transaction
        // without changing the saved letter JSON. Check the original IDs after all writes.
        const string verifyValidatedOwner = " AND EXISTS (SELECT 1 " + ValidatedLetterOwner + ")";
        const string verifyAgreementOwner = " AND EXISTS (SELECT 1 " + ActiveAgreementOwner +
            " AND a.id=@agreement_id)";
        // The sending row is keyed by letter_id. Verify it even when a later
        // save only adds a receipt attachment, after all mutation triggers.
        using var cmd = new SqlCommand((release is null ? "" : insertRelease + "\n") +
            (sending is null ? "" : ReadNativeSending) + """
            SELECT CONVERT(bit, CASE WHEN EXISTS (
                SELECT 1 FROM dbo.gmc_letters WHERE id=@id AND revision=@rev AND letter_date=@date
                  AND DATALENGTH(outgoing_number)=DATALENGTH(@number)
                  AND CONVERT(varbinary(max),outgoing_number)=CONVERT(varbinary(max),@number)
                  AND DATALENGTH(subject)=DATALENGTH(@subject)
                  AND CONVERT(varbinary(max),subject)=CONVERT(varbinary(max),@subject)
                  AND DATALENGTH(object_name)=DATALENGTH(@object)
                  AND CONVERT(varbinary(max),object_name)=CONVERT(varbinary(max),@object)
                  AND DATALENGTH(recipient)=DATALENGTH(@recipient)
                  AND CONVERT(varbinary(max),recipient)=CONVERT(varbinary(max),@recipient)
                  AND DATALENGTH(status)=DATALENGTH(@status)
                  AND CONVERT(varbinary(max),status)=CONVERT(varbinary(max),@status)
                  AND DATALENGTH(payload_json)=DATALENGTH(@json)
                  AND CONVERT(varbinary(max),payload_json)=CONVERT(varbinary(max),@json)
            ) AND EXISTS (
                SELECT 1 FROM dbo.gmc_letter_history WHERE id=@history AND letter_id=@id AND revision=@rev
                  AND DATALENGTH(payload_json)=DATALENGTH(@json)
                  AND CONVERT(varbinary(max),payload_json)=CONVERT(varbinary(max),@json)
            )
            """ + (release is null ? "" : verifyRelease) + (copyBefore is null ? "" : verifyCopySource) +
                (validatedObjectId is null ? "" : verifyValidatedOwner) +
                (agreementOwner is null ? "" : verifyAgreementOwner) +
                " THEN 1 ELSE 0 END) AS letter_after_image;", conn, tx);
        BindLetterAfterImage(cmd, document, day, rev, json);
        cmd.Parameters.Add("@history", SqlDbType.BigInt).Value = historyId;
        if (copyBefore is { } copy)
        {
            cmd.Parameters.Add("@source_id", SqlDbType.UniqueIdentifier).Value = copy.Id;
            cmd.Parameters.Add("@source_rev", SqlDbType.BigInt).Value = copy.Revision;
            cmd.Parameters.Add("@source_json", SqlDbType.NVarChar, -1).Value = copy.Json;
        }
        if (validatedObjectId is long objectId)
        {
            cmd.Parameters.Add("@object_id", SqlDbType.BigInt).Value = objectId;
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value =
                validatedContractId is long contractId ? contractId : DBNull.Value;
        }
        if (agreementOwner is { } owner)
            cmd.Parameters.Add("@agreement_id", SqlDbType.BigInt).Value = owner.AgreementId;
        if (release is not null)
        {
            cmd.Parameters.Add("@path", SqlDbType.NVarChar, 450).Value = release.Path;
            cmd.Parameters.Add("@hash", SqlDbType.Char, 64).Value = release.Fingerprint;
            cmd.Parameters.Add("@manifest", SqlDbType.Char, 64).Value = release.ManifestSha256;
            cmd.Parameters.Add("@combined", SqlDbType.Bit).Value = release.Combined;
        }
        using var reader = cmd.ExecuteReader();
        if (sending is not null && (!HasExactSendingAfterImage(reader, document.Id, sending) || !reader.NextResult()))
            throw new DBConcurrencyException("Учёт отправки не совпал с внесёнными данными. Запись отменена.");
        if (!HasExactLetterAfterImage(reader))
            throw new DBConcurrencyException(validatedObjectId is not null
                ? "Письмо, его журнал или юридическая привязка не подтверждены. Запись отменена."
                : copyBefore is not null
                ? "Исходное письмо, копия или её история не совпали с проверенными данными. Запись отменена."
                : release is null
                    ? "Письмо или его история не совпали с внесёнными данными. Запись отменена."
                    : "Письмо, его история или выпуск не совпали с внесёнными данными. Запись отменена.");
    }

    internal static bool HasExactLetterAfterImage(DbDataReader reader) =>
        reader.FieldCount == 1 && reader.GetName(0) == "letter_after_image" &&
        reader.GetFieldType(0) == typeof(bool) && reader.Read() && !reader.IsDBNull(0) &&
        SqlFlag.Read(reader, 0) && !reader.Read() && !reader.NextResult();

    // The sending PK is letter_id, not a separately generated identifier. Return its
    // native key as well as its fields, even when the editor only displays the result.
    private const string ReadNativeSending = "SELECT date_sent,channel,destination,release_path,letter_id AS sending_id " +
        "FROM dbo.gmc_letter_sending WHERE letter_id=@id;";

    private static bool NativeIdColumn(DbDataReader r, int i, string key) =>
        i < r.FieldCount && r.GetName(i) == key && r.GetFieldType(i) == typeof(Guid);

    private static bool NativeIdMatches(DbDataReader r, int i, Guid expected) =>
        expected != Guid.Empty && !r.IsDBNull(i) && r.GetGuid(i) == expected;

    internal static bool HasExactSendingAfterImage(DbDataReader reader, Guid letterId, LetterSending? sent)
    {
        if (reader.FieldCount != 5 || !NativeIdColumn(reader, 4, "sending_id") ||
            reader.GetName(0) != "date_sent" || reader.GetFieldType(0) != typeof(DateTime) ||
            reader.GetName(1) != "channel" || reader.GetFieldType(1) != typeof(string) ||
            reader.GetName(2) != "destination" || reader.GetFieldType(2) != typeof(string) ||
            reader.GetName(3) != "release_path" || reader.GetFieldType(3) != typeof(string)) return false;
        if (!reader.Read()) return sent is null;
        return sent is not null && NativeIdMatches(reader, 4, letterId) &&
            !reader.IsDBNull(0) && reader.GetDateTime(0) == LettersRules.ParseDate(sent.Date) &&
            !reader.IsDBNull(1) && string.Equals(reader.GetString(1), sent.Channel, StringComparison.Ordinal) &&
            !reader.IsDBNull(2) && string.Equals(reader.GetString(2), sent.Destination, StringComparison.Ordinal) &&
            !reader.IsDBNull(3) && string.Equals(reader.GetString(3), sent.Release, StringComparison.Ordinal) &&
            !reader.Read();
    }

    public void MarkSent(LetterDocument document, string date, string channel, string destination, string releasePath)
    {
        if (document.Sent is not null) throw new InvalidOperationException("Письмо уже отправлено.");
        LettersRules.ParseDate(date);
        if (string.IsNullOrWhiteSpace(channel) || string.IsNullOrWhiteSpace(destination))
            throw new ArgumentException("Укажите способ отправки и получателя.");
        // A failed or unacknowledged commit must not publish the attempted status to the editor.
        var pending = document.PrepareSave(appendRelease: false);
        pending.Status = "Отправлено";
        pending.Sent = new LetterSending
        {
            Date = date, Channel = channel.Trim(), Destination = destination.Trim(), Release = releasePath
        };
        Save(pending);
        document.AcceptSaved(pending);
        document.Status = pending.Status;
        document.Sent = pending.Sent;
    }


    public sealed record HistoricalVersion(long Revision, DateTime SavedUtc, LetterDocument Snapshot);

    /// <summary>Read-only history browser: every saved snapshot remains available.</summary>
    public IReadOnlyList<HistoricalVersion> ReadHistory(Guid id) => ReadHistory(id, null).Versions;

    internal (IReadOnlyList<HistoricalVersion> Versions, bool MatchedAttempt) ReadHistory(Guid id, LetterSaveAttempt? attempt)
    {
        using var conn = Open();
        // An unknown-outcome read may confirm only committed history. Missing
        // evidence is never proof of rollback, even when the query succeeds.
        var committedOnly = attempt is null ? "" : " WITH (READCOMMITTEDLOCK)";
        using var cmd = new SqlCommand(
            "SELECT revision,saved_utc,payload_json,id FROM dbo.gmc_letter_history" + committedOnly +
            " WHERE letter_id=@id ORDER BY revision DESC,id DESC", conn);
        cmd.Parameters.Add("@id", SqlDbType.UniqueIdentifier).Value = id;
        var list = new List<HistoricalVersion>();
        var matched = false;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var revision = SqlInteger.ReadInt64(reader, 0);
            var payload = reader.GetString(2);
            var snapshot = ReadNativeLetter(payload, id) ?? throw InvalidPayload();
            snapshot.Revision = revision;
            list.Add(new HistoricalVersion(revision, reader.GetDateTime(1), snapshot));
            if (attempt?.IsExactHistory(_attemptOwner, id, SqlInteger.ReadInt64(reader, 3), revision, payload) == true)
                matched = true;
        }
        return (list, matched);
    }

    public IReadOnlyList<(long Revision, DateTime SavedUtc)> History(Guid id)
    {
        using var conn = Open();
        using var cmd = new SqlCommand(
            "SELECT revision,saved_utc FROM dbo.gmc_letter_history WHERE letter_id=@id ORDER BY id DESC", conn);
        cmd.Parameters.AddWithValue("@id", id);
        var result = new List<(long, DateTime)>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) result.Add((SqlInteger.ReadInt64(reader, 0), reader.GetDateTime(1)));
        return result;
    }
}
