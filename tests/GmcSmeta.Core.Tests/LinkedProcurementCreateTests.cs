using System.Collections.Immutable;
using System.Data;
using GmcSmeta.Core.Db;
using Xunit;

namespace GmcSmeta.Core.Tests;

public sealed class LinkedProcurementCreateTests
{
    private static readonly string Nonce = Guid.NewGuid().ToString("N");
    private static readonly Guid Session = Guid.NewGuid();

    private static (SqlServerProcurement.ScopedBuySnapshot Displayed, SqlServerProcurement.LinkedNoteOriginal Original) Capture()
    {
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 10, 1, 352);
        var row = new SqlServerProcurement.BuyRow(17, "Система", "Клапан", "шт", 1, 200,
            "none", "", "", "", null, "", "", "", null, null, "", "", false, 0, 0, false, false, [], SystemId: 48);
        var original = new SqlServerProcurement.LinkedNoteOriginal(row, 10, 19, "kp", 12, epoch, Nonce);
        var display = new SqlServerProcurement.BuySnapshot([row], [], "", new DateTime(2026, 12, 16))
        { CanWrite = true, LinkedNoteNonce = Nonce };
        return (new(display, cursor, ImmutableDictionary<(long, SqlProcurementField), SqlProcurementFieldOriginal>.Empty,
            null, 10, true, true)
        { LinkedNoteOriginals = ImmutableDictionary<long, SqlServerProcurement.LinkedNoteOriginal>.Empty.Add(17, original) }, original);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t\r\n  ")]
    public void EmptyFirstNoteIsNotAnInsert(string input)
    {
        var (displayed, original) = Capture();
        Assert.Null(SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(Nonce, displayed, original,
            Guid.NewGuid(), Session, input));
    }

    [Fact]
    public void QueuedIntentKeepsExactOriginalAndFirstNoteDuringPreparation()
    {
        var (displayed, original) = Capture();
        var op = Guid.NewGuid();
        var command = Assert.IsType<SqlServerProcurement.OwnedLinkedNoteCreate>(
            SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(Nonce, displayed, original, op, Session, "  строка  "));
        Assert.Same(original, command.Original);
        Assert.Same(displayed.Cursor, command.Cursor);
        var change = Assert.Single(command.Intent.Changes);
        Assert.Null(change.Expected.Value);
        Assert.Equal("строка", change.Desired.Value);
        Assert.Equal(original.Row.PositionId, change.Target.Id);
        Assert.Contains(command.Intent.Expectations,
            e => e.Target.Field == "procurement_id" && e.Target.Id == original.Row.PositionId && e.Expected.Value is null);
        var prepared = SqlWriteExecutor.Prepare(command.Intent, command);
        Assert.Same(command, prepared.Adapter);
    }

    [Fact]
    public void CopiedOriginalWrongOwnerAndChangedEpochFailBeforeFifo()
    {
        var (displayed, original) = Capture();
        void Reject(string owner, SqlServerProcurement.ScopedBuySnapshot current,
            SqlServerProcurement.LinkedNoteOriginal evidence) =>
            Assert.Throws<SqlWriteDependencyException>(() => SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(
                owner, current, evidence, Guid.NewGuid(), Session, "test"));
        Reject(Nonce, displayed, original with { });
        Reject(Guid.NewGuid().ToString("N"), displayed, original);
        Reject(Nonce, displayed with { Cursor = new SqlWriteFeedCursor(Guid.NewGuid(), 11, 1, 352) }, original);
        Reject(Nonce, displayed with { ProjectionAdmitted = false }, original);
    }

    [Fact]
    public void ExistingNativeLinkIsNotAValidCreationOriginal()
    {
        var (displayed, original) = Capture();
        var linked = original with { Row = original.Row with { ProcurementId = 101 } };
        var inconsistent = displayed with { LinkedNoteOriginals = displayed.LinkedNoteOriginals.SetItem(17, linked) };
        Assert.Throws<SqlWriteDependencyException>(() => SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(
            Nonce, inconsistent, linked, Guid.NewGuid(), Session, "test"));
    }

