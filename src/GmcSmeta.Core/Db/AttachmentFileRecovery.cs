namespace GmcSmeta.Core.Db;

/// <summary>File cleanup is authorized only by a direct, definitive dispatch rejection.</summary>
internal static class AttachmentFileRecovery
{
    internal enum Result { BeforeCommitRejected, FencedKeepCopies, Pending }

    // A state flag alone is insufficient to release a pending file owner
    // or delete a copy. Use the same evidence contract as the shared FIFO.
    internal static Result Disposition(SqlWriteExecutionResult? result, bool queriedJournal)
    {
        if (result is not { HasConsistentEvidence: true }) return Result.Pending;
        return result.State switch
        {
            SqlWriteExecutionState.ConfirmedFenced => Result.FencedKeepCopies,
            SqlWriteExecutionState.Rejected when !queriedJournal => Result.BeforeCommitRejected,
            _ => Result.Pending
        };
    }

    // A close failure must neither hide the original error nor prevent other
    // handles from closing. Only paths proved owned by this attempt are deleted.
    internal static Exception? FinishCopies(
        IEnumerable<(string Path, IDisposable Guard)> guards,
        IReadOnlyList<string> ownedPaths, bool retainCopies,
        Exception? failure, Action<string> delete)
    {
        var errors = new List<Exception>();
        foreach (var (path, guard) in guards)
        {
            try { guard.Dispose(); }
            catch (Exception error)
            {
                errors.Add(new IOException("Не удалось освободить файл: " + path, error));
            }
        }
        if (!retainCopies)
        {
            foreach (var path in ownedPaths)
            {
                try { delete(path); }
                catch (Exception error)
                {
                    errors.Add(new IOException("Не удалось удалить незарегистрированную копию: " + path, error));
                }
            }
        }
        if (errors.Count == 0) return failure;
        if (failure is not null) errors.Insert(0, failure);
        var summary = retainCopies
            ? "Копии не удалялись; проверьте состояние регистрации и файлов:\n" + string.Join("\n", ownedPaths)
            : "Добавление отменено, но очистка копий не завершена:";
        return new IOException(summary + "\n" + string.Join("\n", errors.Select(error => error.Message)),
            new AggregateException(errors));
    }
}
