using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Legacy SAFE metadata-only SMR switch and shared mode evidence.
/// No price/formula conversion; the common planner refuses unproved changes.</summary>
public static class SqlServerSmrMode
{
    // Use the existing structural system bound, not the smaller UI root-page cap.
    internal const int MaxCollateralSystems = EstimateDragPlan.MaxPositions;

    /// <summary>
    /// Read-only preview. Does not change totals, formulas, signed acts or meta.rev.
    /// A subsequent save MUST re-evaluate the entire snapshot inside its own
    /// SERIALIZABLE transaction; the preview alone is never an authorization.
    /// </summary>
    public static SmrModeSwitchPlan PreviewSmrMode(string connectionString, long contractId,
        string targetMode)
    {
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        RequirePilot(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        VerifyActualDatabase(conn, connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx)
            ?? throw new InvalidOperationException("Отсутствует meta.rev.");
        var snapshot = ReadEvidence(conn, tx, contractId, rev).Snapshot;
        var plan = SmrModeSwitchPlanning.Build(snapshot, targetMode);
        tx.Commit();
        return plan;
    }

    public static SqlServerDatabase.SaveResult SetSmrMode(string connectionString, long contractId,
        string mode, string expectedRevision)
    {
        if (contractId <= 0 || mode is not ("sum" or "pos" or "percent" or "systems"))
            return SqlServerDatabase.SaveResult.Fail("Недопустимый документ или целевой режим СМР.", expectedRevision);
        RequirePilot(connectionString);
        using var conn = SqlServerDatabase.Open(connectionString);
        VerifyActualDatabase(conn, connectionString);
        using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
        var rev = SqlServerDatabase.LockRevision(conn, tx);
        if (rev is null)
            return SqlServerDatabase.SaveResult.Fail("Отсутствует meta.rev.", expectedRevision);
        if (!string.Equals(rev, expectedRevision, StringComparison.Ordinal))
            return SqlServerDatabase.SaveResult.Fail(
                "Данные изменены другим сотрудником. Сначала обнови смету.", rev);

        // No trust in a preview taken before another client's edits: repeat
        // every predicate under the SAME transaction used for the UPDATE.
        var evidence = ReadEvidence(conn, tx, contractId, rev);
        var snapshot = evidence.Snapshot;
        var plan = SmrModeSwitchPlanning.Build(snapshot, mode);
        if (!plan.Allowed)
            return SqlServerDatabase.SaveResult.Fail(plan.RefusalReason ?? "Смена режима запрещена.", rev);
        if (plan.IsNoOp)
        {
            tx.Commit();
            return new SqlServerDatabase.SaveResult(true, null, rev);
        }

        // SAFE is deliberately narrower than Python's destructive conversion.
        // Persist only the mode; smr_amount, work_price, work_sell, all formulas,
        // purchase prices, transport, PNR and act_lines stay byte-for-byte intact.
        var objectId = evidence.ObjectId;
        using (var update = new SqlCommand(
            "UPDATE dbo.contracts SET smr_mode=@mode WHERE id=@id AND smr_mode=@old", conn, tx))
        {
            update.Parameters.Add("@mode", SqlDbType.NVarChar, 8).Value = mode;
            update.Parameters.Add("@old", SqlDbType.NVarChar, 8).Value = snapshot.CurrentMode;
            update.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
            if (update.ExecuteNonQuery() != 1)
                throw new DBConcurrencyException("Режим документа изменился во время записи.");
        }
        // An operation marker lets a separate connection distinguish a committed
        // transaction from a lost acknowledgement. No automatic repeat of UPDATE.
        var operationId = Guid.NewGuid().ToString("N");
        Log(conn, tx, contractId, objectId,
            "SAFE metadata-only SMR: " + plan.CurrentMode + " → " + plan.TargetMode +
            "; work_price/work_sell/formulas/smr_amount untouched; rev=" + rev +
            "; op=" + operationId);
        try
        {
            var next = SqlServerTransactionFinalizer.BumpAndCommit(
                () => SqlServerDatabase.BumpPositionRevision(conn, tx), tx.Commit);
            return new SqlServerDatabase.SaveResult(true, null, next);
        }
        catch (Exception ex)
        {
            // Release any remaining locks before opening the independent
            // readback connection; commit may have succeeded or rolled back.
            try { tx.Dispose(); } catch { /* outcome still unknown */ }
            try { conn.Dispose(); } catch { /* outcome still unknown */ }
            return ReconcileAfterUnknownCommit(connectionString, contractId, rev, mode,
                operationId, ex);
        }
    }

    private static SqlServerDatabase.SaveResult ReconcileAfterUnknownCommit(
        string connectionString, long contractId, string previousRevision,
        string expectedMode, string operationId, Exception originalError)
    {
        try
        {
            using var conn = SqlServerDatabase.Open(connectionString);
            VerifyActualDatabase(conn, connectionString);
            using var tx = conn.BeginTransaction(IsolationLevel.Serializable);
            var now = SqlServerDatabase.LockRevision(conn, tx);
            string? mode;
            long auditCount;
            using (var read = new SqlCommand(
                "SELECT smr_mode, (SELECT COUNT_BIG(*) FROM dbo.change_log " +
                "WHERE contract_id=@id AND details LIKE @marker) " +
                "FROM dbo.contracts WHERE id=@id", conn, tx))
            {
                read.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
                read.Parameters.Add("@marker", SqlDbType.NVarChar, 64).Value =
                    "%op=" + operationId + "%";
                using var r = read.ExecuteReader();
                if (!r.Read())
                    return SqlServerDatabase.SaveResult.Fail(
                        "COMMIT неизвестен: договор отсутствует при проверке.", now ?? previousRevision);
                mode = r.IsDBNull(0) ? "sum" : r.GetString(0);
                auditCount = r.IsDBNull(1) ? 0 : SqlInteger.ReadInt64(r, 1);
            }
            tx.Commit();
            if (auditCount == 1 && mode == expectedMode && now is not null &&
                now != previousRevision)
                return new SqlServerDatabase.SaveResult(true, null, now);
            return SqlServerDatabase.SaveResult.Fail(
                "COMMIT не подтверждён reconciliation: режим=" + mode +
                ", записей журнала=" + auditCount +
                ". Автоповтор запрещён; обновите данные и проверьте журнал.",
                now ?? previousRevision);
        }
        catch (Exception readbackError)
        {
            return SqlServerDatabase.SaveResult.Fail(
                "Неизвестный результат COMMIT. Автоповтор запрещён. " +
                "Ошибка записи: " + originalError.Message +
                "; readback: " + readbackError.Message, previousRevision);
        }
    }

    private static void RequirePilot(string connectionString)
    {
        SqlServerWorkspace.RequirePilotDatabase(connectionString);
    }

    private static void VerifyActualDatabase(SqlConnection conn, string connectionString)
    {
        var requested = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        if (!string.Equals(conn.Database, requested, StringComparison.OrdinalIgnoreCase) ||
            !conn.Database.StartsWith("GmcSmetaPilot_", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Фактическая SQL-база не совпала с тестовой базой подключения.");
    }

    internal sealed record ModeEvidence(long ObjectId, SqlWriteValue RawMode, SqlWriteValue RawStored,
        SmrModeSwitchSnapshot Snapshot, decimal? CanonicalPositionSmr, string? NativeRootProof,
        string? NativeCollateralProof = null, string? NativeRootMaterialProof = null);

    // One command, three result sets. Retain the old separate floating-point
    // WorkSum SELECT and its exact NULL predicate; changing accumulation order
    // or replacing it with SQL SUM is not a harmless network optimization.
    // The scoped route additionally proves the canonical ordered decimal sum.
    internal static ModeEvidence ReadEvidence(SqlConnection conn, SqlTransaction tx, long contractId,
        string revision, CancellationToken token = default) =>
        ReadEvidenceCore(conn, tx, contractId, revision, token, proveCanonical: false).Evidence;

    // One provider command for the exact identity and all three evidence
    // result sets. Same SQL statements and locks, same transaction, no gap
    // between a separately dispatched identity read and the evidence read.
    internal static (SqlTotalsArticleOriginal Identity, ModeEvidence Evidence,bool ReusedOwner) ReadScopedEvidence(
        SqlConnection conn, SqlTransaction tx, long contractId, CancellationToken token, bool schema32Fixture = false,
        bool captureCollateral = false, SqlSmrModeOriginal? terminalRootSource = null,
        SqlSystemSmrTransferOriginal? snapshotTransferOwner=null)
    {
        SqlTotalsArticleOriginal.RequireReadTransaction(conn, tx, contractId, token);
        if (terminalRootSource is not null && (!schema32Fixture || !captureCollateral ||
            terminalRootSource.ContractId!=contractId || !terminalRootSource.CanReuseTerminalRoots(tx)))
            throw new SqlWriteDependencyException("Exact owned terminal SMR root calculation required.");
        // Only a transfer read in THIS active Snapshot may supply the shared
        // owner. Its source SHA, and the mode-specific terms/root/legacy sum
        // below, remain independent; do not borrow a write preimage.
        var knownOwner=schema32Fixture && !captureCollateral && terminalRootSource is null
            ? snapshotTransferOwner?.ModeOwnerIn(conn,tx,contractId) : null;
        var result = ReadEvidenceCore(conn, tx, contractId, null, token, proveCanonical: true, schema32Fixture: schema32Fixture,
            captureCollateral: captureCollateral, terminalRootSource: terminalRootSource,knownOwner:knownOwner);
        return (result.Identity ?? throw new InvalidDataException("Missing scoped SMR identity."), result.Evidence,knownOwner is not null);
    }

    // The ordered native root proof includes nullable out_of_kp, but not children
    // or true out-of-KP rows. Its sentinel and formula overflow bit are data:
    // keep the same ordered first @rootLimit native rows, never publish a prefix.
    private const string RootColumns = "p.work_price,p.work_sell," +
        "CASE WHEN DATALENGTH(p.formulas)>@formulaByteLimit THEN NULL ELSE p.formulas END," +
        "p.qty,p.id,p.system_id,p.out_of_kp," +
        "CONVERT(bit,CASE WHEN DATALENGTH(p.formulas)>@formulaByteLimit THEN 1 ELSE 0 END)";
    private const string RootOrder = "p.system_id,p.[order],p.id";
    internal static string RootEvidenceSql(IsolationLevel isolation, bool schema32Fixture, bool proveCanonical, bool captureCollateral)
    {
        var snapshot = isolation == IsolationLevel.Snapshot;
        var source = " FROM dbo.positions p" + (snapshot ? "" : " WITH (HOLDLOCK)") +
            " JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@id AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0";
        if (snapshot && schema32Fixture && proveCanonical && !captureCollateral)
        {
            // Ordered membership and the subsequent PK lookups share the caller's
            // transaction-level Snapshot. Sort only rank/id; read the LOB afterwards.
            return "DECLARE @smrRootKeys TABLE (seq bigint NOT NULL PRIMARY KEY CLUSTERED,id bigint NOT NULL);" +
                "INSERT INTO @smrRootKeys (seq,id) SELECT TOP (@rootLimit) ROW_NUMBER() OVER (ORDER BY " + RootOrder +
                "),p.id" + source + " ORDER BY " + RootOrder + ";" +
                "SELECT " + RootColumns + " FROM @smrRootKeys k INNER LOOP JOIN dbo.positions p ON p.id=k.id" +
                " ORDER BY k.seq OPTION (FORCE ORDER, MAXDOP 1);";
        }
        // Unchanged writer/terminal/legacy shape and HOLDLOCK scope.
        return (proveCanonical ? "SELECT TOP (@rootLimit) " + RootColumns : "SELECT p.work_price,p.work_sell,p.formulas") +
            (captureCollateral ? ",p.price" : "") + source + (proveCanonical ? " ORDER BY " + RootOrder + ";" : ";");
    }

    private static (SqlTotalsArticleOriginal? Identity, ModeEvidence Evidence) ReadEvidenceCore(
        SqlConnection conn, SqlTransaction tx, long contractId, string? revision,
        CancellationToken token, bool proveCanonical, bool schema32Fixture = false, bool captureCollateral = false,
        SqlSmrModeOriginal? terminalRootSource = null,SqlTotalsArticleOriginal? knownOwner=null)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(tx.Connection, conn) ||
            tx.IsolationLevel is not (IsolationLevel.Serializable or IsolationLevel.Snapshot or IsolationLevel.ReadCommitted))
            throw new InvalidOperationException("Active SMR evidence transaction required.");
        var snapshotRead = tx.IsolationLevel == IsolationLevel.Snapshot;
        var hold = snapshotRead ? "" : " WITH (HOLDLOCK)";
        var update = snapshotRead ? "" : " WITH (UPDLOCK,HOLDLOCK)";
        // Only a changed mode needs transaction-local native transport-note
        // evidence; ordinary preview and no-op retain the original shape.
        var identitySql = schema32Fixture ? SqlTotalsArticleOriginal.SmrOwnerSql(captureCollateral)
            : SqlTotalsArticleOriginal.ReadSql(false, includeTransportNote: captureCollateral);
        using var cmd = new SqlCommand(
            (proveCanonical && knownOwner is null ? identitySql + "\n" : "") +
            "SELECT c.smr_mode,c.locked,c.stage_of,c.smr_amount,c.object_id," +
            "CASE WHEN EXISTS(SELECT 1 FROM dbo.contracts d" + hold +
            " WHERE d.stage_of=@id AND d.stage_sum IS NOT NULL AND ISNULL(d.stage_rest,0)=0) THEN 1 ELSE 0 END," +
            "CASE WHEN EXISTS(SELECT 1 FROM dbo.acts a" + hold +
            " WHERE a.contract_id=@id AND (a.signed=1 OR EXISTS(SELECT 1 FROM dbo.act_lines al" + hold +
            " WHERE al.act_id=a.id))) THEN 1 ELSE 0 END," +
            "CASE WHEN c.base_contract_id IS NOT NULL OR EXISTS(SELECT 1 FROM dbo.contracts d" + hold +
            " WHERE d.base_contract_id=@id) THEN 1 ELSE 0 END " +
            (captureCollateral ? ",c.discount_percent,c.vat_rate " : "") +
            "FROM dbo.contracts c" + update + " JOIN dbo.objects o" + hold +
            " ON o.id=c.object_id WHERE c.id=@id AND ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0;" +
            RootEvidenceSql(tx.IsolationLevel, schema32Fixture, proveCanonical, captureCollateral) +
            "SELECT p.qty,p.work_price FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id " +
            "WHERE sy.contract_id=@id AND p.parent_id IS NULL AND p.out_of_kp=0;" +
            // Only a real write takes this additional contract-local witness.
            // Include systems without positions: their dormant sums must not
            // change when switching between positional and sum modes.
            (captureCollateral ? "SELECT TOP (@systemLimit) sy.id,sy.parent_id,sy.smr_amount,sy.stage_sys_src" +
                " FROM dbo.systems sy" + hold + " WHERE sy.contract_id=@id ORDER BY sy.id;" : ""), conn, tx);
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        if (proveCanonical)
        {
            cmd.Parameters.Add("@rootLimit", SqlDbType.Int).Value = SqlFeedSnapshot.MaxLargeRows + 1;
            cmd.Parameters.Add("@formulaByteLimit", SqlDbType.Int).Value = SqlWriteBinaryCodec.MaxTextLength * 2;
        }
        if (captureCollateral)
            cmd.Parameters.Add("@systemLimit", SqlDbType.Int).Value = MaxCollateralSystems + 1;
        using var cancellation = SqlReadCancellation.Register(cmd, token);
        using var r = (SqlDataReader)SqlReadCancellation.ExecuteReader(cmd, token);
        SqlTotalsArticleOriginal? identity = knownOwner;
        if (proveCanonical)
        {
            identity ??= SqlTotalsArticleOriginal.ReadCurrentResult(r, contractId, token, schema32Fixture,
                includeTransportNote: captureCollateral, stageGroup: schema32Fixture);
            if (terminalRootSource is not null && !terminalRootSource.Identity.SameIdentity(identity))
                throw new SqlWriteDependencyException("Terminal SMR root owner changed.");
            revision = identity.ProtocolEpoch.ToString("N");
            if(knownOwner is null)Next();
        }
        if (!r.Read()) throw new ArgumentException("Документ не найден.", nameof(contractId));
        var rawMode = SqlWriteValue.From(r.IsDBNull(0) ? null : r.GetString(0));
        var current = rawMode.Value as string ?? "sum";
        var locked = !r.IsDBNull(1) && SqlFlag.Read(r, 1);
        var stageChild = !r.IsDBNull(2);
        var rawStored = SqlWriteValue.From(r.IsDBNull(3) ? null : Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture));
        var stored = rawStored.Value is double storedDouble ? Convert.ToDecimal(storedDouble) : 0m;
        var objectId = SqlInteger.ReadInt64(r, 4);
        var stageMoney = SqlFlag.Read(r, 5);
        var acts = SqlFlag.Read(r, 6);
        var linkedDs = SqlFlag.Read(r, 7);
        var discount = captureCollateral && !r.IsDBNull(8) ? r.GetDouble(8) : (double?)null;
        var vatRate = captureCollateral && !r.IsDBNull(9) ? r.GetDouble(9) : (double?)null;
        if (r.Read()) throw new InvalidDataException("Ambiguous SMR document.");
        Next();
        var reprices = 0;
        var formulaRisks = 0;
        decimal canonicalWork = 0m;
        decimal? verifiedCanonicalWork = null;
        var budget = proveCanonical ? new SqlFeedProjectionBudget() : null;
        var rootCount = 0;
        var legacyRootCount = 0;
        // Reuse the bounded journal scalar encoder for exact root evidence.
        // No retained row collection, no second projection and no additional
        // SELECT during preview. Legacy still uses the original calculations.
        string? nativeRootProof = null;
        string? nativeRootMaterialProof = null;
        if (proveCanonical)
        {
            try
            {
                if (captureCollateral)
                    nativeRootMaterialProof = SqlWriteFingerprint.ComputeEvidence(material =>
                        nativeRootProof = SqlWriteFingerprint.ComputeEvidence(work => ReadRows(work, material)));
                else
                    nativeRootProof = SqlWriteFingerprint.ComputeEvidence(work => ReadRows(work));
                if (terminalRootSource is not null)
                {
                    var verified = ReuseExactRootCalculation(terminalRootSource.Evidence,nativeRootProof,nativeRootMaterialProof);
                    verifiedCanonicalWork = verified.Canonical;
                    reprices = verified.Reprices;
                    formulaRisks = verified.FormulaRisks;
                }
            }
            catch
            {
                CancelRejectedEvidence();
                throw;
            }
        }
        else
            ReadRows(null);

        void ReadRows(BinaryWriter? witness, BinaryWriter? material = null)
        {
            while (r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (proveCanonical && ++rootCount > SqlFeedSnapshot.MaxLargeRows)
                    throw new SqlWriteDependencyException("SMR switch exceeds bounded root evidence.");
                var rawPrice = r.IsDBNull(0) ? (double?)null : Convert.ToDouble(r.GetValue(0), CultureInfo.InvariantCulture);
                var rawSell = r.IsDBNull(1) ? (double?)null : Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture);
                var price = rawPrice ?? 0d;
                if (terminalRootSource is null && rawSell.HasValue && price != rawSell.Value)
                    reprices++;
                var formulas = proveCanonical ? ReadScopedRootFormula(r, budget!)
                    : r.IsDBNull(2) ? null : r.GetString(2);
                if (witness is not null)
                {
                    var rawQty = r.IsDBNull(3) ? (double?)null : Convert.ToDouble(r.GetValue(3), CultureInfo.InvariantCulture);
                    if (terminalRootSource is null)
                        canonicalWork += Money.FromDouble(rawQty ?? 0d) * Money.FromDouble(price);
                    bool? outsideKp = r.IsDBNull(6) ? null : SqlFlag.Read(r, 6);
                    if (outsideKp is false) legacyRootCount++;
                    var position = SqlInteger.ReadInt64(r, 4);
                    WriteNativeRootProof(witness, position, SqlInteger.ReadInt64(r, 5),
                        rawQty, rawPrice, rawSell, formulas, outsideKp);
                    // Same protected root stream; the material price affects
                    // net/VAT but is not an input to the SMR mode or its Undo.
                    if (material is not null)
                        WriteNativeRootMaterialProof(material, position, r.IsDBNull(8) ? null : r.GetDouble(8));
                }
                if (terminalRootSource is not null || string.IsNullOrWhiteSpace(formulas)) continue;
                try
                {
                    var node = JsonNode.Parse(formulas);
                    if (node is not JsonObject objectNode)
                        throw new FormatException("Формулы строки не являются JSON-объектом.");
                    if (objectNode.ContainsKey("work_price")) formulaRisks++;
                }
                catch (JsonException ex)
                {
                    throw new FormatException("Нельзя проверить формулы СМР перед сменой режима.", ex);
                }
            }
        }
        Next();
        double sum = 0;
        var legacyRows = 0;
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            // The floating calculation is deliberately unchanged, including
            // its SELECT. Scoped evidence already knows its exact row count.
            if (proveCanonical && ++legacyRows > legacyRootCount)
            {
                CancelRejectedEvidence();
                throw new SqlWriteDependencyException("SMR legacy sum row count differs from root evidence.");
            }
            var qty = r.IsDBNull(0) ? 0d : Convert.ToDouble(r.GetValue(0), CultureInfo.InvariantCulture);
            var work = r.IsDBNull(1) ? 0d : Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture);
            sum += qty * work;
        }
        if (proveCanonical && legacyRows != legacyRootCount)
            throw new SqlWriteDependencyException("SMR legacy sum row count differs from root evidence.");
        string? collateral = null;
        if (captureCollateral)
        {
            Next();
            try { collateral = ReadCollateralProof(r, discount, vatRate, token); }
            catch
            {
                CancelRejectedEvidence();
                throw;
            }
        }
        if (r.NextResult()) throw new InvalidDataException("Unexpected SMR evidence result.");
        token.ThrowIfCancellationRequested();
        var state = new SmrModeSwitchSnapshot(current,
            revision ?? throw new InvalidDataException("Missing SMR evidence revision marker."), locked, stageChild, stageMoney,
            acts, linkedDs, stored, Convert.ToDecimal(FinanceReader.PythonRound(sum)), reprices, formulaRisks);
        return (identity, new ModeEvidence(objectId, rawMode, rawStored, state,
            proveCanonical ? (verifiedCanonicalWork ?? Money.Round2(canonicalWork)) : null, nativeRootProof, collateral, nativeRootMaterialProof));

        void Next()
        {
            token.ThrowIfCancellationRequested();
            if (!r.NextResult()) throw new InvalidDataException("Incomplete SMR evidence.");
        }

        // Do not drain the remainder of an already rejected read-only batch
        // during SqlDataReader.Dispose. No output parameters are used.
        void CancelRejectedEvidence()
        {
            try { cmd.Cancel(); }
            catch (SqlException) { /* Preserve the original rejection. */ }
            catch (InvalidOperationException) { /* Command already completed. */ }
        }
    }

    // An identical ordered raw work/material digest proves the deterministic
    // canonical fold and JSON classification, not the legacy floating sum.
    // The terminal reader still bounds and hashes every SQL root; only after
    // that exact match can it reuse these already computed scalar results.
    internal sealed record RootCalculation(decimal Canonical, int Reprices, int FormulaRisks);
    internal static RootCalculation ReuseExactRootCalculation(ModeEvidence source,string? nativeRootProof,string? materialProof)
    {
        if (source.CanonicalPositionSmr is not decimal amount || source.NativeRootProof is null ||
            source.NativeRootMaterialProof is null || !StringComparer.Ordinal.Equals(source.NativeRootProof,nativeRootProof) ||
            !StringComparer.Ordinal.Equals(source.NativeRootMaterialProof,materialProof))
            throw new SqlWriteDependencyException("Terminal SMR native roots changed.");
        return new(amount,source.Snapshot.PricesThatWouldBeOverwritten,source.Snapshot.WorkPriceFormulasAtRisk);
    }

    // Transaction-local proof, not a displayed CAS dependency. Independent
    // earlier edits of dormant system amounts, discount or VAT remain admissible;
    // the mode switch and its audit must leave their exact native values alone.
    internal static string ReadCollateralProof(IDataReader reader, double? discount, double? vatRate, CancellationToken token) =>
        SqlWriteFingerprint.ComputeEvidence(witness =>
        {
            SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(discount));
            SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(vatRate));
            long previous = 0;
            var count = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (++count > MaxCollateralSystems)
                    throw new SqlWriteDependencyException("SMR switch exceeds bounded system evidence.");
                var id = SqlInteger.ReadInt64(reader, 0);
                if (id <= previous)
                    throw new SqlWriteDependencyException("Ambiguous SMR system membership.");
                previous = id;
                witness.Write(id);
                SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(reader.IsDBNull(1) ? null : (object)SqlInteger.ReadInt64(reader, 1)));
                SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(reader.IsDBNull(2) ? null : (object)reader.GetDouble(2)));
                SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(reader.IsDBNull(3) ? null : (object)SqlInteger.ReadInt64(reader, 3)));
            }
            token.ThrowIfCancellationRequested();
        });

    internal static string? ReadScopedRootFormula(IDataRecord reader, SqlFeedProjectionBudget budget)
    {
        if (SqlFlag.Read(reader, 7))
            throw new SqlWriteDependencyException("Scoped projection text budget exceeded.");
        budget.Charge(reader, 2);
        return reader.IsDBNull(2) ? null : reader.GetString(2);
    }

    internal static void WriteNativeRootProof(BinaryWriter witness, long position, long system,
        double? qty, double? price, double? sell, string? formulas, bool? outsideKp)
    {
        witness.Write(position);
        witness.Write(system);
        SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(qty));
        SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(price));
        SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(sell));
        SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(formulas));
        // The legacy floating sum excludes NULL out_of_kp, whereas the
        // canonical root predicate includes it. Preserve the native flag
        // even when a zero-valued root makes both sums unchanged.
        SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(outsideKp));
    }

    internal static void WriteNativeRootMaterialProof(BinaryWriter witness, long position, double? price)
    {
        witness.Write(position);
        SqlWriteBinaryCodec.Scalar(witness, SqlWriteValue.From(price));
    }

    private static void Log(SqlConnection conn, SqlTransaction tx, long contractId,
        long objectId, string details)
    {
        using var cmd = new SqlCommand(
            "INSERT INTO dbo.change_log (ts,[user],entity,entity_id,action,details,contract_id,object_id) " +
            "VALUES (@ts,@user,N'contract',@id,N'update',@details,@contract,@object)", conn, tx);
        cmd.Parameters.Add("@ts", SqlDbType.DateTime2).Value = DateTime.Now;
        cmd.Parameters.Add("@user", SqlDbType.NVarChar, 64).Value = Environment.UserName;
        cmd.Parameters.Add("@id", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@details", SqlDbType.NVarChar, -1).Value = details;
        cmd.Parameters.Add("@contract", SqlDbType.BigInt).Value = contractId;
        cmd.Parameters.Add("@object", SqlDbType.BigInt).Value = objectId;
        cmd.ExecuteNonQuery();
    }
}
