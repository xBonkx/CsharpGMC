using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>Owned synthetic direct financial fields only. Does not certify
/// computed totals, linked agreements, creating procurement rows or WPF.</summary>
internal static class SqlSchema32FinancialFieldsChecks
{
    internal sealed record RecoveryPair(SqlWriteIntent ConfirmedIntent, SqlWriteIntent DelayedIntent, ISqlWriteAdapter DelayedAdapter);
    internal sealed record Result(string[] Outcomes, RecoveryPair[] Recovery);

    internal static Result Run(string cs, string nonce, Guid epoch, Guid session, Guid peer,
        int contract, long row, int linkedContract, long linkedRow, int signedContract, long signedRow, int percentContract)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(cs,nonce);
        var outcomes = new List<string>();
        var day = new DateTime(2026,12,14);
        var id = row+400;
        void Check(bool condition,string message) { if (!condition) throw new InvalidOperationException(message); }
        void Pass(string name) { outcomes.Add(name); Console.WriteLine("PASS "+name); }
        void Refuse<T>(Action action) where T:Exception
        {
            try { action(); } catch(T) { return; }
            throw new Exception("Ineligible financial operation accepted.");
        }
        SqlProcurementFieldOriginal P(long position,SqlProcurementField field,int? doc=null) =>
            SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,[((long)(doc??contract),position)],field)[0];
        SqlTotalsArticleOriginal A(int? doc=null) =>
            SqlTotalsArticleOriginal.CaptureOwnedSchema32Async(cs,nonce,doc??contract)
                .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlProcurementFieldCommand Proc(SqlProcurementFieldOriginal original,string input,Guid? owner=null) =>
            SqlProcurementFieldCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),owner??session,input,day);
        SqlTotalsArticleCommand Article(SqlTotalsArticleOriginal original,SqlTotalsArticle field,decimal? value,Guid? owner=null) =>
            SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,original,Guid.NewGuid(),owner??session,
                new Dictionary<SqlTotalsArticle,decimal?>{[field]=value});
        SqlWriteExecutionResult Execute(SqlWriteIntent intent,ISqlWriteAdapter adapter) => SqlWriteExecutor.Execute(cs,intent,adapter);
        SqlWriteExecutionResult Applied(SqlWriteIntent intent,ISqlWriteAdapter adapter)
        {
            var result=Execute(intent,adapter);
            Check(SqlWriteReceipt.IsConfirmed(intent.ClientSessionId,intent,result),
                "Financial write failed: "+result.ErrorType+"/"+result.SqlErrorNumber);
            return result;
        }
        SqlWriteExecutionResult SaveP(SqlProcurementFieldCommand cmd) => Applied(cmd.Intent,cmd);
        SqlWriteExecutionResult SaveA(SqlTotalsArticleCommand cmd) => Applied(cmd.Intent,cmd);
        void SetP(SqlProcurementField field,string input) => SaveP(Proc(P(id,field),input,peer));
        void SetA(SqlTotalsArticle field,decimal? amount) => SaveA(Article(A(),field,amount,peer));
        void PV(SqlProcurementField field,object? value) => Check(P(id,field).Value.Equals(SqlWriteValue.From(value)),"Procurement mismatch: "+field);
        void AV(SqlTotalsArticle field,object? value,int? doc=null) => Check(A(doc).Value(field).Equals(SqlWriteValue.From(value)),"Article mismatch: "+field);
        var original=P(id,SqlProcurementField.FactCost);
        var disabledP=Proc(original,"10");
        var aOriginal=A();
        var disabledA=Article(aOriginal,SqlTotalsArticle.TransportCost,10m);
        Check(Execute(disabledP.Intent,disabledP).State==SqlWriteExecutionState.Rejected &&
            Execute(disabledA.Intent,disabledA).State==SqlWriteExecutionState.Rejected,"Disabled financial kinds wrote data.");
        Refuse<ArgumentException>(()=>SqlProcurementFieldCommand.Create(original,Guid.NewGuid(),session,"10",day));
        Refuse<ArgumentException>(()=>SqlTotalsArticleCommand.Create(aOriginal,Guid.NewGuid(),session,new Dictionary<SqlTotalsArticle,decimal?>{[SqlTotalsArticle.PnrCost]=1m}));
        Refuse<SqlWriteDependencyException>(()=>P(row+399,SqlProcurementField.Note));
        Refuse<SqlWriteDependencyException>(()=>P(linkedRow+400,SqlProcurementField.FactCost,linkedContract));
        Refuse<SqlWriteDependencyException>(()=>P(signedRow+400,SqlProcurementField.FactCost,signedContract));
        Refuse<SqlWriteDependencyException>(()=>A(linkedContract));
        Pass("s1_schema32_financial_disabled_legacy_linked_missing_and_signed_procurement_refused");

        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            SqlWriteScopeLocks.Acquire(conn,tx,new([new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Exclusive)]));
            using var enable=new SqlCommand("""
                UPDATE dbo.gmc_write_adapters SET enabled=1 WHERE protocol_version=2 AND enabled=0
                AND kind IN (N'fixture32_procurement_fields',N'fixture32_totals_articles');
                """,conn,tx);
            Check(enable.ExecuteNonQuery()==2,"Exact financial fixture enable failed.");
            tx.Commit();
        }
        var screen=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,contract)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(screen.Cursor.ProtocolEpoch==epoch && screen.Snapshot.Revision=="" && screen.Snapshot.CanWrite &&
            screen.Snapshot.WriteBaseline is null &&
            screen.Snapshot.Rows.Any(r=>r.PositionId==id) &&
            screen.Originals.TryGetValue((id,SqlProcurementField.FactCost),out var displayedCost) &&
            displayedCost.SameEvidence(original) &&
            !screen.Originals.ContainsKey((row+399,SqlProcurementField.Note)),
            "Full procurement projection lost native displayed evidence or fabricated missing original.");
        var historyRow=screen.Snapshot.Rows.Single(r=>r.PositionId==id);
        var history=SqlServerProcurement.ReadMovementHistoryOwnedSchema32Async(cs,nonce,contract,historyRow,screen.Cursor)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var legacyHistory=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlServerProcurement.MovementsForPosition(conn,contract,id,ct,tx),default)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(history.Rows.SequenceEqual(legacyHistory),"Batched movement history differs from shared standalone reader.");
        Check(history.Cursor.IsCompletedContinuationOf(screen.Cursor),"Movement history lost snapshot continuity.");
        Refuse<SqlWriteDependencyException>(()=>SqlServerProcurement.ReadMovementHistoryOwnedSchema32Async(
            cs,nonce,contract,historyRow with { Qty=historyRow.Qty+1m },screen.Cursor)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult());
        Refuse<SqlWriteDependencyException>(()=>SqlServerProcurement.ReadMovementHistoryOwnedSchema32Async(
            cs,nonce,linkedContract,historyRow,screen.Cursor)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult());
        Pass("s1_schema32_procurement_history_batch_parity_and_stale_refusal");

        var multiBasis=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,percentContract)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var multiIds=multiBasis.Originals.Values.Where(o=>o.Field==SqlProcurementField.Note)
            .Select(o=>o.PositionId).Order().ToArray();
        Check(multiIds.Length==257,"Missing exact two-chunk procurement fixture.");
        var multiDelta=SqlServerProcurement.ReadBuyDeltaOwnedSchema32Async(cs,nonce,percentContract,multiIds,
            multiBasis.Cursor,multiBasis.Snapshot.Day).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(multiDelta is not null && multiDelta.Rows.Count==257 &&
            multiDelta.Originals.Count==257*SqlProcurementFeedProjection.FieldGroups.Count &&
            multiDelta.Originals.All(o=>multiBasis.Originals[(o.PositionId,o.Field)].SameEvidence(o)),
            "Two-chunk procurement readback lost exact originals.");
        var multiMerged=SqlServerProcurement.TryMergeOwnedBuyDelta(multiBasis,multiDelta!) ??
            throw new InvalidOperationException("Complete two-chunk procurement readback refused.");
        Check(ReferenceEquals(multiMerged.Cursor,multiBasis.Cursor),
            "Partial readback advanced full-list cursor.");
        var missingLate=multiIds[..^1].Append(long.MaxValue).ToArray();
        Check(SqlServerProcurement.ReadBuyDeltaOwnedSchema32Async(cs,nonce,percentContract,missingLate,
            multiBasis.Cursor,multiBasis.Snapshot.Day).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult() is null,
            "Missing last chunk published a partial procurement readback.");
        Pass("s1_schema32_procurement_sparse_multichunk_exact_or_no_result");
        // Force two bounded document batches in the same owned Snapshot.
        // Missing high IDs are deliberately synthetic: no fixture writes.
        var rulesParity=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var sample=new[]{contract,linkedContract};
            var selection=sample.Concat(Enumerable.Range(int.MaxValue-ContractReadScope.BatchSize,ContractReadScope.BatchSize)).ToArray();
            var expected=GmcSmeta.Core.Domain.Totals.ReadSelected(conn,sample,ct,tx,32);
            var actual=GmcSmeta.Core.Domain.Totals.ReadSelected(conn,selection,ct,tx,32);
            var expectedFinance=GmcSmeta.Core.Domain.FinanceReader.ReadSelected(conn,sample,out var expectedTotals,ct,tx,32);
            var actualFinance=GmcSmeta.Core.Domain.FinanceReader.ReadSelected(conn,selection,out var actualTotals,ct,tx,32);
            var first=GmcSmeta.Core.Domain.Totals.ReadSqlBatch(conn,new ContractReadScope([contract]),out var rules,
                rehearsalSchema:32,token:ct,transaction:tx);
            var second=GmcSmeta.Core.Domain.Totals.ReadSqlBatch(conn,new ContractReadScope([linkedContract]),out var reused,
                rehearsalSchema:32,token:ct,transaction:tx,knownSnapshotRules:rules);
            return expected.Count==2 && first.Count==1 && second.Count==1 && ReferenceEquals(rules,reused) &&
                first.Concat(second).OrderBy(t=>t.Id).SequenceEqual(expected) &&
                actual.SequenceEqual(expected) && actualTotals.SequenceEqual(expectedTotals) &&
                expectedFinance.OrderBy(p=>p.Key).SequenceEqual(actualFinance.OrderBy(p=>p.Key));
        },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(rulesParity,"Snapshot tag reuse changed totals, finance or document order.");
        Refuse<InvalidOperationException>(()=>GmcSmeta.Core.Domain.Totals.ReadSqlBatch(null!,null,out _,
            knownSnapshotRules:new GmcSmeta.Core.Domain.TagRules()));
        Pass("s1_schema32_totals_finance_snapshot_rules_parity");
        var linkedScreen=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,linkedContract)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(linkedScreen.Snapshot.Rows.Count>0 && linkedScreen.Originals.Count==0 && !linkedScreen.Snapshot.CanWrite,
            "Linked procurement view gained unsupported write originals.");
        var linkedIdle=SqlServerProcurement.RefreshBuySnapshotOwnedSchema32Async(cs,nonce,linkedContract,
            linkedScreen,linkedScreen.Cursor,default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(linkedIdle.Delta is { Rows.Count:0 } &&
            ReferenceEquals(linkedIdle.Snapshot.Snapshot.Rows,linkedScreen.Snapshot.Rows) &&
            linkedIdle.Snapshot.Originals.Count==0 && !linkedIdle.Snapshot.Snapshot.CanWrite,
            "Idle read-only procurement unnecessarily rebuilt its snapshot or gained write admission.");
        // Legal main and annex share a real agreement and a base relation.
        // Read exact native originals from the displayed full screen, then
        // change one document while a stale independent input exists on the other.
        var legal = SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT c.id,p.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=sy.id
                WHERE c.name IN(N'S1 procurement main',N'S1 procurement annex')
                    AND p.name=N'Procurement legal equipment' ORDER BY c.id
                """,conn,tx);
            using var reader=cmd.ExecuteReader();
            var ids=new List<(int Document,long Position)>();
            while(reader.Read()) ids.Add((SqlInteger.ReadInt32(reader,0),SqlInteger.ReadInt64(reader,1)));
            return ids.ToArray();
        },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(legal.Length==2,"Legal procurement seed missing.");
        var mainBuy=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,legal[0].Document)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var annexBuy=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,legal[1].Document)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var mainCost=mainBuy.Originals[(legal[0].Position,SqlProcurementField.FactCost)];
        var annexNote=annexBuy.Originals[(legal[1].Position,SqlProcurementField.Note)];
        Check(mainCost.LegalOwner?.Kind=="main" && annexNote.LegalOwner?.Kind=="dop" &&
            annexNote.LegalOwner.BaseContractId==legal[0].Document &&
            annexNote.LegalOwner.AgreementId==mainCost.LegalOwner.AgreementId &&
            mainCost.SameEvidence(P(legal[0].Position,SqlProcurementField.FactCost,legal[0].Document)),
            "Legal screen or native scalar ownership proof differs.");
        var ownMain=Proc(mainCost,"42");
        SaveP(Proc(annexNote,"peer annex",peer));
        var mainAck=SaveP(ownMain);
        SaveP(ownMain.CreateInverse(session,mainAck,Guid.NewGuid()));
        Check(P(legal[0].Position,SqlProcurementField.FactCost,legal[0].Document).Value.Equals(mainCost.Value) &&
            Equals(P(legal[1].Position,SqlProcurementField.Note,legal[1].Document).Value.Value,"peer annex"),
            "Legal procurement undo touched another document.");
        Pass("s1_schema32_procurement_legal_main_annex_own_history");

        // Explicit legal article originals are not a widened plain-KP
        // capability. The canonical Totals read and the write original
        // belong to one Snapshot; legal amounts on distinct documents
        // preserve each other's independent edits and exact inverse.
        SqlTotalsArticleOriginal LegalArticles(int doc) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,doc,
                    doc==legal[1].Document?"dop":"main",ct),default)
                .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var legalMainArticles=LegalArticles(legal[0].Document);
        var legalAnnexArticles=LegalArticles(legal[1].Document);
        Check(legalMainArticles.LegalOwner?.Kind=="main" &&
            legalAnnexArticles.LegalOwner?.BaseContractId==legal[0].Document &&
            legalAnnexArticles.LegalOwner?.AgreementId==legalMainArticles.LegalOwner?.AgreementId,
            "Direct article ownership is not exact.");
        Refuse<SqlWriteDependencyException>(()=>A(legal[0].Document));
        Refuse<SqlWriteDependencyException>(()=>LegalArticles(linkedContract));
        // Explicit direct ownership admits the independent KP linked to an
        // agreement; the original KP-only numeric/mode readers remain narrow.
        SqlTotalsArticleOriginal LinkedArticles()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,linkedContract,"kp",ct),default)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var linkedArticleBasis=LinkedArticles();
        Check(linkedArticleBasis.ExtendedOwner && !linkedArticleBasis.StageGroup &&
            linkedArticleBasis.LegalOwner is { Kind:"kp", AgreementId:not null },
            "Linked KP lost exact agreement ownership.");
        var linkedArticle=Article(linkedArticleBasis,SqlTotalsArticle.PnrAmount,18.75m);
        var linkedArticleAck=SaveA(linkedArticle);
        Check(LinkedArticles().Value(SqlTotalsArticle.PnrAmount).Equals(SqlWriteValue.From(18.75d)),
            "Linked KP article did not save its own amount.");
        SaveA(linkedArticle.CreateInverse(session,linkedArticleAck,Guid.NewGuid()));
        Check(LinkedArticles().Value(SqlTotalsArticle.PnrAmount).Equals(linkedArticleBasis.Value(SqlTotalsArticle.PnrAmount)),
            "Linked KP article inverse lost native value.");
        Refuse<SqlWriteDependencyException>(()=>A(linkedContract));
        var ownLegalCost=Article(legalMainArticles,SqlTotalsArticle.PnrCost,42.5m);
        var peerLegalCost=Article(legalAnnexArticles,SqlTotalsArticle.PnrCost,17.5m,peer);
        SaveA(peerLegalCost);
        var ownLegalCostAck=SaveA(ownLegalCost);
        var legalCostUndo=ownLegalCost.CreateInverse(session,ownLegalCostAck,Guid.NewGuid());
        var legalCostUndone=SaveA(legalCostUndo);
        Check(LegalArticles(legal[0].Document).Value(SqlTotalsArticle.PnrCost)
                .Equals(legalMainArticles.Value(SqlTotalsArticle.PnrCost)) &&
            LegalArticles(legal[1].Document).Value(SqlTotalsArticle.PnrCost).Equals(SqlWriteValue.From(17.5d)),
            "Legal direct cost inverse touched another document.");
        var legalCostRedo=legalCostUndo.CreateInverse(session,legalCostUndone,Guid.NewGuid());
        var legalCostRedone=SaveA(legalCostRedo);
        Check(LegalArticles(legal[0].Document).Value(SqlTotalsArticle.PnrCost).Equals(SqlWriteValue.From(42.5d)),
            "Legal direct cost redo lost native value.");
        SaveA(legalCostRedo.CreateInverse(session,legalCostRedone,Guid.NewGuid()));
        // Compare original client articles independently: the same field on
        // a peer annex must not prevent a write to the main contract.
        Check(!legalMainArticles.LegalHasActs && !legalAnnexArticles.LegalHasActs,
            "Unstaged direct-article fixture unexpectedly owns acts.");
        var ownLegalSale=Article(legalMainArticles,SqlTotalsArticle.PnrAmount,45m);
        var peerLegalSale=Article(legalAnnexArticles,SqlTotalsArticle.PnrAmount,18m,peer);
        Check(!SqlWriteExecutor.Prepare(ownLegalSale.Intent,ownLegalSale).DomainScope.ConflictsWith(
            SqlWriteExecutor.Prepare(peerLegalSale.Intent,peerLegalSale).DomainScope),
            "Independent legal client articles have conflicting logical lock scopes.");
        var peerLegalSaleAck=SaveA(peerLegalSale);
        var ownLegalSaleAck=SaveA(ownLegalSale);
        Check(LegalArticles(legal[0].Document).Value(SqlTotalsArticle.PnrAmount).Equals(SqlWriteValue.From(45d)) &&
            LegalArticles(legal[1].Document).Value(SqlTotalsArticle.PnrAmount).Equals(SqlWriteValue.From(18d)),
            "Legal direct sale lost independent annex value.");
        var staleLegalSale=Article(legalMainArticles,SqlTotalsArticle.PnrAmount,99m,peer);
        Check(Execute(staleLegalSale.Intent,staleLegalSale).State==SqlWriteExecutionState.Rejected,
            "Stale legal article overwrote a confirmed client sum.");
        SaveA(ownLegalSale.CreateInverse(session,ownLegalSaleAck,Guid.NewGuid()));
        Check(LegalArticles(legal[0].Document).Value(SqlTotalsArticle.PnrAmount)
                .Equals(legalMainArticles.Value(SqlTotalsArticle.PnrAmount)) &&
            LegalArticles(legal[1].Document).Value(SqlTotalsArticle.PnrAmount).Equals(SqlWriteValue.From(18d)),
            "Legal client inverse touched peer annex.");
        SaveA(peerLegalSale.CreateInverse(peer,peerLegalSaleAck,Guid.NewGuid()));
        var peerLegalCostConfirmed=SqlWriteExecutor.ReconcileOwnedSchema32(cs,nonce,peerLegalCost.Intent);
        SaveA(peerLegalCost.CreateInverse(peer,peerLegalCostConfirmed,Guid.NewGuid()));

        // Existing legal acts are historical sums, not copies of today's
        // contract articles. Use the already seeded linked KS main/annex
        // with a signed act and a draft in the annex.
        var linkedKs=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT b.id,c.id FROM dbo.contracts c JOIN dbo.contracts b ON b.id=c.base_contract_id
                WHERE c.name=N'S1 linked KS annex'
                """,conn,tx);
            using var r=cmd.ExecuteReader();
            Check(r.Read(),"Missing linked KS article fixture.");
            var ids=(Main:SqlInteger.ReadInt32(r,0),Annex:SqlInteger.ReadInt32(r,1));
            Check(!r.Read(),"Ambiguous linked KS article fixture.");
            return ids;
        },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        // A genuine complete Estimate Snapshot with native own KS lines
        // can lend the immutable graph only to the same Summary checkpoint.
        foreach(var doc in new[]{linkedKs.Main,linkedKs.Annex})
        {
            var retained=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct);
                var graph=SqlFinancialGraphOriginal.Capture(conn,tx,doc,nonce,allowNumberedMainPrice:true,estimateCells:true,token:ct);
                Check(graph.Graph.HasCompleteNativeSnapshot && graph.Graph.HasLinkedWarmTerms &&
                    graph.Graph.Cells.Keys.Any(k=>k.Entity==SqlWriteEntity.ActLine),
                    "Linked KS retained graph is not a complete native Snapshot.");
                return new SqlFinancialGraphOriginal.UnchangedSummarySource(graph,checkpoint.Cursor,checkpoint.EnabledKinds);
            },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
            var reused=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var checkpoint=SqlFeedSnapshot.CaptureOwnedProjectionCheckpoint(conn,tx,ct,displayed:retained.Cursor);
                var warm=SqlFinancialGraphOriginal.TryCaptureUnchangedNativeSummary(conn,tx,nonce,doc,checkpoint,
                    retained,planRequired:true,summaryPlans:null,ct);
                var cold=SqlFinancialGraphOriginal.Capture(conn,tx,doc,nonce,token:ct);
                var plan=SqlFinancialGraphCommand.ReadSummaryPlanBasis(conn,tx,nonce,doc,checkpoint.Cursor.ProtocolEpoch,cold,ct);
                Check(warm?.Financial is { } financial && warm.Plan is { } planned &&
                    ReferenceEquals(financial.Graph,retained.Original.Graph) && ReferenceEquals(financial.Graph,planned.Graph) &&
                    financial.Identity==cold.Identity && planned.Identity==plan.Identity && planned.SummaryLink==plan.SummaryLink &&
                    !financial.EstimateCells && planned.EstimateCells && SqlLinkedFinancialGraph.Same(financial.Graph,cold.Graph),
                    "Warm legal Summary changed an independently admitted role or native graph.");
                return warm;
            },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
            Check(reused is not null,"Warm linked KS Summary repeated the cold graph.");
        }
        var ksBefore=ReadLegalFinance(linkedKs.Main,"main");
        var annexBefore=ReadLegalFinance(linkedKs.Annex,"dop");
        Check(ksBefore.Original.LegalHasActs && annexBefore.Original.LegalHasActs &&
            annexBefore.Acts.Any(a=>a.Signed) && annexBefore.Acts.Any(a=>!a.Signed),
            "Dependent act fixture is incomplete.");
        var mainPnr=Article(ksBefore.Original,SqlTotalsArticle.PnrAmount,66m);
        var annexTr=Article(annexBefore.Original,SqlTotalsArticle.TransportAmount,85m,peer);
        Check(!mainPnr.PrepareScope(mainPnr.Intent).ConflictsWith(annexTr.PrepareScope(annexTr.Intent)),
            "Direct articles of different legal documents acquired a shared exclusive group scope.");
        var annexTrAck=SaveA(annexTr);
        var mainPnrAck=SaveA(mainPnr);
        var mainAfter=ReadLegalFinance(linkedKs.Main,"main");
        var annexAfter=ReadLegalFinance(linkedKs.Annex,"dop");
        Check(mainAfter.Totals.Pnr==66m && annexAfter.Totals.Transport==85m &&
            mainAfter.NativeActs.SequenceEqual(ksBefore.NativeActs) &&
            annexAfter.NativeActs.SequenceEqual(annexBefore.NativeActs) &&
            mainAfter.Acts.SequenceEqual(ksBefore.Acts) && annexAfter.Acts.SequenceEqual(annexBefore.Acts),
            "Contract article edit modified saved KS amounts or failed to update canonical totals.");
        var percentEdit=Article(annexAfter.Original,SqlTotalsArticle.SmrPercent,25m,peer);
        var percentAck=SaveA(percentEdit);
        var percentAfter=ReadLegalFinance(linkedKs.Annex,"dop");
        Check(percentAfter.Totals.Smr==60m && percentAfter.Acts.SequenceEqual(annexBefore.Acts),
            "Legal percent repricing modified historical act totals.");
        SaveA(percentEdit.CreateInverse(peer,percentAck,Guid.NewGuid()));
        var mainInverse=mainPnr.CreateInverse(session,mainPnrAck,Guid.NewGuid());
        var mainInverseAck=SaveA(mainInverse);
        Check(ReadLegalFinance(linkedKs.Main,"main").Totals==ksBefore.Totals &&
            ReadLegalFinance(linkedKs.Annex,"dop").Totals.Transport==85m,
            "Direct legal article undo touched annex money.");
        var mainRedo=mainInverse.CreateInverse(session,mainInverseAck,Guid.NewGuid());
        var mainRedoAck=SaveA(mainRedo);
        SaveA(mainRedo.CreateInverse(session,mainRedoAck,Guid.NewGuid()));
        SaveA(annexTr.CreateInverse(peer,annexTrAck,Guid.NewGuid()));
        Check(ReadLegalFinance(linkedKs.Main,"main").Totals==ksBefore.Totals &&
            ReadLegalFinance(linkedKs.Annex,"dop").Totals==annexBefore.Totals,
            "Legal article history did not restore original canonical totals.");

        // Inject a change to an already signed act from a contract audit
        // trigger after ordinary admission. The adapter must reject it and
        // the transaction must leave both the estimate and act intact.
        var dependentFault=Article(ReadLegalFinance(linkedKs.Annex,"dop").Original,
            SqlTotalsArticle.TransportAmount,91m);
        var dependentPrepared=SqlWriteExecutor.Prepare(dependentFault.Intent,dependentFault);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        {
            using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,dependentPrepared.ExecutionScope,dependentPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Dependent audit fault requires a fresh operation.");
            var docLiteral=linkedKs.Annex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_legal_article_audit ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE a SET pnr_amount=COALESCE(a.pnr_amount,0)+1 FROM dbo.acts a
                    WHERE a.contract_id={docLiteral} AND a.signed=1 AND EXISTS(
                        SELECT 1 FROM inserted i WHERE i.contract_id=a.contract_id AND i.entity=N'contract');
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=dependentFault.Apply(conn,fault,dependentFault.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Dependent act amounts or discount changed during direct article write.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Dependent act amount mutation was accepted after audit.");
        }
        Check(ReadLegalFinance(linkedKs.Annex,"dop").NativeActs.SequenceEqual(annexBefore.NativeActs) &&
            ReadLegalFinance(linkedKs.Annex,"dop").Totals==annexBefore.Totals,
            "Faulted legal article left a dependent amount or contract sum changed.");
        var retryDependent=SaveA(dependentFault);
        Check(!retryDependent.AlreadyRecorded,"Faulted legal article left a receipt.");
        SaveA(dependentFault.CreateInverse(session,retryDependent,Guid.NewGuid()));

        // Reuse the linked legal fixture. Every special-form mutation and
        // fault is rolled back, so subsequent KS tests see the original data.
        foreach(var form in new[]{"dns","r4"})
        {
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var agreement=annexBefore.Original.LegalOwner!.AgreementId!.Value;
            var driftOperation=Guid.NewGuid();
            var drift=new SqlWriteIntent(driftOperation,peer,SqlTotalsArticleCommand.FixtureKind,
                [new(new(SqlWriteEntity.Contract,linkedKs.Annex,"fixture_drift"),
                    SqlWriteValue.From(null),SqlWriteValue.From(true))],protocolEpoch:epoch);
            SqlWriteScopeLocks.Acquire(conn,tx,new([
                new(SqlWriteScopeKey.ForOperation(driftOperation),SqlWriteLockMode.Exclusive),
                new(SqlWriteScopeKey.ForProtocol(),SqlWriteLockMode.Shared),
                new(new(SqlWriteEntity.Contract,linkedKs.Annex,SqlWriteScopeRole.State),SqlWriteLockMode.Exclusive),
                new(new(SqlWriteEntity.Agreement,agreement,SqlWriteScopeRole.Aggregate),SqlWriteLockMode.Exclusive)
            ]));
            using(var admission=new SqlCommand{Connection=conn,Transaction=tx})
            {
                SqlWriteProtocolAdmission.AppendEnter(admission,drift,schema32FixtureNonce:nonce);
                admission.ExecuteNonQuery();
            }
            using(var changeForm=new SqlCommand("UPDATE dbo.contracts SET form=@form WHERE id=@id",conn,tx))
            {
                var formParameter=changeForm.Parameters.Add("@form",SqlDbType.NVarChar,16);
                changeForm.Parameters.Add("@id",SqlDbType.BigInt).Value=linkedKs.Annex;
                if(form=="dns")
                {
                    // Isolate padding from the KS-3 metadata exclusions below.
                    var draftId=annexBefore.Acts.First(a=>!a.Signed).Id;
                    var ordinary=SqlActChargeOriginal.Read(conn,tx,linkedKs.Annex,draftId,
                        SqlActChargeField.Pnr,allowExtras:true);
                    Check(ordinary.Identity.Form.Length==0,"Expected a native empty form before the padding probe.");
                    formParameter.Value=" ";
                    Check(changeForm.ExecuteNonQuery()==1,"Missing whitespace-form fixture.");
                    Refuse<SqlWriteDependencyException>(()=>SqlActChargeOriginal.Read(conn,tx,
                        linkedKs.Annex,draftId,SqlActChargeField.Pnr,allowExtras:true));
                }
                formParameter.Value=form;
                Check(changeForm.ExecuteNonQuery()==1,"Missing special-form fixture.");
            }
            var owner=annexBefore.Original.LegalOwner!;
            var openingKey=SqlServerKsContractScope.OpeningKey(owner.ObjectId,(owner.BaseNumber??owner.Number??"").Trim());
            var initialKey=SqlServerKsInitialCosts.Key(agreement);
            var marker=form=="dns"?openingKey:initialKey;
            var markerValue=form=="dns"?"{\"through\":\"2025-12-31\",\"gross_cents\":12345}":
                System.Text.Json.JsonSerializer.Serialize(new GmcSmeta.Core.Domain.Ks3InitialCosts(2026,123m,45m));
            var metadata=new Dictionary<string,string>
            {
                [marker]=markerValue,
                [SqlServerKsExplicitGroups.OrderKey(agreement)]="{}",
                [SqlServerKsExplicitGroups.Key(agreement)]=System.Text.Json.JsonSerializer.Serialize(GmcSmeta.Core.Domain.KsExplicitGroups.Empty)
            };
            if(form=="r4") metadata[SqlServerKsExplicitGroups.OptionalDeductionsKey(agreement)]=
                System.Text.Json.JsonSerializer.Serialize(annexBefore.Acts.Select(a=>a.Id).ToArray());
            foreach(var pair in metadata) SqlServerKsExplicitGroups.WriteMeta(conn,tx,pair.Key,pair.Value);
            SqlTotalsArticleOriginal Special()=>SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,linkedKs.Annex,"dop");
            var specialBefore=Special();
            var actsBefore=SqlServerActs.ActsOfVersion(conn,linkedKs.Annex,tx,32);
            var draft=actsBefore.First(a=>!a.Signed);
            // Do not accidentally enable the special-form KS charge writer.
            Refuse<SqlWriteDependencyException>(()=>SqlActChargeOriginal.Read(conn,tx,linkedKs.Annex,draft.Id,SqlActChargeField.Pnr));
            var specialEdit=Article(specialBefore,SqlTotalsArticle.TransportAmount,97.123456m);
            SqlWriteReceipt ApplySpecial(SqlTotalsArticleCommand command)
            {
                var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
                Check(SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,
                    "Special form test requires a fresh exact operation.");
                return command.Apply(conn,tx,command.Intent);
            }
            var specialReceipt=ApplySpecial(specialEdit);
            Check(specialBefore.Form.Equals(SqlWriteValue.From(form)) &&
                specialReceipt.Changes.Single().After.Equals(SqlWriteValue.From(97.123456d)) &&
                Special().Value(SqlTotalsArticle.TransportAmount).Equals(SqlWriteValue.From(97.123456d)) &&
                SqlServerActs.ActsOfVersion(conn,linkedKs.Annex,tx,32).SequenceEqual(actsBefore) &&
                metadata.All(p=>SqlServerKsExplicitGroups.ReadMeta(conn,tx,p.Key)==p.Value),
                "Special-form client article modified historical acts or KS storage.");
            // A trigger changing a protected marker must reject the entire
            // direct article command, even though its scalar receipt matches.
            var faultEdit=Article(Special(),SqlTotalsArticle.PnrAmount,98m);
            var docLiteral=linkedKs.Annex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var markerLiteral=marker.Replace("'","''",StringComparison.Ordinal);
            using(var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_special_article_audit ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.meta SET [value]=[value]+N' '
                    WHERE [key]=N'{markerLiteral}' AND EXISTS(
                        SELECT 1 FROM inserted i WHERE i.contract_id={docLiteral} AND i.entity=N'contract');
                END;
                """,conn,tx))
                trigger.ExecuteNonQuery();
            var refused=false;
            try { _=ApplySpecial(faultEdit); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="KS group storage changed during direct article write.")
            { refused=true; }
            finally { tx.Rollback(); }
            Check(refused,"Special-form KS metadata mutation was not rejected.");
        }
        Check(ReadLegalFinance(linkedKs.Annex,"dop").Original.SameIdentity(annexBefore.Original) &&
            ReadLegalFinance(linkedKs.Annex,"dop").Acts.SequenceEqual(annexBefore.Acts),
            "Rollback-only special form check left fixture changes.");

        (SqlTotalsArticleOriginal Original,GmcSmeta.Core.Domain.ContractTotals Totals,
            SqlContractDiscountCommand.ActRate[] NativeActs,List<SqlServerActs.ActInfo> Acts)
            ReadLegalFinance(int doc,string kind) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
            {
                var articles=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,doc,kind,ct);
                var (totals,_)=GmcSmeta.Core.Domain.Totals.ReadOneWithRules(conn,doc,ct,tx,32);
                var rates=SqlContractDiscountCommand.ReadRates(conn,tx,doc,ct);
                return (articles,totals??throw new InvalidOperationException("Missing legal totals."),
                    rates.Acts,SqlServerActs.ActsOfVersion(conn,doc,tx,32,ct));
            },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();


        var component=mainBuy.Snapshot.Rows.Single(r=>r.Name=="Procurement legal component");
        var extra=mainBuy.Snapshot.Rows.Single(r=>r.Name=="Procurement legal extra");
        var componentNote=mainBuy.Originals[(component.PositionId,SqlProcurementField.Note)];
        var extraCost=mainBuy.Originals[(extra.PositionId,SqlProcurementField.FactCost)];
        Check(componentNote.NativeParentId==legal[0].Position && componentNote.LegalOutOfKp==false &&
            extraCost.NativeParentId is null && extraCost.LegalOutOfKp==true &&
            componentNote.SameEvidence(P(component.PositionId,SqlProcurementField.Note,legal[0].Document)),
            "Existing legal component/extra did not capture native parent and outside flags.");
        var componentEdit=Proc(componentNote,"component note");
        var extraEdit=Proc(extraCost,"12.5",peer);
        SaveP(extraEdit);
        var componentAck=SaveP(componentEdit);
        SaveP(componentEdit.CreateInverse(session,componentAck,Guid.NewGuid()));
        Check(P(component.PositionId,SqlProcurementField.Note,legal[0].Document).SameEvidence(componentNote) &&
            Equals(P(extra.PositionId,SqlProcurementField.FactCost,legal[0].Document).Value.Value,12.5d),
            "Component undo touched existing extra procurement.");
        Pass("s1_schema32_procurement_existing_legal_component_and_extra_independent");

        // A linked source is still an existing physical procurement row.
        // The valid stage copy is not the selected row or a second write.
        var linkedLegalDocs=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT id FROM dbo.contracts WHERE name IN
                    (N'S1 procurement linked main',N'S1 procurement linked stage') ORDER BY id
                """,conn,tx);
            using var reader=cmd.ExecuteReader();
            var docs=new List<int>();
            while(reader.Read()) docs.Add(SqlInteger.ReadInt32(reader,0));
            return docs.ToArray();
        },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(linkedLegalDocs.Length==2,"Linked legal procurement fixtures missing.");
        var linkedLegal=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,linkedLegalDocs[0])
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var linkedStage=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,linkedLegalDocs[1])
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var linkedRoot=linkedLegal.Snapshot.Rows.Single(r=>r.Name=="Procurement linked valid root");
        var linkedComponent=linkedLegal.Snapshot.Rows.Single(r=>r.Name=="Procurement linked valid component");
        var invalidLink=linkedLegal.Snapshot.Rows.Single(r=>r.Name=="Procurement linked invalid root");
        Check(linkedLegal.Originals.Keys.Count(k=>k.PositionId==linkedRoot.PositionId)==11 &&
            linkedLegal.Originals.Keys.Count(k=>k.PositionId==linkedComponent.PositionId)==11 &&
            !linkedLegal.Originals.Keys.Any(k=>k.PositionId==invalidLink.PositionId) &&
            linkedStage.Originals.Count==0,
            "Linked source admission lost valid originals or admitted invalid/derived copies.");
        Refuse<SqlWriteDependencyException>(()=>P(invalidLink.PositionId,SqlProcurementField.Note,linkedLegalDocs[0]));
        var linkedRootNote=linkedLegal.Originals[(linkedRoot.PositionId,SqlProcurementField.Note)];
        var linkedComponentCost=linkedLegal.Originals[(linkedComponent.PositionId,SqlProcurementField.FactCost)];
        Check(linkedRootNote.SameEvidence(P(linkedRoot.PositionId,SqlProcurementField.Note,linkedLegalDocs[0])) &&
            linkedComponentCost.SameEvidence(P(linkedComponent.PositionId,SqlProcurementField.FactCost,linkedLegalDocs[0])),
            "Source screen and strict original disagree.");
        var linkedOwn=Proc(linkedRootNote,"source procurement note");
        SaveP(Proc(linkedComponentCost,"21.125",peer));
        var linkedAck=SaveP(linkedOwn);
        SaveP(linkedOwn.CreateInverse(session,linkedAck,Guid.NewGuid()));
        var stageAfter=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,linkedLegalDocs[1])
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(P(linkedRoot.PositionId,SqlProcurementField.Note,linkedLegalDocs[0]).SameEvidence(linkedRootNote) &&
            Equals(P(linkedComponent.PositionId,SqlProcurementField.FactCost,linkedLegalDocs[0]).Value.Value,21.125d) &&
            stageAfter.Snapshot.Rows.Count==linkedStage.Snapshot.Rows.Count &&
            linkedStage.Snapshot.Rows.Zip(stageAfter.Snapshot.Rows,(before,after)=>
                before.Flags.SequenceEqual(after.Flags) && (before with { Flags=after.Flags })==after).All(same=>same),
            "Source receipt/inverse changed a peer component or a stage copy.");
        Pass("s1_schema32_procurement_legal_stage_source_exact_independent");

        var migrated=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT id,name FROM dbo.contracts WHERE name LIKE N'S1 procurement AGR10%' AND kind<>N'kp'
                ORDER BY id
                """,conn,tx);
            using var reader=cmd.ExecuteReader();
            var docs=new List<(int Id,string Name)>();
            while(reader.Read()) docs.Add((SqlInteger.ReadInt32(reader,0),reader.GetString(1)));
            return docs.ToArray();
        },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(migrated.Length==4,"AGR10 procurement fixtures missing.");
        foreach(var doc in migrated)
        {
            var view=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,doc.Id)
                .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
            var item=view.Snapshot.Rows.Single(r=>r.Name=="AGR10 existing procurement");
            if(doc.Name.EndsWith("unproved DS",StringComparison.Ordinal))
            {
                Check(view.Originals.Count==0,"Unproved historic base admitted.");
                Refuse<SqlWriteDependencyException>(()=>P(item.PositionId,SqlProcurementField.Note,doc.Id));
                continue;
            }
            Check(view.Originals.Count==11,"Approved AGR10 existing row lost field admission.");
            var note=view.Originals[(item.PositionId,SqlProcurementField.Note)];
            Check(note.SameEvidence(P(item.PositionId,SqlProcurementField.Note,doc.Id)) &&
                note.LegalOwner?.AgreementId is not null &&
                (doc.Name.EndsWith("KP base",StringComparison.Ordinal)
                    ? note.LegalBase is { Kind:"kp", AgreementId:null }
                    : note.LegalOwner.BaseContractId is null && note.LegalBase is null),
                "AGR10 original inferred a base or agreement instead of reading its exact native relation.");
            var change=Proc(note,"AGR10 procurement independent");
            var result=SaveP(change);
            SaveP(change.CreateInverse(session,result,Guid.NewGuid()));
            Check(P(item.PositionId,SqlProcurementField.Note,doc.Id).SameEvidence(note),
                "AGR10 own inverse changed the original legal identity.");
        }
        Pass("s1_schema32_procurement_agr10_multiple_applications_and_historic_ds");
        var cost=Proc(screen.Originals[(id,SqlProcurementField.FactCost)],"123.5");
        SetP(SqlProcurementField.Note,"foreign note");
        SetP(SqlProcurementField.InvoiceRef,"INV-1");
        var ack=SaveP(cost);
        var costUndo=cost.CreateInverse(session,ack,Guid.NewGuid());
        var undone=SaveP(costUndo);
        PV(SqlProcurementField.FactCost,original.Value.Value);
        PV(SqlProcurementField.Note,"foreign note");
        PV(SqlProcurementField.InvoiceRef,"INV-1");
        var costRedo=costUndo.CreateInverse(session,undone,Guid.NewGuid());
        SaveP(costRedo);
        PV(SqlProcurementField.FactCost,123.5d);
        Pass("s1_schema32_procurement_cost_own_history_preserves_note_invoice");

        var materialFactBefore=P(id,SqlProcurementField.FactCost);
        var materialFactFault=SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(nonce,
            materialFactBefore,Guid.NewGuid(),session,"124.25");
        var materialFactPrepared=SqlWriteExecutor.Prepare(materialFactFault.Intent,materialFactFault);
        using(var factConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var factTx=factConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(factConn,factTx,nonce);
            var prior=SqlWritePreparation.Read(factConn,factTx,materialFactPrepared.ExecutionScope,
                materialFactFault.Intent,admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Material fact fault needs a fresh operation.");
            materialFactFault.Validate(factConn,factTx,materialFactFault.Intent);
            using var trigger=new SqlCommand(FormattableString.Invariant($"""
                CREATE TRIGGER dbo.s1_fixture_material_fact_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.procurement SET cost_price=124.5 WHERE id={materialFactBefore.ProcurementId}
                        AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{materialFactFault.Intent.OperationId:D}');
                END;
                """),factConn,factTx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=materialFactFault.ApplyAndRecord(factConn,factTx,materialFactFault.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Не подтверждён итоговый факт по счёту.")
            {
                refused=SqlWriteReceiptStore.Lookup(factConn,factTx,materialFactFault.Intent).State==
                    SqlWriteJournalState.Recorded;
            }
            finally { factTx.Rollback(); }
            Check(refused,"Material fact accepted changed data after the exact journal insert.");
        }
        Check(P(id,SqlProcurementField.FactCost).SameEvidence(materialFactBefore),
            "Faulted material fact changed the original despite rollback.");
        var materialFactRetry=SaveP(materialFactFault);
        Check(!materialFactRetry.AlreadyRecorded,"Faulted material fact left a durable receipt.");
        PV(SqlProcurementField.FactCost,124.25d);
        SaveP(materialFactFault.CreateInverse(session,materialFactRetry,Guid.NewGuid()));
        Check(P(id,SqlProcurementField.FactCost).SameEvidence(materialFactBefore),
            "Material fact inverse failed to restore the original.");
        PV(SqlProcurementField.Note,"foreign note");
        PV(SqlProcurementField.InvoiceRef,"INV-1");
        Pass("s1_schema32_material_fact_journal_fault_rolls_back_exact_receipt");

        // A sparse ACK refresh must retain the old whole-document cursor and
        // unaffected originals, even when a peer writes a different row.
        var deltaBasis=SqlServerProcurement.ReadBuySnapshotOwnedSchema32Async(cs,nonce,contract)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var unaffected=deltaBasis.Originals[(id+1,SqlProcurementField.Note)];
        SaveP(Proc(P(id+1,SqlProcurementField.Note),"peer delta",peer));
        SetP(SqlProcurementField.FactCost,"123.5");
        var delta=SqlServerProcurement.ReadBuyDeltaOwnedSchema32Async(cs,nonce,contract,[id],
            deltaBasis.Cursor,deltaBasis.Snapshot.Day).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(delta is not null && delta.Rows.Count==1 && delta.Rows[0].PositionId==id,"Sparse procurement ACK failed.");
        var deltaMerged=SqlServerProcurement.TryMergeOwnedBuyDelta(deltaBasis,delta!) ??
            throw new InvalidOperationException("Valid sparse procurement ACK could not merge.");
        Check(delta!.ObservedCursor.IsCompletedContinuationOf(deltaBasis.Cursor) &&
            delta.ObservedCursor.Version>deltaBasis.Cursor.Version &&
            ReferenceEquals(deltaBasis.Cursor,deltaMerged.Cursor) &&
            ReferenceEquals(unaffected,deltaMerged.Originals[(id+1,SqlProcurementField.Note)]) &&
            deltaMerged.Originals[(id,SqlProcurementField.FactCost)].SameEvidence(P(id,SqlProcurementField.FactCost)),
            "Sparse ACK falsely advanced cursor or replaced unrelated evidence.");
        Check(SqlServerProcurement.TryMergeOwnedBuyDelta(deltaBasis,delta with
            { Rows=[delta.Rows[0] with { ProcurementId=long.MaxValue }] }) is null &&
            SqlServerProcurement.TryMergeOwnedBuyDelta(deltaBasis,delta with
            { Originals=delta.Originals.Skip(1).ToArray() }) is null &&
            SqlServerProcurement.TryMergeOwnedBuyDelta(deltaBasis,delta with
            { Originals=delta.Originals.Skip(1).Append(delta.Originals[^1]).ToArray() }) is null,
            "Sparse ACK published recreated, missing or duplicate native evidence.");
        // A simulated cursor from another journal must return explicit
        // discontinuity, never a publishable sparse delta or a replay.
        var wrongGeneration=new SqlWriteFeedCursor(Guid.NewGuid(),deltaBasis.Cursor.Version,
            deltaBasis.Cursor.TrackingStartVersion,deltaBasis.Cursor.JournalTableObjectId);
        var broken=SqlServerProcurement.ReadBuyDeltaOwnedSchema32Async(cs,nonce,contract,[id],
            wrongGeneration,deltaBasis.Snapshot.Day).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(broken is { HistoryDiscontinuity:true } && broken.Rows.Count==0 && broken.Originals.Count==0,
            "Sparse ACK did not report journal discontinuity.");
        Check(SqlServerProcurement.TryMergeOwnedBuyDelta(deltaBasis,broken!) is null,
            "Discontinuous sparse procurement ACK was merged.");
        // The ordinary tab-return reader consumes the ENTIRE window after
        // a sparse own ACK. In particular it must not skip the peer's row.
        var refreshed=SqlServerProcurement.RefreshBuySnapshotOwnedSchema32Async(cs,nonce,contract,
            deltaMerged,delta.ObservedCursor,default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(refreshed.Delta is not null && refreshed.Delta.Rows.Any(r=>r.PositionId==id+1) &&
            refreshed.Snapshot.Cursor.IsCompletedContinuationOf(delta.ObservedCursor) &&
            Equals(refreshed.Snapshot.Originals[(id+1,SqlProcurementField.Note)].Value.Value,"peer delta"),
            "Complete procurement feed skipped the peer row after sparse ACK.");
        var noChange=SqlServerProcurement.RefreshBuySnapshotOwnedSchema32Async(cs,nonce,contract,
            refreshed.Snapshot,refreshed.Snapshot.Cursor,default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(noChange.Delta is { Rows.Count:0 } &&
            ReferenceEquals(noChange.Snapshot.Snapshot.Rows,refreshed.Snapshot.Snapshot.Rows) &&
            ReferenceEquals(noChange.Snapshot.Originals,refreshed.Snapshot.Originals),
            "Empty window reread/replaced the procurement projection.");
        SaveP(Proc(P(legal[1].Position,SqlProcurementField.Note,legal[1].Document),"peer annex feed",peer));
        var unrelated=SqlServerProcurement.RefreshBuySnapshotOwnedSchema32Async(cs,nonce,contract,
            noChange.Snapshot,noChange.Snapshot.Cursor,default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(unrelated.Delta is { Rows.Count:0 } &&
            unrelated.Snapshot.Cursor.Version>noChange.Snapshot.Cursor.Version &&
            ReferenceEquals(unrelated.Snapshot.Originals,noChange.Snapshot.Originals),
            "A different contract's existing procurement note forced a full read.");
        var rebuilt=SqlServerProcurement.RefreshBuySnapshotOwnedSchema32Async(cs,nonce,contract,
            unrelated.Snapshot,wrongGeneration,default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(rebuilt.Delta is null && rebuilt.Snapshot.Cursor.ProtocolEpoch==epoch &&
            rebuilt.Snapshot.Originals[(id+1,SqlProcurementField.Note)].SameEvidence(P(id+1,SqlProcurementField.Note)),
            "A discontinuous observed cursor failed to force a new full snapshot.");
        var nextCursor=new SqlWriteFeedCursor(epoch,rebuilt.Snapshot.Cursor.Version+1,
            rebuilt.Snapshot.Cursor.TrackingStartVersion,rebuilt.Snapshot.Cursor.JournalTableObjectId);
        var structuralPage=new SqlWriteFeedPage(nextCursor,[new SqlWriteNotification(Guid.NewGuid(),peer,epoch,
            new string('A',64),nextCursor.Version,[new(SqlWriteEntity.Position,id,"system_id")])]);
        Check(!SqlServerProcurement.TryPlanOwnedBuyFeed(rebuilt.Snapshot,structuralPage,out _),
            "Structural change was silently skipped by the procurement feed.");
        Pass("s1_schema32_procurement_sparse_ack_retains_unaffected_original_and_cursor");

        var order=Proc(P(id,SqlProcurementField.OrderRef),"A-10");
        var orderAck=SaveP(order);
        var advancedOrder=order.AdvanceConfirmed(session,orderAck).Single();
        Check(orderAck.Receipt?.Changes.Count==2 && advancedOrder.SameEvidence(P(id,SqlProcurementField.OrderRef)) &&
            Equals(advancedOrder.Stage?.Value,"ordered") && advancedOrder.InputText=="A-10",
            "Order lost stage companion or exact displayed ACK.");
        Refuse<InvalidOperationException>(()=>order.AdvanceConfirmed(peer,orderAck));
        SetP(SqlProcurementField.DueDate,"+7");
        SaveP(order.CreateInverse(session,orderAck,Guid.NewGuid()));
        PV(SqlProcurementField.OrderRef,"");
        PV(SqlProcurementField.Stage,"plan");
        PV(SqlProcurementField.DueDate,day.AddDays(7));
        SetP(SqlProcurementField.Stage,"shop_work");
        Check(Equals(P(id,SqlProcurementField.Stage).Companion?.Value,"shop"),"Stage/source transition lost.");
        Pass("s1_schema32_procurement_order_stage_source_date_atomic_history");

        // The inverse owns only the native due_date, not the procurement row.
        // Each peer note is committed after the receipt used for that inverse.
        var priorNote = P(id, SqlProcurementField.Note).InputText;
        SetP(SqlProcurementField.DueDate, "");
        var dueBefore = P(id, SqlProcurementField.DueDate);
        Check(dueBefore.Value.Value is null, "Due date fixture must start at native NULL.");
        var due = Proc(dueBefore, "+8");
        var dueAck = SaveP(due);
        var dueTarget = new SqlWriteTarget(SqlWriteEntity.Procurement, dueBefore.ProcurementId, "due_date");
        var dueValue = SqlWriteValue.From(day.AddDays(8));
        void DueReceipt(SqlWriteExecutionResult result, SqlWriteValue before, SqlWriteValue after)
        {
            var change = result.Receipt?.Changes.Single();
            Check(change is not null && change.Target == dueTarget &&
                change.Before.Equals(before) && change.After.Equals(after),
                "Due date receipt did not record exactly its own native field.");
        }
        DueReceipt(dueAck, dueBefore.Value, dueValue);
        SetP(SqlProcurementField.Note, "peer note before date undo");
        var dueUndo = due.CreateInverse(session, dueAck, Guid.NewGuid());
        var dueUndoAck = SaveP(dueUndo);
        DueReceipt(dueUndoAck, dueValue, dueBefore.Value);
        Check(P(id, SqlProcurementField.DueDate).SameEvidence(dueBefore),
            "Due date Undo did not restore native NULL on the original owner.");
        PV(SqlProcurementField.Note, "peer note before date undo");

        SetP(SqlProcurementField.Note, "peer note before date redo");
        var dueRedo = dueUndo.CreateInverse(session, dueUndoAck, Guid.NewGuid());
        var dueRedoAck = SaveP(dueRedo);
        DueReceipt(dueRedoAck, dueBefore.Value, dueValue);
        PV(SqlProcurementField.DueDate, day.AddDays(8));
        PV(SqlProcurementField.Note, "peer note before date redo");

        var staleDueUndo = dueRedo.CreateInverse(session, dueRedoAck, Guid.NewGuid());
        SetP(SqlProcurementField.DueDate, "+9");
        var peerDue = P(id, SqlProcurementField.DueDate);
        var rejectedDueUndo = Execute(staleDueUndo.Intent, staleDueUndo);
        Check(rejectedDueUndo.State == SqlWriteExecutionState.Rejected && rejectedDueUndo.Receipt is null &&
            rejectedDueUndo.Conflict is { Isolated: true } dueConflict &&
            dueConflict.Target == dueTarget && dueConflict.Expected.Equals(dueValue) &&
            dueConflict.Current.Equals(peerDue.Value) && dueConflict.Entered.Equals(dueBefore.Value),
            "Stale due date Undo did not report the peer change on its exact target.");
        Check(P(id, SqlProcurementField.DueDate).SameEvidence(peerDue),
            "Rejected due date Undo changed the peer date or its owner.");
        PV(SqlProcurementField.Note, "peer note before date redo");
        SetP(SqlProcurementField.DueDate, "+7");
        SetP(SqlProcurementField.Note, priorNote);
        Pass("s1_schema32_procurement_due_date_undo_redo_preserves_peer_note_and_refuses_peer_date");

        // Capture existing supplier choice under the same owned Snapshot.
        var choice=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("SELECT id FROM dbo.suppliers WHERE name=N'S1 fixture supplier'",conn,tx);
            var supplierId=Convert.ToInt64(cmd.ExecuteScalar());
            return SqlSupplierChoice.Capture(conn,tx,supplierId);
        },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        // Exact Materials projection for a dedicated ordinary KP with two
        // equal-name roots and an explicit component of the same group key.
        var materialFixture=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            using var cmd=new SqlCommand("""
                SELECT c.id,p.id FROM dbo.contracts c JOIN dbo.systems sy ON sy.contract_id=c.id
                JOIN dbo.positions p ON p.system_id=sy.id WHERE c.name=N'S1 material clear KP' ORDER BY p.id;
                """,conn,tx);
            using var reader=cmd.ExecuteReader();
            var ids=new List<long>(); int doc=0;
            while(reader.Read())
            {
                var currentDoc=checked((int)SqlInteger.ReadInt64(reader,0));
                Check(doc==0 || doc==currentDoc,"Material clear fixture has multiple owners.");
                doc=currentDoc; ids.Add(SqlInteger.ReadInt64(reader,1));
            }
            Check(ids.Count==3,"Missing material clear root/component fixture.");
            return (Document:doc,Ids:ids.ToArray());
        },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlProcurementFieldOriginal[] MaterialSuppliers(int doc,long[] ids) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
                SqlProcurementFeedProjection.CaptureEligibleOwned(conn,tx,doc,ids,ct,new SqlFeedProjectionBudget(),
                    SqlPositionFeedFields.Supplier,materialSupplier:true).ToArray(),default)
                .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var materialBefore=MaterialSuppliers(materialFixture.Document,materialFixture.Ids);
        var materialChild=materialBefore.Single(o=>o.NativeParentId is not null);
        var materialRoots=materialBefore.Where(o=>o.NativeParentId is null).ToArray();
        Check(materialBefore.Length==3 && materialRoots.Length==2 &&
            materialRoots.Any(o=>o.PositionId==materialChild.NativeParentId) &&
            materialBefore.All(o=>Equals(o.Value.Value,choice.Id)) && Equals(materialChild.Companion?.Value,"shop"),
            "Material projection lost the exact ordinary root/component supplier or source.");
        Refuse<SqlWriteDependencyException>(()=>P(materialChild.PositionId,SqlProcurementField.Supplier,materialFixture.Document));
        Refuse<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            [materialChild,materialRoots[0]],Guid.NewGuid(),session,choice,Guid.NewGuid(),[]));
        Refuse<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            [materialChild],Guid.NewGuid(),session,choice,Guid.NewGuid(),[("S1 clear material","шт")]));
        SqlProcurementFieldCommand ClearMaterials(SqlProcurementFieldOriginal[] originals,Guid owner,bool group) =>
            SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,originals,Guid.NewGuid(),owner,null,Guid.NewGuid(),
                group ? new[]{("S1 clear material","шт")} : []);
        bool SameMaterials(SqlProcurementFieldOriginal[] before)
        {
            var current=MaterialSuppliers(materialFixture.Document,materialFixture.Ids);
            return current.Length==before.Length && before.Zip(current).All(p=>p.First.SameEvidence(p.Second));
        }
        var staleMaterialClear=ClearMaterials(materialBefore,session,true);
        var peerMaterialClear=ClearMaterials([materialChild],peer,false);
        var peerMaterialAck=SaveP(peerMaterialClear);
        Check(Execute(staleMaterialClear.Intent,staleMaterialClear).State==SqlWriteExecutionState.Rejected,
            "Stale whole group accepted a peer component edit.");
        var peerRoots=MaterialSuppliers(materialFixture.Document,materialFixture.Ids).Where(o=>o.NativeParentId is null).ToArray();
        Check(peerRoots.Length==materialRoots.Length && peerRoots.Zip(materialRoots).All(p=>p.First.SameEvidence(p.Second)),
            "Stale whole group cleared an unaffected root after a peer component edit.");
        var childWithoutSupplier=MaterialSuppliers(materialFixture.Document,[materialChild.PositionId]).Single();
        SqlProcurementFieldCommand AssignComponent(Guid owner) =>
            SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,[childWithoutSupplier],
                Guid.NewGuid(),owner,choice,Guid.NewGuid(),[]);
        var componentAssign=AssignComponent(session);
        var staleComponentAssign=AssignComponent(peer);
        var componentAssignAck=SaveP(componentAssign);
        Check(SameMaterials(materialBefore),"Component assignment changed its parent, source or another supplier.");
        Check(Execute(staleComponentAssign.Intent,staleComponentAssign).State==SqlWriteExecutionState.Rejected,
            "Component assignment overwrote a peer's newly assigned supplier from a stale NULL original.");
        SaveP(componentAssign.CreateInverse(session,componentAssignAck,Guid.NewGuid()));
        Check(MaterialSuppliers(materialFixture.Document,[materialChild.PositionId]).Single().SameEvidence(childWithoutSupplier),
            "Component assignment inverse did not restore exact NULL supplier and source.");
        SaveP(peerMaterialClear.CreateInverse(peer,peerMaterialAck,Guid.NewGuid()));
        Check(SameMaterials(materialBefore),"Peer component inverse did not restore exact source and supplier.");
        var materialClear=ClearMaterials(materialBefore,session,true);
        var materialAck=SaveP(materialClear);
        var clearedMaterials=MaterialSuppliers(materialFixture.Document,materialFixture.Ids);
        Check(clearedMaterials.Length==3 && materialAck.Receipt?.Changes.Count==6 &&
            materialBefore.Zip(clearedMaterials).All(p=>p.First.SameOwnership(p.Second) &&
                p.Second.Value.Value is null && Equals(p.First.Companion,p.Second.Companion)),
            "Atomic group/explicit component clear lost NULL, source or physical ownership.");
        SaveP(materialClear.CreateInverse(session,materialAck,Guid.NewGuid()));
        Check(SameMaterials(materialBefore),"Material supplier inverse lost native group/component evidence.");

        // Fault after the business audit: the selected procurement ID and
        // NULL still match, but its physical parent was silently replaced.
        var componentFault=ClearMaterials([materialChild],session,false);
        var componentPrepared=SqlWriteExecutor.Prepare(componentFault.Intent,componentFault);
        var otherMaterialRoot=materialRoots.Single(o=>o.PositionId!=materialChild.NativeParentId).PositionId;
        using(var componentConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var componentTx=componentConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(componentConn,componentTx,nonce);
            var prior=SqlWritePreparation.Read(componentConn,componentTx,componentPrepared.ExecutionScope,componentPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Material component fault needs a fresh operation.");
            componentFault.Validate(componentConn,componentTx,componentFault.Intent);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_material_supplier_parent ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE p SET parent_id={otherMaterialRoot} FROM dbo.positions p
                    WHERE p.id={materialChild.PositionId} AND EXISTS(
                        SELECT 1 FROM inserted i WHERE i.entity=N'procurement' AND i.entity_id=p.id);
                END;
                """,componentConn,componentTx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=componentFault.Apply(componentConn,componentTx,componentFault.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Изменилась принадлежность поставщика материалов.") { refused=true; }
            finally { componentTx.Rollback(); }
            Check(refused,"Supplier clear accepted a post-audit component parent replacement.");
        }
        Check(SameMaterials(materialBefore),"Faulted supplier clear left a partial group or changed parent.");
        var componentRetry=SaveP(componentFault);
        Check(!componentRetry.AlreadyRecorded,"Faulted supplier clear left a durable receipt.");
        SaveP(componentFault.CreateInverse(session,componentRetry,Guid.NewGuid()));
        Check(SameMaterials(materialBefore),"Retried component supplier inverse did not restore original.");

        // A provisional receipt is not a terminal supplier proof. Test both
        // clear and its own inverse with a rollback-only journal trigger.
        void RefuseMaterialSupplierJournalFault(SqlProcurementFieldCommand command, string replacement)
        {
            var prepared=SqlWriteExecutor.Prepare(command.Intent,command);
            using var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce);
            using var tx=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,tx,nonce);
            var prior=SqlWritePreparation.Read(conn,tx,prepared.ExecutionScope,command.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Material supplier fault needs a fresh operation.");
            command.Validate(conn,tx,command.Intent);
            using var trigger=new SqlCommand(FormattableString.Invariant($"""
                CREATE TRIGGER dbo.s1_fixture_material_supplier_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.procurement SET supplier_id={replacement} WHERE id={materialChild.ProcurementId}
                        AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{command.Intent.OperationId:D}');
                END;
                """),conn,tx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=command.ApplyAndRecord(conn,tx,command.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Material supplier final native evidence changed.")
            {
                refused=SqlWriteReceiptStore.Lookup(conn,tx,command.Intent).State==
                    SqlWriteJournalState.Recorded;
            }
            finally { tx.Rollback(); }
            Check(refused,"Material supplier accepted a changed value after the exact journal insert.");
        }
        var journalClear=ClearMaterials([materialChild],session,false);
        RefuseMaterialSupplierJournalFault(journalClear,FormattableString.Invariant($"{choice.Id}"));
        Check(SameMaterials(materialBefore),"Faulted supplier clear left a native value or owner changed.");
        var journalClearAck=SaveP(journalClear);
        Check(!journalClearAck.AlreadyRecorded,"Faulted supplier clear left a durable receipt.");
        var journalCleared=MaterialSuppliers(materialFixture.Document,materialFixture.Ids);
        Check(journalCleared.Single(o=>o.PositionId==materialChild.PositionId).Value.Value is null,
            "Retried supplier clear did not preserve SQL NULL.");
        var journalInverse=journalClear.CreateInverse(session,journalClearAck,Guid.NewGuid());
        RefuseMaterialSupplierJournalFault(journalInverse,"NULL");
        Check(SameMaterials(journalCleared),"Faulted supplier inverse changed the cleared material.");
        Check(!SaveP(journalInverse).AlreadyRecorded,"Faulted supplier inverse left a durable receipt.");
        Check(SameMaterials(materialBefore),"Retried supplier inverse did not restore native evidence.");
        Pass("s1_schema32_material_supplier_journal_fault_clear_inverse");

        // The already admitted legal component keeps its exact legal owner
        // through the Materials clear and its own inverse as well.
        var legalSupplierBefore=P(component.PositionId,SqlProcurementField.Supplier,legal[0].Document);
        var legalRootSupplier=P(legal[0].Position,SqlProcurementField.Supplier,legal[0].Document);
        var legalSupplierAssign=SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,[legalSupplierBefore],
            Guid.NewGuid(),session,choice,Guid.NewGuid());
        var legalSupplierAck=SaveP(legalSupplierAssign);
        var legalMaterial=MaterialSuppliers(legal[0].Document,[component.PositionId]).Single();
        Check(legalMaterial.NativeParentId==legal[0].Position && legalMaterial.LegalOwner is not null,
            "Material supplier did not retain the legal component owner.");
        Refuse<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.AssignOwnedMaterialSupplier(nonce,
            [legalMaterial],Guid.NewGuid(),session,choice,Guid.NewGuid(),[]));
        var legalMaterialClear=ClearMaterials([legalMaterial],session,false);
        var legalMaterialAck=SaveP(legalMaterialClear);
        Check(MaterialSuppliers(legal[0].Document,[component.PositionId]).Single().Value.Value is null &&
            legalRootSupplier.SameEvidence(P(legal[0].Position,SqlProcurementField.Supplier,legal[0].Document)),
            "Legal component clear changed its parent supplier.");
        SaveP(legalMaterialClear.CreateInverse(session,legalMaterialAck,Guid.NewGuid()));
        Check(legalMaterial.SameEvidence(MaterialSuppliers(legal[0].Document,[component.PositionId]).Single()),
            "Legal component inverse lost the exact owner or source.");
        SaveP(legalSupplierAssign.CreateInverse(session,legalSupplierAck,Guid.NewGuid()));
        Check(legalSupplierBefore.SameEvidence(P(component.PositionId,SqlProcurementField.Supplier,legal[0].Document)),
            "Legal component supplier fixture did not restore the original state.");
        Pass("s1_schema32_material_supplier_clear_component_group_and_native_parent_inverse");
        outcomes.AddRange(SqlSchema32AbsentSupplierChecks.Run(cs,nonce,session,peer));
        var supplier=SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,[P(id,SqlProcurementField.Supplier)],
            Guid.NewGuid(),session,choice,Guid.NewGuid());
        var supplierAck=SaveP(supplier);
        var supplierDisplay=supplier.AdvanceConfirmed(session,supplierAck).Single();
        Check(supplierAck.Receipt?.Changes.Count==2 && supplierDisplay.SameEvidence(P(id,SqlProcurementField.Supplier)) &&
            Equals(supplierDisplay.Value.Value,choice.Id) && supplierDisplay.InputText==choice.Name &&
            Equals(supplierDisplay.Companion?.Value,"buy"),"Supplier source or displayed ACK not updated atomically.");
        SaveP(supplier.CreateInverse(session,supplierAck,Guid.NewGuid()));
        PV(SqlProcurementField.Supplier,null);
        Check(Equals(P(id,SqlProcurementField.Supplier).Companion?.Value,"shop"),"Supplier inverse did not restore source.");
        Pass("s1_schema32_existing_supplier_and_source_exact_inverse");

        // Explicit clear is a separate user action, not merely the inverse
        // of assignment. An older clear must not remove a peer's supplier.
        var assigned=SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,[P(id,SqlProcurementField.Supplier)],
            Guid.NewGuid(),session,choice,Guid.NewGuid());
        var assignedAck=SaveP(assigned);
        var displayedSupplier=assigned.AdvanceConfirmed(session,assignedAck).Single();
        var clearSupplier=SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,[displayedSupplier],
            Guid.NewGuid(),session,null,Guid.NewGuid());
        var staleClear=SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,[displayedSupplier],
            Guid.NewGuid(),session,null,Guid.NewGuid());
        var clearAck=SaveP(clearSupplier);
        var clearedDisplay=clearSupplier.AdvanceConfirmed(session,clearAck).Single();
        Check(clearedDisplay.SameEvidence(P(id,SqlProcurementField.Supplier)) &&
            clearedDisplay.Value.Value is null && Equals(clearedDisplay.Companion?.Value,"buy"),
            "Explicit supplier clear did not preserve source or exact NULL.");
        SetP(SqlProcurementField.Note,"peer note during supplier clear");
        SaveP(clearSupplier.CreateInverse(session,clearAck,Guid.NewGuid()));
        PV(SqlProcurementField.Supplier,choice.Id);
        PV(SqlProcurementField.Note,"peer note during supplier clear");
        // Source is part of the CAS: the peer changes only source via stage.
        SetP(SqlProcurementField.Stage,"shop_queued");
        var refusedClear=Execute(staleClear.Intent,staleClear);
        Check(refusedClear.State==SqlWriteExecutionState.Rejected,
            "Stale clear removed a supplier after a peer changed source.");
        PV(SqlProcurementField.Supplier,choice.Id);
        Check(Equals(P(id,SqlProcurementField.Supplier).Companion?.Value,"shop"),
            "Stale clear changed peer procurement source.");
        var finalClear=SqlProcurementFieldCommand.AssignOwnedSchema32Supplier(nonce,[P(id,SqlProcurementField.Supplier)],
            Guid.NewGuid(),session,null,Guid.NewGuid());
        SaveP(finalClear);
        PV(SqlProcurementField.Supplier,null);
        PV(SqlProcurementField.Note,"peer note during supplier clear");
        Check(Equals(P(id,SqlProcurementField.Supplier).Companion?.Value,"shop"),
            "Clearing a shop supplier changed source.");
        Pass("s1_schema32_supplier_explicit_clear_and_peer_source_conflict");


        var procBoot=SqlProcurementFeedBootstrap.CaptureOwnedSchema32Async(cs,nonce,contract,[id],SqlPositionFeedFields.ProcurementAll)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        Check(procBoot.Originals.Count==7 && procBoot.Originals.All(o=>o.Identity.Schema32Fixture && o.ProcurementId==original.ProcurementId),"Wrong procurement view identity.");
        var procGate=new SqlNoteFeedPublicationGate(procBoot.View,procBoot.Cursor);
        procGate.SetPending(id,SqlPositionFeedFields.FactCost,true);
        SetP(SqlProcurementField.Note,"feed note");
        SqlNoteFeedRefreshResult Poll(SqlNoteFeedPublicationGate gate)=>SqlNoteFeedReadback.ReadOwnedSchema32Async(cs,nonce,gate.TryBegin()!)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var procRefresh=Poll(procGate);
        Check(procRefresh.State==SqlNoteFeedRefreshState.Ready && procRefresh.ProcurementOriginals.Count==1 &&
            Equals(procRefresh.ProcurementOriginals[0].Value.Value,"feed note") && procGate.ConfirmPublished(procRefresh),"Independent procurement readback blocked.");
        SetP(SqlProcurementField.FactCost,"125");
        var cursor=procGate.Cursor;
        var deferred=Poll(procGate);
        Check(deferred.State==SqlNoteFeedRefreshState.DeferredPendingInput && procGate.Reject(deferred) &&
            ReferenceEquals(cursor,procGate.Cursor),"Pending procurement input overwritten.");
        procGate.SetPending(id,SqlPositionFeedFields.FactCost,false);
        var resolved=Poll(procGate);
        Check(resolved.State==SqlNoteFeedRefreshState.Ready && resolved.ProcurementOriginals.Count==1 &&
            Equals(resolved.ProcurementOriginals[0].Value.Value,125d) && procGate.ConfirmPublished(resolved),"Procurement readback failed.");
        procGate.Close();
        Pass("s1_schema32_procurement_seven_field_bootstrap_and_pending_feed");

        var targets=Enumerable.Range(400,32).Select(i=>((long)contract,row+i)).ToArray();
        var originals=SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,targets,SqlProcurementField.InvoiceRef);
        var group=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,originals,Guid.NewGuid(),session,
            originals.ToDictionary(o=>o.PositionId,o=>"batch invoice"),day,Guid.NewGuid());
        var groupAck=SaveP(group);
        var advancedGroup=group.AdvanceConfirmed(session,groupAck);
        Check(groupAck.Receipt?.Changes.Count==32 && Execute(group.Intent,group).AlreadyRecorded &&
            advancedGroup.Length==32 && advancedGroup.All(o=>o.InputText=="batch invoice") &&
            advancedGroup.Select(o=>o.PositionId).OrderBy(x=>x).SequenceEqual(targets.Select(o=>o.Item2).OrderBy(x=>x)),
            "Procurement group receipt or exact original advancement lost.");
        Pass("s1_schema32_procurement_exact_display_advancement_single_companion_supplier_group");
        var inverse=group.CreateInverse(session,groupAck,Guid.NewGuid());
        SetP(SqlProcurementField.InvoiceRef,"peer invoice");
        var failure=Execute(inverse.Intent,inverse);
        var after=SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,targets,SqlProcurementField.InvoiceRef);
        Check(failure.State==SqlWriteExecutionState.Rejected && Equals(after[0].Value.Value,"peer invoice") &&
            after.Skip(1).All(o=>Equals(o.Value.Value,"batch invoice")),"Procurement group inverse partially applied.");
        Pass("s1_schema32_procurement_atomic32_whole_group_conflict");

        // A larger complete group can reuse the same native bounded batch.
        // Never split an over-budget group into independently committed writes.
        var largeTargets=Enumerable.Range(432,64).Select(i=>((long)contract,row+i)).ToArray();
        var largeOriginals=SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,largeTargets,SqlProcurementField.InvoiceRef);
        var large=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,largeOriginals,Guid.NewGuid(),session,
            largeOriginals.ToDictionary(o=>o.PositionId,_=>"large batch invoice"),day,Guid.NewGuid());
        var largePrepared=SqlWriteExecutor.Prepare(large.Intent,large);
        Check(largePrepared.ExecutionScope.Requests.Count<=SqlWriteScopeLocks.MaxRequests,
            "Large procurement group bypassed shared scope budget.");
        Check(largeTargets.Length>=SqlProcurementFieldBatch.BulkThreshold,
            "Large fixture no longer exercises staged DML.");
        var faultPosition=largeTargets[^1].Item2.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,largePrepared.ExecutionScope,largePrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Staging fault requires fresh admission.");
            large.Validate(conn,fault,large.Intent);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_large_procurement_after_audit ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE p SET invoice_ref=N'large batch invoice '
                    FROM dbo.procurement p WHERE p.position_id={faultPosition}
                        AND EXISTS(SELECT 1 FROM inserted i WHERE i.entity=N'procurement' AND i.entity_id=p.position_id);
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=large.Apply(conn,fault,large.Intent); }
            catch(InvalidOperationException ex) when(ex.Message=="Actual receipt does not match the exact submitted command.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Staged procurement accepted a late SQL text substitution.");
        }
        Check(largeOriginals.Zip(SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,
            largeTargets,SqlProcurementField.InvoiceRef)).All(pair=>pair.First.SameEvidence(pair.Second)),
            "Fault after staging left partially changed procurement.");
        // The last target is a deliberate no-op: a journal trigger must not
        // change it even though the bulk UPDATE did not touch that row.
        var terminalGroup=SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,largeOriginals,
            Guid.NewGuid(),session,largeOriginals.ToDictionary(o=>o.PositionId,
                o=>o.PositionId==largeTargets[^1].Item2 ? o.InputText : "terminal group invoice"),day,Guid.NewGuid());
        var terminalLast=largeOriginals.Single(o=>o.PositionId==largeTargets[^1].Item2);
        var unchanged=terminalGroup.Intent.Changes.Single(c=>c.Target.Id==terminalLast.ProcurementId);
        Check(unchanged.Expected.Equals(unchanged.Desired),"Terminal fixture requires a no-op target.");
        var terminalPrepared=SqlWriteExecutor.Prepare(terminalGroup.Intent,terminalGroup);
        using(var terminalConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var terminalTx=terminalConn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(terminalConn,terminalTx,nonce);
            var prior=SqlWritePreparation.Read(terminalConn,terminalTx,terminalPrepared.ExecutionScope,
                terminalPrepared.Intent,admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Terminal fault requires fresh admission.");
            terminalGroup.Validate(terminalConn,terminalTx,terminalGroup.Intent);
            using var trigger=new SqlCommand(FormattableString.Invariant($"""
                CREATE TRIGGER dbo.s1_fixture_large_procurement_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.procurement SET invoice_ref=N'journal substitution' WHERE id={terminalLast.ProcurementId}
                        AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{terminalGroup.Intent.OperationId:D}');
                END;
                """),terminalConn,terminalTx);
            trigger.ExecuteNonQuery();
            var refused=false;
            try
            {
                var provisional=terminalGroup.Apply(terminalConn,terminalTx,terminalGroup.Intent);
                SqlWriteReceiptStore.Record(terminalConn,terminalTx,terminalGroup.Intent,provisional);
                terminalGroup.VerifyTerminalOwnedFields(terminalConn,terminalTx);
            }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Procurement terminal native evidence changed.")
            {
                refused=SqlWriteReceiptStore.Lookup(terminalConn,terminalTx,terminalGroup.Intent).State==
                    SqlWriteJournalState.Recorded;
            }
            finally { terminalTx.Rollback(); }
            Check(refused,"Staged procurement accepted a changed no-op after journal INSERT.");
        }
        Check(largeOriginals.Zip(SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,
            largeTargets,SqlProcurementField.InvoiceRef)).All(pair=>pair.First.SameEvidence(pair.Second)),
            "Journal fault left a partially changed procurement group.");
        var terminalAck=SaveP(terminalGroup);
        Check(!terminalAck.AlreadyRecorded,"Terminal fault left a durable operation.");
        SaveP(terminalGroup.CreateInverse(session,terminalAck,Guid.NewGuid()));
        Check(largeOriginals.Zip(SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,
            largeTargets,SqlProcurementField.InvoiceRef)).All(pair=>pair.First.SameEvidence(pair.Second)),
            "Terminal group inverse lost exact original evidence.");
        Pass("s1_schema32_procurement_atomic64_journal_fault_noop_inverse");
        var largeAck=SaveP(large);
        Check(!largeAck.AlreadyRecorded,"Fault after staging left a durable operation.");
        Check(largeAck.Receipt?.Changes.Count==64 && Execute(large.Intent,large).AlreadyRecorded &&
            large.AdvanceConfirmed(session,largeAck).All(o=>o.InputText=="large batch invoice"),
            "Large procurement receipt is incomplete.");
        var last=largeTargets[^1].Item2;
        SaveP(Proc(P(last,SqlProcurementField.Note),"peer note in large group",peer));
        var largeInverse=large.CreateInverse(session,largeAck,Guid.NewGuid());
        SaveP(Proc(P(last,SqlProcurementField.InvoiceRef),"peer invoice at last row",peer));
        Check(Execute(largeInverse.Intent,largeInverse).State==SqlWriteExecutionState.Rejected,
            "Late conflict in large procurement inverse accepted.");
        var afterLarge=SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,largeTargets,SqlProcurementField.InvoiceRef);
        Check(afterLarge.Take(63).All(o=>o.InputText=="large batch invoice") &&
            afterLarge[^1].InputText=="peer invoice at last row",
            "Late conflict partly undid large procurement group.");
        SaveP(Proc(P(last,SqlProcurementField.InvoiceRef),"large batch invoice",peer));
        // Use a new operation identity after a rejected attempt, with the
        // original receipt's exact expected values (no refresh/rebase).
        var retryInverse=large.CreateInverse(session,largeAck,Guid.NewGuid());
        SaveP(retryInverse);
        var restoredLarge=SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,largeTargets,SqlProcurementField.InvoiceRef);
        Check(largeOriginals.Zip(restoredLarge).All(pair=>pair.First.SameEvidence(pair.Second)) &&
            P(last,SqlProcurementField.Note).InputText=="peer note in large group",
            "Large procurement inverse overwrote unrelated peer changes.");
        var tooMany=SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,
            Enumerable.Range(400,96).Select(i=>((long)contract,row+i)),SqlProcurementField.InvoiceRef);
        Refuse<SqlWriteDependencyException>(()=>SqlProcurementFieldCommand.CreateOwnedSchema32Group(nonce,
            tooMany,Guid.NewGuid(),session,tooMany.ToDictionary(o=>o.PositionId,_=>"must not split"),day,Guid.NewGuid()));
        Check(tooMany.Zip(SqlProcurementFieldOriginal.CaptureOwnedSchema32(cs,nonce,
            tooMany.Select(o=>(o.ContractId,o.PositionId)),SqlProcurementField.InvoiceRef))
            .All(pair=>pair.First.SameEvidence(pair.Second)),"Over-budget group modified SQL.");
        Pass("s1_schema32_procurement_atomic64_and_scope_budget_refusal");

        // Nine direct articles across two valid SMR modes, not a mode change.
        var articles=SqlTotalsArticleCommand.CreateOwnedSchema32(nonce,A(),Guid.NewGuid(),session,
            new Dictionary<SqlTotalsArticle,decimal?>{[SqlTotalsArticle.PnrCost]=0m,[SqlTotalsArticle.TransportCost]=120m,
                [SqlTotalsArticle.ConsumablesCost]=12m,[SqlTotalsArticle.OtherCost]=14m,[SqlTotalsArticle.ReserveCost]=16m,
                [SqlTotalsArticle.PnrAmount]=100m,[SqlTotalsArticle.TransportAmount]=200m,[SqlTotalsArticle.SmrAmount]=300m},Guid.NewGuid());
        var articleAck=SaveA(articles);
        Check(articleAck.Receipt?.Changes.Count==8,"Article group incomplete.");
        var percentOriginal=A(percentContract);
        var percentStale=Article(percentOriginal,SqlTotalsArticle.SmrPercent,16m,peer);
        var percent=Article(percentOriginal,SqlTotalsArticle.SmrPercent,15.123456m);
        var percentResult=SaveA(percent);
        AV(SqlTotalsArticle.SmrPercent,15.123456d,percentContract);
        Check(percentResult.Receipt?.Changes.Count==1 &&
            Execute(percent.Intent,percent).AlreadyRecorded,"Percent receipt or duplicate evidence lost.");
        Check(Execute(percentStale.Intent,percentStale).State==SqlWriteExecutionState.Rejected,
            "Stale percent overwrote the confirmed native value.");
        var percentPeer=Article(A(percentContract),SqlTotalsArticle.OtherCost,313m,peer);
        var percentPeerAck=SaveA(percentPeer);
        var percentUndo=percent.CreateInverse(session,percentResult,Guid.NewGuid());
        var percentUndone=SaveA(percentUndo);
        AV(SqlTotalsArticle.SmrPercent,percentOriginal.Value(SqlTotalsArticle.SmrPercent).Value,percentContract);
        AV(SqlTotalsArticle.OtherCost,313d,percentContract);
        SaveA(percentUndo.CreateInverse(session,percentUndone,Guid.NewGuid()));
        AV(SqlTotalsArticle.SmrPercent,15.123456d,percentContract);
        AV(SqlTotalsArticle.OtherCost,313d,percentContract);
        SaveA(percentPeer.CreateInverse(peer,percentPeerAck,Guid.NewGuid()));
        SaveA(Article(A(percentContract),SqlTotalsArticle.SmrPercent,15m));
        AV(SqlTotalsArticle.SmrPercent,15d,percentContract);
        Refuse<SqlWriteDependencyException>(()=>Article(A(),SqlTotalsArticle.SmrPercent,15m));
        Refuse<SqlWriteDependencyException>(()=>Article(A(percentContract),SqlTotalsArticle.SmrAmount,300m));
        Refuse<SqlWriteDependencyException>(()=>Article(A(signedContract),SqlTotalsArticle.PnrAmount,20m));
        SaveA(Article(A(signedContract),SqlTotalsArticle.PnrCost,20m));
        AV(SqlTotalsArticle.PnrCost,20d,signedContract);
        AV(SqlTotalsArticle.PnrAmount,100d);
        AV(SqlTotalsArticle.TransportAmount,200d);
        AV(SqlTotalsArticle.SmrAmount,300d);
        AV(SqlTotalsArticle.TransportCost,120d);
        Pass("s1_schema32_nine_direct_articles_preserve_smr_mode_and_signature");

        // Own article history leaves unrelated procurement and position edits alone.
        SetP(SqlProcurementField.Note,"peer after articles");
        var articleUndo=articles.CreateInverse(session,articleAck,Guid.NewGuid());
        var articleUndone=SaveA(articleUndo);
        AV(SqlTotalsArticle.PnrAmount,aOriginal.Value(SqlTotalsArticle.PnrAmount).Value);
        AV(SqlTotalsArticle.TransportAmount,aOriginal.Value(SqlTotalsArticle.TransportAmount).Value);
        AV(SqlTotalsArticle.SmrAmount,aOriginal.Value(SqlTotalsArticle.SmrAmount).Value);
        AV(SqlTotalsArticle.TransportCost,aOriginal.Value(SqlTotalsArticle.TransportCost).Value);
        PV(SqlProcurementField.Note,"peer after articles");
        var articleRedo=articleUndo.CreateInverse(session,articleUndone,Guid.NewGuid());
        var articleRedone=SaveA(articleRedo);
        AV(SqlTotalsArticle.PnrAmount,100d);
        AV(SqlTotalsArticle.TransportAmount,200d);
        AV(SqlTotalsArticle.SmrAmount,300d);
        AV(SqlTotalsArticle.TransportCost,120d);
        Pass("s1_schema32_article_undo_redo_preserves_foreign_procurement");

        // Native verification must follow audit INSERT as well as contract UPDATE.
        // Leave the original operation confirmed and fault only its next inverse.
        var inverseBasis=A();
        var inverseAfterAudit=articleRedo.CreateInverse(session,articleRedone,Guid.NewGuid());
        var inversePrepared=SqlWriteExecutor.Prepare(inverseAfterAudit.Intent,inverseAfterAudit);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        {
            using var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted);
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,inversePrepared.ExecutionScope,inversePrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Audit fault required a fresh inverse.");
            var idLiteral=contract.ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var trigger=new SqlCommand($"""
                CREATE TRIGGER dbo.s1_fixture_article_after_audit ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE c SET locked=1 FROM dbo.contracts c WHERE c.id={idLiteral}
                        AND EXISTS(SELECT 1 FROM inserted i WHERE i.contract_id=c.id AND i.entity=N'contract');
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try
            {
                inverseAfterAudit.Validate(conn,fault,inversePrepared.Intent);
                _=inverseAfterAudit.Apply(conn,fault,inversePrepared.Intent);
            }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Totals document dependencies changed during the write.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Article inverse did not reject post-audit signed-state mutation.");
        }
        var restoredAfterFault=A();
        Check(restoredAfterFault.Locked.Equals(inverseBasis.Locked) &&
            SqlTotalsArticlePolicy.Articles.All(a=>restoredAfterFault.Value(a).Equals(inverseBasis.Value(a))),
            "Audit fault left a signed-state change or partly reverted financial articles.");
        var inverseRetry=SaveA(inverseAfterAudit);
        Check(!inverseRetry.AlreadyRecorded,"Faulted article inverse left an operation receipt.");
        AV(SqlTotalsArticle.TransportCost,aOriginal.Value(SqlTotalsArticle.TransportCost).Value);
        SaveA(inverseAfterAudit.CreateInverse(session,inverseRetry,Guid.NewGuid()));
        AV(SqlTotalsArticle.TransportCost,120d);
        Pass("s1_schema32_article_inverse_rejects_post_audit_dependency_mutation_and_remains_retryable");

        // A fault trigger on a protected table must not pollute admission for
        // real runs. Admit an exact owned operation first, then inject inside
        // that isolated rollback-only transaction and test the adapter itself.
        var triggerBasis=A();
        (SqlWriteValue Discount,SqlWriteValue Note) ReadCollateral()=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>
            {
                using var command=new SqlCommand("SELECT discount_percent,transport_note FROM dbo.contracts WHERE id=@id;",conn,tx);
                command.Parameters.Add("@id",SqlDbType.BigInt).Value=contract;
                using var reader=command.ExecuteReader();
                Check(reader.Read(),"Missing collateral metadata.");
                var result=(SqlWriteValue.From(reader.IsDBNull(0)?null:reader.GetDouble(0)),
                    SqlWriteValue.From(reader.IsDBNull(1)?null:reader.GetString(1)));
                Check(!reader.Read(),"Ambiguous collateral metadata.");
                return result;
            },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var collateralBefore=ReadCollateral();
        foreach(var value in new[]{705m,706m,707m,708m})
        {
            var disturbed=Article(triggerBasis,SqlTotalsArticle.TransportAmount,value);
            var prepared=SqlWriteExecutor.Prepare(disturbed.Intent,disturbed);
            using(var triggerConn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
            {
                using var fault=triggerConn.BeginTransaction(IsolationLevel.ReadCommitted);
                SqlWriteClientAdmission.RequireOwnedFixture(triggerConn,fault,nonce);
                var journal=SqlWritePreparation.Read(triggerConn,fault,prepared.ExecutionScope,prepared.Intent,
                    admitMissing:true,schema32FixtureNonce:nonce);
                Check(journal.State==SqlWriteJournalState.NotRecorded,"Fault test required a new exact article operation.");
                using var trigger=new SqlCommand("""
                    CREATE TRIGGER dbo.s1_fixture_article_after_update ON dbo.contracts AFTER UPDATE AS
                    BEGIN
                        SET NOCOUNT ON;
                        IF TRIGGER_NESTLEVEL()>1 OR NOT UPDATE(transport_amount) RETURN;
                        UPDATE c SET transport_amount=901
                        FROM dbo.contracts c JOIN inserted i ON i.id=c.id WHERE i.transport_amount=705;
                        UPDATE c SET transport_cost=NULL
                        FROM dbo.contracts c JOIN inserted i ON i.id=c.id WHERE i.transport_amount=706;
                        UPDATE c SET transport_note=COALESCE(c.transport_note,N'')+N' '
                        FROM dbo.contracts c JOIN inserted i ON i.id=c.id WHERE i.transport_amount=707;
                        UPDATE c SET discount_percent=CASE WHEN c.discount_percent=1 THEN 2 ELSE 1 END
                        FROM dbo.contracts c JOIN inserted i ON i.id=c.id WHERE i.transport_amount=708;
                    END;
                    """,triggerConn,fault);
                trigger.ExecuteNonQuery();
                var refused=false;
                try
                {
                    _=disturbed.Apply(triggerConn,fault,disturbed.Intent);
                }
                catch(SqlWriteDependencyException ex) when(ex.Message==(value<=706m
                    ?"Totals article verification changed a selected or unrelated value."
                    :"Totals article verification changed unrelated financial metadata."))
                { refused=true; }
                finally { fault.Rollback(); }
                Check(refused,"Article adapter accepted post-trigger native collateral.");
            }
            AV(SqlTotalsArticle.TransportAmount,triggerBasis.Value(SqlTotalsArticle.TransportAmount).Value);
            AV(SqlTotalsArticle.TransportCost,triggerBasis.Value(SqlTotalsArticle.TransportCost).Value);
            var collateralAfter=ReadCollateral();
            Check(collateralAfter.Discount.Equals(collateralBefore.Discount) && collateralAfter.Note.Equals(collateralBefore.Note),
                "Faulted article altered discount or untouched transport note.");
        }
        Pass("s1_schema32_article_rejects_trigger_rewritten_and_collateral_amounts");

        // Summary manual cost is not the Totals field: it clears the exact
        // calculator note, supports negative adjustments, and restores both.
        SqlTotalsArticleOriginal Transport(int? doc=null)=>SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
            (conn,tx,ct)=>SqlTotalsArticleOriginal.Read(conn,tx,doc??contract,ct,schema32Fixture:true,includeTransportNote:true),default)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlTotalsArticleCommand ManualTransport(SqlTotalsArticleOriginal basis,decimal? value,Guid? owner=null)=>
            SqlTotalsArticleCommand.CreateOwnedSummaryTransportCost(nonce,basis,Guid.NewGuid(),owner??session,value,Guid.NewGuid());
        var transportOriginal=Transport();
        Check(transportOriginal.TransportNote is { Value:string text } && text.EndsWith(" ",StringComparison.Ordinal),
            "Exact calculator note seed missing or normalized.");
        Refuse<ArgumentException>(()=>ManualTransport(A(),-15m));
        var staleNote=ManualTransport(transportOriginal,-15m);
        var independentBasis=A();
        var independentArticle=Article(independentBasis,SqlTotalsArticle.OtherCost,937m);
        var peerClear=ManualTransport(transportOriginal,120m,peer); // cost unchanged, only the note changes
        var peerClearAck=SaveA(peerClear);
        Check(Transport().TransportNote!.Equals(SqlWriteValue.From("")),"Manual cost did not clear the calculator note.");
        var independentArticleAck=SaveA(independentArticle);
        AV(SqlTotalsArticle.OtherCost,937d);
        Check(Transport().TransportNote!.Equals(SqlWriteValue.From("")),"Independent article overwrote the peer calculator note.");
        SaveA(independentArticle.CreateInverse(session,independentArticleAck,Guid.NewGuid()));
        AV(SqlTotalsArticle.OtherCost,independentBasis.Value(SqlTotalsArticle.OtherCost).Value);
        Check(Transport().TransportNote!.Equals(SqlWriteValue.From("")),"Independent article inverse overwrote the peer calculator note.");
        Check(Execute(staleNote.Intent,staleNote).State==SqlWriteExecutionState.Rejected,
            "Manual cost accepted a changed calculator note.");
        AV(SqlTotalsArticle.TransportCost,120d);
        SaveA(peerClear.CreateInverse(peer,peerClearAck,Guid.NewGuid()));
        var manual=ManualTransport(transportOriginal,-15m);
        var manualAck=SaveA(manual);
        AV(SqlTotalsArticle.TransportCost,-15d);
        Check(manualAck.Receipt?.Changes.Count==2 && Transport().TransportNote!.Equals(SqlWriteValue.From("")),
            "Manual cost/note receipt incomplete.");
        var undoManual=manual.CreateInverse(session,manualAck,Guid.NewGuid());
        SaveA(undoManual);
        Check(Transport().TransportNote!.Equals(transportOriginal.TransportNote),"Manual cost inverse lost calculator JSON or trailing space.");
        AV(SqlTotalsArticle.TransportCost,120d);
        var signedTransport=Transport(signedContract);
        var signedManual=ManualTransport(signedTransport,42m);
        var signedManualAck=SaveA(signedManual);
        AV(SqlTotalsArticle.TransportCost,42d,signedContract);
        SaveA(signedManual.CreateInverse(session,signedManualAck,Guid.NewGuid()));
        AV(SqlTotalsArticle.TransportCost,signedTransport.Value(SqlTotalsArticle.TransportCost).Value,signedContract);
        var noteFault=ManualTransport(transportOriginal,-17m);
        var notePrepared=SqlWriteExecutor.Prepare(noteFault.Intent,noteFault);
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            var prior=SqlWritePreparation.Read(conn,fault,notePrepared.ExecutionScope,notePrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce);
            Check(prior.State==SqlWriteJournalState.NotRecorded,"Transport note fault needs a fresh operation.");
            using var trigger=new SqlCommand("""
                CREATE TRIGGER dbo.s1_fixture_transport_after_audit ON dbo.change_log AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE c SET transport_note=N' ' FROM dbo.contracts c
                    WHERE c.transport_cost=-17 AND EXISTS(SELECT 1 FROM inserted i WHERE i.contract_id=c.id AND i.entity=N'contract');
                END;
                """,conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=noteFault.Apply(conn,fault,noteFault.Intent); }
            catch(SqlWriteDependencyException ex) when(ex.Message=="Transport note verification changed the selected value.")
            { refused=true; }
            finally { fault.Rollback(); }
            Check(refused,"Manual transport accepted post-audit note mutation.");
        }
        Check(Transport().TransportNote!.Equals(transportOriginal.TransportNote),"Faulted manual cost changed transport note.");
        AV(SqlTotalsArticle.TransportCost,120d);

        // The Materials dialog owns cost, customer amount and calculation note
        // together. The supplier projection is bound to the initial request,
        // not to its historical inverse.
        IReadOnlyList<SqlServerCostOperations.SupplierCost> Suppliers(int doc) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>SqlServerCostOperations.ReadSupplierCosts(conn,tx,doc,false,ct),default)
                .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        SqlTotalsArticleCommand Calculator(SqlTotalsArticleOriginal basis,decimal? cost,decimal sale,string note,
            IReadOnlyList<SqlServerCostOperations.SupplierCost> suppliers,bool preserveNote=false) =>
            SqlTotalsArticleCommand.CreateOwnedTransport(nonce,basis,Guid.NewGuid(),session,cost,sale,note,suppliers,
                Guid.NewGuid(),preserveNote);
        var calculatorBasis=Transport();
        var suppliers=Suppliers(contract);
        decimal? NativeAmount(SqlTotalsArticleOriginal basis,SqlTotalsArticle field) =>
            basis.Value(field).Value is double raw ? Convert.ToDecimal(raw) : null;
        var unchangedCost=NativeAmount(calculatorBasis,SqlTotalsArticle.TransportCost);
        var unchangedSale=NativeAmount(calculatorBasis,SqlTotalsArticle.TransportAmount)??0m;
        var unchangedCalculator=Calculator(calculatorBasis,unchangedCost,unchangedSale,
            calculatorBasis.TransportNote!.Value as string??"",[],preserveNote:true);
        Check(unchangedCalculator.Intent.Changes.All(c=>c.Expected.Equals(c.Desired)) &&
            !unchangedCalculator.Intent.Expectations.Any(e=>e.Target==calculatorBasis.TransportSupplierBasisTarget),
            "Reopened calculator replaced native values or read an unused supplier basis.");
        SaveA(unchangedCalculator);
        Check(calculatorBasis.SameTransportEvidence(Transport()),"Reopened calculator changed native evidence.");
        Refuse<ArgumentException>(()=>Calculator(calculatorBasis,(unchangedCost??0m)+1m,unchangedSale,
            "",[],preserveNote:true));
        var saleOnly=Calculator(calculatorBasis,unchangedCost,unchangedSale+1m,"",[],preserveNote:true);
        var saleOnlyAck=SaveA(saleOnly);
        Check(Transport().TransportNote!.Equals(calculatorBasis.TransportNote) &&
            Transport().Value(SqlTotalsArticle.TransportCost).Equals(calculatorBasis.Value(SqlTotalsArticle.TransportCost)),
            "Customer-only calculator change modified the cost or prior note.");
        SaveA(saleOnly.CreateInverse(session,saleOnlyAck,Guid.NewGuid()));
        Check(calculatorBasis.SameTransportEvidence(Transport()),"Customer-only inverse lost original evidence.");
        const string calculatedNote="{\"sup\":[],\"pct\":5,\"base\":2500,\"sum\":125}";
        var staleSupplier=Calculator(calculatorBasis,125m,205m,calculatedNote,
            suppliers.Append(new SqlServerCostOperations.SupplierCost("stale supplier fixture",1m,1,0,false)).ToArray());
        Check(Execute(staleSupplier.Intent,staleSupplier).State==SqlWriteExecutionState.Rejected &&
            calculatorBasis.SameTransportEvidence(Transport()),"Stale supplier calculation partially wrote transport.");
        var calculated=Calculator(calculatorBasis,125m,205m,calculatedNote,suppliers);
        var calculatedAck=SaveA(calculated);
        Check(calculatedAck.Receipt?.Changes.Count==3 &&
            Transport().TransportNote!.Equals(SqlWriteValue.From(calculatedNote)), "Calculator receipt lost a field.");
        AV(SqlTotalsArticle.TransportCost,125d);
        AV(SqlTotalsArticle.TransportAmount,205d);
        var calculatedUndo=calculated.CreateInverse(session,calculatedAck,Guid.NewGuid());
        Check(!calculatedUndo.Intent.Expectations.Any(e=>e.Target==calculatorBasis.TransportSupplierBasisTarget),
            "Historical inverse attempted to recalculate supplier purchases.");
        SetP(SqlProcurementField.Note,"peer during transport history");
        var calculatedUndone=SaveA(calculatedUndo);
        Check(calculatorBasis.SameTransportEvidence(Transport()),"Transport undo lost native before values.");
        PV(SqlProcurementField.Note,"peer during transport history");
        var calculatedRedo=calculatedUndo.CreateInverse(session,calculatedUndone,Guid.NewGuid());
        var calculatedRedone=SaveA(calculatedRedo);
        AV(SqlTotalsArticle.TransportCost,125d);
        AV(SqlTotalsArticle.TransportAmount,205d);
        Check(Transport().TransportNote!.Equals(SqlWriteValue.From(calculatedNote)),"Transport redo lost note.");
        SaveA(calculatedRedo.CreateInverse(session,calculatedRedone,Guid.NewGuid()));
        Check(calculatorBasis.SameTransportEvidence(Transport()),"Transport reset lost original.");

        var signedCalculatorBasis=Transport(signedContract);
        var signedSale=signedCalculatorBasis.Value(SqlTotalsArticle.TransportAmount).Value is double rawSale
            ? Convert.ToDecimal(rawSale) : 0m;
        Refuse<SqlWriteDependencyException>(()=>Calculator(signedCalculatorBasis,43m,signedSale+1m,"",[]));
        var signedCalculator=Calculator(signedCalculatorBasis,43m,signedSale,"",[]);
        var signedCalculatorAck=SaveA(signedCalculator);
        AV(SqlTotalsArticle.TransportCost,43d,signedContract);
        AV(SqlTotalsArticle.TransportAmount,signedCalculatorBasis.Value(SqlTotalsArticle.TransportAmount).Value,signedContract);
        SaveA(signedCalculator.CreateInverse(session,signedCalculatorAck,Guid.NewGuid()));
        Check(signedCalculatorBasis.SameTransportEvidence(Transport(signedContract)),
            "Signed calculator inverse changed customer amount or native note.");

        SqlTotalsArticleOriginal LegalTransport(int doc,string kind) =>
            SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,
                (conn,tx,ct)=>SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,doc,kind,ct,includeTransportNote:true),default)
                .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var legalMainTransport=LegalTransport(legal[0].Document,"main");
        var legalAnnexTransport=LegalTransport(legal[1].Document,"dop");
        var mainTransportEdit=Calculator(legalMainTransport,31.25m,41.25m,"",[]);
        var annexTransportEdit=Calculator(legalAnnexTransport,22.5m,32.5m,"",[]);
        Check(!mainTransportEdit.PrepareScope(mainTransportEdit.Intent)
            .ConflictsWith(annexTransportEdit.PrepareScope(annexTransportEdit.Intent)),
            "Independent legal transport calculator groups share exclusive scope.");
        var annexTransportAck=SaveA(annexTransportEdit);
        var mainTransportAck=SaveA(mainTransportEdit);
        Check(LegalTransport(legal[0].Document,"main").Value(SqlTotalsArticle.TransportAmount).Equals(SqlWriteValue.From(41.25d)) &&
            LegalTransport(legal[1].Document,"dop").Value(SqlTotalsArticle.TransportCost).Equals(SqlWriteValue.From(22.5d)),
            "Legal calculator did not preserve independent document values.");
        SaveA(mainTransportEdit.CreateInverse(session,mainTransportAck,Guid.NewGuid()));
        Check(legalMainTransport.SameTransportEvidence(LegalTransport(legal[0].Document,"main")) &&
            LegalTransport(legal[1].Document,"dop").Value(SqlTotalsArticle.TransportAmount).Equals(SqlWriteValue.From(32.5d)),
            "Legal calculator inverse touched peer annex.");
        SaveA(annexTransportEdit.CreateInverse(session,annexTransportAck,Guid.NewGuid()));
        Check(legalAnnexTransport.SameTransportEvidence(LegalTransport(legal[1].Document,"dop")),
            "Annex calculator inverse lost native evidence.");

        // Exercise the new workbook source on the real linked legal act
        // fixture (not just an invented owner/header in a pure test).
        var workbookTransport=SqlFeedSnapshot.RunOwnedSchema32Async(cs,nonce,(conn,tx,ct)=>
        {
            var owner=SqlTotalsArticleOriginal.ReadDirectOwned(conn,tx,linkedKs.Annex,"dop",ct,includeTransportNote:true);
            var view=SqlServerCostSummary.Summary(conn,linkedKs.Annex,out _,out _,ct,tx,32);
            var cursor=SqlFeedSnapshot.CaptureSchema32ReadCursor(conn,tx,ct);
            return SqlSummaryPriceExchange.CaptureTransport(owner,view,cursor,conn.DataSource,conn.Database,nonce)
                ?? throw new InvalidDataException("Missing linked legal transport workbook.");
        },default).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var workbookEdit=SqlSummaryPriceExchange.TransportCommand(workbookTransport,new Dictionary<long,string>
        {
            [(long)SqlTotalsArticle.TransportCost]="31.125",
            [(long)SqlTotalsArticle.TransportAmount]="42.125"
        },nonce,session);
        var workbookPrepared=SqlWriteExecutor.Prepare(workbookEdit.Intent,workbookEdit);
        Check(workbookEdit.RequiresLegalTransportJournalProof,"Legal transport workbook omitted terminal journal proof.");
        using(var conn=SqlWriteClientAdmission.OpenOwnedFixtureTransport(cs,nonce))
        using(var fault=conn.BeginTransaction(IsolationLevel.ReadCommitted))
        {
            SqlWriteClientAdmission.RequireOwnedFixture(conn,fault,nonce);
            Check(SqlWritePreparation.Read(conn,fault,workbookPrepared.ExecutionScope,workbookPrepared.Intent,
                admitMissing:true,schema32FixtureNonce:nonce).State==SqlWriteJournalState.NotRecorded,"Workbook fault needs a fresh operation.");
            using var trigger=new SqlCommand(FormattableString.Invariant($"""
                CREATE TRIGGER dbo.s1_fixture_transport_workbook_journal ON dbo.gmc_write_operations AFTER INSERT AS
                BEGIN
                    SET NOCOUNT ON;
                    UPDATE dbo.acts SET pnr_amount=COALESCE(pnr_amount,0)+1 WHERE contract_id={linkedKs.Main}
                        AND signed=1 AND EXISTS(SELECT 1 FROM inserted WHERE operation_id='{workbookEdit.Intent.OperationId:D}');
                END;
                """),conn,fault);
            trigger.ExecuteNonQuery();
            var refused=false;
            try { _=workbookEdit.ApplyAndRecordLegalTransport(conn,fault,workbookEdit.Intent); }
            catch(SqlWriteDependencyException)
            { refused=SqlWriteReceiptStore.Lookup(conn,fault,workbookEdit.Intent).State==SqlWriteJournalState.Recorded; }
            finally { fault.Rollback(); }
            Check(refused,"Linked legal workbook accepted a signed peer mutation after journal.");
        }
        var workbookAck=SaveA(workbookEdit);
        Check(!workbookAck.AlreadyRecorded && ReadLegalFinance(linkedKs.Main,"main").NativeActs.SequenceEqual(ksBefore.NativeActs) &&
            ReadLegalFinance(linkedKs.Annex,"dop").NativeActs.SequenceEqual(annexBefore.NativeActs),
            "Legal transport workbook changed native historical acts or replayed a failed receipt.");
        SaveA(workbookEdit.CreateInverse(session,workbookAck,Guid.NewGuid()));
        Check(workbookTransport.Transport!.SameTransportEvidence(LegalTransport(linkedKs.Annex,"dop")),
            "Workbook transport inverse lost native originals.");

        Pass("s1_schema32_summary_transport_cost_note_exact_history_signed_and_post_audit_rollback");

        var articleBoot=SqlTotalsArticleFeed.CaptureOwnedSchema32Async(cs,nonce,contract,SqlPositionFeedFields.ContractTotalsArticles)
            .WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        var articleGate=new SqlNoteFeedPublicationGate(articleBoot.View,articleBoot.Cursor);
        articleGate.SetPending(contract,SqlPositionFeedFields.PnrCost,true);
        SetP(SqlProcurementField.Note,"unrelated procurement");
        SetA(SqlTotalsArticle.ReserveCost,21m);
        var articleRefresh=Poll(articleGate);
        var merged=articleBoot.Original.MergeObserved(articleRefresh);
        Check(articleRefresh.ArticleFields==SqlPositionFeedFields.ReserveCost &&
            Equals(merged.Value(SqlTotalsArticle.ReserveCost).Value,21d) &&
            merged.Value(SqlTotalsArticle.PnrCost).Equals(articleBoot.Original.Value(SqlTotalsArticle.PnrCost)) &&
            articleGate.ConfirmPublished(articleRefresh),"Article feed replaced unrelated pending value.");
        SetA(SqlTotalsArticle.PnrCost,23m);
        var blocked=Poll(articleGate);
        Check(blocked.State==SqlNoteFeedRefreshState.DeferredPendingInput && articleGate.Reject(blocked),"Article feed skipped pending change.");
        articleGate.SetPending(contract,SqlPositionFeedFields.PnrCost,false);
        var converged=Poll(articleGate);
        Check(converged.State==SqlNoteFeedRefreshState.Ready &&
            Equals(merged.MergeObserved(converged).Value(SqlTotalsArticle.PnrCost).Value,23d) &&
            articleGate.ConfirmPublished(converged),"Article feed failed to converge.");
        articleGate.Close();
        Pass("s1_schema32_article_feed_pending_and_independent_procurement");

        // One mixed-domain FIFO on the same contract. A proved isolated
        // procurement conflict must not block a previously reserved article
        // or unrelated position input. No new submissions after the conflict.
        var staleCost=P(id,SqlProcurementField.FactCost);
        var staleProc=Proc(staleCost,"127");
        var queuedIndependentArticle=Article(A(),SqlTotalsArticle.OtherCost,29m);
        var noteOriginal=SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,row+500)])[0];
        var independentNote=SqlSchema32NoteCommand.Create(nonce,noteOriginal,Guid.NewGuid(),session,"mixed FIFO");
        SaveP(Proc(staleCost,"128",peer));
        var orderGate=new OrderedWriteGate();
        using var hold=orderGate.Reserve();
        var queue=new ContractCellSaveQueue(new SqlWriteQueueMode(session,epoch,
            command=>Task.FromResult(SqlWriteExecutor.ExecutePrepared(cs,command))));
        var first=queue.EnqueueScoped(SqlWriteExecutor.Prepare(staleProc.Intent,staleProc),orderGate.Reserve());
        var second=queue.EnqueueScoped(SqlWriteExecutor.Prepare(queuedIndependentArticle.Intent,queuedIndependentArticle),orderGate.Reserve());
        var third=queue.EnqueueScoped(SqlWriteExecutor.Prepare(independentNote.Intent,independentNote),orderGate.Reserve());
        hold.Dispose();
        var receipts=Task.WhenAll(first,second,third).WaitAsync(TimeSpan.FromSeconds(60)).GetAwaiter().GetResult();
        queue.SealScopedAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        Check(receipts[0].IsolatedConflict && receipts[1].Saved && receipts[2].Saved && queue.Blocked,
            "Mixed-domain FIFO lost an independent reserved edit.");
        PV(SqlProcurementField.FactCost,128d);
        AV(SqlTotalsArticle.OtherCost,29d);
        Check(Equals(SqlSchema32NoteCommand.CaptureOwned(cs,nonce,[((long)contract,row+500)])[0].OriginalNote.Value,"mixed FIFO"),
            "Independent note was not persisted.");
        Pass("s1_schema32_procurement_conflict_drains_independent_article_and_note_in_same_fifo");

        var delayedP=Proc(P(id,SqlProcurementField.FactCost),"126");
        var delayedA=Article(A(),SqlTotalsArticle.ReserveCost,22m);
        return new(outcomes.ToArray(),[new(costRedo.Intent,delayedP.Intent,delayedP),
            new(articleRedo.Intent,delayedA.Intent,delayedA)]);
    }
}
