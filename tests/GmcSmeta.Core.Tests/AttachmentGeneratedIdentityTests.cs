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
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, Nonce, [long.MinValue]));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, Nonce, [7, 7]));
        var payload = SqlWriteGeneratedIds.Encode(intent, Nonce, [7, 9]);
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload[..^1], intent, Nonce, 2));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode([..payload, 0], intent, Nonce, 2));
        foreach (var invalid in new long[] { 0, long.MinValue, 7 })
        {
            var tampered = (byte[])payload.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(tampered.AsSpan(tampered.Length - sizeof(long)), invalid);
            Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(tampered, intent, Nonce, 2));
        }
        payload[0]++;
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Decode(payload, intent, Nonce, 2));
    }

    [Fact]
    public void GeneratedIdentityValidatesTheSameBoundedEnumerationItSerializes()
    {
        var intent = Intent();
        var changing = new GeneratedIdInput(2, pass => pass == 1 ? [53L, 11L] : [53L, 53L]);
        var payload = SqlWriteGeneratedIds.Encode(intent, Nonce, changing);
        Assert.Equal(1, changing.Enumerations);
        Assert.Equal(1, changing.CountReads);
        Assert.Equal(SqlWriteGeneratedIds.Encode(intent, Nonce, [53, 11]), payload);
        Assert.Equal(new long[] { 53, 11 }, SqlWriteGeneratedIds.Decode(payload, intent, Nonce, 2));

        var oversized = new GeneratedIdInput(SqlWriteGeneratedIds.MaxCount + 1, _ => throw new InvalidOperationException());
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, Nonce, oversized));
        Assert.Equal(0, oversized.Enumerations);
        var shortInput = new GeneratedIdInput(2, _ => [53L]);
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, Nonce, shortInput));

        var visited = 0;
        IEnumerable<long> Excess()
        {
            for (var id = 1; id <= 3; id++)
            {
                visited++;
                yield return id;
            }
            throw new InvalidOperationException("The excess tail must not be enumerated.");
        }
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.Encode(intent, Nonce, new GeneratedIdInput(2, _ => Excess())));
        Assert.Equal(3, visited);
    }

    [Fact]
    public void GeneratedPayloadRowRequiresExactNativeShapeAndLength()
    {
        var payload = SqlWriteGeneratedIds.Encode(Intent(), Nonce, [53, 11]);
        SqlWriteGeneratedIds.RequirePayloadSize(1);
        SqlWriteGeneratedIds.RequirePayloadSize(SqlWriteBinaryCodec.MaxPayloadBytes);
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.RequirePayloadSize(0));
        Assert.Throws<InvalidDataException>(() => SqlWriteGeneratedIds.RequirePayloadSize(SqlWriteBinaryCodec.MaxPayloadBytes + 1));
        using var rows = new System.Data.DataTable();
        rows.Columns.Add("generated_identity", typeof(byte[]));
        byte[]? Read(int length)
        {
            using var reader = rows.CreateDataReader();
            return SqlWriteGeneratedIds.DecodePayloadRow(reader, length);
        }
        Assert.Null(Read(payload.Length));
        rows.Rows.Add(DBNull.Value);
        Assert.Null(Read(payload.Length));
        rows.Rows.Clear();
        rows.Rows.Add((object)payload);
        Assert.Equal(payload, Read(payload.Length));
        Assert.Throws<InvalidDataException>(() => Read(payload.Length - 1));
        Assert.Throws<InvalidDataException>(() => Read(payload.Length + 1));
        Assert.Throws<InvalidDataException>(() => Read(0));
        Assert.Throws<InvalidDataException>(() => Read(SqlWriteBinaryCodec.MaxPayloadBytes + 1));
        rows.Rows.Add(DBNull.Value);
        Assert.Throws<InvalidDataException>(() => Read(payload.Length));
        rows.Rows.Clear();
        rows.Columns[0].ColumnName = "wrong_name";
        Assert.Throws<InvalidDataException>(() => Read(payload.Length));
        rows.Columns.RemoveAt(0);
        rows.Columns.Add("generated_identity", typeof(string));
        Assert.Throws<InvalidDataException>(() => Read(payload.Length));
    }

    private sealed class GeneratedIdInput(int count, Func<int, IEnumerable<long>> enumerate) : IReadOnlyList<long>
    {
        public int Count { get { CountReads++; return count; } }
        public int CountReads { get; private set; }
        public int Enumerations { get; private set; }
        public long this[int index] => throw new NotSupportedException();
        public IEnumerator<long> GetEnumerator() => enumerate(++Enumerations).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData((byte)SqlServerAttachments.NullMetadata.Note, false)]
    [InlineData((byte)SqlServerAttachments.NullMetadata.Role, false)]
    [InlineData((byte)SqlServerAttachments.NullMetadata.IsPrimary, false)]
    [InlineData((byte)SqlServerAttachments.NullMetadata.AddedBy, true)]
    [InlineData((byte)SqlServerAttachments.NullMetadata.AddedAt, true)]
    public void RegistrationProofDistinguishesSqlNullFromDisplayedDefaults(byte mask, bool matches)
    {
        SqlServerAttachments.Entry row = new(7, "a.pdf", "a-path", 10, "", default, "", "", false)
            { Nulls = (SqlServerAttachments.NullMetadata)mask };
        Assert.Equal(matches, SqlAttachmentRegisterCommand.RowsMatchGeneratedIds(
            [row], [7], [new(row.Name, row.Path, row.Size, "", false, "")]));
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

    [Theory]
    [InlineData("author")]
    [InlineData("timestamp")]
    [InlineData("null-author")]
    [InlineData("null-timestamp")]
    public void RegistrationReadbackDoesNotCertifyChangedNativeAuditMetadata(string change)
    {
        SqlServerAttachments.Entry exact = new(7, "a.pdf", "a-path", 10, "Operator ",
            new DateTime(2026, 12, 17).AddTicks(1234567), "", "", false);
        var altered = change switch
        {
            "author" => exact with { AddedBy = "Operator" },
            "timestamp" => exact with { AddedAt = exact.AddedAt.AddTicks(1) },
            "null-author" => exact with { AddedBy = "", Nulls = SqlServerAttachments.NullMetadata.AddedBy },
            _ => exact with { AddedAt = default, Nulls = SqlServerAttachments.NullMetadata.AddedAt }
        };
        SqlAttachmentRegisterCommand.FileProof[] expected = [new(exact.Name, exact.Path, exact.Size, "", false, "")];
        SqlServerAttachments.RegistrationAudit[] audit = [new(exact.Id, exact.AddedBy, exact.AddedAt)];
        Assert.True(SqlAttachmentRegisterCommand.RowsMatchGeneratedIds([exact], [7], expected, audit));
        Assert.False(SqlAttachmentRegisterCommand.RowsMatchGeneratedIds([altered], [7], expected, audit));
        Assert.False(SqlAttachmentRegisterCommand.RowsMatchGeneratedIds([exact with { Id = 9 }], [9], expected, audit));
    }

    [Theory]
    [InlineData("exact", false, true)]
    [InlineData("exact", true, true)]
    [InlineData("missing", true, false)]
    [InlineData("bad-version", true, false)]
    [InlineData("other-operation", true, false)]
    [InlineData("other-owner", true, false)]
    [InlineData("duplicate-id", true, false)]
    [InlineData("other-map", false, false)]
    public void ConfirmedRegistrationReadbackRejectsMissingOrUnprovenSupplementaryIds(
        string shape, bool recovered, bool matches)
    {
        var intent = Intent();
        long[] ownIds = [7, 9];
        var ownMap = SqlWriteGeneratedIds.Encode(intent, Nonce, ownIds);
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)))
        {
            GeneratedIdentity = recovered ? null : ownMap
        };
        var result = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied, receipt, alreadyRecorded: recovered);
        Assert.Same(receipt, SqlWriteReceipt.RequireConfirmed(intent.ClientSessionId, intent, result));
        var storedMap = shape switch
        {
            "missing" => null,
            "other-operation" => SqlWriteGeneratedIds.Encode(Intent(session: intent.ClientSessionId, epoch: intent.ProtocolEpoch), Nonce, ownIds),
            "other-owner" => SqlWriteGeneratedIds.Encode(intent, "aabb44556677889900aabbccddeeff11", ownIds),
            "other-map" => SqlWriteGeneratedIds.Encode(intent, Nonce, [9, 7]),
            _ => (byte[])ownMap.Clone()
        };
        if (shape == "bad-version") storedMap![0]++;
        if (shape == "duplicate-id")
        {
            var duplicate = Assert.IsType<byte[]>(storedMap);
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(duplicate.AsSpan(duplicate.Length - sizeof(long)), ownIds[0]);
        }

        var ids = SqlAttachmentRegisterCommand.DecodeConfirmedReadbackIds(storedMap, receipt, intent, Nonce, ownIds.Length);
        if (matches) Assert.Equal(ownIds, ids);
        else Assert.Null(ids);
    }

    [Fact]
    public void RegistrationOutputRequiresExactlyOneNativeAuditAndUsesItsFullTimestamp()
    {
        using var rows = new System.Data.DataTable();
        rows.Columns.Add("id", typeof(long));
        rows.Columns.Add("added_by", typeof(string));
        rows.Columns.Add("added_at", typeof(DateTime)).DateTimeMode = System.Data.DataSetDateTime.Unspecified;
        var timestamp = new DateTime(2026, 12, 17).AddTicks(1234567);
        rows.Rows.Add(7L, "оператор ", timestamp);
        SqlServerAttachments.RegistrationAudit Read()
        {
            using var reader = rows.CreateDataReader();
            return SqlServerAttachments.ReadRegistrationOutput(reader);
        }
        Assert.Equal(new SqlServerAttachments.RegistrationAudit(7, "оператор ", timestamp), Read());
        rows.Rows.Add(9L, "оператор ", timestamp);
        Assert.Throws<InvalidDataException>(() => Read());
        rows.Rows.RemoveAt(1);
        rows.Rows[0]["added_by"] = DBNull.Value;
        Assert.Throws<InvalidDataException>(() => Read());
        rows.Rows[0]["added_by"] = "";
        rows.Rows[0]["added_at"] = DBNull.Value;
        Assert.Throws<InvalidDataException>(() => Read());
    }
}
