using GmcSmeta.Core.Domain;

namespace GmcSmeta.Core.Tests;

public sealed class AttachmentSelectionStampTests
{
    [Fact]
    public void SameOwnedSelectionAndDisplayedOriginalKeepActionValid()
    {
        var stamp = new AttachmentSelectionStamp(1, new object(), new object(), "");
        Assert.True(stamp.Matches(stamp));
    }

    [Fact]
    public void ReturningToSameIdsDoesNotReviveDelayedDialogOrMenu()
    {
        var stamp = new AttachmentSelectionStamp(1, new object(), new object(), "");
        Assert.False(stamp.Matches(stamp with { Generation = 3 }));
        Assert.False(stamp.Matches(stamp with { Rows = new object() }));
        Assert.False(stamp.Matches(stamp with { OwnedSnapshot = new object() }));
    }

    [Fact]
    public void LegacyRevisionChangeInvalidatesOtherwiseUnchangedSelection()
    {
        var stamp = new AttachmentSelectionStamp(1, new object(), null, "rev1");
        Assert.False(stamp.Matches(stamp with { Revision = "rev2" }));
    }
}
