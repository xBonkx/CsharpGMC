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
        using var buildTiming=StartupTrace.LiveMeasure("s01_sql_prep_client_packet_build");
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
        using (StartupTrace.LiveMeasure("s01_sql_prep_client_bind_prefix"))
            SqlWriteScopeLocks.AppendAcquisition(command, plan, prefixCount: prefixCount, kpCopy: kpCopy);
        using (StartupTrace.LiveMeasure("s01_sql_prep_client_bind_journal"))
            SqlWriteReceiptStore.AppendLookup(command, intent, kpCopy);
        // @@ROWCOUNT is from the immediately preceding journal SELECT (unique operation PK).
        // No intervening statement may reset it. Existing terminal evidence remains readable
        // after adapter disable/epoch change; missing evidence must pass the appropriate guard.
        command.CommandText += "IF @@ROWCOUNT=0 BEGIN ";
        if (hasDomain)
            using (StartupTrace.LiveMeasure("s01_sql_prep_client_bind_domain"))
                SqlWriteScopeLocks.AppendRemainingAcquisition(command, plan, prefixCount);
        if (stagedSummary is not null && (!admitMissing || !stagedSummary.OwnsStagedSummaryAdmission(intent,schema32FixtureNonce,requiredKinds)))
            throw new InvalidOperationException("Exact staged Summary workbook preparation required.");
        using var admissionTiming=StartupTrace.LiveMeasure("s01_sql_prep_client_bind_admission");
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
                else if (intent.Kind is SqlAgreementCompanyCommand.FixtureKind or SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind or SqlServerRateTransfer.OwnedCommand.FixtureKind or SqlCarActiveCommand.PersonFixtureKind or
                    SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind or SqlPersonDeleteCommand.FixtureKind or SqlCarDeleteCommand.FixtureKind)
                    SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(command, intent.Kind);
                else if(intent.Kind==SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind)
                    SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(command,intent.Kind);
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
        admissionTiming?.Dispose();
        command.CommandText += " END; ";
        command.CommandText += "SELECT 1 AS preparation_completed;";
        buildTiming?.Dispose();
        if (schema32FixtureNonce is not null)
        {
            if (SqlRuntimeAdmission.Active)
            {
                using var identityTiming=StartupTrace.LiveMeasure("s01_sql_prep_client_bind_runtime_identity");
                SqlRuntimeAdmission.ValidateIdentityOwner(connection, transaction, schema32FixtureNonce);
                SqlRuntimeAdmission.PrependWriterIdentity(command, schema32FixtureNonce);
            }
            else
                using (StartupTrace.LiveMeasure("s01_sql_prep_fixture_identity_query"))
                    SqlWriteClientAdmission.RequireOwnedFixture(connection, transaction, schema32FixtureNonce);
        }
        // The server can execute ahead and buffer several results. These are
        // client-observed packet/read boundaries, NOT timings of individual
        // server locks or admission predicates. Keep the SQL bytes and order.
        SqlDataReader reader;
        using (StartupTrace.LiveMeasure("s01_sql_prep_client_execute_reader"))
            reader=command.ExecuteReader(CommandBehavior.SequentialAccess);
        using var ownedReader=reader;
        // The journal receipt can be a large LOB; consume all result sets in order.
        using (StartupTrace.LiveMeasure("s01_sql_prep_client_prefix_result"))
            SqlWriteScopeLocks.ReadAcquisition(reader, 0, prefixCount, plan.RequestLimit);
        using (StartupTrace.LiveMeasure("s01_sql_prep_client_journal_next_result"))
            if (!reader.NextResult()) throw new InvalidDataException("Missing operation journal result.");
        SqlWriteJournalResult prior;
        using (StartupTrace.LiveMeasure("s01_sql_prep_client_journal_read"))
            prior=SqlWriteReceiptStore.ReadLookup(reader, intent, noMatchingTerminalObserved);
        if (hasDomain && prior.State == SqlWriteJournalState.NotRecorded)
        {
            using (StartupTrace.LiveMeasure("s01_sql_prep_client_domain_next_result"))
                if (!reader.NextResult()) throw new InvalidDataException("Missing domain lock result.");
            using (StartupTrace.LiveMeasure("s01_sql_prep_client_domain_read"))
                SqlWriteScopeLocks.ReadAcquisition(reader, prefixCount, plan.Requests.Count - prefixCount, plan.RequestLimit);
        }
        // Consume through a final result: receiving the journal row alone does not establish that
        // the trailing admission succeeded. NextResult also propagates late SQL errors.
        using (StartupTrace.LiveMeasure("s01_sql_prep_client_completion_result"))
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
