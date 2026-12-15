using GmcSmeta.Core.Db;

namespace GmcSmeta.Core.Tests;

public sealed class AttachmentFileRecoveryTests
{
    [Theory]
    [InlineData(SqlWriteExecutionState.Rejected,false,"BeforeCommitRejected")]
    [InlineData(SqlWriteExecutionState.Rejected,true,"Pending")]
    [InlineData(SqlWriteExecutionState.ConfirmedFenced,false,"FencedKeepCopies")]
    [InlineData(SqlWriteExecutionState.ConfirmedFenced,true,"FencedKeepCopies")]
    [InlineData(SqlWriteExecutionState.Unconfirmed,false,"Pending")]
    [InlineData(SqlWriteExecutionState.Unconfirmed,true,"Pending")]
    [InlineData(SqlWriteExecutionState.ConfirmedApplied,true,"Pending")]
    public void OnlyDirectDispatchRejectionCanPermitCleanup(SqlWriteExecutionState state,bool queriedJournal,string expected)
        => Assert.Equal(expected,AttachmentFileRecovery.Disposition(new SqlWriteExecutionResult(state),queriedJournal).ToString());

    [Fact]
    public void ContradictoryOrMissingEvidenceNeverPermitsCleanupOrReleasingPendingOwner()
    {
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), "file_probe",
            [new(new(SqlWriteEntity.Position, 1, "note"), SqlWriteValue.From("old"), SqlWriteValue.From("new"))]);
        var receipt = new SqlWriteReceipt(intent, intent.Changes.Select(c =>
            new SqlWriteAppliedChange(c.Target, c.Expected, c.Desired)));
        foreach (var result in new SqlWriteExecutionResult?[]
        {
            null,
            new(SqlWriteExecutionState.Rejected, receipt),
            new(SqlWriteExecutionState.Rejected, alreadyRecorded: true),
            new(SqlWriteExecutionState.ConfirmedFenced, errorType: "contradiction"),
            new(SqlWriteExecutionState.ConfirmedFenced, receipt),
            new(SqlWriteExecutionState.ConfirmedApplied, receipt)
        })
        {
            Assert.Equal(AttachmentFileRecovery.Result.Pending, AttachmentFileRecovery.Disposition(result, false));
            Assert.Equal(AttachmentFileRecovery.Result.Pending, AttachmentFileRecovery.Disposition(result, true));
        }
    }

    private sealed class Guard(Action close) : IDisposable
    {
        public void Dispose() => close();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CleanupContinuesAfterGuardFailureAndRespectsRetention(bool retain)
    {
        var order = new List<string>();
        var original = new IOException("original failure");
        var closeFailure = new IOException("close failure");
        var deleteFailure = new IOException("delete failure");
        var guards = new (string Path, IDisposable Guard)[]
        {
            ("owned-a", new Guard(() => { order.Add("close-a"); throw closeFailure; })),
            ("owned-b", new Guard(() => order.Add("close-b")))
        };
        var result = AttachmentFileRecovery.FinishCopies(guards, ["owned-a", "owned-b"], retain, original,
            path =>
            {
                order.Add("delete-" + path);
                if (path == "owned-a") throw deleteFailure;
            });
        Assert.Equal(retain ? new[] { "close-a", "close-b" } :
            new[] { "close-a", "close-b", "delete-owned-a", "delete-owned-b" }, order);
        var combined = Assert.IsType<IOException>(result);
        var aggregate = Assert.IsType<AggregateException>(combined.InnerException);
        Assert.Same(original, aggregate.InnerExceptions[0]);
        Assert.Same(closeFailure, aggregate.InnerExceptions[1].InnerException);
        Assert.Equal(retain ? 2 : 3, aggregate.InnerExceptions.Count);
        if (!retain) Assert.Same(deleteFailure, aggregate.InnerExceptions[2].InnerException);
        Assert.Contains("owned-a", combined.Message);
        if (retain) Assert.Contains("owned-a\nowned-b", combined.Message);
    }

    [Fact]
    public void SuccessfulCleanupReturnsOriginalFailureAndDoesNotDeleteUnownedCandidates()
    {
        var original = new IOException("uncertain destination path");
        var deleted = new List<string>();
        var result = AttachmentFileRecovery.FinishCopies([], ["owned-temp"], false, original, deleted.Add);
        Assert.Same(original, result);
        Assert.Equal(new[] { "owned-temp" }, deleted);
        Assert.Null(AttachmentFileRecovery.FinishCopies([], ["confirmed"], true, null,
            _ => throw new InvalidOperationException("confirmed copy must not be deleted")));
    }
}
