using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The existing transfer owns calculated amounts, not manually entered
// amounts. Keep its aggregate, Python rounding, and no-price exclusion
// identical across legacy and scoped paths.
internal static class SqlSystemSmrTransfer
{
    internal const int BatchSize = 256;
    internal sealed record SystemMetadata(long? Order, string? Heading, string? SourceNumber);
    internal sealed record Entry(long Id, decimal Amount, SqlWriteValue Original,
        SqlWriteValue? DirectName = null, long? DirectParent = null, SqlWriteValue? DirectDiscount = null,
        SystemMetadata? DirectSystemMetadata = null);
    internal sealed record Change(long Id, SqlWriteValue Before, SqlWriteValue After);

    private const string ReadSql = """
        SELECT sy.id, COALESCE(SUM(p.work_sell*COALESCE(p.qty,0)),0), MAX(sy.[order]), sy.smr_amount
        FROM dbo.systems sy
        JOIN dbo.positions p ON p.system_id=sy.id AND p.parent_id IS NULL
          AND ISNULL(p.out_of_kp,0)=0 AND p.work_sell IS NOT NULL
        WHERE sy.contract_id=@id GROUP BY sy.id, sy.smr_amount ORDER BY MAX(sy.[order]), sy.id;
        """;

    // A manually entered system amount owns only one native scalar; no
    // work_sell aggregation or priced-position eligibility is needed.
    // Reject incoming stage references too, even if a stale cross-contract
    // link no longer has a matching stage_of header. Position-level edges
    // may also be corrupt independently of the system/header owner. The
    // same predicate serves capture, transactional postimage and readback.
    private const string DirectSql = """
        SELECT sy.id,sy.smr_amount,sy.name,sy.parent_id,c.discount_percent,sy.[order],sy.heading,sy.source_num
        FROM dbo.systems sy JOIN dbo.contracts c ON c.id=sy.contract_id
        WHERE sy.contract_id=@id AND sy.id=@system AND sy.stage_sys_src IS NULL
          AND NOT EXISTS(SELECT 1 FROM dbo.systems linked WHERE linked.stage_sys_src=sy.id)
          AND NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.system_id=sy.id AND
              (p.stage_src IS NOT NULL
               OR EXISTS(SELECT 1 FROM dbo.positions linked_position WHERE linked_position.stage_src=p.id)
               OR EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)))
          AND (sy.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.systems parent
               WHERE parent.id=sy.parent_id AND parent.contract_id=sy.contract_id));
        """;

    internal static IReadOnlyList<Entry> Read(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default) =>
        ReadCore(conn, tx, contractId, token, scoped: false).Entries;

