using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Owned schema32 absence/no-op supplier clear checks. Synthetic
/// fixture only; never opens a legacy or production database.</summary>
internal static class SqlSchema32AbsentSupplierChecks
{
    internal static string[] Run(string cs, string nonce, Guid session, Guid peer)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs, nonce);
        var outcomes = new List<string>();
        void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        void Refuse<T>(Action action) where T : Exception
        {
            try { action(); } catch (T) { return; }
            throw new Exception("Ineligible operation accepted.");
        }
        using (var conn = SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs, nonce))
        using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn, tx, nonce);
            SqlWriteScopeLocks.Acquire(conn, tx, new([new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Exclusive)]));
            using var enable = new SqlCommand("""
                UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE protocol_version=2 AND enabled=0
                AND kind IN (N'fixture32_procurement_fields',N'fixture32_totals_articles');
                """, conn, tx);
            enable.ExecuteNonQuery();
            tx.Commit();
        }
        var choice = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            using var cmd = new SqlCommand("SELECT id FROM dbo.suppliers WHERE name=N'S1 fixture supplier'", conn, tx);
            return SqlSupplierChoice.Capture(conn, tx, Convert.ToInt64(cmd.ExecuteScalar()));
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlProcurementFieldOriginal[] MaterialSuppliers(long document, long[] ids) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
                SqlProcurementFeedProjection.CaptureEligibleOwned(conn, tx, document, ids, ct,
                    new SqlFeedProjectionBudget(), SqlPositionFeedFields.Supplier, materialSupplier: true).ToArray(),
                default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlWriteExecutionResult Save(SqlProcurementFieldCommand command)
        {
            var result = SqlWriteExecutor.Execute(cs, command.Intent, command);
            Check(SqlWriteReceipt.IsConfirmed(command.Intent.ClientSessionId, command.Intent, result),
                "Material supplier command failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        var fixture = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            long document, position;
            using (var absent = new SqlCommand("""
                SELECT c.id,p.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=sy.id
                WHERE c.name=N'S1 absent material supplier KP' AND p.name=N'S1 absent material clear';
                """, conn, tx))
            using (var reader = absent.ExecuteReader())
            {
                Check(reader.Read(), "Missing absent material supplier fixture.");
                document = SqlInteger.ReadInt64(reader, 0);
                position = SqlInteger.ReadInt64(reader, 1);
                Check(!reader.Read(), "Ambiguous absent material supplier fixture.");
            }
            using var material = new SqlCommand("""
                SELECT c.id,p.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=sy.id
                WHERE c.name=N'S1 material clear KP' ORDER BY p.id;
                """, conn, tx);
            using var materials = material.ExecuteReader();
            var ids = new List<long>();
            long materialDoc = 0;
            while (materials.Read())
            {
                var doc = SqlInteger.ReadInt64(materials, 0);
                Check(materialDoc == 0 || materialDoc == doc, "Material clear fixture has multiple owners.");
                materialDoc = doc;
                ids.Add(SqlInteger.ReadInt64(materials, 1));
            }
            Check(ids.Count == 3, "Missing material clear root/component fixture.");
            return (Document: checked((int)document), Position: position,
                MaterialDocument: checked((int)materialDoc), MaterialIds: ids.ToArray());
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();

        var materialBefore = MaterialSuppliers(fixture.MaterialDocument, fixture.MaterialIds);
        var materialChild = materialBefore.Single(o => o.NativeParentId is not null);
        var materialRoots = materialBefore.Where(o => o.NativeParentId is null).ToArray();
        Check(materialBefore.Length == 3 && materialRoots.Length == 2 &&
            materialRoots.Any(o => o.PositionId == materialChild.NativeParentId) &&
            materialBefore.All(o => Equals(o.Value.Value, choice.Id)), "Material supplier fixture lost exact ownership.");
        SqlProcurementFieldCommand ClearMaterials(SqlProcurementFieldOriginal[] originals, Guid owner, bool group) =>
            SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce, originals, Guid.NewGuid(), owner, null,
                Guid.NewGuid(), group ? new[] { ("S1 clear material", "шт") } : []);

        long Counter(SqlConnection conn, SqlTransaction tx, string sql)
        {
            using var cmd = new SqlCommand(sql, conn, tx);
            return Convert.ToInt64(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        string Revision(SqlConnection conn, SqlTransaction tx)
        {
            using var cmd = new SqlCommand("SELECT [value] FROM dbo.meta WHERE [key]=N'rev'", conn, tx);
            return Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
        }
        var stateBefore = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
            (Rev: Revision(conn, tx),
             Journal: Counter(conn, tx, "SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations"),
             ChangeLog: Counter(conn, tx, "SELECT COUNT_BIG(*) FROM dbo.change_log"),
             Procurement: Counter(conn, tx, $"SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id={fixture.Position}")),
            default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var absentProof = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            Check(SqlFeedSnapshot.IsSchema32ProjectionAdmitted(conn, tx, SqlPositionFeedFields.Supplier, ct),
                "Absent supplier projection is not admitted.");
            var captured = SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(conn, tx,
                fixture.Document, [fixture.Position], ct);
            Check(captured.Count == 1, $"Absence projection count={captured.Count} doc={fixture.Document} pos={fixture.Position}.");
            Check(captured[0].ProtocolEpoch != Guid.Empty &&
                captured[0].ContractId == fixture.Document && captured[0].PositionId == fixture.Position &&
                captured[0].ParentId is null && captured[0].Name == "S1 absent material clear" && captured[0].Unit == "шт",
                $"Absence identity epoch={captured[0].ProtocolEpoch} contract={captured[0].ContractId} position={captured[0].PositionId} parent={captured[0].ParentId} name=[{captured[0].Name}] unit=[{captured[0].Unit}].");
            Check(SqlProcurementFeedProjection.CaptureEligibleOwned(conn, tx, fixture.Document,
                [fixture.Position], ct, new SqlFeedProjectionBudget(), SqlPositionFeedFields.Supplier,
                materialSupplier: true).Count == 0,
                "Absent position unexpectedly has a procurement supplier original.");
            SqlProcurementFieldOriginal.RequireUnchangedAbsentMaterialSupplier(conn, tx, fixture.Document,
                [], captured, ct);
            return captured[0];
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var stateAfter = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
            (Rev: Revision(conn, tx),
             Journal: Counter(conn, tx, "SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations"),
             ChangeLog: Counter(conn, tx, "SELECT COUNT_BIG(*) FROM dbo.change_log"),
             Procurement: Counter(conn, tx, $"SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id={fixture.Position}")),
            default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(stateAfter == stateBefore && stateAfter.Procurement == 0,
            "No-op absent supplier clear changed SQL, journal, change log or meta.rev.");
        // A row that exists (even without supplier) is not admitted as absent.
        Refuse<SqlWriteDependencyException>(() => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            SqlProcurementFieldOriginal.RequireUnchangedAbsentMaterialSupplier(conn, tx, fixture.MaterialDocument,
                [], [absentProof with { ContractId = fixture.MaterialDocument, PositionId = materialRoots[0].PositionId }], ct);
            return true;
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult());
        var stateAfterRefusal = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
            (Rev: Revision(conn, tx),
             Journal: Counter(conn, tx, "SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations"),
             ChangeLog: Counter(conn, tx, "SELECT COUNT_BIG(*) FROM dbo.change_log"),
             Procurement: Counter(conn, tx, $"SELECT COUNT_BIG(*) FROM dbo.procurement WHERE position_id={fixture.Position}")),
            default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(stateAfterRefusal == stateBefore, "Absence refusal wrote SQL state.");
        // Existing NULL procurement row: stale clear proof rejects a peer assignment.
        var nullRootTarget = MaterialSuppliers(fixture.MaterialDocument, [materialRoots[0].PositionId]).Single();
        var nullRootClear = ClearMaterials([nullRootTarget], session, false);
        var nullRootClearAck = Save(nullRootClear);
        var nullRoot = MaterialSuppliers(fixture.MaterialDocument, [materialRoots[0].PositionId]).Single();
        Check(nullRoot.Value.Value is null, "Expected NULL supplier root fixture.");
        SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            SqlProcurementFieldOriginal.RequireUnchangedAbsentMaterialSupplier(conn, tx,
                fixture.MaterialDocument, [nullRoot], [], ct);
            return true;
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var peerNullAssign = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce, [nullRoot],
            Guid.NewGuid(), peer, choice, Guid.NewGuid(), []);
        var peerNullAssignAck = Save(peerNullAssign);
        var peerAssigned = MaterialSuppliers(fixture.MaterialDocument, [materialRoots[0].PositionId]).Single();
        Check(Equals(peerAssigned.Value.Value, choice.Id), "Peer assignment did not set the supplier.");
        Refuse<SqlWriteDependencyException>(() => SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            SqlProcurementFieldOriginal.RequireUnchangedAbsentMaterialSupplier(conn, tx,
                fixture.MaterialDocument, [nullRoot], [], ct);
            return true;
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult());
        Check(MaterialSuppliers(fixture.MaterialDocument, [materialRoots[0].PositionId]).Single().SameEvidence(peerAssigned),
            "Rejected stale NULL clear changed the peer supplier.");
        Save(peerNullAssign.CreateInverse(peer, peerNullAssignAck, Guid.NewGuid()));
        Save(nullRootClear.CreateInverse(session, nullRootClearAck, Guid.NewGuid()));
        Check(MaterialSuppliers(fixture.MaterialDocument, [materialRoots[0].PositionId]).Single().SameEvidence(nullRootTarget),
            "Concurrent-supplier check did not restore the original root.");
        Pass("s1_schema32_material_supplier_absent_clear_noop_and_peer_protection");
        return outcomes.ToArray();
    }
}
