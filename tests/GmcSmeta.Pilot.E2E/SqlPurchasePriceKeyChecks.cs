using System.Data;
using System.Text.Json.Nodes;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

internal static class SqlPurchasePriceKeyChecks
{
    internal static string[] Run(string cs, Guid epoch, Guid session, int document, long row, Action<string?>? setPhase)
    {
        using var conn = new SqlConnection(cs);
        conn.Open();
        var outcomes = new List<string>();
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS " + name); }
        var id = row + 45;
        SqlPurchasePriceOriginal Read(long target) => SqlPurchasePriceOriginal.ReadOriginal(cs, document, target);
        SqlPurchasePriceKeyCommand Create(SqlPurchasePriceOriginal original, string input, Guid? actor = null) =>
            SqlPurchasePriceKeyCommand.Create(original, Guid.NewGuid(), actor ?? session, input);
        SqlWriteExecutionResult Execute(SqlPurchasePriceKeyCommand command) =>
            SqlWriteExecutor.Execute(cs, command.Intent, command);
        SqlWriteExecutionResult Applied(SqlWriteExecutionResult result)
        {
            if (result.State != SqlWriteExecutionState.ConfirmedApplied)
                throw new Exception("Logical purchase command failed: " + result.ErrorType + "/" + result.SqlErrorNumber);
            return result;
        }
        void SeedFormula(long target, string map)
        {
            var original = Read(target);
            var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "formula_probe",
                [new(new(SqlWriteEntity.Position, target, "formulas"), original.Formulas, SqlWriteValue.From(map))], protocolEpoch: epoch);
            Applied(SqlWriteExecutor.Execute(cs, intent, new SqlPurchasePriceChecks.FormulaProbe()));
        }
        JsonObject Map(long target) => JsonNode.Parse((string)Read(target).Formulas.Value!)!.AsObject();
        string? Formula(long target, string field) => Map(target)[field]?.GetValue<string>();

        SeedFormula(id, """{"qty":"=2*3","purchase_price":"=30*4","unknown":{"keep":true}}""");
        var displayed = Read(id);
        var operation = Guid.NewGuid();
        var command = SqlPurchasePriceKeyCommand.Create(displayed, operation, session, "10*7");
        // A separate admitted fixture writer changes the neighbouring key.
        SeedFormula(id, """{"qty":"=8*9","purchase_price":"=30*4","unknown":{"keep":true}}""");
        var sameIntent = SqlPurchasePriceKeyCommand.Create(Read(id), operation, session, "10*7");
        if (command.Intent.RequestFingerprint != sameIntent.Intent.RequestFingerprint ||
            command.Intent.Changes.Any(c => c.Target.Field == "formulas") ||
            command.Intent.Expectations.Any(e => e.Target.Field == "formulas"))
            throw new Exception("Logical command still owns the entire foreign formula map.");
        var result = Applied(Execute(command));
        if (Formula(id, "qty") != "=8*9" || Formula(id, "purchase_price") != "=10*7" ||
            Map(id)["unknown"]?["keep"]?.GetValue<bool>() != true ||
            !Read(id).Price.Equals(SqlWriteValue.From(70d)) ||
            result.Receipt?.Changes.Count != 2 || result.Receipt.Changes.Any(c => c.Target.Field == "formulas"))
            throw new Exception("Logical write rejected or overwrote unrelated formula data.");
        var duplicate = Applied(Execute(command));
        if (!duplicate.AlreadyRecorded) throw new Exception("Logical duplicate did not reuse journal evidence.");
        Pass("purchase_key_peer_formula_change_does_not_change_fingerprint_or_block_save");

        SeedFormula(id, """{"qty":"=4*5","purchase_price":"=10*7","unknown":{"keep":true,"peer":1}}""");
        var inverse = command.CreateInverse(session, result, Guid.NewGuid());
        var undone = Applied(Execute(inverse));
        if (!Read(id).Price.Equals(displayed.Price) || Formula(id, "purchase_price") != "=30*4" ||
            Formula(id, "qty") != "=4*5" || Map(id)["unknown"]?["peer"]?.GetValue<int>() != 1)
            throw new Exception("Logical undo overwrote the latest foreign formula key.");
        var redo = inverse.CreateInverse(session, undone, Guid.NewGuid());
        Applied(Execute(redo));
        if (!Read(id).Price.Equals(SqlWriteValue.From(70d)) || Formula(id, "purchase_price") != "=10*7" ||
            Formula(id, "qty") != "=4*5")
            throw new Exception("Logical redo overwrote the latest foreign formula key.");
        Pass("purchase_key_undo_redo_restore_only_owned_logical_values");

        var stale = Create(Read(id), "99");
        SeedFormula(id, """{"qty":"=4*5","purchase_price":"=35*2"}""");
        var conflict = Execute(stale);
        if (conflict.State != SqlWriteExecutionState.Rejected ||
            conflict.Conflict is not { Isolated: true } evidence ||
            evidence.Target.Field != "formula_purchase_price" ||
            !Read(id).Price.Equals(SqlWriteValue.From(70d)) || Formula(id, "purchase_price") != "=35*2")
            throw new Exception("Same logical key edit was overwritten or conflict evidence was lost.");
        Pass("purchase_key_same_formula_conflict_protects_exact_current_value");

        SeedFormula(id, """ {"purchase_price":null,"qty":"=3*4"} """);
        var explicitNull = Read(id);
        var clear = Create(explicitNull, "");
        var cleared = Applied(Execute(clear));
        if (Read(id).Price.Value is not null || Map(id).ContainsKey("purchase_price"))
            throw new Exception("Logical clear did not remove the formula key and set SQL NULL.");
        SeedFormula(id, """{"qty":"=5*6"}""");
        Applied(Execute(clear.CreateInverse(session, cleared, Guid.NewGuid())));
        if (!Map(id).ContainsKey("purchase_price") || Map(id)["purchase_price"] is not null ||
            Formula(id, "qty") != "=5*6" || !Read(id).Price.Equals(explicitNull.Price))
            throw new Exception("Inverse failed to restore explicit JSON null rather than absent key.");
        Pass("purchase_key_clear_and_inverse_distinguish_missing_from_explicit_null");

