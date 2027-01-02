using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Existing Python attachments table. Metadata writes are isolated to Pilot.</summary>
public static class SqlServerAttachments
{
    public sealed record Entry(long Id, string Name, string Path, long Size, string AddedBy,
        DateTime AddedAt, string Note, string Role, bool IsPrimary)
    {
        internal NullMetadata Nulls { get; init; }
    }

    [Flags]
    internal enum NullMetadata : byte
    {
        None = 0, AddedBy = 1, AddedAt = 2, Note = 4, Role = 8, IsPrimary = 16
    }
    public sealed record Snapshot(string Revision, string Folder, IReadOnlyList<Entry> Entries)
    {
        public bool Archived { get; init; }
    }
    public sealed record NewFile(string Name, string Path, long Size);
    internal sealed record ScopedSnapshot(long ContractId, long ObjectId, string Folder, bool Archived,
        IReadOnlyList<Entry> Entries, SqlWriteFeedCursor Cursor)
    {
        internal byte[]? RegistrationIdentity { get; init; }
        internal Guid? AbsentDeleteOperation { get; init; }
    }

    // This is observation of a completed owned Snapshot, not a failed SQL
    // request. Only an already-confirmed receipt may use it to release a window.
    internal sealed class ConfirmedOwnerUnavailable(long contractId, SqlWriteFeedCursor cursor)
        : InvalidOperationException("Документ вложений недоступен.")
    {
        internal long ContractId { get; } = contractId;
        internal SqlWriteFeedCursor Cursor { get; } = cursor;
    }

