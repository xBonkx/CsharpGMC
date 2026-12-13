using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteResourceTests
{
    [Fact]
    public void InputBudgetStopsEnumerationAtFirstExcessItem()
    {
        var read = 0;
        IEnumerable<SqlWriteChange> Infinite()
        {
            while (true)
            {
                if (++read > SqlWriteBinaryCodec.MaxItems + 1) throw new InvalidOperationException("Enumeration escaped budget.");
                yield return new(new(SqlWriteEntity.Position, read, "note"), SqlWriteValue.From(null), SqlWriteValue.From("x"));
            }
        }
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note", Infinite()));
        Assert.Equal(SqlWriteBinaryCodec.MaxItems + 1, read);
    }

    [Fact]
    public void CombinedPayloadBudgetIsEnforcedEvenWhenEveryScalarFits()
    {
        var big = SqlWriteValue.From(new string('x', SqlWriteBinaryCodec.MaxTextLength));
        var changes = Enumerable.Range(1, 6).Select(i => new SqlWriteChange(
            new(SqlWriteEntity.Position, i, "note"), big, big));
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "note", changes));
    }

    [Fact]
    public void ChunkedTextPreservesExactLegacyBytesIncludingSurrogatesAndRejectsTruncation()
    {
        var text = new string('a', 255) + "\uD800\uDFFF" + new string('б', 257) + "\uD800";
        using var reference = new MemoryStream();
        using var expected = new BinaryWriter(reference);
        expected.Write(text.Length);
        foreach (var c in text) expected.Write((ushort)c);
        using var actual = new MemoryStream();
        using var writer = new BinaryWriter(actual);
        SqlWriteBinaryCodec.Text(writer, text);
        Assert.Equal(reference.ToArray(), actual.ToArray());
        actual.Position = 0;
        using var reader = new BinaryReader(actual);
        Assert.Equal(text, SqlWriteBinaryCodec.Text(reader));
        using var truncated = new BinaryReader(new MemoryStream(actual.ToArray()[..^1]));
        Assert.Throws<EndOfStreamException>(() => SqlWriteBinaryCodec.Text(truncated));
        using var longField = new BinaryReader(new MemoryStream(actual.ToArray()));
        Assert.Throws<InvalidDataException>(() => SqlWriteBinaryCodec.Text(longField, 64));
    }

    [Fact]
    public void SortedScopeMergeMatchesIndependentOverlapOracle()
    {
        var rng = new Random(6101);
        SqlWriteScopePlan Plan() => new(Enumerable.Range(0, 120).Select(_ => new SqlWriteScopeRequest(
            new(SqlWriteEntity.Position, rng.Next(1, 1000), SqlWriteScopeRole.Field, rng.Next(2) == 0 ? "note" : "price"),
            rng.Next(2) == 0 ? SqlWriteLockMode.Shared : SqlWriteLockMode.Exclusive)));
        for (var i = 0; i < 50; i++)
        {
            var a = Plan();
            var b = Plan();
            var expected = a.Requests.Any(x => b.Requests.Any(y => x.Key == y.Key &&
                (x.Mode == SqlWriteLockMode.Exclusive || y.Mode == SqlWriteLockMode.Exclusive)));
            Assert.Equal(expected, a.ConflictsWith(b));
            Assert.Equal(expected, b.ConflictsWith(a));
        }
    }
}
