using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class SqlWriteIntentTests
{
    private static readonly Guid Session = Guid.NewGuid();
    private static SqlWriteTarget Target(long id = 1, string field = "note") => new(SqlWriteEntity.Position, id, field);
    private static SqlWriteChange Change(long id = 1, string field = "note") => new(Target(id, field), SqlWriteValue.From("old"), SqlWriteValue.From("new"));

    [Fact]
    public void IntentFreezesOriginalsAndDoesNotFollowLaterInputOrReadback()
    {
        var submitted = new List<SqlWriteChange> { Change() };
        var dependencies = new List<SqlWriteExpectation> { new(Target(2), SqlWriteValue.From("peer-original")) };
        var intent = new SqlWriteIntent(Guid.NewGuid(), Session, "Cell", submitted, dependencies);
        submitted[0] = new(Target(), SqlWriteValue.From("fresh-server-value"), SqlWriteValue.From("replacement"));
        dependencies.Clear();
        Assert.Equal("old", intent.Changes[0].Expected.Value);
        Assert.Equal("new", intent.Changes[0].Desired.Value);
        Assert.Equal("peer-original", intent.Expectations.Single(x => x.Target.Id == 2).Expected.Value);
        Assert.Throws<NotSupportedException>(() => ((IList<SqlWriteChange>)intent.Changes).Clear());
    }

    [Theory]
    [InlineData("note] WHERE 1=1--")]
    [InlineData("")]
    [InlineData(" note")]
    [InlineData("имя")]
    public void AddressRejectsSqlFragmentsAndUnrecognizedIdentifiers(string field) =>
        Assert.Throws<ArgumentException>(() => Target(field: field));

    [Fact]
    public void SameCellHasOneCanonicalAddressAndDuplicateChangesAreRejected()
    {
        Assert.Equal(Target(field: "Note"), Target(field: "note"));
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Session, "cell", [Change(), Change(field: "NOTE")]));
    }

    [Fact]
    public void ConflictingDependencyCannotReplaceSubmittedOriginal()
    {
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Session, "cell", [Change()],
            [new(Target(), SqlWriteValue.From("fresh-server-value"))]));
        var intent = new SqlWriteIntent(Guid.NewGuid(), Session, "cell", [Change()], [new(Target(), SqlWriteValue.From("old"))]);
        Assert.Single(intent.Expectations);
    }

    [Fact]
    public void EmptyIdentityTargetsAndInvalidEntityFailBeforeAnySql()
    {
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.Empty, Session, "cell", [Change()]));
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Guid.Empty, "cell", [Change()]));
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Session, "cell", []));
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Session, "cell", [Change()], atomicGroupId: Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => Target(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqlWriteTarget((SqlWriteEntity)999, 1, "note"));
    }

    [Fact]
    public void DifferentFieldsAndRowsRemainDistinctAndInputOrderIsDeterministic()
    {
        var changes = new[] { Change(2), Change(1, "price"), Change(1) };
        var first = new SqlWriteIntent(Guid.NewGuid(), Session, "cells", changes);
        var second = new SqlWriteIntent(Guid.NewGuid(), Session, "cells", changes.Reverse());
        Assert.Equal(first.Changes, second.Changes);
        Assert.Equal(3, first.Expectations.Count);
    }

    [Fact]
    public void UnsupportedMutableValuesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => SqlWriteValue.From(new Dictionary<string, object?>()));
        Assert.Throws<ArgumentException>(() => SqlWriteValue.From(new byte[] { 1, 2 }));
        Assert.Throws<ArgumentException>(() => SqlWriteValue.From(System.Text.Json.Nodes.JsonNode.Parse("{}")));
        Assert.Throws<ArgumentException>(() => SqlWriteValue.From(DBNull.Value));
    }

    [Fact]
    public void ScalarsPreserveClrTypeNullTextSignedZeroAndDateMetadata()
    {
        Assert.NotEqual(SqlWriteValue.From(1), SqlWriteValue.From(1L));
        Assert.NotEqual(SqlWriteValue.From(1m), SqlWriteValue.From(1d));
        Assert.NotEqual(SqlWriteValue.From(null), SqlWriteValue.From(""));
        Assert.NotEqual(SqlWriteValue.From("a"), SqlWriteValue.From("a "));
        Assert.NotEqual(SqlWriteValue.From(0d), SqlWriteValue.From(-0d));
        Assert.NotEqual(SqlWriteValue.From(0f), SqlWriteValue.From(-0f));
        var ticks = new DateTime(2026, 12, 13).Ticks;
        Assert.NotEqual(SqlWriteValue.From(new DateTime(ticks, DateTimeKind.Utc)), SqlWriteValue.From(new DateTime(ticks, DateTimeKind.Unspecified)));
        var offset = new DateTimeOffset(2026, 12, 13, 0, 0, 0, TimeSpan.Zero);
        Assert.NotEqual(SqlWriteValue.From(offset), SqlWriteValue.From(offset.ToOffset(TimeSpan.FromHours(1))));
        Assert.Equal(SqlWriteValue.From(1.0m), SqlWriteValue.From(1.00m));
        Assert.Equal(SqlWriteValue.From(1.0m).GetHashCode(), SqlWriteValue.From(1.00m).GetHashCode());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NonFiniteValuesCannotBecomeComparisonEvidence(double value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SqlWriteValue.From(value));

    [Fact]
    public void RepeatedDependencyEnumerationIsBoundedEvenWhenUniqueTargetCountIsOne()
    {
        var count = 0;
        var dependency = new SqlWriteExpectation(Target(), SqlWriteValue.From("old"));
        IEnumerable<SqlWriteExpectation> Repeated()
        {
            for (var i = 0; i < SqlWriteBinaryCodec.MaxItems + 2; i++)
            {
                count++;
                yield return dependency;
            }
        }
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Session, "cell",
            [Change()], Repeated()));
        Assert.Equal(SqlWriteBinaryCodec.MaxItems + 1, count);
    }

    [Fact]
    public void OversizedChangeSequenceStopsAtFirstExcessBeforeReadingTail()
    {
        var large = SqlWriteValue.From(new string('Ж', SqlWriteBinaryCodec.MaxTextLength));
        var seen = 0;
        IEnumerable<SqlWriteChange> Changes()
        {
            for (var id = 1; id <= 3; id++)
            {
                seen++;
                yield return new(Target(id), large, large);
            }
            throw new InvalidOperationException("The oversized tail must not be read.");
        }
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Session, "cell", Changes()));
        Assert.Equal(3, seen);
    }

    [Fact]
    public void OversizedUniqueDependenciesStopBeforeReadingTail()
    {
        var large = SqlWriteValue.From(new string('Ж', SqlWriteBinaryCodec.MaxTextLength));
        var seen = 0;
        IEnumerable<SqlWriteExpectation> Dependencies()
        {
            for (var id = 2; id <= 10; id++)
            {
                seen++;
                yield return new(Target(id), large);
            }
            throw new InvalidOperationException("The oversized tail must not be read.");
        }
        Assert.Throws<ArgumentException>(() => new SqlWriteIntent(Guid.NewGuid(), Session, "cell",
            [Change()], Dependencies()));
        Assert.Equal(9, seen);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ExactWireBudgetPreservesCanonicalDuplicatesAndOptionalIdentities(bool epoch, bool group)
    {
        var operation = Guid.NewGuid();
        Guid? protocolEpoch = epoch ? Guid.NewGuid() : null;
        Guid? atomicGroup = group ? Guid.NewGuid() : null;
        var large = SqlWriteValue.From(new string('Ж', SqlWriteBinaryCodec.MaxTextLength));
        var dependencies = Enumerable.Range(2, 8).Select(id => new SqlWriteExpectation(Target(id), large)).ToList();
        dependencies.Add(new(Target(10), SqlWriteValue.From("")));
        SqlWriteIntent Build() => new(operation, Session, "cell", [Change()], dependencies, atomicGroup, protocolEpoch);
        var baseline = Build();
        var units = (SqlWriteBinaryCodec.MaxPayloadBytes - baseline.EncodedPayloadBytes) / 2;
        dependencies[^1] = new(Target(10), SqlWriteValue.From(new string('x', units)));
        var full = Build();
        Assert.InRange(full.EncodedPayloadBytes, SqlWriteBinaryCodec.MaxPayloadBytes - 1, SqlWriteBinaryCodec.MaxPayloadBytes);
        dependencies.Add(dependencies[0]);
        Assert.Equal(full.RequestFingerprint, Build().RequestFingerprint);
        dependencies[8] = new(Target(10), SqlWriteValue.From(new string('x', units + 1)));
        Assert.Throws<ArgumentException>(() => Build());
    }
}
