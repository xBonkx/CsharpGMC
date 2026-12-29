using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMaterialSupplierCreateCommandTests
{
    private static string Source(string directory, string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", directory, file));
    }

    [Fact]
    public void LegacyAndOwnedUseTheSamePlanProcurementInsert()
    {
        var batch = Source("GmcSmeta.Core/Db", "SqlServerCostOperations.Batch.cs");
        Assert.Contains("MaterialSupplierInsertSql(csv,", batch);
        Assert.Contains("N'buy',N'plan',N'',N'',N'',N'',0,N'',p.name", batch);
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("SqlServerCostOperations.MaterialSupplierInsertSql(", writer);
    }
    [Fact]
    public void OwnedSupplierCreationChecksClassificationAndNativeTouchBeforeUndoAndAfterJournal()
    {
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("EstimateStatistics.IsWorkName(original.Name)", writer);
        Assert.Contains("Area.IsSummary(reader.GetString(7))", writer);
        Assert.Contains("OUTPUT inserted.id,inserted.updated_at,inserted.updated_by", writer);
        Assert.Contains("ReadNative(conn, tx, delete ? prior : null, default, known, requireKeyShape: true)", writer);
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal >= 0);
        Assert.Contains("ReadNative(conn, tx, delete ? null : proof, default, proof.Supplier)", writer[journal..]);
        Assert.Contains("reader.GetDateTime(14) == proof.UpdatedAt", writer[journal..]);
        Assert.Contains("Exact(15, proof.UpdatedBy)", writer[journal..]);
    }

    [Fact]
    public void TypedNameFlowsThroughTheSameAtomicAssignmentAndDurableInverse()
    {
        var ui = Source("GmcSmeta.App", "EstimateView.Materials.Supplier.cs");
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateByName", ui);
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("prior?.Supplier ?? selected", writer);
        Assert.Contains("PrepareSupplierChoice(conn, tx, workbook, known)", writer);
        Assert.Contains("SqlServerSuppliers.ReuseOrCreateScoped(conn, tx", Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.Workbook.cs"));
        Assert.Contains("ReadProtectedProof(conn, tx, new(intent), default) != proof", writer);
    }

    [Fact]
    public void TypedProofPreservesNativeNameAndMayUseTheSameNumericIdAsProcurement()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var basis = new SqlMaterialSupplierAbsence(1, 2, Guid.NewGuid(), 3, 4,
            null, "Фильтр", "шт.", false, null, null) { OrdinaryRootForm = "kp" };
        var session = Guid.NewGuid();
        var command = SqlMaterialSupplierCreateCommand.CreateByName(nonce, basis, "  ёлка  ", Guid.NewGuid(), session);
        Assert.Equal("ёлка", Assert.Single(command.Intent.Changes).Desired.Value);
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(123, new DateTime(123456), "operator",
            new SqlServerSuppliers.Identity(123, "Ёлка 🔧 "));
        var payload = command.EncodeProof(command.Intent, proof);
        Assert.Equal(proof, command.DecodeProof(payload, new(command.Intent)));
        var other = SqlMaterialSupplierCreateCommand.CreateByName(nonce, basis, "Ёлка", Guid.NewGuid(), session);
        Assert.Throws<InvalidDataException>(() => other.DecodeProof(payload, new(other.Intent)));
        var selected = SqlMaterialSupplierCreateCommand.Create(nonce, basis,
            new SqlSupplierChoice(123, proof.Supplier.Name, basis.ProtocolEpoch), Guid.NewGuid(), session);
        var selectedPayload = selected.EncodeProof(selected.Intent, proof);
        Assert.Equal(SqlWriteGeneratedIds.PayloadBytes(1) + 8 + 4 + 128, selectedPayload.Length);
        Assert.Equal(proof, selected.DecodeProof(selectedPayload, new(selected.Intent)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstAssignmentOfDisplayedGroupBindsExactMembershipAndOwnInverse(bool known)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var a = new SqlMaterialSupplierAbsence(1, 2, epoch, 3, 4, null, "Фильтр", "шт.", false, null, null)
            { OrdinaryRootForm = "kp" };
        var b = a with { PositionId = 41, SystemId = 22 };
        var choice = new SqlSupplierChoice(55, "Ёлка", epoch);
        SqlMaterialSupplierCreateCommand Prepare(SqlMaterialSupplierAbsence[] rows, (string Name, string Unit)? group) => known
            ? SqlMaterialSupplierCreateCommand.CreateBatch(nonce, rows, choice, operation, session, group)
            : SqlMaterialSupplierCreateCommand.CreateBatchByName(nonce, rows, choice.Name, operation, session, group);
        var command = Prepare([b, a], (a.Name, a.Unit));
        Assert.NotEqual(Prepare([b, a], null).Intent.RequestFingerprint, command.Intent.RequestFingerprint);
        Assert.Equal(new long[] { 2, 41 }, command.Intent.Changes.Select(c => c.Target.Id));
        var evidence = Assert.Single(command.Intent.Expectations, x => x.Target.Field == "display_group");
        Assert.Throws<SqlWriteDependencyException>(() => Prepare([a, b with { Name = "Отвод" }], (a.Name, a.Unit)));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare([a, b with { ObjectId = 55 }], (a.Name, a.Unit)));
        Assert.Contains(command.PrepareScope(command.Intent).Requests,
            x => x.Key == new SqlWriteScopeKey(SqlWriteEntity.Contract, 1, SqlWriteScopeRole.Membership) && x.Mode == SqlWriteLockMode.Exclusive);
        var proofs = new SqlMaterialSupplierCreateCommand.CreatedProof[]
        {
            new(102, new DateTime(123456), "operator", new(55, "Ёлка")),
            new(141, new DateTime(123456), "operator", new(55, "Ёлка"))
        };
        var payload = command.EncodeBatchProof(proofs);
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))) { GeneratedIdentity = payload };
        var undo = command.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.Contains(evidence, undo.Intent.Expectations);
        Assert.Equal(proofs, undo.DecodeBatchProof(payload, new(command.Intent)));
        Assert.All(undo.Intent.Changes, change => Assert.Null(change.Desired.Value));
    }

    [Fact]
    public void SingletonComponentFirstAssignmentBindsParentInSnapshotIntentAndTerminalRead()
    {
        var supplier = Source("GmcSmeta.App", "EstimateView.Materials.Supplier.cs");
        Assert.Contains("projectFirstComponentAssignment:projectFirstAssignment", supplier);
        Assert.Contains("projectFirstComponentAssignment:projectFirstAssignment,projectFirstCompanyAssignment:true", supplier);
        Assert.Contains("projectFirstCompanyAssignment: projectFirstAssignment && companyFirstHint", supplier);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateComponentByName", supplier);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateComponent(", supplier);
        Assert.Contains("selection is [{ IsGroup: false }]", supplier);
        Assert.Contains("item is { ParentId: null, OrdinaryRootForm: not null }", supplier);
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("AND p.parent_id=@componentParent", writer);
        Assert.Contains("ApplyAndRecord", writer);
        Assert.Contains("ReadNative(conn, tx, delete ? null : proof", writer);
        Assert.Contains("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", writer);
        Assert.Contains("AND position_id=@position", writer);
        Assert.DoesNotContain("DELETE dbo.suppliers", writer);
    }

    [Fact]
    public void InlineComponentFirstAssignmentKeepsOriginalEditorAndRowAtAdmission()
    {
        var supplier = Source("GmcSmeta.App", "EstimateView.Materials.Supplier.cs");
        Assert.Contains("var first = selection is [{ IsGroup: false }]",supplier);
        Assert.Contains("? ScopedMaterialsSupplierFirstAssignment(basis, ids) : null",supplier);
        Assert.Contains("command = first.ParentId.HasValue",supplier);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateComponentByName(nonce, first, input",supplier);
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateComponent(nonce, first, choice",supplier);
        Assert.Contains("PrepareSupplierNameOffer(nonce, basis, [inlineRow], ids, MaterialsSupplierNameOffer(basis, [inlineRow], ids), input)",supplier);
        var cells = Source("GmcSmeta.App", "EstimateView.Materials.cs");
        Assert.Contains("field == \"supplier\" && prepared.Adapter is SqlMaterialSupplierCreateCommand", cells);
        Assert.Contains("ReferenceEquals(editor, _scopedMaterialsEditor)", cells);
        Assert.Contains("MaterialsGrid is not { } inlineGrid",cells);
        Assert.Contains("var handoff = inlineGrid.CurrentCell",cells);
        Assert.Contains("contextCurrent() && ReferenceEquals(editor, _scopedMaterialsEditor)",cells);
        Assert.Contains("ReferenceEquals(inlineGrid.CurrentCell.Item, handoff.Item)",cells);
        Assert.Contains("ReferenceEquals(inlineGrid.CurrentCell.Column, handoff.Column)",cells);
        Assert.Contains("GridSelectionScope.IsCurrentRow(inlineGrid, row)",cells);
        Assert.Contains("input, SupplierOwnerCurrent,",cells);
        Assert.Contains("displayAccepted: Reserved",cells);
        Assert.Contains("return accepted;",cells);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ComponentAssignmentAndOwnInverseKeepExactParentAndGeneratedReceipt(bool known)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var parent = 15L;
        var basis = new SqlMaterialSupplierAbsence(1, 2, epoch, 3, 4,
            parent, "Фильтр", "шт.", false, null, null) { OrdinaryRootForm = "kp" };
        var choice = new SqlSupplierChoice(124, "Ёлка 🔧 ", epoch);
        var operation = Guid.NewGuid();
        SqlMaterialSupplierCreateCommand Make(SqlMaterialSupplierAbsence original) => known
            ? SqlMaterialSupplierCreateCommand.CreateComponent(nonce, original, choice, operation, session)
            : SqlMaterialSupplierCreateCommand.CreateComponentByName(nonce, original, "  ёлка  ", operation, session);
        var command = Make(basis);
        var otherParent = Make(basis with { ParentId = 16 });
        Assert.NotEqual(command.Intent.RequestFingerprint, otherParent.Intent.RequestFingerprint);
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(101, new DateTime(123456), "operator",
            new SqlServerSuppliers.Identity(choice.Id, choice.Name));
        var payload = command.EncodeProof(command.Intent, proof);
        Assert.Throws<InvalidDataException>(() => otherParent.DecodeProof(payload, new(otherParent.Intent)));
        SqlWriteExecutionResult Confirm(SqlMaterialSupplierCreateCommand step) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(step.Intent, step.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        Assert.Equal(known ? (object)choice.Id : "ёлка", Assert.Single(command.Intent.Changes).Desired.Value);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Confirm(command), Guid.NewGuid()));
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Null(Assert.Single(undo.Intent.Changes).Desired.Value);
        Assert.Equal(Assert.Single(command.Intent.Changes), Assert.Single(redo.Intent.Changes));
        Assert.Equal(proof, undo.DecodeProof(payload, new(command.Intent)));
        foreach (var step in new[] { command, undo, redo })
        {
            Assert.Equal(parent, step.Intent.Expectations.Single(e => e.Target.Field == "parent_id").Expected.Value);
            var requests = step.PrepareScope(step.Intent).Requests;
            foreach (var role in new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership })
                Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, parent, role), SqlWriteLockMode.Shared), requests);
        }
        foreach (var invalid in new[] { basis with { ParentId = null }, basis with { ParentId = 2 },
            basis with { Locked = true }, basis with { OrdinaryRootForm = null } })
            Assert.Throws<SqlWriteDependencyException>(() => Make(invalid));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.Create(nonce, basis, choice, operation, session));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateBatch(nonce,
            [basis, basis with { PositionId = 5, ParentId = null }], choice, operation, session));
    }

    [Fact]
    public void TypedComponentReassignmentKeepsParentProofAndRefusesRoots()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(identity, value);
        Set("Field", "supplier");
        Set("ProtocolEpoch", epoch);
        Set("Schema32Fixture", true);
        Set("ContractId", 5L);
        Set("SystemId", 10L);
        Set("ObjectId", 6L);
        Set("PositionId", 30L);
        Set("Name", SqlWriteValue.From("Фильтр"));
        Set("Unit", SqlWriteValue.From("шт."));
        Set("CatalogId", SqlWriteValue.From(null));
        Set("Form", SqlWriteValue.From("kp"));
        SqlProcurementFieldOriginal Row(long? parent) => new(identity, 100, SqlProcurementField.Supplier,
            SqlWriteValue.From(31L), SqlWriteValue.From("shop"), "Старый", nativeParentId: parent,
            materialSupplier: true);
        var component = Row(21);
        Assert.True(SqlMaterialSupplierCreateCommand.CanReassignComponent(component));
        Assert.False(SqlMaterialSupplierCreateCommand.CanReassignComponent(Row(null)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.ReassignComponentByName(
            nonce, Row(null), "Новый", Guid.NewGuid(), session));
        var command = SqlMaterialSupplierCreateCommand.ReassignComponentByName(
            nonce, component, "  Новый  ", Guid.NewGuid(), session);
        Assert.Equal("Новый", Assert.Single(command.Intent.Changes).Desired.Value);
        Assert.Equal(21L, command.Intent.Expectations.Single(e => e.Target.Field == "parent_id").Expected.Value);
        foreach (var role in new[] { SqlWriteScopeRole.Structure, SqlWriteScopeRole.Membership })
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, 21, role), SqlWriteLockMode.Shared),
                command.PrepareScope(command.Intent).Requests);
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.ReassignByName(
            nonce, [component], "Новый", Guid.NewGuid(), session));
    }

    [Fact]
    public void FirstAssignmentOfExplicitRootsUsesOneExactGeneratedVector()
    {
        var ui = Source("GmcSmeta.App", "EstimateView.Materials.Supplier.cs");
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateBatch(", ui);
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.cs");
        Assert.Contains("OUTPUT inserted.position_id,inserted.id,inserted.updated_at,inserted.updated_by", writer);
        Assert.Contains("SqlWriteGeneratedIds.PayloadBytes(createTargets.Length)", writer);
        Assert.Contains("ReadNativeBatch(conn, tx, delete ? null : proofs", writer);
    }

    [Fact]
    public void FirstTypedBatchUsesOneNativeSupplierAndAnExactInverseWithoutChangingKnownIdPayloads()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        SqlMaterialSupplierAbsence Target(long position) => new(1, position, epoch, 3, 4,
            null, "Клапан", "шт", false, null, null) { OrdinaryRootForm = "kp" };
        var roots = new[] { Target(11), Target(20) };
        var batch = SqlMaterialSupplierCreateCommand.CreateBatchByName(nonce, roots, "  ёлка  ", operation, session);
        var native = new SqlServerSuppliers.Identity(244, "Ёлка 🔧 ");
        SqlMaterialSupplierCreateCommand.CreatedProof[] rows =
            [new(244, new DateTime(92), "a", native), new(17, new DateTime(100), "b", native)];
        Assert.All(batch.Intent.Changes, c => Assert.Equal("ёлка", c.Desired.Value));
        var payload = batch.EncodeBatchProof(rows);
        Assert.Equal(rows, batch.DecodeBatchProof(payload, new(batch.Intent)));
        var known = SqlMaterialSupplierCreateCommand.CreateBatch(nonce, roots, new(244, native.Name, epoch), operation, session);
        var knownBytes = known.EncodeBatchProof(rows);
        Assert.Equal(SqlWriteGeneratedIds.PayloadBytes(2) + 2 * (8 + 4 + 128), knownBytes.Length);
        Assert.Equal(knownBytes.Length + 8 + 4 + 510, payload.Length);
        Assert.Throws<InvalidDataException>(() => batch.EncodeBatchProof([rows[0], rows[1] with { Supplier = new(245, native.Name) }]));
        Assert.Throws<InvalidDataException>(() => batch.DecodeBatchProof(knownBytes, new(batch.Intent)));
        payload[^1] = 1;
        Assert.Throws<InvalidDataException>(() => batch.DecodeBatchProof(payload, new(batch.Intent)));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.CreateBatchByName(nonce,
            [roots[0], roots[1] with { ProtocolEpoch = Guid.NewGuid() }], "ёлка", operation, session));
        var receipt = new SqlWriteReceipt(batch.Intent, batch.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var inverse = batch.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid());
        Assert.All(inverse.Intent.Changes, c => Assert.Null(c.Desired.Value));
        Assert.Equal(rows, inverse.DecodeBatchProof(batch.EncodeBatchProof(rows), new(batch.Intent)));
        Assert.Contains("SqlMaterialSupplierCreateCommand.CreateBatchByName(", Source("GmcSmeta.App", "EstimateView.Materials.Supplier.cs"));
    }

    [Fact]
    public void BatchProofPreservesPositionOrderedIdsTouchesAndExactInverse()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var session = Guid.NewGuid();
        SqlMaterialSupplierAbsence Target(long position) => new(1, position, epoch, 3, 4,
            null, "Клапан", "шт", false, null, null) { OrdinaryRootForm = "kp" };
        var choice = new SqlSupplierChoice(90, "Поставщик 🔧", epoch);
        var batch = SqlMaterialSupplierCreateCommand.CreateBatch(nonce, [Target(30), Target(20)],
            choice, operation, session);
        var reordered = SqlMaterialSupplierCreateCommand.CreateBatch(nonce, [Target(20), Target(30)],
            choice, operation, session);
        Assert.Equal(batch.Intent.RequestFingerprint, reordered.Intent.RequestFingerprint);
        Assert.Equal(new long[] { 20, 30 }, batch.Intent.Changes.Select(c => c.Target.Id));
        var supplier = new SqlServerSuppliers.Identity(90, choice.Name);
        SqlMaterialSupplierCreateCommand.CreatedProof[] proofs =
            [new(210, new DateTime(123), "a", supplier), new(199, new DateTime(124), "b", supplier)];
        var payload = batch.EncodeBatchProof(proofs);
        Assert.Equal(proofs, reordered.DecodeBatchProof(payload, new(reordered.Intent)));
        Assert.Throws<InvalidDataException>(() => batch.EncodeBatchProof([proofs[0], proofs[0]]));
        var other = SqlMaterialSupplierCreateCommand.CreateBatch(nonce, [Target(20), Target(31)], choice, operation, session);
        Assert.Throws<InvalidDataException>(() => other.DecodeBatchProof(payload, new(other.Intent)));
        var receipt = new SqlWriteReceipt(batch.Intent, batch.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() => other.CreateInverse(session, result, Guid.NewGuid()));
        var inverse = batch.CreateInverse(session, result, Guid.NewGuid());
        Assert.Equal(new long[] { 20, 30 }, inverse.Intent.Changes.Select(c => c.Target.Id));
        Assert.All(inverse.Intent.Changes, c => Assert.Null(c.Desired.Value));
        Assert.Equal(proofs, inverse.DecodeBatchProof(payload, new(batch.Intent)));
    }
}
