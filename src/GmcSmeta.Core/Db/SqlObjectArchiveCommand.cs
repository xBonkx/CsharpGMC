using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Runtime.InteropServices;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal sealed class SqlObjectArchiveCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_object_archive";
        private const int MaxMembers = 2_000;
        internal enum Action { Archive, Restore, Year }
        internal sealed record NativeState(long Id, string Name, bool? Archived, DateTime? ArchivedOn, string Header);
        internal sealed record Basis(SqlWriteFeedCursor Cursor, NativeState State, string Members,
            IReadOnlyList<DocRow> Documents, DateTime Today);
        internal string FixtureNonce { get; }
        public string Kind => FixtureKind;
        internal SqlWriteIntent Intent { get; }
        internal Basis Original { get; }
        internal Action Operation { get; }
        internal DateTime? PlannedDate { get; }
        private bool PlannedArchived => Operation != Action.Restore;
        private long ObjectId => Original.State.Id;

        internal SqlObjectArchiveCommand(string nonce, Basis basis, Action action, int? year, Guid operation, Guid session)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || basis.Cursor.IsPartial ||
                basis.State.Id <= 0 || !Enum.IsDefined(action) || (action == Action.Year) != year.HasValue ||
                (basis.State.Archived == true) == (action == Action.Archive))
                throw new SqlWriteDependencyException("Изменилось исходное состояние архива объекта.");
            FixtureNonce = nonce;
            Original = basis;
            Operation = action;
            PlannedDate = action switch
            {
                Action.Archive => DateTime.SpecifyKind(basis.Today.Date, DateTimeKind.Unspecified),
                Action.Restore => null,
                Action.Year => ObjectArchiveDateInYear(basis.State.ArchivedOn ?? basis.Today, year!.Value),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
            var changes = new List<SqlWriteChange>();
            if (action != Action.Year)
                changes.Add(new(Target("archived"), SqlWriteValue.From(basis.State.Archived), SqlWriteValue.From(PlannedArchived)));
            changes.Add(new(Target("archived_on"), SqlWriteValue.From(basis.State.ArchivedOn), SqlWriteValue.From(PlannedDate)));
            Intent = new(operation, session, Kind, changes,
                [new(Target("archive_owner"), SqlWriteValue.From(SqlActSignatureCommand.Digest(new
                    { basis.State.Header, basis.State.Archived, basis.State.ArchivedOn, basis.Members, Operation })))],
                protocolEpoch: basis.Cursor.ProtocolEpoch);
        }

        private SqlWriteTarget Target(string name) => new(SqlWriteEntity.Object, ObjectId, name);
        private void RequireExact(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Expected exact object archive intent.", nameof(intent));
        }
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            return new([
                new(new(SqlWriteEntity.Object, ObjectId, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Object, ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Object, ObjectId, SqlWriteScopeRole.Identity), SqlWriteLockMode.Shared),
                ..intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))
            ]);
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireExact(intent);
        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("The object archive requires post-journal verification.");

        private static bool ReviewedArchiveShape(SqlConnection conn, SqlTransaction tx, CancellationToken token)
        {
            const string sql = """
                SELECT CASE WHEN EXISTS (
                    SELECT 1 FROM sys.indexes i JOIN sys.index_columns k
                      ON i.object_id=k.object_id AND i.index_id=k.index_id AND k.key_ordinal=1
                    JOIN sys.columns c ON c.object_id=k.object_id AND c.column_id=k.column_id
                    WHERE i.object_id=OBJECT_ID(N'dbo.contracts',N'U') AND i.name=N'IX_s1_subject_object_docs'
                        AND i.type IN(1,2) AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                        AND i.allow_row_locks=1 AND c.name=N'object_id' AND c.system_type_id=c.user_type_id
                        AND c.system_type_id=TYPE_ID(N'bigint') AND c.is_computed=0
                        AND NOT EXISTS (
                            SELECT 1 FROM (VALUES (2,N'kind'),(3,N'id')) AS required(ordinal,col)
                            WHERE NOT EXISTS(
                                SELECT 1 FROM sys.index_columns n JOIN sys.columns f
                                    ON f.object_id=n.object_id AND f.column_id=n.column_id
                                WHERE n.object_id=i.object_id AND n.index_id=i.index_id
                                   AND n.key_ordinal=required.ordinal AND n.is_descending_key=0 AND f.name=required.col
                            )
                        )
                ) AND EXISTS (
                    SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.objects',N'U')
                       AND c.name=N'archived_on' AND c.system_type_id=c.user_type_id
                       AND c.system_type_id=TYPE_ID(N'date') AND c.is_nullable=1 AND c.is_computed=0
                ) AND EXISTS (
                    SELECT 1 FROM sys.columns c WHERE c.object_id=OBJECT_ID(N'dbo.objects',N'U')
                       AND c.name=N'archived' AND c.system_type_id=c.user_type_id
                       AND c.system_type_id=TYPE_ID(N'bit') AND c.is_computed=0
                ) THEN 1 ELSE 0 END;
                """;
            using var cmd = new SqlCommand(sql, conn, tx);
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            return SqlFlag.Require(SqlReadCancellation.Scalar(cmd, token));
        }

        private static NativeState? ReadState(SqlConnection conn, SqlTransaction tx, long id, bool locked,
            CancellationToken token)
        {
            using var cmd = new SqlCommand("""
                SELECT id,name,archived,archived_on,customer,address,folder,note,created_at,customer_full,site_full,
                    cust_org,cust_post,cust_name,second_role,second_org,second_post,second_name,work_title,form,works_start
                FROM dbo.objects
                """ + (locked ? " WITH(UPDLOCK,HOLDLOCK)" : "") + " WHERE id=@id;", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            if (!reader.Read()) return null;
            var textLeft = 400_000;
            var state = new NativeState(SqlInteger.ReadInt64(reader, 0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetBoolean(2), reader.IsDBNull(3) ? null : reader.GetDateTime(3),
                SqlActSignatureCommand.Digest(new { name = DigestFields(reader, 1, 2, ref textLeft),
                    fields = DigestFields(reader, 4, reader.FieldCount, ref textLeft) }));
            if (reader.Read() || reader.NextResult()) throw new DBConcurrencyException("Неоднозначная карточка архива.");
            return state;
        }

        // Hash UTF-16 code units, not normalized display or lossy JSON strings.
        private static object?[] DigestFields(DbDataReader row, int start, int end, ref int textLeft, int maxText = 400_000)
        {
            var values = new object?[end - start];
            for (var i = start; i < end; i++)
            {
                if (row.GetFieldType(i) == typeof(string) && !row.IsDBNull(i))
                {
                    var chars = row.GetChars(i, 0, null, 0, 0);
                    if (chars > maxText || chars > textLeft)
                        throw new SqlWriteDependencyException("Состав реквизитов превышает проверенный предел архива.");
                    textLeft -= (int)chars;
                }
                values[i - start] = row.GetValue(i) switch
                {
                    DBNull => null,
                    string text => Convert.ToHexString(MemoryMarshal.AsBytes(text.AsSpan())),
                    object native => native
                };
            }
            return values;
        }

        private static (long[] Ids, string Digest) ReadMembers(SqlConnection conn, SqlTransaction tx,
            long owner, bool locked, CancellationToken token)
        {
            using var cmd = new SqlCommand("""
                SELECT TOP(@take) id,kind,name,number,[date],base_contract_id,stage_of,stage_no,stage_rest,locked,
                    agreement_id,annex_number,company_id,form,ks_site_part,declared_material,declared_total,stage_sum,
                    locked_by,locked_at
                FROM dbo.contracts WITH(FORCESEEK(IX_s1_subject_object_docs(object_id))
                """ + (locked ? ",HOLDLOCK" : "") + ") WHERE object_id=@owner ORDER BY kind,id;", conn, tx);
            cmd.Parameters.Add("@owner", SqlDbType.BigInt).Value = owner;
            cmd.Parameters.Add("@take", SqlDbType.Int).Value = MaxMembers + 1;
            using var cancellation = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            var ids = new List<long>();
            var rows = new List<string>();
            var textLeft = 4_000_000;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (ids.Count == MaxMembers) throw new SqlWriteDependencyException("В папке больше 2000 документов; один безопасный проход не подтверждён.");
                ids.Add(SqlInteger.ReadInt64(reader, 0));
                rows.Add(SqlActSignatureCommand.Digest(DigestFields(reader, 1, reader.FieldCount, ref textLeft, maxText: 2_000)));
            }
            if (reader.NextResult()) throw new DBConcurrencyException("Неоднозначные документы архива.");
            return (ids.ToArray(), SqlActSignatureCommand.Digest(new { ids, rows }));
        }

        internal static Task<Basis> CaptureAsync(string connection, string nonce, SqlWriteFeedCursor displayed,
            ObjectRow shown, CancellationToken token = default) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, ct) =>
            {
                var checkpoint = SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn, tx, ct, displayed, null, null);
                if (!checkpoint.Cursor.IsCompletedContinuationOf(displayed) || !checkpoint.EnabledKinds.Contains(FixtureKind) ||
                    !ReviewedArchiveShape(conn, tx, ct))
                    throw new SqlWriteDependencyException("Архив папки S-01 не допущен в этой тестовой сессии.");
                var before = ReadState(conn, tx, shown.Id, false, ct);
                if (before is null || before.Name != shown.Name || (before.Archived == true) != shown.Archived ||
                    (before.ArchivedOn?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "") != shown.ArchivedOn)
                    throw new SqlWriteDependencyException("Папка изменилась, обновите список.");
                var native = ReadMembers(conn, tx, shown.Id, false, ct);
                var docs = Workspace.ReadObjectDocumentMetadata(conn, shown.Id, tx, ct);
                if (!native.Ids.Order().SequenceEqual(docs.Select(d => (long)d.Id).Order()))
                    throw new SqlWriteDependencyException("Не подтверждён состав документов папки.");
                return new Basis(checkpoint.Cursor, before, native.Digest, docs.AsReadOnly(), DateTime.Today);
            }, token);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireExact(intent);
            if (!ReviewedArchiveShape(conn, tx, default) ||
                ReadState(conn, tx, ObjectId, true, default) != Original.State ||
                ReadMembers(conn, tx, ObjectId, true, default).Digest != Original.Members)
                throw new SqlWriteDependencyException("Папка, её состояние или состав документов изменились.");
            var action = Operation switch { Action.Archive => "archive", Action.Restore => "unarchive", _ => "archive_year" };
            var details = Operation == Action.Year
                ? $"{Original.State.Name}: {(Original.State.ArchivedOn ?? Original.Today).Year} → {PlannedDate!.Value.Year}"
                : Original.State.Name;
            var audit = ApplyObjectArchiveCore(conn, tx, ObjectId, Operation == Action.Year ? null : PlannedArchived,
                PlannedDate, action, details, exactAudit: true)!;
            var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            // Exact native data and membership after the last write, including
            // audit/journal triggers. The bounded owner index range is still held.
            if (ReadState(conn, tx, ObjectId, true, default) !=
                    (Original.State with { Archived = PlannedArchived, ArchivedOn = PlannedDate }) ||
                ReadMembers(conn, tx, ObjectId, true, default).Digest != Original.Members)
                throw new DBConcurrencyException("Изменились реквизиты или документы архива после записи.");
            using var proof = new SqlCommand("""
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WHERE id=@audit AND ts=@timestamp;
                """, conn, tx);
            proof.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.AuditId;
            proof.Parameters.Add("@timestamp", SqlDbType.DateTime2).Value = audit.Timestamp;
            using var reader = proof.ExecuteReader();
            RequireExactWorkspaceAudit(reader, audit);
            return receipt;
        }

        internal bool IsPublished(SqlConnection conn, SqlTransaction tx, Guid session, SqlWriteExecutionResult result,
            CancellationToken token)
        {
            _ = SqlWriteReceipt.RequireConfirmed(session, Intent, result);
            SqlFeedSnapshot.RequireSnapshot(conn, tx);
            var current = ReadState(conn, tx, ObjectId, false, token);
            return current is not null && current.Id == ObjectId && current.Archived == PlannedArchived &&
                SqlWriteValue.From(PlannedDate).MatchesNative(current.ArchivedOn);
        }
    }
}
