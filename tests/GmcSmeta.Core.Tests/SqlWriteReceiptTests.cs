using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteReceiptTests
{
    private static SqlWriteIntent Intent(object? before = null, object? after = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "cell", [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From(before), SqlWriteValue.From(after))]);
    [Fact]
    public void Audit2500CellWindowRequiresEveryReceiptAndRejectsChangedFormula()
    {
        var epoch = Guid.NewGuid();
        var basis = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var end = new SqlWriteFeedCursor(epoch, 13, 1, 7);
        var session = Guid.NewGuid();
        SqlWriteReceipt Make(string field) => Actual(new SqlWriteIntent(Guid.NewGuid(), session, "cell",
            [new(new(SqlWriteEntity.Position, 42, field), SqlWriteValue.From(1d), SqlWriteValue.From(2d))],
            protocolEpoch: epoch));
        SqlWriteNotification Event(SqlWriteReceipt r, long version) => SqlWriteNotificationCodec.Decode(
            SqlWriteNotificationCodec.Encode(r, epoch), r.OperationId, session, epoch, r.RequestFingerprint, version);
        foreach (var field in new[] { "qty", "purchase_price", "work_price", "work_cost", "work_sell", "note" })
        {
            var first = Make("price");
            var second = Make(field);
            var page = new SqlWriteFeedPage(end, [Event(first, 11), Event(second, 12)]);
            Assert.True(page.ProvesCellWrites(basis, [second, first]));
            Assert.False(page.ProvesCellWrites(basis, [first]));
            Assert.False(page.ProvesCellWrites(basis, [first, first]));
            Assert.False(page.ProvesCellWrites(basis, [first, Make(field)]));
        }
        var formula = Make("formula_price");
        Assert.False(new SqlWriteFeedPage(end, [Event(formula, 11)]).ProvesCellWrites(basis, [formula]));
    }

    [Fact]
    public void OwnPriceRequiresCompleteMatchingWindow()
    {
        var epoch = Guid.NewGuid();
        var basis = new SqlWriteFeedCursor(epoch, 10, 1, 7);
        var end = new SqlWriteFeedCursor(epoch, 11, 1, 7);
        var target = new SqlWriteTarget(SqlWriteEntity.Position, 42, "price");
        var receipt = Actual(new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "cell",
            [new(new(SqlWriteEntity.Position, 42, "formula_price"), SqlWriteValue.From(null), SqlWriteValue.From(null)),
             new(target, SqlWriteValue.From(1d), SqlWriteValue.From(2d))], protocolEpoch: epoch));
        SqlWriteNotification Event(Guid op, SqlWriteTarget address) =>
            new(op, receipt.ClientSessionId, epoch, receipt.RequestFingerprint, 11, [address]);
        var own = Event(receipt.OperationId, target);
        var peer = Event(Guid.NewGuid(), target);
        bool Eligible(SqlWriteFeedPage page) => page.ProvesCellWrites(basis, [receipt]);
        Assert.True(Eligible(new(end, [own])));
        Assert.False(Eligible(new(end, [peer])));
        Assert.False(Eligible(new(end, [own, peer])));
        Assert.False(Eligible(new(end, [])));
        Assert.False(Eligible(new(end, [own], more: true)));
        Assert.False(Eligible(new(end, [own], reason: "retention")));
        Assert.False(Eligible(new(basis, [own])));
        Assert.False(Eligible(new(end, [Event(receipt.OperationId, new(SqlWriteEntity.Position, 43, "price"))])));
    }

    private static SqlWriteReceipt Actual(SqlWriteIntent intent) => new(intent,
        intent.Changes.Select(c => new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));

    [Fact]
    public void ActualReceiptRejectsMissingForeignDuplicateOrInventedChanges()
    {
        var intent = Intent("old", "new");
        var change = new SqlWriteAppliedChange(intent.Changes[0].Target, intent.Changes[0].Expected, intent.Changes[0].Desired);
        Assert.Throws<InvalidOperationException>(() => new SqlWriteReceipt(intent, []));
        Assert.Throws<InvalidOperationException>(() => new SqlWriteReceipt(intent, [change, change]));
        Assert.Throws<InvalidOperationException>(() => new SqlWriteReceipt(intent, [change with { Target = new(SqlWriteEntity.Position, 2, "note") }]));
        Assert.Throws<InvalidOperationException>(() => new SqlWriteReceipt(intent, [change with { Before = SqlWriteValue.From("foreign") }]));
        Assert.Throws<InvalidOperationException>(() => new SqlWriteReceipt(intent, [change with { After = SqlWriteValue.From("invented") }]));
    }

    [Fact]
    public void CodecPreservesEverySupportedScalarAndExactUtf16()
    {
        object?[] values = [null, "", "Примечание \uD800", true, (byte)3, (short)4, 5, 6L, 7.2500m,
            -0d, -0f, new DateTime(2026, 12, 13, 1, 2, 3, DateTimeKind.Utc),
            new DateTimeOffset(2026, 12, 13, 1, 2, 3, TimeSpan.FromHours(10)), Guid.Parse("00112233-4455-6677-8899-aabbccddeeff")];
        foreach (var value in values)
        {
            var intent = Intent(value, value);
            var decoded = SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(Actual(intent)), intent);
            Assert.Equal(intent.OperationId, decoded.OperationId);
            Assert.Equal(intent.ClientSessionId, decoded.ClientSessionId);
            Assert.Equal(intent.Changes[0].Expected, decoded.Changes[0].Before);
            Assert.Equal(intent.Changes[0].Desired, decoded.Changes[0].After);
            if (value is Guid id)
            {
                var bytes = SqlWriteReceiptCodec.Encode(Actual(intent));
                Assert.Equal(id.ToByteArray(), bytes[^16..]);
                Assert.Equal((byte)12, bytes[^17]);
                Assert.Throws<EndOfStreamException>(() => SqlWriteReceiptCodec.Decode(bytes[..^1], intent));
            }
        }
    }

    [Fact]
    public void ReceiptAndNotificationKeepTheirDistinctVersionOneByteLayouts()
    {
        const string operation = "00000000000000000000000000000001";
        const string session = "00000000000000000000000000000002";
        const string epoch = "00000000000000000000000000000003";
        const string emptyEpoch = "00000000000000000000000000000000";
        const string header = "01000000" + operation + session;
        // count=1, Position=3, id=1, four UTF-16 code units spelling note.
        const string target = "01000000030000000100000000000000040000006E006F0074006500";
        var intent = new SqlWriteIntent(Guid.ParseExact(operation, "N"), Guid.ParseExact(session, "N"), "cell",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From(false), SqlWriteValue.From(true))],
            protocolEpoch: Guid.ParseExact(epoch, "N"));
        var actual = Actual(intent);
        var receipt = Convert.FromHexString(header + intent.RequestFingerprint + target + "02000201");
        Assert.Equal(receipt, SqlWriteReceiptCodec.Encode(actual));
        Assert.Equal(actual.Changes.ToArray(), SqlWriteReceiptCodec.Decode(receipt, intent).Changes.ToArray());
        // Fingerprint comparison preserves ordinal uppercase identity and exact read length.
        using (var headerOnly = new BinaryReader(new MemoryStream(receipt[..68])))
            Assert.False(SqlWriteBinaryCodec.MatchesJournalIdentity(headerOnly, 1, intent.OperationId,
                intent.ClientSessionId, null, intent.RequestFingerprint.ToLowerInvariant()));
        Assert.Throws<EndOfStreamException>(() => SqlWriteReceiptCodec.Decode(receipt[..67], intent));
        var corruptFingerprint = receipt.ToArray();
        corruptFingerprint[67] ^= 1;
        Assert.Throws<InvalidDataException>(() => SqlWriteReceiptCodec.Decode(corruptFingerprint, intent));
        foreach (var (value, encodedEpoch) in new (Guid?, string)[] { (intent.ProtocolEpoch, epoch), (null, emptyEpoch) })
        {
            var notification = Convert.FromHexString(header + encodedEpoch + intent.RequestFingerprint + target);
            Assert.Equal(notification, SqlWriteNotificationCodec.Encode(actual, value));
            Assert.Equal(System.Security.Cryptography.SHA256.HashData(notification),
                SqlWriteNotificationCodec.Digest(actual, value, out var length));
            Assert.Equal(notification.Length, length);
            Assert.Equal(intent.Changes[0].Target, SqlWriteNotificationCodec.Decode(notification,
                intent.OperationId, intent.ClientSessionId, value ?? Guid.Empty, intent.RequestFingerprint, 1).Targets.Single());
        }
    }

    [Fact]
    public void ReplayVerifiesAndReusesExactLargeTextWithoutRetainingDuplicateStrings()
    {
        var before = new string('Ж', 120_000) + "\uD800\r\n ";
        var after = new string('я', 120_000) + "\uDC00\t ";
        var intent = Intent(before, after);
        var encoded = SqlWriteReceiptCodec.Encode(Actual(intent));
        var replay = SqlWriteReceiptCodec.Decode(encoded, intent);
        Assert.Same(intent.Changes[0].Expected, replay.Changes[0].Before);
        Assert.Same(intent.Changes[0].Desired, replay.Changes[0].After);
        Assert.Equal(encoded, SqlWriteReceiptCodec.Encode(replay));
        // Exact comparison at both sides of a scratch boundary, in the
        // middle and at the final UTF-16 unit, including isolated surrogates.
        var afterStart = encoded.Length - after.Length * 2;
        foreach (var index in new[] { 0, 255, 256, 511, 512, after.Length - 3, after.Length - 1 })
        {
            var changed = (byte[])encoded.Clone();
            changed[afterStart + index * 2] ^= 1;
            Assert.Throws<InvalidOperationException>(() => SqlWriteReceiptCodec.Decode(changed, intent));
        }
        Assert.Throws<EndOfStreamException>(() => SqlWriteReceiptCodec.Decode(encoded[..^1], intent));

        // The decoder has always accepted unique targets in a different
        // physical order; verify each against its own immutable intent.
        var group = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From(before), SqlWriteValue.From(after)),
             new(new(SqlWriteEntity.Position, 2, "note"), SqlWriteValue.From(after), SqlWriteValue.From(before))]);
        var bytes = SqlWriteReceiptCodec.Encode(Actual(group));
        using var swapped = new MemoryStream();
        swapped.Write(bytes, 0, 72);
        var second = (bytes.Length - 72) / 2;
        swapped.Write(bytes, 72 + second, second);
        swapped.Write(bytes, 72, second);
        var reordered = SqlWriteReceiptCodec.Decode(swapped.ToArray(), group);
        Assert.Equal(bytes, SqlWriteReceiptCodec.Encode(reordered));
        Assert.Same(group.Changes[1].Desired, reordered.Changes[1].After);
    }

    [Fact]
    public void CorruptTruncatedTrailingAndOtherOperationPayloadsAreRejected()
    {
        var intent = Intent("before", "after");
        var encoded = SqlWriteReceiptCodec.Encode(Actual(intent));
        Assert.Throws<InvalidDataException>(() => SqlWriteReceiptCodec.Decode(encoded, Intent("before", "after")));
        Assert.ThrowsAny<IOException>(() => SqlWriteReceiptCodec.Decode(encoded[..^1], intent));
        Assert.Throws<InvalidDataException>(() => SqlWriteReceiptCodec.Decode([.. encoded, 0], intent));
        var wrongVersion = (byte[])encoded.Clone();
        wrongVersion[0] = 127;
        Assert.Throws<InvalidDataException>(() => SqlWriteReceiptCodec.Decode(wrongVersion, intent));
        var badCount = (byte[])encoded.Clone();
        // Header: int32 version + 16 operation + 16 session + 32 hash, then int32 target count.
        Array.Copy(BitConverter.GetBytes(int.MaxValue), 0, badCount, 68, 4);
        Assert.Throws<InvalidDataException>(() => SqlWriteReceiptCodec.Decode(badCount, intent));

        // A v1 Boolean scalar is exactly tag 2 followed by byte 0 or 1.
        // ReadBoolean would otherwise silently interpret any nonzero byte as true.
        var flagIntent = Intent(true, true);
        var flags = SqlWriteReceiptCodec.Encode(Actual(flagIntent));
        Assert.Equal(new byte[] { 2, 1, 2, 1 }, flags[^4..]);
        foreach (var offset in new[] { flags.Length - 3, flags.Length - 1 })
        {
            foreach (var invalid in new byte[] { 2, 255 })
            {
                var corrupt = (byte[])flags.Clone();
                corrupt[offset] = invalid;
                Assert.Throws<InvalidDataException>(() => SqlWriteReceiptCodec.Decode(corrupt, flagIntent));
            }
        }
    }

    [Fact]
    public void ReceiptRejectsNoncanonicalTargetAndDecimalEvidence()
    {
        var intent = Intent(1m, 1m);
        var encoded = SqlWriteReceiptCodec.Encode(Actual(intent));
        // Header 72, target entity/id/length 16, then UTF-16 field.
        var alias = (byte[])encoded.Clone();
        Assert.Equal((byte)'n', alias[88]);
        alias[88] = (byte)'N';
        Assert.Throws<InvalidDataException>(() => SqlWriteReceiptCodec.Decode(alias, intent));

        // Replace the final scalar (tag + int32 length + UTF-16 '1').
        Assert.Equal(new byte[] { 7, 1, 0, 0, 0, 49, 0 }, encoded[^7..]);
        foreach (var invalid in new[] { "1.0", " 1", "1E+00",
                     "1.00000000000000000000000000001", new string('1', 41) })
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(encoded[..^7]);
            writer.Write((byte)7);
            SqlWriteBinaryCodec.Text(writer, invalid);
            Assert.Throws<InvalidDataException>(() => SqlWriteReceiptCodec.Decode(stream.ToArray(), intent));
        }
        foreach (var value in new[] { decimal.MinValue, decimal.MaxValue, 0.0000000000000000000000000001m,
                     -0.0000000000000000000000000001m, 7.2500m, 0m })
        {
            var exact = Intent(value, value);
            Assert.Equal(exact.Changes[0].Desired,
                SqlWriteReceiptCodec.Decode(SqlWriteReceiptCodec.Encode(Actual(exact)), exact).Changes[0].After);
        }
    }

    [Fact]
    public void UnreadableTerminalIdentityDoesNotProveRejection()
    {
        var intent = Intent("old", "new");
        using var rows = new System.Data.DataTable();
        rows.Columns.Add("client_session_id", typeof(Guid));
        rows.Columns.Add("request_hash", typeof(byte[]));
        rows.Columns.Add("receipt_version", typeof(int));
        rows.Columns.Add("outcome", typeof(byte));
        rows.Columns.Add("receipt_length", typeof(long));
        rows.Columns.Add("receipt_payload", typeof(byte[]));
        rows.Columns.Add("notification_length", typeof(long));
        rows.Columns.Add("notification_hash", typeof(byte[]));
        var hash = Convert.FromHexString(intent.RequestFingerprint);
        var noMatchProven = false;
        void Observe() => noMatchProven = true;
        using (var missing = rows.CreateDataReader())
            Assert.Equal(SqlWriteJournalState.NotRecorded, SqlWriteReceiptStore.ReadLookup(missing, intent, Observe).State);
        Assert.True(noMatchProven);

        // Read errors and empty results of an unrelated shape must not prove absence.
        noMatchProven = false;
        using (var closed = rows.CreateDataReader())
        {
            closed.Close();
            Assert.ThrowsAny<InvalidOperationException>(() => SqlWriteReceiptStore.ReadLookup(closed, intent, Observe));
            Assert.False(noMatchProven);
        }
        using (var wrong = new System.Data.DataTable())
        {
            wrong.Columns.Add("unrelated", typeof(int));
            using var reader = wrong.CreateDataReader();
            Assert.Throws<InvalidDataException>(() => SqlWriteReceiptStore.ReadLookup(reader, intent, Observe));
            Assert.False(noMatchProven);
        }

        // An identically typed unrelated SELECT must not certify absence.
        rows.Columns[0].ColumnName = "unrelated";
        using (var wrongName = rows.CreateDataReader())
        {
            Assert.Throws<InvalidDataException>(() => SqlWriteReceiptStore.ReadLookup(wrongName, intent, Observe));
            Assert.False(noMatchProven);
        }
        rows.Columns[0].ColumnName = "client_session_id";

        foreach (var identity in new (object Session, object Hash)[]
        {
            (DBNull.Value, hash),
            (intent.ClientSessionId, DBNull.Value),
            (Guid.NewGuid(), hash),
            (Guid.Empty, hash),
            (Guid.Empty, new byte[32]),
            (intent.ClientSessionId, new byte[32]),
            (intent.ClientSessionId, new byte[31])
        })
        {
            rows.Clear();
            rows.Rows.Add(identity.Session, identity.Hash, 1, (byte)2, DBNull.Value, DBNull.Value);
            noMatchProven = false;
            using var reader = rows.CreateDataReader();
            if (identity.Session == DBNull.Value || identity.Hash == DBNull.Value)
            {
                Assert.Throws<InvalidCastException>(() => SqlWriteReceiptStore.ReadLookup(reader, intent, Observe));
                Assert.False(noMatchProven);
            }
            else
            {
                Assert.Throws<InvalidDataException>(() => SqlWriteReceiptStore.ReadLookup(reader, intent, Observe));
                Assert.Equal((Guid)identity.Session != Guid.Empty && ((byte[])identity.Hash).Length == 32, noMatchProven);
            }
        }

        rows.Clear();
        rows.Rows.Add(Guid.NewGuid(), hash, 1, (byte)2, DBNull.Value, DBNull.Value);
        rows.Rows.Add(intent.ClientSessionId, hash, 1, (byte)2, DBNull.Value, DBNull.Value);
        noMatchProven = false;
        using (var ambiguous = rows.CreateDataReader())
            Assert.Throws<InvalidDataException>(() => SqlWriteReceiptStore.ReadLookup(ambiguous, intent, Observe));
        Assert.False(noMatchProven);

        rows.Clear();
        rows.Rows.Add(intent.ClientSessionId, hash, 1, (byte)2, DBNull.Value, DBNull.Value);
        using (var fenced = rows.CreateDataReader())
            Assert.Equal(SqlWriteJournalState.Fenced, SqlWriteReceiptStore.ReadLookup(fenced, intent, Observe).State);
        Assert.False(noMatchProven);

        var encoded = SqlWriteReceiptCodec.Encode(Actual(intent));
        var notification = SqlWriteNotificationCodec.Encode(Actual(intent), intent.ProtocolEpoch);
        var notificationHash = System.Security.Cryptography.SHA256.HashData(notification);
        rows.Clear();
        rows.Rows.Add(intent.ClientSessionId, hash, 1, (byte)1, (long)encoded.Length, encoded,
            (long)notification.Length, notificationHash);
        using (var recorded = rows.CreateDataReader())
        {
            var result = SqlWriteReceiptStore.ReadLookup(recorded, intent, Observe);
            Assert.Equal(SqlWriteJournalState.Recorded, result.State);
            Assert.Equal(intent.OperationId, result.Receipt!.OperationId);
            Assert.Equal(Actual(intent).Changes, result.Receipt.Changes);
        }
        Assert.False(noMatchProven);
        rows.Rows.Add(intent.ClientSessionId, hash, 1, (byte)1, (long)encoded.Length, encoded,
            (long)notification.Length, notificationHash);
        using (var duplicate = rows.CreateDataReader())
            Assert.Throws<InvalidDataException>(() => SqlWriteReceiptStore.ReadLookup(duplicate, intent, Observe));
        Assert.False(noMatchProven);

        rows.Clear();
        rows.Rows.Add(intent.ClientSessionId, hash, 1, (byte)1, (long)encoded.Length, encoded[..^1],
            (long)notification.Length, notificationHash);
        using (var truncated = rows.CreateDataReader())
            Assert.ThrowsAny<IOException>(() => SqlWriteReceiptStore.ReadLookup(truncated, intent, Observe));
        Assert.False(noMatchProven);

        // A valid receipt alone is not sufficient: the matching immutable row
        // must carry its canonical notification, even for an empty target set.
        foreach (var invalid in new (object Length, object Hash)[]
        {
            (DBNull.Value, DBNull.Value),
            (0L, DBNull.Value),
            ((long)SqlWriteReceiptCodec.MaxPayloadBytes + 1, DBNull.Value),
            ((long)notification.Length, new byte[31]),
            ((long)notification.Length, new byte[32]),
            ((long)notification.Length + 1, notificationHash)
        })
        {
            rows.Clear();
            rows.Rows.Add(intent.ClientSessionId, hash, 1, (byte)1, (long)encoded.Length, encoded,
                invalid.Length, invalid.Hash);
            using var invalidNotification = rows.CreateDataReader();
            Assert.Throws<InvalidDataException>(() => SqlWriteReceiptStore.ReadLookup(invalidNotification, intent, Observe));
            Assert.False(noMatchProven);
        }
        rows.Clear();
        rows.Rows.Add(intent.ClientSessionId, hash, 1, (byte)2, DBNull.Value, DBNull.Value,
            (long)notification.Length, notificationHash);
        using (var invalidFence = rows.CreateDataReader())
            Assert.Throws<InvalidDataException>(() => SqlWriteReceiptStore.ReadLookup(invalidFence, intent, Observe));
        Assert.False(noMatchProven);

        var noOp = Intent("unchanged", "unchanged");
        var noOpReceipt = SqlWriteReceiptCodec.Encode(Actual(noOp));
        var noOpNotification = SqlWriteNotificationCodec.Encode(Actual(noOp), noOp.ProtocolEpoch);
        rows.Clear();
        rows.Rows.Add(noOp.ClientSessionId, Convert.FromHexString(noOp.RequestFingerprint), 1, (byte)1,
            (long)noOpReceipt.Length, noOpReceipt, (long)noOpNotification.Length,
            System.Security.Cryptography.SHA256.HashData(noOpNotification));
        using (var validNoOp = rows.CreateDataReader())
            Assert.Equal(SqlWriteJournalState.Recorded, SqlWriteReceiptStore.ReadLookup(validNoOp, noOp, Observe).State);
        Assert.False(noMatchProven);

        // A 2500-row palette is larger than 8000 bytes. The admitted
        // SQL Server 2016+ route keeps the same digest-only wire shape,
        // never transfers the full notification and uses the shared codec.
        var palette = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "fixture32_position_note",
            Enumerable.Range(1, 2500).Select(i => new SqlWriteChange(
                new(SqlWriteEntity.Position, i, "cost_color"), SqlWriteValue.From(""), SqlWriteValue.From("#E8F0FE"))),
            atomicGroupId: Guid.NewGuid(), protocolEpoch: Guid.NewGuid());
        var actualPalette = Actual(palette);
        var paletteReceipt = SqlWriteReceiptCodec.Encode(actualPalette);
        var paletteNotification = SqlWriteNotificationCodec.Encode(actualPalette, palette.ProtocolEpoch);
        Assert.True(paletteNotification.Length > 8000);
        var paletteDigest = System.Security.Cryptography.SHA256.HashData(paletteNotification);
        Assert.Equal(paletteDigest, SqlWriteNotificationCodec.Digest(actualPalette, palette.ProtocolEpoch, out var paletteLength));
        Assert.Equal(paletteNotification.Length, paletteLength);
        void AddPalette(long length, byte[] digest)
        {
            rows.Clear();
            rows.Rows.Add(palette.ClientSessionId, Convert.FromHexString(palette.RequestFingerprint), 1, (byte)1,
                (long)paletteReceipt.Length, paletteReceipt, length, digest);
        }
        AddPalette(paletteLength, paletteDigest);
        using (var large = rows.CreateDataReader())
        {
            var result = SqlWriteReceiptStore.ReadLookup(large, palette, Observe);
            Assert.Equal(SqlWriteJournalState.Recorded, result.State);
            Assert.Equal(2500, result.Receipt!.Changes.Count);
        }
        var corruptLarge = (byte[])paletteNotification.Clone();
        corruptLarge[^1] ^= 1;
        foreach (var invalid in new[] {
            (Length: (long)paletteLength, Digest: System.Security.Cryptography.SHA256.HashData(corruptLarge)),
            (Length: (long)paletteLength - 1, Digest: paletteDigest) })
        {
            AddPalette(invalid.Length, invalid.Digest);
            using var invalidLarge = rows.CreateDataReader();
            Assert.Throws<InvalidDataException>(() => SqlWriteReceiptStore.ReadLookup(invalidLarge, palette, Observe));
            Assert.False(noMatchProven);
        }
    }

    [Fact]
    public void PreparationCompletionRequiresExactMarkerAndEndOfBatch()
    {
        using var prefix = new System.Data.DataTable();
        prefix.Columns.Add("prior", typeof(int));
        prefix.Rows.Add(0);
        using var completed = new System.Data.DataTable();
        completed.Columns.Add("preparation_completed", typeof(int));
        completed.Rows.Add(1);
        using (var reader = new System.Data.DataTableReader([prefix, completed]))
            SqlWritePreparation.ReadCompletion(reader);
        using (var trailing = new System.Data.DataTableReader([prefix, completed, prefix]))
            Assert.Throws<InvalidDataException>(() => SqlWritePreparation.ReadCompletion(trailing));
        completed.Columns[0].ColumnName = "unrelated";
        using (var unrelated = new System.Data.DataTableReader([prefix, completed]))
            Assert.Throws<InvalidDataException>(() => SqlWritePreparation.ReadCompletion(unrelated));
        completed.Columns[0].ColumnName = "preparation_completed";
        completed.Rows.Add(1);
        using (var duplicate = new System.Data.DataTableReader([prefix, completed]))
            Assert.Throws<InvalidDataException>(() => SqlWritePreparation.ReadCompletion(duplicate));
        completed.Clear();
        completed.Rows.Add(DBNull.Value);
        using (var missing = new System.Data.DataTableReader([prefix, completed]))
            Assert.Throws<InvalidDataException>(() => SqlWritePreparation.ReadCompletion(missing));
        completed.Clear();
        completed.Rows.Add(0);
        using (var failed = new System.Data.DataTableReader([prefix, completed]))
            Assert.Throws<InvalidDataException>(() => SqlWritePreparation.ReadCompletion(failed));
        using var absent = new System.Data.DataTableReader(prefix);
        Assert.Throws<InvalidDataException>(() => SqlWritePreparation.ReadCompletion(absent));
    }

    [Fact]
    public void MutationCannotChangeExistingReceiptAndOperationLockComesFirst()
    {
        var intent = Intent("old", "new");
        var changes = new List<SqlWriteAppliedChange> { new(intent.Changes[0].Target, intent.Changes[0].Expected, intent.Changes[0].Desired) };
        var actual = new SqlWriteReceipt(intent, changes);
        changes.Clear();
        Assert.Single(actual.Changes);
        Assert.Throws<NotSupportedException>(() => ((IList<SqlWriteAppliedChange>)actual.Changes).Clear());
        var plan = new SqlWriteScopePlan([new(new(SqlWriteEntity.Contract, 1, SqlWriteScopeRole.Structure), SqlWriteLockMode.Shared),
            new(SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive)]);
        Assert.Equal(SqlWriteScopeKey.ForOperation(intent.OperationId), plan.Requests[0].Key);
    }
    [Fact]
    public void ExactSizedReceiptAndNotificationMatchPreviousWireFormat()
    {
        object?[] values = [null, "", "  text \uD800\r\n", true, (byte)3, (short)4, 5, 6L, 7.2500m,
            -0d, -0f, new DateTime(2026, 12, 13, 1, 2, 3, DateTimeKind.Utc),
            new DateTimeOffset(2026, 12, 13, 1, 2, 3, TimeSpan.FromHours(10)), Guid.NewGuid()];
        var epoch = Guid.NewGuid();
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "cell",
            values.Select((value, i) => new SqlWriteChange(new(SqlWriteEntity.Position, i + 1, "note"),
                SqlWriteValue.From(value), SqlWriteValue.From(i % 2 == 0 ? value : "changed"))), protocolEpoch: epoch);
        var receipt = Actual(intent);
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write(1);
        writer.Write(receipt.OperationId.ToByteArray());
        writer.Write(receipt.ClientSessionId.ToByteArray());
        writer.Write(Convert.FromHexString(receipt.RequestFingerprint));
        writer.Write(receipt.Changes.Count);
        foreach (var change in receipt.Changes)
        {
            SqlWriteBinaryCodec.Target(writer, change.Target);
            SqlWriteBinaryCodec.Scalar(writer, change.Before);
            SqlWriteBinaryCodec.Scalar(writer, change.After);
        }
        Assert.Equal(buffer.ToArray(), SqlWriteReceiptCodec.Encode(receipt));
        buffer.SetLength(0);
        buffer.Position = 0;
        var targets = receipt.Changes.Where(c => !c.Before.Equals(c.After)).Select(c => c.Target).ToArray();
        writer.Write(1);
        writer.Write(receipt.OperationId.ToByteArray());
        writer.Write(receipt.ClientSessionId.ToByteArray());
        writer.Write(epoch.ToByteArray());
        writer.Write(Convert.FromHexString(receipt.RequestFingerprint));
        writer.Write(targets.Length);
        foreach (var target in targets) SqlWriteBinaryCodec.Target(writer, target);
        var payload = SqlWriteNotificationCodec.Encode(receipt, epoch);
        Assert.Equal(buffer.ToArray(), payload);
        var digest = SqlWriteNotificationCodec.Digest(receipt, epoch, out var encodedBytes);
        Assert.Equal(payload.Length, encodedBytes);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(payload), digest);
        Assert.Equal(targets, SqlWriteNotificationCodec.Decode(payload, receipt.OperationId,
            receipt.ClientSessionId, epoch, receipt.RequestFingerprint, 1).Targets.ToArray());
    }

    [Fact]
    public void PayloadSizeChecksRejectOverflowBeforeAllocation()
    {
        Assert.Equal(SqlWriteBinaryCodec.MaxPayloadBytes,
            SqlWriteBinaryCodec.AddPayloadSize(SqlWriteBinaryCodec.MaxPayloadBytes - 1, 1));
        Assert.Throws<InvalidOperationException>(() =>
            SqlWriteBinaryCodec.AddPayloadSize(SqlWriteBinaryCodec.MaxPayloadBytes, 1));
        Assert.Throws<InvalidOperationException>(() => SqlWriteBinaryCodec.AddPayloadSize(72, int.MaxValue));
        Assert.Throws<ArgumentException>(() => SqlWriteBinaryCodec.TextSize(new string('x', 1_000_001)));
    }


    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeWitnessComparesLongTextExactlyIncludingFinalChunkAndNull(bool bufferedSqlText)
    {
        var text = new string('Ж', SqlNativeValueWitness.TextChunkChars * 3) + "😀 ";
        using var reader = new ChunkedTextReader(bufferedSqlText, text, text[..^1] + "X", "", null, text + new string('x', 8192));
        var witness = new SqlNativeValueWitness(bufferedSqlText);
        Assert.True(reader.Read());
        Assert.True(witness.Matches(reader, 0, SqlWriteValue.From(text)));
        Assert.False(witness.Matches(reader, 0, SqlWriteValue.From(text.TrimEnd())));
        Assert.True(reader.Read());
        Assert.False(witness.Matches(reader, 0, SqlWriteValue.From(text)));
        Assert.True(reader.Read());
        Assert.True(witness.Matches(reader, 0, SqlWriteValue.From("")));
        Assert.False(witness.Matches(reader, 0, SqlWriteValue.From(null)));
        Assert.True(reader.Read());
        Assert.True(witness.Matches(reader, 0, SqlWriteValue.From(null)));
        Assert.False(witness.Matches(reader, 0, SqlWriteValue.From("")));
        Assert.True(reader.Read());
        Assert.False(witness.Matches(reader, 0, SqlWriteValue.From(text)));
    }

    [Theory]
    [InlineData("SqlNoteWriteSql.cs", "command", "!estimateScalarOnly", 1, 1)]
    [InlineData("SqlPurchasePriceWriteSql.cs", "cmd", "true", 1, 2)]
    public void NativeWitnessBufferedCallsitesUseDefaultReader(string file, string command, string optIn, int count, int readers)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db", file));
        Assert.Equal(count, source.Split($"new SqlNativeValueWitness(bufferedSqlText: {optIn})").Length - 1);
        Assert.Equal(readers, source.Split(".ExecuteReader(").Length - 1);
        Assert.Equal(readers, source.Split($"{command}.ExecuteReader()").Length - 1);
        if (file == "SqlPurchasePriceWriteSql.cs")
            Assert.Contains("new SqlNativeValueWitness(bufferedSqlText: exactPreimageFormula)", source);
        Assert.DoesNotContain("SequentialAccess", source, StringComparison.Ordinal);
    }

    [Fact]
    public void SequentialNativeWitnessUsesExactCodeUnitsShortChunksAndEof()
    {
        // The provider model returns at most 67 code units per call, splitting
        // the valid surrogate pair here. A lone surrogate and NUL are data.
        var text = new string('Ж', 67 * 50 + 66) + "\ud83d\ude00\0\ud800 ";
        var cases = new (string? Actual, string? Expected, bool Matches)[]
        {
            (text, text, true),
            (text + "\0", text, false),
            (text[..^1], text, false),
            (text[..^2] + "\udc00 ", text, false),
            ("\ud800", "\ud800", true),
            ("\0", "", false),
            ("", "", true),
            ("", null, false),
            (null, "", false),
            (null, null, true)
        };
        using var reader = new ChunkedTextReader(false, cases.Select(c => c.Actual).ToArray()) { ForwardOnly = true };
        var witness = new SqlNativeValueWitness(sequentialSqlText: true);
        foreach (var (_, expected, matches) in cases)
        {
            Assert.True(reader.Read());
            Assert.Equal(matches, witness.Matches(reader, 0, SqlWriteValue.From(expected)));
        }
        Assert.False(reader.Read());
    }

    [Fact]
    public void OnlyTheOwnedProcurementNoteReceiptUsesAForwardNativeTextReader()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var source = File.ReadAllText(Path.Combine(db, "SqlProcurementFieldSql.cs"));
        Assert.Equal((System.Data.SqlDbType.NVarChar, -1, "nvarchar(max)"),
            SqlProcurementFieldPolicy.Storage(SqlProcurementField.Note));
        Assert.Contains("(\"procurement\",\"note\",-1,false)", File.ReadAllText(Path.Combine(db, "SqlWriteSchemaReview.cs")));
        var split = source.IndexOf("internal static void RequireOrderReadback", StringComparison.Ordinal);
        Assert.True(split >= 0);
        var apply = source[..split];
        var order = source[split..];
        Assert.Contains("originals[0].Identity.Schema32Fixture && field == SqlProcurementField.Note", apply);
        Assert.Contains("ExecuteReader(streamNote ? CommandBehavior.SequentialAccess : CommandBehavior.Default)", apply);
        Assert.Contains("new SqlNativeValueWitness(bufferedSqlText: !streamNote, sequentialSqlText: streamNote)", apply);
        Assert.Contains("SELECT a.id,a.b,p.[", apply);
        var before = apply.IndexOf("!witness.Matches(reader, 1, change.Expected)", StringComparison.Ordinal);
        var after = apply.IndexOf("!witness.Matches(reader, 2, change.Desired)", StringComparison.Ordinal);
        Assert.True(before >= 0 && after > before);
        Assert.Contains("if (reader.NextResult()) throw", apply[after..]);
        Assert.Contains("return new SqlWriteReceipt(intent, Actual())", apply);
        Assert.Contains("cmd.ExecuteReader()", order);
        Assert.Contains("new SqlNativeValueWitness(bufferedSqlText: true)", order);
        Assert.DoesNotContain("SequentialAccess", order);
    }

    [Fact]
    public void NativeWitnessDoesNotCoerceNumericOrDateEvidence()
    {
        using var table = new System.Data.DataTable();
        table.Columns.Add("number", typeof(double));
        table.Columns.Add("id", typeof(long));
        table.Columns.Add("date", typeof(DateTime)).DateTimeMode = System.Data.DataSetDateTime.Unspecified;
        var date = new DateTime(2026, 12, 15);
        table.Rows.Add(2.00000000001d, 42L, date);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        var witness = new SqlNativeValueWitness();
        Assert.True(witness.Matches(reader, 0, SqlWriteValue.From(2.00000000001d)));
        Assert.False(witness.Matches(reader, 0, SqlWriteValue.From(2d)));
        Assert.True(witness.Matches(reader, 1, SqlWriteValue.From(42L)));
        Assert.False(witness.Matches(reader, 1, SqlWriteValue.From(42)));
        Assert.True(witness.Matches(reader, 2, SqlWriteValue.From(date)));
        Assert.False(witness.Matches(reader, 2, SqlWriteValue.From(DateTime.SpecifyKind(date, DateTimeKind.Utc))));
        // The native path and ordinary frozen-value equality share the exact
        // scalar semantics, without constructing a wrapper per readback field.
        var negativeZero = BitConverter.Int64BitsToDouble(long.MinValue);
        var negativeSingleZero = BitConverter.Int32BitsToSingle(int.MinValue);
        var offsetDate = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.FromHours(2));
        foreach (var (expected, actual, matches) in new (object? Expected, object? Actual, bool Matches)[]
        {
            (null, null, true), (null, "", false), ("", null, false),
            (42L, 42, false), (42L, 42L, true),
            (negativeZero, 0d, false), (negativeZero, negativeZero, true),
            (negativeSingleZero, 0f, false), (negativeSingleZero, negativeSingleZero, true),
            (date, DateTime.SpecifyKind(date, DateTimeKind.Utc), false),
            (offsetDate, offsetDate.ToUniversalTime(), false),
            (offsetDate, offsetDate, true), (7.2500m, 7.25m, true),
            ("a ", "a", false), ("\uD800", "\uDC00", false)
        })
        {
            var frozen = SqlWriteValue.From(expected);
            Assert.Equal(matches, frozen.MatchesNative(actual));
            Assert.Equal(matches, frozen.Equals(SqlWriteValue.From(actual)));
        }
        Assert.False(SqlWriteValue.From(0d).MatchesNative(double.NaN));
        Assert.False(SqlWriteValue.From(0f).MatchesNative(float.PositiveInfinity));
        Assert.False(SqlWriteValue.From(null).Equals(null));
    }

    // DataTableReader.GetChars expects char[], not a string column. Model
    // the forward reader contract explicitly without adding a database.
    private sealed class ChunkedTextReader(bool bufferedSqlText, params string?[] values) : System.Data.Common.DbDataReader
    {
        private int row = -1;
        private long nextOffset;
        internal bool ForwardOnly { get; init; }
        public override bool Read()
        {
            nextOffset = 0;
            return ++row < values.Length;
        }
        public override bool IsDBNull(int ordinal) => values[row] is null;
        public override Type GetFieldType(int ordinal) => typeof(string);
        public override long GetChars(int ordinal, long offset, char[]? buffer, int start, int count)
        {
            Assert.False(bufferedSqlText, "Buffered SQL text must not call GetChars (the provider copies the entire value).");
            var value = values[row] ?? throw new InvalidOperationException();
            if (ForwardOnly)
            {
                Assert.NotNull(buffer);
                Assert.Equal(nextOffset, offset);
            }
            if (buffer is null) return value.Length;
            Assert.InRange(count, 1, SqlNativeValueWitness.TextChunkChars);
            // Readers may return fewer characters than requested.
            var length = Math.Min(67, Math.Min(count, value.Length - (int)offset));
            value.AsSpan((int)offset, length).CopyTo(buffer.AsSpan(start));
            nextOffset = offset + length;
            return length;
        }
        public override int FieldCount => 1;
        public override int Depth => 0;
        public override bool HasRows => values.Length > 0;
        public override bool IsClosed => false;
        public override int RecordsAffected => -1;
        public override bool NextResult() => false;
        public override string GetName(int ordinal) => "text";
        public override int GetOrdinal(string name) => name == "text" ? 0 : throw new IndexOutOfRangeException();
        public override string GetDataTypeName(int ordinal) => "nvarchar";
        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));
        public override object GetValue(int ordinal) => throw new NotSupportedException();
        public override int GetValues(object[] target) => throw new NotSupportedException();
        public override string GetString(int ordinal)
        {
            Assert.True(bufferedSqlText, "The default path must not request full text.");
            return values[row] ?? throw new InvalidOperationException();
        }
        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long offset, byte[]? buffer, int start, int count) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override int GetInt32(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override System.Collections.IEnumerator GetEnumerator() => throw new NotSupportedException();
    }

}
