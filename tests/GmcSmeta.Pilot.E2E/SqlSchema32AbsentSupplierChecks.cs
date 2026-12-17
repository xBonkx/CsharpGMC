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
            var ids = new List<long>();
            long materialDoc = 0;
            using (var material = new SqlCommand("""
                SELECT c.id,p.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=sy.id
                WHERE c.name=N'S1 material clear KP' ORDER BY p.id;
                """, conn, tx))
            using (var materials = material.ExecuteReader())
            {
                while (materials.Read())
                {
                    var doc = SqlInteger.ReadInt64(materials, 0);
                    Check(materialDoc == 0 || materialDoc == doc, "Material clear fixture has multiple owners.");
                    materialDoc = doc;
                    ids.Add(SqlInteger.ReadInt64(materials, 1));
                }
            }
            Check(ids.Count == 3, "Missing material clear root/component fixture.");
            long lockedDoc = 0, lockedAbsent = 0;
            var lockedIds = new List<long>();
            using (var locked = new SqlCommand("""
                SELECT c.id,p.id,p.name FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=sy.id
                WHERE c.name=N'S1 locked material clear KP' ORDER BY p.id;
                """, conn, tx))
            using (var reader = locked.ExecuteReader())
            {
                while (reader.Read())
                {
                    lockedDoc = SqlInteger.ReadInt64(reader, 0);
                    var id = SqlInteger.ReadInt64(reader, 1);
                    if (reader.GetString(2) == "S1 locked absent material clear") lockedAbsent = id;
                    else lockedIds.Add(id);
                }
            }
            Check(lockedDoc > 0 && lockedIds.Count == 3 && lockedAbsent > 0,
                "Missing locked material supplier fixture.");
            long lockedLegalDoc = 0, lockedLegalRoot = 0, lockedLegalComponent = 0;
            using (var lockedLegal = new SqlCommand("""
                SELECT c.id,p.id,p.name FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=sy.id
                WHERE c.name=N'S1 locked procurement main' ORDER BY p.id;
                """, conn, tx))
            using (var reader = lockedLegal.ExecuteReader())
            {
                while (reader.Read())
                {
                    lockedLegalDoc = SqlInteger.ReadInt64(reader, 0);
                    var id = SqlInteger.ReadInt64(reader, 1);
                    if (reader.GetString(2) == "Locked procurement legal component") lockedLegalComponent = id;
                    else lockedLegalRoot = id;
                }
            }
            Check(lockedLegalDoc > 0 && lockedLegalRoot > 0 && lockedLegalComponent > 0,
                "Missing locked legal material supplier fixture.");
            return (Document: checked((int)document), Position: position,
                MaterialDocument: checked((int)materialDoc), MaterialIds: ids.ToArray(),
                LockedDocument: checked((int)lockedDoc), LockedIds: lockedIds.ToArray(), LockedAbsent: lockedAbsent,
                LockedLegalDocument: checked((int)lockedLegalDoc), LockedLegalRoot: lockedLegalRoot,
                LockedLegalComponent: lockedLegalComponent);
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();

        var stageRows = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            using var cmd = new SqlCommand("""
                SELECT c.id,c.name,p.id,p.parent_id FROM dbo.contracts c
                JOIN dbo.systems sy ON sy.contract_id=c.id JOIN dbo.positions p ON p.system_id=sy.id
                WHERE c.name IN (N'S1 stage supplier KP',N'S1 stage supplier KP copy',
                    N'S1 stage supplier legal main',N'S1 stage supplier legal copy',
                    N'S1 stage supplier invalid KP',N'S1 stage supplier wrong copy')
                ORDER BY c.id,p.id;
                """, conn, tx);
            using var reader = cmd.ExecuteReader();
            var rows = new List<(int Document, string Name, long Position, long? Parent)>();
            while (reader.Read())
                rows.Add((SqlInteger.ReadInt32(reader, 0), reader.GetString(1), SqlInteger.ReadInt64(reader, 2),
                    reader.IsDBNull(3) ? null : SqlInteger.ReadInt64(reader, 3)));
            return rows.ToArray();
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        (int Document, long Root, long Comp) Stage(string name)
        {
            var rows = stageRows.Where(r => r.Name == name).ToArray();
            var comps = rows.Where(r => r.Parent is not null).Select(r => r.Position).ToArray();
            return (rows.Select(r => r.Document).Distinct().Single(),
                rows.Single(r => r.Parent is null).Position,
                comps.Length == 0 ? 0 : comps.Single());
        }

        var materialBefore = MaterialSuppliers(fixture.MaterialDocument, fixture.MaterialIds);
        var materialChild = materialBefore.Single(o => o.NativeParentId is not null);
        var materialRoots = materialBefore.Where(o => o.NativeParentId is null).ToArray();
        Check(materialBefore.Length == 3 && materialRoots.Length == 2 &&
            materialRoots.Any(o => o.PositionId == materialChild.NativeParentId) &&
            materialBefore.All(o => Equals(o.Value.Value, choice.Id)), "Material supplier fixture lost exact ownership.");
        SqlProcurementFieldCommand ClearMaterials(SqlProcurementFieldOriginal[] originals, Guid owner, bool group)
        {
            var root = group ? originals.First(o => o.NativeParentId is null) : null;
            return SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce, originals, Guid.NewGuid(), owner, null,
                Guid.NewGuid(), root is null ? [] : new[] { ((string)root.Identity.Name.Value!, (string)root.Identity.Unit.Value!) });
        }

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

        // A supplier-keyed root group plus an explicit component share one
        // atomic clear; the component stays outside the root transition proof.
        var mixedTransition = SqlCostGroupOriginal.SupplierTransition.CreateMultiple(materialRoots,
            materialRoots.Select(o => o.PositionId).ToHashSet(), null);
        var mixedClear = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce, materialBefore,
            Guid.NewGuid(), session, null, Guid.NewGuid(), [], mixedTransition);
        var mixedAck = Save(mixedClear);
        Check(MaterialSuppliers(fixture.MaterialDocument, fixture.MaterialIds).All(o => o.Value.Value is null),
            "Mixed group/component clear did not clear every selected row.");
        Save(mixedClear.CreateInverse(session, mixedAck, Guid.NewGuid()));
        Check(materialBefore.All(o => o.SameEvidence(MaterialSuppliers(fixture.MaterialDocument, [o.PositionId]).Single())),
            "Mixed group/component clear inverse lost exact native evidence.");
        Refuse<SqlWriteDependencyException>(() => SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            materialBefore, Guid.NewGuid(), session, choice, Guid.NewGuid(), [], mixedTransition));
        Check(materialBefore.All(o => o.SameEvidence(MaterialSuppliers(fixture.MaterialDocument, [o.PositionId]).Single())),
            "Mixed group/component assignment changed native evidence.");
        Pass("s1_schema32_material_supplier_mixed_group_component_clear");

        // Signed/locked documents keep the legacy supplier-clear capability.
        // The owned route proves the exact native lock/locked_by/locked_at
        // lifecycle and never permits assignment on a locked document.
        var lockedBy = "S1 signer";
        var lockedAt = new DateTime(2026, 12, 16, 10, 0, 0);
        var lockedBefore = MaterialSuppliers(fixture.LockedDocument, fixture.LockedIds);
        Check(lockedBefore.Length == 3 && lockedBefore.All(o => o.DocumentLocked &&
            o.DocumentLockedBy == lockedBy && o.DocumentLockedAt == lockedAt),
            "Locked supplier original lost exact signature lifecycle evidence.");
        var lockedRoot = lockedBefore.First(o => o.NativeParentId is null);
        var lockedChild = lockedBefore.Single(o => o.NativeParentId is not null);
        var lockedRootClear = ClearMaterials([lockedRoot], session, false);
        var lockedRootAck = Save(lockedRootClear);
        var lockedRootAfter = MaterialSuppliers(fixture.LockedDocument, [lockedRoot.PositionId]).Single();
        Check(lockedRootAfter.Value.Value is null && lockedRootAfter.DocumentLocked &&
            lockedRootAfter.DocumentLockedBy == lockedBy && lockedRootAfter.DocumentLockedAt == lockedAt &&
            Equals(lockedRootAfter.Companion, lockedRoot.Companion),
            "Locked root clear lost NULL, source or signature lifecycle.");
        Save(lockedRootClear.CreateInverse(session, lockedRootAck, Guid.NewGuid()));
        Check(lockedRoot.SameEvidence(MaterialSuppliers(fixture.LockedDocument, [lockedRoot.PositionId]).Single()),
            "Locked root clear inverse lost exact native evidence.");
        var lockedChildClear = ClearMaterials([lockedChild], session, false);
        var lockedChildAck = Save(lockedChildClear);
        Check(MaterialSuppliers(fixture.LockedDocument, [lockedChild.PositionId]).Single().Value.Value is null,
            "Locked component clear did not preserve NULL.");
        Save(lockedChildClear.CreateInverse(session, lockedChildAck, Guid.NewGuid()));
        Check(lockedChild.SameEvidence(MaterialSuppliers(fixture.LockedDocument, [lockedChild.PositionId]).Single()),
            "Locked component clear inverse lost exact native evidence.");
        var lockedRoots = lockedBefore.Where(o => o.NativeParentId is null).ToArray();
        var lockedGroupClear = ClearMaterials(lockedRoots, session, true);
        var lockedGroupAck = Save(lockedGroupClear);
        Check(MaterialSuppliers(fixture.LockedDocument, lockedRoots.Select(o => o.PositionId).ToArray())
            .All(o => o.Value.Value is null && o.DocumentLocked),
            "Locked group clear did not preserve NULL or signature lifecycle.");
        Save(lockedGroupClear.CreateInverse(session, lockedGroupAck, Guid.NewGuid()));
        Check(lockedRoots.All(o => o.SameEvidence(MaterialSuppliers(fixture.LockedDocument, [o.PositionId]).Single())),
            "Locked group clear inverse lost exact native evidence.");
        var lockedTransition = SqlCostGroupOriginal.SupplierTransition.CreateMultiple(lockedRoots,
            lockedRoots.Select(o => o.PositionId).ToHashSet(), null);
        var lockedMixedClear = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce, lockedBefore,
            Guid.NewGuid(), session, null, Guid.NewGuid(), [], lockedTransition);
        var lockedMixedAck = Save(lockedMixedClear);
        Check(MaterialSuppliers(fixture.LockedDocument, fixture.LockedIds).All(o => o.Value.Value is null),
            "Locked mixed group/component clear did not clear every selected row.");
        Save(lockedMixedClear.CreateInverse(session, lockedMixedAck, Guid.NewGuid()));
        Check(lockedBefore.All(o => o.SameEvidence(MaterialSuppliers(fixture.LockedDocument, [o.PositionId]).Single())),
            "Locked mixed group/component clear inverse lost exact native evidence.");
        Refuse<SqlWriteDependencyException>(() => SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            [lockedRoot], Guid.NewGuid(), session, choice, Guid.NewGuid(), []));
        var lockedAbsent = SqlFeedSnapshot.RunOwnedSchema32Async(cs, nonce, (conn, tx, ct) =>
        {
            var captured = SqlProcurementFieldOriginal.ReadMaterialSupplierAbsence(conn, tx,
                fixture.LockedDocument, [fixture.LockedAbsent], ct);
            Check(captured.Count == 1 && captured[0].Locked && captured[0].LockedBy == lockedBy &&
                captured[0].LockedAt == lockedAt, "Locked absent supplier proof lost signature lifecycle.");
            SqlProcurementFieldOriginal.RequireUnchangedAbsentMaterialSupplier(conn, tx, fixture.LockedDocument,
                [], captured, ct);
            return captured[0];
        }, default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(lockedAbsent.Locked && lockedAbsent.LockedBy == lockedBy && lockedAbsent.LockedAt == lockedAt,
            "Locked absent no-op changed signature lifecycle.");
        var lockedLegalBefore = MaterialSuppliers(fixture.LockedLegalDocument,
            [fixture.LockedLegalRoot, fixture.LockedLegalComponent]);
        Check(lockedLegalBefore.Length == 2 && lockedLegalBefore.All(o => o.DocumentLocked &&
            o.DocumentLockedBy == lockedBy && o.DocumentLockedAt == lockedAt && o.LegalOwner is not null),
            "Locked legal supplier original lost exact signature or legal ownership.");
        var lockedLegalRootOriginal = lockedLegalBefore.Single(o => o.NativeParentId is null);
        var lockedLegalComponentOriginal = lockedLegalBefore.Single(o => o.NativeParentId is not null);
        var lockedLegalClear = ClearMaterials([lockedLegalComponentOriginal], session, false);
        var lockedLegalAck = Save(lockedLegalClear);
        Check(MaterialSuppliers(fixture.LockedLegalDocument, [fixture.LockedLegalComponent]).Single()
            .Value.Value is null, "Locked legal component clear did not preserve NULL.");
        Save(lockedLegalClear.CreateInverse(session, lockedLegalAck, Guid.NewGuid()));
        Check(lockedLegalComponentOriginal.SameEvidence(MaterialSuppliers(fixture.LockedLegalDocument,
            [fixture.LockedLegalComponent]).Single()), "Locked legal component inverse lost exact evidence.");
        var lockedLegalRootClear = ClearMaterials([lockedLegalRootOriginal], session, false);
        var lockedLegalRootAck = Save(lockedLegalRootClear);
        Check(MaterialSuppliers(fixture.LockedLegalDocument, [fixture.LockedLegalRoot]).Single()
            .Value.Value is null, "Locked legal root clear did not preserve NULL.");
        Save(lockedLegalRootClear.CreateInverse(session, lockedLegalRootAck, Guid.NewGuid()));
        Check(lockedLegalRootOriginal.SameEvidence(MaterialSuppliers(fixture.LockedLegalDocument,
            [fixture.LockedLegalRoot]).Single()), "Locked legal root inverse lost exact evidence.");
        Refuse<SqlWriteDependencyException>(() => SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            [lockedLegalRootOriginal], Guid.NewGuid(), session, choice, Guid.NewGuid(), []));
        var lockedLegalTransition = SqlCostGroupOriginal.SupplierTransition.CreateMultiple(
            [lockedLegalRootOriginal], new HashSet<long> { lockedLegalRootOriginal.PositionId }, null);
        var lockedLegalMixed = SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            [lockedLegalRootOriginal, lockedLegalComponentOriginal], Guid.NewGuid(), session, null, Guid.NewGuid(), [],
            lockedLegalTransition);
        var lockedLegalMixedAck = Save(lockedLegalMixed);
        Check(MaterialSuppliers(fixture.LockedLegalDocument,
                [fixture.LockedLegalRoot, fixture.LockedLegalComponent])
            .All(o => o.Value.Value is null && o.DocumentLocked && o.LegalOwner is not null),
            "Locked legal mixed group/component clear did not clear every selected row.");
        Save(lockedLegalMixed.CreateInverse(session, lockedLegalMixedAck, Guid.NewGuid()));
        Check(lockedLegalBefore.All(o => o.SameEvidence(MaterialSuppliers(fixture.LockedLegalDocument,
                [o.PositionId]).Single())),
            "Locked legal mixed group/component clear inverse lost exact evidence.");
        Pass("s1_schema32_material_supplier_locked_clear_lifecycle_and_no_assignment");

        // Linked/derived stage copies keep the legacy local supplier clear on
        // both sides of the genuine stage edge. A wrong system/source link stays
        // ineligible; no source or copy row is modified through another row.
        var kpFull = Stage("S1 stage supplier KP");
        var kpStage = Stage("S1 stage supplier KP copy");
        var legalMain = Stage("S1 stage supplier legal main");
        var legalStage = Stage("S1 stage supplier legal copy");
        var invalidKp = Stage("S1 stage supplier invalid KP");
        var wrongCopy = Stage("S1 stage supplier wrong copy");
        var kpFullOriginals = MaterialSuppliers(kpFull.Document, [kpFull.Root, kpFull.Comp]);
        Check(kpFullOriginals.Length == 2 && kpFullOriginals.All(o => Equals(o.Value.Value, choice.Id) &&
            !o.DocumentLocked && o.LegalOwner is null),
            "KP stage source supplier originals lost exact ownership.");
        var kpStageOriginals = MaterialSuppliers(kpStage.Document, [kpStage.Root, kpStage.Comp]);
        Check(kpStageOriginals.Length == 2 && kpStageOriginals.All(o => Equals(o.Value.Value, choice.Id) &&
            !o.DocumentLocked && o.LegalOwner is null),
            "KP derived stage supplier originals lost exact ownership.");
        var legalMainOriginals = MaterialSuppliers(legalMain.Document, [legalMain.Root, legalMain.Comp]);
        Check(legalMainOriginals.Length == 2 && legalMainOriginals.All(o => Equals(o.Value.Value, choice.Id) &&
            !o.DocumentLocked && o.LegalOwner is not null),
            "Legal stage source supplier originals lost legal ownership.");
        var legalStageOriginals = MaterialSuppliers(legalStage.Document, [legalStage.Root, legalStage.Comp]);
        Check(legalStageOriginals.Length == 2 && legalStageOriginals.All(o => Equals(o.Value.Value, choice.Id) &&
            o.LegalOwner is null && o.DocumentLocked && o.DocumentLockedBy == "S1 signer" &&
            o.DocumentLockedAt == new DateTime(2026, 12, 16, 10, 0, 0)),
            "Locked legal stage copy supplier originals lost signature lifecycle.");
        Check(MaterialSuppliers(invalidKp.Document, [invalidKp.Root]).Length == 0 &&
            MaterialSuppliers(wrongCopy.Document, [wrongCopy.Root]).Length == 0,
            "Wrong stage system/source link admitted a material supplier original.");
        var kpFullRoot = kpFullOriginals.Single(o => o.NativeParentId is null);
        var kpFullComp = kpFullOriginals.Single(o => o.NativeParentId is not null);
        var kpStageRoot = kpStageOriginals.Single(o => o.NativeParentId is null);
        var kpStageComp = kpStageOriginals.Single(o => o.NativeParentId is not null);
        var kpStageClear = ClearMaterials([kpStageRoot], session, false);
        var kpStageAck = Save(kpStageClear);
        Check(MaterialSuppliers(kpStage.Document, [kpStageRoot.PositionId]).Single().Value.Value is null &&
            MaterialSuppliers(kpFull.Document, [kpFullRoot.PositionId]).Single().SameEvidence(kpFullRoot),
            "Derived KP stage supplier clear changed the source row or did not clear.");
        Save(kpStageClear.CreateInverse(session, kpStageAck, Guid.NewGuid()));
        Check(kpStageRoot.SameEvidence(MaterialSuppliers(kpStage.Document, [kpStageRoot.PositionId]).Single()),
            "Derived KP stage supplier clear inverse lost exact evidence.");
        var kpSourceClear = ClearMaterials([kpFullComp], session, false);
        var kpSourceAck = Save(kpSourceClear);
        Check(MaterialSuppliers(kpFull.Document, [kpFullComp.PositionId]).Single().Value.Value is null &&
            MaterialSuppliers(kpStage.Document, [kpStageComp.PositionId]).Single().SameEvidence(kpStageComp),
            "KP stage source supplier clear changed the copy row or did not clear.");
        Save(kpSourceClear.CreateInverse(session, kpSourceAck, Guid.NewGuid()));
        Check(kpFullComp.SameEvidence(MaterialSuppliers(kpFull.Document, [kpFullComp.PositionId]).Single()),
            "KP stage source supplier clear inverse lost exact evidence.");
        var legalStageRoot = legalStageOriginals.Single(o => o.NativeParentId is null);
        var legalStageComp = legalStageOriginals.Single(o => o.NativeParentId is not null);
        var legalMainRoot = legalMainOriginals.Single(o => o.NativeParentId is null);
        var legalStageClear = ClearMaterials([legalStageRoot], session, false);
        var legalStageAck = Save(legalStageClear);
        var legalStageAfter = MaterialSuppliers(legalStage.Document, [legalStageRoot.PositionId]).Single();
        Check(legalStageAfter.Value.Value is null && legalStageAfter.DocumentLocked &&
            legalStageAfter.DocumentLockedBy == "S1 signer" &&
            MaterialSuppliers(legalMain.Document, [legalMainRoot.PositionId]).Single().SameEvidence(legalMainRoot),
            "Locked legal stage copy supplier clear lost NULL, signature or source row.");
        Save(legalStageClear.CreateInverse(session, legalStageAck, Guid.NewGuid()));
        Check(legalStageRoot.SameEvidence(MaterialSuppliers(legalStage.Document, [legalStageRoot.PositionId]).Single()),
            "Locked legal stage copy supplier clear inverse lost exact evidence.");
        Refuse<SqlWriteDependencyException>(() => SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            [legalStageRoot], Guid.NewGuid(), session, choice, Guid.NewGuid(), []));
        var legalStageCompClear = ClearMaterials([legalStageComp], session, false);
        var legalStageCompAck = Save(legalStageCompClear);
        Check(MaterialSuppliers(legalStage.Document, [legalStageComp.PositionId]).Single().Value.Value is null,
            "Locked legal stage copy component supplier clear did not clear.");
        Save(legalStageCompClear.CreateInverse(session, legalStageCompAck, Guid.NewGuid()));
        Check(legalStageComp.SameEvidence(MaterialSuppliers(legalStage.Document, [legalStageComp.PositionId]).Single()),
            "Locked legal stage copy component supplier clear inverse lost exact evidence.");
        var legalMainRootClear = ClearMaterials([legalMainRoot], session, false);
        var legalMainRootAck = Save(legalMainRootClear);
        Check(MaterialSuppliers(legalMain.Document, [legalMainRoot.PositionId]).Single().Value.Value is null &&
            MaterialSuppliers(legalStage.Document, [legalStageRoot.PositionId]).Single().SameEvidence(legalStageRoot),
            "Legal stage source supplier clear changed the copy row or did not clear.");
        Save(legalMainRootClear.CreateInverse(session, legalMainRootAck, Guid.NewGuid()));
        Check(legalMainRoot.SameEvidence(MaterialSuppliers(legalMain.Document, [legalMainRoot.PositionId]).Single()),
            "Legal stage source supplier clear inverse lost exact evidence.");
        Pass("s1_schema32_material_supplier_stage_copy_clear_and_invalid_link_refusal");

        return outcomes.ToArray();
    }
}
