using System.Data;
using System.Globalization;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

// The existing transfer owns calculated amounts, not manually entered
// amounts. Keep its aggregate, Python rounding, and no-price exclusion
// identical across legacy and scoped paths.
internal static partial class SqlSystemSmrTransfer
{
    internal const int BatchSize = 256;
    internal const int MaxAmountWitnessSystems = SqlServerSmrMode.MaxCollateralSystems;
    private const string AmountWitnessSql = """
        SELECT TOP (@amountWitnessRows) sy.id,sy.smr_amount
        FROM dbo.systems sy WHERE sy.contract_id=@id ORDER BY sy.id;
        """;
    internal sealed record SystemMetadata(long? Order, string? Heading, string? SourceNumber);
    internal sealed record Entry(long Id, decimal Amount, SqlWriteValue Original,
        SqlWriteValue? DirectName = null, long? DirectParent = null, SqlWriteValue? DirectDiscount = null,
        SystemMetadata? DirectSystemMetadata = null, string? LegalFinancialCollateral = null, long? DirectStageSource = null);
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
    // Valid stage edges and saved local acts do not prohibit this scalar.
    // Reject unproved source owners and foreign act lines; the same predicate
    // serves capture, transactional postimage and readback.
    private const string DirectSql = """
        SELECT sy.id,sy.smr_amount,sy.name,sy.parent_id,c.discount_percent,sy.[order],sy.heading,sy.source_num,sy.stage_sys_src
        FROM dbo.systems sy JOIN dbo.contracts c ON c.id=sy.contract_id
        WHERE sy.contract_id=@id AND sy.id=@system
          AND (sy.stage_sys_src IS NULL OR EXISTS(SELECT 1 FROM dbo.systems source
              WHERE source.id=sy.stage_sys_src AND source.contract_id=c.stage_of))
          AND NOT EXISTS(SELECT 1 FROM dbo.systems linked JOIN dbo.contracts child ON child.id=linked.contract_id
              WHERE linked.stage_sys_src=sy.id AND (child.stage_of IS NULL OR child.stage_of<>c.id))
          AND NOT EXISTS(SELECT 1 FROM dbo.positions p WHERE p.system_id=sy.id AND
              ((p.stage_src IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.positions source
                    JOIN dbo.systems source_system ON source_system.id=source.system_id
                    WHERE source.id=p.stage_src AND source_system.contract_id=c.stage_of AND source_system.id=sy.stage_sys_src))
               OR EXISTS(SELECT 1 FROM dbo.positions linked_position
                    JOIN dbo.systems linked_system ON linked_system.id=linked_position.system_id
                    JOIN dbo.contracts child ON child.id=linked_system.contract_id
                    WHERE linked_position.stage_src=p.id AND (child.stage_of IS NULL OR child.stage_of<>c.id
                        OR linked_system.stage_sys_src IS NULL OR linked_system.stage_sys_src<>sy.id))
               OR EXISTS(SELECT 1 FROM dbo.act_lines al JOIN dbo.acts a ON a.id=al.act_id
                    WHERE al.position_id=p.id AND a.contract_id<>c.id AND NOT (p.parent_id IS NULL AND
                        (a.contract_id=c.stage_of OR EXISTS(SELECT 1 FROM dbo.contracts child
                            WHERE child.id=a.contract_id AND child.stage_of=c.id))))))
          AND (sy.parent_id IS NULL OR EXISTS(SELECT 1 FROM dbo.systems parent
               WHERE parent.id=sy.parent_id AND parent.contract_id=sy.contract_id));
        """;

