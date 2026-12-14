using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AttachmentReadbackOwnerTests
{
    private static readonly Guid Epoch = Guid.NewGuid();
    private static readonly AttachmentReadbackOwner Original = new(101, 202, new(Epoch, 100, 90, 2));

    [Fact]
    public void SameOwnerCanShowContinuationOrFreshHistoryWithoutCertifyingOldReceipt()
    {
        Assert.Equal(AttachmentReadbackOwner.Relation.SameHistory, Original.Classify(101, 202, new(Epoch, 101, 90, 2)));
        Assert.Equal(AttachmentReadbackOwner.Relation.DifferentHistory, Original.Classify(101, 202, new(Epoch, 99, 90, 2)));
        Assert.Equal(AttachmentReadbackOwner.Relation.DifferentHistory, Original.Classify(101, 202, new(Guid.NewGuid(), 101, 90, 2)));
    }

    [Fact]
    public void NewJournalCannotRebindOriginalWindowToOtherObjectOrContract()
    {
        Assert.Equal(AttachmentReadbackOwner.Relation.OtherOwner, Original.Classify(101, 203, new(Guid.NewGuid(), 101, 90, 2)));
        Assert.Equal(AttachmentReadbackOwner.Relation.OtherOwner, Original.Classify(102, 202, new(Epoch, 101, 90, 2)));
    }

    [Fact]
    public void PartialFeedCannotRetireConfirmedReadback()
    {
        var partial = new SqlWriteFeedCursor(Epoch, 100, 90, 2, 102, 101, Guid.NewGuid());
        Assert.Throws<SqlWriteDependencyException>(() => Original.Classify(101, 202, partial));
    }
}
