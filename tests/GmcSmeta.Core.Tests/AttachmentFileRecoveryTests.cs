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
        => Assert.Equal(expected,AttachmentFileRecovery.Disposition(state,queriedJournal).ToString());
}