    internal static async Task<ScopedSnapshot> CaptureOwnedSchema32Async(string cs, string nonce, long contractId,
        CancellationToken token = default, SqlWriteFeedCursor? displayed = null,
        (SqlAttachmentRegisterCommand Command, SqlWriteExecutionResult Result)? registration = null,
        (SqlAttachmentMetadataCommand Command, SqlWriteExecutionResult Result)? deletion = null,
        bool inspectAbsentOwner = false)
    {
        var captured = await SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, displayed);
            var (context, entries) = ReadProjectionCore(conn, tx, contractId, ct, inspectAbsentOwner: inspectAbsentOwner);
            if (context is not { } joined) return (Snapshot: (ScopedSnapshot?)null, Cursor: cursor);
            var snapshot = new ScopedSnapshot(contractId, joined.ObjectId, joined.Folder, joined.Archived, entries, cursor);
            var proven = registration is { } proof
                ? snapshot with { RegistrationIdentity = proof.Command.ReadConfirmedIdentity(conn, tx, nonce, snapshot, proof.Result, ct) }
                : deletion is { } removal &&
                    removal.Command.ReadConfirmedDeleteAbsence(conn, tx, nonce, snapshot, removal.Result, ct)
                    ? snapshot with { AbsentDeleteOperation = removal.Command.Intent.OperationId }
                    : snapshot;
            return (Snapshot: (ScopedSnapshot?)proven, Cursor: cursor);
        }, token).ConfigureAwait(false);
        // Produce the special outcome only after the Snapshot has committed.
        return captured.Snapshot ?? throw new ConfirmedOwnerUnavailable(contractId, captured.Cursor);
    }

    internal static Task PreflightRegistrationOwnedSchema32Async(string cs, string nonce,
        ScopedSnapshot original, bool signed) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            _ = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, original.Cursor);
            using var cmd = new SqlCommand(SqlWriteGeneratedIds.RequireFixtureColumnSql + ContextSql("", ownedMutation: true) + (signed ? "; " + SignedPrimaryIdsSql("") : ""), conn, tx);
            cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = original.ContractId;
            using var registration = SqlReadCancellation.Register(cmd, ct);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, ct);
            if (!reader.Read())
                throw new SqlWriteDependencyException("Документ вложений не найден.");
            var context = ReadContextRow(reader);
            if (context.Archived || context.ObjectId != original.ObjectId ||
                !string.Equals(context.Folder, original.Folder, StringComparison.Ordinal))
                throw new SqlWriteDependencyException("Карточка, владелец или папка вложений изменились.");
            if (signed)
            {
                if (!reader.NextResult())
                    throw new InvalidDataException("Нет списка основных PDF в ответе SQL.");
                RequireSignedPrimaryIds(reader, SignedPrimaryIds(original));
            }
            ct.ThrowIfCancellationRequested();
            return true;
        }, CancellationToken.None);

    internal static IEnumerable<long> SignedPrimaryIds(ScopedSnapshot original) =>
        original.Entries.Where(row => row.Role == "signed_contract" && row.IsPrimary)
            .Select(row => row.Id).OrderBy(id => id);

    internal static string SignedPrimaryIdsSql(string hint) =>
        "SELECT id FROM dbo.attachments" + hint +
        " WHERE contract_id=@c AND role=N'signed_contract' AND is_primary=1 ORDER BY id";

    internal static void RequireSignedPrimaryIds(DbDataReader reader, IEnumerable<long> expectedIds)
    {
        foreach (var expectedId in expectedIds)
            if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != expectedId)
                throw new SqlWriteDependencyException("Основной PDF изменился.");
        if (reader.Read() || reader.NextResult())
            throw new SqlWriteDependencyException("Основной PDF изменился.");
    }

    // Narrow, read-only projection used before launching a selected file.
    // Direct signed-open rechecks the signed set; a selected row reads only its ID.
    // No transaction spans external filesystem I/O.
    internal static Task<ScopedSnapshot> CaptureOpenSelectionOwnedSchema32Async(string cs, string nonce,
        long contractId, ScopedSnapshot? original, long? entryId, bool signedOnly,
        CancellationToken token = default, SqlWriteFeedCursor? displayed = null)
    {
        if (contractId <= 0 || entryId is <= 0 || (entryId is null && !signedOnly) ||
            (original is not null && original.ContractId != contractId))
            throw new ArgumentException("Некорректная область открытия вложения.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var floor = SqlFeedSnapshot.RequireRecoveryBasis(original?.Cursor, displayed);
            var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, floor);
            var (context, entries) = ReadProjection(conn, tx, contractId, ct, entryId, signedOnly);
            if (original is not null && original.ObjectId != context.ObjectId)
                throw new SqlWriteDependencyException("Владелец документа изменился.");
            return new ScopedSnapshot(contractId, context.ObjectId, context.Folder, context.Archived, entries, cursor);
        }, token);
    }

    public static Snapshot Read(string connectionString, long contractId, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var conn = token.CanBeCanceled
            ? SqlServerDatabase.OpenAsync(connectionString, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Open(connectionString);
        string Revision() => token.CanBeCanceled
            ? SqlServerDatabase.RevisionAsync(conn, token).GetAwaiter().GetResult()
            : SqlServerDatabase.Revision(conn);
        var revision = Revision();
        var (context, entries) = ReadProjection(conn, null, contractId, token);
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(revision) || revision != Revision())
            throw new DBConcurrencyException("Вложения изменились при чтении. Обновите список.");
        token.ThrowIfCancellationRequested();
        return new Snapshot(revision, context.Folder, entries) { Archived = context.Archived };
    }

    private static ((string Folder, bool Archived, long ObjectId) Context, IReadOnlyList<Entry> Entries)
        ReadProjection(SqlConnection conn, SqlTransaction? tx, long contractId, CancellationToken token,
            long? entryId = null, bool signedOnly = false)
    {
        var (context, entries) = ReadProjectionCore(conn, tx, contractId, token, entryId, signedOnly);
        return (context ?? throw new InvalidOperationException("Документ не найден."), entries);
    }

    private static ((string Folder, bool Archived, long ObjectId)? Context, IReadOnlyList<Entry> Entries)
        ReadProjectionCore(SqlConnection conn, SqlTransaction? tx, long contractId, CancellationToken token,
            long? entryId = null, bool signedOnly = false, bool inspectAbsentOwner = false)
    {
        (string Folder, bool Archived, long ObjectId) context;
        var entries = new List<Entry>();
        using (var cmd = new SqlCommand(
            // An archived КП in an active object is still readable, not editable.
            // Use the existing read-only owner-state projection for scoped snapshots.
            ContextSql("", ownedMutation: tx is not null, inspectAbsentOwner: inspectAbsentOwner) + "; " +
            EntrySelect(legacy: tx is null) + " WHERE contract_id=@c" +
            (entryId.HasValue ? " AND id=@entry" : "") +
            (signedOnly ? " AND role=N'signed_contract'" : "") + " ORDER BY added_at,id", conn, tx))
        {
            cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            if (entryId is long selected) cmd.Parameters.Add("@entry", SqlDbType.BigInt).Value = selected;
            using var registration = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            if (!reader.Read())
            {
                if (!inspectAbsentOwner) throw new InvalidOperationException("Документ не найден.");
                if (!IsCompleteUnavailableOwnerProjection(reader))
                    throw new InvalidDataException("SQL не подтвердил отсутствие владельца вложений.");
                token.ThrowIfCancellationRequested();
                return (null, Array.Empty<Entry>());
            }
            if (inspectAbsentOwner && (reader.FieldCount != 4 || reader.GetName(3) != "physical_object_id" ||
                reader.IsDBNull(3) || SqlInteger.ReadInt64(reader, 3) != SqlInteger.ReadInt64(reader, 2)))
                throw new InvalidDataException("SQL не подтвердил владельца документа.");
            context = ReadContextRow(reader);
            token.ThrowIfCancellationRequested();
            if (!reader.NextResult())
                throw new InvalidOperationException("Нет списка вложений в ответе SQL.");
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                entries.Add(ReadEntry(reader, legacy: tx is null));
            }
        }
        token.ThrowIfCancellationRequested();
        return (context, entries.AsReadOnly());
    }

    // Called after the owner result is empty. Do not equate an
    // incomplete response or ownerless attachment rows with proven absence.
    internal static bool IsCompleteUnavailableOwnerProjection(DbDataReader reader) =>
        reader.FieldCount == 4 && reader.GetName(2) == "object_id" && reader.GetName(3) == "physical_object_id" &&
        reader.NextResult() && reader.FieldCount == 9 && reader.GetName(0) == "id" &&
        !reader.Read() && !reader.NextResult();

    private static string EntrySelect(bool legacy = false, bool includeOwner = false) =>
        (legacy
            ? "SELECT id,name,path,size,COALESCE(added_by,''),COALESCE(added_at,GETDATE()),COALESCE(note,''),COALESCE(role,''),COALESCE(is_primary,0)"
            : "SELECT id,name,path,size,added_by,added_at,note,role,is_primary") +
        (includeOwner ? ",contract_id" : "") + " FROM dbo.attachments";

    internal static Entry ReadEntry(DbDataReader reader, bool legacy = false)
    {
        var nulls = NullMetadata.None;
        bool ReadNull(int ordinal, NullMetadata field)
        {
            if (legacy || !reader.IsDBNull(ordinal)) return false;
            nulls |= field;
            return true;
        }

        return new Entry(SqlInteger.ReadInt64(reader, 0), reader.GetString(1), reader.GetString(2),
            SqlInteger.ReadInt64(reader, 3),
            ReadNull(4, NullMetadata.AddedBy) ? "" : reader.GetString(4),
            ReadNull(5, NullMetadata.AddedAt) ? DateTime.MinValue : reader.GetDateTime(5),
            ReadNull(6, NullMetadata.Note) ? "" : reader.GetString(6),
            ReadNull(7, NullMetadata.Role) ? "" : reader.GetString(7),
            !ReadNull(8, NullMetadata.IsPrimary) && Convert.ToBoolean(reader.GetValue(8))) { Nulls = nulls };
    }

    // Read only chosen metadata and, for promotion, the primary set. The shared
    // document attachment scope serializes its writers; row locks guard DML.
    internal static Entry[] ReadMutationEntries(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<long> ids, bool includePrimary)
    {
        var entries = new Dictionary<long, Entry>();
        void Read(SqlCommand command)
        {
            command.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var row = ReadEntry(reader);
                if (SqlInteger.ReadInt64(reader, 9) != contractId)
                    throw new SqlWriteDependencyException("Вложение перемещено в другой документ.");
                if (!entries.TryAdd(row.Id, row))
                    throw new InvalidDataException("Повторный ID вложения.");
            }
            if (reader.NextResult()) throw new InvalidDataException("Лишний результат SQL вложений.");
        }
        if (includePrimary)
        {
            using var primary = new SqlCommand(EntrySelect(includeOwner: true) +
                " WITH (HOLDLOCK) WHERE contract_id=@c AND is_primary=1", conn, tx);
            Read(primary);
        }
        foreach (var batch in ids.Where(id => !entries.ContainsKey(id)).ToArray().Chunk(200))
        {
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            for (var i = 0; i < batch.Length; i++)
                cmd.Parameters.Add("@id" + i, SqlDbType.BigInt).Value = batch[i];
            // The physical ID is global. A moved row is not a deleted row.
            cmd.CommandText = EntrySelect(includeOwner: true) + " WITH (UPDLOCK) WHERE id IN (" +
                string.Join(",", Enumerable.Range(0, batch.Length).Select(i => "@id" + i)) + ")";
            Read(cmd);
        }
        return entries.Values.OrderBy(row => row.Id).ToArray();
    }

    internal static (string Folder, bool Archived, long ObjectId) ReadContext(SqlConnection conn, SqlTransaction? tx,
        long contractId, CancellationToken token = default, bool requireGeneratedIdentity = false, bool ownedMutation = false)
    {
        var hint = tx is null ? "" : " WITH (HOLDLOCK)";
        using var cmd = new SqlCommand((requireGeneratedIdentity ? SqlWriteGeneratedIds.RequireFixtureColumnSql : "") +
            ContextSql(hint, ownedMutation), conn, tx);
        cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
        token.ThrowIfCancellationRequested();
        using var registration = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) throw new InvalidOperationException("Документ не найден.");
        token.ThrowIfCancellationRequested();
        return ReadContextRow(reader);
    }

    private static string ContextSql(string hint, bool ownedMutation = false, bool inspectAbsentOwner = false) =>
        "SELECT COALESCE(o.folder,N'')," +
        (ownedMutation
            ? "CASE WHEN " + (hint.Length != 0
                ? SqlServerWorkspace.KpArchiveExistsForContractSql
                // Preflight runs in a read-only snapshot before file staging; only writes take marker range locks.
                : "EXISTS (SELECT 1 FROM dbo.meta AS km " +
                    "WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)") +
                " THEN CONVERT(bit,1) ELSE o.archived END"
            : "o.archived") +
        ",c.object_id" + (inspectAbsentOwner ? ",o.id AS physical_object_id" : "") +
        " FROM dbo.contracts c" + hint + (inspectAbsentOwner ? " LEFT JOIN dbo.objects o" : " JOIN dbo.objects o") +
        hint + " ON o.id=c.object_id WHERE c.id=@c";

    private static (string Folder, bool Archived, long ObjectId) ReadContextRow(DbDataReader reader) =>
        (reader.GetString(0), reader.IsDBNull(1) || Convert.ToBoolean(reader.GetValue(1)), SqlInteger.ReadInt64(reader, 2));

    internal static SqlWriteScopePlan MutationScope(long objectId, long contractId, SqlWriteTarget target,
        bool readsFolder = false) => new([
        new(new(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
        // Registration validates the native object folder; metadata-only
        // changes do not depend on it. Match the existing object header fence.
        ..(readsFolder ? new[] { new SqlWriteScopeRequest(
            new(SqlWriteEntity.Object, objectId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared) }
            : Array.Empty<SqlWriteScopeRequest>()),
        new(new(SqlWriteEntity.Contract, contractId, SqlWriteScopeRole.State), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, contractId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, contractId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Shared),
        new(new(SqlWriteEntity.Contract, contractId, SqlWriteScopeRole.Membership, "attachments"), SqlWriteLockMode.Exclusive),
        SqlPlainPositionRead.FieldScope(target, SqlWriteLockMode.Exclusive)
    ]);

    private static string Check(SqlConnection conn, SqlTransaction tx, long contractId, string expected)
    {
        var revision = SqlServerDatabase.LockRevision(conn, tx);
        if (string.IsNullOrWhiteSpace(revision) || revision != expected)
            throw new DBConcurrencyException("Данные изменились. Обновите вложения.");
        var context = ReadContext(conn, tx, contractId);
        if (context.Archived)
            throw new InvalidOperationException("Вложения архивной карточки доступны только для просмотра.");
        return context.Folder;
    }

    private static void Log(SqlConnection conn, SqlTransaction tx, long contractId, string action, string details)
    {
        using var cmd = new SqlCommand(
            "INSERT dbo.change_log(ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES(SYSDATETIME(),@user,N'contract',@c,@action,@details,@c,(SELECT object_id FROM dbo.contracts WHERE id=@c))", conn, tx);
        cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        cmd.Parameters.Add("@action", SqlDbType.NVarChar, 32).Value = action;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        cmd.ExecuteNonQuery();
    }

    public static string StorageFolder(string connectionString, long contractId, string objectFolder)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        var builder = new SqlConnectionStringBuilder(connectionString);
        var db = builder.InitialCatalog;
        if (GmcSmeta.Core.Isolation.IsolatedProfile.Active)
        {
            GmcSmeta.Core.Isolation.IsolatedProfile.ValidateConnection(builder);
            return IsolatedStorageFolder(GmcSmeta.Core.Isolation.IsolatedProfile.ProfileRoot, contractId);
        }
        if (contractId <= 0 || string.IsNullOrWhiteSpace(objectFolder) ||
            !Path.IsPathFullyQualified(objectFolder) ||
            !objectFolder.StartsWith(@"\\", StringComparison.Ordinal) ||
            objectFolder.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            objectFolder.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            db.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch == '_')))
            throw new InvalidOperationException("Укажите существующую общую UNC-папку объекта. Локальный архив не используется.");
        return Path.Combine(Path.GetFullPath(objectFolder), "Договоры", db, contractId.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // The isolated profile is already unique to the database. Do not use the
    // object UNC folder (even when it happens to exist on the office network).
    public static string IsolatedStorageFolder(string profileRoot, long contractId)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        return GmcSmeta.Core.Isolation.IsolatedProfile.RequireUnredirectedProfilePath(profileRoot,
            Path.Combine(profileRoot, "workspace", "attachments",
                contractId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    public sealed class RegistrationUnconfirmedException : InvalidOperationException
    {
        internal RegistrationUnconfirmedException(IReadOnlyList<NewFile> files, Exception error)
            : base("Регистрация вложений не подтверждена. Перед повтором проверьте список. Файлы сохранены:\n" +
                string.Join("\n", files.Select(file => file.Path)), error) { }
    }

    public static string Register(string connectionString, long contractId, IReadOnlyList<NewFile> files,
        bool signed, string expectedRevision)
    {
        var commitStarted = false;
        try { return RegisterCore(connectionString, contractId, files, signed, expectedRevision, ref commitStarted); }
        catch (Exception error) when (commitStarted)
        {
            // COMMIT or subsequent provider cleanup may fail after SQL persisted the paths.
            throw new RegistrationUnconfirmedException(files, error);
        }
    }

    private static string RegisterCore(string connectionString, long contractId, IReadOnlyList<NewFile> files,
        bool signed, string expectedRevision, ref bool commitStarted)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        ValidateRegistration(files, signed);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var folder = StorageFolder(connectionString, contractId, Check(conn, tx, contractId, expectedRevision));
        ApplyRegistration(conn, tx, contractId, files, signed, folder);
        var revision = SqlServerDatabase.BumpPositionRevision(conn, tx);
        commitStarted = true;
        tx.Commit();
        return revision;
    }

    internal static void ValidateRegistration(IReadOnlyList<NewFile> files, bool signed)
    {
        if (files.Count == 0 || files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count || files.Any(f => f.Size < 0 || f.Name.Length == 0 || f.Name.Length > 255 ||
            f.Name != Path.GetFileName(f.Name) || !Path.IsPathFullyQualified(f.Path) ||
            (signed && !Path.GetExtension(f.Path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException("Некорректные вложения.");
    }

    internal readonly record struct RegistrationAudit(long Id, string AddedBy, DateTime AddedAt)
    {
        internal bool Matches(Entry row) => row.Id == Id && row.AddedBy == AddedBy && row.AddedAt == AddedAt &&
            (row.Nulls & (NullMetadata.AddedBy | NullMetadata.AddedAt)) == 0;
    }

    internal static RegistrationAudit ReadRegistrationAudit(DbDataReader reader, int author, int timestamp)
    {
        if (reader.IsDBNull(author) || reader.IsDBNull(timestamp))
            throw new InvalidDataException("Нет нативного автора или даты регистрации вложения.");
        return new(SqlInteger.ReadInt64(reader, 0), reader.GetString(author), reader.GetDateTime(timestamp));
    }

    internal static RegistrationAudit ReadRegistrationOutput(DbDataReader reader)
    {
        if (reader.FieldCount != 3 || reader.GetName(0) != "id" ||
            reader.GetName(1) != "added_by" || reader.GetName(2) != "added_at")
            throw new InvalidDataException("Неверная форма результата регистрации вложения.");
        if (!reader.Read())
            throw new DBConcurrencyException("Вложение не добавлено (возможно, путь уже зарегистрирован).");
        var audit = ReadRegistrationAudit(reader, 1, 2);
        if (audit.Id <= 0 || reader.Read() || reader.NextResult())
            throw new InvalidDataException("Не подтверждён единственный ID регистрации вложения.");
        return audit;
    }

    // Shared business DML. The caller owns validation, admission, and the transaction.
    internal static long[] ApplyRegistration(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<NewFile> files, bool signed, string folder, Action<RegistrationAudit>? captureAudit = null)
    {
        var ids = new List<long>(files.Count);
        foreach (var file in files)
        {
            GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(file.Path);
            if (!string.Equals(Path.GetDirectoryName(Path.GetFullPath(file.Path)), folder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Папка объекта изменилась или файл находится вне тестового архива.");
            // Capture the values actually emitted by the INSERT in this same
            // batch. Re-reading the clock or username would not prove them.
            using var cmd = new SqlCommand(
                (captureAudit is null ? "SET NOCOUNT ON; DECLARE @made TABLE(id bigint NOT NULL); " :
                    "SET NOCOUNT ON; DECLARE @made TABLE(id bigint NOT NULL,added_by nvarchar(64) NOT NULL,added_at datetime2(7) NOT NULL); ") +
                "INSERT dbo.attachments(contract_id,name,path,size,role,is_primary,note,added_by,added_at) " +
                (captureAudit is null ? "OUTPUT INSERTED.id INTO @made " :
                    "OUTPUT INSERTED.id,INSERTED.added_by,INSERTED.added_at INTO @made ") +
                "SELECT @c,@n,@p,@s,@role,0,N'',@u,SYSDATETIME() WHERE NOT EXISTS " +
                "(SELECT 1 FROM dbo.attachments WITH(UPDLOCK,HOLDLOCK) WHERE contract_id=@c AND path=@p); " +
                (captureAudit is null ? "SELECT id FROM @made;" : "SELECT id,added_by,added_at FROM @made;"), conn, tx);
            cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            cmd.Parameters.Add("@n", SqlDbType.NVarChar, 255).Value = file.Name;
            cmd.Parameters.Add("@p", SqlDbType.NVarChar, -1).Value = file.Path;
            cmd.Parameters.Add("@s", SqlDbType.BigInt).Value = file.Size;
            cmd.Parameters.Add("@role", SqlDbType.NVarChar, 32).Value = signed ? "signed_contract" : "";
            cmd.Parameters.Add("@u", SqlDbType.NVarChar, 64).Value = Environment.UserName;
            if (captureAudit is null)
            {
                var inserted = cmd.ExecuteScalar();
                if (inserted is null or DBNull) throw new DBConcurrencyException("Вложение не добавлено (возможно, путь уже зарегистрирован).");
                ids.Add(SqlInteger.RequireInt64(inserted));
            }
            else
            {
                using var reader = cmd.ExecuteReader();
                var audit = ReadRegistrationOutput(reader);
                ids.Add(audit.Id);
                captureAudit(audit);
            }
            Log(conn, tx, contractId, "attach", file.Name);
        }
        if (signed) EnsurePrimary(conn, tx, contractId, ids[0]);
        return ids.ToArray();
    }

    // Preserve any existing primary; the first explicitly classified PDF becomes primary.
    private static void EnsurePrimary(SqlConnection conn, SqlTransaction tx, long contractId, long id)
    {
        using var cmd = new SqlCommand(
            "UPDATE dbo.attachments SET is_primary=1 WHERE id=@id AND contract_id=@c AND role=N'signed_contract' AND NOT EXISTS " +
            "(SELECT 1 FROM dbo.attachments WHERE contract_id=@c AND role=N'signed_contract' AND is_primary=1)", conn, tx);
        cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
        cmd.ExecuteNonQuery();
    }

    public static string SetSigned(string connectionString, long contractId, long id, string expectedPath,
        bool signed, bool primary, string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (id <= 0 || primary && !signed) throw new ArgumentException("Некорректная отметка.");
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        Check(conn, tx, contractId, expectedRevision);
        using (var read = new SqlCommand("SELECT path FROM dbo.attachments WHERE id=@id AND contract_id=@c", conn, tx))
        {
            read.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            read.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            if (read.ExecuteScalar() is not string path || path != expectedPath)
                throw new DBConcurrencyException("Выбранный файл изменился.");
            if (signed && !Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Выберите PDF.");
        }
        // Python marks the selected file primary when no signed primary exists.
        if (signed && !primary)
        {
            using var existing = new SqlCommand("SELECT COUNT_BIG(*) FROM dbo.attachments WHERE contract_id=@c AND role=N'signed_contract' AND is_primary=1", conn, tx);
            existing.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            primary = SqlInteger.RequireInt64(existing.ExecuteScalar()) == 0;
        }
        ApplyRole(conn, tx, contractId, id, signed, primary);
        var revision = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return revision;
    }

    internal static void ApplyRole(SqlConnection conn, SqlTransaction tx, long contractId, long id,
        bool signed, bool primary)
    {
        if (primary)
        {
            using var reset = new SqlCommand("UPDATE dbo.attachments SET is_primary=0 WHERE contract_id=@c AND is_primary=1", conn, tx);
            reset.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            reset.ExecuteNonQuery();
        }
        using (var update = new SqlCommand(
            "UPDATE dbo.attachments SET role=@role,is_primary=CASE WHEN @signed=0 THEN 0 WHEN @primary=1 THEN 1 WHEN role=N'signed_contract' THEN is_primary ELSE 0 END " +
            "WHERE id=@id AND contract_id=@c", conn, tx))
        {
            update.Parameters.Add("@role", SqlDbType.NVarChar, 32).Value = signed ? "signed_contract" : "";
            update.Parameters.Add("@signed", SqlDbType.Bit).Value = signed;
            update.Parameters.Add("@primary", SqlDbType.Bit).Value = primary;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            update.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            if (update.ExecuteNonQuery() != 1) throw new DBConcurrencyException("Файл не найден.");
        }
        Log(conn, tx, contractId, "attach", signed ? $"Подписанный PDF #{id}" : $"Снята отметка PDF #{id}");
    }

    public static string Delete(string connectionString, long contractId, IReadOnlyList<long> ids, string expectedRevision)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
        if (ids.Count == 0 || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Count)
            throw new ArgumentException("Некорректный выбор файлов.");
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        Check(conn, tx, contractId, expectedRevision);
        ApplyDelete(conn, tx, contractId, ids);
        var revision = SqlServerDatabase.BumpPositionRevision(conn, tx);
        tx.Commit();
        return revision;
    }
    internal static void ApplyDelete(SqlConnection conn, SqlTransaction tx, long contractId,
        IReadOnlyList<long> ids)
    {
        foreach (var id in ids)
        {
            using var cmd = new SqlCommand("DELETE FROM dbo.attachments WHERE id=@id AND contract_id=@c", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@c", SqlDbType.BigInt).Value = contractId;
            if (cmd.ExecuteNonQuery() != 1) throw new DBConcurrencyException("Файл уже удалён или принадлежит другому документу.");
            Log(conn, tx, contractId, "detach", $"Вложение #{id}");
        }
    }
}
