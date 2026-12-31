using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class ProcurementExtraValidationTests
{
    [Theory]
    [InlineData("Воздуховод", "шт", 1.0)]
    [InlineData("Дополнительный вентилятор", "компл", 0.000001)]
    [InlineData("Материалы", "м²", 2500.123456)]
    public void ValidExtras_AcceptNamesQuantitiesAndUnits(string name, string unit, double qty) =>
        Assert.Null(SqlServerProcurement.ValidateExtra(name, unit, (decimal)qty));

    [Theory]
    [InlineData("", "шт", 1.0)]
    [InlineData(" ", "шт", 1.0)]
    [InlineData("Материал", "", 1.0)]
    [InlineData("Материал", "шт", 0.0)]
    [InlineData("Материал", "шт", -1.0)]
    [InlineData("Материал", "шт", 0.0000001)]
    public void InvalidExtras_CannotBeInserted(string name, string unit, double qty) =>
        Assert.NotNull(SqlServerProcurement.ValidateExtra(name, unit, (decimal)qty));

    [Fact]
    public void CostMustBeNonnegative()
    {
        Assert.NotNull(SqlServerProcurement.ValidateExtra("Зонт", "шт", 1m, -1m));
        Assert.Null(SqlServerProcurement.ValidateExtra("Зонт", "шт", 1m, 0m));
        Assert.Null(SqlServerProcurement.ValidateExtra("Зонт", "шт", 1m, null));
    }

    [Fact]
    public void CreateOnlyCostValidationDoesNotBlockIndependentExtraEdit()
    {
        Assert.Null(SqlServerProcurement.ValidateExtra("Extra", "pc", 2.123456m));
        Assert.NotNull(SqlServerProcurement.ValidateExtra("Extra", "pc", 2.123456m, -1m));
        Assert.NotNull(SqlServerProcurement.ValidateExtra("Extra", "pc", 2.123456m, 1_000_000_001m));
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName,"src","GmcSmeta.App","ProcurementExtraDialog.cs"))) root = root.Parent;
        var app = Path.Combine(root!.FullName,"src","GmcSmeta.App");
        var dialog = File.ReadAllText(Path.Combine(app,"ProcurementExtraDialog.cs"));
        Assert.Contains("_editing = item is not null;",dialog);
        Assert.Contains("if (!_editing && !string.IsNullOrWhiteSpace(_cost.Text))",dialog);
        Assert.Contains("SqlServerProcurement.ValidateExtra(name, unit, qty, cost)",dialog);
        var consumers = File.ReadAllText(Path.Combine(app,"ProcurementPane.Extras.cs"));
        var edit = consumers[consumers.IndexOf("var dialog = new ProcurementExtraDialog(row)",StringComparison.Ordinal)..];
        Assert.DoesNotContain("PurchaseCost",edit);
        Assert.Contains("dialog.PositionName, dialog.Unit, dialog.Quantity",edit);
    }

    [Fact]
    public void AcceptedExtraIdentityUsesTheExactValidatedInputBeforeModalClosing()
    {
        var dialog = AppResourceSource.ReadSource("ProcurementExtraDialog.cs");
        Assert.Contains("PositionName => _acceptedIdentity?.Name ?? _name.Text.Trim();", dialog);
        Assert.Contains("Unit => _acceptedIdentity?.Unit ?? _unit.Text.Trim();", dialog);
        var accept = dialog[dialog.IndexOf("private void Accept()", StringComparison.Ordinal)..];
        var name = accept.IndexOf("var name = _name.Text.Trim();", StringComparison.Ordinal);
        var unit = accept.IndexOf("var unit = _unit.Text.Trim();", StringComparison.Ordinal);
        var validate = accept.IndexOf("ValidateExtra(name, unit, qty, cost)", StringComparison.Ordinal);
        var refusal = accept.IndexOf("if (error is not null)", StringComparison.Ordinal);
        var snapshot = accept.IndexOf("_acceptedIdentity = (name, unit);", StringComparison.Ordinal);
        var quantity = accept.IndexOf("Quantity = qty;", StringComparison.Ordinal);
        var price = accept.IndexOf("PurchaseCost = cost;", StringComparison.Ordinal);
        var close = accept.IndexOf("DialogResult = true;", StringComparison.Ordinal);
        Assert.True(name >= 0 && name < unit && unit < validate && validate < refusal &&
            refusal < snapshot && snapshot < quantity && quantity < price && price < close);
        Assert.DoesNotContain("ValidateExtra(PositionName, Unit", accept);
    }

    [Fact]
    public void OversizedNamesAndUnitsAreRejectedBeforeSql()
    {
        Assert.NotNull(SqlServerProcurement.ValidateExtra(new string('А', 256), "шт", 1m));
        Assert.NotNull(SqlServerProcurement.ValidateExtra("Решётка", new string('Ш', 33), 1m));
    }

    [Fact]
    public void OwnedExtraDestinationUsesNativeMatchAndRejectsReplacingReviewedChoice()
    {
        var table = new System.Data.DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("parent_id", typeof(long));
        table.Columns.Add("name", typeof(string));
        table.Columns.Add("order", typeof(int));
        table.Columns.Add("is_default_extra", typeof(bool));
        table.Rows.Add(80L, DBNull.Value, "Вне КП", 0, true);
        table.Rows.Add(2L, DBNull.Value, "Раздел", 1, false);
        table.Rows.Add(7L, DBNull.Value, "вне кп ", 2, true);
        using var reader = table.CreateDataReader();
        var (systems, defaultId) = SqlServerProcurement.ReadSystemChoices(reader, includeDefaultExtraSystem: true);
        Assert.Equal(7L, defaultId);
        Assert.Equal(new long[] { 80, 2, 7 }, systems.Select(s => s.Id));
        Assert.Equal("вне кп ", systems[2].Name);
        var displayed = new SqlServerProcurement.BuySnapshot([], systems, "", DateTime.Today)
        { DefaultExtraSystemId = defaultId };
        void Validate(long? selection, SqlServerProcurement.SystemChoice? chosen, long next, long? newOrder = null) =>
            SqlServerProcurement.RequireDisplayedExtraDestination(displayed, selection, new(chosen, next, newOrder));

        Validate(null, systems[2], 0);
        Validate(2, systems[1], 0);
        Assert.Throws<SqlWriteDependencyException>(() => Validate(null, systems[0], 0));
        Assert.Throws<SqlWriteDependencyException>(() => Validate(null, systems[2] with { Name = "Вне КП" }, 0));
        Assert.Throws<SqlWriteDependencyException>(() => Validate(null, systems[2], 1));
        Assert.Throws<SqlWriteDependencyException>(() => Validate(null, null, 0, 3));
        Assert.Throws<SqlWriteDependencyException>(() => Validate(77, null, 0, 3));
    }

    [Fact]
    public void OwnedExtraDestinationWithoutNativeMatchKeepsNewSectionAndLegacyProjection()
    {
        var table = new System.Data.DataTable();
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("parent_id", typeof(long));
        table.Columns.Add("name", typeof(string));
        table.Columns.Add("order", typeof(int));
        table.Columns.Add("is_default_extra", typeof(bool));
        table.Rows.Add(7L, DBNull.Value, "вне кп", 2, false);
        using var reader = table.CreateDataReader();
        var (systems, defaultId) = SqlServerProcurement.ReadSystemChoices(reader, includeDefaultExtraSystem: true);
        Assert.Null(defaultId); // SQL, not the client, decides equality.
        var displayed = new SqlServerProcurement.BuySnapshot([], systems, "", DateTime.Today);
        SqlServerProcurement.RequireDisplayedExtraDestination(displayed, null, new(null, 0, 3));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlServerProcurement.RequireDisplayedExtraDestination(displayed, null, new(systems[0], 0, null)));
        Assert.Throws<SqlWriteDependencyException>(() =>
            SqlServerProcurement.RequireDisplayedExtraDestination(displayed, null, new(null, 0, 4)));

        table.Columns.Remove("is_default_extra");
        using var legacy = table.CreateDataReader();
        var old = SqlServerProcurement.ReadSystemChoices(legacy, includeDefaultExtraSystem: false);
        Assert.Equal(systems, old.Systems);
        Assert.Null(old.DefaultExtraSystemId);
        using var invalidOwned = table.CreateDataReader();
        Assert.Throws<InvalidDataException>(() =>
            SqlServerProcurement.ReadSystemChoices(invalidOwned, includeDefaultExtraSystem: true));
    }

    [Fact]
    public void OwnedCreationBindsDestinationInputAndExactOperationReadback()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 5, 2, 1);
        var identity = new SqlSectionIdentity(7, 1, epoch, "", "kp", null, null, null,
            "", null, null, null, false, true);
        var system = new SqlServerProcurement.SystemChoice(3, null, "Section", 0);
        var destination = new SqlServerProcurement.ExtraDestination(system, 2, null);
        var session = Guid.NewGuid();
        var operation = Guid.NewGuid();
        SqlServerProcurement.OwnedExtraCreate Create(string name = "Extra", decimal? cost = null, bool protectedIdentity = false) =>
            new(nonce, cursor, identity, 3, destination, name, "шт", 2m, cost, operation, session, protectedIdentity);
        var command = Create();
        var protectedCommand = Create(protectedIdentity: true);
        Assert.NotEqual(command.Intent.RequestFingerprint, protectedCommand.Intent.RequestFingerprint);
        Assert.DoesNotContain(command.Intent.Expectations, x => x.Target.Field == "extra_protected_identity");
        Assert.Contains(protectedCommand.Intent.Expectations, x => x.Target.Field == "extra_protected_identity");
        Assert.NotEqual(command.Intent.RequestFingerprint, Create("Peer").Intent.RequestFingerprint);
        Assert.NotEqual(command.Intent.RequestFingerprint, Create(cost: 0m).Intent.RequestFingerprint);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(SqlWriteEntity.Contract, prepared.Intent.Changes.Single().Target.Entity);
        Assert.Contains(prepared.DomainScope.Requests, r => r.Key == new SqlWriteScopeKey(
            SqlWriteEntity.Contract, 7, SqlWriteScopeRole.Structure) && r.Mode == SqlWriteLockMode.Exclusive);
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, command.Intent.Changes.Select(c =>
                new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var row = new SqlServerProcurement.BuyRow(11, "Section", "Extra", "шт", 2, 0,
            "", "", "", "", null, "", "", "", null, null, "", "", false,
            0, 0, false, true, [], SystemId: 3, PositionOrder: 2);
        var next = new SqlWriteFeedCursor(epoch, 6, 2, 1);
        var snapshot = new SqlServerProcurement.ScopedBuySnapshot(
            new([row], [system], "", DateTime.Today), next,
            System.Collections.Immutable.ImmutableDictionary<(long, SqlProcurementField), SqlProcurementFieldOriginal>.Empty,
            null, 7, true, true) { ConfirmedExtraCreation = (operation, 11) };
        Assert.True(command.MatchesReadback(snapshot, session, ack));
        Assert.False(command.MatchesReadback(snapshot with { ConfirmedExtraCreation = (Guid.NewGuid(), 11) }, session, ack));
        Assert.False(command.MatchesReadback(snapshot with { ConfirmedExtraCreation = (operation, null) }, session, ack));
        Assert.False(command.MatchesReadback(snapshot with { ConfirmedExtraCreation = (operation, 12) }, session, ack));
        Assert.False(command.MatchesReadback(snapshot with { Cursor = new(Guid.NewGuid(), 6, 2, 1) }, session, ack));
        Assert.Throws<InvalidOperationException>(() => command.MatchesReadback(snapshot, Guid.NewGuid(), ack));
    }

    [Fact]
    public void GeneratedExtraIdentityRequiresOneNamedPositiveBigintAndNoExtraResults()
    {
        static System.Data.DataTable Result(string name, Type type, params object[] values)
        {
            var table = new System.Data.DataTable();
            table.Columns.Add(name, type);
            foreach (var value in values) table.Rows.Add(value);
            return table;
        }
        using var valid = Result("id", typeof(long), 17L).CreateDataReader();
        Assert.Equal(17L, SqlServerProcurement.ReadExtraInsertedId(valid));
        foreach (var invalid in new[]
        {
            Result("wrong", typeof(long), 17L),
            Result("id", typeof(int), 17),
            Result("id", typeof(long)),
            Result("id", typeof(long), DBNull.Value),
            Result("id", typeof(long), 0L),
            Result("id", typeof(long), 17L, 18L)
        })
        {
            using var reader = invalid.CreateDataReader();
            Assert.Throws<System.Data.DBConcurrencyException>(() => SqlServerProcurement.ReadExtraInsertedId(reader));
        }
        using var extraResult = new System.Data.DataTableReader(new[]
        {
            Result("id", typeof(long), 17L), Result("id", typeof(long), 18L)
        });
        Assert.Throws<System.Data.DBConcurrencyException>(() => SqlServerProcurement.ReadExtraInsertedId(extraResult));
    }

    [Fact]
    public void OwnedEditPreservesNativeQuantityAndInvertsOnlyItsOwnConfirmedValues()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 5, 2, 1);
        var identity = new SqlSectionIdentity(7, 1, epoch, "", "kp", null, null, null,
            "", null, null, null, false, true);
        const double nativeQty = 2.123456789;
        var original = new SqlServerProcurement.ExtraEditOriginal(cursor, identity, 11, 3,
            new("Extra", "шт", SqlWriteValue.From(nativeQty)));
        var session = Guid.NewGuid();
        var command = SqlServerProcurement.OwnedExtraEdit.Create(nonce, original,
            "Edited", "шт", 2.123457m, 2.123457m, Guid.NewGuid(), session);
        var quantity = command.Intent.Changes.Single(c => c.Target.Field == "qty");
        Assert.Equal(SqlWriteValue.From(nativeQty), quantity.Expected);
        Assert.Equal(quantity.Expected, quantity.Desired);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Contains(prepared.DomainScope.Requests, r => r.Key == new SqlWriteScopeKey(
            SqlWriteEntity.Contract, 7, SqlWriteScopeRole.Structure) && r.Mode == SqlWriteLockMode.Shared);
        Assert.Contains(prepared.DomainScope.Requests, r => r.Key == new SqlWriteScopeKey(
            SqlWriteEntity.Position, 11, SqlWriteScopeRole.Identity) && r.Mode == SqlWriteLockMode.Exclusive);
        static SqlWriteExecutionResult Confirm(SqlServerProcurement.OwnedExtraEdit edit) =>
            new(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(edit.Intent,
                edit.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var ack = Confirm(command);
        var inverse = command.CreateInverse(session, ack, Guid.NewGuid());
        var name = inverse.Intent.Changes.Single(c => c.Target.Field == "name");
        Assert.Equal(SqlWriteValue.From("Edited"), name.Expected);
        Assert.Equal(SqlWriteValue.From("Extra"), name.Desired);
        Assert.Equal(SqlWriteValue.From(nativeQty), inverse.Intent.Changes.Single(c => c.Target.Field == "qty").Desired);
        var quantityEdit = SqlServerProcurement.OwnedExtraEdit.Create(nonce, original,
            "Extra", "шт", 3m, 2.123457m, Guid.NewGuid(), session);
        Assert.Equal(SqlWriteValue.From(nativeQty), quantityEdit.CreateInverse(session, Confirm(quantityEdit),
            Guid.NewGuid()).Intent.Changes.Single(c => c.Target.Field == "qty").Desired);
        var row = new SqlServerProcurement.BuyRow(11, "Section", "Edited", "шт", 2.123457m, 0,
            "", "", "", "", null, "", "", "", null, null, "", "", false,
            0, 0, false, true, [], SystemId: 3) { NativeExtraQuantity = nativeQty };
        var snapshot = new SqlServerProcurement.ScopedBuySnapshot(
            new([row], [], "", DateTime.Today), new(epoch, 6, 2, 1),
            System.Collections.Immutable.ImmutableDictionary<(long, SqlProcurementField), SqlProcurementFieldOriginal>.Empty,
            null, 7, true, true);
        Assert.True(command.MatchesReadback(snapshot, session, ack));
        Assert.False(command.MatchesReadback(snapshot with { Snapshot = snapshot.Snapshot with
            { Rows = [row with { NativeExtraQuantity = 2.123457 }] } }, session, ack));
        Assert.False(command.MatchesReadback(snapshot with { Snapshot = snapshot.Snapshot with
            { Rows = [row with { Name = "Peer" }] } }, session, ack));
        Assert.Throws<InvalidOperationException>(() => command.CreateInverse(Guid.NewGuid(), ack, Guid.NewGuid()));
    }

    [Fact]
    public void OwnedQuantityOnlyEditPreservesPaddedNativeNameAndUnitFromTrimmedDialogDefaults()
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 5, 2, 1);
        var identity = new SqlSectionIdentity(7, 1, epoch, "", "kp", null, null, null,
            "", null, null, null, false, true);
        var original = new SqlServerProcurement.ExtraEditOriginal(cursor, identity, 11, 3,
            new(" Extra  ", "шт\u00a0", SqlWriteValue.From(2d)));
        var session = Guid.NewGuid();
        var quantityEdit = SqlServerProcurement.OwnedExtraEdit.Create(nonce, original,
            "Extra", "шт", 3m, 2m, Guid.NewGuid(), session);
        var scope = quantityEdit.PrepareScope(quantityEdit.Intent);
        Assert.Contains(scope.Requests, r => r.Key == new SqlWriteScopeKey(
            SqlWriteEntity.Position, 11, SqlWriteScopeRole.Identity) && r.Mode == SqlWriteLockMode.Shared);
        var quantityChange = Assert.Single(quantityEdit.Intent.Changes.Where(c => !c.Expected.Equals(c.Desired)));
        Assert.Equal("qty", quantityChange.Target.Field);
        var ack = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, new SqlWriteReceipt(
            quantityEdit.Intent, quantityEdit.Intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired))));
        var undo = quantityEdit.CreateInverse(session, ack, Guid.NewGuid());
        Assert.Equal("qty", Assert.Single(undo.Intent.Changes.Where(c => !c.Expected.Equals(c.Desired))).Target.Field);
        Assert.Equal(SqlWriteValue.From(" Extra  "), undo.Intent.Changes.Single(c => c.Target.Field == "name").Desired);
        Assert.Equal(SqlWriteValue.From("шт\u00a0"), undo.Intent.Changes.Single(c => c.Target.Field == "unit").Desired);
        var realTextEdit = SqlServerProcurement.OwnedExtraEdit.Create(nonce, original,
            " extra ", " кг ", 2m, 2m, Guid.NewGuid(), session);
        Assert.Equal(SqlWriteValue.From("extra"), realTextEdit.Intent.Changes.Single(c => c.Target.Field == "name").Desired);
        Assert.Equal(SqlWriteValue.From("кг"), realTextEdit.Intent.Changes.Single(c => c.Target.Field == "unit").Desired);
    }

    [Fact]
    public void InvalidExtraCannotCauseProductionSqlConnection()
    {
        var save = SqlServerProcurement.AddExtra("Server=invalid;Database=Production",
            12, null, "", "шт", -3m, null, "rev");
        Assert.False(save.Saved);
        Assert.Contains("Название", save.Error!);
    }
}
