using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

public sealed class ScopedMaterialsInvoiceFactGroupSourceTests
{
    [Fact]
    public void GroupFactUsesWholeShownGroupAndTerminalMembershipProof()
    {
        var grid = Source("App/EstimateView.Materials.cs");
        var fact = Source("App/EstimateView.Materials.InvoiceFact.cs");
        var command = Source("Core/Db/SqlProcurementFieldCommand.cs");
        var group = Source("Core/Db/SqlCostGroupOriginal.cs");

        Assert.Contains("PrepareScopedMaterialsInvoiceFactGroup(nonce, ids, value, groups.Single())", grid);
        Assert.Contains("_materialsTop.Where", fact);
        Assert.Contains(".Select(source => source.Id).Order().SequenceEqual(ids)", fact);
        Assert.Contains("ids.All(id => MatchesScopedMaterialsInvoiceFact(basis, id))", fact);
        Assert.Contains("original.ProcurementId == source.NativeProcurementId", fact);
        Assert.Contains("null => source.Fact is null", fact);
        Assert.Contains("FromOwnedMaterialInvoiceFacts(rows, groupKey)", command);
        Assert.Contains("result.RequireOwnedMaterialIdentities(identities)", group);
        var readback = command[command.IndexOf("internal IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> ReadRequestReceiptValues(", StringComparison.Ordinal)..];
        Assert.Contains("materialGroup?.RequireCurrent(connection, transaction);", readback);
        var terminal = command[command.IndexOf("internal SqlWriteReceipt ApplyAndRecord(", StringComparison.Ordinal)..];
        Assert.True(terminal.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal) <
            terminal.IndexOf("ReadRequestReceiptValues(", StringComparison.Ordinal));
        Assert.Contains("receipt.Changes.Any(change =>", terminal);
        Assert.Contains("materialGroup, reverse, materialInvoiceFact", command);
    }

    [Theory]
    [InlineData(0)] // standalone root
    [InlineData(1)] // component
    [InlineData(2)] // identical native group with a zero no-op
    public void MaterialReceiptReadbackReadsOnlyItsExactNativeValues(int mode)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var original = NativeFact(41, 90, null, epoch, mode == 1 ? 17L : null);
        var command = mode == 2 ? SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFactGroup(nonce,
            [original, NativeFact(42, 85, 0d, epoch)], Guid.NewGuid(), session, "0", ("Фланец", "шт"), Guid.NewGuid()) :
            SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(nonce, original, Guid.NewGuid(), session, "0");
        SqlWriteReceipt Receipt(SqlProcurementFieldCommand action) => new(action.Intent, action.Intent.Changes.Select(change =>
            new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));
        var undo = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, Receipt(command)), Guid.NewGuid());
        var redo = undo.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, Receipt(undo)), Guid.NewGuid());
        foreach (var action in new[] { command, undo, redo })
        {
            var receipt = Receipt(action);
            var native = receipt.Changes.ToDictionary(change => change.Target, change => change.After);
            var reads = 0;
            IReadOnlyDictionary<SqlWriteTarget, SqlWriteValue> Read() { reads++; return native; }
            Assert.Null(action.MatchOwnedMaterialReceipt(99, nonce, epoch, session, receipt, Read));
            Assert.Null(action.MatchOwnedMaterialReceipt(12, "foreign", epoch, session, receipt, Read));
            Assert.Null(action.MatchOwnedMaterialReceipt(12, nonce, Guid.NewGuid(), session, receipt, Read));
            Assert.Null(action.MatchOwnedMaterialReceipt(12, nonce, epoch, Guid.NewGuid(), receipt, Read));
            Assert.Null(action.MatchOwnedMaterialReceipt(12, nonce, epoch, session,
                Receipt(ReferenceEquals(action, command) ? undo : command), Read));
            Assert.Equal(0, reads);
            Assert.Same(native, action.MatchOwnedMaterialReceipt(12, nonce, epoch, session, receipt, Read));
            Assert.Equal(1, reads);
            var changed = receipt.Changes.Single(change => change.Target.Id == 90);
            native[changed.Target] = SqlWriteValue.From(changed.After.Value is null ? 0d : null);
            Assert.Null(action.MatchOwnedMaterialReceipt(12, nonce, epoch, session, receipt, Read));
            native.Remove(changed.Target);
            Assert.Null(action.MatchOwnedMaterialReceipt(12, nonce, epoch, session, receipt, Read));
            native[changed.Target] = changed.After;
            native.Add(new(SqlWriteEntity.Procurement, 999, "cost_price"), changed.After);
            Assert.Null(action.MatchOwnedMaterialReceipt(12, nonce, epoch, session, receipt, Read));
        }
        var route = Source("App/EstimateView.ScopedDiscount.cs");
        Assert.Contains("procurement.ReadOwnedMaterialReceiptValues(conn, tx, _contractId, nonce, cursor.ProtocolEpoch, literalSession, materialAck.Receipt, ct,out summarySupplierNative,", route);
        Assert.Contains("invoice.ReadOwnedMaterialReceiptValues(conn, tx, _contractId, nonce, cursor.ProtocolEpoch, literalSession, receipt, ct)", route);
        var reader = Source("Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("()=>ReadRequestReceiptValues(connection,transaction,contractId,token,out actual,capturePeer)", reader);
        Assert.Contains("if (supplierTransition is not null) return null;", reader);
    }

    [Fact]
    public void StandaloneMaterialAckAdvancesExistingTypedMapsOnlyAfterCompleteOwnWindow()
    {
        var src=Source("App/EstimateView.ScopedMaterialsAckReadback.cs");
        Assert.Contains("page.HasSilentJournalEntries",src);
        Assert.Contains("notification.RequestFingerprint!=receipt.RequestFingerprint",src);
        Assert.Contains("SqlLinkedFinancialGraph.Same(before.Graph,after.Graph)",src);
        Assert.Contains("captured.SameEvidence(prior)",src);
        Assert.Contains("supplierOriginal.SameEvidence(prior)",src);
        Assert.Contains("rebuildSupplierRoles |= !StableMaterialInvoiceOperands(prior,current)",src);
        Assert.Contains("ReadScopedMaterialsSuppliers(conn,tx,checked((int)owner.ContractId),projected,terminal.Cursor,kinds,token,",src);
        Assert.Contains("companyFirstHint: owner is { Kind: \"kp\", CompanyId: > 0, Locked: false, StageOf: null, BaseContractId: null, AgreementId: null }",src);
        Assert.Contains("!MatchesMaterialSupplierRoles(roles,refreshed)",src);
        Assert.Contains("roles=refreshed;",src);
        Assert.Contains("SamePeerRoles(expected,actual,static (a,b)=>a.SameEvidence(b),selected)",src);
        Assert.Contains("OriginalsMatch(expected.InvoiceFact.Originals,actual.InvoiceFact.Originals)",src);
        Assert.Contains("SamePeerRoles(expected.Absent,actual.Absent,static (a,b)=>a==b)",src);
        Assert.Contains("row.ConfirmSupplierCreationReadback(absence,proof,creation.Delete,sale,plan)",src);
        Assert.Contains("!MatchesMaterialCreationRoles(roles,refreshed,creation!,ids)",src);
        Assert.Contains("ReadScopedMaterialsCells(conn,tx,nonce,checked((int)owner.ContractId),common,terminal.Cursor",src);
        Assert.Contains("row.ConfirmProcurementReadback(prior,current,sale,plan)",src);
        Assert.Contains("Originals=facts??invoice.Originals",src);
        Assert.Contains("Originals=suppliers",src);
        Assert.Contains("newSource.Length>oldSource.Length",src);
        Assert.Contains("WithFinancialRootSeries(financial,newMarkup?.Originals,token,materialsSale:true)",src);
        Assert.Contains("PrepareMaterialsProjection(projected,material.Options,token,previousCounts:material.Counts)",src);
        var route=Source("App/EstimateView.ScopedDiscount.cs");
        Assert.Contains("structural is not null)",route);
        Assert.Contains("PrepareConfirmedMaterialsProcurementRead(conn,tx,nonce,materialProcurement,materialTerminal,document,page,enabled,summarySupplierNative,supplierCreationNative,materialPeer,ct)",route);
        Assert.Contains("authoritative complete Materials fallback",route);
    }

    [Fact]
    public void AtomicFactGroupRetainsNullZeroAndBothPhysicalTargetsThroughOwnUndo()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        var rows = new[] { NativeFact(41, 90, 0d, epoch), NativeFact(42, 85, null, epoch) };
        var command = SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFactGroup(Guid.NewGuid().ToString("N"),
            rows, Guid.NewGuid(), session, "0", ("Фланец", "шт"), group);
        var intent = command.Intent;
        Assert.Equal(group, intent.AtomicGroupId);
        Assert.Equal(new long[] { 85, 90 }, intent.Changes.Select(change => change.Target.Id));
        Assert.Null(intent.Changes[0].Expected.Value);
        Assert.Equal(0d, intent.Changes[1].Expected.Value);
        Assert.All(intent.Changes, change => Assert.Equal(0d, change.Desired.Value));

        var membership = Assert.Single(intent.Expectations, evidence => evidence.Target.Field == "display_group");
        Assert.Equal(SqlWriteEntity.Contract, membership.Target.Entity);
        var scope = command.PrepareScope(intent).Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, 12, SqlWriteScopeRole.Membership),
            SqlWriteLockMode.Shared), scope);
        foreach (var row in rows)
        {
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Procurement, row.ProcurementId,
                SqlWriteScopeRole.Field, "cost_price"), SqlWriteLockMode.Exclusive), scope);
            Assert.Contains(intent.Expectations, evidence => evidence.Target == row.Target("position_id") &&
                Equals(evidence.Expected.Value, row.PositionId));
        }

        // Include the second row's exact no-op witness in the confirmed receipt.
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(change =>
            new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired)));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), result, Guid.NewGuid()));
        var undo = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.True(undo.IsMaterialInvoiceFact);
        Assert.Equal(group, undo.Intent.AtomicGroupId);
        Assert.Contains(membership, undo.Intent.Expectations);
        Assert.Equal(intent.Changes.Select(change => change.Target), undo.Intent.Changes.Select(change => change.Target));
        Assert.All(undo.Intent.Changes, change => Assert.Equal(0d, change.Expected.Value));
        Assert.Null(undo.Intent.Changes[0].Desired.Value);
        Assert.Equal(0d, undo.Intent.Changes[1].Desired.Value);
    }

    [Fact]
    public void ClearingWholeGroupPreservesExactZeroAndNullAcrossUndoAndRedo()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var group = Guid.NewGuid();
        var command = SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFactGroup(Guid.NewGuid().ToString("N"),
            [NativeFact(41, 90, 0d, epoch), NativeFact(42, 85, null, epoch)],
            Guid.NewGuid(), session, "", ("Фланец", "шт"), group);
        Assert.All(command.Intent.Changes, change => Assert.Null(change.Desired.Value));

        SqlWriteExecutionResult Confirm(SqlProcurementFieldCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(change =>
                new SqlWriteAppliedChange(change.Target, change.Expected, change.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.All(undo.Intent.Changes, change => Assert.Null(change.Expected.Value));
        Assert.Null(undo.Intent.Changes[0].Desired.Value);
        Assert.Equal(0d, undo.Intent.Changes[1].Desired.Value);
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(group, redo.Intent.AtomicGroupId);
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        var membership = Assert.Single(command.Intent.Expectations, item => item.Target.Field == "display_group");
        Assert.Contains(membership, redo.Intent.Expectations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplicitMultiClearUsesOnlySelectedExistingFactsAndRestoresEachNativeValue(bool components)
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var nonce = Guid.NewGuid().ToString("N");
        var rows = new[] { NativeFact(41, 90, 0d, epoch, parent: components ? 17L : null),
            NativeFact(42, 85, 17.125d, epoch, parent: components ? 18L : null),
            NativeFact(43, 86, null, epoch, parent: components ? 17L : null) };
        var command = SqlProcurementFieldCommand.ClearOwnedSelectedMaterialFacts(nonce, rows, Guid.NewGuid(), session);
        Assert.True(command.IsMaterialInvoiceFact);
        Assert.NotNull(command.Intent.AtomicGroupId);
        Assert.DoesNotContain(command.Intent.Expectations, x => x.Target.Field == "display_group");
        Assert.All(command.Intent.Changes, x =>
        {
            Assert.Equal("cost_price", x.Target.Field);
            Assert.Null(x.Desired.Value);
        });
        foreach (var row in rows)
            Assert.Contains(command.Intent.Expectations, x =>
                x.Target == new SqlWriteTarget(SqlWriteEntity.Position, row.PositionId, "parent_id") &&
                Equals(x.Expected.Value, row.NativeParentId));
        SqlWriteExecutionResult Confirm(SqlProcurementFieldCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.Equal(new object?[] { 17.125d, null, 0d }, undo.Intent.Changes.Select(x => x.Desired.Value));
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(command.Intent.Changes.ToArray(), redo.Intent.Changes.ToArray());
        Assert.Throws<SqlWriteDependencyException>(() => SqlProcurementFieldCommand.ClearOwnedSelectedMaterialFacts(nonce,
            [rows[0], NativeFact(44, 91, 2d, epoch, parent: components ? null : 17L)], Guid.NewGuid(), session));
    }

    [Fact]
    public void ComponentClearKeepsOneExactSelectionAndFifoFence()
    {
        var grid = Source("App/EstimateView.Materials.cs");
        Assert.Contains("r.IsSub != rows[0].IsSub", grid);
        Assert.Contains("field == \"cost_price\" && selection.Length > 1", grid);
        Assert.Contains("ownerBeforeAdmission: exactClear ? ExactClearCurrent : null", grid);
        var fact = Source("App/EstimateView.Materials.InvoiceFact.cs");
        Assert.Contains("ClearOwnedSelectedMaterialFacts(nonce", fact);
        Assert.Contains("original.NativeParentId == source.ParentId", fact);
        Assert.Contains("original.ProcurementId == source.NativeProcurementId", fact);
    }

    [Fact]
    public void ComponentFactUsesExactParentScopeAndOwnUndoRedo()
    {
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var component = NativeFact(42, 85, null, epoch, parent: 41);
        Assert.False(SqlProcurementFieldCommand.IsMaterialInvoiceFactOriginal(component));
        Assert.True(SqlProcurementFieldCommand.IsMaterialComponentInvoiceFactOriginal(component));
        var command = SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(Guid.NewGuid().ToString("N"),
            component, Guid.NewGuid(), session, "12.5");
        Assert.True(command.IsMaterialInvoiceFact);
        var intent = command.Intent;
        var change = Assert.Single(intent.Changes);
        Assert.Equal(SqlWriteEntity.Procurement, change.Target.Entity);
        Assert.Equal("cost_price", change.Target.Field);
        Assert.Null(change.Expected.Value);
        Assert.Equal(12.5d, change.Desired.Value);
        Assert.Contains(intent.Expectations, evidence =>
            evidence.Target == new SqlWriteTarget(SqlWriteEntity.Position, 42, "parent_id") &&
            Equals(evidence.Expected.Value, 41L));
        var scope = command.PrepareScope(intent).Requests;
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Procurement, 85, SqlWriteScopeRole.Field, "cost_price"),
            SqlWriteLockMode.Exclusive), scope);
        Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, 41, SqlWriteScopeRole.Structure),
            SqlWriteLockMode.Shared), scope);

        SqlWriteExecutionResult Confirm(SqlProcurementFieldCommand action) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(action.Intent, action.Intent.Changes.Select(item =>
                new SqlWriteAppliedChange(item.Target, item.Expected, item.Desired))));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.True(undo.IsMaterialInvoiceFact);
        Assert.Equal(12.5d, Assert.Single(undo.Intent.Changes).Expected.Value);
        Assert.Null(Assert.Single(undo.Intent.Changes).Desired.Value);
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal(12.5d, Assert.Single(redo.Intent.Changes).Desired.Value);
        Assert.Contains(redo.Intent.Expectations, evidence =>
            evidence.Target == new SqlWriteTarget(SqlWriteEntity.Position, 42, "parent_id") &&
            Equals(evidence.Expected.Value, 41L));

        var commandSource = Source("Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("IsMaterialComponentInvoiceFactOriginal", commandSource);
        Assert.Contains("materialSupplier || materialInvoiceFact, materialInvoiceFact", commandSource);
        var read = Source("Core/Db/SqlPlainPositionRead.cs");
        Assert.Contains("materialInvoiceFact ? OwnedMaterialSupplierTemplate.Replace(", read);
        Assert.Contains("\"WHERE c.id=requested.contract_id\", \"WHERE \" + MaterialInvoiceFactEligibility",read);
        Assert.Contains("c.kind=N'kp' AND c.stage_of IS NULL AND c.locked=0",read);
        Assert.Contains("fact_parent.id=p.parent_id AND fact_parent.system_id=p.system_id AND fact_parent.parent_id IS NULL",read);
    }

    [Theory]
    [InlineData(false, null, "0", 0, true)]
    [InlineData(false, 4.0, "", 6, true)]
    [InlineData(true, null, "0", 0, true)]
    [InlineData(true, 4.0, "", 6, true)]
    [InlineData(false, null, "0", 0, false)]
    [InlineData(false, 0.0, "", 0, false)]
    public void ActualFactReprojectsCompleteNativeMaterialAndSummaryAmounts(bool component, double? previous,
        string input, int effective, bool hasPlan)
    {
        var epoch=Guid.NewGuid(); var session=Guid.NewGuid(); var nonce=Guid.NewGuid().ToString("N");
        var rootId=41L; var leafId=component ? 42L : rootId;
        var original=NativeFact(leafId,85,previous,epoch,component ? rootId : null);
        var command=SqlProcurementFieldCommand.CreateOwnedMaterialInvoiceFact(nonce,original,Guid.NewGuid(),session,input);
        var writer=SqlWriteExecutor.Prepare(command.Intent,command);
        var native=Money.FromDouble(previous ?? 0d);
        decimal? old=previous.HasValue ? native : null;
        var leaf=new CostMaterialsPosition(leafId,14,component ? rootId : null,"Фланец","шт",3m,10m,hasPlan ? 6m : null,old,"","","",false)
            {NativeProcurementId=85};
        var root=component ? leaf with {Id=rootId,ParentId=null,Fact=null,Plan=2m,NativeProcurementId=null,Qty=2m} : leaf;
        var sibling=leaf with {Id=leafId+1,Fact=null,Plan=5m,NativeProcurementId=null,Qty=1m};
        var materials=new CostMaterialsData([(14,"Система",false,null)],component ? [root,leaf,sibling] : [leaf],0m,null,false);
        var terms=new TotalsContract(12,"kp","test",20m,"sum",0m,7m,0m,0m,0m);
        var contract=Totals.CalculateOne(new TagRules(),terms,[new TotalsSystem(14,0m)],[new TotalsPosition(14,root.Qty,root.Price,0m,false,false)],1);
        var doc=new EstimateDocument(12,"","","","","test",20m,false,false,"",1,1,[],[],contract);
        var next=leaf with {Fact=input=="" ? null : 0m};
        var image=Assert.IsType<AcceptedMoneyImage>(AcceptedMoneyImage.FromMaterialFacts(doc,materials,writer,
            new Dictionary<long,SqlProcurementFieldOriginal>{{leafId,original}},new Dictionary<long,CostMaterialsPosition>{{leafId,leaf}},
            new Dictionary<long,CostMaterialsPosition>{{leafId,next}},default));
        Assert.Same(doc,image.Document);
        var cursor=new SqlWriteFeedCursor(epoch,80,7,48);
        HashSet<string> kinds=[writer.Intent.Kind];
        var checkpoint=new SqlFeedSnapshot.OwnedProjectionCheckpoint(cursor,kinds,false,false);
        Assert.True(image.OwnsColdCheckpoint(writer,doc,nonce,session,cursor,kinds,checkpoint));
        Assert.False(image.OwnsColdCheckpoint(writer,doc,nonce,session,cursor,kinds,checkpoint with {Cursor=new(epoch,81,7,48)}));
        var expected=component ? root.Qty*root.Plan!.Value + leaf.Qty*effective + 5m : leaf.Qty*effective;
        var raw=new CostSummaryRow(rootId,14,"Фланец","шт",root.Qty,"",0,0,0,0,false,false,false,false,
            root.UnitCost,root.Price,2m,8m,root.Fact.HasValue,root.Plan,false,false,FactPrice:root.Fact)
            {ProcurementIdentityKnown=true,NativeProcurementId=root.NativeProcurementId};
        var summaryRow=SqlServerCostSummary.FinalizeRow(raw,component ? leaf.Qty*leaf.UnitCost!.Value + 5m : null);
        var summary=new CostSummaryData([(14,"Система",false)],[summaryRow],[],[],contract.Smr)
        {DocumentTotals=contract,PlanComponents=component ? [new(leafId,rootId,14,85,old.HasValue),new(sibling.Id,rootId,14,null,false)] : []};
        var projected=Assert.IsType<CostSummaryAmounts.Snapshot>(image.ProjectSummary(summary,CostSummaryAmounts.PrepareSnapshot(summary),default,materials));
        Assert.Equal(expected,projected.Amounts.MaterialCost);
        Assert.Equal(!component && !hasPlan && input=="",Assert.Single(projected.Data.Rows).NoCost);
        Assert.Equal(!component && input!="",Assert.Single(projected.Data.Rows).Fact);
        Assert.Equal(summaryRow.WCost,projected.Amounts.WorkCost);
        Assert.Equal(summaryRow.WSell,projected.Amounts.WorkSell);
        Assert.Same(contract,projected.Data.DocumentTotals);
        var priorTotals=SqlServerCostTotals.ProjectTotals(summary.Amounts,contract,0,false,false,false,0,0,0,0,0,0,0);
        var nextTotals=image.TotalsView(priorTotals,projected);
        Assert.Equal(expected,Assert.Single(nextTotals.Lines.Where(r=>r.Key=="mat")).Cost);
        Assert.Equal(priorTotals.Lines.Single(r=>r.Key=="smr"),nextTotals.Lines.Single(r=>r.Key=="smr"));
        var materialImage=Assert.IsType<CostMaterialsData>(image.Materials(materials,default));
        Assert.Equal(expected,MaterialsTileTotals.CountBySystem(materialImage.Positions).BySystem[14].Cost);
        Assert.Null(image.Summary(summary,default,materials with {}));
        Assert.Null(image.Summary(summary with {Rows=[summaryRow with {Supplier="wrong supplier"}]},default,materials));
        if(component)
        {
            Assert.Null(image.Summary(summary with {PlanComponents=[]},default,materials));
            Assert.Null(image.Summary(summary with {PlanComponents=summary.PlanComponents.Reverse().ToArray()},default,materials));
        }
        else Assert.Null(image.Summary(summary with {Rows=[summaryRow with {NativeProcurementId=999}]},default,materials));
    }

    [Fact]
    public void DiscountInvoiceUsesBothRealTicketsAndTheExistingFactDisplayOwner()
    {
        var facts=Source("App/EstimateView.AcceptedMaterialFacts.cs");
        var money=Source("App/EstimateView.AcceptedMoney.cs");
        var submit=Source("App/EstimateView.Materials.cs").Split("private bool SubmitDiscountMaterialNote(")[1]
            .Split("private bool CollectDiscountNoteAfter(")[0];
        Assert.Contains("return EnqueueStandaloneMaterialTail(offer,editor,input,note,(entry,completion)=>",submit);
        var tail = submit[submit.IndexOf("private bool EnqueueStandaloneMaterialTail(",StringComparison.Ordinal)..];
        Assert.True(tail.IndexOf("offer.Queue.EnqueueScoped(note,ticket)",StringComparison.Ordinal) <
            tail.IndexOf("paint(entry,completion)",StringComparison.Ordinal));
        Assert.Contains("CaptureAdmittedDiscountFact(offer,entry,editor.Row,factBatch,combined)",submit);
        Assert.Contains("offer.Tail?.Accepted is [var own] && ReferenceEquals(own,entry) && !entry.Completion.IsCompleted",facts);
        Assert.Contains("ReferenceEquals(preview.Batch,factBatch)",facts);
        Assert.Contains("tab.SummaryAmounts=null;",facts);
        Assert.Contains("if (Owns()) preview.Visit=_materialsFeedVisit;",facts);
        Assert.Contains("ReferenceEquals(invoice.Tab,tab) && !MixedDiscountFacts(tab)",money);
        Assert.Contains("tab.Mode == \"materials\" || delta.HasMaterialFacts ? _materialsData : null",money);
        Assert.Contains("PaintAcceptedFactSummary(delta,baselineView,projection,options,Owns,undo)",money);
    }

    [Fact]
    public void MixedInvoiceCanBorrowTheSameWarmGroupedSummaryAndTotalsAsAStandaloneFact()
    {
        var facts=Source("App/EstimateView.AcceptedMaterialFacts.cs");
        var helper=facts.Split("private Func<bool> CaptureAcceptedFactSummary(")[1]
            .Split("private void CaptureAdmittedDiscountFact(")[0];
        Assert.Contains("sumOptions is { Mode: \"kp\" or \"sup\" or \"same\" }",helper);
        Assert.Contains("SummaryOptionsStillCurrent(sumOptions)",helper);
        Assert.Contains("ReferenceEquals(summary.Data,_costSummaryData)",helper);
        Assert.Contains("ReferenceEquals(summary,sumView?.AmountSnapshot)",helper);
        Assert.Contains("ReferenceEquals(sumCursor,_summaryFeedBasis) && Same(sumCursor)",helper);
        Assert.Contains("ReferenceEquals(sumSeen,_summaryFeedObserved) && Same(sumSeen)",helper);
        Assert.Contains("_summaryFeedKinds?.SetEquals(admittedKinds)==true",helper);
        Assert.Contains("CaptureAcceptedFactSummary(doc,owner,admittedKinds)",facts);
        var mixed=facts.Split("private void CaptureAdmittedDiscountFact(")[1]
            .Split("private bool MixedDiscountFacts(")[0];
        Assert.Contains("if (!Owns()) return;",mixed);
        Assert.Contains("CaptureAcceptedFactSummary(tab.Burst.Document,tab.Burst.Cursor,tab.DisplayKinds)",mixed);
        Assert.Contains("CaptureAcceptedWarmTotals(tab.Burst.Document,tab.Burst.Cursor,tab.Burst.Nonce,Summary)",mixed);
        Assert.Contains("mode==\"summary\" && Summary() || mode==\"totals\" && Totals() || target(mode)",mixed);
        Assert.Contains("if (!Target(to) || move(from,to) is not {} finish)",mixed);
        var original=Source("App/EstimateView.AcceptedMoney.cs");
        // A standalone discount did not acquire a new editor/navigation lane.
        Assert.Contains("sumGrid is not null && _summaryMode==\"kp\"",original);
        Assert.Contains("PaintAcceptedFactSummary(delta,baselineView,projection,options,Owns,undo)",original);
    }

    [Fact]
    public void AcceptedFactUsesExistingFilteredSummaryShapeAndExactOwner()
    {
        var facts=Source("App/EstimateView.AcceptedMaterialFacts.cs");
        var shared=Source("App/EstimateView.AcceptedMoney.cs");
        Assert.Contains("IsSameCompletedCheckpoint(owner)",facts);
        Assert.Contains("ReferenceEquals(sumCursor,_summaryFeedBasis)",facts);
        Assert.Contains("SummaryOptionsStillCurrent(sumOptions)",facts);
        Assert.Contains("PaintAcceptedFactSummary(delta,baselineView,projection,options,Owns,undo)",shared);
        Assert.Contains("TryShowSummaryMoneyShape(projection.Result,fixedDocument:true",facts);
        Assert.Contains("RestoreSummaryMoneyShape(SameBasis)",facts);
        Assert.Contains("row.OwnsCrossFinancialMoney(next)",facts);
    }

    [Fact]
    public void SingleMaterialSupplierCreationAndUndoCompareAllPeersWithoutSortingOrCopyingTerminalRoles()
    {
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var original=new SqlMaterialSupplierAbsence(12,1200,epoch,14,13,null,"Material","ea",false,null,null)
            {OrdinaryRootForm="kp"};
        var selected=new HashSet<long>{original.PositionId};
        var absences=Enumerable.Range(1,2501).ToDictionary(i=>(long)i,i=>original with {PositionId=i});
        var refreshed=absences.ToDictionary();refreshed.Remove(original.PositionId);
        bool Match(IReadOnlyDictionary<long,SqlMaterialSupplierAbsence> a,
            IReadOnlyDictionary<long,SqlMaterialSupplierAbsence> b) =>
            SqlProcurementFieldOriginal.SamePeerRoles(a,new LookupOnly<SqlMaterialSupplierAbsence>(b),static (x,y)=>x==y,selected);
        Assert.True(Match(absences,refreshed));Assert.True(Match(refreshed,absences));
        refreshed[2401]=refreshed[2401] with {SystemId=7};
        Assert.False(Match(absences,refreshed));refreshed[2401]=absences[2401];
        refreshed.Remove(2501);refreshed[4000]=original with {PositionId=4000};
        Assert.False(Match(absences,refreshed));Assert.False(Match(refreshed,absences));

        var choice=new SqlSupplierChoice(55,"Known",epoch);
        var command=SqlMaterialSupplierCreateCommand.Create(Guid.NewGuid().ToString("N"),original,choice,Guid.NewGuid(),session);
        var proof=new SqlMaterialSupplierCreateCommand.CreatedProof(123,new DateTime(123456),"operator",new(55,"Known"));
        var receipt=new SqlWriteReceipt(command.Intent,command.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
            {GeneratedIdentity=command.EncodeProof(command.Intent,proof)};
        var result=new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,receipt);
        var inverse=command.CreateInverse(session,result,Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(()=>command.CreateInverse(Guid.NewGuid(),result,Guid.NewGuid()));
        Assert.Null(Assert.Single(inverse.Intent.Changes).Desired.Value);

        var row=new CostMaterialsPosition(1200,14,null,"Material","ea",15m,7m,4m,null,"","","",false)
            .CaptureNativeSaleInputs(15d,7d).CaptureNativeCostInputs(4d,null,true,null);
        var sale=row.NativeReadValues!.Value;var plan=SqlWriteValue.From(4d);
        var saved=row.ConfirmSupplierCreationReadback(original,proof,false,sale,plan);
        Assert.NotNull(saved);Assert.Equal((15m,7m,(decimal?)4m),(saved.Qty,saved.Price,saved.Plan));
        Assert.Null(saved.ConfirmSupplierCreationReadback(original,proof with {Id=124},true,sale,plan));
        var undone=saved.ConfirmSupplierCreationReadback(original,proof,true,sale,plan);
        Assert.Equal(row,undone);Assert.True(row.SameNativeInputs(undone!));

        var peer=NativeFact(11,111,8d,epoch);
        var before=new Dictionary<long,SqlProcurementFieldOriginal>{{11,peer}};
        var after=new Dictionary<long,SqlProcurementFieldOriginal>{{11,peer},{1200,NativeFact(1200,123,null,epoch)}};
        bool MatchFacts()=>SqlProcurementFieldOriginal.SamePeerRoles(before,after,static (x,y)=>x.SameEvidence(y),selected);
        Assert.True(MatchFacts());
        after[11]=NativeFact(11,112,8d,epoch);Assert.False(MatchFacts());
        after[11]=NativeFact(11,111,8.00000000001d,epoch);Assert.False(MatchFacts());
    }

    // A terminal role map may be queried by key, never enumerated or copied.
    private sealed class LookupOnly<T>(IReadOnlyDictionary<long,T> map):IReadOnlyDictionary<long,T>
    {
        public int Count=>map.Count;
        public bool ContainsKey(long id)=>map.ContainsKey(id);
        public bool TryGetValue(long id,out T value)=>map.TryGetValue(id,out value!);
        public T this[long id]=>map[id];
        public IEnumerable<long> Keys=>throw new NotSupportedException();
        public IEnumerable<T> Values=>throw new NotSupportedException();
        public IEnumerator<KeyValuePair<long,T>> GetEnumerator()=>throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }

    private static SqlProcurementFieldOriginal NativeFact(long position, long procurement, double? value, Guid epoch,
        long? parent = null)
    {
        // Substitute only the SqlDataReader-backed baseline; exercise the real
        // procurement original, atomic command constructor, receipt and inverse.
        var basis = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(basis, value);
        Set(nameof(basis.Schema32Fixture), true);
        Set(nameof(basis.ProtocolEpoch), epoch);
        Set(nameof(basis.ContractId), 12L);
        Set(nameof(basis.ObjectId), 13L);
        Set(nameof(basis.SystemId), 14L);
        Set(nameof(basis.PositionId), position);
        Set(nameof(basis.Field), "note");
        Set(nameof(basis.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(basis.Unit), SqlWriteValue.From("шт"));
        Set(nameof(basis.CatalogId), SqlWriteValue.From(null));
        Set(nameof(basis.Form), SqlWriteValue.From(null));
        Set(nameof(basis.OriginalNote), SqlWriteValue.From(null));
        return new(basis, procurement, SqlProcurementField.FactCost, SqlWriteValue.From(value), null,
            nativeParentId: parent);
    }

    private static string Source(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta." + file));
    }
}
