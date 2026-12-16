using System.Data;
using Microsoft.Data.SqlClient;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Db;

// One existing supplier on one ordinary root; the inverse removes only the
// row created by this history step, not a later row for the same position.
internal sealed class SqlMaterialSupplierCreateCommand : ISqlWriteAdapter
{
    internal const string FixtureKind = "fixture32_material_supplier_create";
    public string Kind => FixtureKind;
    internal string FixtureNonce { get; }
    internal SqlWriteIntent Intent { get; }
    private readonly SqlMaterialSupplierAbsence original;
    private readonly SqlSupplierChoice supplier;
    private readonly SqlWriteGeneratedIds.RequestIdentity? previous;
    private readonly bool delete;
    private const int TouchNameLimit = 64;
    private static readonly int GeneratedIdBytes = SqlWriteGeneratedIds.PayloadBytes(1);
    private static readonly int ProtectedBytes = GeneratedIdBytes + sizeof(long) + sizeof(int) + TouchNameLimit * sizeof(ushort);
    private sealed record CreatedProof(long Id, DateTime UpdatedAt, string UpdatedBy);

    internal static SqlMaterialSupplierCreateCommand Create(string nonce, SqlMaterialSupplierAbsence original,
        SqlSupplierChoice choice, Guid operation, Guid session)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) ||
            original.OrdinaryRootForm is not ("" or "kp") || original.ParentId is not null ||
            original.ContractId <= 0 || original.ObjectId <= 0 || original.SystemId <= 0 || original.PositionId <= 0 ||
            choice.ProtocolEpoch != original.ProtocolEpoch || EstimateStatistics.IsWorkName(original.Name))
            throw new SqlWriteDependencyException("Нет подтверждённого снимка позиции и поставщика.");
        return new(nonce, original, choice, operation, session, null, false);
    }

    private SqlMaterialSupplierCreateCommand(string nonce, SqlMaterialSupplierAbsence original, SqlSupplierChoice supplier,
        Guid operation, Guid session, SqlWriteGeneratedIds.RequestIdentity? previous, bool delete)
    {
        FixtureNonce = nonce;
        this.original = original;
        this.supplier = supplier;
        this.previous = previous;
        this.delete = delete;
        SqlWriteTarget Position(string field) => new(SqlWriteEntity.Position, original.PositionId, field);
        var evidence = new List<SqlWriteExpectation>
        {
            new(Position("system_id"), SqlWriteValue.From(original.SystemId)),
            new(Position("name"), SqlWriteValue.From(original.Name)),
            new(Position("unit"), SqlWriteValue.From(original.Unit)),
            new(new(SqlWriteEntity.System, original.SystemId, "contract_id"), SqlWriteValue.From(original.ContractId)),
            new(new(SqlWriteEntity.Contract, original.ContractId, "object_id"), SqlWriteValue.From(original.ObjectId)),
            new(new(SqlWriteEntity.Contract, original.ContractId, "form"), SqlWriteValue.From(original.OrdinaryRootForm)),
            new(new(SqlWriteEntity.Supplier, supplier.Id, "name"), SqlWriteValue.From(supplier.Name)),
        };
        if (previous is { } history)
        {
            evidence.Add(new(Position("supplier_history_operation"), SqlWriteValue.From(history.OperationId.ToString("N"))));
            evidence.Add(new(Position("supplier_history_fingerprint"), SqlWriteValue.From(history.RequestFingerprint)));
        }
        var supplierId = SqlWriteValue.From(supplier.Id);
        var absent = SqlWriteValue.From(null);
        Intent = new(operation, session, FixtureKind,
            [new(Position("material_supplier_creation"), delete ? supplierId : absent, delete ? absent : supplierId)],
            evidence, protocolEpoch: original.ProtocolEpoch);
    }

    internal SqlMaterialSupplierCreateCommand CreateInverse(Guid session, SqlWriteExecutionResult result, Guid operation)
    {
        SqlWriteReceipt.RequireConfirmed(session, Intent, result);
        return new(FixtureNonce, original, supplier, operation, session, new(Intent), !delete);
    }

    private void RequireIntent(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new SqlWriteDependencyException("Требуется исходное намерение назначения поставщика.");
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequireIntent(intent);
        SqlWriteScopeRequest Scope(SqlWriteEntity entity, long id, SqlWriteScopeRole role,
            SqlWriteLockMode mode = SqlWriteLockMode.Shared) => new(new(entity, id, role), mode);
        return new([
            Scope(SqlWriteEntity.Object, original.ObjectId, SqlWriteScopeRole.State),
            Scope(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.State),
            Scope(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Structure),
            Scope(SqlWriteEntity.Contract, original.ContractId, SqlWriteScopeRole.Membership),
            Scope(SqlWriteEntity.System, original.SystemId, SqlWriteScopeRole.Structure),
            Scope(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Structure),
            Scope(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Identity),
            Scope(SqlWriteEntity.Position, original.PositionId, SqlWriteScopeRole.Membership, SqlWriteLockMode.Exclusive),
            Scope(SqlWriteEntity.Supplier, supplier.Id, SqlWriteScopeRole.Identity)
        ]);
    }

    public void Validate(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) => RequireIntent(intent);

    public SqlWriteReceipt Apply(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent) =>
        throw new InvalidOperationException("Supplier creation requires in-transaction journal proof.");

    internal SqlWriteReceipt ApplyAndRecord(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        RequireIntent(intent);
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Expected scoped writer transaction.");
        var prior = previous is { } history ? ReadProtectedProof(conn, tx, history, default) : null;
        if (delete && prior is null)
            throw new InvalidDataException("Отсутствует квитанция созданной закупки.");
        if (!ReadNative(conn, tx, delete ? prior : null, default, requireKeyShape: true))
            throw new SqlWriteDependencyException("Позиция, поставщик или закупка изменились.");
        using var write = new SqlCommand(delete
            ? """
              DELETE dbo.procurement WHERE id=@procurement AND position_id=@position;
              IF @@ROWCOUNT<>1 THROW 51006,'Exact own procurement row required',1;
              """
            : "DECLARE @created TABLE(id bigint NOT NULL PRIMARY KEY,updated_at datetime2(7) NOT NULL,updated_by nvarchar(64) NOT NULL); " +
              SqlServerCostOperations.MaterialSupplierInsertSql("@position",
                  "OUTPUT inserted.id,inserted.updated_at,inserted.updated_by INTO @created ") +
              " SELECT id,updated_at,updated_by FROM @created;", conn, tx);
        BindIdentity(write);
        write.Parameters.Add("@user", SqlDbType.NVarChar, TouchNameLimit).Value = Environment.UserName;
        write.Parameters.Add("@procurement", SqlDbType.BigInt).Value = (object?)prior?.Id ?? DBNull.Value;
        CreatedProof proof;
        if (delete)
        {
            write.ExecuteNonQuery();
            proof = prior!;
        }
        else
        {
            using var reader = write.ExecuteReader();
            if (reader.FieldCount != 3 || reader.GetName(0) != "id" || reader.GetName(1) != "updated_at" ||
                reader.GetName(2) != "updated_by" || reader.GetFieldType(0) != typeof(long) ||
                !reader.Read() || reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
                throw new InvalidDataException("Нет точного ID и отметки изменения закупки.");
            proof = new(reader.GetInt64(0), reader.GetDateTime(1), reader.GetString(2));
            if (proof.Id <= 0 || reader.Read() || reader.NextResult())
                throw new InvalidDataException("Нет единственного ID изменённой закупки.");
        }
        SqlServerCostOperations.LogMaterialSupplierChange(conn, tx, original.ContractId, supplier.Name, delete);
        var change = intent.Changes.Single();
        var receipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
        { GeneratedIdentity = EncodeProof(intent, proof) };
        SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
        if (!ReadNative(conn, tx, delete ? null : proof, default) ||
            ReadProtectedProof(conn, tx, new(intent), default) != proof)
            throw new SqlWriteDependencyException("После журнала строка закупки или её точное подтверждение изменились.");
        return receipt;
    }

    internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue>? ReadReceiptValues(
        SqlConnection conn, SqlTransaction tx, long contract, CancellationToken token)
    {
        SqlFeedSnapshot.RequireSnapshot(conn, tx);
        if (contract != original.ContractId) return null;
        var proof = ReadProtectedProof(conn, tx, new(Intent), token);
        if (!ReadNative(conn, tx, delete ? null : proof, token)) return null;
        var change = Intent.Changes.Single();
        return new Dictionary<SqlWriteTarget, SqlWriteValue> { [change.Target] = change.Desired };
    }

    // Reuse the protected generated-ID header (intent+epoch+nonce), with an exact fixed native touch tail.
    private byte[] EncodeProof(SqlWriteIntent intent, CreatedProof proof)
    {
        if (proof.UpdatedBy.Length > TouchNameLimit) throw new InvalidDataException("Недопустимая отметка изменения закупки.");
        var payload = new byte[ProtectedBytes];
        SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [proof.Id]).CopyTo(payload, 0);
        using var stream = new MemoryStream(payload, writable: true) { Position = GeneratedIdBytes };
        using var writer = new BinaryWriter(stream);
        writer.Write(proof.UpdatedAt.Ticks);
        writer.Write(proof.UpdatedBy.Length);
        foreach (var ch in proof.UpdatedBy) writer.Write((ushort)ch);
        return payload;
    }

    private CreatedProof ReadProtectedProof(SqlConnection conn, SqlTransaction tx,
        SqlWriteGeneratedIds.RequestIdentity identity, CancellationToken token)
    {
        using var cmd = new SqlCommand(SqlWriteGeneratedIds.ReadPayloadSql, conn, tx);
        SqlWriteGeneratedIds.BindPayloadRead(cmd, identity, ProtectedBytes);
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        var payload = SqlWriteGeneratedIds.DecodePayloadRow(reader, ProtectedBytes);
        if (payload is null || reader.NextResult())
            throw new InvalidDataException("Отсутствует защищённый ID закупки.");
        var id = SqlWriteGeneratedIds.Decode(payload[..GeneratedIdBytes], identity, FixtureNonce, 1).Single();
        using var stream = new MemoryStream(payload, writable: false) { Position = GeneratedIdBytes };
        using var proof = new BinaryReader(stream);
        var ticks = proof.ReadInt64();
        var length = proof.ReadInt32();
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks || length is < 0 or > TouchNameLimit)
            throw new InvalidDataException("Недопустимая отметка изменения закупки.");
        Span<char> name = stackalloc char[length];
        for (var i = 0; i < length; i++) name[i] = (char)proof.ReadUInt16();
        for (var i = length; i < TouchNameLimit; i++)
            if (proof.ReadUInt16() != 0) throw new InvalidDataException("Недопустимая отметка изменения закупки.");
        return new(id, new DateTime(ticks), new string(name));
    }

    private void BindIdentity(SqlCommand cmd)
    {
        cmd.Parameters.Add("@position", SqlDbType.BigInt).Value = original.PositionId;
        cmd.Parameters.Add("@cid", SqlDbType.BigInt).Value = original.ContractId;
        cmd.Parameters.Add("@supplier", SqlDbType.BigInt).Value = supplier.Id;
    }

    private const string UniquePositionKeySql = SqlWriteGeneratedIds.RequireFixtureColumnSql + """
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

    private bool ReadNative(SqlConnection conn, SqlTransaction tx, CreatedProof? proof, CancellationToken token,
        bool requireKeyShape = false)
    {
        var writing = tx.IsolationLevel == IsolationLevel.ReadCommitted;
        var ownerLock = writing ? " WITH (HOLDLOCK)" : "";
        var rowLock = writing ? " WITH (UPDLOCK,HOLDLOCK,FORCESEEK)" : "";
        using var cmd = new SqlCommand((requireKeyShape ? UniquePositionKeySql : "") +
            " SELECT p.system_id,c.object_id,p.name,p.unit,c.form,s.name,DATALENGTH(p.extra_json)," +
            "CASE WHEN DATALENGTH(p.extra_json)<=@metaBytes THEN p.extra_json END FROM dbo.positions p" + ownerLock +
            " JOIN dbo.systems sy" + ownerLock + " ON sy.id=p.system_id JOIN dbo.contracts c" + ownerLock +
            " ON c.id=sy.contract_id JOIN dbo.objects o" + ownerLock + " ON o.id=c.object_id" +
            " JOIN dbo.suppliers s" + ownerLock + " ON s.id=@supplier" +
            " WHERE p.id=@position AND c.id=@cid " + SqlPlainPositionRead.MaterialSupplierCreateOwner + ";" +
            // Only read bounded text for this exact native row. Any changed
            // value (including NULL vs empty) makes the inverse ineligible.
            " SELECT id,supplier_id,source,stage,DATALENGTH(order_ref),DATALENGTH(invoice_ref),paid_date,due_date,cost_price," +
            "DATALENGTH(responsible),DATALENGTH(replacement),direct_to_site,DATALENGTH(note)," +
            "CASE WHEN DATALENGTH(buy_name)=@bytes THEN buy_name END,updated_at,updated_by FROM dbo.procurement" + rowLock +
            " WHERE position_id=@position;", conn, tx);
        BindIdentity(cmd);
        cmd.Parameters.Add("@bytes", SqlDbType.BigInt).Value = 2L * original.Name.Length;
        cmd.Parameters.Add("@metaBytes", SqlDbType.BigInt).Value = 2L * SqlWriteBinaryCodec.MaxTextLength;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var reader = SqlReadCancellation.ExecuteReader(cmd, token);
        bool Exact(int i, string? expected) => !reader.IsDBNull(i) && string.Equals(reader.GetString(i), expected, StringComparison.Ordinal);
        if (!reader.Read() || SqlInteger.ReadInt64(reader, 0) != original.SystemId ||
            SqlInteger.ReadInt64(reader, 1) != original.ObjectId ||
            !Exact(2, original.Name) || !Exact(3, original.Unit) || !Exact(4, original.OrdinaryRootForm) ||
            !Exact(5, supplier.Name) || !reader.IsDBNull(6) &&
                (reader.IsDBNull(7) || Area.IsSummary(reader.GetString(7))) || reader.Read() || !reader.NextResult())
            return false;
        if (proof is null) return !reader.Read() && !reader.NextResult();
        bool Empty(int i) => !reader.IsDBNull(i) && SqlInteger.ReadInt64(reader, i) == 0;
        return reader.Read() && SqlInteger.ReadInt64(reader, 0) == proof.Id && !reader.IsDBNull(1) &&
            SqlInteger.ReadInt64(reader, 1) == supplier.Id && Exact(2, "buy") && Exact(3, "plan") &&
            Empty(4) && Empty(5) && reader.IsDBNull(6) && reader.IsDBNull(7) && reader.IsDBNull(8) &&
            Empty(9) && Empty(10) && !SqlFlag.Read(reader, 11) && Empty(12) && Exact(13, original.Name) &&
            !reader.IsDBNull(14) && reader.GetDateTime(14) == proof.UpdatedAt && Exact(15, proof.UpdatedBy) &&
            !reader.Read() && !reader.NextResult();
    }
}
