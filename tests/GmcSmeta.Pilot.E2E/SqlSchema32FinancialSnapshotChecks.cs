using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

/// <summary>Financial deltas against independent canonical full reads of the
/// same owned synthetic schema32, including the later-schema discount column.</summary>
internal static class SqlSchema32FinancialSnapshotChecks
{
    internal sealed record Result(string[] Outcomes, SqlFinancialArticleSnapshot Snapshot, SqlNoteFeedPublicationGate Gate);

    internal static Result Run(string cs, string nonce, Guid session, Guid peer,
        int contract, long row, int linkedContract, int percentContract)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes = new List<string>();
        var target = row+520;
        var second = row+521;
        var procurement = row+400;
        void Check(bool ok,string message) { if (!ok) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        T Await<T>(Task<T> task) => task.WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlFinancialArticleSnapshot Capture(int doc) => Await(SqlFinancialArticleSnapshot.CaptureOwnedSchema32Async(cs,nonce,doc));
        void Applied(SqlWriteIntent intent, ISqlWriteAdapter adapter)
        {
            var result=SqlWriteExecutor.Execute(cs,intent,adapter);
            Check(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId,intent,result),
                "Financial snapshot setup failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
        }
        void Numeric(long id,SqlPositionNumericField field,string input,Guid owner)
        {
            var original=SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,id)],field)[0];
            var cmd=SqlPurchasePriceKeyCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),owner,input);
            Applied(cmd.Intent,cmd);
        }
        void Article(int doc,SqlTotalsArticle field,decimal? value,Guid owner)
        {
            var original=Await(SqlTotalsArticleOriginal.CaptureOwnedSchema32Async(cs,nonce,doc));
            var cmd=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),owner,
                new Dictionary<SqlTotalsArticle,decimal?>{[field]=value});
            Applied(cmd.Intent,cmd);
        }
        void Fact(string input)
        {
            var original=SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,procurement)],SqlProcurementField.FactCost)[0];
            var cmd=SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),peer,input,new DateTime(2026,12,14));
            Applied(cmd.Intent,cmd);
        }
        void CompareFull(SqlFinancialArticleSnapshot candidate)
        {
            var doc=checked((int)candidate.View.ContractId);
            var full=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var summary=SqlServerCostSummary.Summary(conn,doc,out var document,out var rules,ct,
                    transaction:tx,rehearsalSchema:32);
                var totals=SqlServerCostTotals.BuildTotals(conn,doc,summary,document,rules,ct,tx);
                return (Summary:summary,Totals:totals);
            },default));
            Check(candidate.Summary.Rows.SequenceEqual(full.Summary.Rows) &&
                candidate.Summary.Systems.SequenceEqual(full.Summary.Systems) &&
                candidate.Summary.Extra.SequenceEqual(full.Summary.Extra) &&
                candidate.Summary.Notes.SequenceEqual(full.Summary.Notes) &&
                candidate.Summary.DocumentTotals==full.Summary.DocumentTotals &&
                candidate.Amounts.Amounts==full.Summary.Amounts &&
                candidate.Amounts.NoCost==full.Summary.Rows.Count(row=>row.NoCost) &&
                candidate.Totals.NoCost==candidate.Amounts.NoCost &&
                candidate.Totals.Lines.SequenceEqual(full.Totals.Lines) &&
                (candidate.Totals with { Lines=full.Totals.Lines })==full.Totals,
                "Incremental financial snapshot differs from canonical full schema32 read.");
        }

        try { _=Capture(linkedContract); throw new Exception("Linked agreement financial view accepted."); }
        catch(SqlWriteDependencyException) { }
        var snapshot=Capture(contract);
        var gate=new SqlNoteFeedPublicationGate(snapshot.View,snapshot.Cursor);
        Check(snapshot.Original.Schema32Fixture && snapshot.HasExactClientBasis &&
            snapshot.Summary.Rows.Count==2499 && snapshot.View.FinancialProcurements?.Count==96 &&
            snapshot.Totals.DiscountPercent==7.5m,
            "Full schema32 bootstrap lost roots, procurement map or discount.");
        CompareFull(snapshot);
        Pass("s1_schema32_financial_bootstrap_matches_canonical_full_discounted_totals");
        // Exercise the same full startup projection used by the non-UI entry point.
        // This fixture has representative ordinary, linked and signed documents.
        var startup = Await(Workspace.ReadOwnedStartupNavigationAsync(cs, nonce, snapshot.Cursor.ProtocolEpoch, default));
        var refreshed = Await(Workspace.ReadOwnedNavigationAsync(cs, nonce, displayed: startup.Cursor));
        Check(startup.Cursor.IsCompletedContinuationOf(snapshot.Cursor) &&
            refreshed.Cursor.IsCompletedContinuationOf(startup.Cursor) &&
            startup.Objects.SequenceEqual(refreshed.Objects) && startup.Documents.SequenceEqual(refreshed.Documents) &&
            startup.Documents.Any(d => d.Id == contract) &&
            startup.Documents.Any(d => d.Id == linkedContract) &&
            startup.Documents.Any(d => d.Id == percentContract),
            "Owned startup navigation differs from admitted refresh or lost fixture documents.");
        var wrongEpochRefused = false;
        try { _ = Await(Workspace.ReadOwnedStartupNavigationAsync(cs, nonce, Guid.NewGuid(), default)); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("protocol epoch", StringComparison.Ordinal))
        { wrongEpochRefused = true; }
        Check(wrongEpochRefused, "Owned startup navigation accepted a different epoch.");
        Pass("s1_schema32_startup_navigation_matches_refresh_and_rejects_wrong_epoch");
        // A committed registry fault in this disposable fixture must block
        // both real startup and refresh, not just a standalone SQL predicate.
        void SetNoteAdapterVersion(int before, int after)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand(
                "UPDATE dbo.gmc_write_adapters SET protocol_version=@after WHERE kind=@kind AND protocol_version=@before;",conn,tx);
            cmd.Parameters.Add("@before",System.Data.SqlDbType.Int).Value=before;
            cmd.Parameters.Add("@after",System.Data.SqlDbType.Int).Value=after;
            cmd.Parameters.Add("@kind",System.Data.SqlDbType.NVarChar,64).Value=SqlSchema32NoteCommand.CommandKind;
            Check(cmd.ExecuteNonQuery()==1,"Exact adapter-version fault setup/restoration failed.");
            tx.Commit();
        }
        void RequireRejected(Action read)
        {
            var rejected=false;
            try { read(); }
            catch (InvalidOperationException) { rejected=true; }
            Check(rejected,"Startup or refresh admitted an incompatible adapter manifest.");
        }
        SetNoteAdapterVersion(2,1);
        try
        {
            RequireRejected(()=>{ _=Await(Workspace.ReadOwnedStartupNavigationAsync(cs,nonce,startup.Cursor.ProtocolEpoch,default)); });
            RequireRejected(()=>{ _=Await(Workspace.ReadOwnedNavigationAsync(cs,nonce,displayed:startup.Cursor)); });
        }
        finally { SetNoteAdapterVersion(1,2); }
        var restoredStartup=Await(Workspace.ReadOwnedStartupNavigationAsync(cs,nonce,startup.Cursor.ProtocolEpoch,default));
        Check(restoredStartup.Cursor.IsCompletedContinuationOf(startup.Cursor) &&
            restoredStartup.Objects.SequenceEqual(startup.Objects) && restoredStartup.Documents.SequenceEqual(startup.Documents),
            "Restored exact registry did not recover the same navigation.");
        Pass("s1_schema32_startup_and_refresh_refuse_incompatible_adapter_registry");
        // The actual totals tab does not need the row-level delta baseline.
        // It must show precisely the same sums and retain exact article originals.
        var grid=Await(SqlServerCostTotals.CaptureOwnedTotalsAsync(cs,nonce,contract,snapshot.Cursor));
        Check(grid.Original is not null && grid.Original.SameIdentity(snapshot.Original) &&
            SqlTotalsArticlePolicy.Articles.All(article=>grid.Original.Value(article).Equals(snapshot.Original.Value(article))) &&
            grid.Totals.Lines.SequenceEqual(snapshot.Totals.Lines) &&
            (grid.Totals with { Lines=snapshot.Totals.Lines })==snapshot.Totals &&
            grid.Cursor.ProtocolEpoch==snapshot.Cursor.ProtocolEpoch && grid.Cursor.Version>=snapshot.Cursor.Version,
            "Visible totals projection differs from the canonical bootstrap or exact originals.");
        var idleGrid=Await(SqlServerCostTotals.PollOwnedTotalsAsync(cs,nonce,contract,grid.Cursor,
            grid.Cursor,grid.EnabledKinds,default));
        Check(idleGrid.Checkpoint.Unchanged && idleGrid.Data is null,
            "Idle visible totals performed a full read.");
        var linkedGrid=Await(SqlServerCostTotals.CaptureOwnedTotalsAsync(cs,nonce,linkedContract,snapshot.Cursor));
        var linkedFull=Await(SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var summary=SqlServerCostSummary.Summary(conn,linkedContract,out var document,out var rules,ct,
                transaction:tx,rehearsalSchema:32);
            return SqlServerCostTotals.BuildTotals(conn,linkedContract,summary,document,rules,ct,tx);
        },default));
        Check(linkedGrid.Original is { ExtendedOwner:true, StageGroup:false, LegalOwner.Kind:"kp" } &&
            linkedGrid.Totals.Lines.SequenceEqual(linkedFull.Lines) &&
            (linkedGrid.Totals with { Lines=linkedFull.Lines })==linkedFull,
            "Linked totals must preserve canonical results and exact direct article ownership.");
        // A disabled writer must not hide financial results, even for an
        // otherwise eligible document. Changing registration is restricted
        // to the owned fixture and uses the existing protocol barrier.
        void SetArticleAdmission(bool enabled)
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(System.Data.IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var cmd=new SqlCommand("UPDATE dbo.gmc_write_adapters SET enabled=@enabled WHERE kind=@kind AND protocol_version=2",conn,tx);
            cmd.Parameters.Add("@enabled",System.Data.SqlDbType.Bit).Value=enabled;
            cmd.Parameters.Add("@kind",System.Data.SqlDbType.NVarChar,64).Value=SqlTotalsArticleCommand.FixtureKind;
            Check(cmd.ExecuteNonQuery()==1,"Missing owned article registration.");
            tx.Commit();
        }
        SetArticleAdmission(false);
        try
        {
            var disabledPoll=Await(SqlServerCostTotals.PollOwnedTotalsAsync(cs,nonce,contract,grid.Cursor,
                idleGrid.Checkpoint.Cursor,grid.EnabledKinds,default));
            Check(!disabledPoll.Checkpoint.Unchanged && disabledPoll.Data is not null,
                "Disabled article registration reused a writable original.");
            var disabled=disabledPoll.Data!;
            Check(disabled.Original is null && disabled.Totals.Lines.SequenceEqual(grid.Totals.Lines) &&
                (disabled.Totals with { Lines=grid.Totals.Lines })==grid.Totals,
                "Disabled article writer hid or modified the canonical totals view.");
        }
        finally { SetArticleAdmission(true); }
        var enabledGrid=Await(SqlServerCostTotals.CaptureOwnedTotalsAsync(cs,nonce,contract,grid.Cursor));
        Check(enabledGrid.Original is not null && enabledGrid.Totals.Lines.SequenceEqual(grid.Totals.Lines),
            "Re-enabled article writer did not restore exact originals on refresh.");
        Pass("s1_schema32_visible_totals_canonical_read_and_linked_article_owner");

        // Reuse the financial fixture's real scoped writers for the director:
        // independent mode cursors, idle reuse, calendar and journal resync.
        SqlServerDirector.ReadSnapshot Director(string mode, SqlServerDirector.ReadSnapshot? cached = null,
            SqlWriteFeedCursor? probe = null, DateTime? day = null) =>
            SqlServerDirector.ReadOwned(cs,nonce,mode,cached?.Cursor,default,
                probe??cached?.Cursor,cached?.EnabledKinds,day??cached?.Day);
        var directorModes = new[] { "kp", "contracts" };
        var directorBefore = directorModes.ToDictionary(mode=>mode,mode=>Director(mode));
        foreach (var mode in directorModes)
        {
            var initial = directorBefore[mode];
            Check(initial.Cursor is not null && initial.EnabledKinds is not null && !initial.ReusePublished,
                "Director initial projection not fully captured.");
            Check(Director(mode,initial).ReusePublished,"Idle director projection was reread.");
            Check(!Director(mode,initial,day:initial.Day.AddDays(-1)).ReusePublished,
                "Director reused yesterday's procurement due state.");
            var cursor = initial.Cursor!;
            var otherTable = cursor.JournalTableObjectId==int.MaxValue ?
                cursor.JournalTableObjectId-1 : cursor.JournalTableObjectId+1;
            var invalid = new SqlWriteFeedCursor(cursor.ProtocolEpoch,cursor.Version,
                cursor.TrackingStartVersion,otherTable);
            var rebuilt = Director(mode,initial,invalid);
            Check(!rebuilt.ReusePublished && rebuilt.Rows.SequenceEqual(initial.Rows),
                "Lost director feed did not rebuild the canonical projection.");
        }
        Pass("s1_schema32_director_feed_idle_day_and_journal_resync");

        SqlFinancialArticleRefresh Poll(int pageSize=SqlWriteNotificationFeed.MaxCompleteOperations) =>
            Await(snapshot.ReadNextOwnedSchema32Async(cs,nonce,gate.TryBegin()!,pageSize:pageSize));
        SqlFinancialArticleRefresh Publish(int pageSize=SqlWriteNotificationFeed.MaxCompleteOperations)
        {
            var read=Poll(pageSize);
            snapshot=read.Next??throw new InvalidOperationException("Financial refresh refused: "+read.Readback.Reason);
            Check(gate.ConfirmPublished(read.Readback),"Financial cursor not confirmed.");
            CompareFull(snapshot);
            return read;
        }
        var before=snapshot;
        gate.SetFinancialRowPending(second,true);
        Numeric(target,SqlPositionNumericField.Quantity,"6",session);
        Numeric(target,SqlPositionNumericField.SalePrice,"61.25",peer);
        Numeric(target,SqlPositionNumericField.WorkPrice,"17.5",session);
        Numeric(target,SqlPositionNumericField.PurchasePrice,"13",peer);
        Numeric(target,SqlPositionNumericField.WorkCost,"20",session);
        Numeric(target,SqlPositionNumericField.WorkSell,"49",peer);
        Fact("150");
        Article(contract,SqlTotalsArticle.ReserveCost,31m,peer);
        Article(contract,SqlTotalsArticle.PnrAmount,125m,session);
        var delta=Publish();
        Check(delta.ClientCalculation==SqlClientCalculation.ExactDelta && snapshot.HasExactClientBasis &&
            ReferenceEquals(before.Summary.Systems,snapshot.Summary.Systems) &&
            ReferenceEquals(before.Summary.Rows.Single(r=>r.Id==second),snapshot.Summary.Rows.Single(r=>r.Id==second)) &&
            snapshot.Summary.Rows.Single(r=>r.Id==target).Qty==6m &&
            snapshot.Summary.Rows.Single(r=>r.Id==procurement).FactPrice==150m,
            "Financial delta lost independent row, factual procurement or exact calculation.");
        Pass("s1_schema32_mixed_numeric_procurement_article_delta_matches_full_without_replacing_peer_row");
        foreach (var mode in directorModes)
        {
            var updated = Director(mode,directorBefore[mode]);
            var full = Director(mode);
            Check(!updated.ReusePublished && updated.Rows.SequenceEqual(full.Rows),
                "Director after peer financial edits differs from a fresh projection.");
            Check(Director(mode,updated).ReusePublished,"Updated director checkpoint was not reusable.");
        }
        Pass("s1_schema32_director_feed_peer_finance_converges");
        var changedGrid=Await(SqlServerCostTotals.PollOwnedTotalsAsync(cs,nonce,contract,enabledGrid.Cursor,
            enabledGrid.Cursor,enabledGrid.EnabledKinds,default));
        var canonicalGrid=Await(SqlServerCostTotals.CaptureOwnedTotalsAsync(cs,nonce,contract,enabledGrid.Cursor));
        Check(!changedGrid.Checkpoint.Unchanged && changedGrid.Data is { Original: not null } &&
            changedGrid.Data.Totals.Lines.SequenceEqual(canonicalGrid.Totals.Lines) &&
            (changedGrid.Data.Totals with { Lines=canonicalGrid.Totals.Lines })==canonicalGrid.Totals &&
            SqlTotalsArticlePolicy.Articles.All(article=>changedGrid.Data.Original.Value(article)
                .Equals(canonicalGrid.Original!.Value(article))),
            "Visible totals after peer financial edits diverged from canonical totals or exact originals.");
        var updatedGrid=changedGrid.Data!;
        Check(Await(SqlServerCostTotals.PollOwnedTotalsAsync(cs,nonce,contract,updatedGrid.Cursor,
            updatedGrid.Cursor,updatedGrid.EnabledKinds,default)).Data is null,
            "Updated visible totals did not reuse its complete checkpoint.");

        Numeric(second,SqlPositionNumericField.SalePrice,"73",peer);
        var deferred=Poll();
        Check(deferred.Next is null && deferred.Readback.State==SqlNoteFeedRefreshState.DeferredPendingInput &&
            gate.Reject(deferred.Readback) && ReferenceEquals(gate.Cursor,snapshot.Cursor),
            "Pending financial row was overwritten.");
        gate.SetFinancialRowPending(second,false);
        Check(Publish().ClientCalculation==SqlClientCalculation.ExactDelta,"Catch-up did not use exact basis.");
        Pass("s1_schema32_financial_pending_row_defers_complete_window_then_converges");

        before=snapshot;
        Numeric(second,SqlPositionNumericField.SalePrice,"70+3",session);
        delta=Publish();
        Check(delta.ClientCalculation==SqlClientCalculation.None &&
            ReferenceEquals(before.Amounts,snapshot.Amounts) && ReferenceEquals(before.Totals,snapshot.Totals),
            "Formula-only event recalculated monetary snapshot.");
        Pass("s1_schema32_financial_formula_only_reuses_amounts_and_totals");

        // One client-price edit must update financial projections on its own,
        // not only as part of a mixed page. Its own inverse and redo must
        // reproduce canonical totals without changing another position.
        var priceBefore=snapshot;
        SqlScopedNumericCell ReadKpPrice(SqlPositionNumericField field) => SqlScopedNumericCell.From(
            SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,[((long)contract,target)],field)[0]);
        var priceOriginal=ReadKpPrice(SqlPositionNumericField.SalePrice);
        var priceEdit=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,priceOriginal,
            Guid.NewGuid(),session,"63.25-1",requireInEstimate:true);
        SqlWriteExecutionResult ExecutePrice(SqlPurchasePriceKeyCommand command,
            SqlClientCalculation expectedCalculation=SqlClientCalculation.ExactDelta)
        {
            var result=SqlWriteExecutor.Execute(cs,command.Intent,command);
            Check(SqlWriteReceipt.IsConfirmed(session,command.Intent,result),
                "Single price write or inverse lacks exact own receipt.");
            Check(Publish().ClientCalculation==expectedCalculation,
                "Single price write or inverse used an unexpected client calculation.");
            var native=ReadKpPrice(command.Field);
            Check(command.MatchesOwnedReadback(result.Receipt!,
                new Dictionary<(long,string),SqlScopedNumericCell>
                { [(target,SqlPositionNumericPolicy.Column(command.Field))]=native }),
                "Single KP numeric write or inverse lacks exact native identity/scalar/formula readback.");
            return result;
        }
        void CheckClientPrice(decimal expected)
        {
            var actual=snapshot.Summary.Rows.Single(r=>r.Id==target);
            var prior=priceBefore.Summary.Rows.Single(r=>r.Id==target);
            Check(actual.UPrice==expected && actual.MSell==decimal.Round(prior.Qty*expected,2) &&
                actual.Qty==prior.Qty && actual.UCost==prior.UCost &&
                actual.WCost==prior.WCost && actual.WSell==prior.WSell &&
                ReferenceEquals(priceBefore.Summary.Rows.Single(r=>r.Id==second),
                    snapshot.Summary.Rows.Single(r=>r.Id==second)),
                "Single client-price edit lost its row contribution or changed an independent row.");
        }
        void CheckOriginalClientPrice()
        {
            CheckClientPrice(priceBefore.Summary.Rows.Single(r=>r.Id==target).UPrice);
            var restored=ReadKpPrice(SqlPositionNumericField.SalePrice);
            Check(restored.Value.Equals(priceOriginal.Value) &&
                restored.FormulaEvidence.Equals(priceOriginal.FormulaEvidence) &&
                snapshot.Summary.DocumentTotals==priceBefore.Summary.DocumentTotals &&
                snapshot.Amounts.Amounts==priceBefore.Amounts.Amounts &&
                snapshot.Totals.Lines.SequenceEqual(priceBefore.Totals.Lines) &&
                (snapshot.Totals with { Lines=priceBefore.Totals.Lines })==priceBefore.Totals,
                "Own client-price inverse did not restore native original and financial totals.");
        }
        var priceResult=ExecutePrice(priceEdit);
        CheckClientPrice(62.25m);
        var priceUndo=priceEdit.CreateInverse(session,priceResult,Guid.NewGuid());
        var priceUndoResult=ExecutePrice(priceUndo);
        CheckOriginalClientPrice();
        var priceRedo=priceUndo.CreateInverse(session,priceUndoResult,Guid.NewGuid());
        var priceRedoResult=ExecutePrice(priceRedo);
        CheckClientPrice(62.25m);
        _=ExecutePrice(priceRedo.CreateInverse(session,priceRedoResult,Guid.NewGuid()));
        CheckOriginalClientPrice();

        // The separate "Работа за ед." KP field must take the same logical
        // route, including exact receipt and canonical totals for each inverse.
        var workBefore=snapshot;
        var workOriginal=ReadKpPrice(SqlPositionNumericField.WorkPrice);
        var workEdit=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,workOriginal,
            Guid.NewGuid(),session,"20.25+1",requireInEstimate:true);
        void CheckWorkPrice()
        {
            var native=ReadKpPrice(SqlPositionNumericField.WorkPrice);
            var actual=snapshot.Summary.Rows.Single(r=>r.Id==target);
            var prior=workBefore.Summary.Rows.Single(r=>r.Id==target);
            Check(native.Value.Equals(SqlWriteValue.From(21.25d)) &&
                snapshot.HasExactClientBasis && actual.Qty==prior.Qty &&
                actual.UPrice==prior.UPrice && actual.UCost==prior.UCost &&
                actual.MCost==prior.MCost && actual.MSell==prior.MSell &&
                ReferenceEquals(workBefore.Summary.Rows.Single(r=>r.Id==second),
                    snapshot.Summary.Rows.Single(r=>r.Id==second)),
                "Single work price changed an independent material value or row.");
        }
        void CheckOriginalWorkPrice()
        {
            var restored=ReadKpPrice(SqlPositionNumericField.WorkPrice);
            Check(restored.Value.Equals(workOriginal.Value) &&
                restored.FormulaEvidence.Equals(workOriginal.FormulaEvidence) &&
                snapshot.Summary.Rows.SequenceEqual(workBefore.Summary.Rows) &&
                snapshot.Summary.DocumentTotals==workBefore.Summary.DocumentTotals &&
                snapshot.Amounts.Amounts==workBefore.Amounts.Amounts &&
                snapshot.Totals.Lines.SequenceEqual(workBefore.Totals.Lines) &&
                (snapshot.Totals with { Lines=workBefore.Totals.Lines })==workBefore.Totals,
                "Own KP work-price inverse did not restore native original and financial totals.");
        }
        var workResult=ExecutePrice(workEdit);
        CheckWorkPrice();
        var workUndo=workEdit.CreateInverse(session,workResult,Guid.NewGuid());
        var workUndoResult=ExecutePrice(workUndo);
        CheckOriginalWorkPrice();
        var workRedo=workUndo.CreateInverse(session,workUndoResult,Guid.NewGuid());
        var workRedoResult=ExecutePrice(workRedo);
        CheckWorkPrice();
        _=ExecutePrice(workRedo.CreateInverse(session,workRedoResult,Guid.NewGuid()));
        CheckOriginalWorkPrice();
        Pass("s1_schema32_single_kp_work_price_exact_readback_and_history");

        // A purchase-price-only change is not a client revenue change. Reuse
        // the logical KP command and financial feed, including exact history.
        var purchaseBefore=snapshot;
        var purchaseOriginal=SqlScopedNumericCell.From(SqlPurchasePriceOriginal.CaptureOwnedSchema32(
            cs,nonce,[((long)contract,target)],SqlPositionNumericField.PurchasePrice)[0]);
        var purchaseEdit=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,purchaseOriginal,
            Guid.NewGuid(),session,"22.25-1",requireInEstimate:true);
        SqlWriteExecutionResult ExecutePurchase(SqlPurchasePriceKeyCommand command,decimal? expected)
        {
            var result=ExecutePrice(command,SqlClientCalculation.None);
            Check(snapshot.HasExactClientBasis,"Purchase-only change lost the client basis.");
            var actual=snapshot.Summary.Rows.Single(r=>r.Id==target);
            var prior=purchaseBefore.Summary.Rows.Single(r=>r.Id==target);
            var effective=prior.FactPrice??expected;
            Check(actual.Plan==expected && actual.UCost==effective &&
                actual.MCost==decimal.Round(prior.ComponentCost+(effective is { } cost?prior.Qty*cost:0m),2) &&
                actual.Qty==prior.Qty && actual.UPrice==prior.UPrice && actual.MSell==prior.MSell &&
                actual.WCost==prior.WCost && actual.WSell==prior.WSell && actual.FactPrice==prior.FactPrice &&
                ReferenceEquals(purchaseBefore.Summary.Rows.Single(r=>r.Id==second),
                    snapshot.Summary.Rows.Single(r=>r.Id==second)) &&
                snapshot.Summary.DocumentTotals==purchaseBefore.Summary.DocumentTotals,
                "Purchase-only edit lost plan/effective cost or changed client revenue or an independent row.");
            return result;
        }
        void CheckOriginalPurchase()
        {
            var restored=SqlScopedNumericCell.From(SqlPurchasePriceOriginal.CaptureOwnedSchema32(
                cs,nonce,[((long)contract,target)],SqlPositionNumericField.PurchasePrice)[0]);
            Check(restored.Value.Equals(purchaseOriginal.Value) &&
                restored.FormulaEvidence.Equals(purchaseOriginal.FormulaEvidence) &&
                snapshot.Summary.Rows.SequenceEqual(purchaseBefore.Summary.Rows) &&
                snapshot.Amounts.Amounts==purchaseBefore.Amounts.Amounts &&
                snapshot.Totals.Lines.SequenceEqual(purchaseBefore.Totals.Lines) &&
                (snapshot.Totals with { Lines=purchaseBefore.Totals.Lines })==purchaseBefore.Totals,
                "Purchase inverse did not restore native original and financial totals.");
        }
        var originalPlan=purchaseBefore.Summary.Rows.Single(r=>r.Id==target).Plan;
        var purchaseResult=ExecutePurchase(purchaseEdit,21.25m);
        var purchaseUndo=purchaseEdit.CreateInverse(session,purchaseResult,Guid.NewGuid());
        var purchaseUndoResult=ExecutePurchase(purchaseUndo,originalPlan);
        CheckOriginalPurchase();
        var purchaseRedo=purchaseUndo.CreateInverse(session,purchaseUndoResult,Guid.NewGuid());
        var purchaseRedoResult=ExecutePurchase(purchaseRedo,21.25m);
        _=ExecutePurchase(purchaseRedo.CreateInverse(session,purchaseRedoResult,Guid.NewGuid()),originalPlan);
        CheckOriginalPurchase();
        Pass("s1_schema32_single_purchase_price_preserves_client_basis_and_exact_history");

        // A standalone KP quantity edit must update both sales and cost
        // projections, independently of any simultaneous price change.
        var quantityBefore=snapshot;
        SqlScopedNumericCell ReadQuantity() => SqlScopedNumericCell.From(
            SqlPurchasePriceOriginal.CaptureOwnedSchema32(cs,nonce,
                [((long)contract,target)],SqlPositionNumericField.Quantity)[0]);
        var quantityOriginal=ReadQuantity();
        var quantityEdit=SqlPurchasePriceKeyCommand.CreateOwnedLogical(nonce,quantityOriginal,
            Guid.NewGuid(),session,"7.25",requireInEstimate:true);
        SqlWriteExecutionResult ExecuteQuantity(SqlPurchasePriceKeyCommand command,decimal expected)
        {
            var result=ExecutePrice(command);
            var actual=snapshot.Summary.Rows.Single(r=>r.Id==target);
            var prior=quantityBefore.Summary.Rows.Single(r=>r.Id==target);
            Check(snapshot.HasExactClientBasis && actual.Qty==expected &&
                actual.UPrice==prior.UPrice && actual.UCost==prior.UCost &&
                actual.Plan==prior.Plan && actual.FactPrice==prior.FactPrice &&
                actual.MSell==decimal.Round(expected*prior.UPrice,2) &&
                actual.MCost==decimal.Round(prior.ComponentCost+
                    (prior.UCost is { } cost?expected*cost:0m),2) &&
                ReferenceEquals(quantityBefore.Summary.Rows.Single(r=>r.Id==second),
                    snapshot.Summary.Rows.Single(r=>r.Id==second)),
                "Quantity edit lost financial contributions or changed an independent row.");
            return result;
        }
        void CheckOriginalQuantity()
        {
            var restored=ReadQuantity();
            Check(restored.Value.Equals(quantityOriginal.Value) &&
                restored.FormulaEvidence.Equals(quantityOriginal.FormulaEvidence) &&
                snapshot.Summary.Rows.SequenceEqual(quantityBefore.Summary.Rows) &&
                snapshot.Summary.DocumentTotals==quantityBefore.Summary.DocumentTotals &&
                snapshot.Amounts.Amounts==quantityBefore.Amounts.Amounts &&
                snapshot.Totals.Lines.SequenceEqual(quantityBefore.Totals.Lines) &&
                (snapshot.Totals with { Lines=quantityBefore.Totals.Lines })==quantityBefore.Totals,
                "Quantity inverse did not restore native original and financial totals.");
        }
        var originalQty=quantityBefore.Summary.Rows.Single(r=>r.Id==target).Qty;
        var quantityResult=ExecuteQuantity(quantityEdit,7.25m);
        var quantityUndo=quantityEdit.CreateInverse(session,quantityResult,Guid.NewGuid());
        var quantityUndoResult=ExecuteQuantity(quantityUndo,originalQty);
        CheckOriginalQuantity();
        var quantityRedo=quantityUndo.CreateInverse(session,quantityUndoResult,Guid.NewGuid());
        var quantityRedoResult=ExecuteQuantity(quantityRedo,7.25m);
        _=ExecuteQuantity(quantityRedo.CreateInverse(session,quantityRedoResult,Guid.NewGuid()),originalQty);
        CheckOriginalQuantity();
        Pass("s1_schema32_single_kp_quantity_exact_financial_delta_and_history");

        Numeric(target,SqlPositionNumericField.SalePrice,"100000000000",peer);
        Check(Publish().ClientCalculation==SqlClientCalculation.FullNumericRead && !snapshot.HasExactClientBasis,
            "Out-of-proof contribution used incremental sum.");
        Numeric(target,SqlPositionNumericField.SalePrice,"61.25",session);
        Check(Publish().ClientCalculation==SqlClientCalculation.FullNumericRead && snapshot.HasExactClientBasis,
            "Canonical fallback did not rebuild exact basis.");
        Numeric(target,SqlPositionNumericField.WorkPrice,"19.25",peer);
        Check(Publish().ClientCalculation==SqlClientCalculation.ExactDelta,"Recovered exact basis not reused.");
        Pass("s1_schema32_financial_precision_fallback_rebuilds_exact_client_basis");

        // A separate percent-mode contract uses exactly the canonical SMR rules.
        var percent=Capture(percentContract);
        var percentGate=new SqlNoteFeedPublicationGate(percent.View,percent.Cursor);
        Article(percentContract,SqlTotalsArticle.SmrPercent,18m,peer);
        var changed=Await(percent.ReadNextOwnedSchema32Async(cs,nonce,percentGate.TryBegin()!));
        var percentNext=changed.Next??throw new Exception("Percent-mode refresh refused.");
        Check(changed.ClientCalculation==SqlClientCalculation.ExactDelta && percentGate.ConfirmPublished(changed.Readback),
            "Percent-mode exact repricing failed.");
        Check(percentNext.Summary.DocumentTotals is { } percentTotals &&
            percentTotals.Smr==GmcSmeta.Core.Money.Round2(percentTotals.Materials*18m/100m) &&
            ReferenceEquals(percent.Summary.Rows,percentNext.Summary.Rows) &&
            ReferenceEquals(percent.Summary.Systems,percentNext.Summary.Systems),
            "Percent repricing must use canonical rounded material sales and preserve the root projection.");
        CompareFull(percentNext);
        percentGate.Close();
        // Other-contract article event is ignored by the main document.
        before=snapshot;
        Publish();
        Check(ReferenceEquals(before.Amounts,snapshot.Amounts) && ReferenceEquals(before.Totals,snapshot.Totals),
            "Other contract changed financial projection.");
        Pass("s1_schema32_financial_percent_mode_and_other_contract_independence");

        Article(contract,SqlTotalsArticle.OtherCost,32m,session);
        Article(contract,SqlTotalsArticle.ReserveCost,33m,peer);
        var partial=Poll(1);
        Check(partial.Next is null && partial.Readback.State==SqlNoteFeedRefreshState.RequiresResync &&
            gate.Reject(partial.Readback) && ReferenceEquals(gate.Cursor,snapshot.Cursor),
            "Incomplete monetary window was published.");
        gate.Close();
        snapshot=Capture(contract);
        gate=new SqlNoteFeedPublicationGate(snapshot.View,snapshot.Cursor);
        CompareFull(snapshot);
        Pass("s1_schema32_financial_partial_window_requires_coherent_rebootstrap");
        return new(outcomes.ToArray(),snapshot,gate);
    }
}
