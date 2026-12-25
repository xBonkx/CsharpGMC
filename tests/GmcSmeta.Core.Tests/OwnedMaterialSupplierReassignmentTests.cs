using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class OwnedMaterialSupplierReassignmentTests
{
    [Fact]
    public void TypedNameOnExistingMaterialProcurementUsesTheOwnedReassignmentRoute()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.Supplier.cs"));
        Assert.Contains("SqlMaterialSupplierCreateCommand.ReassignByName(", ui);
        Assert.Contains("ScopedMaterialsSupplierTargets(group, basis.Cursor, firstGroup) is { } complete && complete.SequenceEqual(ids)", ui);
        Assert.Contains("ScopedMaterialsReassignmentGroup(basis, selection, ids) == groupKey", ui);
    }
    [Fact]
    public void ReassignmentReusesLegacyUpdateAndConfirmsAssignmentsAfterJournal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var legacy = File.ReadAllText(Path.Combine(db, "SqlServerCostOperations.Batch.cs"));
        Assert.Contains("MaterialSupplierUpdateSql(csv,", legacy);
        Assert.Contains("LogMaterialSupplierAssignment(conn, tx, contractId, supplierName, changed)", legacy);
        var writer = File.ReadAllText(Path.Combine(db, "SqlMaterialSupplierCreateCommand.cs"));
        var route = writer[writer.IndexOf("private SqlWriteReceipt ApplyReassignment", StringComparison.Ordinal)..
            writer.IndexOf("private static SqlServerSuppliers.Identity? OldSupplier", StringComparison.Ordinal)];
        Assert.Contains("SqlServerSuppliers.ReuseOrCreateScoped(conn, tx, requestedName!)", route);
        Assert.Contains("ReassignmentSql(rows.Length)", route);
        Assert.Contains("var from = delete ? AssignedToAll(prior!.Supplier) : old", route);
        Assert.Contains("to = delete ? old : AssignedToAll(supplier)", route);
        Assert.Contains("prior?.Supplier ??", route);
        Assert.DoesNotContain("DELETE dbo", route, StringComparison.OrdinalIgnoreCase);
        var journal = route.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal > 0);
        Assert.Contains("RequireDirectory(conn, tx, old, supplier)", route[journal..]);
        Assert.Contains("native.SequenceEqual(ReadReassignmentNative(conn, tx))", route[journal..]);
        Assert.Contains("!MatchesReassignment(conn, tx, to)", route[journal..]);
    }

    [Fact]
    public void ExplicitKpBatchKeepsPhysicalPairingAndOneJournalAcrossAllSelectedRoots()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        var ui = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "EstimateView.Materials.Supplier.cs"));
        Assert.Contains("_materialsMode is \"kp\" or \"same\" && selection.All(", ui);
        var writer = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlMaterialSupplierCreateCommand.cs"));
        Assert.Contains("material_procurement_id", writer);
        Assert.Contains("SqlProcurementFieldCommand.MaxPositions", writer);
        Assert.Contains("Intent.Changes.ToDictionary(", writer);
        var body = writer[writer.IndexOf("private SqlWriteReceipt ApplyReassignment", StringComparison.Ordinal)..
            writer.IndexOf("private static SqlServerSuppliers.Identity? OldSupplier", StringComparison.Ordinal)];
        Assert.Single(body.Split("SqlWriteReceiptStore.Record").Skip(1));
        Assert.Contains("intent.Changes.Select(", body);
        Assert.Contains("BindPairs(cmd)", body);
        Assert.Contains("from.Zip(to).Count(pair => pair.First != pair.Second)", body);
        Assert.Contains("LogMaterialSupplierMixedUndo(conn, tx, row.ContractId, changed)", body);
        Assert.Contains("return current.Count == rows.Length", writer);
        Assert.Contains("pair.First.SameOwnership(pair.Second)", writer);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(32)]
    [InlineData(141)]
    public void OneLegacyUpdateBindsEachPairAndRejectsPartialApplication(int count)
    {
        var sql = SqlMaterialSupplierCreateCommand.ReassignmentSql(count);
        for (var i = 0; i < count; i++)
            Assert.Contains($"(@procurement{i},@position{i},@before{i},@after{i})", sql);
        Assert.Contains("assignment.procurement_id=pr.id AND assignment.position_id=pr.position_id", sql);
        Assert.Contains("SET supplier_id=assignment.supplier_after,updated_at", sql);
        Assert.DoesNotContain("SET source", sql);
        Assert.Contains("ISNULL(pr.supplier_id,-1)<>ISNULL(assignment.supplier_after,-1)", sql);
        Assert.Contains("IF @@ROWCOUNT<>@count", sql);
        Assert.Contains("pr.supplier_id IS NULL AND assignment.supplier_before IS NULL", sql);
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlMaterialSupplierCreateCommand.ReassignmentSql(142));
    }

    [Fact]
    public void BatchFingerprintBindsEachPairAndInverseRequiresExactConfirmedOwnerReceipt()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var session = Guid.NewGuid();
        var request = Guid.NewGuid();
        SqlProcurementFieldOriginal Root(long position, long procurement, long? supplier = 7, string? name = "Старый",
            long system = 8, string materialName = "Клапан")
        {
            // In-memory projection of the native baseline; no provider or live fixture.
            var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
                .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
            void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
                .GetField($"<{property}>k__BackingField",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .SetValue(identity, value);
            Set("ProtocolEpoch", epoch);
            Set("Schema32Fixture", true);
            Set("ContractId", 1L);
            Set("PositionId", position);
            Set("SystemId", system);
            Set("ObjectId", 9L);
            Set("Name", SqlWriteValue.From(materialName));
            Set("Unit", SqlWriteValue.From("шт"));
            Set("CatalogId", SqlWriteValue.From(null));
            Set("Form", SqlWriteValue.From("kp"));
            return new(identity, procurement, SqlProcurementField.Supplier, SqlWriteValue.From(supplier), SqlWriteValue.From("buy"),
                supplierName: name, materialSupplier: true);
        }
        SqlMaterialSupplierCreateCommand Prepare(params SqlProcurementFieldOriginal[] rows) =>
            SqlMaterialSupplierCreateCommand.ReassignByName(nonce, rows, "Новый", request, session);
        var command = Prepare(Root(2, 20), Root(3, 10));
        var reordered = Prepare(Root(3, 10), Root(2, 20));
        var swapped = Prepare(Root(2, 10), Root(3, 20));
        Assert.Equal(command.Intent.RequestFingerprint, reordered.Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint, swapped.Intent.RequestFingerprint);
        var group = SqlMaterialSupplierCreateCommand.ReassignByName(nonce, [Root(2, 20), Root(3, 10)],
            "Новый", request, session, ("Клапан", "шт"));
        Assert.NotEqual(command.Intent.RequestFingerprint, group.Intent.RequestFingerprint);
        var groupEvidence = Assert.Single(group.Intent.Expectations, e => e.Target.Field == "display_group");
        _ = SqlWriteExecutor.Prepare(group.Intent, group);
        Assert.Contains(group.PrepareScope(group.Intent).Requests,
            r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Contract, 1, SqlWriteScopeRole.Membership) && r.Mode == SqlWriteLockMode.Exclusive);
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.ReassignByName(
            nonce, [Root(2, 20), Root(3, 10)], "Новый", request, session, ("Отвод", "шт")));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.ReassignByName(
            nonce, [Root(2, 20), Root(3, 10), Root(4, 40, materialName: "Отвод")], "Новый", request, session, ("Клапан", "шт")));
        var groupReceipt = new SqlWriteReceipt(group.Intent, group.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var groupUndo = group.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, groupReceipt), Guid.NewGuid());
        Assert.Contains(groupEvidence, groupUndo.Intent.Expectations);
        Assert.All(groupUndo.Intent.Changes, change => Assert.Equal("Старый", change.Desired.Value));
        Assert.Single(command.PrepareScope(command.Intent).Requests.Where(r =>
            r.Key == new SqlWriteScopeKey(SqlWriteEntity.System, 8, SqlWriteScopeRole.Structure)));
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(20, default, "", new(22, "Новый"));
        var payload = command.EncodeProof(command.Intent, proof);
        Assert.Equal(proof, reordered.DecodeProof(payload, new(reordered.Intent)));
        Assert.Throws<InvalidDataException>(() => swapped.DecodeProof(payload, new(swapped.Intent)));
        var receipt = new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), result, Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => swapped.CreateInverse(session, result, Guid.NewGuid()));
        var inverse = command.CreateInverse(session, result, Guid.NewGuid());
        Assert.Equal(2, inverse.Intent.Changes.Count);
        Assert.All(inverse.Intent.Changes, c => Assert.Equal("Старый", c.Desired.Value));

        var mixed = Prepare(Root(2, 20, 7, "Старый"), Root(3, 10, null, null), Root(4, 30, 8, "Запасной"));
        var reverseOrder = Prepare(Root(4, 30, 8, "Запасной"), Root(2, 20, 7, "Старый"), Root(3, 10, null, null));
        Assert.Equal(mixed.Intent.RequestFingerprint, reverseOrder.Intent.RequestFingerprint);
        Assert.NotEqual(mixed.Intent.RequestFingerprint,
            Prepare(Root(2, 20, 7, "Старый"), Root(3, 10, 8, "Запасной"), Root(4, 30, null, null)).Intent.RequestFingerprint);
        foreach (var id in new long[] { 7, 8 })
            Assert.Contains(mixed.PrepareScope(mixed.Intent).Requests,
                r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Supplier, id, SqlWriteScopeRole.Identity));
        Assert.Contains(mixed.Intent.Expectations, e => e.Target == new SqlWriteTarget(SqlWriteEntity.Procurement, 10, "supplier_id")
            && e.Expected.Value is null);
        Assert.Contains(mixed.Intent.Expectations, e => e.Target == new SqlWriteTarget(SqlWriteEntity.Procurement, 30, "supplier_id")
            && Equals(e.Expected.Value, 8L));
        var mixedReceipt = new SqlWriteReceipt(mixed.Intent, mixed.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var mixedInverse = mixed.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, mixedReceipt), Guid.NewGuid());
        Assert.Equal(new object?[] { "Старый", null, "Запасной" }, mixedInverse.Intent.Changes.Select(c => c.Desired.Value));
        Assert.Throws<InvalidOperationException>(() => mixed.CreateInverse(session, result, Guid.NewGuid()));

        // Worst case for the lock budget: each purchase is in a different
        // system with a different previous supplier; one has no supplier.
        var many = Enumerable.Range(1, 142).Select(i =>
            Root(1000 + i, 2000 + i, i == 1 ? null : i, i == 1 ? null : $"Старый {i}", 3000 + i)).ToArray();
        var wide = Prepare(many[..141]);
        _ = SqlWriteExecutor.Prepare(wide.Intent, wide);
        Assert.Equal(141, wide.Intent.Changes.Count);
        Assert.Equal(141, wide.Intent.Expectations.Count(e => e.Target.Field == "material_procurement_id"));
        Assert.All(many[1..141], row => Assert.Contains(wide.PrepareScope(wide.Intent).Requests,
            r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Supplier, (long)row.Value.Value!, SqlWriteScopeRole.Identity)));
        var wideReceipt = new SqlWriteReceipt(wide.Intent, wide.Intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        var wideUndo = wide.CreateInverse(session, new(SqlWriteExecutionState.ConfirmedApplied, wideReceipt), Guid.NewGuid());
        _ = SqlWriteExecutor.Prepare(wideUndo.Intent, wideUndo);
        Assert.Equal(many[..141].Select(r => r.SupplierName), wideUndo.Intent.Changes.Select(c => c.Desired.Value));
        Assert.Throws<SqlWriteDependencyException>(() => Prepare(many));
        var summaryWide=SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(nonce,many[..141],"Новый",request,session);
        Assert.Equal(141,summaryWide.Intent.Changes.Count);
        _=SqlWriteExecutor.Prepare(summaryWide.Intent,summaryWide);
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialSupplierCreateCommand.ReassignSummaryBatchByName(
            nonce, many, "Новый", request, session));

    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void SingleMaterialNameReassignmentUsesProtectedNativeIdentityThroughOwnUndo(bool component,bool wasUnassigned)
    {
        const string nonce="abcdef0123456789abcdef0123456789";
        var epoch=Guid.NewGuid();var session=Guid.NewGuid();
        var identity=(SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property,object value)=>typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!
            .SetValue(identity,value);
        Set("Field","supplier");Set("ProtocolEpoch",epoch);Set("Schema32Fixture",true);
        Set("ContractId",5L);Set("SystemId",10L);Set("ObjectId",6L);Set("PositionId",30L);
        Set("Name",SqlWriteValue.From("Material"));Set("Unit",SqlWriteValue.From("pcs"));
        Set("CatalogId",SqlWriteValue.From(null));Set("Form",SqlWriteValue.From("kp"));
        long? parent=component?21L:null;
        var prior=new SqlProcurementFieldOriginal(identity,100,SqlProcurementField.Supplier,SqlWriteValue.From(wasUnassigned?(long?)null:31L),
            SqlWriteValue.From("shop"),wasUnassigned?null:"Old",nativeParentId:parent,materialSupplier:true);
        var command=component?SqlMaterialSupplierCreateCommand.ReassignComponentByName(nonce,prior,"New",Guid.NewGuid(),session):
            SqlMaterialSupplierCreateCommand.ReassignByName(nonce,[prior],"New",Guid.NewGuid(),session);
        Assert.True(command.IsOwnedMaterialReassignment);
        Assert.False(command.IsOwnedSummaryReassignment);
        Assert.True(command.MayCreateMaterialReassignmentSupplier);
        var proof=new SqlMaterialSupplierCreateCommand.CreatedProof(100,default,"",new(55,"New"));
        SqlWriteReceipt Receipt(SqlMaterialSupplierCreateCommand writer)=>new(writer.Intent,
            writer.Intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired))) {GeneratedIdentity=writer.EncodeProof(writer.Intent,proof)};
        var applied=Receipt(command);
        var now=prior.WithConfirmed(SqlWriteValue.From(55L),prior.Companion,"New");
        var forward=Assert.Single(command.ConfirmedMaterialReassignment(applied,applied.GeneratedIdentity!,[now])!);
        Assert.Same(prior,forward.Before);Assert.Same(now,forward.After);
        Assert.Null(command.ConfirmedSummaryReassignment(applied,applied.GeneratedIdentity!,[now]));
        Assert.Null(command.ConfirmedMaterialReassignment(applied,applied.GeneratedIdentity!,[prior]));
        Assert.Null(command.ConfirmedMaterialReassignment(applied,applied.GeneratedIdentity!,
            [now.WithConfirmed(SqlWriteValue.From(56L),now.Companion,"New")]));
        Assert.Null(command.ConfirmedMaterialReassignment(applied,applied.GeneratedIdentity!,
            [now.WithConfirmed(now.Value,SqlWriteValue.From("peer"),"New")]));
        Assert.Null(command.ConfirmedMaterialReassignment(applied,applied.GeneratedIdentity!,
            [new SqlProcurementFieldOriginal(identity,101,SqlProcurementField.Supplier,now.Value,now.Companion,"New",
                nativeParentId:parent,materialSupplier:true)]));
        Assert.Null(command.ConfirmedMaterialReassignment(applied,applied.GeneratedIdentity!,
            [new SqlProcurementFieldOriginal(identity,100,SqlProcurementField.Supplier,now.Value,now.Companion,"New",
                nativeParentId:component?22L:21L,materialSupplier:true)]));
        var undo=command.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,applied),Guid.NewGuid());
        var reversed=Receipt(undo);
        Assert.True(undo.IsOwnedMaterialReassignment);Assert.False(undo.MayCreateMaterialReassignmentSupplier);
        var inverse=Assert.Single(undo.ConfirmedMaterialReassignment(reversed,reversed.GeneratedIdentity!,[prior])!);
        Assert.True(inverse.Before.SameEvidence(now));Assert.Same(prior,inverse.After);
        Assert.Null(undo.ConfirmedMaterialReassignment(applied,applied.GeneratedIdentity!,[prior]));
        Assert.Null(command.ConfirmedMaterialReassignment(applied,reversed.GeneratedIdentity!,[now]));
        Assert.Null(command.ConfirmedMaterialReassignment(new(command.Intent,applied.Changes),applied.GeneratedIdentity!,[now]));
        var redo=undo.CreateInverse(session,new(SqlWriteExecutionState.ConfirmedApplied,reversed),Guid.NewGuid());
        var retried=Receipt(redo);
        Assert.False(redo.MayCreateMaterialReassignmentSupplier);
        Assert.NotNull(redo.ConfirmedMaterialReassignment(retried,retried.GeneratedIdentity!,[now]));
        _=SqlWriteExecutor.Prepare(command.Intent,command);
    }

    [Fact]
    public void NativeSingleNameAckUsesExistingMaterialsSparseProjectionAndExactDirectoryRoles()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !Directory.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App")))root=root.Parent;
        Assert.NotNull(root);
        var src=Path.Combine(root!.FullName,"src");
        var ack=File.ReadAllText(Path.Combine(src,"GmcSmeta.App","EstimateView.ScopedMaterialsAckReadback.cs"));
        Assert.Contains("create.IsOwnedMaterialReassignment",ack);
        Assert.Contains("native is not {Count:1}",ack);
        Assert.Contains("material_supplier_reassignment",ack);
        Assert.Contains("row.ConfirmProcurementReadback(prior,current,sale,plan)",ack);
        Assert.Contains("!create!.MayCreateMaterialReassignmentSupplier",ack);
        Assert.Contains("directory.Any(choice=>choice.Id==key)",ack);
        Assert.Contains("Directory=directory",ack);
        Assert.Contains("isReassignment || (current.SupplierName?.Length??0)",ack);
        Assert.Contains("!MatchesMaterialSupplierRoles(roles,refreshed)",ack);
        var command=File.ReadAllText(Path.Combine(src,"GmcSmeta.Core","Db","SqlMaterialSupplierCreateCommand.cs"));
        Assert.Contains("ConfirmedMaterialReassignment(ownedReceipt,payload,current)",command);
        Assert.Contains("ConfirmedReassignment(receipt,payload,current)",command);
        Assert.Contains("materialGroup is null && summaryFacts is null",command);
    }
}