    // A legal scalar changes only the selected system in its own document.
    // Preserve the base's native money and every other operand of the two
    // system aggregates. These are write-transaction witnesses, not UI CAS.
    private const int MaxLegalOtherSystems = 10000;
    private const string LegalFinancialSql = """
        SELECT b.id,b.locked,b.smr_mode,b.smr_amount,b.smr_percent,b.transport_amount,b.pnr_amount,b.discount_percent,
               b.pnr_cost,b.transport_cost,b.consumables_cost,b.other_cost,b.reserve_cost
        FROM dbo.contracts c JOIN dbo.contracts b WITH (HOLDLOCK) ON b.id=c.base_contract_id WHERE c.id=@id;
        SELECT TOP (10001) sy.contract_id,sy.id,sy.smr_amount
        FROM dbo.contracts c JOIN dbo.systems sy WITH (HOLDLOCK)
          ON sy.contract_id=c.id OR sy.contract_id=c.base_contract_id
        WHERE c.id=@id AND NOT (sy.contract_id=@id AND sy.id=@system)
        ORDER BY sy.contract_id,sy.id;
        """;

    internal static IReadOnlyList<Entry> Read(SqlConnection conn, SqlTransaction tx, long contractId,
        CancellationToken token = default) =>
        ReadCore(conn, tx, contractId, token, scoped: false).Entries;