    [Fact]
    public void ReadbackMustProveProtectedIdAndNativeValuesNotJustSameDisplayedText()
    {
        using var table = new DataTable();
        Type[] schema = [typeof(long), typeof(long), typeof(string), typeof(string), typeof(long),
            typeof(double), typeof(DateTime), typeof(DateTime), typeof(string), typeof(string),
            typeof(string), typeof(string), typeof(string), typeof(string), typeof(bool)];
        foreach (var type in schema) table.Columns.Add(new DataColumn { DataType = type });
        object[] exact = [77L, 17L, "заметка", "Клапан", DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value,
            "buy", "", "", "", "", "", false];
        table.Rows.Add(exact);

        bool Match(long storedId = 77, long sourceId = 17)
        {
            using var reader = table.CreateDataReader();
            Assert.True(reader.Read());
            return SqlServerProcurement.OwnedLinkedNoteCreate.MatchesNativeRow(reader,
                storedId, sourceId, "заметка", "Клапан");
        }
        Assert.True(Match());
        Assert.False(Match(storedId: 78));
        Assert.False(Match(sourceId: 18));
        foreach (var (ordinal, changed) in new (int, object)[]
                 { (2, "заметка "), (3, "клапан"), (5, 0d), (9, DBNull.Value), (14, DBNull.Value) })
        {
            table.Rows[0][ordinal] = changed;
            Assert.False(Match());
            table.Rows[0][ordinal] = exact[ordinal];
        }
    }

    [Fact]
    public void AcknowledgementAloneDoesNotProvePublishedRowAndIsNeverAWriteRetry()
    {
        var (displayed, original) = Capture();
        var command = SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(Nonce, displayed, original,
            Guid.NewGuid(), Session, "test")!;
        var change = command.Intent.Changes.Single();
        var receipt = new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)]);
        var replay = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt, alreadyRecorded: true);
        Assert.False(command.MatchesReadback(displayed, Session, replay));
        Assert.False(command.MatchesReadback(displayed with { ConfirmedLinkedNoteCreation = Guid.NewGuid() }, Session, replay));
        Assert.True(command.MatchesReadback(displayed with { ConfirmedLinkedNoteCreation = receipt.OperationId }, Session, replay));
        Assert.Throws<InvalidOperationException>(() => command.MatchesReadback(displayed, Guid.NewGuid(), replay));
    }

    [Fact]
    public void DirectReceiptMustAgreeWithProtectedPayloadButReplayDoesNotNeedIt()
    {
        var (displayed, original) = Capture();
        var command = SqlServerProcurement.OwnedLinkedNoteCreate.Prepare(Nonce, displayed, original,
            Guid.NewGuid(), Session, "test")!;
        var change = command.Intent.Changes.Single();
        var protectedPayload = SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [77L]);
        SqlWriteExecutionResult Result(byte[]? artifact) => new(SqlWriteExecutionState.ConfirmedApplied,
            new SqlWriteReceipt(command.Intent, [new(change.Target, change.Expected, change.Desired)])
            { GeneratedIdentity = artifact }, alreadyRecorded: artifact is null);
        Assert.Equal(77, command.DecodeProtectedId(protectedPayload, Result(null)));
        Assert.Equal(77, command.DecodeProtectedId(protectedPayload, Result(protectedPayload.ToArray())));
        Assert.Throws<InvalidDataException>(() => command.DecodeProtectedId(protectedPayload,
            Result(SqlWriteGeneratedIds.Encode(command.Intent, Nonce, [78L]))));
        Assert.Throws<InvalidDataException>(() => command.DecodeProtectedId(
            SqlWriteGeneratedIds.Encode(command.Intent, Guid.NewGuid().ToString("N"), [77L]), Result(null)));
    }

    [Fact]
    public void InsertIdReaderRejectsExtraResultsAndWrongNativeShape()
    {
        using var id = new DataTable();
        id.Columns.Add("id", typeof(long));
        id.Rows.Add(77L);
        using (var good = id.CreateDataReader())
            Assert.Equal(77, SqlServerProcurement.OwnedLinkedNoteCreate.ReadGeneratedId(good));
        using var extra = new DataTable();
        extra.Columns.Add("id", typeof(long));
        using (var extraResult = new DataTableReader([id, extra]))
            Assert.Throws<InvalidDataException>(() => SqlServerProcurement.OwnedLinkedNoteCreate.ReadGeneratedId(extraResult));
        id.Rows.Add(78L);
        using (var duplicate = id.CreateDataReader())
            Assert.Throws<InvalidDataException>(() => SqlServerProcurement.OwnedLinkedNoteCreate.ReadGeneratedId(duplicate));
        using var wrong = new DataTable();
        wrong.Columns.Add("id", typeof(int));
        wrong.Rows.Add(77);
        using var wrongNativeType = wrong.CreateDataReader();
        Assert.Throws<InvalidDataException>(() => SqlServerProcurement.OwnedLinkedNoteCreate.ReadGeneratedId(wrongNativeType));
    }
}
