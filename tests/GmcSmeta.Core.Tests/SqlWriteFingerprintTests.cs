using System.Globalization;
using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteFingerprintTests
{
    [Fact]
    public void SharedTailEvidenceMatchesBothExistingNativeDigestShapesExactly()
    {
        const string domain="linked-initial-net-local-headers-v2";
        void Selected(BinaryWriter writer)
        {
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(7L));
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(null));
            SqlNativeValueWitness.WriteTextEvidence(writer,new StringReader("выбранная КС"));
        }
        var sharedReads=0;
        void Owners(BinaryWriter writer)
        {
            sharedReads++;
            SqlWriteBinaryCodec.Scalar(writer,SqlWriteValue.From(BitConverter.Int64BitsToDouble(long.MinValue)));
            SqlNativeValueWitness.WriteTextEvidence(writer,new StringReader(new string('Ф',5001)));
            writer.Write(3);
        }
        var result=SqlWriteFingerprint.ComputeEvidenceWithSharedTail(domain,Selected,Owners);
        Assert.Equal(1,sharedReads);
        Assert.Equal(SqlWriteFingerprint.ComputeEvidence(writer=>{
            SqlWriteBinaryCodec.Text(writer,domain);Selected(writer);Owners(writer);}),result.Full);
        Assert.Equal(SqlWriteFingerprint.ComputeEvidence(writer=>{
            SqlWriteBinaryCodec.Text(writer,domain);Owners(writer);}),result.Shared);
        Assert.NotEqual(result.Full,result.Shared);
    }

    [Fact]
    public void NativeTextWitnessStreamsBeyondScalarLimitAndPreservesUtf16AndNull()
    {
        byte[] Encode(TextReader? text)
        {
            using var memory=new MemoryStream();
            using var writer=new BinaryWriter(memory);
            SqlNativeValueWitness.WriteTextEvidence(writer,text,CancellationToken.None);
            writer.Flush();
            return memory.ToArray();
        }
        var value=new string('Ж',SqlWriteBinaryCodec.MaxTextLength+1)+"\ud800\0 ";
        var actual=Encode(new StringReader(value));
        Assert.True(actual.Length<100);
        Assert.Equal(actual,Encode(new ShortTextReads(value)));
        Assert.NotEqual(actual,Encode(new StringReader(value[..^1]+"!")));
        Assert.NotEqual(Encode(null),Encode(new StringReader("")));
        Assert.NotEqual(Encode(new StringReader("\ud800")),Encode(new StringReader("\ufffd")));
    }

    private sealed class ShortTextReads(string value) : StringReader(value)
    {
        public override int Read(char[] buffer,int index,int count)=>base.Read(buffer,index,Math.Min(17,count));
    }

    private static readonly Guid Operation = Guid.NewGuid();
    private static readonly Guid Session = Guid.NewGuid();
    private static SqlWriteTarget Target(long id = 1, string field = "note") => new(SqlWriteEntity.Position, id, field);
    private static SqlWriteIntent Intent(object? expected = null, object? desired = null, Guid? session = null, Guid? group = null) =>
        new(Operation, session ?? Session, "cell", [new(Target(), SqlWriteValue.From(expected), SqlWriteValue.From(desired))], atomicGroupId: group);

    [Fact]
    public void VersionedFingerprintsMatchIndependentBinaryProtocolVectors()
    {
        var intent = new SqlWriteIntent(Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Guid.Parse("00000000-0000-0000-0000-000000000002"), "cell",
            [new(Target(), SqlWriteValue.From("old"), SqlWriteValue.From("new"))]);
        Assert.Equal("E9DBB0F30DBC2E6D68096A0A1A1B00BE812DE24653565D31CB4EAFAA08AF1518", intent.RequestFingerprint);
        Assert.Equal(135, intent.EncodedPayloadBytes);

        // Independent little-endian v2 vector: epoch, atomic group and a
        // second dependency are included; do not derive expected bytes from the codec under test.
        var admitted = new SqlWriteIntent(intent.OperationId, intent.ClientSessionId, "cell",
            intent.Changes, [new(Target(2), SqlWriteValue.From("dependency"))],
            atomicGroupId: Guid.Parse("00000000-0000-0000-0000-000000000004"),
            protocolEpoch: Guid.Parse("00000000-0000-0000-0000-000000000003"));
        Assert.Equal("0484A5BD1D4D95407857018A96D0AA388A99D225F104DE8DBFFF02FEEBC19B28", admitted.RequestFingerprint);
        Assert.Equal(216, admitted.EncodedPayloadBytes);
    }

    [Fact]
    public void SameSubmittedCommandHasStableFingerprintAcrossCultureAndSourceOrder()
    {
        var changes = new[] { new SqlWriteChange(Target(2), SqlWriteValue.From(1.25m), SqlWriteValue.From(2.5d)),
            new SqlWriteChange(Target(), SqlWriteValue.From("до"), SqlWriteValue.From("после")) };
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            var first = new SqlWriteIntent(Operation, Session, "Cell", changes);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var second = new SqlWriteIntent(Operation, Session, "cell", changes.Reverse());
            Assert.Equal(first.RequestFingerprint, second.RequestFingerprint);
            Assert.Equal(64, first.RequestFingerprint.Length);
        }
        finally { CultureInfo.CurrentCulture = originalCulture; }
    }

    [Fact]
    public void ChangedOriginalDesiredTypeOwnerOrGroupCannotReuseSameRequestIdentity()
    {
        var original = Intent("old", "new");
        Assert.NotEqual(original.RequestFingerprint, Intent("current", "new").RequestFingerprint);
        Assert.NotEqual(original.RequestFingerprint, Intent("old", "different").RequestFingerprint);
        Assert.NotEqual(original.RequestFingerprint, Intent("old", "new", Guid.NewGuid()).RequestFingerprint);
        Assert.NotEqual(original.RequestFingerprint, Intent("old", "new", group: Guid.NewGuid()).RequestFingerprint);
        Assert.NotEqual(Intent(1, 2).RequestFingerprint, Intent(1L, 2L).RequestFingerprint);
    }

    [Fact]
    public void ExactTextNullAndSignedZeroAreNotCollapsed()
    {
        Assert.NotEqual(Intent("a", "b").RequestFingerprint, Intent("a ", "b").RequestFingerprint);
        Assert.NotEqual(Intent(null, "").RequestFingerprint, Intent("", "").RequestFingerprint);
        Assert.NotEqual(Intent(0d, 1d).RequestFingerprint, Intent(-0d, 1d).RequestFingerprint);
        Assert.NotEqual(Intent("\uD800", "x").RequestFingerprint, Intent("\uD801", "x").RequestFingerprint);
    }

    [Fact]
    public void SharedJsonEvidencePreservesExistingDomainAndSupplierFingerprints()
    {
        static string Previous<T>(T value) => Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value)));

        // Keep the declared collection type and default serializer options.
        IReadOnlyList<SqlServerCostOperations.SupplierCost>[] cases =
        [
            Array.Empty<SqlServerCostOperations.SupplierCost>(),
            new SqlServerCostOperations.SupplierCost[]
            {
                new("Поставщик \"А\"\r\n ", 12.3400m, 4, 1, false),
                new("", 0m, 1, 0, true)
            },
            Enumerable.Range(0, 2500).Select(i =>
                new SqlServerCostOperations.SupplierCost("Поставщик " + i, i / 100m, i, 0, false)).ToList()
        ];
        foreach (var costs in cases)
        {
            var expected = Previous(costs);
            Assert.Equal(expected, SqlWriteFingerprint.ComputeJsonEvidence(costs));
            Assert.Equal(expected, SqlActSignatureCommand.Digest(costs));
            Assert.Equal(expected, SqlServerCostOperations.SupplierCostsFingerprint(costs));
        }
        var evidence = new { Native = (string?)null, Empty = "", Text = "а\r\n\uD800", Amount = 0.000100m };
        Assert.Equal(Previous(evidence), SqlActSignatureCommand.Digest(evidence));
        Assert.NotEqual(Previous(new[] { "a", "b" }), SqlWriteFingerprint.ComputeJsonEvidence(new[] { "b", "a" }));
    }

    [Fact]
    public void EquivalentDecimalScaleHasEquivalentFingerprint()
    {
        Assert.Equal(Intent(1.0m, 2.00m).RequestFingerprint, Intent(1.00m, 2.0m).RequestFingerprint);
        Assert.Equal(Intent(0m, 0m).RequestFingerprint, Intent(new decimal(0, 0, 0, true, 2), 0.00m).RequestFingerprint);
    }

    [Fact]
    public void OversizedScalarCannotEnterSqlCommandPreparation()
    {
        Assert.Throws<ArgumentException>(() => Intent(new string('x', SqlWriteBinaryCodec.MaxTextLength + 1), "after"));
    }

    [Fact]
    public void ExecutionEpochIsImmutableAndBoundIntoVersionTwoFingerprint()
    {
        var changes = new[] { new SqlWriteChange(Target(), SqlWriteValue.From("old"), SqlWriteValue.From("new")) };
        var epoch = Guid.NewGuid();
        var first = new SqlWriteIntent(Operation, Session, "cell", changes, protocolEpoch: epoch);
        var repeated = new SqlWriteIntent(Operation, Session, "cell", changes, protocolEpoch: epoch);
        var changed = new SqlWriteIntent(Operation, Session, "cell", changes, protocolEpoch: Guid.NewGuid());
        Assert.Equal(epoch, first.ProtocolEpoch);
        Assert.Equal(first.RequestFingerprint, repeated.RequestFingerprint);
        Assert.NotEqual(first.RequestFingerprint, changed.RequestFingerprint);
        Assert.NotEqual(first.RequestFingerprint, Intent("old", "new").RequestFingerprint);
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Operation, Session, "cell", changes, protocolEpoch: Guid.Empty));
    }

    [Fact]
    public void DependencyAndTargetIdentityArePartOfFingerprint()
    {
        var change = new SqlWriteChange(Target(), SqlWriteValue.From("old"), SqlWriteValue.From("new"));
        var first = new SqlWriteIntent(Operation, Session, "cell", [change], [new(Target(2), SqlWriteValue.From("dependency"))]);
        var changed = new SqlWriteIntent(Operation, Session, "cell", [change], [new(Target(2), SqlWriteValue.From("changed"))]);
        var otherTarget = new SqlWriteIntent(Operation, Session, "cell", [new(Target(3), change.Expected, change.Desired)]);
        Assert.NotEqual(first.RequestFingerprint, changed.RequestFingerprint);
        Assert.NotEqual(Intent("old", "new").RequestFingerprint, otherTarget.RequestFingerprint);
    }
}
