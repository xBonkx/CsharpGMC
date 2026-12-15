using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact displayed original of one field in an existing procurement row.
/// Does not create records, resolve suppliers or infer a missing row from a default.</summary>
public sealed class SqlProcurementFieldOriginal
{
    internal SqlNoteWriteBaseline Identity { get; }
    internal SqlSectionIdentity? LegalOwner { get; }
    internal long? LegalParentId { get; }
    internal bool? LegalOutOfKp { get; }
    internal long? StageSourceId { get; }
    internal long? StageSystemSourceId { get; }
    public long PositionId => Identity.PositionId;
    public long ContractId => Identity.ContractId;
    public Guid ProtocolEpoch => Identity.ProtocolEpoch;
    public long ProcurementId { get; }
    public SqlProcurementField Field { get; }
    public SqlWriteValue Value { get; }
    public SqlWriteValue? Companion { get; }
    public SqlWriteValue? Stage => Field == SqlProcurementField.OrderRef ? Companion : null;
    public string? SupplierName { get; }
    public string InputText => FormatInput(Field, Value, SupplierName);

    internal static string FormatInput(SqlProcurementField field, SqlWriteValue value, string? supplierName = null) =>
        field == SqlProcurementField.Supplier ? supplierName ?? "" : value.Value switch
        {
            null => "",
            double number => number.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
            DateTime day => day.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture),
            string text => text,
            bool flag => flag ? "1" : "0",
            _ => throw new InvalidDataException("Unexpected procurement input evidence.")
        };

    internal bool SameOwnership(SqlProcurementFieldOriginal other) =>
        Field == other.Field && ProcurementId == other.ProcurementId &&
        SqlPlainPositionRead.SameIdentity(Identity, other.Identity) &&
        Equals(LegalOwner, other.LegalOwner) &&
        LegalParentId == other.LegalParentId && LegalOutOfKp == other.LegalOutOfKp &&
        StageSourceId == other.StageSourceId && StageSystemSourceId == other.StageSystemSourceId;

    internal bool SameEvidence(SqlProcurementFieldOriginal other) =>
        SameOwnership(other) && Value.Equals(other.Value) && Equals(Companion, other.Companion) &&
        string.Equals(SupplierName, other.SupplierName, StringComparison.Ordinal);

    internal SqlProcurementFieldOriginal(SqlNoteWriteBaseline identity, long procurementId,
        SqlProcurementField field, SqlWriteValue value, SqlWriteValue? companion, string? supplierName = null,
        SqlSectionIdentity? legalOwner = null, long? legalParentId = null, bool? legalOutOfKp = null,
        long? stageSourceId = null, long? stageSystemSourceId = null)
    {
        if (identity.Schema32Fixture != (legalOwner is not null) ||
            legalOwner is null && (legalParentId is not null || legalOutOfKp is not null ||
                stageSourceId is not null || stageSystemSourceId is not null) ||
            legalParentId is <= 0 || legalParentId == identity.PositionId ||
            stageSourceId is <= 0 || stageSourceId == identity.PositionId ||
            stageSystemSourceId is <= 0 || stageSystemSourceId == identity.SystemId ||
            (stageSourceId is not null && stageSystemSourceId is null) ||
            ((stageSourceId is not null || stageSystemSourceId is not null) && legalOwner?.StageOf is null))
            throw new InvalidDataException("Invalid procurement row ownership.");
        if (legalOwner is not null && (!identity.Schema32Fixture || legalOwner.ContractId != identity.ContractId ||
            legalOwner.ObjectId != identity.ObjectId || legalOwner.ProtocolEpoch != identity.ProtocolEpoch ||
            !identity.Form.Equals(SqlWriteValue.From(legalOwner.Form)) ||
            legalOwner.Locked || legalOwner.Kind is not ("kp" or "main" or "dop")))
            throw new InvalidDataException("Invalid procurement document ownership.");
        LegalOwner = legalOwner; LegalParentId = legalParentId; LegalOutOfKp = legalOutOfKp;
        StageSourceId = stageSourceId; StageSystemSourceId = stageSystemSourceId;
        if (SqlProcurementFieldPolicy.IsScreenDetail(field) && !identity.Schema32Fixture)
            throw new InvalidDataException("Details require owned procurement admission.");
        if (procurementId <= 0) throw new InvalidDataException("Missing procurement identity.");
        Identity = identity; ProcurementId = procurementId; Field = field; Value = value; Companion = companion; SupplierName = supplierName;
        var valid = field switch
        {
            SqlProcurementField.FactCost => value.Value is null or double,
            SqlProcurementField.DueDate or SqlProcurementField.PaidDate => value.Value is null or DateTime,
            SqlProcurementField.OrderRef or SqlProcurementField.InvoiceRef or SqlProcurementField.Note or SqlProcurementField.Stage or
                SqlProcurementField.Replacement or SqlProcurementField.Responsible => value.Value is string,
            SqlProcurementField.DirectToSite => value.Value is bool,
            SqlProcurementField.Supplier => value.Value is null or long,
            _ => false
        };
        if (!valid || (SqlProcurementFieldPolicy.HasCompanion(field) ? companion?.Value is not string : companion is not null) ||
            (field == SqlProcurementField.Supplier && (value.Value is null) != (supplierName is null)))
            throw new InvalidDataException("Unexpected procurement field storage.");
    }

    public static IReadOnlyList<SqlProcurementFieldOriginal> ReadOriginals(string connectionString,
        IEnumerable<(long ContractId, long PositionId)> targets, SqlProcurementField field)
    {
        ArgumentNullException.ThrowIfNull(targets);
        SqlWriteClientAdmission.RequireScopedPilot(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        var result = ReadOriginals(conn, tx, targets, field);
        tx.Commit();
        return result;
    }

    public static IReadOnlyList<SqlProcurementFieldOriginal> ReadOriginals(SqlConnection conn, SqlTransaction tx,
        IEnumerable<(long ContractId, long PositionId)> targets, SqlProcurementField field)
    {
        ArgumentNullException.ThrowIfNull(targets);
        if (!ReferenceEquals(tx.Connection, conn) || tx.IsolationLevel != IsolationLevel.Snapshot)
            throw new InvalidOperationException("Displayed procurement originals require active Snapshot.");
        return ReadCurrent(conn, tx, SqlNoteWriteBaseline.BoundedTargets(targets), field);
    }

    internal static IReadOnlyList<SqlProcurementFieldOriginal> CaptureOwnedSchema32(string cs, string nonce,
        IEnumerable<(long ContractId, long PositionId)> targets, SqlProcurementField field)
    {
        ArgumentNullException.ThrowIfNull(targets);
        _ = SqlProcurementFieldPolicy.Column(field);
        var ids = targets.Take(SqlProcurementFieldCommand.MaxOwnedPositions + 1).ToArray();
        if (ids.Length is < 1 or > SqlProcurementFieldCommand.MaxOwnedPositions ||
            ids.Any(t => t.ContractId <= 0 || t.PositionId <= 0) ||
            ids.Select(t => t.PositionId).Distinct().Count() != ids.Length)
            throw new ArgumentException("Exact bounded owned procurement targets required.", nameof(targets));
        using var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce);
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
        var originals = ReadCurrent(conn, tx, ids, field, schema32Fixture: true);
        tx.Commit();
        return originals;
    }

    internal static IReadOnlyList<SqlProcurementFieldOriginal> ReadCurrent(SqlConnection conn, SqlTransaction tx,
        IReadOnlyList<(long ContractId, long PositionId)> targets, SqlProcurementField field, bool schema32Fixture = false)
    {
        long bytes = 0;
        var budget = schema32Fixture ? new SqlFeedProjectionBudget() : null;
        if (targets.Count < 1 || targets.Count > SqlProcurementFieldCommand.PositionLimit(schema32Fixture))
            throw new ArgumentOutOfRangeException(nameof(targets));
        SqlProcurementFieldOriginal Project(SqlDataReader reader, long contract, long position)
        {
            if (SqlProcurementFieldPolicy.Storage(field).Type == SqlDbType.NVarChar && !reader.IsDBNull(12))
            {
                var length = reader.GetChars(12, 0, null, 0, 0);
                if (length > SqlWriteBinaryCodec.MaxTextLength || length * 2 > SqlWriteBinaryCodec.MaxPayloadBytes - bytes)
                    throw new SqlWriteDependencyException("Procurement original text budget exceeded.");
                bytes += length * 2;
            }
            if (budget is not null)
            {
                budget.ChargeIdentity(reader);
                if (SqlProcurementFieldPolicy.Storage(field).Type == SqlDbType.NVarChar) budget.Charge(reader, 12);
                if (SqlProcurementFieldPolicy.HasCompanion(field)) budget.Charge(reader, 13);
                if (field == SqlProcurementField.Supplier) budget.Charge(reader, 14);
            }
            var identity = new SqlNoteWriteBaseline(reader, contract, position, schema32Fixture);
            var owner = schema32Fixture ? ReadLegalOwner(reader, identity, 15, budget) : null;
            var (parent, outside, source, systemSource) = ReadOwnedPosition(reader, 15, owner);
            return new(identity, SqlInteger.ReadInt64(reader, 11),
                field, SqlWriteValue.From(reader.IsDBNull(12) ? null : reader.GetValue(12)),
                SqlProcurementFieldPolicy.HasCompanion(field) ? SqlWriteValue.From(reader.GetString(13)) : null,
                field == SqlProcurementField.Supplier && !reader.IsDBNull(14) ? reader.GetString(14) : null,
                owner, parent, outside, source, systemSource);
        }
        IReadOnlyList<SqlProcurementFieldOriginal> ReadBatch(IReadOnlyList<(long ContractId, long PositionId)> batch) =>
            SqlPlainPositionRead.ReadProcurement<SqlProcurementFieldOriginal>(conn, tx, batch, field, Project, schema32Fixture);
        if (targets.Count <= SqlNoteWriteBaseline.MaxRefreshPositions) return ReadBatch(targets);
        // Both evidence budgets are shared across every chunk. No partial
        // result is exposed, and the same transaction protects the full read.
        var result = new List<SqlProcurementFieldOriginal>(targets.Count);
        foreach (var batch in targets.Chunk(SqlNoteWriteBaseline.MaxRefreshPositions))
            result.AddRange(ReadBatch(batch));
        return result.AsReadOnly();
    }

    // All owned procurement row types use the exact same document decoder.
    // The historical LegalOwner property also carries plain/linked KP and stage owners.
    internal static SqlSectionIdentity ReadLegalOwner(SqlDataReader reader, SqlNoteWriteBaseline identity,
        int offset, SqlFeedProjectionBudget? budget) =>
        SqlSectionIdentity.ReadOwnedRow(reader, identity.ContractId, offset, budget);

    internal static (long? Parent, bool? OutOfKp, long? Source, long? SystemSource) ReadOwnedPosition(
        SqlDataReader reader, int ownerOffset, SqlSectionIdentity? owner)
    {
        if (owner is null) return (null, null, null, null);
        var offset = ownerOffset + SqlPlainPositionRead.ProcurementOwnerColumnCount - 4;
        long? Id(int ordinal) => reader.IsDBNull(ordinal) ? null : SqlInteger.ReadInt64(reader, ordinal);
        return (Id(offset), reader.IsDBNull(offset+1) ? null : SqlFlag.Read(reader, offset+1),
            Id(offset+2), Id(offset+3));
    }

    internal SqlWriteTarget Target(string column) => new(SqlWriteEntity.Procurement, ProcurementId, column);

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach (var dependency in Identity.Dependencies())
            if (LegalOwner is null || dependency.Target.Entity is not (SqlWriteEntity.Contract or SqlWriteEntity.Object) &&
                !(dependency.Target.Entity == SqlWriteEntity.Position && dependency.Target.Field is "parent_id" or "stage_src"))
                yield return dependency;
        if (LegalOwner is not null)
        {
            foreach (var dependency in LegalOwner.Dependencies()) yield return dependency;
            yield return new(new(SqlWriteEntity.Contract, ContractId, "locked"), SqlWriteValue.From(false));
            yield return new(new(SqlWriteEntity.Position, PositionId, "parent_id"), SqlWriteValue.From(LegalParentId));
            yield return new(new(SqlWriteEntity.Position, PositionId, "stage_src"), SqlWriteValue.From(StageSourceId));
            yield return new(new(SqlWriteEntity.System, Identity.SystemId, "stage_sys_src"), SqlWriteValue.From(StageSystemSourceId));
        }
        yield return new(new(SqlWriteEntity.Position, PositionId, "out_of_kp"),
            SqlWriteValue.From(LegalOwner is null ? false : LegalOutOfKp));
        yield return new(new(SqlWriteEntity.Position, PositionId, "procurement_id"), SqlWriteValue.From(ProcurementId));
        yield return new(Target("position_id"), SqlWriteValue.From(PositionId));
    }

    internal SqlProcurementFieldOriginal WithConfirmed(SqlWriteValue value, SqlWriteValue? companion, string? supplierName = null) =>
        new(Identity, ProcurementId, Field, value, companion, supplierName, LegalOwner, LegalParentId, LegalOutOfKp,
            StageSourceId, StageSystemSourceId);
}
