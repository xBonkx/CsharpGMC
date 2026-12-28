using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementWriteIntegrityTests
{
    private static string Source(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", name));
    }

    [Fact]
    public void DuplicateTargetsFailBeforeConnecting()
    {
        const string pilot = "Server=invalid;Database=GmcSmetaPilot_ProcValidation;Integrated Security=true;Connect Timeout=1";
        var saved = SqlServerProcurement.SetProc(pilot, 1, new long[] { 9, 9 }, "Не создавать поставщика",
            null, null, null, null, null, null, null, null, "rev");
        Assert.False(saved.Saved);
        Assert.Equal("rev", saved.Revision);
    }

    [Fact]
    public void DuplicateStoredProcurementCannotBeSilentlyUpdated()
    {
        var source = Source("SqlServerProcurement.cs");
        Assert.Contains("if (targets.ContainsKey(id))", source);
        Assert.Contains("несколько записей закупки. Требуется сверка.", source);
        Assert.Contains("pending.Add(create);", source);
        Assert.Contains("Any(count => count != 1)", source);
    }

    [Fact]
    public void BulkTargetsAndOldValuesAreReadBeforeAnyWriteInBoundedChunks()
    {
        var source = Source("SqlServerProcurement.cs");
        var start = source.IndexOf("public static SqlServerDatabase.SaveResult SetProc(", StringComparison.Ordinal);
        var end = source.IndexOf("public static SqlServerDatabase.SaveResult AddMovement(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var method = source[start..end];
        var locked = method.IndexOf("LockRevision(conn, tx)", StringComparison.Ordinal);
        var batch = method.IndexOf("positionIds.Chunk(512)", StringComparison.Ordinal);
        var exact = method.IndexOf("positionIds.Any(id => !targets.ContainsKey(id))", StringComparison.Ordinal);
        var supplier = method.IndexOf("INSERT dbo.suppliers", StringComparison.Ordinal);
        var write = method.IndexOf("UPDATE dbo.procurement", StringComparison.Ordinal);
        Assert.True(locked >= 0 && batch > locked && exact > batch && supplier > exact && write > supplier);
        Assert.Contains("LEFT JOIN dbo.procurement pr WITH (UPDLOCK,HOLDLOCK)", method);
        Assert.Contains("ISNULL(o.archived,0)=0 AND ISNULL(c.stage_rest,0)=0", method);
        Assert.Contains("targets[positionId].Existing", method);
        Assert.Contains("targets[positionId].Name", method);
        Assert.DoesNotContain("PositionName(conn, tx, positionId)", method);
        Assert.DoesNotContain("WHERE position_id=@id", method);
        Assert.Contains("tx.Commit();", method);
    }

    [Fact]
    public void ProcurementWritesAndAuditAreBatchedInsideOneTransaction()
    {
        var source = Source("SqlServerProcurement.cs");
        var start = source.IndexOf("public static SqlServerDatabase.SaveResult SetProc(", StringComparison.Ordinal);
        var end = source.IndexOf("public static SqlServerDatabase.SaveResult AddMovement(", start, StringComparison.Ordinal);
        var method = source[start..end];
        Assert.Contains("SqlDmlCount.ExecuteBatch(conn, tx, pending)", method);
        Assert.Contains("pending.Add(update);", method);
        Assert.Contains("pending.Add(create);", method);
        Assert.Contains("pending.Add(log);", method);
        Assert.Contains("if (pending.Count >= 128) FlushWrites();", method);
        Assert.Contains("Any(count => count != 1)", method);
        Assert.True(method.LastIndexOf("FlushWrites();", StringComparison.Ordinal) <
            method.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal));
        Assert.DoesNotContain("update.ExecuteNonQuery()", method);
        Assert.DoesNotContain("log.ExecuteNonQuery()", method);
    }

    [Fact]
    public void MovementWritersCompareOriginalDocumentAndCaptureReceiptBeforeCommit()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        var markers = new[]
        {
            "public static SqlServerDatabase.SaveResult AddMovements(",
            "public static SqlServerDatabase.SaveResult EditMovement(",
            "public static (long ShipmentId, SqlServerDatabase.SaveResult Receipt) IssueViaListBatch("
        };
        for (var i = 0; i < markers.Length; i++)
        {
            var start = source.IndexOf(markers[i], StringComparison.Ordinal);
            Assert.True(start >= 0);
            var end = i + 1 < markers.Length
                ? source.IndexOf(markers[i + 1], start, StringComparison.Ordinal) : source.Length;
            Assert.True(end > start);
            var method = source[start..end];
            var locked = method.IndexOf("LockRevision(conn, tx)", StringComparison.Ordinal);
            var compare = method.IndexOf("RequireDocumentBaseline(conn, tx", StringComparison.Ordinal);
            var bump = method.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
            var receipt = method.IndexOf("DocumentWriteReceipt(conn, tx", StringComparison.Ordinal);
            var commit = method.IndexOf("tx.Commit();", StringComparison.Ordinal);
            Assert.True(locked >= 0 && compare > locked && bump > compare && receipt > bump && commit > receipt);
        }
        var delete = Source("SqlServerProcurement.cs");
        var deletion = delete[delete.IndexOf("public static SqlServerDatabase.SaveResult DeleteMovement(", StringComparison.Ordinal)..];
        Assert.Contains("RequireDocumentBaseline(conn, tx", deletion);
        Assert.Contains("AND shipment_id IS NULL", deletion);
        Assert.True(deletion.IndexOf("DocumentWriteReceipt(conn, tx", StringComparison.Ordinal) <
            deletion.IndexOf("tx.Commit();", StringComparison.Ordinal));
    }

    [Fact]
    public void IndependentMovementAddUsesTheSameStagedProofAfterTheRevisionAndReceipt()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        var add = source.IndexOf("public static SqlServerDatabase.SaveResult AddMovements(", StringComparison.Ordinal);
        var body = source.IndexOf("private static string? ApplyIndependentMovementBatch(", add, StringComparison.Ordinal);
        Assert.True(add >= 0 && body > add);
        var wrapper = source[add..body];
        var apply = wrapper.IndexOf("ApplyIndependentMovementBatch(conn, tx", StringComparison.Ordinal);
        var revision = wrapper.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var receipt = wrapper.IndexOf("DocumentWriteReceipt(conn, tx", StringComparison.Ordinal);
        var terminal = wrapper.IndexOf("VerifyIndependentMovementBatch(conn, tx", StringComparison.Ordinal);
        var commit = wrapper.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(apply >= 0 && revision > apply && receipt > revision && terminal > receipt && commit > terminal);
        Assert.True(wrapper.IndexOf("return receipt;", StringComparison.Ordinal) > commit);
        Assert.Single(wrapper.Split("ChangeLog.CurrentUser", StringSplitOptions.None).Skip(1));
        Assert.Contains("ApplyIndependentMovementBatch(conn, tx, contractId, rows, kind, when, doc, note, user)", wrapper);
        Assert.Contains("VerifyIndependentMovementBatch(conn, tx, contractId, count, kind, when, doc, note, user, created)", wrapper);
        var delta = wrapper.IndexOf("MatchesIndependentMovementAppend(documentBefore.Snapshot.Rows", StringComparison.Ordinal);
        Assert.True(delta > terminal && commit > delta);
        Assert.Contains("after.Snapshot.Rows(\"movements\"), created!", wrapper);

        var verifierStart = source.IndexOf("private static void VerifyIndependentMovementBatch(", body, StringComparison.Ordinal);
        var verifierEnd = source.IndexOf("// Same exact contract/lock/archive/work-name guards", body, StringComparison.Ordinal);
        Assert.True(verifierStart > body && verifierEnd > verifierStart);
        var applyBody = source[body..verifierStart];
        var verifier = source[verifierStart..verifierEnd];
        Assert.Contains("INTO #gmc_independent_movements", applyBody);
        Assert.DoesNotContain("DROP TABLE #gmc_independent_movements", applyBody);
        Assert.Contains("LEFT JOIN dbo.movements m ON m.id=e.id", verifier);
        Assert.Contains("THROW 51007,'Independent movement batch readback mismatch'", verifier);
        Assert.Contains("DROP TABLE #gmc_independent_movements", verifier);
        Assert.Contains("IF @returnIds=1 SELECT id FROM #gmc_independent_movements ORDER BY id", verifier);
        Assert.Single(verifier.Split("verify.ExecuteReader()", StringSplitOptions.None).Skip(1));
        Assert.Single(verifier.Split("verify.ExecuteNonQuery()", StringSplitOptions.None).Skip(1));
    }

    [Theory]
    [InlineData("missing-audit", "a.id IS NULL OR l.id IS NULL")]
    [InlineData("different-timestamp", "CONVERT(varbinary(32),l.ts)")]
    [InlineData("wrong-position-or-owner", "l.entity_id,l.contract_id,l.object_id")]
    [InlineData("changed-audit-text", "SELECT a.ts_bytes,e.position_id,@contract,a.object_id")]
    [InlineData("trailing-audit-space", "CONVERT(varbinary(max),l.details),DATALENGTH(l.details)")]
    [InlineData("changed-movement-creation", "CONVERT(varbinary(32),m.created_at)")]
    public void OrdinaryMovementCreationProvesItsAuditAndNativeTimestampBeforeCommit(string fault, string evidence)
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        int begin = source.IndexOf("public static SqlServerDatabase.SaveResult AddMovements(", StringComparison.Ordinal);
        int receipt = source.IndexOf("DocumentWriteReceipt(", begin, StringComparison.Ordinal);
        int terminal = source.IndexOf("VerifyIndependentMovementBatch(", receipt, StringComparison.Ordinal);
        int commit = source.IndexOf("tx.Commit()", terminal, StringComparison.Ordinal);
        int definition = source.IndexOf("private static void VerifyIndependentMovementBatch(", commit, StringComparison.Ordinal);
        int end = source.IndexOf("// Same exact contract/lock/archive/work-name guards", definition, StringComparison.Ordinal);
        Assert.True(begin >= 0 && receipt > begin && terminal > receipt && commit > terminal && definition > commit && end > definition);
        var apply = source[commit..definition];
        var verify = source[definition..end];
        Assert.Contains("OUTPUT INSERTED.id,@position,CONVERT(varbinary(32),INSERTED.ts),INSERTED.object_id", apply);
        Assert.Contains("CONVERT(varbinary(max),@details),DATALENGTH(@details)", apply);
        Assert.True(apply.IndexOf("pending.Add(insert)", StringComparison.Ordinal) < apply.IndexOf("pending.Add(log)", StringComparison.Ordinal));
        Assert.Contains("COUNT_BIG(*) FROM #gmc_independent_movement_audit", verify);
        Assert.Contains("LEFT JOIN dbo.change_log l ON l.id=a.id", verify);
        Assert.True(verify.Contains(evidence, StringComparison.Ordinal), fault);
        Assert.Contains("DROP TABLE #gmc_independent_movement_audit", verify);
        Assert.Single(verify.Split("verify.ExecuteNonQuery()", StringSplitOptions.None).Skip(1));
    }

    [Fact]
    public void MovementBatchReadsAllTargetsBeforeBoundedOrderedWrites()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        var add = source.IndexOf("public static SqlServerDatabase.SaveResult AddMovements(", StringComparison.Ordinal);
        var helper = source.IndexOf("private static Dictionary<long, MovementTarget>? ReadMovementTargets(", StringComparison.Ordinal);
        Assert.True(add >= 0 && helper > add);
        var method = source[add..helper];
        Assert.Contains("ReadMovementTargets(conn, tx, contractId, rows, requireIssueHierarchy: false)", method);
        Assert.Contains("SqlDmlCount.ExecuteBatch(conn, tx, pending)", method);
        Assert.Contains("if (pending.Count >= 128) FlushWrites();", method);
        Assert.Contains("Any(count => count != 1)", method);
        Assert.True(method.IndexOf("ReadMovementTargets(conn, tx", StringComparison.Ordinal) <
            method.IndexOf("pending.Add(insert)", StringComparison.Ordinal));
        Assert.True(method.IndexOf("ApplyIndependentMovementBatch(conn, tx", StringComparison.Ordinal) <
            method.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal));
        Assert.True(method.LastIndexOf("FlushWrites();", StringComparison.Ordinal) <
            method.IndexOf("Independent movement batch readback mismatch", StringComparison.Ordinal));
        Assert.Contains("OUTPUT INSERTED.id,@position,@qty,@system,@object,@name_bytes,@parent,@stage_src,@out_of_kp,@position_qty_bytes", method);
        Assert.Contains("INTO #gmc_independent_movements(id,position_id,qty,system_id,object_id,name_bytes,parent_id,stage_src,out_of_kp,position_qty_bytes,created_bytes)", method);
        Assert.Contains("p.system_id<>e.system_id OR c.object_id<>e.object_id", method);
        Assert.Contains("DATALENGTH(p.name)<>DATALENGTH(e.name_bytes)", method);
        Assert.Contains("CONVERT(varbinary(max),p.name)<>e.name_bytes", method);
        Assert.Contains("Value = target.NameBytes", method);
        Assert.Contains("p.id,p.name,p.system_id,c.object_id,CONVERT(varbinary(max),p.name)", source);
        Assert.Contains("COUNT_BIG(*) FROM #gmc_independent_movements", method);
        Assert.Contains("LEFT JOIN dbo.movements m ON m.id=e.id", method);
        Assert.Contains("EXCEPT", method);
        Assert.Contains("DATALENGTH(m.note)", method);
        Assert.Contains("m.shipment_id IS NOT NULL", method);
        Assert.Contains("rows.Chunk(256)", source);
        Assert.Contains("chunk.Any(row => !names.ContainsKey(row.PositionId))", source);
        Assert.Contains("EstimateStatistics.IsWorkName(name) || !names.TryAdd(id, new MovementTarget(name,", source);
        Assert.Contains("SqlInteger.ReadInt64(reader, 2), SqlInteger.ReadInt64(reader, 3), reader.GetFieldValue<byte[]>(4)", source);
        Assert.Contains("ReadMovementTargets(conn, tx, contractId, rows, requireIssueHierarchy: true)", source);
        Assert.Contains("parent.id IS NOT NULL AND parent.parent_id IS NULL", source);
    }

    [Fact]
    public void EditAndDeleteProtectTheIndexedNativeLedgerThroughTheLastWrite()
    {
        var edits = Source("SqlServerProcurement.Movements.cs");
        var deletes = Source("SqlServerProcurement.cs");
        void RequiresTerminalLedger(string source, string operation)
        {
            var start = source.IndexOf($"public static SqlServerDatabase.SaveResult {operation}Movement(", StringComparison.Ordinal);
            var receipt = source.IndexOf("DocumentWriteReceipt(", start, StringComparison.Ordinal);
            var proof = source.IndexOf("VerifyIndependentMovementLedger(", receipt, StringComparison.Ordinal);
            var commit = source.IndexOf("tx.Commit()", receipt, StringComparison.Ordinal);
            Assert.True(start >= 0 && receipt > start && proof > receipt && commit > proof);
        }
        RequiresTerminalLedger(edits, "Edit");
        RequiresTerminalLedger(deletes, "Delete");
        Assert.Contains("k.key_ordinal=1 AND k.is_included_column=0", edits);
        Assert.Contains("i.has_filter=0 AND i.is_disabled=0 AND i.is_hypothetical=0", edits);
        var query = edits[edits.IndexOf("SELECT TOP (@take) m.id,{kind},m.shipment_id,m.qty", StringComparison.Ordinal)..];
        var end = query.IndexOf("WHERE m.position_id=@position;", StringComparison.Ordinal);
        Assert.InRange(end, 0, 250);
        Assert.Contains("FORCESEEK ({indexIdentifier} (position_id))", query[..end]);
        Assert.Contains("WITH (HOLDLOCK,FORCESEEK ([IX protected] (position_id)))",SqlServerProcurement.IndependentMovementLedgerSql("IX protected"));
        Assert.DoesNotContain("ORDER BY", query[..end]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IndependentLedgerRejectsPeerChangesEvenIfDisplayedBalanceIsUnchanged(bool delete)
    {
        static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);
        long? edited = delete ? null : Bits(4d);
        SqlServerProcurement.IndependentMovementLedgerRow target = new(1, "in", null, Bits(3d));
        SqlServerProcurement.IndependentMovementLedgerRow issue = new(2, "out", 10, Bits(2d));
        SqlServerProcurement.IndependentMovementLedgerRow returned = new(3, "back", 10, Bits(1d));
        SqlServerProcurement.IndependentMovementLedgerRow[] before = [target, issue, returned];
        SqlServerProcurement.IndependentMovementLedgerRow[] after = delete ? [returned, issue] :
            [returned, target with { QuantityBits = edited }, issue];
        bool Matches(params SqlServerProcurement.IndependentMovementLedgerRow[] rows) =>
            SqlServerProcurement.MatchesIndependentMovementLedger(before, rows, target.Id, edited);

        Assert.True(Matches(after));
        Assert.False(Matches(after[1..]));
        Assert.False(Matches([.. after, new(5, "in", null, Bits(0d))]));
        Assert.False(Matches([returned, .. after[1..^1], issue with { Id = 99 }]));
        Assert.False(Matches([returned, .. after[1..^1], issue with { Shipment = 11 }]));
        Assert.False(Matches([returned with { Kind = "back " }, .. after[1..]]));
        Assert.False(Matches([returned with { QuantityBits = Bits(2d) }, .. after[1..^1],
            issue with { QuantityBits = Bits(3d) }])); // exact same net remainder
        Assert.False(Matches([returned, .. after[1..^1], issue with { QuantityBits = Bits(Math.BitIncrement(2d)) }]));
        Assert.False(Matches([returned, .. after[1..^1], returned]));
        Assert.False(SqlServerProcurement.MatchesIndependentMovementLedger(before, null, target.Id, edited));
        Assert.False(SqlServerProcurement.MatchesIndependentMovementLedger(before, after, issue.Id, edited));
        Assert.Contains("FORCESEEK ([IX odd]]name] (position_id))",
            SqlServerProcurement.IndependentMovementLedgerSql("IX odd]name"));
    }

    [Fact]
    public void IndependentMovementCoresDoNotOwnRevisionOrCommitAndVerifyActualRows()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        var add = source[source.IndexOf("private static string? ApplyIndependentMovementBatch(", StringComparison.Ordinal)..
            source.IndexOf("// Same exact contract/lock/archive/work-name guards", StringComparison.Ordinal)];
        var edit = source[source.IndexOf("private static string? ApplyIndependentMovementEdit(", StringComparison.Ordinal)..
            source.IndexOf("// SQL-native originals", StringComparison.Ordinal)];
        var deletion = Source("SqlServerProcurement.cs");
        var remove = deletion[deletion.IndexOf("private static string? ApplyIndependentMovementDeletion(", StringComparison.Ordinal)..
            deletion.IndexOf("private static string PositionName(", StringComparison.Ordinal)];
        foreach (var core in new[] { add, edit, remove })
        {
            Assert.DoesNotContain("BeginTransaction", core);
            Assert.DoesNotContain("LockRevision", core);
            Assert.DoesNotContain("BumpPositionRevision", core);
            Assert.DoesNotContain("tx.Commit()", core);
        }
        Assert.Contains("INSERT dbo.movements (position_id,kind,qty,[date],doc,note,[user],created_at)", add);
        Assert.Contains("VALUES (@position,@kind,@qty,@date,@doc,@note,@user,SYSDATETIME())", add);
        Assert.Contains("CONVERT(varbinary(32),INSERTED.created_at)", add);
        Assert.Contains("INTO #gmc_independent_movements", add);
        Assert.Contains("SqlDmlCount.Execute(update)", edit);
        Assert.Contains("SqlDmlCount.Execute(log)", edit);
        Assert.Contains("var actual = ReadMovementMutationOriginal(conn, tx, contractId, positionId, movementId)", edit);
        Assert.Contains("actual != expected", edit);
        Assert.Contains("BitConverter.DoubleToInt64Bits(actual.Quantity) != BitConverter.DoubleToInt64Bits(expected.Quantity)", edit);
        Assert.Contains("DateTime? CreatedAt", source);
        Assert.Contains("c.object_id,m.created_at", source);
        Assert.Contains("reader.IsDBNull(12) ? null : reader.GetDateTime(12)", source);
        Assert.Contains("m.doc,m.note,m.[user]", source);
        Assert.Contains("m.shipment_id,p.name,p.system_id,c.object_id", source);
        Assert.Contains("SqlDmlCount.Execute(delete)", remove);
        Assert.Contains("SqlDmlCount.Execute(log)", remove);
        Assert.True(remove.IndexOf("SqlDmlCount.Execute(log)", StringComparison.Ordinal) <
            remove.IndexOf("SELECT p.name,p.system_id,c.object_id", StringComparison.Ordinal));
        Assert.Contains("NOT EXISTS (SELECT 1 FROM dbo.movements WITH (HOLDLOCK) WHERE id=@mid)", remove);
        Assert.Contains("movement.PositionName, StringComparison.Ordinal", remove);
        Assert.Contains("SqlInteger.ReadInt64(reader, 1) != movement.SystemId", remove);
        Assert.Contains("SqlInteger.ReadInt64(reader, 2) != movement.ObjectId", remove);
        Assert.Contains("p.parent_id,p.stage_src,CONVERT(bigint,p.out_of_kp),CONVERT(binary(8),p.qty)", remove);
        Assert.Contains("ReadIndependentMovementBasis(reader, 3)", remove);
        Assert.Contains("!MatchesPositionBasis()", remove);
        Assert.Contains("== movement.PositionBasis", remove);
        Assert.Contains("reader.Read() || reader.NextResult()", remove);
    }

    [Fact]
    public void ReusedFixedShipmentMustHaveConsistentCompleteLedger()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        var guard = source.IndexOf("SqlServerShipments.FixedLedgerProblem(conn, tx, shipmentId)", StringComparison.Ordinal);
        var write = source.IndexOf("INSERT dbo.shipment_lines", StringComparison.Ordinal);
        Assert.True(guard >= 0 && write > guard);
        Assert.Contains("FULL OUTER JOIN moves", Source("SqlServerShipments.cs"));
    }

    [Fact]
    public void DirectToSiteCreatesCompleteProcurementAndRejectsDuplicateRecords()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        Assert.Contains("FROM dbo.procurement WITH (UPDLOCK,HOLDLOCK)", source);
        Assert.Contains("GROUP BY position_id HAVING COUNT_BIG(*)>1", source);
        Assert.Contains("direct_to_site,source,responsible,buy_name,updated_at,updated_by)", source);
        Assert.Contains("(SELECT name FROM dbo.positions WHERE id=@id)", source);
    }

    [Fact]
    public void IssueBatchesShareExactLedgerEvidenceAndKeepMovementIdentity()
    {
        var source = Source("SqlServerProcurement.Movements.cs");
        var issue = source[source.IndexOf("public static (long ShipmentId, SqlServerDatabase.SaveResult Receipt) IssueViaListBatch(", StringComparison.Ordinal)..];
        Assert.Contains("SqlServerShipments.ReadLinkedLineQuantities", issue);
        Assert.Contains("plans.Chunk(64)", issue);
        Assert.Contains("exact.Any(command => command.RecordsAffected != 1)", issue);
        Assert.Contains("UPDATE dbo.movements SET qty=@qty", issue);
        Assert.DoesNotContain("SyncFixedLine(conn, tx", issue);
        Assert.True(issue.IndexOf("HAVING COUNT_BIG(*)>1", StringComparison.Ordinal) <
            issue.IndexOf("batch.ExecuteNonQuery()", StringComparison.Ordinal));
        var shipments = Source("SqlServerShipments.cs");
        Assert.Contains("positionIds.Chunk(256)", shipments);
        Assert.Contains("reader.NextResult()", shipments);
        Assert.Contains("!quantities.TryAdd(id, qty)", shipments);
        Assert.Contains("!matched.Add(id)", shipments);
        Assert.Contains("reader.GetString(1) != \"out\"", shipments);
        Assert.Contains("!matched.Contains(id)", shipments);
        Assert.Contains("var originalLines = ReadLinkedLineQuantities", shipments);
    }

    [Fact]
    public void ShipmentBulkWritersUseBoundedEvidenceAndExactStatementCounts()
    {
        var source = Source("SqlServerShipments.cs");
        var add = source.IndexOf("public static SqlServerDatabase.SaveResult AddRowsBatch(", StringComparison.Ordinal);
        var remove = source.IndexOf("public static SqlServerDatabase.SaveResult RemoveRowsBatch(", StringComparison.Ordinal);
        var fix = source.IndexOf("public static SqlServerDatabase.SaveResult Fix(", StringComparison.Ordinal);
        var unfix = source.IndexOf("public static SqlServerDatabase.SaveResult Unfix(", StringComparison.Ordinal);
        Assert.True(add >= 0 && remove > add && fix > remove && unfix > fix);
        foreach (var method in new[] { source[add..remove], source[remove..fix], source[fix..unfix] })
        {
            Assert.Contains(".Chunk(64)", method);
            Assert.Contains("ExecuteShipmentWriteBatch(batch)", method);
            Assert.DoesNotContain("SyncFixedLine(conn, tx", method);
            Assert.True(method.IndexOf("ExecuteShipmentWriteBatch(batch)", StringComparison.Ordinal) <
                method.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal));
        }
        Assert.Contains("ReadIssuableEvidence(conn, tx", source[add..remove]);
        Assert.Contains("ShipmentQuantityPolicy.Remaining(item.Qty, item.Issued)", source[add..remove]);
        Assert.Contains("ReadIssuableEvidence(conn, tx", source[fix..unfix]);
        Assert.Contains("command.RecordsAffected == 1", source);
        Assert.Contains("IssuableHierarchy + PositionFilter(chunk)", source);
    }

    [Fact]
    public void ExtraDeleteUsesBoundedDependencyReadAndExactTargetWrites()
    {
        var source = Source("SqlServerProcurement.BulkExtras.cs");
        Assert.Contains("ids.Chunk(256)", source);
        Assert.Contains("SELECT p.id,p.system_id,p.name,c.locked", source);
        Assert.Contains("found.TryGetValue(ids[i]", source);
        Assert.Contains("plan.Chunk(32)", source);
        Assert.Contains("SqlDmlCount.ExecuteBatch(conn, tx, commands)", source);
        Assert.Contains("counts[i * 3] != chunk[i].ProcurementCount", source);
        Assert.Contains("counts[i * 3 + 1] != 1 || counts[i * 3 + 2] != 1", source);
        Assert.Contains("SqlInteger.ReadInt64(reader, 11)", source);
        Assert.Contains("WHERE ch.parent_id=p.id OR ch.stage_src=p.id", source);
        Assert.Contains("После удаления остались позиции, закупки или зависимые записи.", source);
        Assert.Contains("OBJECT_ID(N'dbo.positions'),OBJECT_ID(N'dbo.procurement')", source);
        Assert.Contains("WHERE parent_id IN (", source);
        Assert.Contains("OR stage_src IN (", source);
        Assert.Contains("FROM dbo.act_lines WHERE position_id IN (", source);
        Assert.Contains("FROM dbo.movements WHERE position_id IN (", source);
        Assert.Contains("FROM dbo.shipment_lines WHERE position_id IN (", source);
        Assert.Contains("reader.GetName(0) != \"gmc_extra_absent\"", source);
        Assert.Contains("absent is not (0 or 1) || reader.Read() || reader.NextResult()", source);
        Assert.Contains("if (absent == 0) return false;", source);
        Assert.Contains("p.system_id=@sys AND sy.contract_id=@contract", source);
        Assert.Contains("delete_referential_action<>0", source);
        Assert.Contains("WHERE ch.parent_id=p.id", source);
        Assert.Contains("WHERE a.position_id=p.id", source);
        Assert.Contains("WHERE m.position_id=p.id", source);
        Assert.Contains("WHERE sl.position_id=p.id", source);
        var apply = source.IndexOf("ApplyExtraDeletion(conn, tx, contractId, plan);", StringComparison.Ordinal);
        var ids = source.IndexOf("var deletedIds = plan.Select(p => p.Decision.PositionId).ToArray();", StringComparison.Ordinal);
        // Keep the witness recognizable on the baseline so it fails specifically on the cutoff.
        var proof = source.IndexOf("ExtraDeletionAbsent(conn, tx, ", StringComparison.Ordinal);
        var revision = source.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        Assert.True(apply >= 0 && proof >= 0 && revision >= 0 &&
            source.IndexOf("if (problems.Length > 0)", StringComparison.Ordinal) < apply &&
            apply < revision && revision < proof && proof < source.IndexOf("tx.Commit();", StringComparison.Ordinal));
        Assert.True(ids >= 0 && ids < apply);
        Assert.Contains("ExtraDeletionAbsent(conn, tx, deletedIds, default)", source);
        var shared = source[source.IndexOf("private static void ApplyExtraDeletion(", StringComparison.Ordinal)..];
        Assert.DoesNotContain("LockRevision", shared);
        Assert.DoesNotContain("BumpPositionRevision", shared);
        Assert.DoesNotContain("tx.Commit()", shared);
        Assert.DoesNotContain("ExtraDeletionAbsent(conn", shared);
        Assert.Contains("ROW_NUMBER() OVER(PARTITION BY p.system_id ORDER BY p.[order],p.id)", shared);
        Assert.Contains("JOIN dbo.systems sy WITH(HOLDLOCK) ON sy.id=p.system_id", shared);
        Assert.Contains("WHERE sy.contract_id=@contract AND p.system_id IN (", shared);
        Assert.Contains("WHERE contract_id=@contract AND id IN (", shared);
        Assert.Contains("<>@systemCount", shared);
        Assert.DoesNotContain("foreach (var systemId in systems)", shared);
        Assert.True(shared.IndexOf("SqlDmlCount.Execute(renumber,", StringComparison.Ordinal) <
            shared.IndexOf("END AS gmc_extra_absent", StringComparison.Ordinal));
        Assert.DoesNotContain("SELECT p.system_id FROM dbo.positions", source);
    }

    [Fact]
    public void OwnedExtraDeletionUsesIndependentStageAndProtectsItsFullContract()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 5, 2, 1);
        var stage = new SqlSectionIdentity(7, 1, epoch, "", "kp", null, null, null,
            "", null, null, null, false, true, StageOf: 8, ParentKind: "kp");
        var plan = new[] { new SqlServerProcurement.ExtraInspection(
            new(10, "Extra", "READY", ""), 3, 0) };
        var orders = new[] { new SqlServerProcurement.ExtraOrder(3, 10, 0) };
        var proof = new SqlServerProcurement.ExtraDeleteNativeProof(new string('A', 64), new Dictionary<long, long>());
        SqlServerProcurement.OwnedExtraDelete Create(SqlSectionIdentity owner,
            SqlServerProcurement.ExtraInspection[] inspected) =>
            new(nonce, cursor, owner, inspected, proof, orders, Guid.NewGuid(), Guid.NewGuid());
        var command = Create(stage, plan);
        var signedTarget = SqlWriteValue.From(12345.6789012345d);
        var targetCommand = new SqlServerProcurement.OwnedExtraDelete(nonce, cursor, stage, plan, proof, orders,
            command.Intent.OperationId, command.Intent.ClientSessionId, signedTarget);
        var target = new SqlWriteTarget(SqlWriteEntity.Contract, 7, "stage_sum");
        var signedProof = new string('B', 64);
        var signedCommand = new SqlServerProcurement.OwnedExtraDelete(nonce, cursor, stage, plan, proof, orders,
            command.Intent.OperationId, command.Intent.ClientSessionId, signedTarget, signedProof);
        var history = new SqlWriteTarget(SqlWriteEntity.Contract, 7, "extra_delete_signed_history");
        Assert.Equal(SqlWriteValue.From(signedProof),
            signedCommand.Intent.Expectations.Single(e => e.Target == history).Expected);
        Assert.DoesNotContain(signedCommand.Intent.Changes, c => c.Target == history);
        Assert.NotEqual(targetCommand.Intent.RequestFingerprint, signedCommand.Intent.RequestFingerprint);
        var foreignProof = new string('C', 64);
        var foreignCommand = new SqlServerProcurement.OwnedExtraDelete(nonce, cursor, stage, plan, proof, orders,
            command.Intent.OperationId, command.Intent.ClientSessionId, signedTarget, signedProof, foreignProof);
        var foreignHistory = new SqlWriteTarget(SqlWriteEntity.Contract, 7, "extra_delete_foreign_history");
        Assert.Equal(SqlWriteValue.From(foreignProof),
            foreignCommand.Intent.Expectations.Single(e => e.Target == foreignHistory).Expected);
        Assert.DoesNotContain(foreignCommand.Intent.Changes, c => c.Target == foreignHistory);
        Assert.NotEqual(signedCommand.Intent.RequestFingerprint, foreignCommand.Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => new SqlServerProcurement.OwnedExtraDelete(
            nonce, cursor, stage, plan, proof, orders, Guid.NewGuid(), Guid.NewGuid(), signedTarget, "bad-proof"));
        Assert.Throws<SqlWriteDependencyException>(() => new SqlServerProcurement.OwnedExtraDelete(
            nonce, cursor, stage, plan, proof, orders, Guid.NewGuid(), Guid.NewGuid(), signedTarget, signedProof, "bad-proof"));
        Assert.NotEqual(new SqlServerProcurement.ExtraDeleteOwner(stage, signedTarget, false, true),
            new SqlServerProcurement.ExtraDeleteOwner(stage, signedTarget, false, false));
        Assert.Equal(signedTarget, targetCommand.Intent.Expectations.Single(e => e.Target == target).Expected);
        Assert.Equal(SqlWriteValue.From(null), command.Intent.Expectations.Single(e => e.Target == target).Expected);
        Assert.NotEqual(command.Intent.RequestFingerprint, targetCommand.Intent.RequestFingerprint);
        Assert.DoesNotContain(targetCommand.Intent.Changes, c => c.Target == target);
        Assert.NotEqual(new SqlServerProcurement.ExtraDeleteOwner(stage, signedTarget),
            new SqlServerProcurement.ExtraDeleteOwner(stage, SqlWriteValue.From(12345.6789012346d)));
        Assert.NotEqual(new SqlServerProcurement.ExtraDeleteOwner(stage, SqlWriteValue.From(null)),
            new SqlServerProcurement.ExtraDeleteOwner(stage, SqlWriteValue.From(0d)));
        var domain = SqlWriteExecutor.Prepare(targetCommand.Intent, targetCommand).DomainScope;
        Assert.Contains(domain.Requests, r => r.Key == new SqlWriteScopeKey(
            SqlWriteEntity.Contract, 8, SqlWriteScopeRole.Structure) && r.Mode == SqlWriteLockMode.Shared);
        Assert.Contains(domain.Requests, r => r.Key == new SqlWriteScopeKey(
            SqlWriteEntity.Contract, 7, SqlWriteScopeRole.Structure) && r.Mode == SqlWriteLockMode.Exclusive);
        Assert.Throws<SqlWriteDependencyException>(() => Create(stage with { Locked = true }, plan));
        Assert.Throws<SqlWriteDependencyException>(() => Create(stage, [plan[0] with
            { Decision = plan[0].Decision with { State = "BLOCKED" } }]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IndependentExtraDeletionPreservesSignedActNumbering(bool manual)
    {
        var systems = new[] { (Id: 3L, Name: "Раздел", Parent: 0L), (Id: 4L, Name: "Раздел 2", Parent: 0L) };
        SqlServerActs.ActSheetRow Row(long id, long system, string number, bool extra, long? line) =>
            new(id, system, number, "Position", "pcs", 1m, 2m, 3m, extra, "code",
                line, line.HasValue ? 1m : 0m, "", 2m, 3m, 0m, 0m, false);
        var rows = new[] { Row(10, 3, "10", false, 1), Row(11, 3, "", true, null),
            Row(12, 3, "", true, 2), Row(13, 3, "13", false, null),
            Row(14, 4, "14", false, 3), Row(15, 4, "", true, null), Row(16, 4, "", true, 4) };
        var before = GmcSmeta.Core.Domain.KsActSheetProjection.NumberRows(systems, rows, manual);
        var after = GmcSmeta.Core.Domain.KsActSheetProjection.NumberRows(systems,
            rows.Where(r => r.PositionId is not (11 or 15)).ToArray(), manual);
        Assert.Equal(before.Rows.Where(r => r.PositionId is not (11 or 15)).ToArray(), after.Rows.ToArray());
        Assert.Equal(before.RefNumbers.OrderBy(p => p.Key), after.RefNumbers.OrderBy(p => p.Key));
        Assert.Equal(before.RefDisplay.OrderBy(p => p.Key), after.RefDisplay.OrderBy(p => p.Key));
    }

    [Fact]
    public void OwnedExtraDeletionFreezesMembershipAndRequiresExactRemainingOrder()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 5, 2, 1);
        var identity = new SqlSectionIdentity(7, 1, epoch, "", "kp", null, null, null,
            "", null, null, null, false, true);
        var plan = new[] { new SqlServerProcurement.ExtraInspection(
            new(10, "Extra", "READY", ""), 3, 0) };
        var orders = new[] { new SqlServerProcurement.ExtraOrder(3, 10, 0),
            new SqlServerProcurement.ExtraOrder(3, 11, 1) };
        var session = Guid.NewGuid();
        var command = new SqlServerProcurement.OwnedExtraDelete(nonce, cursor, identity,
            plan, new(new string('A', 64), new Dictionary<long,long>()), orders, Guid.NewGuid(), session);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(2, prepared.Intent.Changes.Count);
        Assert.Contains(prepared.Intent.Changes, c => c.Target.Id == 10 &&
            c.Target.Entity == SqlWriteEntity.Position && c.Desired.Value is null);
        Assert.Contains(prepared.DomainScope.Requests, r => r.Key == new SqlWriteScopeKey(
            SqlWriteEntity.Contract, 7, SqlWriteScopeRole.Structure) && r.Mode == SqlWriteLockMode.Exclusive);
        orders[1] = orders[1] with { Order = 99 };
        plan[0] = plan[0] with { SystemId = 99 };
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var row = new SqlServerProcurement.BuyRow(11, "System", "Keep", "шт", 1, 0,
            "", "", "", "", null, "", "", "", null, null, "", "", false,
            0, 0, false, false, [], SystemId: 3, PositionOrder: 0);
        SqlServerProcurement.ScopedBuySnapshot Snapshot(SqlWriteFeedCursor next,
            params SqlServerProcurement.BuyRow[] rows) =>
            new(new(rows, [new(3, null, "System", 0), new(4, null, "System 4", 1),
                    new(5, null, "System 5", 2), new(6, null, "System 6", 3)], "", DateTime.Today), next,
                System.Collections.Immutable.ImmutableDictionary<(long, SqlProcurementField), SqlProcurementFieldOriginal>.Empty,
                null, 7, true, true) { ConfirmedExtraDeletion = (command.Intent.OperationId, true) };
        var next = new SqlWriteFeedCursor(epoch, 6, 2, 1);
        var originalExtra = row with { PositionId = 10, PositionOrder = 0 };
        var originalKeep = row with { PositionOrder = 1 };
        var displayed = Snapshot(next, originalExtra, originalKeep).Snapshot;
        SqlServerProcurement.ExtraOrder[] displayedOrders = [new(3, 10, 0), new(3, 11, 1)];
        Assert.True(SqlServerProcurement.MatchesExtraOrders(displayed, [3L], displayedOrders));
        // A peer changed another row after the displayed snapshot; the
        // deletion preview must not silently adopt the new native order/set.
        Assert.False(SqlServerProcurement.MatchesExtraOrders(displayed, [3L],
            [new(3, 10, 0), new(3, 11, 2)]));
        Assert.False(SqlServerProcurement.MatchesExtraOrders(displayed, [3L],
            [new(3, 10, 0), new(3, 11, 1), new(3, 12, 2)]));
        Assert.False(SqlServerProcurement.MatchesExtraOrders(displayed, [3L],
            [new(3, 10, 0)]));
        var deletionSource = Source("SqlServerProcurement.OwnedExtraDelete.cs");
        var compare = deletionSource.IndexOf("MatchesExtraOrders(displayed.Snapshot, systems, orders)", StringComparison.Ordinal);
        Assert.True(compare > deletionSource.IndexOf("var orders = ReadExtraOrders(", StringComparison.Ordinal) &&
            compare < deletionSource.IndexOf("new OwnedExtraDelete(nonce, cursor, identity, plan, proof, orders", StringComparison.Ordinal));
        Assert.True(command.MatchesReadback(Snapshot(next, row), session, ack));
        Assert.False(command.MatchesReadback(Snapshot(next, row) with { ConfirmedExtraDeletion = null }, session, ack));
        Assert.False(command.MatchesReadback(Snapshot(next, row) with
            { ConfirmedExtraDeletion = (Guid.NewGuid(), true) }, session, ack));
        Assert.False(command.MatchesReadback(Snapshot(next, row) with
            { ConfirmedExtraDeletion = (command.Intent.OperationId, false) }, session, ack));
        Assert.False(command.MatchesReadback(Snapshot(next, row with { PositionOrder = 1 }), session, ack));
        Assert.False(command.MatchesReadback(Snapshot(next, row, row with { PositionId = 10 }), session, ack));
        Assert.False(command.MatchesReadback(Snapshot(new(Guid.NewGuid(), 6, 2, 1), row), session, ack));
        Assert.Throws<InvalidOperationException>(() => command.MatchesReadback(Snapshot(next, row), Guid.NewGuid(), ack));

        // A maximum-size selection spanning three systems, including one
        // emptied system, keeps one intent and independent remaining orders.
        var bulk = Enumerable.Range(1000, 2500).Select(id =>
            new SqlServerProcurement.ExtraInspection(new(id, "Extra", "READY", ""), 3 + id % 3, 0)).ToArray();
        var bulkOrders = bulk.Select(item => new SqlServerProcurement.ExtraOrder(
                item.SystemId, item.Decision.PositionId, item.Decision.PositionId))
            .Append(new(3, 5001, 5000)).Append(new(4, 5002, 5000))
            .OrderBy(item => item.SystemId).ThenBy(item => item.Order).ThenBy(item => item.PositionId).ToArray();
        var bulkCommand = new SqlServerProcurement.OwnedExtraDelete(nonce, cursor, identity,
            bulk, new(new string('B', 64), new Dictionary<long,long>()), bulkOrders, Guid.NewGuid(), session);
        var bulkPrepared = SqlWriteExecutor.Prepare(bulkCommand.Intent, bulkCommand);
        Assert.Equal(2501, bulkPrepared.Intent.Changes.Count);
        var bulkAck = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(bulkCommand.Intent, bulkCommand.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var first = row with { PositionId = 5001, SystemId = 3, PositionOrder = 0 };
        var second = row with { PositionId = 5002, SystemId = 4, PositionOrder = 0 };
        var unrelated = row with { PositionId = 5003, SystemId = 6, PositionOrder = 17 };
        var bulkReadback = Snapshot(next, first, second, unrelated) with
            { ConfirmedExtraDeletion = (bulkCommand.Intent.OperationId, true) };
        Assert.True(bulkCommand.MatchesReadback(bulkReadback, session, bulkAck));
        // The third affected system is empty, not absent. Both a missing
        // system and a duplicate system identity invalidate the readback.
        Assert.False(bulkCommand.MatchesReadback(bulkReadback with
            { Snapshot = bulkReadback.Snapshot with
                { Systems = bulkReadback.Snapshot.Systems.Where(s => s.Id != 5).ToArray() } }, session, bulkAck));
        Assert.False(bulkCommand.MatchesReadback(bulkReadback with
            { Snapshot = bulkReadback.Snapshot with
                { Systems = bulkReadback.Snapshot.Systems.Append(new(5, null, "Duplicate", 2)).ToArray() } }, session, bulkAck));
        Assert.False(bulkCommand.MatchesReadback(Snapshot(next, first, second with { PositionOrder = 1 }, unrelated) with
            { ConfirmedExtraDeletion = (bulkCommand.Intent.OperationId, true) }, session, bulkAck));
        Assert.False(bulkCommand.MatchesReadback(Snapshot(next, first, second, row with
            { PositionId = 6000, SystemId = 5, PositionOrder = 0 }) with
            { ConfirmedExtraDeletion = (bulkCommand.Intent.OperationId, true) }, session, bulkAck));
    }

    [Fact]
    public void ExtraAgreementTransferKeepsOneTransactionAndBoundedHierarchyPreflight()
    {
        var source = Source("SqlServerProcurement.Extras.cs");
        var start = source.IndexOf("public static ExtraResult CreateDopFromExtras(", StringComparison.Ordinal);
        var coreStart = source.IndexOf("private static ExtraResult ApplyCreateDopFromExtras(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && coreStart > start);
        var wrapper = source[start..coreStart];
        var core = source[coreStart..];
        Assert.Contains("ApplyCreateDopFromExtras(conn, tx, sourceContractId, expectedRoots,", wrapper);
        Assert.True(wrapper.IndexOf("if (!applied.Saved)", StringComparison.Ordinal) <
            wrapper.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal));
        var bump = wrapper.IndexOf("BumpPositionRevision(conn, tx)", StringComparison.Ordinal);
        var terminal = wrapper.IndexOf("VerifyExtraTransferRoots(conn, tx", StringComparison.Ordinal);
        var commit = wrapper.IndexOf("tx.Commit();", StringComparison.Ordinal);
        Assert.True(bump >= 0 && terminal > bump && commit > terminal);
        Assert.DoesNotContain("LockRevision", core);
        Assert.DoesNotContain("BumpPositionRevision", core);
        Assert.DoesNotContain("BeginTransaction", core);
        Assert.DoesNotContain("tx.Commit()", core);
        Assert.Contains("tx.IsolationLevel != IsolationLevel.Serializable", core);
        Assert.Contains("SELECT TOP(2501)", core);
        Assert.Contains("ch.parent_id=p.id AND (ch.system_id<>p.system_id", core);
        Assert.Contains("al.position_id=p.id OR", core);
        Assert.Contains("SequenceEqual(expectedRoots.OrderBy(id => id))", core);
        Assert.True(core.IndexOf("if (root.BadHierarchy)", StringComparison.Ordinal) <
            core.IndexOf("INSERT dbo.contracts", StringComparison.Ordinal));
        Assert.True(core.IndexOf("if (root.HasAct)", StringComparison.Ordinal) <
            core.IndexOf("INSERT dbo.contracts", StringComparison.Ordinal));
        Assert.DoesNotContain("hierarchy.ExecuteScalar()", core);
        Assert.DoesNotContain("check.ExecuteScalar()", core);
        Assert.Equal(2, core.Split("OUTPUT INSERTED.id INTO @created").Length - 1);
        Assert.Contains("WHERE id=@id AND system_id=@source AND out_of_kp=1 AND parent_id IS NULL", core);
        Assert.Contains("WHERE id=@id AND parent_id=@parent AND system_id=@source", core);
        Assert.Contains("SqlDmlCount.Execute(relocate)", core);
        Assert.Contains("SqlDmlCount.Execute(move)", core);
        Assert.Contains("SqlDmlCount.Execute(log)", core);
        Assert.DoesNotContain("INSERT dbo.positions", core);
        Assert.DoesNotContain("UPDATE dbo.procurement", core);
        Assert.DoesNotContain("UPDATE dbo.movements", core);
        Assert.DoesNotContain("UPDATE dbo.shipment_lines", core);
    }

    [Fact]
    public void ExistingBulkWritesUseOnlyExplicitChangedFieldsAndExactCost()
    {
        var source = Source("SqlServerProcurement.cs");
        Assert.Contains("SELECT TOP(2) id FROM dbo.suppliers WITH (UPDLOCK,HOLDLOCK)", source);
        Assert.Contains("Несколько поставщиков с таким именем.", source);
        Assert.Contains("double? CostPrice", source);
        Assert.Contains("r.IsDBNull(7) ? (double?)null : Convert.ToDouble", source);
        Assert.Contains("same.CostPrice != updatedCost", source);
        Assert.Contains("if ((costPrice is not null || clearCostPrice)", source);
        Assert.Contains("Change(\"cost_price\", SqlDbType.Float, updatedCost", source);
        Assert.Contains("if (fields.Count == 0) continue;", source);
        Assert.Contains("new SqlBatchCommand(\"UPDATE dbo.procurement SET \" + assignments", source);
        Assert.Contains("foreach (var field in fields) update.Parameters.Add(field.Parameter);", source);
        Assert.DoesNotContain("SET supplier_id=@supplier, stage=@stage, order_ref=@order", source);
    }
}
