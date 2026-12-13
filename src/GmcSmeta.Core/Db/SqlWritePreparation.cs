using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One round trip for ordered locks, prior evidence and conditional writer admission.</summary>
internal static class SqlWritePreparation
{
    internal static SqlWriteJournalResult Read(SqlConnection connection, SqlTransaction transaction,
        SqlWriteScopePlan plan, SqlWriteIntent intent, bool admitMissing, IReadOnlyList<string>? requiredKinds = null, string? schema32FixtureNonce = null)
    {
        using var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        SqlWriteScopeLocks.AppendAcquisition(command, plan);
        SqlWriteReceiptStore.AppendLookup(command, intent);
        // @@ROWCOUNT is from the immediately preceding journal SELECT (unique operation PK).
        // No intervening statement may reset it. Existing terminal evidence remains readable
        // after adapter disable/epoch change; missing evidence must pass the appropriate guard.
        command.CommandText += "IF @@ROWCOUNT=0 BEGIN ";
        if (admitMissing) SqlWriteProtocolAdmission.AppendEnter(command, intent, requiredKinds, schema32FixtureNonce);
        else
        {
            SqlWriteProtocolAdmission.AppendRequireEpoch(command, intent);
            if (schema32FixtureNonce is not null) SqlWriteProtocolAdmission.AppendRequireFixture32Schema(command);
        }
        command.CommandText += " END; ";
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
