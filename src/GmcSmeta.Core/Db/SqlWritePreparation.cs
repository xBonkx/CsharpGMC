using System.Data;
using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>One round trip for ordered locks, prior evidence and conditional writer admission.</summary>
internal static class SqlWritePreparation
{
    internal static SqlWriteJournalResult Read(SqlConnection connection, SqlTransaction transaction,
        SqlWriteScopePlan plan, SqlWriteIntent intent, bool admitMissing, IReadOnlyList<string>? requiredKinds = null,
        string? schema32FixtureNonce = null, Action? noMatchingTerminalObserved = null, SqlKpCopyCommand? kpCopy = null,SqlMixedCellWriteCommand? stagedSummary=null)
    {
        using var command = new SqlCommand { Connection = connection, Transaction = transaction, CommandTimeout = 30 };
        // The canonical first two locks are the exact operation and shared
        // protocol barrier. Terminal evidence must not wait on business rows.
        const int prefixCount = SqlWriteScopeLocks.ReservedExecutorRequests;
        if (plan.Requests.Count < prefixCount ||
            plan.Requests[0] != new SqlWriteScopeRequest(SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive) ||
            plan.Requests[1] != new SqlWriteScopeRequest(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared) ||
            (!admitMissing && plan.Requests.Count != prefixCount))
            throw new ArgumentException("Exact operation/protocol prefix required.", nameof(plan));
        var hasDomain = plan.Requests.Count > prefixCount;
        if (kpCopy is not null && (!admitMissing || transaction.IsolationLevel != IsolationLevel.Serializable ||
            !kpCopy.OwnsIntent(intent) || kpCopy.FixtureNonce != schema32FixtureNonce))
            throw new InvalidOperationException("The exact KP copy preparation is required.");
        SqlWriteScopeLocks.AppendAcquisition(command, plan, prefixCount: prefixCount, kpCopy: kpCopy);
        SqlWriteReceiptStore.AppendLookup(command, intent, kpCopy);
        // @@ROWCOUNT is from the immediately preceding journal SELECT (unique operation PK).
        // No intervening statement may reset it. Existing terminal evidence remains readable
        // after adapter disable/epoch change; missing evidence must pass the appropriate guard.
        command.CommandText += "IF @@ROWCOUNT=0 BEGIN ";
        if (hasDomain) SqlWriteScopeLocks.AppendRemainingAcquisition(command, plan, prefixCount);
        if (stagedSummary is not null && (!admitMissing || !stagedSummary.OwnsStagedSummaryAdmission(intent,schema32FixtureNonce,requiredKinds)))
            throw new InvalidOperationException("Exact staged Summary workbook preparation required.");
        if (admitMissing) SqlWriteProtocolAdmission.AppendEnter(command, intent, requiredKinds, schema32FixtureNonce,stagedSummary);
        else
        {
            SqlWriteProtocolAdmission.AppendRequireEpoch(command, intent);
            if (schema32FixtureNonce is not null)
            {
                SqlWriteProtocolAdmission.AppendRequireFixture32Schema(command);
                SqlRuntimeAdmission.AppendWriteAdmission(command);
                if (SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(intent.Kind))
                    SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(command, intent.Kind);
                else if (intent.Kind is SqlAgreementCompanyCommand.FixtureKind or SqlServerRateTransfer.OwnedCommand.FixtureKind)
                    SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(command, intent.Kind);
                else if (intent.Kind == SqlOwnedAgreementSubjectCommand.AddressKind)
                    SqlWriteProtocolAdmission.AppendAddressRecoveryFence(command);
                else if (intent.Kind == SqlCatalogRenameCommand.FixtureKind)
                    SqlWriteProtocolAdmission.AppendCatalogRenameRecoveryFence(command);
                else if (intent.Kind is SqlCatalogUnusedMergeCommand.FixtureKind or SqlCatalogUnusedMergeCommand.HistoryKind or SqlCatalogLeafMergeCommand.FixtureKind or SqlCatalogDeleteCommand.FixtureKind)
                    SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(command,intent.Kind);
                else if (intent.Kind is SqlCompanyContactCommand.FixtureKind or SqlCompanyDeleteCommand.FixtureKind or SqlCompanyMetadataCommand.FixtureKind)
                    SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(command,intent.Kind);
            }
            else SqlWriteProtocolAdmission.AppendRequireSchema28RuntimePrincipal(command);
        }
        command.CommandText += " END; ";
        command.CommandText += "SELECT 1 AS preparation_completed;";
        if (schema32FixtureNonce is not null)
        {
            if (SqlRuntimeAdmission.Active)
            {
                SqlRuntimeAdmission.ValidateIdentityOwner(connection, transaction, schema32FixtureNonce);
                SqlRuntimeAdmission.PrependWriterIdentity(command, schema32FixtureNonce);
            }
            else SqlWriteClientAdmission.RequireOwnedFixture(connection, transaction, schema32FixtureNonce);
        }
        // The journal receipt can be a large LOB; consume all result sets in order.
        using var reader = command.ExecuteReader(CommandBehavior.SequentialAccess);
        SqlWriteScopeLocks.ReadAcquisition(reader, 0, prefixCount, plan.RequestLimit);
        if (!reader.NextResult()) throw new InvalidDataException("Missing operation journal result.");
        var prior = SqlWriteReceiptStore.ReadLookup(reader, intent, noMatchingTerminalObserved);
        if (hasDomain && prior.State == SqlWriteJournalState.NotRecorded)
        {
            if (!reader.NextResult()) throw new InvalidDataException("Missing domain lock result.");
            SqlWriteScopeLocks.ReadAcquisition(reader, prefixCount, plan.Requests.Count - prefixCount, plan.RequestLimit);
        }
        // Consume through a final result: receiving the journal row alone does not establish that
        // the trailing admission succeeded. NextResult also propagates late SQL errors.
        ReadCompletion(reader);
        return prior;
    }

    internal static void ReadCompletion(DbDataReader reader)
    {
        if (!reader.NextResult() || reader.FieldCount != 1 ||
            reader.GetName(0) != "preparation_completed" || reader.GetFieldType(0) != typeof(int) ||
            !reader.Read() || reader.IsDBNull(0) || reader.GetInt32(0) != 1 || reader.Read() || reader.NextResult())
            throw new InvalidDataException("SQL write preparation did not complete.");
    }
}
