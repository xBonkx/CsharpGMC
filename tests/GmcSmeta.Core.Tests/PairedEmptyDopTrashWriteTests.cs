using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class PairedEmptyDopTrashWriteTests
{
    [Fact]
    public void PairedWriterCannotMistakeStandaloneRestoreForItsInverse()
    {
        var path = Path.Combine(AppResourceSource.AppDirectory(), "..", "GmcSmeta.Core", "Db",
            "SqlServerTrash.EmptyDopWrite.cs");
        Assert.True(File.Exists(path), "A dedicated legal DOP trash writer is missing.");
        var src = File.ReadAllText(path);
        Assert.Contains("SqlEmptyDopTrashRestoreCommand.FixtureKind", src);
        Assert.DoesNotContain("SqlStandaloneTrashRestoreCommand", src);
        Assert.DoesNotContain("meta.rev", src);
        var journal = src.IndexOf("SqlWriteReceiptStore.Record(conn, tx, intent, receipt)", StringComparison.Ordinal);
        Assert.True(journal > 0);
        Assert.Contains("RequireMoved(", src[journal..]);
        Assert.Contains("RequireNoExternalDependencies", src[journal..]);
        Assert.Contains("RequirePairAvailable", src[journal..]);
    }

    [Fact]
    public void CommittedTrashIdIsBoundToExactPayloadAndOriginalOperation()
    {
        const string nonce = "e8f820f8daec4d42b7a605da87ff624f";
        var epoch = Guid.NewGuid();
        var evidence = new SqlServerTrash.EmptyDopEvidence(17, 3, 5, 11, 6, "ДС 1  ", "", 2,
            Guid.NewGuid(), Guid.NewGuid());
        var digest = new string('A', 64);
        var intent = SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence, digest);
        var stored = SqlWriteGeneratedIds.Encode(intent, nonce, [23]);
        var read = SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence, digest);
        Assert.Equal(23L, Assert.Single(SqlWriteGeneratedIds.Decode(stored, read, nonce, 1)));
        foreach (var wrong in new[]
        {
            SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence, new string('B', 64)),
            SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence with { OldId = 32 }, digest),
            SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch, evidence with { ClientSessionId = Guid.NewGuid() }, digest),
            SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(Guid.NewGuid(), evidence, digest)
        })
            Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(stored, wrong, nonce, 1));
    }

    [Fact]
    public void RecoveredAcknowledgmentUsesOwnDurableTrashIdButRejectsWrongDirectBytes()
    {
        const string nonce = "e8f820f8daec4d42b7a605da87ff624f";
        var epoch = Guid.NewGuid();
        var evidence = new SqlServerTrash.EmptyDopEvidence(17, 3, 5, 11, 6, "ДС 1", "", 2,
            Guid.NewGuid(), Guid.NewGuid());
        var basis = new SqlServerTrash.SqlEmptyDopTrashCommand.Basis(new(epoch, 8, 3, 5), evidence,
            new("MAIN", "Договор", "Состав объекта", "Объект"), "ДС 1", "Объект", new string('A', 64));
        var command = new SqlServerTrash.SqlEmptyDopTrashCommand(nonce, basis);
        var intent = command.Intent;
        var change = Assert.Single(intent.Changes);
        var stored = SqlWriteGeneratedIds.Encode(intent, nonce, [23]);
        var directReceipt = new SqlWriteReceipt(intent, [new(change.Target, change.Expected, change.Desired)])
            { GeneratedIdentity = stored };
        // Same decode used by journal reconciliation: the auxiliary proof is
        // read separately from its protected column.
        var recoveredReceipt = SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(directReceipt), intent);
        var reconciled = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, recoveredReceipt,
            alreadyRecorded: true);
        var ack = SqlWriteReceipt.RequireConfirmed(evidence.ClientSessionId, intent, reconciled);
        Assert.Null(ack.GeneratedIdentity);
        Assert.Equal(23L, command.DecodeConfirmedTrashId(stored, ack.GeneratedIdentity));
        Assert.Equal(23L, command.DecodeConfirmedTrashId(stored, directReceipt.GeneratedIdentity));
        Assert.Throws<SqlWriteDependencyException>(() => command.DecodeConfirmedTrashId(null, directReceipt.GeneratedIdentity));
        var wrongDirect = SqlWriteGeneratedIds.Encode(intent, nonce, [24]);
        Assert.Throws<SqlWriteDependencyException>(() => command.DecodeConfirmedTrashId(stored, wrongDirect));
        var otherOperation = SqlServerTrash.SqlEmptyDopTrashCommand.MakeIntent(epoch,
            evidence with { OperationId = Guid.NewGuid() }, basis.Digest);
        var wrongStored = SqlWriteGeneratedIds.Encode(otherOperation, nonce, [23]);
        Assert.Throws<InvalidDataException>(() => command.DecodeConfirmedTrashId(wrongStored, ack.GeneratedIdentity));
    }
}
