using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>
/// Prepared exact inverse of one confirmed own note operation. The same factory reverses an acknowledged
/// inverse for Redo. Caller retains FIFO, history cursor and generation ownership; no fresh SQL baseline is read.
/// </summary>
public sealed class SqlNoteWriteHistoryCommand : ISqlWriteAdapter
{
    public const string CommandKind = "position_notes_history";
    private readonly SqlNoteWriteBatchAdapter implementation;
    public string Kind => CommandKind;
    public SqlWriteIntent Intent { get; }
    public IReadOnlyList<SqlNoteWriteBaseline> Originals { get; }

    private SqlNoteWriteHistoryCommand(IReadOnlyList<SqlNoteWriteBaseline> originals, SqlWriteIntent intent)
    {
        Originals = originals;
        Intent = intent;
        implementation = new(originals, CommandKind, exactHistory: true);
        implementation.PrepareScope(intent); // Fail before dispatch if the inverse lost any original dependency.
    }

    public static SqlNoteWriteHistoryCommand CreateInverse(Guid ownerSession,
        IEnumerable<SqlNoteWriteBaseline> sourceOriginals, SqlWriteIntent source, SqlWriteExecutionResult result, Guid operationId)
        => CreateInverse(ownerSession, sourceOriginals, source, result, operationId, allowUnchanged: false);

    internal static SqlNoteWriteHistoryCommand CreateInverse(Guid ownerSession,
        IEnumerable<SqlNoteWriteBaseline> sourceOriginals, SqlWriteIntent source, SqlWriteExecutionResult result, Guid operationId, bool allowUnchanged)
    {
        var step = SqlWriteUndoStep.FromConfirmed(ownerSession, source, result, allowUnchanged);
        if (source.Kind is not (SqlNoteWriteAdapter.CommandKind or SqlNoteWriteBatchAdapter.CommandKind or CommandKind))
            throw new ArgumentException("A supported confirmed note operation is required.", nameof(source));
        var sourceAdapter = new SqlNoteWriteBatchAdapter(sourceOriginals, source.Kind, exactHistory: source.Kind == CommandKind);
        var ownAfter = sourceAdapter.AdvanceConfirmed(source, result);
        return new(ownAfter, step.CreateInverse(operationId, CommandKind));
    }

    public IReadOnlyList<SqlNoteWriteBaseline> AdvanceConfirmed(SqlWriteExecutionResult result) =>
        implementation.AdvanceConfirmed(Intent, result);

    private void RequirePrepared(SqlWriteIntent intent)
    {
        if (intent.RequestFingerprint != Intent.RequestFingerprint)
            throw new ArgumentException("Only this exact prepared history command may be dispatched.", nameof(intent));
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent)
    {
        RequirePrepared(intent);
        return implementation.PrepareScope(intent);
    }
    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequirePrepared(intent);
        implementation.Validate(connection, transaction, intent);
    }
    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent)
    {
        RequirePrepared(intent);
        return implementation.Apply(connection, transaction, intent);
    }
}
