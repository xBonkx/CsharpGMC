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
    public void OversizedNamesAndUnitsAreRejectedBeforeSql()
    {
        Assert.NotNull(SqlServerProcurement.ValidateExtra(new string('А', 256), "шт", 1m));
        Assert.NotNull(SqlServerProcurement.ValidateExtra("Решётка", new string('Ш', 33), 1m));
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
