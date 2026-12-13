using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Single-note compatibility entry point over the same bounded atomic write implementation.</summary>
public sealed class SqlNoteWriteAdapter : ISqlWriteAdapter
{
    public const string CommandKind = "position_note";
    private readonly SqlNoteWriteBatchAdapter implementation;
    public string Kind => CommandKind;

    public SqlNoteWriteAdapter(SqlNoteWriteBaseline original)
    {
        ArgumentNullException.ThrowIfNull(original);
        implementation = new([original], CommandKind);
    }

    public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => implementation.PrepareScope(intent);
    public void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) =>
        implementation.Validate(connection, transaction, intent);
    public SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent) =>
        implementation.Apply(connection, transaction, intent);
}
