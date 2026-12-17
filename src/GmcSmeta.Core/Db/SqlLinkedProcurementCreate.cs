using System.Collections.Immutable;
using System.Data;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

public static partial class SqlServerProcurement
{
    // Replaces no existing original. It is issued only from the same
    // authoritative Snapshot that showed a root with no procurement PK.
    internal sealed record LinkedNoteOriginal(BuyRow Row, int ContractId, long ObjectId,
        string Form, long? CatalogId, Guid Epoch, string Nonce);

    private const string LinkedNoteOwnerSql = """
        JOIN dbo.systems sy{ownerLock} ON sy.id=p.system_id
        JOIN dbo.contracts c{ownerLock} ON c.id=sy.contract_id
        JOIN dbo.objects o{ownerLock} ON o.id=c.object_id
        """;

    // Ordinary standalone KP roots, including an independent extra created
    // without procurement. Prove eligibility again after the last write.
    private const string LinkedNoteEligibility = """
        c.id=@id AND CONVERT(nvarchar(16),c.kind) COLLATE Latin1_General_100_BIN2=N'kp'
        AND DATALENGTH(CONVERT(nvarchar(max),c.kind))=DATALENGTH(N'kp') AND c.locked=0 AND o.archived=0
        AND c.stage_of IS NULL AND ISNULL(c.stage_rest,0)=0
        AND c.base_contract_id IS NULL AND c.company_id IS NULL AND c.agreement_id IS NULL
        AND DATALENGTH(c.annex_number)=0
        AND (DATALENGTH(c.form)=0 OR
            CONVERT(nvarchar(16),c.form) COLLATE Latin1_General_100_BIN2=N'kp'
            AND DATALENGTH(CONVERT(nvarchar(max),c.form))=DATALENGTH(N'kp'))
        AND sy.stage_sys_src IS NULL AND p.parent_id IS NULL AND p.stage_src IS NULL
        AND (p.out_of_kp=0 OR (p.out_of_kp=1 AND p.catalog_item_id IS NULL))
        AND p.name IS NOT NULL AND p.unit IS NOT NULL
        AND DATALENGTH(p.name)<=131072 AND DATALENGTH(p.unit)<=131072 AND DATALENGTH(c.form)<=128
        AND NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND [value] IS NOT NULL)
        AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links WHERE document_id=c.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id OR d.base_contract_id=c.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.positions q WHERE q.parent_id=p.id OR q.stage_src=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.act_lines WHERE position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE position_id=p.id)
        AND NOT EXISTS(SELECT 1 FROM dbo.movements WHERE position_id=p.id)
        """;

    // Appended to the existing scope result only for the existing owned
    // reader. An ordinary or disabled load adds no command/result set.
    private const string LinkedNoteAdmissionColumn =
        ", CASE WHEN COL_LENGTH(N'dbo.gmc_write_operations',N'generated_identity') IS NOT NULL " +
        "AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=N'" + OwnedLinkedNoteCreate.FixtureKind + "' " +
        "AND protocol_version=2 AND enabled=1) THEN (SELECT CASE WHEN COUNT_BIG(*)=1 THEN MAX(token) END " +
        "FROM dbo.__pilot_provenance) END";

    private static bool IsLinkedNoteCandidate(BuyRow row) =>
        row is { ProcurementId: null, Work: false, ParentPositionId: null, Note.Length: 0 };

    internal static bool MatchesLinkedNoteNativeExtra(IDataRecord reader, int ordinal, bool extra) =>
        !reader.IsDBNull(ordinal) && reader.GetBoolean(ordinal) == extra;

