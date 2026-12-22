using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class ShipmentOwnedCommandTests
{
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private static readonly Guid Epoch = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly SqlWriteFeedCursor Cursor = new(Epoch, 10, 1, 42);

    private static SqlServerShipments.ShipmentInfo Shipment(bool fixedList = false) =>
        new(5, "3", new DateTime(2026, 12, 20), "Прораб", "Кладовщик", fixedList, fixedList ? 1 : 0, "");

    [Theory]
    [InlineData("number")]
    [InlineData("date")]
    [InlineData("recipient")]
    [InlineData("issued_by")]
    public void SingleRequisiteMatchesOnlyTheSubmittedValueOnItsOriginalShipment(string field)
    {
        var before = Shipment();
        var after = field switch
        {
            "number" => before with { Number = "4" },
            "date" => before with { Date = before.Date.AddDays(1) },
            "recipient" => before with { Recipient = "Другой получатель" },
            _ => before with { IssuedBy = "Другой кладовщик" }
        };
        var session = Guid.NewGuid();
        var command = new SqlServerShipments.OwnedShipmentHeader(Nonce, Cursor, 7, before,
            new(7, before, []), after.Number, after.Date, after.Recipient, after.IssuedBy,
            Guid.NewGuid(), session);
        var change = Assert.Single(command.Intent.Changes);
        Assert.Equal(field, change.Target.Field);
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt);
        Assert.True(command.MatchesReadback([after], session, result));
        Assert.False(command.MatchesReadback([before], session, result));
        Assert.False(command.MatchesReadback([after with { Id = after.Id + 1 }], session, result));
    }

    [Fact]
    public void ShipmentEntityAndKindsAreReviewedOptionalExtensions()
    {
        Assert.Equal(14, (int)SqlWriteEntity.Shipment);
        Assert.Equal(12, (int)SqlWriteEntity.Tag);
        Assert.Equal(13, (int)SqlWriteEntity.Car);
        Assert.Equal("fixture32_shipment_create", SqlServerShipments.OwnedShipmentCreate.FixtureKind);
        Assert.Equal("fixture32_shipment_delete", SqlServerShipments.OwnedShipmentDelete.FixtureKind);
        Assert.Equal("fixture32_shipment_header", SqlServerShipments.OwnedShipmentHeader.FixtureKind);
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(SqlServerShipments.OwnedShipmentCreate.FixtureKind));
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(SqlServerShipments.OwnedShipmentDelete.FixtureKind));
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(SqlServerShipments.OwnedShipmentHeader.FixtureKind));
        foreach (var kind in new[]
        {
            SqlServerShipments.OwnedShipmentCreate.FixtureKind,
            SqlServerShipments.OwnedShipmentDelete.FixtureKind,
            SqlServerShipments.OwnedShipmentHeader.FixtureKind
        })
        {
            Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
            Assert.DoesNotContain(kind, SqlWriteProtocolAdmission.Fixture32Kinds);
            Assert.Contains(kind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
            Assert.Throws<ArgumentException>(() =>
                SqlWriteProtocolAdmission.RequireFixtureNonce(kind, new WrongAdapter(kind)));
        }
        using var command = new SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command);
        Assert.Equal(SqlServerShipments.OwnedShipmentCreate.FixtureKind, command.Parameters["@manifestShipmentCreateKind"].Value);
        Assert.Equal(SqlServerShipments.OwnedShipmentDelete.FixtureKind, command.Parameters["@manifestShipmentDeleteKind"].Value);
        Assert.Equal(SqlServerShipments.OwnedShipmentHeader.FixtureKind, command.Parameters["@manifestShipmentHeaderKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestShipmentCreateKind)", manifest);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestShipmentDeleteKind)", manifest);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestShipmentHeaderKind)", manifest);
    }

    [Fact]
    public void CreateIntentTargetsObjectAndRequiresGeneratedSlot()
    {
        var state = new SqlServerShipments.CreateState("Объект", 4, "Прораб", "Кладовщик");
        var shown = new[] { Shipment() };
        var command = new SqlServerShipments.OwnedShipmentCreate(Nonce, Cursor, 7, shown, state,
            Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(SqlWriteEntity.Object, command.Intent.Changes.Single().Target.Entity);
        Assert.Equal("shipment_create", command.Intent.Changes.Single().Target.Field);
        Assert.Equal(state.NextNumber, command.Intent.Expectations.Single(e => e.Target.Field == "shipment_next_number").Expected.Value);
        var scope = command.PrepareScope(command.Intent);
        Assert.Contains(scope.Requests, r => r.Key.Resource.Contains("/Object/", StringComparison.Ordinal) &&
            r.Key.Resource.Contains("/Membership", StringComparison.Ordinal) && r.Mode == SqlWriteLockMode.Exclusive);
        Assert.All(command.Intent.Expectations, e => Assert.Contains(scope.Requests,
            r => r.Key.Resource.Contains("/Field/" + e.Target.Field, StringComparison.Ordinal)));
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Equal(Nonce, prepared.FixtureNonce);
        Assert.Throws<ArgumentException>(() =>
            SqlWriteExecutor.Prepare(command.Intent, new WrongAdapter(command.Kind)));
        using var admission = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(admission, command.Intent, schema32FixtureNonce: Nonce);
        Assert.Contains("generated_identity", admission.CommandText);
        Assert.Contains("@manifestShipmentCreateKind", admission.CommandText);
        Assert.Throws<InvalidOperationException>(() =>
            SqlWriteProtocolAdmission.AppendEnter(new SqlCommand(), command.Intent));
    }

    [Fact]
    public void DeleteIntentCarriesExactShipmentBasisAndScopes()
    {
        var shipment = Shipment();
        var lines = new List<SqlServerShipments.ShipmentLineSnapshot> { new(11, 21, BitConverter.DoubleToInt64Bits(2.5)) };
        var command = new SqlServerShipments.OwnedShipmentDelete(Nonce, Cursor, 7, shipment, lines,
            Guid.NewGuid(), Guid.NewGuid());
        var change = command.Intent.Changes.Single();
        Assert.Equal(SqlWriteEntity.Shipment, change.Target.Entity);
        Assert.Equal(shipment.Id, change.Target.Id);
        Assert.Equal("present", change.Target.Field);
        Assert.Equal(true, change.Expected.Value);
        Assert.Equal(false, change.Desired.Value);
        Assert.Equal(false, command.Intent.Expectations.Single(e => e.Target.Field == "fixed").Expected.Value);
        Assert.Equal(shipment.Number, command.Intent.Expectations.Single(e => e.Target.Field == "number").Expected.Value);
        var scope = command.PrepareScope(command.Intent);
        Assert.Contains(scope.Requests, r => r.Key.Resource.Contains("/Shipment/", StringComparison.Ordinal) &&
            r.Key.Resource.Contains("/State", StringComparison.Ordinal) && r.Mode == SqlWriteLockMode.Exclusive);
        Assert.Contains(scope.Requests, r => r.Key.Resource.Contains("/Shipment/", StringComparison.Ordinal) &&
            r.Key.Resource.Contains("/Aggregate", StringComparison.Ordinal) && r.Mode == SqlWriteLockMode.Exclusive);
        using var admission = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(admission, command.Intent, schema32FixtureNonce: Nonce);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)", admission.CommandText);
        Assert.Contains("@manifestShipmentDeleteKind", admission.CommandText);
    }

    [Fact]
    public void HeaderIntentCarriesSeparateFieldChangesForAllFourOperations()
    {
        var shipment = Shipment();
        var rowScope = new SqlServerShipments.RowWriteScope(7, shipment,
            Array.Empty<SqlServerShipments.RowWriteEvidence>());
        var command = new SqlServerShipments.OwnedShipmentHeader(Nonce, Cursor, 7, shipment, rowScope,
            "4", new DateTime(2026, 12, 21), "Новый прораб", "Новый кладовщик",
            Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(4, command.Intent.Changes.Count);
        Assert.Equal(["date", "issued_by", "number", "recipient"],
            command.Intent.Changes.Select(c => c.Target.Field).ToArray());
        Assert.All(command.Intent.Changes, c => Assert.Equal(SqlWriteEntity.Shipment, c.Target.Entity));
        Assert.Equal("4", command.Intent.Changes.Single(c => c.Target.Field == "number").Desired.Value);
        Assert.Equal("Новый прораб", command.Intent.Changes.Single(c => c.Target.Field == "recipient").Desired.Value);
        Assert.Equal("Новый кладовщик", command.Intent.Changes.Single(c => c.Target.Field == "issued_by").Desired.Value);
        Assert.Equal(new DateTime(2026, 12, 21),
            command.Intent.Changes.Single(c => c.Target.Field == "date").Desired.Value);
        var scope = command.PrepareScope(command.Intent);
        Assert.All(command.Intent.Changes, c => Assert.Contains(scope.Requests,
            r => r.Key.Resource.Contains("/Field/" + c.Target.Field, StringComparison.Ordinal)));
        using var admission = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(admission, command.Intent, schema32FixtureNonce: Nonce);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)", admission.CommandText);
        Assert.Contains("@manifestShipmentHeaderKind", admission.CommandText);
        Assert.Throws<ArgumentException>(() => new SqlServerShipments.OwnedShipmentHeader(Nonce, Cursor, 7,
            shipment, rowScope, shipment.Number, shipment.Date, shipment.Recipient, shipment.IssuedBy,
            Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void ScopedPaneRoutesOnlySixHeaderOperationsAndKeepsRowsLegacyOnly()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ShipmentsPane.ScopedWrites.cs")))
            root = root.Parent;
        Assert.NotNull(root);
        var scoped = File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", "ShipmentsPane.ScopedWrites.cs"));
        var pane = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ShipmentsPane.xaml.cs"));
        var loading = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ShipmentsPane.Loading.cs"));
        Assert.Contains("PrepareOwnedShipmentCreateAsync", scoped);
        Assert.Contains("PrepareOwnedShipmentDeleteAsync", scoped);
        Assert.Contains("PrepareOwnedShipmentHeaderAsync", scoped);
        Assert.Contains("ExecutePrepared(_connectionString, pending.Command)", scoped);
        Assert.Contains("ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent)", scoped);
        Assert.Contains("VerifyScopedShipmentReadback(scopedPending, snapshot)", loading);
        Assert.Contains("AddRowsButton.IsEnabled = StockRowsButton.IsEnabled = RemoveRowsButton.IsEnabled = false;", scoped);
        Assert.Contains("QtyColumn.IsReadOnly = true;", scoped);
        Assert.Contains("FixedCheck.IsEnabled = false;", scoped);
        Assert.Contains("if (_scopedNonce is not null) { await CreateScopedShipmentAsync(); return; }", pane);
        Assert.Contains("if (_scopedNonce is not null) { await DeleteScopedShipmentAsync(); return; }", pane);
        Assert.Contains("if (_scopedNonce is not null) { await SaveScopedHeaderAsync(); return; }", pane);
        Assert.Contains("CanStartWrite => LegacyAdmissionCurrent", pane);
    }

    private sealed class WrongAdapter(string kind) : ISqlWriteAdapter
    {
        public string Kind => kind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => new([new SqlWriteScopeRequest(
            SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive)]);
        public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => throw new NotSupportedException();
        public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) => throw new NotSupportedException();
    }
}