    internal static (SqlTotalsArticleOriginal Identity, IReadOnlyList<Entry> Entries, string? UntargetedAmountProof, string? SourceProof) ReadScoped(
        SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token,
        bool schema32Fixture = false, bool includeTransportNote = false, long? directSystemId = null,
        bool legalDirect = false, bool captureUntargetedAmounts = false,
        SqlSystemSmrTransferOriginal? verifiedAggregate = null, SqlSystemSmrTransferOriginal? readbackAggregate = null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, contractId, token);
        if (directSystemId is not null && (!schema32Fixture || directSystemId <= 0))
            throw new ArgumentException("Exact owned system amount target required.");
        if (legalDirect && directSystemId is null)
            throw new ArgumentException("Legal ownership is only for an exact direct system.");
        if (captureUntargetedAmounts && directSystemId is not null)
            throw new ArgumentException("Aggregate system amount witness is for transfer only.");
        if (verifiedAggregate is not null && (!schema32Fixture || directSystemId is not null ||
            !captureUntargetedAmounts || tx.IsolationLevel != IsolationLevel.ReadCommitted ||
            verifiedAggregate.ContractId != contractId || verifiedAggregate.DirectSystemId is not null ||
            verifiedAggregate.SourceProof is null || verifiedAggregate.UntargetedAmountProof is null))
            throw new ArgumentException("Exact verified native aggregate required.");
        if (readbackAggregate is not null && (!schema32Fixture || directSystemId is not null ||
            captureUntargetedAmounts || verifiedAggregate is not null || tx.IsolationLevel != IsolationLevel.Snapshot ||
            readbackAggregate.ContractId != contractId || !readbackAggregate.OrdinarySystemsAggregate))
            throw new ArgumentException("Exact ordinary systems-mode readback required.");
        var result = ReadCore(conn, tx, contractId, token, scoped: true, schema32Fixture: schema32Fixture,
            includeTransportNote: includeTransportNote, directSystemId: directSystemId, legalDirect: legalDirect,
            captureUntargetedAmounts: captureUntargetedAmounts, verifiedAggregate: verifiedAggregate, readbackAggregate: readbackAggregate);
        return (result.Identity ?? throw new InvalidDataException("Missing transfer identity."),
            result.Entries, result.UntargetedAmountProof, result.SourceProof);
    }

    private static (SqlTotalsArticleOriginal? Identity, IReadOnlyList<Entry> Entries, string? UntargetedAmountProof, string? SourceProof) ReadCore(
        SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token, bool scoped,
        bool schema32Fixture = false, bool includeTransportNote = false, long? directSystemId = null,
        bool legalDirect = false, bool captureUntargetedAmounts = false,
        SqlSystemSmrTransferOriginal? verifiedAggregate = null, SqlSystemSmrTransferOriginal? readbackAggregate = null)
    {
        SqlServerWorkspace.RequirePilotDatabase(conn.ConnectionString);
        if (contractId <= 0 || !ReferenceEquals(tx.Connection, conn))
            throw new ArgumentException("Active transfer transaction and exact contract required.");
        token.ThrowIfCancellationRequested();
        var dependencies = """
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.acts a WHERE a.contract_id=@id
              AND (a.signed=1 OR EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.act_id=a.id)))
              OR EXISTS(SELECT 1 FROM dbo.systems sy WHERE sy.contract_id=@id AND sy.stage_sys_src IS NOT NULL)
            """ + (legalDirect ? """
              OR EXISTS(SELECT 1 FROM dbo.contracts c LEFT JOIN dbo.contracts d
                    ON d.stage_of=c.id OR d.stage_of=c.base_contract_id
                  WHERE c.id=@id AND (d.id IS NOT NULL OR c.stage_sum IS NOT NULL))
            """ : "") + " THEN 1 ELSE 0 END;";
        // Preserve the unrelated transport calculator note across the direct
        // write and its audit. It is transaction-local evidence, not an edit
        // expectation: a peer may change it before this transaction begins.
        if (directSystemId is not null && tx.IsolationLevel == IsolationLevel.ReadCommitted)
            includeTransportNote = true;
        var identitySql = schema32Fixture ? SqlTotalsArticleOriginal.SmrOwnerSql(includeTransportNote)
            : SqlTotalsArticleOriginal.ReadSql(false, includeTransportNote);
        // Keep the transaction's native article preimage stable for the
        // post-audit check without an exclusive contract applock. Other
        // direct system writers can share this exact contract-row lock.
        // Snapshot previews/readback keep their ordinary nonlocking semantics.
        if (directSystemId is not null && tx.IsolationLevel == IsolationLevel.ReadCommitted)
            identitySql = identitySql.Replace("FROM dbo.contracts c",
                "FROM dbo.contracts c WITH (HOLDLOCK)", StringComparison.Ordinal);
        var amountsSql = verifiedAggregate is not null ? AmountWitnessSql : readbackAggregate is not null ? AmountWitnessSql : directSystemId is null ? ReadSql : DirectSql;
        // The write owns exactly this system row. Stabilize its native metadata
        // only for the short write transaction; snapshot preview stays nonlocking.
        if (directSystemId is not null && tx.IsolationLevel == IsolationLevel.ReadCommitted)
            amountsSql = amountsSql.Replace("FROM dbo.systems sy JOIN",
                "FROM dbo.systems sy WITH (UPDLOCK,HOLDLOCK) JOIN", StringComparison.Ordinal);
        var captureSource = schema32Fixture && directSystemId is null && verifiedAggregate is null;
        var captureLegalCollateral = legalDirect && tx.IsolationLevel == IsolationLevel.ReadCommitted;
        using var cmd = new SqlCommand((scoped ? identitySql + (schema32Fixture ? "" : dependencies) : "") + amountsSql +
            (captureLegalCollateral ? LegalFinancialSql : "") +
            (captureUntargetedAmounts && verifiedAggregate is null ? AmountWitnessSql : "") +
            (captureSource ? SourceWitnessSql.Replace("dbo.positions p", "dbo.positions p" +
                (tx.IsolationLevel == IsolationLevel.ReadCommitted ? " WITH (HOLDLOCK)" : ""), StringComparison.Ordinal) : ""), conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        if (directSystemId is long systemId)
            cmd.Parameters.Add("@system", SqlDbType.BigInt).Value = systemId;
        if (captureUntargetedAmounts || readbackAggregate is not null)
            cmd.Parameters.Add("@amountWitnessRows", SqlDbType.Int).Value = MaxAmountWitnessSystems + 1;
        using var cancel = SqlReadCancellation.Register(cmd, token);
        using var reader = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        SqlTotalsArticleOriginal? identity = null;
        if (scoped)
        {
            identity = SqlTotalsArticleOriginal.ReadCurrentResult(reader, contractId, token, schema32Fixture,
                includeTransportNote, stageGroup: schema32Fixture);
            if (schema32Fixture && (identity.LegalOwner is not { } owner ||
                !SqlSystemSmrTransferOriginal.SupportsDirectOwner(owner) ||
                owner.StageOf is null && identity.StageGroupAllocated))
                throw new SqlWriteDependencyException("СМР полного документа рассчитывается по этапам.");
            if (!identity.Locked.Equals(SqlWriteValue.From(false)) ||
                identity.SmrMode.Value is not string mode || mode is not ("sum" or "pos" or "percent" or "systems"))
                throw new SqlWriteDependencyException("SMR transfer requires an unsigned ordinary KP with known mode.");
            if (directSystemId is not null && mode != "systems")
                throw new SqlWriteDependencyException("Режим СМР не «по системам».");
            if (!schema32Fixture && (!reader.NextResult() || !reader.Read() || SqlFlag.Read(reader, 0) || reader.Read()))
                throw new SqlWriteDependencyException("SMR transfer has act or linked system dependencies.");
            if (!reader.NextResult()) throw new InvalidDataException("Missing transfer amounts.");
        }
        if (verifiedAggregate is not null)
        {
            // Only the terminal owned writer supplies this original, after
            // exact full retained source/peer evidence on the same transaction.
            // One existing native all-system packet verifies selected values
            // AND the untargeted digest; do not aggregate or reread positions.
            var (terminal, proof) = ReadVerifiedAggregateAmounts(reader, verifiedAggregate.Entries, token);
            if (reader.NextResult()) throw new InvalidDataException("Unexpected terminal SMR result.");
            return (identity, terminal, proof, verifiedAggregate.SourceProof);
        }
        if (readbackAggregate is not null)
        {
            // Unlike the write-terminal witness, this is a later Snapshot.
            // Prove the unchanged raw source here, not from an old receipt or
            // displayed aggregate. The exact native selected amounts are read
            // before publishing, with the original identity and mode intact.
            var (terminal, _) = ReadVerifiedAggregateAmounts(reader, readbackAggregate.Entries, token);
            if (!reader.NextResult()) throw new InvalidDataException("Missing SMR readback source witness.");
            var source = ReadNativeProof(reader, [7], token);
            if (identity is null || !readbackAggregate.Identity.SameIdentity(identity) ||
                !SqlSystemSmrTransferOriginal.OrdinarySystemsOwner(identity) || source != readbackAggregate.SourceProof)
                throw new SqlWriteDependencyException("SMR readback source or owner changed.");
            return (identity, terminal, null, source);
        }
        var entries = new List<Entry>();
        var seen = new HashSet<long>();
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (scoped && entries.Count == MaxAmountWitnessSystems)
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
                        reader.IsDBNull(7) ? null : reader.GetString(7)),
                    DirectStageSource: reader.IsDBNull(8) ? null : SqlInteger.ReadInt64(reader, 8)));
            }
            else
            {
                var amount = Money.FromDouble(FinanceReader.PythonRound(
                    Convert.ToDouble(reader.GetValue(1), CultureInfo.InvariantCulture), 2));
                entries.Add(new Entry(id, amount, ReadValue(reader, 3)));
            }
        }
        if (directSystemId is not null && entries.Count != 1)
            throw new SqlWriteDependencyException("Система отсутствует или изменила принадлежность.");
        if (captureLegalCollateral)
        {
            if (!reader.NextResult()) throw new InvalidDataException("Missing linked SMR financial evidence.");
            var collateral = ReadLegalFinancialCollateral(reader, contractId, identity!.LegalOwner!.BaseContractId);
            entries[0] = entries[0] with { LegalFinancialCollateral = collateral };
        }
        string? untargetedAmountProof = null;
        if (captureUntargetedAmounts)
        {
            if (!reader.NextResult()) throw new InvalidDataException("Missing system amount witness.");
            untargetedAmountProof = ReadUntargetedAmountProof(reader, seen, token);
        }
        string? sourceProof = null;
        if (captureSource)
        {
            if (!reader.NextResult()) throw new InvalidDataException("Missing exact SMR source witness.");
            sourceProof = ReadNativeProof(reader, [7], token);
        }
        if (!captureSource && !captureLegalCollateral && reader.NextResult())
            throw new InvalidDataException("Unexpected system SMR transfer result.");
        return (identity, entries.ToArray(), untargetedAmountProof, sourceProof);
    }

    // All systems contribute to systems-mode totals, even when the legacy
    // work_sell aggregate skips them. Prove only untargeted amounts here;
    // changed targets are already checked by their native receipts.
    internal static (Entry[] Entries,string Proof) ReadVerifiedAggregateAmounts(System.Data.Common.DbDataReader reader,
        IReadOnlyList<Entry> retained,CancellationToken token=default)
    {
        var entries=retained.ToDictionary(e=>e.Id);
        var actual=new List<Entry>(entries.Count);
        var proof=ReadUntargetedAmountProof(reader,entries.Keys.ToHashSet(),token,
            (id,value)=>actual.Add(entries[id] with {Original=value}));
        return (actual.ToArray(),proof);
    }

    internal static string ReadUntargetedAmountProof(System.Data.Common.DbDataReader reader,
        IReadOnlySet<long> targets, CancellationToken token = default, Action<long,SqlWriteValue>? selectedAmount=null) => SqlWriteFingerprint.ComputeEvidence(writer =>
    {
        if (reader.FieldCount != 2) throw new InvalidDataException("Unexpected system amount witness shape.");
        var previous = 0L;
        var count = 0;
        var targetsSeen = 0;
        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (++count > MaxAmountWitnessSystems)
                throw new SqlWriteDependencyException("SMR transfer exceeds bounded system amount evidence.");
            var id = SqlInteger.ReadInt64(reader, 0);
            if (id <= previous) throw new InvalidDataException("Unordered or duplicate system amount witness.");
            previous = id;
            if (targets.Contains(id))
            {
                targetsSeen++;
                if (selectedAmount is not null)
                    selectedAmount(id,SqlWriteValue.From(reader.IsDBNull(1) ? null : (object)reader.GetDouble(1)));
                continue;
            }
            writer.Write(id);
            SqlWriteBinaryCodec.Scalar(writer,
                SqlWriteValue.From(reader.IsDBNull(1) ? null : (object)reader.GetDouble(1)));
        }
        if (targetsSeen != targets.Count)
            throw new SqlWriteDependencyException("A calculated system left the transfer scope.");
    });

    internal static string ReadLegalFinancialCollateral(System.Data.Common.DbDataReader reader, long contractId,
        long? baseId) => SqlWriteFingerprint.ComputeEvidence(writer =>
    {
        if (reader.FieldCount != 13 || reader.Read() != baseId.HasValue)
            throw new InvalidDataException("Missing or unexpected base financial evidence.");
        if (baseId is long expectedBase)
        {
            if (SqlInteger.ReadInt64(reader, 0) != expectedBase)
                throw new InvalidDataException("Linked base changed during system amount edit.");
            writer.Write(expectedBase);
            for (var index = 1; index < reader.FieldCount; index++)
                Scalar(index);
            if (reader.Read()) throw new InvalidDataException("Ambiguous base financial evidence.");
        }
        if (!reader.NextResult() || reader.FieldCount != 3)
            throw new InvalidDataException("Missing unchanged systems' amounts.");
        var count = 0;
        long previousContract = 0, previousSystem = 0;
        while (reader.Read())
        {
            var owner = SqlInteger.ReadInt64(reader, 0);
            var system = SqlInteger.ReadInt64(reader, 1);
            if (++count > MaxLegalOtherSystems || (owner != contractId && owner != baseId) ||
                owner < previousContract || system <= 0 || (owner == previousContract && system <= previousSystem))
                throw new SqlWriteDependencyException("Не подтверждён полный состав сумм систем связанного документа.");
            previousContract = owner;
            previousSystem = system;
            writer.Write(owner);
            writer.Write(system);
            Scalar(2);
        }
        if (reader.NextResult()) throw new InvalidDataException("Unexpected linked SMR financial evidence.");

        void Scalar(int ordinal) => SqlWriteBinaryCodec.Scalar(writer,
            SqlWriteValue.From(reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal)));
    });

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
