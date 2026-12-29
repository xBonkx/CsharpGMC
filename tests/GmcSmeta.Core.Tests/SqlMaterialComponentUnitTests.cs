using System.Reflection;
using System.Runtime.CompilerServices;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlMaterialComponentUnitTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";

    [Fact]
    public void LegacyStillResolvesThenWritesAndRefreshesInOneExistingTransaction()
    {
        var source = Source("SqlServerDatabase.cs");
        var save = source[source.IndexOf("internal static SaveResult SaveCellCore(", StringComparison.Ordinal)..];
        var resolve = save.IndexOf("catalogId = ResolveCellCatalog(conn, tx, key, newName, newUnit, owned: assignedCatalogs is not null,", StringComparison.Ordinal);
        var write = save.IndexOf("SET [{field}]=@v, catalog_item_id=@catalog", StringComparison.Ordinal);
        var refresh = save.IndexOf("RefreshAreaParent(conn, tx, positionId", StringComparison.Ordinal);
        var helper = save.IndexOf("internal static long ResolveCellCatalog(", StringComparison.Ordinal);
        Assert.True(resolve >= 0 && write > resolve && refresh > write && helper > refresh);
        var catalog = save[helper..];
        var lookup = catalog.IndexOf("FROM dbo.catalog_items WITH (UPDLOCK,HOLDLOCK", StringComparison.Ordinal);
        var scalar = catalog.IndexOf("catalog.ExecuteScalar()", StringComparison.Ordinal);
        var insert = catalog.IndexOf("INSERT INTO dbo.catalog_items", StringComparison.Ordinal);
        Assert.True(lookup >= 0 && scalar > lookup && insert > scalar);
        Assert.DoesNotContain("BeginTransaction", catalog[..catalog.IndexOf("Неподписанные акты", StringComparison.Ordinal)]);
        Assert.Contains("if (!owned) return SqlInteger.RequireInt64(insert.ExecuteScalar());", catalog);
    }

    [Theory]
    [InlineData(null, 71L)]
    [InlineData(71L, 72L)]
    [InlineData(71L, 71L)]
    [InlineData(71L, null)]
    public void GeneratedCatalogPairAndOwnUnitInverseBindTransactionAndNativeParent(long? before, long? after)
    {
        var original = Original("шт", before);
        var session = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var command = SqlMaterialComponentUnitCommand.Create(Nonce, original, operation, session, " метр ");
        Assert.Equal("метр", Assert.Single(command.Intent.Changes).Desired.Value);
        Assert.Equal(before, command.Intent.Expectations.Single(e => e.Target.Field == "catalog_item_id").Expected.Value);
        var delta = new SqlMaterialComponentUnitCommand.CatalogDelta(before, after);
        var payload = command.EncodeProof(delta);
        Assert.Equal(delta, command.DecodeProof(payload, new(command.Intent)));
        var foreign = SqlMaterialComponentUnitCommand.Create(Nonce,
            Original("шт", before, parent: 18, epoch: original.Identity.ProtocolEpoch), operation, session, "метр");
        Assert.NotEqual(command.Intent.RequestFingerprint, foreign.Intent.RequestFingerprint);
        Assert.Throws<InvalidDataException>(() => foreign.DecodeProof(payload, new(foreign.Intent)));
        Assert.Throws<InvalidDataException>(() => command.EncodeProof(new(-1, after)));
        SqlWriteExecutionResult Confirm(SqlMaterialComponentUnitCommand step) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(step.Intent, step.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), Confirm(command), Guid.NewGuid()));
        // Deliberately omit auxiliary bytes from the result, as journal-only
        // recovery may. Undo binds the earlier operation, not a fresh target.
        var undo = command.CreateInverse(session, Confirm(command), Guid.NewGuid());
        var redo = undo.CreateInverse(session, Confirm(undo), Guid.NewGuid());
        Assert.Equal("шт", Assert.Single(undo.Intent.Changes).Desired.Value);
        Assert.Equal(Assert.Single(command.Intent.Changes), Assert.Single(redo.Intent.Changes));
        Assert.Equal(command.Intent.RequestFingerprint,
            undo.Intent.Expectations.Single(e => e.Target.Field == "material_unit_history_fingerprint").Expected.Value);
        foreach (var step in new[] { command, undo, redo })
        {
            var scope = step.PrepareScope(step.Intent).Requests;
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Contract, 12, SqlWriteScopeRole.Membership), SqlWriteLockMode.Exclusive), scope);
            Assert.Contains(new SqlWriteScopeRequest(new(SqlWriteEntity.Position, 16, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared), scope);
            Assert.Throws<InvalidOperationException>(() => step.Apply(null!, null!, step.Intent));
        }
    }

    [Fact]
    public void ExactNoOpPreservesSqlNullAndOnlyDisplayedComponentQuantityOriginalAdmitsIt()
    {
        var basis = Original(null, 72);
        var session = Guid.NewGuid();
        var command = SqlMaterialComponentUnitCommand.Create(Nonce, basis, Guid.NewGuid(), session, "  ");
        var change = Assert.Single(command.Intent.Changes);
        Assert.Null(change.Expected.Value);
        Assert.Null(change.Desired.Value);
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(session,
            new(SqlWriteExecutionState.ConfirmedApplied, receipt), Guid.NewGuid()));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialComponentUnitCommand.Create(
            Nonce, Original("шт", 72, parent: null), Guid.NewGuid(), session, "м"));
        Assert.Throws<SqlWriteDependencyException>(() => SqlMaterialComponentUnitCommand.Create(
            Nonce, Original("шт", 72, field: SqlPositionNumericField.PurchasePrice), Guid.NewGuid(), session, "м"));
        Assert.Throws<ArgumentException>(() => SqlMaterialComponentUnitCommand.Create(
            Nonce, Original("шт", 72), Guid.NewGuid(), session, new string('x', 33)));
    }

    [Fact]
    public void ComponentUnitProofComesAfterProvisionalJournalAndDoesNotMutateSharedCatalogOnUndo()
    {
        var source = Source("SqlMaterialComponentUnitCommand.cs");
        var witness = source.IndexOf("MatchesNative(conn, tx, Change.Expected", StringComparison.Ordinal);
        var resolve = source.IndexOf("ResolveCellCatalog(", StringComparison.Ordinal);
        var write = source.IndexOf("ApplyUnit(conn, tx, before, after);", StringComparison.Ordinal);
        var journal = source.IndexOf("SqlWriteReceiptStore.Record(", StringComparison.Ordinal);
        var terminal = source.IndexOf("MatchesNative(conn, tx, Change.Desired", StringComparison.Ordinal);
        Assert.True(witness >= 0 && resolve > witness && write > resolve && journal > write && terminal > journal);
        Assert.Contains("par.id=@parent AND p.parent_id=par.id", source);
        Assert.Contains("IsPlainManualArea(r, 6, budget)", source);
        Assert.Contains("after = prior.Before;", source);
        Assert.Contains("witness.Matches(r, 7, SqlWriteValue.From(Catalog.Key(name, expectedUnit)))", source);
        Assert.Contains("witness.Matches(r, 8, original.Name) && witness.Matches(r, 9, SqlWriteValue.From(expectedUnit))", source);
        Assert.DoesNotContain("DELETE dbo.catalog_items", source);
    }

    [Fact]
    public void UnitRequiresItsOwnExplicitManifestAndNeverTheIdentityNoteCapability()
    {
        using var bind = new Microsoft.Data.SqlClient.SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(bind);
        Assert.DoesNotContain(SqlMaterialComponentUnitCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains("@manifestMaterialUnitKind", manifest);
        Assert.Contains("MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifestMaterialUnitKind)", manifest);
        Assert.Contains("CASE WHEN flags.k2=1 AND flags.k15=1 THEN 1 ELSE 0 END",manifest);
        var step = SqlMaterialComponentUnitCommand.Create(Nonce, Original("шт",71), Guid.NewGuid(), Guid.NewGuid(), "м");
        Assert.Equal(Nonce, SqlWriteProtocolAdmission.RequireFixtureNonce(step.Kind, step));
        Assert.Throws<ArgumentException>(() => SqlWriteProtocolAdmission.RequireFixtureNonce(SqlSchema32NoteCommand.CommandKind,step));
        Assert.Throws<ArgumentException>(() => SqlMaterialComponentUnitCommand.Create(Nonce,
            Original("шт", 71, field: (SqlPositionNumericField)999), Guid.NewGuid(), Guid.NewGuid(), "м"));
        using var enter = new Microsoft.Data.SqlClient.SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(enter, step.Intent, schema32FixtureNonce: Nonce);
        Assert.Contains(SqlWriteGeneratedIds.RequireFixtureColumnSql, enter.CommandText);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)", enter.CommandText);
    }

    [Fact]
    public void UnitOwnsOneDisplayedChildAndUsesCommandReadbackAndInverse()
    {
        var app = Path.Combine("..","..","GmcSmeta.App");
        var grid = Source(Path.Combine(app, "EstimateView.Materials.cs"));
        Assert.Contains("_materialsFeedKinds?.Contains(SqlMaterialComponentUnitCommand.FixtureKind)", grid);
        Assert.Contains("field == \"unit\" && row.IsSub", grid);
        Assert.Contains("SqlMaterialComponentUnitCommand.Create(nonce, componentUnit", grid);
        Assert.Contains("field == \"unit\" && row.IsSub && prepared.Adapter is SqlMaterialComponentUnitCommand",grid);
        Assert.Contains("ownerBeforeAdmission: InlineOwnerCurrent",grid);
        Assert.Contains("ReferenceEquals(editor, _scopedMaterialsEditor)",grid);
        Assert.Contains("ReferenceEquals(grid.CurrentCell.Item, handoffItem) && ReferenceEquals(grid.CurrentCell.Column, handoffColumn)",grid);
        var history = Source(Path.Combine(app,"EstimateView.ScopedDiscount.cs"));
        Assert.Contains("unit.ReadReceiptValues(conn, tx, _contractId, ct)", history);
        Assert.Contains("PrepareInverse(unit.CreateInverse(_scopedSession, previous.Result, operation))", history);
        Assert.Contains("componentUnit.ApplyAndRecord(conn, tx, intent)",Source("SqlWriteExecutor.cs"));
    }

    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db")))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db", file));
    }

    private static SqlScopedNumericCell Original(string? unit, long? catalog, long? parent = 16, Guid? epoch = null,
        SqlPositionNumericField field = SqlPositionNumericField.Quantity)
    {
        var row = (SqlNoteWriteBaseline)RuntimeHelpers.GetUninitializedObject(typeof(SqlNoteWriteBaseline));
        void Set(string property, object? value) => typeof(SqlNoteWriteBaseline)
            .GetField($"<{property}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(row, value);
        Set(nameof(row.Schema32Fixture), true);
        Set(nameof(row.ProtocolEpoch), epoch ?? Guid.NewGuid());
        Set(nameof(row.ContractId), 12L);
        Set(nameof(row.ObjectId), 13L);
        Set(nameof(row.SystemId), 14L);
        Set(nameof(row.PositionId), 15L);
        Set(nameof(row.ParentId), parent);
        Set(nameof(row.ComponentNumeric), parent.HasValue);
        Set(nameof(row.Field), "note");
        Set(nameof(row.Name), SqlWriteValue.From("Фланец"));
        Set(nameof(row.Unit), SqlWriteValue.From(unit));
        Set(nameof(row.CatalogId), SqlWriteValue.From(catalog));
        Set(nameof(row.Form), SqlWriteValue.From(""));
        return new SqlScopedNumericCell(row, field, SqlWriteValue.From(6d), SqlWriteValue.From(null));
    }
}
