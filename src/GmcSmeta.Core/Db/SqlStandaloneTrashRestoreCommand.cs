using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Standalone object/KP restoration, with the original snapshot,
/// destination and detached source links fenced by the shared writer.</summary>
internal sealed class SqlStandaloneTrashRestoreCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_trash_restore";
    internal string FixtureNonce { get; }
    internal bool AffectsLiveContract(long id) => original.LinkedContracts.Contains(id);
    internal SqlWriteIntent Intent { get; }
    public string Kind => FixtureKind;
    internal sealed record Original(SqlServerTrash.TrashEntry Entry, string Digest, Guid Epoch,
        long ObjectId, long RootId, bool DestinationExists, long[] Contracts, long[] Agreements, long[] LinkedContracts,
        bool RequiresProtectedIdentity = false, SqlServerTrash.SavedFolderMode? FolderMode = null)
    {
        internal SqlServerTrash.EmptyFolderRestoreProof? EmptyFolder { get; init; }
        internal int ProcurementCount { get; init; }
        internal bool HasLegacyArea { get; init; }
        internal bool HasProtectedEmptyObject { get; init; }
    }

    private readonly Original original;
    private readonly SqlWriteScopePlan scope;
    internal static string AuditPrefix(string title, Guid operation, long trashId) =>
        FormattableString.Invariant($"из корзины: {title} | S1:{operation:N}:trash:{trashId}");

    private SqlStandaloneTrashRestoreCommand(string nonce, Original original, Guid operation, Guid session)
    {
        if (!Guid.TryParseExact(nonce, "N", out _) || original.Epoch == Guid.Empty ||
            original.Entry.Id <= 0 || original.Entry.Kind is not ("object" or "contract") ||
            original.ObjectId <= 0 || original.RootId <= 0 || original.ProcurementCount<0 ||
            (original.ProcurementCount>0 || original.HasLegacyArea || original.HasProtectedEmptyObject) && !original.RequiresProtectedIdentity ||
            original.HasProtectedEmptyObject && (original.Entry.Kind!="object" || original.ObjectId!=original.RootId ||
                original.EmptyFolder is null || original.FolderMode is null || original.DestinationExists ||
                original.Contracts.Length!=0 || original.Agreements.Length!=0 || original.LinkedContracts.Length!=0) ||
            original.HasLegacyArea && original.ProcurementCount>0 || string.IsNullOrWhiteSpace(original.Digest))
            throw new ArgumentException("Exact owned standalone restoration original required.");
        FixtureNonce = nonce;
        this.original = original with { Contracts = original.Contracts.ToArray(), Agreements = original.Agreements.ToArray(),
            LinkedContracts = original.LinkedContracts.ToArray() };
        var snapshot = new SqlWriteTarget(SqlWriteEntity.Trash, original.Entry.Id, "snapshot");
        var restored = new SqlWriteTarget(SqlWriteEntity.Object, original.ObjectId, "trash_restored");
        Intent = new(operation, session, FixtureKind,
            [new(snapshot, SqlWriteValue.From(original.Digest), SqlWriteValue.From(null)),
             new(restored, SqlWriteValue.From(null), SqlWriteValue.From(operation.ToString("N")))],
            [new(new(SqlWriteEntity.Trash, original.Entry.Id, "restore_original"),
                SqlWriteValue.From(Fingerprint(this.original)))], protocolEpoch: original.Epoch);
        var requests = new List<SqlWriteScopeRequest>
        {
            new(new(SqlWriteEntity.Trash, original.Entry.Id, SqlWriteScopeRole.State), SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State),
                original.Entry.Kind == "contract" && original.DestinationExists ? SqlWriteLockMode.Shared : SqlWriteLockMode.Exclusive),
            new(new(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive),
            SqlPlainPositionRead.FieldScope(new(SqlWriteEntity.Trash, original.Entry.Id, "restore_original"), SqlWriteLockMode.Shared)
        };
        if (original.HasProtectedEmptyObject)
            requests.Add(new(new(SqlWriteEntity.Object,original.ObjectId,SqlWriteScopeRole.Identity),SqlWriteLockMode.Exclusive));
        foreach (var id in original.Contracts.Concat(original.LinkedContracts).Distinct())
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                requests.Add(new(new(SqlWriteEntity.Contract, id, role), SqlWriteLockMode.Exclusive));
        foreach (var id in original.Agreements)
            foreach (var role in new[] { SqlWriteScopeRole.State, SqlWriteScopeRole.Identity, SqlWriteScopeRole.Membership })
                requests.Add(new(new(SqlWriteEntity.Agreement, id, role), SqlWriteLockMode.Exclusive));
        scope = new(requests.Concat(Intent.Changes.Select(c => SqlPlainPositionRead.FieldScope(c.Target, SqlWriteLockMode.Exclusive))));
    }

    internal static SqlStandaloneTrashRestoreCommand CreateOwnedSchema32(string nonce, Original original,
        Guid operation, Guid session) => new(nonce, original, operation, session);

    private static string Fingerprint(Original value)
    {
        var ordinary = SqlActSignatureCommand.Digest(new
        {
            value.Entry.Id, value.Digest, value.Epoch, value.ObjectId, value.RootId,
            value.DestinationExists, value.Contracts, value.Agreements, value.LinkedContracts
        });
        if (value.HasProtectedEmptyObject)
            return SqlActSignatureCommand.Digest(new { Ordinary=ordinary,ProtectedRestorePair=true,EmptyObject=true });
        if (value.HasLegacyArea)
            return SqlActSignatureCommand.Digest(new { Ordinary=ordinary,ProtectedRestorePair=true,LegacyArea=true });
        if (value.ProcurementCount>0)
            return SqlActSignatureCommand.Digest(new { Ordinary=ordinary,ProtectedRestorePair=true,value.ProcurementCount });
        return value.RequiresProtectedIdentity
            ? SqlActSignatureCommand.Digest(new { Ordinary = ordinary, ProtectedRestorePair = true })
            : ordinary;
    }

    private static Original Read(SqlConnection conn, SqlTransaction tx, SqlServerTrash.StageRestoreRecord record,
        Guid epoch, string nonce, bool forWrite, CancellationToken token, SqlServerTrash.VerifiedEmptyObject? confirmedEmptyObject=null)
    {
        var entry = record.Entry;
        var marked = record.Document.RootElement.TryGetProperty(SqlServerTrash.EmptyObjectMarker,out _);
        using var verified=marked && confirmedEmptyObject is null ? SqlServerTrash.OpenConfirmedEmptyObject(conn,tx,record,nonce,epoch,forWrite,token) : null;
        var root = ((verified ?? confirmedEmptyObject)?.Document ?? record.Document).RootElement;
        var procurementCount=0;
        bool legacyArea=root.TryGetProperty(TrashRestoreSafety.LegacyAreaKpMarker,out _);
        if (legacyArea || root.TryGetProperty(TrashRestoreSafety.ProcurementKpMarker,out _))
        {
            var proof=SqlServerTrash.RequireReviewedKpTrashReceipt(conn,tx,record,nonce,epoch,forWrite,token,legacyArea);
            procurementCount=proof.Procurement.Length;
        }
        else TrashRestoreSafety.ValidateSnapshot(root, entry.Kind);
        long[] Ids(string section) => root.TryGetProperty(section, out var rows)
            ? rows.EnumerateArray().Select(row => row.GetProperty("id").GetInt64()).OrderBy(id => id).ToArray() : [];
        var contracts = Ids("contracts");
        var agreements = Ids("agreements");
        var links = Ids("kp_source_links");
        var objects = Ids("objects");
        var objectId = entry.Kind == "object" ? objects.Single() : root.GetProperty("contracts")[0].GetProperty("object_id").GetInt64();
        var rootId = entry.Kind == "object" ? objectId : contracts.Single();
        var destinationExists = false;
        if (entry.Kind == "contract")
        {
            using var cmd = new SqlCommand("SELECT archived FROM dbo.objects" +
                (forWrite ? " WITH (HOLDLOCK)" : "") + " WHERE id=@id", conn, tx);
            cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = objectId;
            var archived = SqlReadCancellation.Scalar(cmd, token);
            destinationExists = archived is not null;
            if (destinationExists && archived is not false)
                throw new SqlWriteDependencyException("Восстановление в архивную карточку запрещено.");
            if (!destinationExists && links.Length != 0)
                throw new SqlWriteDependencyException("Исходный объект производных КП отсутствует.");
        }
        token.ThrowIfCancellationRequested();
        var mode = entry.Kind == "object" ? SqlServerTrash.SavedFolderMode.Decode(root) : null;
        return new(entry, record.Digest, epoch, objectId, rootId, destinationExists, contracts, agreements, links,
            FolderMode: mode)
        {
            EmptyFolder = mode is null ? null : SqlServerTrash.EmptyFolderRestoreProof.FromSnapshot(conn, tx, root),
            ProcurementCount=procurementCount,HasLegacyArea=legacyArea,HasProtectedEmptyObject=marked
        };
    }

    internal static Task<Original> CaptureOwnedEntryAsync(string cs, string nonce,
        SqlServerTrash.TrashEntry displayed, Guid epoch, CancellationToken token = default, SqlWriteFeedCursor? shown = null) =>
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            if (SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct, shown).ProtocolEpoch != epoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола корзины.");
            using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, displayed.Id, token: ct, allowObject: true);
            if (!SqlServerTrash.SameTrashMetadata(record.Entry, displayed))
                throw new SqlWriteDependencyException("Запись корзины изменилась. Обновите список.");
            return Read(conn, tx, record, epoch, nonce, false, ct) with
            { RequiresProtectedIdentity = SqlWriteGeneratedIds.IsFixtureColumnInstalled(conn, tx, ct) };
        }, token);

    private NativeRestoreIdentity ReadRestoredIdentity(SqlConnection conn, SqlTransaction tx, CancellationToken token,
        byte[]? emitted = null, NativeRestoreIdentity? terminal = null)
    {
        // Exact candidate IDs are bound to their own audit bytes, not just a
        // reusable suffix. Check owner, current hierarchy and physical trash absence.
        var isObject = original.Entry.Kind == "object";
        var join = isObject
            ? "JOIN dbo.objects o ON o.id=l.entity_id AND o.id=l.object_id "
            : "JOIN dbo.contracts c ON c.id=l.entity_id AND c.id=l.contract_id AND c.object_id=l.object_id " +
              "JOIN dbo.objects o ON o.id=c.object_id ";
        var scope = isObject ? "AND l.contract_id IS NULL" :
            "AND c.kind=N'kp' AND c.stage_of IS NULL AND (c.stage_rest=0 OR c.stage_rest IS NULL) " +
            "AND ((@existing=1 AND o.id=@object) OR (@existing=0 AND o.id<>@object))";
        // The audit has a PK on id, not on its owner or marker. A fresh write
        // already knows the physical PK; protected journal-only recovery gets
        // it from the immutable operation's PK before touching change_log.
        var payload = original.RequiresProtectedIdentity
            ? emitted ?? SqlWriteGeneratedIds.ReadRequiredPayload(conn, tx, new(Intent), NativeRestoreIdentity.PayloadBytes, token)
                ?? throw new InvalidDataException("Нет защищённых ID квитанции восстановления.")
            : emitted;
        var keyed = terminal ?? (payload is null ? null : NativeRestoreIdentity.Decode(payload, Intent, FixtureNonce));
        var recheckSlot = emitted is not null;
        using var cmd = new SqlCommand("SELECT TOP(2) l.entity_id,l.object_id,l.id FROM dbo.change_log l " + join + """
            CROSS APPLY (VALUES (@prefix+N':root:'+CONVERT(nvarchar(20),l.entity_id)
                  +N':owner:'+CONVERT(nvarchar(20),l.object_id))) exact(details)
            WHERE o.archived=0 AND l.entity=@kind AND l.action=N'restore'
              AND DATALENGTH(l.details)=DATALENGTH(exact.details)
              AND CONVERT(varbinary(max),l.details)=CONVERT(varbinary(max),exact.details)
              AND NOT EXISTS(SELECT 1 FROM dbo.trash WHERE id=@trash)
            """ + " " + scope + (keyed.HasValue ? " AND l.id=@audit AND l.entity_id=@root AND l.object_id=@owner_id" : "") +
                ";" + (recheckSlot ? "\n" + SqlWriteGeneratedIds.ReadRequiredPayloadSql : ""), conn, tx);
        cmd.Parameters.Add("@kind", SqlDbType.NVarChar, 16).Value = original.Entry.Kind;
        cmd.Parameters.Add("@prefix", SqlDbType.NVarChar, -1).Value = AuditPrefix(original.Entry.Title, Intent.OperationId, original.Entry.Id);
        cmd.Parameters.Add("@trash", SqlDbType.BigInt).Value = original.Entry.Id;
        if (!isObject)
        {
            cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
            cmd.Parameters.Add("@existing", SqlDbType.Bit).Value = original.DestinationExists;
        }
        if (keyed is { } known)
        {
            cmd.Parameters.Add("@audit", SqlDbType.BigInt).Value = known.AuditId;
            cmd.Parameters.Add("@root", SqlDbType.BigInt).Value = known.RootId;
            cmd.Parameters.Add("@owner_id", SqlDbType.BigInt).Value = known.ObjectId;
        }
        if (recheckSlot) SqlWriteGeneratedIds.BindPayloadRead(cmd, Intent, NativeRestoreIdentity.PayloadBytes);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        if (!reader.Read()) throw new SqlWriteDependencyException("Нет подтверждённого ID восстановления.");
        var actual = new NativeRestoreIdentity(SqlInteger.ReadInt64(reader, 0), SqlInteger.ReadInt64(reader, 1),
            SqlInteger.ReadInt64(reader, 2));
        if (reader.Read() || reader.NextResult() != recheckSlot)
            throw new InvalidDataException("Неоднозначный ID восстановленной записи.");
        if (recheckSlot)
        {
            payload = SqlWriteGeneratedIds.DecodePayloadRow(reader, NativeRestoreIdentity.PayloadBytes);
            if (reader.NextResult())
                throw new InvalidDataException("Лишний результат подтверждения восстановления.");
        }
        RequireRestoredIdentity(actual, payload, emitted);
        reader.Close();
        original.FolderMode?.RequireCurrent(conn, tx, actual.ObjectId, token);
        original.EmptyFolder?.RequireRestored(conn, tx, actual.ObjectId, token);
        if(original.HasProtectedEmptyObject)
        {
            // New identity and old source must both remain unreferenced. An
            // optional semantic link or old mode is not represented by an FK.
            bool locked=tx.IsolationLevel==IsolationLevel.ReadCommitted;
            SqlEmptyFolderTrashRanges.Require(conn,tx,token);
            SqlServerTrash.RequireEmptyObjectRetired(conn,tx,original.ObjectId,locked,token);
            SqlEmptyFolderTrashRanges.RequireState(conn,tx,actual.ObjectId,locked,present:true,token);
            SqlServerTrash.RequireNoExternalFolderRefs(conn,tx,actual.ObjectId);
        }
        if (original.LinkedContracts.Length != 0)
        {
            // The common restore transaction repaired exactly these detached
            // links. A later peer change must not be presented as our result.
            var ids = string.Join(",", original.LinkedContracts.Select(link =>
                link.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            using var links = new SqlCommand(
                $"SELECT COUNT_BIG(*) FROM dbo.contracts WHERE id IN ({ids}) AND base_contract_id=@id AND object_id=@object",
                conn, tx);
            links.Parameters.Add("@id", SqlDbType.BigInt).Value = actual.RootId;
            links.Parameters.Add("@object", SqlDbType.BigInt).Value = original.ObjectId;
            if (SqlInteger.RequireInt64(SqlReadCancellation.Scalar(links, token)) != original.LinkedContracts.Length)
                throw new SqlWriteDependencyException("Связи производных КП изменились после восстановления.");
        }
        return actual;
    }

    internal NativeRestoreIdentity RequireRestoredIdentity(NativeRestoreIdentity actual, byte[]? payload,
        byte[]? emitted = null)
    {
        var objectRestore = original.Entry.Kind == "object";
        if (actual.RootId <= 0 || actual.ObjectId <= 0 || actual.AuditId <= 0 || actual.RootId == original.RootId ||
            (objectRestore ? actual.RootId != actual.ObjectId :
                original.DestinationExists != (actual.ObjectId == original.ObjectId)))
            throw new InvalidDataException("Не подтверждён физический владелец восстановления.");
        if (original.RequiresProtectedIdentity || payload is not null || emitted is not null)
        {
            if (payload is null || emitted is not null && !emitted.AsSpan().SequenceEqual(payload) ||
                NativeRestoreIdentity.Decode(payload, Intent, FixtureNonce) != actual)
                throw new InvalidDataException("Не совпали собственные ID квитанции восстановления.");
        }
        return actual;
    }

    // IDs belong to different tables: identical numeric values are valid.
    internal readonly record struct NativeRestoreIdentity(long RootId, long ObjectId, long AuditId)
    {
        private const int Version = 1;
        internal static int PayloadBytes => SqlWriteBinaryCodec.JournalHeaderSize(includesEpoch: true)
            - sizeof(int) + 16 + 3 * sizeof(long);

        internal byte[] Encode(SqlWriteIntent intent, string nonce)
        {
            if (intent.ProtocolEpoch is not Guid epoch || epoch == Guid.Empty || RootId <= 0 || ObjectId <= 0 || AuditId <= 0 ||
                !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))
                throw new InvalidDataException("Нет точных ID или поколения восстановления.");
            using var buffer = new MemoryStream(PayloadBytes);
            using var writer = new BinaryWriter(buffer);
            SqlWriteBinaryCodec.WriteJournalIdentity(writer, Version, intent.OperationId, intent.ClientSessionId,
                epoch, intent.RequestFingerprint);
            SqlWriteBinaryCodec.WriteGuid(writer, Guid.ParseExact(nonce, "N"));
            writer.Write(RootId);
            writer.Write(ObjectId);
            writer.Write(AuditId);
            return buffer.ToArray();
        }

        internal static NativeRestoreIdentity Decode(byte[] payload, SqlWriteIntent intent, string nonce)
        {
            if (payload.Length != PayloadBytes || intent.ProtocolEpoch is not Guid epoch || epoch == Guid.Empty ||
                !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))
                throw new InvalidDataException("Неверная квитанция ID восстановления.");
            using var reader = new BinaryReader(new MemoryStream(payload, writable: false));
            if (!SqlWriteBinaryCodec.MatchesJournalIdentity(reader, Version, intent.OperationId, intent.ClientSessionId,
                    epoch, intent.RequestFingerprint) ||
                SqlWriteBinaryCodec.ReadGuid(reader) != Guid.ParseExact(nonce, "N"))
                throw new InvalidDataException("Квитанция ID относится к другой операции восстановления.");
            var value = new NativeRestoreIdentity(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
            if (value.RootId <= 0 || value.ObjectId <= 0 || value.AuditId <= 0)
                throw new InvalidDataException("Неверные ID квитанции восстановления.");
            return value;
        }
    }

    private SqlWriteValue After(SqlWriteTarget target) => target.Entity == SqlWriteEntity.Trash
        ? SqlWriteValue.From(null) : SqlWriteValue.From(Intent.OperationId.ToString("N"));

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token)
        => ReadReceiptValues(conn, tx, token, out _, out _);

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, CancellationToken token, out long objectId, out long? documentId)
    {
        var actual = ReadRestoredIdentity(conn, tx, token);
        objectId = actual.ObjectId;
        documentId = original.Entry.Kind == "contract" ? actual.RootId : null;
        return Intent.Changes.ToDictionary(c => c.Target, c => After(c.Target));
    }

    internal Task<long> ReadConfirmedRestoredIdAsync(string cs, Guid owner, SqlWriteExecutionResult result)
    {
        var receipt = SqlWriteReceipt.RequireConfirmed(owner, Intent, result);
        return SqlFeedSnapshot.RunOwnedSchema32Async(cs, FixtureNonce, (conn, tx, ct) =>
        {
            if (SqlFeedSnapshot.CaptureSchema32ReadCursor(conn, tx, ct).ProtocolEpoch != Intent.ProtocolEpoch)
                throw new SqlWriteDependencyException("Изменилось поколение протокола восстановления.");
            return ReadRestoredIdentity(conn, tx, ct, receipt.GeneratedIdentity).RootId;
        }, default);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Exact standalone restore intent required.");
    }
    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) { RequireIntent(intent); return scope; }
    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);
    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Восстановление требует терминальной квитанции общего исполнителя.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        bool traceOrdinary=original.Entry.Kind=="contract" && original.ProcurementCount==0 && !original.HasLegacyArea;
        using var readTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_read_record"):null;
        using var record = SqlServerTrash.ReadStageRestoreRecord(conn, tx, original.Entry.Id, forWrite: true, allowObject: true);
        readTiming?.Dispose();
        using var currentTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_validate_original"):null;
        using var empty=original.HasProtectedEmptyObject ? SqlServerTrash.OpenConfirmedEmptyObject(conn,tx,record,
            FixtureNonce,original.Epoch,true,default) : null;
        var current = Read(conn, tx, record, original.Epoch, FixtureNonce, true, default, empty) with
            { RequiresProtectedIdentity = original.RequiresProtectedIdentity };
        if (Fingerprint(current) != Fingerprint(original) || current.FolderMode != original.FolderMode ||
            (current.EmptyFolder is null) != (original.EmptyFolder is null))
            throw new SqlWriteDependencyException("Корзина или объект назначения изменились после подтверждения.");
        currentTiming?.Dispose();
        SqlWriteReceipt? receipt = null;
        NativeRestoreIdentity expected = default;
        // Old snapshots follow the unchanged generic path. A marked one reaches
        // it only with the verified original envelope, never by ignoring a marker.
        using var coreTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_core"):null;
        var restored = SqlServerTrash.RestoreCore(conn, tx, record,
            original.Entry.Kind == "contract" && original.DestinationExists ? original.ObjectId : null, intent.OperationId,
            recordStandalone: (root, owner, audit) =>
            {
                expected = new(root, owner, audit);
                receipt = new(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, After(c.Target))))
                {
                    GeneratedIdentity = original.RequiresProtectedIdentity ? expected.Encode(intent, FixtureNonce) : null
                };
                SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            },procurementRestore:original.ProcurementCount>0,legacyAreaRestore:original.HasLegacyArea,confirmedFolder:empty);
        coreTiming?.Dispose();
        using var terminalTiming=traceOrdinary?StartupTrace.LiveMeasure("live_ui_trash_restore_terminal_identity"):null;
        if(original.HasProtectedEmptyObject)
        {
            using var sourceAfter=SqlServerTrash.OpenConfirmedEmptyObject(conn,tx,record,FixtureNonce,
                original.Epoch,true,default);
        }
        if (original.ProcurementCount>0 || original.HasLegacyArea)
            _=SqlServerTrash.RequireReviewedKpTrashReceipt(conn,tx,record,FixtureNonce,original.Epoch,true,default,original.HasLegacyArea);
        if (receipt is null || restored.Kind != original.Entry.Kind || restored.Id != expected.RootId ||
            ReadRestoredIdentity(conn, tx, default, receipt.GeneratedIdentity, expected) != expected)
            throw new InvalidDataException("Не подтверждён восстановленный документ.");
        return receipt;
    }
}