    private static ImmutableDictionary<long, LinkedNoteOriginal> ReadLinkedNoteOriginals(SqlConnection conn,
        SqlTransaction tx, int contract, SqlWriteFeedCursor cursor, IReadOnlyList<BuyRow> rows, string nonce, CancellationToken token)
    {
        if (tx.IsolationLevel != IsolationLevel.Snapshot || cursor.IsPartial)
            throw new InvalidOperationException("Linked procurement requires a complete displayed Snapshot.");
        var candidates = rows.Where(IsLinkedNoteCandidate).ToDictionary(r => r.PositionId);
        if (candidates.Count == 0) return ImmutableDictionary<long, LinkedNoteOriginal>.Empty;
        using var cmd = new SqlCommand("""
            SELECT TOP (@limit) p.id,p.system_id,c.object_id,p.name,p.unit,c.form,p.catalog_item_id,p.out_of_kp
            FROM dbo.positions p
            """ + " " + LinkedNoteOwnerSql.Replace("{ownerLock}", "", StringComparison.Ordinal) +
            " WHERE " + LinkedNoteEligibility + " AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id);",
            conn, tx);
        cmd.Parameters.Add("@limit", SqlDbType.Int).Value = SqlFeedSnapshot.MaxLargeRows + 1;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contract;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var found = ImmutableDictionary.CreateBuilder<long, LinkedNoteOriginal>();
        var budget = new SqlFeedProjectionBudget();
        var count = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (++count > SqlFeedSnapshot.MaxLargeRows)
                throw new SqlWriteDependencyException("Слишком много строк для исходного снимка закупок.");
            var id = SqlInteger.ReadInt64(reader, 0);
            if (!candidates.TryGetValue(id, out var row)) continue;
            budget.Charge(reader, 3); budget.Charge(reader, 4); budget.Charge(reader, 5);
            if (row.SystemId != SqlInteger.ReadInt64(reader, 1) || row.Name != reader.GetString(3) ||
                row.Unit != reader.GetString(4) || !MatchesLinkedNoteNativeExtra(reader, 7, row.OutOfKp) ||
                !found.TryAdd(id, new(row, contract, SqlInteger.ReadInt64(reader, 2), reader.GetString(5),
                    reader.IsDBNull(6) ? null : SqlInteger.ReadInt64(reader, 6), cursor.ProtocolEpoch, nonce)))
                throw new SqlWriteDependencyException("Исходная позиция отличается от показанной строки закупок.");
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected linked procurement evidence.");
        return found.ToImmutable();
    }

