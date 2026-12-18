using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementSupplierCreationTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private readonly Guid epoch = Guid.NewGuid(), session = Guid.NewGuid();

    private SqlProcurementFieldOriginal Original(long position = 2, long procurement = 20,
        long? supplier = 7, string? name = "Старый", string source = "shop", long? parent = null, bool legal = false)
    {
        var identity = (SqlNoteWriteBaseline)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)!.SetValue(identity, value);
        Set("ProtocolEpoch", epoch);
        Set("Schema32Fixture", true);
        Set("ContractId", 1L);
        Set("PositionId", position);
        Set("SystemId", 8L);
        Set("ObjectId", 9L);
        Set("Name", SqlWriteValue.From("Клапан"));
        Set("Unit", SqlWriteValue.From("шт"));
        Set("CatalogId", SqlWriteValue.From(null));
        Set("Form", SqlWriteValue.From("kp"));
        return new(identity, procurement, SqlProcurementField.Supplier, SqlWriteValue.From(supplier),
            SqlWriteValue.From(source), name, legalOwner: legal
                ? new(1, 9, epoch, "kp", "main", 12, 14, null, "", "version", null, null, false, true) : null,
            nativeParentId: parent);
    }

    private SqlMaterialSupplierCreateCommand Prepare(params SqlProcurementFieldOriginal[] rows) =>
        SqlMaterialSupplierCreateCommand.AssignProcurementByName(Nonce, rows, " Новый ", Guid.NewGuid(), session);

    private SqlWriteExecutionResult Confirm(SqlMaterialSupplierCreateCommand command, string name = "Новый ")
    {
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(20, default, "", new(91, name));
        return new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(command.Intent,
            command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
            { GeneratedIdentity = command.EncodeProof(command.Intent, proof) });
    }

    [Theory]
    [InlineData("Новый ", "buy")]
    [InlineData("Цех Новый", "shop")]
    public void ConfirmedNativeSupplierAndSourceUseTheExistingBuyRulesAndExactOwnInverse(string nativeName, string source)
    {
        var original = Original();
        var command = SqlMaterialSupplierCreateCommand.AssignProcurementByName(Nonce, [original], nativeName.Trim(), Guid.NewGuid(), session);
        var result = Confirm(command, nativeName);
        var after = Assert.Single(command.AdvanceProcurementConfirmed(session, result));
        Assert.Equal(91L, after.Value.Value);
        Assert.Equal(nativeName, after.SupplierName);
        Assert.Equal(source, after.Companion!.Value);
        var inverse = command.CreateInverse(session, result, Guid.NewGuid());
        var scope = inverse.PrepareScope(inverse.Intent);
        Assert.Contains(scope.Requests, r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Supplier, 91, SqlWriteScopeRole.Identity) &&
            r.Mode == SqlWriteLockMode.Shared);
        Assert.Contains(scope.Requests, r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Supplier, 91, SqlWriteScopeRole.Field, "name") &&
            r.Mode == SqlWriteLockMode.Shared);
        var undone = Assert.Single(inverse.AdvanceProcurementConfirmed(session, Confirm(inverse, nativeName)));
        Assert.True(original.SameEvidence(undone));
        var redo = inverse.CreateInverse(session, Confirm(inverse, nativeName), Guid.NewGuid());
        Assert.True(after.SameEvidence(Assert.Single(redo.AdvanceProcurementConfirmed(session, Confirm(redo, nativeName)))));
        var fields = command.ResolvedProcurementCommand(new(91, nativeName));
        Assert.All(fields.Intent.Changes, c => Assert.Equal(SqlWriteEntity.Procurement, c.Target.Entity));
        Assert.All(fields.Intent.Changes, c => Assert.Contains(c.Target.Field, new[] { "supplier_id", "source" }));
    }

    [Fact]
    public void ClearingAnInitiallyMissingSupplierIsRestoredAsNullWithoutDeletingTheDirectory()
    {
        var original = Original(supplier: null, name: null);
        var command = Prepare(original);
        var inverse = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.True(original.SameEvidence(Assert.Single(inverse.AdvanceProcurementConfirmed(session, Confirm(inverse)))));
    }

    [Fact]
    public void GroupKeepsExactPhysicalPairsAndDifferentOriginalSuppliersAndSources()
    {
        var a = Original(legal: true);
        var b = Original(3, 10, 8, "Другой", "buy", parent: 15, legal: true);
        var command = Prepare(b, a);
        var resolved = command.ResolvedProcurementCommand(new(91, "Новый"));
        Assert.Equal(new long[] { 10, 20 }, resolved.Intent.Changes.Where(c => c.Target.Field == "supplier_id").Select(c => c.Target.Id));
        var inverse = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        var restored = inverse.AdvanceProcurementConfirmed(session, Confirm(inverse));
        Assert.True(a.SameEvidence(restored.Single(r => r.PositionId == a.PositionId)));
        Assert.True(b.SameEvidence(restored.Single(r => r.PositionId == b.PositionId)));
        var scope = command.PrepareScope(command.Intent);
        Assert.Contains(scope.Requests, r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Position, 15, SqlWriteScopeRole.Membership));
        Assert.Contains(scope.Requests, r => r.Key == new SqlWriteScopeKey(SqlWriteEntity.Procurement, 20, SqlWriteScopeRole.Field, "source") &&
            r.Mode == SqlWriteLockMode.Exclusive);
    }

    [Fact]
    public void ReceiptCannotBeBorrowedFromAnotherOperationOrSession()
    {
        var command = Prepare(Original());
        var result = Confirm(command);
        Assert.Throws<InvalidOperationException>(() => command.AdvanceProcurementConfirmed(Guid.NewGuid(), result));
        var other = Prepare(Original());
        Assert.Throws<InvalidOperationException>(() => other.AdvanceProcurementConfirmed(session, result));
        Assert.Throws<ArgumentException>(() => Prepare(Original(), Original()));
        Assert.Throws<ArgumentException>(() => Prepare());
    }

    [Fact]
    public void NameAndSourceAreBoundToTheIntentAndInverseReferencesItsOwnPriorReceipt()
    {
        var command = Prepare(Original());
        Assert.Equal("Новый", Assert.Single(command.Intent.Changes, c => c.Target.Field == "procurement_supplier_name").Desired.Value);
        var inverse = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        Assert.Contains(inverse.Intent.Expectations, e => e.Target.Field == "supplier_previous_fingerprint" &&
            e.Expected.Value is string value && value == command.Intent.RequestFingerprint);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "source" && e.Expected.Value is "shop");
        Assert.DoesNotContain(command.Intent.Changes, c => c.Target.Entity == SqlWriteEntity.Supplier);
    }

    [Fact]
    public void SharedWriterVerifiesTheResolvedFieldsAfterTheOuterJournalAndBothHostsUseIt()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App"))) root = root.Parent;
        string Source(string project, string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", project, file));
        var writer = Source("GmcSmeta.Core/Db", "SqlMaterialSupplierCreateCommand.Procurement.cs");
        var journal = writer.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal > 0);
        Assert.Contains("command.VerifyTerminalOwnedFields(conn, tx)", writer[journal..]);
        Assert.Contains("catch (SqlWriteConflictException)", writer);
        Assert.Contains("throw new SqlWriteDependencyException", writer);
        Assert.Contains("scope.Requests.Count + 2 > SqlWriteScopeLocks.MaxDomainRequests", writer);
        Assert.DoesNotContain("UPDATE dbo", writer);
        Assert.DoesNotContain("DELETE dbo", writer);
        var pane = Source("GmcSmeta.App", "ProcurementPane.ScopedCells.cs");
        Assert.Contains("supplier.AdvanceProcurementConfirmed(_scopedBuySession, result)", pane);
        Assert.Contains("supplier.CreateInverse(_scopedBuySession, previous.Result", pane);
        Assert.Contains("SubmitScopedBuySupplierName([original], input, basis, inline)", pane);
        Assert.Contains("SubmitScopedBuySupplierName(originals, requestedName, basis, inline: false)", pane);
        Assert.Contains("RequestedName = _search.Text", Source("GmcSmeta.App", "ProcurementSupplierPickerDialog.cs"));
        Assert.Contains("RecoveryInput: recoveryInput", pane);
        Assert.Contains("pending.RecoveryInput is { } input", pane);
        Assert.Contains("RecoverUnsentSupplierName(owner, requestedName)", pane);
        Assert.Contains("recoveryInput: input", Source("GmcSmeta.App", "ProcurementPane.SupplierCreation.cs"));
    }

    [Fact]
    public void ExistingKpProcurementUsesItsNativeOwnerWithoutExpandingMaterials()
    {
        using var table = new System.Data.DataTable();
        var values = new object[] { "kp", 12L, DBNull.Value, DBNull.Value, "", DBNull.Value,
            DBNull.Value, DBNull.Value, 15L, true };
        for (var i = 0; i < values.Length; i++)
            table.Columns.Add("c" + i, values[i] is DBNull ? (i is 2 or 3 ? typeof(long) : typeof(string)) : values[i].GetType());
        table.Rows.Add(values);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        var identity = Original().Identity;
        Assert.Null(SqlProcurementFieldOriginal.ReadLegalOwner(reader, identity, 0, null));
        var owner = SqlProcurementFieldOriginal.ReadLegalOwner(reader, identity, 0, null, procurementOwner: true)!;
        Assert.Equal(12L, owner.CompanyId);
        Assert.Null(owner.Number);
        var (parent, outside) = SqlProcurementFieldOriginal.ReadNativePosition(reader, 8, owner, false);
        var original = new SqlProcurementFieldOriginal(identity, 20, SqlProcurementField.Note,
            SqlWriteValue.From("  note  "), null, legalOwner: owner, nativeParentId: parent, legalOutOfKp: outside);
        var command = SqlProcurementFieldCommand.CreateOwnedSchema32(Nonce, original, Guid.NewGuid(), session, "new", DateTime.Today);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "parent_id" && e.Expected.Value is 15L);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "out_of_kp" && e.Expected.Value is true);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "company_id" && e.Expected.Value is 12L);
        Assert.Single(command.Intent.Changes);
    }

    [Fact]
    public void ScalarKpTemplateKeepsOwnershipAndProtectionWithoutNumericAbsenceGuards()
    {
        var template = (string)typeof(SqlPlainPositionRead).GetField("OwnedProcurementTemplate",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        Assert.Contains("c.kind=N'kp' AND c.stage_of IS NULL", template);
        Assert.Contains("c.locked=0", template);
        Assert.Contains("o.archived=0", template);
        Assert.Contains("parent.system_id=p.system_id", template);
        Assert.Contains("linked.stage_src=p.id", template);
        Assert.DoesNotContain("dbo.movements m WHERE m.position_id=p.id", template);
        Assert.DoesNotContain("dbo.shipment_lines sl WHERE sl.position_id=p.id", template);
        Assert.DoesNotContain("NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)", template);
        Assert.DoesNotContain("c.company_id IS NULL AND c.form IN", template);
    }

    [Theory]
    [InlineData("shop", true)]
    [InlineData("buy", false)]
    public void ReassigningTheSameResolvedIdStillHonoursSourceAndDoesNotInventANoopHistory(string source, bool changed)
    {
        var original = Original(source: source);
        var command = SqlMaterialSupplierCreateCommand.AssignProcurementByName(Nonce, [original], "СТАРЫЙ", Guid.NewGuid(), session);
        var proof = new SqlMaterialSupplierCreateCommand.CreatedProof(20, default, "", new(7, "Старый"));
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)))
                { GeneratedIdentity = command.EncodeProof(command.Intent, proof) });
        Assert.Equal(changed, command.HasProcurementChanges(session, result));
        Assert.Equal("buy", Assert.Single(command.AdvanceProcurementConfirmed(session,result)).Companion!.Value);
        Assert.Contains(command.Intent.Changes, c => c.Target.Field == "source" && c.Expected.Value is string value &&
            value == source && c.Desired.Value is "buy");
    }
}
