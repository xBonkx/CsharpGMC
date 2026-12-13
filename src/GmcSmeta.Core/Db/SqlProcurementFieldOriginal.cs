using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Exact displayed original of one field in an existing procurement row.
/// Does not create records, resolve suppliers or infer a missing row from a default.</summary>
public sealed class SqlProcurementFieldOriginal
{
    internal SqlNoteWriteBaseline Identity { get; }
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
            _ => throw new InvalidDataException("Unexpected procurement input evidence.")
        };

    internal bool SameEvidence(SqlProcurementFieldOriginal other) =>
        Field == other.Field && ProcurementId == other.ProcurementId &&
        SqlPlainPositionRead.SameIdentity(Identity, other.Identity) &&
        Value.Equals(other.Value) && Equals(Companion, other.Companion) &&
        string.Equals(SupplierName, other.SupplierName, StringComparison.Ordinal);

    internal SqlProcurementFieldOriginal(SqlNoteWriteBaseline identity, long procurementId,
        SqlProcurementField field, SqlWriteValue value, SqlWriteValue? companion, string? supplierName = null)
    {
        if (procurementId <= 0) throw new InvalidDataException("Missing procurement identity.");
        Identity = identity; ProcurementId = procurementId; Field = field; Value = value; Companion = companion; SupplierName = supplierName;
        var valid = field switch
        {
            SqlProcurementField.FactCost => value.Value is null or double,
            SqlProcurementField.DueDate => value.Value is null or DateTime,
            SqlProcurementField.OrderRef or SqlProcurementField.InvoiceRef or SqlProcurementField.Note or SqlProcurementField.Stage => value.Value is string,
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
        var ids = SqlNoteWriteBaseline.BoundedTargets(targets);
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
        return SqlPlainPositionRead.ReadProcurement<SqlProcurementFieldOriginal>(conn, tx, targets, field, (reader, contract, position) =>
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
            return new(new SqlNoteWriteBaseline(reader, contract, position, schema32Fixture), SqlInteger.ReadInt64(reader, 11),
                field, SqlWriteValue.From(reader.IsDBNull(12) ? null : reader.GetValue(12)),
                SqlProcurementFieldPolicy.HasCompanion(field) ? SqlWriteValue.From(reader.GetString(13)) : null,
                field == SqlProcurementField.Supplier && !reader.IsDBNull(14) ? reader.GetString(14) : null);
        }, schema32Fixture);
    }

    internal SqlWriteTarget Target(string column) => new(SqlWriteEntity.Procurement, ProcurementId, column);

    internal IEnumerable<SqlWriteExpectation> Dependencies()
    {
        foreach (var dependency in Identity.Dependencies()) yield return dependency;
        yield return new(new(SqlWriteEntity.Position, PositionId, "out_of_kp"), SqlWriteValue.From(false));
        yield return new(new(SqlWriteEntity.Position, PositionId, "procurement_id"), SqlWriteValue.From(ProcurementId));
        yield return new(Target("position_id"), SqlWriteValue.From(PositionId));
    }

    internal SqlProcurementFieldOriginal WithConfirmed(SqlWriteValue value, SqlWriteValue? companion, string? supplierName = null) =>
        new(Identity, ProcurementId, Field, value, companion, supplierName);
}
