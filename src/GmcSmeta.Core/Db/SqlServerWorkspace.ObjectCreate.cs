using System.Data;
using System.Text;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerWorkspace
{
    internal sealed record ExcelObjectEvidence(long Id, DateTime CreatedAt, WorkspaceAuditEvidence Audit);

    internal static ExcelObjectEvidence InsertOwnedExcelObject(SqlConnection conn, SqlTransaction tx, string name)
    {
        var values = ValidateObject(new ObjectProperties(name));
        var (id, created) = InsertObject(conn, tx, values);
        if (id > int.MaxValue) throw new DBConcurrencyException("ID объекта не помещается в навигацию.");
        var audit = Log(conn, tx, "object", id, "create", values.Name, null, id, captureExact: true)
            ?? throw new DBConcurrencyException("Не подтверждена история создания объекта из Excel.");
        return new(id, created, audit);
    }

    internal sealed class SqlObjectCreateCommand : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_object_create";
        internal sealed record NativeTag(string Key, string? Name);
        internal sealed record Basis(SqlWriteFeedCursor Cursor, IReadOnlyList<NativeTag> Tags)
        {
            internal IReadOnlyList<ObjectTag> Choices =>
                [new("", "— обычный"), .. Tags.Select(tag => new ObjectTag(tag.Key, tag.Name ?? tag.Key))];
        }
        internal sealed record Created(int Id, Workspace.ScopedObjectNavigation? Navigation, SqlWriteFeedCursor Cursor);
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        public string Kind => FixtureKind;
        private readonly Basis basis;
        private readonly ObjectProperties desired;
        private readonly NativeTag? tag;
        private static readonly UTF8Encoding StrictText = new(false, true);

        internal SqlObjectCreateCommand(string nonce, Basis basis, ObjectProperties input, Guid operation, Guid owner)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || basis.Cursor.IsPartial)
                throw new SqlWriteDependencyException("Нужен подтверждённый снимок S-01.");
            FixtureNonce = nonce;
            this.basis = basis;
            desired = ValidateObject(input);
            if (desired.Form.Length != 0)
                tag = basis.Tags.SingleOrDefault(value => value.Key == desired.Form) ??
                    throw new SqlWriteDependencyException("Выбранная форма не подтверждена.");
            foreach (var value in new[] { desired.Name, desired.Customer, desired.Address, desired.Folder,
                         desired.Note, desired.Form, tag?.Name })
                if (value is not null) _ = StrictText.GetByteCount(value);
            // Logical collection target, not a row ID. The generated real ID is in the journal.
            var target = new SqlWriteTarget(SqlWriteEntity.Object, 1, "object_creation");
            Intent = new(operation, owner, FixtureKind,
                [new(target, SqlWriteValue.From(null), SqlWriteValue.From(SqlActSignatureCommand.Digest(new { desired, tag })))],
                protocolEpoch: basis.Cursor.ProtocolEpoch);
        }

        internal static Task<Basis> CaptureAsync(string connection, string nonce, SqlWriteFeedCursor displayed) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(connection, nonce, (conn, tx, token) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, displayed);
                if (!cursor.IsCompletedContinuationOf(displayed))
                    throw new SqlWriteDependencyException("Изменились данные окна S-01. Обновите список и повторите.");
                if (!SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn, tx, token).Contains(FixtureKind))
                    throw new SqlWriteDependencyException("«Новый договор» создаёт карточку объекта. На этой базе команда не включена. Обратитесь к администратору.");
                if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, token))
                    throw new SqlWriteDependencyException("База S-01 не подтверждает ID новой карточки: нет поля в журнале. Обратитесь к администратору.");
                using var cmd = new SqlCommand("SELECT TOP(513) [key],name FROM dbo.tags ORDER BY name,[key];", conn, tx);
                using var cancel = SqlReadCancellation.Register(cmd, token);
                using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
                var tags = new List<NativeTag>();
                while (reader.Read()) tags.Add(new(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
                if (tags.Count > 512 || reader.NextResult())
                    throw new SqlWriteDependencyException("Список форм не подтверждён.");
                return new Basis(cursor, tags.Where(t => t.Key.Length != 0).ToArray());
            }, default);

        private void RequireExact(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new ArgumentException("Expected exact object creation intent.", nameof(intent));
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireExact(intent);
            // SQL IDENTITY owns key allocation; this lock covers only the object-creation route,
            // not foreign cell edits, the journal epoch, or the rest of the database.
            return new([new(new(SqlWriteEntity.Object, 1, SqlWriteScopeRole.Structure, "object_creation"), SqlWriteLockMode.Exclusive)]);
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireExact(intent);
            if (!SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, default))
                throw new SqlWriteDependencyException("Нет журнала ID создания объекта.");
            RequireTag(conn, tx);
        }

        private void RequireTag(SqlConnection conn, SqlTransaction tx)
        {
            if (tag is null) return;
            using var cmd = new SqlCommand("SELECT TOP(2) [key],name FROM dbo.tags WITH(HOLDLOCK) WHERE [key]=@key;", conn, tx);
            cmd.Parameters.Add("@key", SqlDbType.NVarChar, 32).Value = tag.Key;
            using var reader = cmd.ExecuteReader();
            if (!reader.Read() || reader.GetString(0) != tag.Key ||
                (reader.IsDBNull(1) ? null : reader.GetString(1)) != tag.Name || reader.Read())
                throw new SqlWriteDependencyException("Выбранная форма изменилась. Снова откройте создание объекта.");
        }

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            throw new InvalidOperationException("Object creation requires protected post-journal verification.");

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
        {
            RequireExact(intent);
            var (id, createdAt) = InsertObject(conn, tx, desired);
            if (id > int.MaxValue) throw new DBConcurrencyException("ID объекта не помещается в навигацию.");
            var audit = Log(conn, tx, "object", id, "create", desired.Name, null, id, captureExact: true)
                ?? throw new DBConcurrencyException("Не подтверждена история создания объекта.");
            var generated = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [id]);
            var change = intent.Changes.Single();
            var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
                { GeneratedIdentity = generated };
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);

            RequireCreatedObject(conn, tx, id, createdAt, audit);
            RequireTag(conn, tx);
            if (ReadCreatedIdentity(conn, tx, intent, default) is not { } stored ||
                !generated.AsSpan().SequenceEqual(stored))
                throw new DBConcurrencyException("Не подтверждена квитанция нового объекта.");
            return receipt;
        }

        // Both admitted creation phases require the installed generated-ID slot.
        // Do not execute the optional legacy column-discovery batch here.
        private static byte[]? ReadCreatedIdentity(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent,
            CancellationToken token) => SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(intent),
                SqlWriteGeneratedIds.PayloadBytes(1), token);

        private void RequireCreatedObject(SqlConnection conn, SqlTransaction tx, long id, DateTime created,
            WorkspaceAuditEvidence audit)
        {
            using var cmd = new SqlCommand("""
                SELECT o.name,o.customer,o.address,o.folder,o.note,o.form,o.created_at
                FROM dbo.objects o WHERE o.id=@id AND o.archived=0 AND o.archived_on IS NULL
                    AND DATALENGTH(o.customer_full)=0 AND DATALENGTH(o.site_full)=0
                    AND DATALENGTH(o.cust_org)=0 AND DATALENGTH(o.cust_post)=0 AND DATALENGTH(o.cust_name)=0
                    AND DATALENGTH(o.second_role)=0 AND DATALENGTH(o.second_org)=0
                    AND DATALENGTH(o.second_post)=0 AND DATALENGTH(o.second_name)=0
                    AND DATALENGTH(o.works_start)=0
                    AND CONVERT(varbinary(512),o.work_title)=CONVERT(varbinary(512),N'Монтаж системы вентиляции')
                    AND NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE object_id=@id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.agreements WHERE object_id=@id)
                    AND NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=@emptyMode);
                SELECT id,[user],entity,entity_id,action,details,contract_id,object_id
                FROM dbo.change_log WHERE id=@audit AND ts=@timestamp;
                """, conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
            cmd.Parameters.Add("@audit", SqlDbType.BigInt).Value = audit.AuditId;
            cmd.Parameters.Add("@timestamp", SqlDbType.DateTime2).Value = audit.Timestamp;
            cmd.Parameters.Add("@emptyMode", SqlDbType.NVarChar, 64).Value = EmptyObjectModeKey(id);
            using var reader = cmd.ExecuteReader();
            var witness = new SqlNativeValueWitness(bufferedSqlText: true);
            string[] exact = [desired.Name, desired.Customer, desired.Address, desired.Folder, desired.Note, desired.Form];
            if (!reader.Read() || exact.Where((value, i) => !witness.Matches(reader, i, SqlWriteValue.From(value))).Any() ||
                reader.IsDBNull(6) || reader.GetDateTime(6) != created || reader.Read() || !reader.NextResult())
                throw new DBConcurrencyException("Не подтверждена пустая карточка созданного объекта.");
            RequireExactWorkspaceAudit(reader, audit);
        }

        internal Task<Created> ReadConfirmedAsync(string connection, Guid owner, SqlWriteExecutionResult result)
        {
            var ack = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
            return SqlFeedSnapshot.RunOwnedSchema32Async(connection, FixtureNonce, (conn, tx, token) =>
            {
                var cursor = SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, token, basis.Cursor);
                if (!cursor.IsCompletedContinuationOf(basis.Cursor))
                    throw new SqlWriteDependencyException("Не подтверждён снимок нового объекта.");
                var stored = ReadCreatedIdentity(conn, tx, Intent, token);
                if (stored is null || ack.GeneratedIdentity is { } acknowledged && !acknowledged.AsSpan().SequenceEqual(stored))
                    throw new InvalidDataException("Не подтверждён ID нового объекта.");
                var id = checked((int)SqlWriteGeneratedIds.Decode(stored, Intent, FixtureNonce, 1).Single());
                using var cmd = new SqlCommand("SELECT archived FROM dbo.objects WHERE id=@id;", conn, tx);
                cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = id;
                using var cancel = SqlReadCancellation.Register(cmd, token);
                var isActive = cmd.ExecuteScalar() is bool archived && !archived;
                return new Created(id, isActive ? Workspace.ReadScopedObjectNavigation(conn, tx, id, null, cursor, token) : null, cursor);
            }, default);
        }
    }
}
