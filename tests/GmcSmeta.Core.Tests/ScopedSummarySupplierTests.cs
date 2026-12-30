using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ScopedSummarySupplierTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(9L, "Поставщик")]
    public void NativeProcurementWitnessRequiresIdNullableSupplierExactNameAndSource(long? supplier, string? name)
    {
        var witness = new SqlServerCostSummary.SummarySupplierWitness(8, supplier, "shop", name, 5, 6, "Позиция", "шт", "", null);
        var originalSupplier = SqlWriteValue.From(supplier);
        var originalSource = SqlWriteValue.From("shop");
        Assert.True(witness.MatchesProcurement(8, originalSupplier, originalSource, name));
        Assert.False(witness.MatchesProcurement(7, originalSupplier, originalSource, name));
        Assert.False(witness.MatchesProcurement(8, SqlWriteValue.From(supplier is null ? 9L : null), originalSource, name));
        Assert.False(witness.MatchesProcurement(8, originalSupplier, SqlWriteValue.From("Shop"), name));
        Assert.False(witness.MatchesProcurement(8, originalSupplier, SqlWriteValue.From("shop "), name));
        Assert.False(witness.MatchesProcurement(8, originalSupplier, SqlWriteValue.From(null), name));
        Assert.False(witness.MatchesProcurement(8, originalSupplier, originalSource, name + " "));
    }

    [Fact]
    public void SourceKeepsWitnessInPublishedSnapshotAndUsesReceiptCapableSingletonWriter()
    {
        var reader = Source("GmcSmeta.Core/Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("pr.id, pr.supplier_id, pr.source", reader);
        Assert.Contains("supplierWitnesses is not null ? SupplierSummaryReadBatchSql", reader);
        var invalidate = reader.IndexOf("RemoveSupplierWitnessForComponent(r,supplierWitnesses,supplierAbsences);", StringComparison.Ordinal);
        Assert.True(invalidate >= 0);
        var skip = reader.IndexOf("if (isOutOfKp)", invalidate, StringComparison.Ordinal);
        var skipUnpriced = reader.IndexOf("if (cost is null) continue;", invalidate, StringComparison.Ordinal);
        Assert.True(invalidate < skip && skip < skipUnpriced);
        var remove = reader[reader.IndexOf("internal static void RemoveSupplierWitnessForComponent(", StringComparison.Ordinal)..
            reader.IndexOf("internal static CostSummaryRow MapSummaryPosition(", StringComparison.Ordinal)];
        Assert.Contains("if (component.IsDBNull(0)) return;", remove);
        Assert.Contains("var parent=SqlInteger.ReadInt64(component,0);", remove);
        Assert.Contains("witnesses.Remove(parent);", remove);
        Assert.Contains("supplierAbsences?.Remove(parent);", remove);

        var snapshot = Source("GmcSmeta.App/EstimateView.ScopedSummaryFeed.cs");
        Assert.Contains("transaction: tx, rehearsalSchema: 32, supplierWitnesses: capture", snapshot);
        Assert.Contains("_scopedSummarySuppliers = owned?.Suppliers;", snapshot);
        Assert.Contains("_scopedSummarySuppliers = null;", snapshot);
        Assert.DoesNotContain("ReadDirectory", snapshot);

        var grid = Source("GmcSmeta.App/EstimateView.CostSummary.cs");
        Assert.Contains("ReferenceEquals(edit.SupplierOriginal, ScopedSummarySupplierOriginal(row))", grid);
        Assert.Contains("SubmitScopedSummarySupplierAsync(originalEdit, text)", grid);

        var route = Source("GmcSmeta.App/EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("PromptSummarySupplier(1, [hit.SupplierRaw], null, hit.Name, firstAssignment: edit.Mode == \"sup\" && edit.SupplierOriginal.IsProcurementAbsent)", grid);
        Assert.Contains("SubmitScopedSummarySupplierAsync(edit, value, Current)", grid);
        Assert.Contains("bool Current() => selectionCurrent?.Invoke() != false", route);
        Assert.Contains("ownerBeforeAdmission: () => selectionCurrent?.Invoke() != false", route);
        Assert.Contains("row.MemberIds.Length != 1", route);
        Assert.Contains("frozen.Matches(original, edit.Cursor.ProtocolEpoch, edit.Contract, position)", route);
        var awaitedLookup = route.IndexOf("await SqlFeedSnapshot.RunOwnedSchema32Async", StringComparison.Ordinal);
        var recheck = route.IndexOf("if (!Current()) return;", awaitedLookup, StringComparison.Ordinal);
        var prepare = route.IndexOf("AssignOwnedMaterialSupplier", StringComparison.Ordinal);
        Assert.True(awaitedLookup >= 0 && recheck > awaitedLookup && prepare > recheck);
        Assert.Contains("groups: [], summarySingleton: true", route);
        var writer = Source("GmcSmeta.Core/Db/SqlProcurementFieldCommand.cs");
        Assert.Contains("if (summaryFacts is null && !summaryLeaves && !(materialSupplier && (materialGroup is not null || supplierTransition is not null)", writer);
        Assert.Contains("RequireSummaryLeafSelection(connection, transaction, originals.Select(row => row.PositionId).ToArray(), token, summaryLeaves,summaryFacts);", writer);
        Assert.Contains("WHERE child.parent_id=selected.n.value('(@id)[1]','bigint')", writer);
        Assert.Contains("summary_supplier_leaf", writer);
        Assert.Contains("materialGroup, reverse, materialInvoiceFact, summaryLeaves", writer);
        var validate = writer.IndexOf("public void Validate(", StringComparison.Ordinal);
        var apply = writer.IndexOf("public SqlWriteReceipt Apply(", StringComparison.Ordinal);
        Assert.Contains("RequireSummaryLeaves(connection, transaction, default);", writer[validate..apply]);
        Assert.Contains("RequireSummaryLeaves(connection, transaction, token);", writer[..validate]);
        Assert.Contains("ReadRequestReceiptValues(connection, transaction, ContractId, default)", writer[apply..]);
        Assert.Contains("SubmitScopedCellAsync", route);
        Assert.Contains("if (Current()) SetStatus(", route);
        Assert.DoesNotContain("AssignOwnedSchema32Supplier", route);
    }

    [Fact]
    public void SupplierPromptShowsLoadedPositionNameForOneRowAndKeepsCountForSelection()
    {
        var grid = Source("GmcSmeta.App/EstimateView.CostSummary.cs");
        Assert.Contains("PromptSummarySupplier(1, [hit.SupplierRaw], null, hit.Name, firstAssignment: edit.Mode == \"sup\" && edit.SupplierOriginal.IsProcurementAbsent)", grid);
        Assert.Contains("var positionName = rows.Select(row => row.Name).Distinct(StringComparer.Ordinal)", grid);
        Assert.Contains(".ToArray() is [var name] ? name : null;", grid);
        Assert.Contains("PromptSummarySupplier(ids.Length, suppliers, _sqlConnectionString, positionName)", grid);
        var start = grid.IndexOf("private string? PromptSummarySupplier(", StringComparison.Ordinal);
        var end = grid.IndexOf("private List<long> SummarySelectedIds()", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var prompt = grid[start..end];
        Assert.Contains("$\"позиции “{positionName}”\"", prompt);
        Assert.Contains("count == 1 ? \"одной позиции\" : $\"{count} позиций\"", prompt);
        Assert.Contains("$\"Поставщик для {target} (пусто — убрать поставщика):\"", prompt);
        Assert.Contains("$\"Убрать поставщика у {target}?\"", prompt);
        var multi = Source("GmcSmeta.App/EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("$\"Поставщик для {batch.Length} позиций. Введите существующее имя; пустое поле — снять назначение.\"", multi);
        Assert.Contains("$\"Убрать поставщика у {batch.Length} позиций?\"", multi);
    }

    [Fact]
    public void TypedNameKeepsSummaryLeafOwnerAndUsesItsOwnAuditAndSharedReceipt()
    {
        var route = Source("GmcSmeta.App/EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("SqlMaterialSupplierCreateCommand.ReassignSummaryByName(", route);
        Assert.Contains("ownerBeforeAdmission:", route);
        Assert.Contains("ScopedSummaryInlineAdmissionCurrent(edit)", route);
        Assert.Contains("creationAdmitted", route);
        var writer = Source("GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs");
        var apply = writer[writer.IndexOf("private SupplierPrepared PrepareReassignment", StringComparison.Ordinal)..
            writer.IndexOf("private SqlServerSuppliers.Identity?[] AssignedToAll", StringComparison.Ordinal)];
        var audit = apply.IndexOf("SqlServerCostSummary.LogSupplierAssignment(", StringComparison.Ordinal);
        var journal = apply.IndexOf("return SupplierTerminal(", StringComparison.Ordinal);
        var sharedJournal = writer.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        Assert.True(sharedJournal > 0 && writer.IndexOf("staged.VerifyTerminal(", StringComparison.Ordinal) > sharedJournal);
        var write=apply.IndexOf("stage.Write(earlier)",StringComparison.Ordinal);
        var effects=apply.IndexOf("private ReassignmentStage PrepareReassignmentEffects(",StringComparison.Ordinal);
        Assert.True(write>=0 && journal>write && effects>journal && audit>effects);
        Assert.Contains("RequireSummaryLeaf(conn, tx, default)", apply[effects..audit]);
        Assert.Contains("RequireSummaryLeaf(conn, tx, default)", apply[journal..effects]);
        Assert.Contains("RequireSummaryLeaf(conn, tx, token)", writer[writer.IndexOf("ReadReceiptValues(", StringComparison.Ordinal)..]);
        Assert.Contains("summary_supplier_source", writer);
        Assert.Contains("Equals(pair.First.Companion, pair.Second.Companion)", writer);
        var legacy = Source("GmcSmeta.Core/Db/SqlServerCostSummary.cs");
        Assert.Contains("LogSupplierAssignment(conn, tx, positionId, supplierName)", legacy);
        Assert.Contains("LogSupplierAssignments(conn, tx, [positionId], supplierName)", legacy);
        Assert.Contains("N'procurement',selected.id,N'update',selected.details", legacy);
    }

    [Fact]
    public void SummaryTypedIntentBindsNativeSourceAndRejectsReceiptsFromMaterials()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(identity, value);
        Set("ProtocolEpoch", epoch);
        Set("Schema32Fixture", true);
        Set("ContractId", 1L);
        Set("PositionId", 2L);
        Set("SystemId", 8L);
        Set("ObjectId", 9L);
        Set("Name", SqlWriteValue.From("Клапан"));
        Set("Unit", SqlWriteValue.From("шт"));
        Set("CatalogId", SqlWriteValue.From(null));
        Set("Form", SqlWriteValue.From("kp"));
        SqlProcurementFieldOriginal Original(string source) => new(identity, 23, SqlProcurementField.Supplier,
            SqlWriteValue.From(null), SqlWriteValue.From(source), materialSupplier: true);
        var summary = SqlMaterialSupplierCreateCommand.ReassignSummaryByName(nonce, Original("shop"), "Новый", operation, session);
        var sourceChanged = SqlMaterialSupplierCreateCommand.ReassignSummaryByName(nonce, Original("buy"), "Новый", operation, session);
        var materials = SqlMaterialSupplierCreateCommand.ReassignByName(nonce, [Original("shop")], "Новый", operation, session);
        Assert.NotEqual(summary.Intent.RequestFingerprint, sourceChanged.Intent.RequestFingerprint);
        Assert.NotEqual(summary.Intent.RequestFingerprint, materials.Intent.RequestFingerprint);
        Assert.Contains(summary.Intent.Expectations,
            e => e.Target.Field == "summary_supplier_source" && Equals(e.Expected.Value, "shop"));

        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(23, default, "", new(12, "Новый "));
        var payload = summary.EncodeProof(summary.Intent, proof);
        Assert.Equal(proof, summary.DecodeProof(payload, new(summary.Intent)));
        Assert.Throws<InvalidDataException>(() => materials.DecodeProof(payload, new(materials.Intent)));
        var receipt = new SqlWriteReceipt(summary.Intent, summary.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var inverse = summary.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Null(Assert.Single(inverse.Intent.Changes).Desired.Value);
        Assert.Contains(inverse.Intent.Expectations,
            e => e.Target.Field == "summary_supplier_source" && Equals(e.Expected.Value, "shop"));
    }

    [Fact]
    public void FirstSummaryAssignmentRequiresPublishedNativeAbsenceBeforeReusingTheSharedWriter()
    {
        var route = Source("GmcSmeta.App/EstimateView.CostSummary.Supplier.cs");
        Assert.Contains("frozen.IsProcurementAbsent && proposedName.Length == 0", route);
        Assert.Contains("ReadMaterialSupplierAbsence(conn, tx, edit.Contract,", route);
        Assert.Contains("[position, .. peers.Keys], token, projectFirstAssignment: true,", route);
        Assert.Contains("projectFirstCompanyAssignment:companyFirst is not null", route);
        Assert.Contains("peer.SelectedOriginal.MatchesAbsence(candidate, edit.Cursor.ProtocolEpoch, edit.Contract, peer.Id)", route);
        Assert.Contains("frozen.MatchesAbsence(", route);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateSummary(", route);
        var reader = Source("GmcSmeta.Core/Db/SqlServerCostSummary.Read.cs");
        Assert.Contains("supplierAbsences?.Remove(parent)", reader);
        var writer = Source("GmcSmeta.Core/Db/SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("prior?.Supplier ?? selected", writer);
        Assert.Contains("ReadNative(conn, tx, delete ? prior : null, default, known, requireKeyShape: true)", writer);
        Assert.Contains("SqlServerCostSummary.LogSupplierAssignment(conn, tx, original.PositionId", writer);
        Assert.Contains("DELETE dbo.procurement WHERE id=@procurement AND position_id=@position", writer);
        Assert.Contains("p.catalog_item_id=@catalog OR (p.catalog_item_id IS NULL AND @catalog IS NULL)", writer);
        Assert.Contains("""Exact(2, "buy") && Exact(3, "plan")""", writer);
    }

    [Fact]
    public void FirstAssignmentWitnessDoesNotRevokeIndependentNumericEditing()
    {
        var grid = Source("GmcSmeta.App/EstimateView.CostSummary.cs");
        Assert.Contains("row.MemberIds.Any(id => suppliers.TryGetValue(id, out var witness) && !witness.IsProcurementAbsent)", grid);
        Assert.DoesNotContain("row.MemberIds.Any(suppliers.ContainsKey)", grid);
    }

    [Fact]
    public void FirstSummaryIntentBindsAbsenceCatalogNameAndOwnProcurementIdentity()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        var absent = new SqlMaterialSupplierAbsence(1, 2, epoch, 3, 4,
            null, "Клапан", "шт", false, null, null) { OrdinaryRootForm = "kp" };
        var witness = new SqlServerCostSummary.SummarySupplierWitness(0, null, "", null,
            3, 4, absent.Name, absent.Unit, absent.OrdinaryRootForm, 5);
        Assert.True(witness.MatchesAbsence(absent, epoch, 1, 2));
        Assert.False(witness.MatchesAbsence(absent with { ParentId = 9 }, epoch, 1, 2));
        Assert.False((witness with { ProcurementId = 20 }).MatchesAbsence(absent, epoch, 1, 2));
        Assert.False(witness.MatchesAbsence(absent with { Locked = true }, epoch, 1, 2));

        var selected = new SqlSupplierChoice(7, "Поставщик", epoch);
        var summary = SqlMaterialSupplierCreateCommand.CreateSummary(nonce, absent, 5, selected, selected.Name, operation, session);
        var typed = SqlMaterialSupplierCreateCommand.CreateSummary(nonce, absent, 5, null, " новый ", operation, session);
        var materials = SqlMaterialSupplierCreateCommand.Create(nonce, absent, selected, operation, session);
        Assert.Equal(7L, Assert.Single(summary.Intent.Changes).Desired.Value);
        Assert.Equal("новый", Assert.Single(typed.Intent.Changes).Desired.Value);
        Assert.NotEqual(summary.Intent.RequestFingerprint, materials.Intent.RequestFingerprint);
        var otherCatalog = SqlMaterialSupplierCreateCommand.CreateSummary(nonce, absent, null, selected, selected.Name, operation, session);
        Assert.NotEqual(summary.Intent.RequestFingerprint, otherCatalog.Intent.RequestFingerprint);
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateSummary(nonce, absent, 5,
            new SqlSupplierChoice(7, selected.Name, Guid.NewGuid()), selected.Name, operation, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateSummary(nonce, absent, 5,
            selected, "поставщик", operation, session));

        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(23, new DateTime(123456), "operator", new(7, selected.Name));
        var payload = summary.EncodeProof(summary.Intent, proof);
        Assert.Equal(proof, summary.DecodeProof(payload, new(summary.Intent)));
        Assert.Throws<InvalidDataException>(() => materials.DecodeProof(payload, new(materials.Intent)));
        var receipt = new SqlWriteReceipt(summary.Intent, summary.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var inverse = summary.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Null(Assert.Single(inverse.Intent.Changes).Desired.Value);
        Assert.Equal(proof, inverse.DecodeProof(payload, new(summary.Intent)));
    }

    [Fact]
    public void TwoIndependentFirstSupplierReceiptsRetainSeparateExactOwnersAndUndo()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid(); var a = Guid.NewGuid(); var b = Guid.NewGuid();
        var row = new SqlMaterialSupplierAbsence(1, 21, epoch, 3, 4, null, "А", "шт.", false, null, null)
            { OrdinaryRootForm = "kp" };
        var other = row with { PositionId = 22, Name = "Б" };
        var supplier = new SqlSupplierChoice(88, "Завод", epoch);
        SqlMaterialSupplierCreateCommand Make(SqlMaterialSupplierAbsence r, Guid op, SqlSupplierChoice? c, long? catalog = null,
            Guid? owner = null, string scope = nonce) => SqlMaterialSupplierCreateCommand.CreateSummary(scope, r, catalog,
                c, c?.Name ?? "Завод", op, owner ?? session);
        var first = Make(row, a, supplier);
        var second = Make(other, b, supplier);
        Assert.True(first.IndependentFirstSummaryRoot(second));
        Assert.False(first.IndependentFirstSummaryRoot(Make(row, b, supplier)));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other, a, supplier)));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other, b, null)));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other, b, supplier, 19)));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other, b, new(89, supplier.Name, epoch))));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other, b, new(88, "Другой", epoch))));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other with { ContractId = 2 }, b, supplier)));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other with { ObjectId = 5 }, b, supplier)));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other, b, supplier, owner: Guid.NewGuid())));
        Assert.False(first.IndependentFirstSummaryRoot(Make(other, b, supplier, scope: "feedface0123456789abcdef01234567")));
        Assert.False(first.IndependentFirstSummaryRoot(SqlMaterialSupplierCreateCommand.Create(nonce, other, supplier, b, session)));
        var target = Assert.Single(second.Intent.Changes);
        var receipt = new SqlWriteReceipt(second.Intent, [new(target.Target, target.Expected, target.Desired)]);
        Assert.Throws<InvalidOperationException>(() => first.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid()));
        var undo = second.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.False(first.IndependentFirstSummaryRoot(undo));
        var inverse = Assert.Single(undo.Intent.Changes);
        Assert.Equal(22L, inverse.Target.Id);
        Assert.Null(inverse.Desired.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KnownFirstSuppliersAcceptSecondBeforeAckAndNeverReplayUnknown(bool applied)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid(); var session = Guid.NewGuid();
        var known = new SqlSupplierChoice(88, "Завод", epoch);
        var original = new SqlMaterialSupplierAbsence(1, 21, epoch, 3, 4, null, "А", "шт.", false, null, null)
            { OrdinaryRootForm = "kp" };
        SqlWritePreparedCommand Prepare(long id)
        {
            var c = SqlMaterialSupplierCreateCommand.CreateSummary(nonce, original with { PositionId = id },
                null, known, known.Name, Guid.NewGuid(), session);
            return SqlWriteExecutor.Prepare(c.Intent, c);
        }
        var a = Prepare(21); var b = Prepare(22); var dispatched = new List<Guid>();
        var queue = new ContractCellSaveQueue(new SqlWriteQueueMode(session, epoch, c =>
        {
            dispatched.Add(c.Intent.OperationId);
            var change = c.Intent.Changes.Single();
            return Task.FromResult(applied ? new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(c.Intent, [new(change.Target, change.Expected, change.Desired)])) :
                new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed));
        }));
        var gate = new OrderedWriteGate(); using var blocked = gate.Reserve();
        var first = queue.EnqueueScoped(a, gate.Reserve());
        var second = queue.EnqueueScoped(b, gate.Reserve());
        Assert.False(first.IsCompleted); Assert.False(second.IsCompleted);
        blocked.Dispose();
        var receipts = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(a.Intent, receipts[0].ScopedIntent); Assert.Same(b.Intent, receipts[1].ScopedIntent);
        Assert.Equal(applied, receipts[0].Saved); Assert.Equal(applied, receipts[1].Saved);
        Assert.Equal(!applied, receipts[0].UnknownCommit); Assert.False(receipts[1].UnknownCommit);
        Assert.Equal(applied ? new[] { a.Intent.OperationId, b.Intent.OperationId } : new[] { a.Intent.OperationId }, dispatched);
    }

    [Fact]
    public void FirstSupplierPairReconcilesStructuralReceiptsOnlyInAnAdmittedFullSnapshot()
    {
        var route = Source("GmcSmeta.App/EstimateView.ScopedDiscount.cs");
        Assert.Contains("stageReadbacks.Length == 0 && firstSupplierReceipts.Length == 0 &&", route);
        var eligibility = route[route.IndexOf("FirstSupplierBurstProof: companyFirstSupplierPairLane ? companyFirstSupplierProof", StringComparison.Ordinal)..
            route.IndexOf("SqlMaterialSupplierCreateCommand.VerifyKnownFirstSummaryReceipts", StringComparison.Ordinal)];
        Assert.Contains("!enabled.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)", eligibility);
        Assert.Contains("!enabled.Contains(SqlProcurementFieldCommand.FixtureKind)", eligibility);
        // The company first-supplier + number FIFO has its own full-snapshot
        // proof of both actual receipts, with the same enabled kind fence.
        var pair=route[route.IndexOf("if(companySparse is null && financialBasis is {} fullRoot && !checkpoint.HistoryLost",StringComparison.Ordinal)..
            route.IndexOf("if(!companyFirstSupplierPairLane && identityBurstProof is null",StringComparison.Ordinal)];
        Assert.Contains("enabled.SetEquals(probeKinds) && enabled.Contains(SqlMaterialSupplierCreateCommand.FixtureKind)",pair);
        Assert.Contains("enabled.Contains(SqlProcurementFieldCommand.FixtureKind)",pair);
        Assert.Contains("ConfirmFinancialRootFullRead(conn,tx,nonce,fullRoot,fullFloor,pairPage",pair);
        Assert.Contains("allPair.SetEquals([supplierWrite.Receipt.OperationId,numberWrite.Receipt.OperationId])",pair);
        Assert.Contains("companyFirstSupplierProof=new HashSet<Guid>{supplierWrite.Receipt.OperationId}",pair);
    }

    [Fact]
    public void CompanyPhysicalFirstSupplierSharesTheExistingTypedPairAndOwnLabelOnly()
    {
        // Integration fencing only; the native generated artifact, actual
        // numeric reservation and both own inverses are exercised separately.
        var route=Source("GmcSmeta.App/EstimateView.CostSummary.Supplier.cs");
        var start=route.IndexOf("if(companyFirst is {} offer && result.Absence",StringComparison.Ordinal);
        var stop=route.IndexOf("var prepared = result.Absence is { } absence",StringComparison.Ordinal);
        Assert.True(start>=0 && stop>start);
        var company=route[start..stop];
        Assert.Contains("projectFirstCompanyAssignment:companyFirst is not null",route);
        Assert.Contains("IsMerged:false,IsTransport:false,IsWork:false,HasKids:false,IsFact:false",route);
        Assert.Contains("!frozen.MatchesPublishedRow(native) || !SameFinancialRootNativeParent(basis,id,exactAbsentProcurement:true)",route);
        Assert.Contains("SqlMaterialSupplierCreateCommand.Create(edit.Nonce,vacant,directoryChoice,operation,session)",company);
        Assert.Contains("CompanyFirstMaterial.Capture(admitted,vacant,offer.Identity",company);
        Assert.Contains("vacant.CompanyCatalog?.MatchesNative(frozen.CatalogId)!=true",company);
        Assert.Contains("CompanyFirstMaterial=companyNative,FinancialRootBasis=offer.Basis",company);
        Assert.Contains("var companyLabelCell=companyLabels.Cells[0]",company);
        Assert.Contains("()=>CompanyOwner()?companyLabelCell:null",company);
        Assert.DoesNotContain("WithSummaryDraft",company);
        Assert.DoesNotContain("CreateSummary(",company);
        var lane=Source("GmcSmeta.App/EstimateView.FinancialRoots.cs");
        Assert.Contains("mode==_visibleEstimateMode && mode is (\"materials\" or \"summary\")",lane);
        Assert.Contains("supplier.CanFollow(reservation)",lane);
        Assert.Contains("OwnCompanyFirstMaterialReceipt(burst,burst.Accepted[0],recorded:true) || !OwnCellReceipt(burst,burst.Accepted[0])",lane);
        Assert.Contains("supplier.MatchesPair(number,graph,[first.ConfirmedReceipt!,own!])",lane);
        var summary=Source("GmcSmeta.App/EstimateView.CostSummary.Aggregates.cs");
        var materials=Source("GmcSmeta.App/EstimateView.Materials.Aggregates.cs");
        Assert.Contains("CompanyFirstSupplierPairMoneyCurrent(root,number,next)",summary);
        Assert.Contains("CompanyFirstSupplierPairMoneyCurrent(held,number,next)",materials);
        Assert.Contains("companySupplierRoot is not null && !seriesCurrent()",summary);
        var read=Source("GmcSmeta.App/EstimateView.ScopedDiscount.cs");
        Assert.Contains("ownedCompanyFirstMaterial:pair,currentSupplierIdentity:nativeIdentity",read);
    }

    private static string Source(string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", file);
            if (File.Exists(path)) return File.ReadAllText(path);
        }
        throw new FileNotFoundException(file);
    }
}
