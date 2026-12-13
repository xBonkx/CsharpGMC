using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One round trip for ordered locks, prior evidence and conditional writer admission.</summary>
internal static class SqlWritePreparation
{
    internal static SqlWriteJournalResult Read(SqlConnection connection, SqlTransaction transaction,
        SqlWriteScopePlan plan, SqlWriteIntent intent, bool admitMissing)
    {
        using var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        SqlWriteScopeLocks.AppendAcquisition(command, plan);
        SqlWriteReceiptStore.AppendLookup(command, intent);
        if (admitMissing)
        {
            // The operation lock remains held throughout the batch. Existing terminal evidence is
            // readable even if this adapter was subsequently disabled or its epoch retired.
            command.CommandText += "IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_operations WHERE operation_id=@operation) BEGIN ";
            SqlWriteProtocolAdmission.AppendEnter(command, intent);
            command.CommandText += " END; ";
        }
        command.CommandText += "SELECT 1 AS preparation_completed;";
        using var reader = command.ExecuteReader();
        SqlWriteScopeLocks.ReadAcquisition(reader);
        if (!reader.NextResult()) throw new InvalidDataException("Missing operation journal result.");
        var prior = SqlWriteReceiptStore.ReadLookup(reader, intent);
        // Consume through a final result: receiving the journal row alone does not establish that
        // the trailing admission succeeded. NextResult also propagates late SQL errors.
        if (!reader.NextResult() || !reader.Read() || reader.GetInt32(0) != 1 || reader.Read() || reader.NextResult())
            throw new InvalidDataException("SQL write preparation did not complete.");
        return prior;
    }
}
