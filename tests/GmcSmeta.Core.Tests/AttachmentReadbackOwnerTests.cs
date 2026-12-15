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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MetadataReceiptNeedsNativePostImageAndOriginalHistory(bool recovered)
    {
        const string nonce = "abcdef0123456789abcdef0123456789";
        const string cs = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";
        var row = new SqlServerAttachments.Entry(11, "a.pdf", "a.pdf", 5, "", DateTime.MinValue,
            "", "signed_contract", false) { Nulls = SqlServerAttachments.NullMetadata.IsPrimary | SqlServerAttachments.NullMetadata.Note };
        var primary = row with { Id = 12, IsPrimary = true, Nulls = SqlServerAttachments.NullMetadata.None };
        var basis = new SqlServerAttachments.ScopedSnapshot(101, 202, "", false, [row, primary], new(Epoch, 100, 90, 2));
        SqlWriteExecutionResult Confirm(SqlWriteIntent intent)
        {
            var change = intent.Changes.Single();
            return new(SqlWriteExecutionState.ConfirmedApplied,
                new(intent, [new(change.Target, change.Expected, change.Desired)]), alreadyRecorded: recovered);
        }

        var role = SqlAttachmentMetadataCommand.CreateRole(cs, nonce, basis, row.Id, true, false, Guid.NewGuid(), Guid.NewGuid());
        var roleResult = Confirm(role.Intent);
        Assert.True(role.MatchesReadback(basis, roleResult));
        Assert.False(role.MatchesReadback(basis with { Entries = [row with { Nulls = SqlServerAttachments.NullMetadata.IsPrimary }, primary] }, roleResult));
        Assert.False(role.MatchesReadback(basis with { Entries = [row with { Nulls = SqlServerAttachments.NullMetadata.Note }, primary] }, roleResult));
        Assert.False(role.MatchesReadback(basis with { Archived = true }, roleResult));
        Assert.False(role.MatchesReadback(basis with { Cursor = new(Guid.NewGuid(), 100, 90, 2) }, roleResult));
        Assert.Throws<SqlWriteDependencyException>(() => role.MatchesReadback(basis with { ObjectId = 303 }, roleResult));

        var delete = SqlAttachmentMetadataCommand.CreateDelete(cs, nonce, basis, [row.Id], Guid.NewGuid(), Guid.NewGuid());
        var deleteResult = Confirm(delete.Intent);
        var scopedAbsence = basis with { Entries = [primary] };
        Assert.False(delete.MatchesReadback(scopedAbsence, deleteResult));
        Assert.False(delete.MatchesReadback(scopedAbsence with { AbsentDeleteOperation = role.Intent.OperationId }, deleteResult));
        Assert.True(delete.MatchesReadback(scopedAbsence with { AbsentDeleteOperation = delete.Intent.OperationId }, deleteResult));
    }
}