    internal static Task<ScopedBuySnapshot> ReadOwnedLinkedNoteCreationAsync(string cs, string nonce,
        int contract, OwnedLinkedNoteCreate command, SqlWriteExecutionResult result, CancellationToken token,
        SqlWriteFeedCursor? displayed, SqlWriteFeedCursor? historyBasis)
    {
        SqlWriteReceipt.RequireConfirmed(command.Intent.ClientSessionId, command.Intent, result);
        if (contract != command.Original.ContractId || nonce != command.FixtureNonce)
            throw new SqlWriteDependencyException("Квитанция относится к другому договору.");
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var snapshot = CaptureOwnedBuySnapshot(conn, tx, contract, ct, displayed, historyBasis);
            if (!snapshot.Cursor.IsCompletedContinuationOf(command.Cursor))
                return snapshot;
            var payload = SqlWriteGeneratedIds.Read(conn, tx, command.Intent, 1, ct)
                ?? throw new InvalidDataException("В журнале отсутствует защищённый ID созданной закупки.");
            var generated = command.DecodeProtectedId(payload, result);
            var matches = command.RequirePostimage(conn, tx, generated, ct) &&
                snapshot.Snapshot.Rows.Any(r => r.PositionId == command.Original.Row.PositionId &&
                    r.OutOfKp == command.Original.Row.OutOfKp && r.ProcurementId == generated &&
                    r.Note == command.Note);
            return snapshot with { ConfirmedLinkedNoteCreation = matches ? command.Intent.OperationId : null };
        }, token);
    }

    internal sealed class OwnedLinkedNoteCreate : ISqlWriteAdapter
    {
        internal const string FixtureKind = "fixture32_procurement_link_note_create";
        internal string FixtureNonce { get; }
        internal SqlWriteIntent Intent { get; }
        internal SqlWriteFeedCursor Cursor { get; }
        internal LinkedNoteOriginal Original { get; }
        internal string Note { get; }
        public string Kind => FixtureKind;

        internal static OwnedLinkedNoteCreate? Prepare(string nonce, ScopedBuySnapshot displayed,
            LinkedNoteOriginal original, Guid operation, Guid session, string input)
        {
            if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || nonce != original.Nonce || !displayed.WriteScope ||
                !displayed.ProjectionAdmitted || displayed.Snapshot.LinkedNoteNonce != nonce ||
                displayed.ContractId != original.ContractId ||
                displayed.Cursor.IsPartial || displayed.Cursor.ProtocolEpoch != original.Epoch ||
                !displayed.LinkedNoteOriginals.TryGetValue(original.Row.PositionId, out var actual) ||
                !ReferenceEquals(actual, original) || !IsLinkedNoteCandidate(original.Row) ||
                original.Row.OutOfKp && original.CatalogId is not null)
                throw new SqlWriteDependencyException("Не подтверждено отсутствие связанной закупки.");
            var note = (string)SqlProcurementFieldPolicy.Prepare(SqlProcurementField.Note, input, displayed.Snapshot.Day).Value!;
            // Blank Note on an absent linked row has never been a reason to insert.
            return note.Length == 0 ? null : new(nonce, displayed.Cursor, original, operation, session, note);
        }

        internal long DecodeProtectedId(byte[] payload, SqlWriteExecutionResult result)
        {
            var receipt = SqlWriteReceipt.RequireConfirmed(Intent.ClientSessionId, Intent, result);
            if (receipt.GeneratedIdentity is { } direct && !direct.AsSpan().SequenceEqual(payload))
                throw new InvalidDataException("SQL-квитанция и защищённый ID закупки не совпадают.");
            return SqlWriteGeneratedIds.Decode(payload, Intent, FixtureNonce, 1).Single();
        }

        private OwnedLinkedNoteCreate(string nonce, SqlWriteFeedCursor cursor, LinkedNoteOriginal original,
            Guid operation, Guid session, string note)
        {
            FixtureNonce = nonce; Cursor = cursor; Original = original; Note = note;
            var row = original.Row;
            SqlWriteExpectation Expected(SqlWriteEntity entity, long id, string field, object? value) =>
                new(new(entity, id, field), SqlWriteValue.From(value));
            List<SqlWriteExpectation> dependencies =
                [Expected(SqlWriteEntity.Position, row.PositionId, "procurement_id", null),
                 Expected(SqlWriteEntity.Position, row.PositionId, "system_id", row.SystemId),
                 Expected(SqlWriteEntity.Position, row.PositionId, "name", row.Name),
                 Expected(SqlWriteEntity.Position, row.PositionId, "unit", row.Unit),
                 Expected(SqlWriteEntity.Position, row.PositionId, "catalog_item_id", original.CatalogId),
                 Expected(SqlWriteEntity.System, row.SystemId, "contract_id", original.ContractId),
                 Expected(SqlWriteEntity.Contract, original.ContractId, "object_id", original.ObjectId),
                 Expected(SqlWriteEntity.Contract, original.ContractId, "form", original.Form)];
            // Preserve the durable fingerprint of prior ordinary commands.
            if (row.OutOfKp)
                dependencies.Add(Expected(SqlWriteEntity.Position, row.PositionId, "out_of_kp", true));
            Intent = new(operation, session, FixtureKind,
                [new(new(SqlWriteEntity.Position, row.PositionId, "procurement_note_create"),
                    SqlWriteValue.From(null), SqlWriteValue.From(note))],
                dependencies, protocolEpoch: cursor.ProtocolEpoch);
        }

        private void RequireIntent(SqlWriteIntent intent)
        {
            if (intent.RequestFingerprint != Intent.RequestFingerprint)
                throw new SqlWriteDependencyException("Требуется исходное намерение создания закупки.");
        }

        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
        {
            RequireIntent(intent);
            var p = Original.Row.PositionId;
            SqlWriteScopeRequest Scope(SqlWriteEntity entity, long id, SqlWriteScopeRole role,
                SqlWriteLockMode mode = SqlWriteLockMode.Shared) => new(new(entity, id, role), mode);
            return new([
                Scope(SqlWriteEntity.Object, Original.ObjectId, SqlWriteScopeRole.State),
                Scope(SqlWriteEntity.Contract, Original.ContractId, SqlWriteScopeRole.State),
                Scope(SqlWriteEntity.Contract, Original.ContractId, SqlWriteScopeRole.Structure),
                Scope(SqlWriteEntity.Contract, Original.ContractId, SqlWriteScopeRole.Membership),
                Scope(SqlWriteEntity.System, Original.Row.SystemId, SqlWriteScopeRole.Structure),
                Scope(SqlWriteEntity.Position, p, SqlWriteScopeRole.Structure),
                Scope(SqlWriteEntity.Position, p, SqlWriteScopeRole.Identity),
                Scope(SqlWriteEntity.Position, p, SqlWriteScopeRole.Membership, SqlWriteLockMode.Exclusive)
            ]);
        }

        public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

        public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: false);

        internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
            ApplyCore(conn, tx, intent, record: true);

        private SqlWriteReceipt ApplyCore(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent, bool record)
        {
            RequireIntent(intent);
            if (tx.IsolationLevel != IsolationLevel.ReadCommitted)
                throw new InvalidOperationException("Expected scoped writer transaction.");
            if (!ReadNative(conn, tx, null, default))
                throw new SqlWriteDependencyException("Исходная позиция или её закупка изменилась.");
            using var insert = new SqlCommand("""
                DECLARE @created TABLE(id bigint NOT NULL PRIMARY KEY);
                INSERT dbo.procurement (position_id,supplier_id,stage,order_ref,invoice_ref,cost_price,due_date,
                    replacement,note,direct_to_site,source,paid_date,responsible,buy_name,updated_at,updated_by)
                OUTPUT inserted.id INTO @created
                VALUES(@position,NULL,N'',N'',N'',NULL,NULL,N'',@note,0,N'buy',NULL,N'',@name,SYSDATETIME(),@user);
                IF (SELECT COUNT_BIG(*) FROM @created)<>1 THROW 51006,'Expected one new procurement ID',1;
                INSERT dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id)
                VALUES(SYSDATETIME(),@user,N'procurement',@position,N'update',N'Создана запись закупки: примечание',@id,@object);
                SELECT id FROM @created;
                """, conn, tx);
            BindPosition(insert);
            insert.Parameters.Add("@id", SqlDbType.BigInt).Value = Original.ContractId;
            insert.Parameters.Add("@object", SqlDbType.BigInt).Value = Original.ObjectId;
            insert.Parameters.Add("@note", SqlDbType.NVarChar, -1).Value = Note;
            insert.Parameters.Add("@name", SqlDbType.NVarChar, -1).Value = Original.Row.Name;
            insert.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = ChangeLog.CurrentUser;
            long generated;
            using (var reader = insert.ExecuteReader())
                generated = ReadGeneratedId(reader);
            var change = intent.Changes.Single();
            var protectedId = SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [generated]);
            var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
            { GeneratedIdentity = protectedId };
            if (record) SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            // The journal and row must both survive its triggers, before COMMIT.
            var matches = record ? ReadNative(conn, tx, generated, default, protectedId) :
                RequirePostimage(conn, tx, generated, default);
            if (!matches)
                throw new InvalidDataException("Созданная закупка не совпадает с исходной позицией или примечанием.");
            return receipt;
        }

        internal static long ReadGeneratedId(IDataReader reader)
        {
            if (reader.FieldCount != 1 || reader.GetName(0) != "id" || reader.GetFieldType(0) != typeof(long) ||
                !reader.Read() || reader.IsDBNull(0))
                throw new InvalidDataException("SQL не вернул точный ID созданной закупки.");
            var id = reader.GetInt64(0);
            if (id <= 0 || reader.Read() || reader.NextResult())
                throw new InvalidDataException("SQL не вернул точный ID созданной закупки.");
            return id;
        }

        internal bool RequirePostimage(SqlConnection conn, SqlTransaction tx, long generated, CancellationToken token) =>
            generated > 0 && ReadNative(conn, tx, generated, token);

        private void BindPosition(SqlCommand cmd) =>
            cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = Original.Row.PositionId;

        private const string RequireCreationShapeSql = SqlWriteGeneratedIds.RequireFixtureColumnSql + """
            IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND epoch=@epoch
                AND journal_table_object_id=@journal AND journal_tracking_begin_version=@tracking)
              THROW 51006,'The displayed journal generation is no longer active',1;
            IF NOT EXISTS(SELECT 1 FROM sys.indexes i
                JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id AND ic.key_ordinal=1
                JOIN sys.columns col ON col.object_id=ic.object_id AND col.column_id=ic.column_id
                WHERE i.object_id=OBJECT_ID(N'dbo.procurement',N'U') AND i.type IN (1,2)
                  AND i.is_unique=1 AND i.is_disabled=0 AND i.is_hypothetical=0 AND i.has_filter=0
                  AND col.name=N'position_id'
                  AND NOT EXISTS(SELECT 1 FROM sys.index_columns tail WHERE tail.object_id=i.object_id
                      AND tail.index_id=i.index_id AND tail.key_ordinal>1))
              THROW 51006,'Native unique procurement position key is required',1;
            """;

        private bool ReadNative(SqlConnection conn, SqlTransaction tx, long? generated, CancellationToken token,
            byte[]? expectedPayload = null)
        {
            var writing = tx.IsolationLevel == IsolationLevel.ReadCommitted;
            var ownerLock = writing ? " WITH (HOLDLOCK)" : "";
            var procurementLock = writing ? " WITH (UPDLOCK,HOLDLOCK,FORCESEEK)" : "";
            var requireCreationShape = writing && generated is null ? RequireCreationShapeSql : "";
            using var cmd = new SqlCommand(requireCreationShape + """
                SELECT p.system_id,c.object_id,p.name,p.unit,c.form,p.catalog_item_id,p.out_of_kp
                FROM dbo.positions p
                """ + ownerLock + " " + LinkedNoteOwnerSql.Replace("{ownerLock}", ownerLock, StringComparison.Ordinal) +
                " WHERE p.id=@position AND " + LinkedNoteEligibility + "; " +
                "SELECT id,position_id,CASE WHEN DATALENGTH(note)<=@noteBytes THEN note END," +
                "CASE WHEN DATALENGTH(buy_name)<=@nameBytes THEN buy_name END,supplier_id,cost_price,paid_date,due_date,source,stage," +
                "order_ref,invoice_ref,CASE WHEN DATALENGTH(replacement)=0 THEN replacement END,responsible,direct_to_site FROM dbo.procurement" +
                procurementLock + " WHERE position_id=@position;" +
                (expectedPayload is null ? "" : "\n" + SqlWriteGeneratedIds.ReadPayloadSql), conn, tx);
            if (expectedPayload is not null)
                SqlWriteGeneratedIds.BindPayloadRead(cmd, Intent, expectedPayload.Length);
            BindPosition(cmd);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = Original.ContractId;
            cmd.Parameters.Add("@noteBytes", SqlDbType.Int).Value = Note.Length * sizeof(char);
            cmd.Parameters.Add("@nameBytes", SqlDbType.Int).Value = Original.Row.Name.Length * sizeof(char);
            if (requireCreationShape.Length != 0)
            {
                cmd.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = Cursor.ProtocolEpoch;
                cmd.Parameters.Add("@journal", SqlDbType.Int).Value = Cursor.JournalTableObjectId;
                cmd.Parameters.Add("@tracking", SqlDbType.BigInt).Value = Cursor.TrackingStartVersion;
            }
            using var cancel = SqlReadCancellation.Register(cmd, token);
            using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
            var ownerMatches = reader.Read() && SqlInteger.ReadInt64(reader, 0) == Original.Row.SystemId &&
                SqlInteger.ReadInt64(reader, 1) == Original.ObjectId && reader.GetString(2) == Original.Row.Name &&
                reader.GetString(3) == Original.Row.Unit && reader.GetString(4) == Original.Form &&
                (reader.IsDBNull(5) ? (long?)null : SqlInteger.ReadInt64(reader, 5)) == Original.CatalogId &&
                MatchesLinkedNoteNativeExtra(reader, 6, Original.Row.OutOfKp);
            if ((ownerMatches && reader.Read()) || !reader.NextResult()) return false;
            var hasRow = reader.Read();
            var nativeMatches = generated is null ? !hasRow : hasRow &&
                MatchesNativeRow(reader, generated.Value, Original.Row.PositionId, Note, Original.Row.Name);
            if (!ownerMatches || !nativeMatches || hasRow && reader.Read()) return false;
            if (expectedPayload is not null)
            {
                if (!reader.NextResult()) return false;
                var stored = SqlWriteGeneratedIds.DecodePayloadRow(reader, expectedPayload.Length);
                if (stored is null || !expectedPayload.AsSpan().SequenceEqual(stored)) return false;
            }
            return !reader.NextResult();
        }

        internal static bool MatchesNativeRow(IDataRecord reader, long generated, long position, string note, string name)
        {
            return generated > 0 && position > 0 &&
                SqlInteger.ReadInt64(reader, 0) == generated && SqlInteger.ReadInt64(reader, 1) == position &&
                Text(2, note) && Text(3, name) &&
                reader.IsDBNull(4) && reader.IsDBNull(5) && reader.IsDBNull(6) && reader.IsDBNull(7) &&
                Text(8, "buy") && Text(9, "") && Text(10, "") && Text(11, "") &&
                Text(12, "") && Text(13, "") && !reader.IsDBNull(14) && !SqlFlag.Read(reader, 14);

            bool Text(int ordinal, string expected) =>
                !reader.IsDBNull(ordinal) && string.Equals(reader.GetString(ordinal), expected, StringComparison.Ordinal);
        }

        internal bool MatchesReadback(ScopedBuySnapshot current, Guid session, SqlWriteExecutionResult result)
        {
            SqlWriteReceipt.RequireConfirmed(session, Intent, result);
            return current.ContractId == Original.ContractId && current.Cursor.IsCompletedContinuationOf(Cursor) &&
                current.ConfirmedLinkedNoteCreation == Intent.OperationId;
        }
    }
}