        var targets = Enumerable.Range(45, 32).Select(i => ((long)document, row + i)).ToArray();
        var originals = SqlPurchasePriceOriginal.ReadOriginals(cs, targets);
        var group = SqlPurchasePriceKeyCommand.CreateGroup(originals.Reverse(), Guid.NewGuid(), session,
            originals.ToDictionary(o => o.PositionId, _ => "40*3"), Guid.NewGuid());
        SeedFormula(id, """{"purchase_price":null,"qty":"=9*9"}""");
        setPhase?.Invoke("purchase_key_group/write32");
        var groupResult = Applied(Execute(group));
        setPhase?.Invoke(null);
        if (groupResult.Receipt?.Changes.Count != 64 || Formula(id, "qty") != "=9*9" ||
            SqlPurchasePriceOriginal.ReadOriginals(cs, targets).Any(o => !o.Price.Equals(SqlWriteValue.From(120d))))
            throw new Exception("Logical atomic group lost receipt, peer value or desired price.");
        var staleGroup = group.CreateInverse(session, groupResult, Guid.NewGuid());
        SeedFormula(id, """{"purchase_price":"=60*2","qty":"=9*9"}""");
        var rejected = Execute(staleGroup);
        if (rejected.State != SqlWriteExecutionState.Rejected ||
            SqlPurchasePriceOriginal.ReadOriginals(cs, targets).Any(o => !o.Price.Equals(SqlWriteValue.From(120d))))
            throw new Exception("Logical atomic inverse leaked partial changes.");
        Pass("purchase_key_atomic32_accepts_independent_map_change_and_rejects_overlapping_inverse");

        var original = Read(id);
        var rawCommand = SqlPurchasePriceWriteCommand.Create(original, Guid.NewGuid(), session, "17");
        var logicalCommand = Create(original, "17");
        if (!rawCommand.PrepareScope(rawCommand.Intent).ConflictsWith(logicalCommand.PrepareScope(logicalCommand.Intent)))
            throw new Exception("Raw and logical JSON writers do not share physical lock.");
        Pass("purchase_key_old_and_new_protocol_commands_share_physical_json_lock");

        SqlWriteFeedCursor cursor;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            cursor = SqlWriteNotificationFeed.CaptureCursor(conn, snapshot);
            _ = SqlPurchasePriceOriginal.ReadOriginals(conn, snapshot, [(document, id)]);
            snapshot.Commit();
        }
        Applied(Execute(Create(Read(id), "30*4"))); // formula only at price 120
        var gate = new SqlNoteFeedPublicationGate(new(document, [id], SqlPositionFeedFields.PurchasePrice), cursor);
        var ticket = gate.TryBegin() ?? throw new Exception("Missing logical feed ticket.");
        SqlNoteFeedRefreshResult refresh;
        using (var snapshot = conn.BeginTransaction(IsolationLevel.Snapshot))
        {
            refresh = SqlNoteFeedReadback.Read(conn, snapshot, ticket);
            snapshot.Commit();
        }
        if (refresh.State != SqlNoteFeedRefreshState.Ready || refresh.PurchasePrices.Count != 1 ||
            refresh.Page.Notifications.SelectMany(n => n.Targets).Any(t => t.Field != "formula_purchase_price") ||
            !refresh.Page.Notifications.SelectMany(n => n.Targets).Any() ||
            !gate.ConfirmPublished(refresh))
            throw new Exception("Logical formula-only notification failed scoped refresh.");
        gate.Close();
        Pass("purchase_key_formula_only_notification_refreshes_exact_price_projection");

        // A newly entered value may reuse the published own ACK, not a new
        // full-map read. A peer can still change another logical key.
        var nextId = Guid.NewGuid();
        var firstEdit = Create(Read(id), "12*10");
        var firstAck = Applied(Execute(firstEdit));
        var peerMap = Map(id);
        peerMap["qty"] = "=11*11";
        SeedFormula(id, peerMap.ToJsonString());
        var nextEdit = firstEdit.CreateNextConfirmed(session, firstAck, nextId, "13*10");
        var freshEquivalent = SqlPurchasePriceKeyCommand.Create(Read(id), nextId, session, "13*10");
        if (nextEdit.Intent.RequestFingerprint != freshEquivalent.Intent.RequestFingerprint ||
            nextEdit.Intent.Expectations.Any(e => e.Target.Field == "formulas"))
            throw new Exception("Own ACK did not reproduce the exact next logical original.");
        var nextAck = Applied(Execute(nextEdit));
        if (Formula(id, "qty") != "=11*11" || !Read(id).Price.Equals(SqlWriteValue.From(130d)))
            throw new Exception("Next edit from ACK overwrote a peer key or lost the desired price.");
        var pendingNext = nextEdit.CreateNextConfirmed(session, nextAck, Guid.NewGuid(), "140");
        Applied(Execute(Create(Read(id), "150", Guid.NewGuid())));
        var nextConflict = Execute(pendingNext);
        if (nextConflict.State != SqlWriteExecutionState.Rejected ||
            !Read(id).Price.Equals(SqlWriteValue.From(150d)))
            throw new Exception("Next edit from ACK silently rebased after a peer edit.");
        Pass("purchase_key_next_edit_from_own_ack_preserves_peer_keys_and_refuses_overlap");

        return outcomes.ToArray();
    }
}
