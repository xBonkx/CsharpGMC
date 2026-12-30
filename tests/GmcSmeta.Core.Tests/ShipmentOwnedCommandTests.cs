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
    public async Task JournalOnlyCreationHydratesOnlyItsConfirmedOwnGeneratedIdentity()
    {
        var state = new SqlServerShipments.CreateState("Объект", 4, "Прораб", "Кладовщик");
        var before = Shipment();
        var session = Guid.NewGuid();
        var command = new SqlServerShipments.OwnedShipmentCreate(Nonce, Cursor, 7, [before], state,
            Guid.NewGuid(), session);
        var delta = Assert.Single(command.Intent.Changes);
        var plain = new SqlWriteReceipt(command.Intent, [new(delta.Target, delta.Expected, delta.Desired)]);
        var recorded = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, plain, alreadyRecorded: true);
        Assert.Null(plain.GeneratedIdentity);
        var payload = SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [9]);
        var recovered = command.BindConfirmedGeneratedIdentity(session, recorded, payload);
        Assert.True(recovered.AlreadyRecorded);
        Assert.NotNull(recovered.Receipt!.GeneratedIdentity);
        Assert.Equal(9L, command.ConfirmedId(session, recovered));
        Assert.Equal(plain.Changes, recovered.Receipt.Changes);
        Assert.True(command.MatchesReadback(
            [before, before with { Id = 9, Number = "4" }], session, recovered));
        Assert.False(command.MatchesReadback(
            [before, before with { Id = 10, Number = "4" }], session, recovered));
        Assert.False(command.MatchesReadback(
            [before, before with { Id = 9, Number = "5" }], session, recovered));

        // A live ACK with an already proven artifact does not read SQL again.
        Assert.Same(recovered, await command.HydrateConfirmedAsync("not a connection", session, recovered));
        Assert.Null(recorded.Receipt.GeneratedIdentity);
        Assert.Throws<InvalidOperationException>(() => command.BindConfirmedGeneratedIdentity(Guid.NewGuid(), recorded, payload));
        var unknown = new SqlWriteExecutionResult(SqlWriteExecutionState.Unconfirmed);
        Assert.Throws<InvalidOperationException>(() => command.BindConfirmedGeneratedIdentity(session, unknown, payload));
        Assert.Throws<InvalidOperationException>(() => { _ = command.HydrateConfirmedAsync("not a connection", session, unknown); });
        Assert.Throws<InvalidDataException>(() => command.BindConfirmedGeneratedIdentity(session, recorded, payload[..^1]));
        Assert.Throws<InvalidDataException>(() => command.BindConfirmedGeneratedIdentity(session, recorded,
            SqlWriteGeneratedIds.Encode(command.Intent, "0123456789abcdef0123456789abcdef", [9])));
        Assert.Throws<InvalidDataException>(() => command.BindConfirmedGeneratedIdentity(session, recorded,
            SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [before.Id])));
        Assert.Throws<InvalidDataException>(() => command.BindConfirmedGeneratedIdentity(session, recovered,
            SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [10])));
        var foreign = new SqlServerShipments.OwnedShipmentCreate(Nonce, Cursor, 7, [before], state, Guid.NewGuid(), session);
        Assert.Throws<InvalidDataException>(() => command.BindConfirmedGeneratedIdentity(session, recorded,
            SqlWriteGeneratedIds.Encode(foreign.Intent, Nonce, [9])));
    }

    [Fact]
    public void NativeCreateUsesOneTimestampAndExactTriggerCompatibleTerminal()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        string relative = Path.Combine("src", "GmcSmeta.Core", "Db", "SqlServerShipments.Owned.cs");
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var insert = source[source.IndexOf("private static long InsertShipmentCore", StringComparison.Ordinal)..
            source.IndexOf("private static void DeleteListCore", StringComparison.Ordinal)];
        Assert.Contains("DECLARE @now datetime2(7)=SYSDATETIME()", insert);
        Assert.Contains("INSERT dbo.shipments (object_id,number,[date],recipient,issued_by,note,fixed,fixed_by,created_at)", insert);
        Assert.Contains("OUTPUT INSERTED.id,INSERTED.created_at INTO @inserted(id,created_at)", insert);
        Assert.Contains("VALUES (@obj,@number,@now,@recipient,@issuedBy,N'',0,N'',@now)", insert);
        Assert.Contains("reader.FieldCount != 2 || !reader.Read()", insert);
        Assert.Contains("(shipmentId = SqlInteger.ReadInt64(reader, 0)) <= 0", insert);
        Assert.Contains("createdAt = reader.GetDateTime(1)", insert);
        Assert.Contains("reader.Read() || reader.NextResult()", insert);
        Assert.DoesNotContain("ExecuteScalar()", insert);

        var terminal = source[source.IndexOf("private static void RequireShipmentCreatedTerminal", StringComparison.Ordinal)..
            source.IndexOf("private static void RequireShipmentDeletedTerminal", StringComparison.Ordinal)];
        Assert.Contains("reader.GetDateTime(7).Date != createdAt.Date", terminal);
        Assert.Contains("reader.GetDateTime(8).ToBinary() != createdAt.ToBinary()", terminal);
        Assert.Contains("!reader.IsDBNull(9)", terminal);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.shipment_lines WHERE shipment_id=@id)", terminal);
        Assert.Contains("NOT EXISTS(SELECT 1 FROM dbo.movements WHERE shipment_id=@id)", terminal);
        var create = source[source.IndexOf("internal sealed class OwnedShipmentCreate", StringComparison.Ordinal)..
            source.IndexOf("internal sealed class OwnedShipmentDelete", StringComparison.Ordinal)];
        var write = create.IndexOf("InsertShipmentCore(conn, tx, objectId, originalState, out var createdAt)", StringComparison.Ordinal);
        var generated = create.IndexOf("SqlWriteGeneratedIds.Encode(intent, FixtureNonce, [shipmentId])", StringComparison.Ordinal);
        var receipt = create.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        var verify = create.IndexOf("RequireShipmentCreatedTerminal(conn, tx, shipmentId, objectId, originalState, createdAt)", StringComparison.Ordinal);
        Assert.True(write >= 0 && generated > write && receipt > generated && verify > receipt);
        var legacy = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", "SqlServerShipments.cs"));
        Assert.Contains("InsertShipmentCore(conn, tx, objectId, state, out _)", legacy);
    }

    [Fact]
    public void DeleteIntentCarriesExactShipmentBasisAndScopes()
    {
        var shipment = Shipment() with { Lines = 1 };
        var lines = new List<SqlServerShipments.ShipmentLineSnapshot>
            { new(11, 21, BitConverter.DoubleToInt64Bits(2.5), null, 31, 41, "main") };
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

    private static SqlServerShipmentPrintData.NativeLine NativeLine(long line = 11, long position = 21) =>
        new(line, position, 31, 41, null, BitConverter.DoubleToInt64Bits(2.5), 1, 2,
            "main", "3", "Document", "System", "Part", "pcs", null);

    [Theory]
    [InlineData("line")]
    [InlineData("position")]
    [InlineData("quantity")]
    [InlineData("note")]
    [InlineData("contract")]
    [InlineData("system")]
    [InlineData("kind")]
    public void DeleteRefusesDifferentNativeDraftOfTheSameLengthAndBindsReceiptToOriginal(string field)
    {
        var shipment = Shipment() with { Lines = 1 };
        var source = NativeLine();
        var changed = field switch
        {
            "line" => source with { LineId = 12 },
            "position" => source with { PositionId = 22 },
            "quantity" => source with { QuantityBits = BitConverter.DoubleToInt64Bits(Math.BitIncrement(2.5)) },
            "note" => source with { Note = "" },
            "contract" => source with { ContractId = 32 },
            "system" => source with { SystemId = 42 },
            _ => source with { Kind = "dop" }
        };
        var original = SqlServerShipments.CaptureDisplayedShipmentLines(shipment, [source]);
        var other = SqlServerShipments.CaptureDisplayedShipmentLines(shipment, [changed]);
        SqlServerShipments.RequireExactShipmentLines(original, original);
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerShipments.RequireExactShipmentLines(other, original));
        var op = Guid.NewGuid();
        var session = Guid.NewGuid();
        var command = new SqlServerShipments.OwnedShipmentDelete(Nonce, Cursor, 7, shipment, original, op, session);
        var different = new SqlServerShipments.OwnedShipmentDelete(Nonce, Cursor, 7, shipment, other, op, session);
        Assert.NotEqual(command.Intent.RequestFingerprint, different.Intent.RequestFingerprint);
        Assert.Contains(command.Intent.Expectations, e => e.Target.Field == "line_digest");
    }

    [Fact]
    public void DeleteRequiresCompleteUniqueDisplayedEvidenceAndAllowsEmptyDraft()
    {
        var draft = Shipment() with { Lines = 2 };
        var one = NativeLine();
        var two = NativeLine(12, 22);
        var canonical = SqlServerShipments.CaptureDisplayedShipmentLines(draft, [two, one]);
        Assert.Equal(new long[] { 11, 12 }, canonical.Select(row => row.LineId));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerShipments.CaptureDisplayedShipmentLines(draft, [one]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerShipments.CaptureDisplayedShipmentLines(draft, [one, two with { LineId = 11 }]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerShipments.CaptureDisplayedShipmentLines(draft, [one, two with { PositionId = 21 }]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerShipments.CaptureDisplayedShipmentLines(draft, [one, two with { QuantityBits = null }]));
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerShipments.CaptureDisplayedShipmentLines(draft, [one, two with { SystemId = 0 }]));
        var empty = SqlServerShipments.CaptureDisplayedShipmentLines(Shipment(), []);
        Assert.Empty(empty);
        _ = new SqlServerShipments.OwnedShipmentDelete(Nonce, Cursor, 7, Shipment(), empty,
            Guid.NewGuid(), Guid.NewGuid());
    }

    [Theory]
    [InlineData(7L, true)]
    [InlineData(8L, false)]
    public void NativeDeletedRowsPreserveExactQuantityAndNullNoteAndRequireOriginalObject(long objectId, bool allowed)
    {
        using var table = new System.Data.DataTable();
        foreach (var column in new[] { "line", "position", "quantity", "note", "contract", "system", "kind", "object" })
            table.Columns.Add(column, column switch
            {
                "quantity" => typeof(double),
                "note" or "kind" => typeof(string),
                _ => typeof(long)
            });
        table.Rows.Add(11L, 21L, Math.BitIncrement(2.5), DBNull.Value, 31L, 41L, "main", objectId);
        using var reader = table.CreateDataReader();
        if (!allowed)
            Assert.Throws<SqlWriteDependencyException>(() => SqlServerShipments.ReadShipmentLineSnapshots(reader, 7));
        else
        {
            var line = Assert.Single(SqlServerShipments.ReadShipmentLineSnapshots(reader, 7));
            Assert.Equal(BitConverter.DoubleToInt64Bits(Math.BitIncrement(2.5)), line.QtyBits);
            Assert.Null(line.Note);
            Assert.Equal(31L, line.ContractId);
        }
    }

    [Fact]
    public void ADirectShipmentRefusalSettlesButTheSameJournalResultDoesNotSettleAnUnknownCommit()
    {
        var session = Guid.NewGuid();
        var command = new SqlServerShipments.OwnedShipmentDelete(Nonce, Cursor, 7, Shipment(), [], Guid.NewGuid(), session);
        var rejected = new SqlWriteExecutionResult(SqlWriteExecutionState.Rejected);
        Assert.True(SqlWriteReceipt.IsConfirmedNonApplication(session, command.Intent, rejected, journalOnly: false));
        Assert.False(SqlWriteReceipt.IsConfirmedNonApplication(session, command.Intent, rejected, journalOnly: true));
        Assert.True(SqlWriteReceipt.IsConfirmedNonApplication(session, command.Intent,
            new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedFenced), journalOnly: true));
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
    public void ScopedPaneRoutesOnlyReviewedHeaderAndExplicitDraftMembership()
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
        Assert.Contains("var visibleLines = _scopedPublishedPrintLines;", scoped);
        Assert.Contains("ReferenceEquals(visibleLines, _scopedPublishedPrintLines)", scoped);
        Assert.Contains("_objectId, cursor, current, visibleLines, operation, _scopedShipmentSession", scoped);
        Assert.Contains("journalOnly: pending.JournalRecovery", scoped);
        Assert.Contains("_pendingScopedShipment = updated with { Result = null };", scoped);
        Assert.Contains("PrepareOwnedShipmentHeaderAsync", scoped);
        Assert.Contains("ExecutePrepared(_connectionString, pending.Command)", scoped);
        Assert.Contains("ReconcileOwnedSchema32(_connectionString, nonce, pending.Command.Intent)", scoped);
        Assert.Contains("VerifyScopedShipmentReadback(scopedPending, snapshot)", loading);
        Assert.Contains("AddRowsButton.IsEnabled = StockRowsButton.IsEnabled = false;", scoped);
        Assert.Contains("!CanStartScopedWrite || !ReadAdmissionCurrent",scoped);
        Assert.Contains("StockRowsButton.IsEnabled=AddRowsButton.IsEnabled && selected.All(MatchesStockQuantity)",scoped);
        Assert.Contains("if (_scopedNonce is not null) { await AddScopedDraftRowsAsync(onlyStock:true); return; }",pane);
        Assert.Contains("if(HasShipmentGridEdit() || LinesGrid.ItemsSource is not ListCollectionView { IsEditingItem:false } view)",scoped);
        Assert.Contains("selected=DisplayedDraftAdditions(view,maximum,onlyStock)",scoped);
        Assert.Contains("(onlyStock ? ShipmentQuantityPolicy.FromAvailableStock(row.Stock,row.Remaining) : row.Suggested)>0.000001m",scoped);
        Assert.Contains("AddRowsButton.IsEnabled=TryCaptureScopedDraftAddition(current,obj,out _)",scoped);
        Assert.Contains("var fromFilter=!GridSelectionScope.HasSelection(LinesGrid)",scoped);
        Assert.Contains("TryCaptureScopedDraftAddition(current,basis,out var visible,onlyStock)",scoped);
        Assert.Contains("ReferenceEquals(view,LinesGrid.ItemsSource) && filter==(EffectiveShipmentFilter,DocumentFilter.SelectedItem,RowSearch.Text)",scoped);
        Assert.Contains("visible.SequenceEqual(selected)",scoped);
        Assert.Contains("Добавить {selected.Length} позиций из всех отфильтрованных строк?",scoped);
        Assert.Contains("view.OfType<ShipmentPreviewRow>().Where(row=>RowVisible(row) && !row.InShipment",scoped);
        Assert.Contains("Take(maximum+1)",scoped);
        Assert.Contains("if(fromFilter && !Ask(",scoped);
        Assert.Contains("TryCaptureScopedDraftAddition(current,obj,out var selected)",scoped);
        Assert.Contains("obj.DraftAdditionRangesReady",scoped);
        Assert.Contains("LinesGrid.SelectedCells.Count==0",scoped);
        Assert.Contains("!row.InShipment && row.WriteEvidence is { Line:null }",scoped);
        Assert.Contains("if (_scopedNonce is not null) { await AddScopedDraftRowsAsync(); return; }",pane);
        Assert.DoesNotContain("AddRowsButton.Content=\"Добавить выбранные\"",pane);
        Assert.Contains("Добавить выделенные или все отфильтрованные позиции, отсутствующие в черновике (до 64)",pane);
        Assert.Contains("PrepareOwnedShipmentAddRowsAsync",scoped);
        Assert.Contains("addition!.HydrateConfirmedAsync",scoped);
        Assert.Contains("added.MatchesReadback(snapshot.Object.Shipments,snapshot.PrintLines",scoped);
        Assert.Contains("DraftAdditionRangesReady=SqlShipmentDraftAdditionRanges.RequiredAdaptersEnabled",loading);
        Assert.Contains("RemoveRowsButton.IsEnabled = ScopedCanRemoveDraftRows(current, obj);", scoped);
        Assert.Contains("if (_scopedNonce is not null) { await RemoveScopedDraftRowsAsync(); return; }", pane);
        Assert.Contains("PrepareOwnedShipmentRemoveRowsAsync", scoped);
        Assert.Contains("targetCurrent?.Invoke() == false", scoped);
        Assert.Contains("removed.MatchesReadback(snapshot.Object.Shipments, snapshot.PrintLines", scoped);
        Assert.Contains("QtyColumn.IsReadOnly = true;", scoped);
        Assert.Contains("QtyColumn.IsReadOnly = !ScopedCanEditDraftQuantity(current,obj)", scoped);
        var quantity=File.ReadAllText(Path.Combine(root.FullName,"src","GmcSmeta.App","ShipmentsPane.ScopedQuantity.cs"));
        Assert.Contains("ScopedKindEnabled(obj,SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind)",quantity);
        Assert.Contains("CanEditDraftQuantity:true,InShipment:true",quantity);
        Assert.Contains("PrepareOwnedShipmentDraftQuantityAsync",quantity);
        Assert.Contains("CurrentShipmentSourceRow(edit.Row)",quantity);
        Assert.Contains("deferGridEdit:true",quantity);
        Assert.Contains("if(_scopedNonce is not null){BeginScopedDraftQuantityEdit(e);return;}",pane);
        Assert.Contains("if(_scopedNonce is not null){await EndScopedDraftQuantityEditAsync(e);return;}",pane);
        Assert.Contains("DraftQuantityRangesReady=SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled",loading);
        Assert.Contains("adapter is SqlServerShipments.OwnedShipmentDraftQuantity quantity",scoped);
        var db=Path.Combine(root.FullName,"src","GmcSmeta.Core","Db");
        var setup=File.ReadAllText(Path.Combine(root.FullName,"tools","runtime-setup","GmcSmeta.RuntimeSetup","Program.cs"));
        Assert.Contains("--enable-shipment-draft-qty",setup);
        Assert.Contains("Inspect --shipment-draft-qty-status; do not retry an uncertain activation.",setup);
        var activation=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));
        var only=activation[activation.IndexOf("internal static bool EnableShipmentDraftQuantity",StringComparison.Ordinal)..
            activation.IndexOf("internal static bool EnableFirstReceipt",StringComparison.Ordinal)];
        Assert.Contains("SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled",only);
        Assert.Contains("SqlShipmentDraftQuantityRanges.ReviewedShape",only);
        Assert.DoesNotContain("Ensure",only);Assert.DoesNotContain("GRANT",only);
        var prep=activation[activation.IndexOf("internal static bool PrepareShipmentDraftQuantityRange",StringComparison.Ordinal)..
            activation.IndexOf("internal static bool PrepareDocumentLifecycleRanges",StringComparison.Ordinal)];
        Assert.Contains("PrepareAdministrativeRanges",prep);Assert.Contains("SqlShipmentDraftQuantityRanges.EnsurePositionRange",prep);
        var qty=File.ReadAllText(Path.Combine(db,"SqlServerShipments.OwnedDraftQuantity.cs"));
        Assert.Contains("SqlAdministrativeLeadingRanges.Ensure(conn,tx,1,LineRangeProof",qty);
        Assert.Contains("FirstReceiptPositionIndexDdl(movements:false)",qty);
        Assert.Contains("--prepare-shipment-draft-qty-range",setup);
        Assert.Contains("Inspect --shipment-draft-qty-range-status; do not retry an uncertain preparation.",setup);
        Assert.Contains("SHIPMENT_DRAFT_QUANTITY_RANGE_CREATED",setup);
        Assert.Contains("OriginalValuesVerifiedBeforeCommit=true,AdapterActivated=false",setup);
        Assert.DoesNotContain("EnableShipmentDraftQuantity",File.ReadAllText(Path.Combine(db,"SqlRuntimeInstaller.cs")));
        Assert.DoesNotContain("EnableShipmentDraftQuantity",File.ReadAllText(Path.Combine(root.FullName,"tools","runtime-setup","GmcSmeta.RuntimeSetup","RuntimeOfficeProtocolApply.cs")));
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