    internal static (SqlTotalsArticleOriginal Identity, IReadOnlyList<Entry> Entries) ReadScoped(
        SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token,
        bool schema32Fixture = false, bool includeTransportNote = false, long? directSystemId = null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, contractId, token);
        if (directSystemId is not null && (!schema32Fixture || directSystemId <= 0))
            throw new ArgumentException("Exact owned system amount target required.");
        var result = ReadCore(conn, tx, contractId, token, scoped: true, schema32Fixture: schema32Fixture,
            includeTransportNote: includeTransportNote, directSystemId: directSystemId);
        return (result.Identity ?? throw new InvalidDataException("Missing transfer identity."), result.Entries);
    }

    private static (SqlTotalsArticleOriginal? Identity, IReadOnlyList<Entry> Entries) ReadCore(
        SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token, bool scoped,
        bool schema32Fixture = false, bool includeTransportNote = false, long? directSystemId = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(conn.ConnectionString);
        if (contractId <= 0 || !ReferenceEquals(tx.Connection, conn))
            throw new ArgumentException("Active transfer transaction and exact contract required.");
        token.ThrowIfCancellationRequested();
        const string dependencies = """
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=@id
              AND (a.signed=1 OR EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.act_id=a.id)))
              OR EXISTS(SELECT 1 FROM dbo.systems sy WHERE sy.contract_id=@id AND sy.stage_sys_src IS NOT NULL)
              THEN 1 ELSE 0 END;
            """;
        // Preserve the unrelated transport calculator note across the direct
        // write and its audit. It is transaction-local evidence, not an edit
        // expectation: a peer may change it before this transaction begins.
        if (directSystemId is not null && tx.IsolationLevel == IsolationLevel.ReadCommitted)
            includeTransportNote = true;
        var identitySql = SqlTotalsArticleOriginal.ReadSql(schema32Fixture, includeTransportNote);
        // Keep the transaction's native article preimage stable for the
        // post-audit check without an exclusive contract applock. Other
        // direct system writers can share this exact contract-row lock.
        // Snapshot previews/readback keep their ordinary nonlocking semantics.
        if (directSystemId is not null && tx.IsolationLevel == IsolationLevel.ReadCommitted)
            identitySql = identitySql.Replace("FROM dbo.contracts c JOIN",
                "FROM dbo.contracts c WITH (HOLDLOCK) JOIN", StringComparison.Ordinal);
        var amountsSql = directSystemId is null ? ReadSql : DirectSql;
        // The write owns exactly this system row. Stabilize its native metadata
        // only for the short write transaction; snapshot preview stays nonlocking.
        if (directSystemId is not null && tx.IsolationLevel == IsolationLevel.ReadCommitted)
            amountsSql = amountsSql.Replace("FROM dbo.systems sy JOIN",
                "FROM dbo.systems sy WITH (UPDLOCK,HOLDLOCK) JOIN", StringComparison.Ordinal);
        using var cmd = new SqlCommand((scoped ? identitySql + dependencies : "") + amountsSql, conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        if (directSystemId is long systemId)
            cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        SqlTotalsArticleOriginal? identity = null;
        if (scoped)
        {
            identity = SqlTotalsArticleOriginal.ReadCurrentResult(reader, contractId, token, schema32Fixture, includeTransportNote);
            if (!identity.Locked.Equals(SqlWriteValue.From(false)) ||
                identity.SmrMode.Value is not string mode || mode is not ("sum" or "pos" or "percent" or "systems"))
                throw new SqlWriteDependencyException("SMR transfer requires an unsigned ordinary KP with known mode.");
            if (directSystemId is not null && mode != "systems")
                throw new SqlWriteDependencyException("Режим СМР не «по системам».");
            if (!reader.NextResult() || !reader.Read() || SqlFlag.Read(reader, 0) || reader.Read())
                throw new SqlWriteDependencyException("SMR transfer has act or linked system dependencies.");
            if (!reader.NextResult()) throw new InvalidDataException("Missing transfer amounts.");
        }
        var entries = new List<Entry>();
        var seen = new HashSet<long>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (scoped && entries.Count == BatchSize)
                throw new SqlWriteDependencyException("SMR transfer exceeds bounded system scope.");
            var id = SqlInteger.ReadInt64(reader, 0);
            if (!seen.Add(id)) throw new InvalidDataException("Duplicate SMR system.");
            if (directSystemId is not null)
            {
                if (id != directSystemId || entries.Count != 0)
                    throw new InvalidDataException("Unexpected direct system amount result.");
                entries.Add(new Entry(id, 0m, ReadValue(reader, 1),
                    SqlWriteValue.From(reader.IsDBNull(2) ? null : reader.GetString(2)),
                    reader.IsDBNull(3) ? null : SqlInteger.ReadInt64(reader, 3), ReadValue(reader, 4),
                    new SystemMetadata(reader.IsDBNull(5) ? null : SqlInteger.ReadInt64(reader, 5),
                        reader.IsDBNull(6) ? null : reader.GetString(6),
                        reader.IsDBNull(7) ? null : reader.GetString(7))));
            }
            else
            {
                var amount = Money.FromDouble(FinanceReader.PythonRound(
                    Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture), 2));
                entries.Add(new Entry(id, amount, ReadValue(reader, 3)));
            }
        }
        if (reader.NextResult())
            throw new InvalidDataException("Unexpected system SMR transfer result.");
        if (directSystemId is not null && entries.Count != 1)
            throw new SqlWriteDependencyException("Система отсутствует или изменила принадлежность.");
        return (identity, entries.ToArray());
    }

    private static SqlWriteValue ReadValue(SqlDataReader reader, int ordinal) =>
        SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : Convert.ToDouble(reader.GetValue(ordinal), CultureInfo.InvariantCulture));

    internal static bool LegacyUnchanged(Entry entry) =>
        Money.FromDouble(entry.Original.Value is double value ? value : -1d) == entry.Amount;

    // One bounded set update per chunk, shared by both writers. SQL-native
    // NULL/float CAS and actual OUTPUT are checked before the caller commits.
    // The legacy transaction remains responsible for revision/undo/audit.
    internal static IReadOnlyList<SqlWriteAppliedChange> Apply(SqlConnection conn, SqlTransaction tx,
        long contractId, IReadOnlyList<Change> changes, bool retainReceipt = true)
    {
        SqlServerWorkspace.RequirePilotDatabase(conn.ConnectionString);
        if (contractId <= 0 || !ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Serializable or IsolationLevel.ReadCommitted))
            throw new ArgumentException("Active transfer write transaction and exact contract required.");
        if (changes.Any(c => c.Id <= 0 || !IsAmount(c.Before) || !IsAmount(c.After)) ||
            changes.Select(c => c.Id).Distinct().Count() != changes.Count)
            throw new ArgumentException("Distinct exact system amounts required.", nameof(changes));
        var actual = retainReceipt ? new List<SqlWriteAppliedChange>(changes.Count) : null;
        foreach (var chunk in changes.Chunk(BatchSize))
        {
            using var cmd = new SqlCommand { Connection = conn, Transaction = tx };
            cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
            var tuples = new string[chunk.Length];
            for (var i = 0; i < chunk.Length; i++)
            {
                var suffix = i.ToString(CultureInfo.InvariantCulture);
                var change = chunk[i];
                cmd.Parameters.Add("@id" + suffix, SqlDbType.BigInt).Value = change.Id;
                cmd.Parameters.Add("@before" + suffix, SqlDbType.Float).Value = change.Before.Value ?? DBNull.Value;
                cmd.Parameters.Add("@after" + suffix, SqlDbType.Float).Value = change.After.Value ?? DBNull.Value;
                tuples[i] = "(@id" + suffix + ",@before" + suffix + ",@after" + suffix + ")";
            }
            cmd.CommandText = "SET NOCOUNT ON; DECLARE @actual TABLE(id bigint PRIMARY KEY,before_value float NULL,after_value float NULL);" +
                "UPDATE sy SET smr_amount=v.after_value OUTPUT inserted.id,deleted.smr_amount,inserted.smr_amount INTO @actual " +
                "FROM dbo.systems sy JOIN (VALUES " + string.Join(",", tuples) +
                ") v(id,before_value,after_value) ON sy.id=v.id WHERE sy.contract_id=@contract " +
                "AND (sy.smr_amount=v.before_value OR (sy.smr_amount IS NULL AND v.before_value IS NULL));" +
                "SELECT id,before_value,after_value FROM @actual ORDER BY id;";
            var expected = chunk.ToDictionary(c => c.Id);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = SqlInteger.ReadInt64(r, 0);
                var before = ReadValue(r, 1);
                var after = ReadValue(r, 2);
                if (!expected.Remove(id, out var change) || !before.Equals(change.Before) || !after.Equals(change.After))
                    throw new DBConcurrencyException("System SMR output does not match exact transfer.");
                actual?.Add(new(new(SqlWriteEntity.System, id, "smr_amount"), before, after));
            }
            if (r.NextResult() || expected.Count != 0)
                throw new DBConcurrencyException("System changed during SMR transfer.");
        }
        return actual is null ? Array.Empty<SqlWriteAppliedChange>() : actual;
    }

    private static bool IsAmount(SqlWriteValue value) => value.Value is null or double;
}
