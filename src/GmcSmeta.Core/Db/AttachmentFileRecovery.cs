namespace GmcSmeta.Core.Db;

/// <summary>File cleanup is authorized only by a direct, definitive dispatch rejection.</summary>
internal static class AttachmentFileRecovery
{
    internal enum Result { BeforeCommitRejected, FencedKeepCopies, Pending }

    internal static Result Disposition(SqlWriteExecutionState state, bool queriedJournal) => state switch
    {
        SqlWriteExecutionState.ConfirmedFenced => Result.FencedKeepCopies,
        SqlWriteExecutionState.Rejected when !queriedJournal => Result.BeforeCommitRejected,
        _ => Result.Pending
    };
}
