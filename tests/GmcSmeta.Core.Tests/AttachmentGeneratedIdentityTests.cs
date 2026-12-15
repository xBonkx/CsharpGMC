using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AttachmentGeneratedIdentityTests
{
    private const string Nonce = "11223344556677889900aabbccddeeff";

    private static SqlWriteIntent Intent(Guid? operation = null, Guid? session = null, Guid? epoch = null, string value = "same")
        => new(operation ?? Guid.NewGuid(), session ?? Guid.NewGuid(), SqlAttachmentRegisterCommand.FixtureKind,
            [new(new(SqlWriteEntity.Contract, 42, "attachments_register"), SqlWriteValue.From(null), SqlWriteValue.From(value))],
            protocolEpoch: epoch ?? Guid.NewGuid());

    [Fact]
    public void GeneratedIdentityPreservesInputOrdinalAndExactRequest()
    {
        var intent = Intent();
        var payload = SqlWriteGeneratedIds.Encode(intent, Nonce, [53, 11]);
        Assert.Equal(new long[] { 53, 11 }, SqlWriteGeneratedIds.Decode(payload, intent, Nonce, 2));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload, intent, Guid.NewGuid().ToString("N"), 2));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload, Intent(session: intent.ClientSessionId, epoch: intent.ProtocolEpoch), Nonce, 2));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload, Intent(intent.OperationId, epoch: intent.ProtocolEpoch), Nonce, 2));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload, Intent(intent.OperationId, intent.ClientSessionId), Nonce, 2));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload, Intent(intent.OperationId, intent.ClientSessionId, intent.ProtocolEpoch, "different"), Nonce, 2));
    }

    [Fact]
    public void GeneratedIdentityRefusesEmptyDuplicateTruncatedAndTrailingEvidence()
    {
        var intent = Intent();
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, Nonce, []));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, Nonce, [0]));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, Nonce, [7, 7]));
        var payload = SqlWriteGeneratedIds.Encode(intent, Nonce, [7, 9]);
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload[..^1], intent, Nonce, 2));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode([..payload, 0], intent, Nonce, 2));
        payload[0]++;
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload, intent, Nonce, 2));
    }

    [Fact]
    public void OriginalOrdinalAndExactPhysicalIdAreRequiredEvenWhenMetadataMatches()
    {
        SqlServerAttachments.Entry a = new(7, "a.pdf", "a-path", 10, "", default, "", "signed_contract", true);
        SqlServerAttachments.Entry b = new(9, "b.pdf", "b-path", 10, "", default, "", "signed_contract", false);
        SqlAttachmentRegisterCommand.FileProof[] expected =
            [new(a.Name, a.Path, a.Size, a.Role, a.IsPrimary, a.Note), new(b.Name, b.Path, b.Size, b.Role, b.IsPrimary, b.Note)];
        Assert.True(SqlAttachmentRegisterCommand.RowsMatchGeneratedIds([b, a], [7, 9], expected));
        Assert.False(SqlAttachmentRegisterCommand.RowsMatchGeneratedIds([a with { Id = 11 }, b], [7, 9], expected));
        Assert.False(SqlAttachmentRegisterCommand.RowsMatchGeneratedIds([a, b], [9, 7], expected));
        Assert.False(SqlAttachmentRegisterCommand.RowsMatchGeneratedIds([a with { Note = "changed" }, b], [7, 9], expected));
    }

    [Fact]
    public void HistoricalReceiptBytesKeepTheirExactVersionAndAuthority()
    {
        var intent = Intent();
        var actual = intent.Changes.Select(x => new SqlWriteAppliedChange(x.Target, x.Expected, x.Desired)).ToArray();
        var historical = new SqlWriteReceipt(intent, actual);
        var current = new SqlWriteReceipt(intent, actual) { GeneratedIdentity = SqlWriteGeneratedIds.Encode(intent, Nonce, [7]) };
        Assert.Equal(SqlWriteReceiptCodec.Encode(historical), SqlWriteReceiptCodec.Encode(current));
        var old = SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(historical), intent);
        Assert.Null(old.GeneratedIdentity);
        Assert.Same(old, SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId, intent, new(SqlWriteExecutionState.ConfirmedApplied, old)));
        Assert.Throws<InvalidOperationException>(() => SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId, intent, new(SqlWriteExecutionState.Unconfirmed)));
    }
}
