using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class ClipboardMenuAvailabilityTests
{
    [Theory]
    [InlineData(0, 0, true, true, true, 0, ClipboardMenuKind.Unavailable)]
    [InlineData(1, 2, true, false, false, 0, ClipboardMenuKind.Unavailable)]
    [InlineData(1, 1, false, true, true, 1, ClipboardMenuKind.Unavailable)]
    [InlineData(1, 1, true, false, true, 1, ClipboardMenuKind.ExternalHint)]
    [InlineData(1, 1, true, true, true, 1, ClipboardMenuKind.InternalHint)]
    [InlineData(2, 2, true, true, true, 1, ClipboardMenuKind.UnknownText)]
    [InlineData(2, 2, true, true, false, 2, ClipboardMenuKind.UnknownText)]
    public void MetadataOnlyClassifiesStableFormats(int before, int after, bool text,
        bool marker, bool local, int copied, ClipboardMenuKind expected) =>
        Assert.Equal(expected, ClipboardMenuAvailability.FromMetadata((uint)before, (uint)after, text,
            marker, local, (uint)copied).Kind);

    [Fact]
    public void AMenuHintCannotAuthorizeChangedClipboardOrWrongOwnership()
    {
        var local = new ClipboardMenuAvailability(20, ClipboardMenuKind.InternalHint);
        Assert.True(local.MatchesSequence(20));
        Assert.False(local.MatchesSequence(21));
        Assert.False(local.AcceptsActual(false, true));
        Assert.False(local.AcceptsActual(true, false));
        Assert.True(local.AcceptsActual(true, true));
        var external = new ClipboardMenuAvailability(20, ClipboardMenuKind.ExternalHint);
        Assert.False(external.AcceptsActual(true, true));
        Assert.True(external.AcceptsActual(false, true));
        var unknown = new ClipboardMenuAvailability(20, ClipboardMenuKind.UnknownText);
        Assert.True(unknown.AcceptsActual(true, true));
        Assert.True(unknown.AcceptsActual(false, true));
        Assert.False(unknown.AcceptsActual(false, false));
    }
}
