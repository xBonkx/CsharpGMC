using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// A writer may compare against the client's document image instead of reading the whole document
/// under the writer lock only while the locked revision is the one that image was fenced with.
/// </summary>
public sealed class KnownDocumentImageTests
{
    private static CellWriteBaseline Image(long contract = 1, double purchase = 50) => new(new UndoSnapshot((int)contract, new()
    {
        ["contract"] = [new() { ["id"] = contract, ["locked"] = false }],
        ["positions"] = [new() { ["id"] = 11L, ["qty"] = 2d, ["price"] = 100d, ["purchase_price"] = purchase, ["formulas"] = "{}" }],
    }, sqlReadback: true), "same");

    [Fact]
    public void ImageFencedAtTheLockedRevisionIsCurrent()
    {
        var image = Image();
        Assert.Same(image, SqlServerDatabase.FreshImage(image, "rev-7", 1, "rev-7"));
    }

    [Theory]
    [InlineData("rev-6", "rev-7")]   // a colleague committed after the image was read
    [InlineData("rev-8", "rev-7")]   // the image belongs to a state that never was at this revision
    [InlineData("", "rev-7")]
    [InlineData(null, "rev-7")]
    [InlineData("rev-7", "")]
    [InlineData("rev-7", null)]
    public void AnythingButTheSameRevisionIsNotCurrent(string? imageRevision, string? lockedRevision) =>
        Assert.Null(SqlServerDatabase.FreshImage(Image(), imageRevision, 1, lockedRevision));

    [Fact]
    public void OtherDocumentOrMissingImageIsNotCurrent()
    {
        Assert.Null(SqlServerDatabase.FreshImage(Image(contract: 2), "rev-7", 1, "rev-7"));
        Assert.Null(SqlServerDatabase.FreshImage(null, "rev-7", 1, "rev-7"));
        // Revisions are compared as exact text.
        Assert.Null(SqlServerDatabase.FreshImage(Image(), "REV-7", 1, "rev-7"));
    }

    [Fact]
    public void ReconstructedOrAdvancedComparisonImageIsNotAServerImage()
    {
        // A queue comparison image can intentionally preserve original values.
        // Even a matching revision must not certify that image as current SQL state.
        var image = new CellWriteBaseline(new UndoSnapshot(1, new()), "same");
        Assert.Null(SqlServerDatabase.FreshImage(image, "rev-7", 1, "rev-7"));
    }
}
