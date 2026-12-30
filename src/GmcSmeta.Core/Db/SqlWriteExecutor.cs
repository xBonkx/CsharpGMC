using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Domain code must not commit, use another connection, or bypass its prepared exact scope.</summary>
public interface ISqlWriteAdapter
{
    string Kind { get; }
    SqlWriteScopePlan PrepareScope(SqlWriteIntent intent);
    void Validate(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent);
    SqlWriteReceipt Apply(SqlConnection connection, SqlTransaction transaction, SqlWriteIntent intent);
}

public enum SqlWriteExecutionState { ConfirmedApplied, ConfirmedFenced, Rejected, Unconfirmed }
public sealed record SqlWriteExecutionResult
{
    public SqlWriteExecutionState State { get; }
    public SqlWriteReceipt? Receipt { get; }
    public bool AlreadyRecorded { get; }
    public string? ErrorType { get; }
    public int? SqlErrorNumber { get; }
    public SqlWriteConflict? Conflict { get; }

    // Shared evidence contract: a success cannot simultaneously report a
    // conflict/failure, and only an applied outcome may carry a replay flag.
    // Malformed results require reconciliation, never publication or draining.
    internal bool HasConsistentEvidence => State switch
    {
        SqlWriteExecutionState.ConfirmedApplied => Receipt is not null && Conflict is null &&
            ErrorType is null && SqlErrorNumber is null,
        SqlWriteExecutionState.ConfirmedFenced => Receipt is null && !AlreadyRecorded && Conflict is null &&
            ErrorType is null && SqlErrorNumber is null,
        SqlWriteExecutionState.Rejected => Receipt is null && !AlreadyRecorded &&
            (Conflict is null || (SqlErrorNumber is null &&
                (ErrorType is null || ErrorType == nameof(SqlWriteConflictException)))),
        SqlWriteExecutionState.Unconfirmed => Receipt is null && !AlreadyRecorded && Conflict is null,
        _ => false
    };

    internal SqlWriteExecutionResult(SqlWriteExecutionState state, SqlWriteReceipt? receipt = null,
        bool alreadyRecorded = false, string? errorType = null, int? sqlErrorNumber = null, SqlWriteConflict? conflict = null)
    { State = state; Receipt = receipt; AlreadyRecorded = alreadyRecorded; ErrorType = errorType; SqlErrorNumber = sqlErrorNumber; Conflict = conflict; }
}

/// <summary>
/// One shared transaction lifecycle, not another queue. Call from the existing ordered SQL worker.
/// Existing application writers are not switched to this executor until their domain/migration admission is proven.
/// </summary>
public static class SqlWriteExecutor
{
    public static SqlWriteExecutionResult Execute(string connectionString, SqlWriteIntent intent, ISqlWriteAdapter adapter) =>
        ExecutePrepared(connectionString, Prepare(intent, adapter));

    // The existing FIFO owner can prepare once, inspect exact domain scopes, and dispatch
    // the same immutable intent. This is not a second queue or a permission grant.
    internal static SqlWritePreparedCommand Prepare(SqlWriteIntent intent, ISqlWriteAdapter adapter)
    {
        using var timing = StartupTrace.LiveMeasure("s01_sql_prepare_scope");
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(adapter);
        intent.RequireDurableTargets();
        if (intent.ProtocolEpoch is null) throw new ArgumentException("An epoch-bound intent is required.", nameof(intent));
        if (adapter.Kind != intent.Kind) throw new ArgumentException("Domain adapter does not match the submitted command.", nameof(adapter));
        var fixtureNonce = SqlWriteProtocolAdmission.RequireFixtureNonce(intent.Kind, adapter);
        if((intent.Kind is SqlServerLetters.DraftCommand.FixtureKind or SqlServerLetters.DraftCommand.FileAppendFixtureKind) &&
            (adapter is not SqlServerLetters.DraftCommand draft || !ReferenceEquals(draft.Intent,intent) || !intent.NativeLetterDraft ||
             draft.FixtureNonce!=fixtureNonce || draft.AppendsFile!=(intent.Kind==SqlServerLetters.DraftCommand.FileAppendFixtureKind) ||
             draft.AppendsFile && !SqlWriteIntent.HasExactLetterFileAppendShape(intent)))
            throw new InvalidOperationException("The exact registered letter draft command is required.");
        if(intent.Kind==SqlServerLetters.DraftCreateCommand.FixtureKind &&
            (adapter is not SqlServerLetters.DraftCreateCommand createDraft || !ReferenceEquals(createDraft.Intent,intent) ||
             fixtureNonce!=createDraft.FixtureNonce || !intent.NativeLetterDraft))
            throw new InvalidOperationException("The exact first letter draft command is required.");
        if(intent.Kind==SqlSupplierDirectoryCreateCommand.FixtureKind &&
            (adapter is not SqlSupplierDirectoryCreateCommand supplierDirectory || !ReferenceEquals(supplierDirectory.Intent,intent) ||
             fixtureNonce!=supplierDirectory.FixtureNonce))
            throw new InvalidOperationException("The exact supplier directory creation command is required.");
        if (intent.Kind==SqlPersonCreateCommand.FixtureKind &&
            (adapter is not SqlPersonCreateCommand personCreate || !ReferenceEquals(personCreate.Intent,intent) ||
             fixtureNonce!=personCreate.FixtureNonce || !SqlPersonCreateCommand.HasExactIntentShape(intent)))
            throw new InvalidOperationException("The exact employee creation command is required.");
        if (intent.Kind==SqlCarCreateCommand.FixtureKind &&
            (adapter is not SqlCarCreateCommand carCreate || !ReferenceEquals(carCreate.Intent,intent) ||
             fixtureNonce!=carCreate.FixtureNonce || !SqlCarCreateCommand.HasExactIntentShape(intent)))
            throw new InvalidOperationException("The exact car creation command is required.");
        if ((intent.Kind is SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind) &&
            (adapter is not SqlDirectoryReorderCommand reorder || reorder.Kind!=intent.Kind || !ReferenceEquals(reorder.Intent,intent) ||
             fixtureNonce!=reorder.FixtureNonce || !SqlDirectoryReorderCommand.HasExactIntentShape(intent)))
            throw new InvalidOperationException("The exact directory reorder command is required.");
        if ((intent.Kind is SqlPersonDeleteCommand.FixtureKind or SqlCarDeleteCommand.FixtureKind) &&
            !SqlDirectoryDeleteCommand.OwnsIntent(adapter,intent,fixtureNonce))
            throw new InvalidOperationException("The exact unreferenced directory deletion command is required.");
        if(SqlShipmentFixAdmission.IsKind(intent.Kind)&&!SqlShipmentFixAdmission.MatchesBinding(intent,adapter,fixtureNonce))
            throw new InvalidOperationException("The exact registered shipment Fix/Unfix command and nonce are required.");
        if(intent.Kind==SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind&&
            !SqlServerProcurement.OwnedFirstReceipt.MatchesObjectReturnBinding(intent,adapter,fixtureNonce))
            throw new InvalidOperationException("The exact registered object return command and nonce are required.");
        if(intent.Kind==SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind &&
            (adapter is not SqlServerShipments.OwnedShipmentDraftQuantity quantity || !ReferenceEquals(quantity.Intent,intent) ||
             fixtureNonce!=quantity.FixtureNonce || !SqlServerShipments.OwnedShipmentDraftQuantity.HasExactIntentShape(intent)))
            throw new InvalidOperationException("The exact existing draft line quantity command is required.");
        if (intent.Kind == SqlAccessListIssueCommand.FixtureKind &&
            (adapter is not SqlAccessListIssueCommand listIssue || !ReferenceEquals(listIssue.Intent,intent) || fixtureNonce != listIssue.FixtureNonce))
            throw new InvalidOperationException("List issue requires the exact published plan adapter.");
        if (intent.Kind == SqlKpCopyCommand.FixtureKind &&
            (adapter is not SqlKpCopyCommand copy || fixtureNonce != copy.FixtureNonce || !copy.OwnsIntent(intent)))
            throw new ArgumentException("KP copy requires the exact registered owned adapter.", nameof(adapter));
        if (intent.Kind == SqlServerRateTransfer.OwnedCommand.FixtureKind &&
            (adapter is not SqlServerRateTransfer.OwnedCommand rateTransfer || fixtureNonce is null ||
             !string.Equals(fixtureNonce, rateTransfer.FixtureNonce, StringComparison.Ordinal)))
            throw new InvalidOperationException("Перенос цены требует отдельно установленного допуска S-01.");
        if (intent.Kind == SqlAreaBySystemCommand.FixtureKind &&
            (adapter is not SqlAreaBySystemCommand area || fixtureNonce is null ||
             !string.Equals(fixtureNonce, area.FixtureNonce, StringComparison.Ordinal)))
            throw new ArgumentException("By-system area kind requires its exact admitted schema32 adapter.", nameof(adapter));
        if ((intent.Kind is SqlMixedCellWriteCommand.CommandKind or SqlMixedCellWriteCommand.HistoryKind) &&
            adapter is not SqlMixedCellWriteCommand)
            throw new ArgumentException("Mixed-cell kinds require the exact composite adapter.", nameof(adapter));
        if ((intent.Kind is SqlTotalsArticleCommand.CommandKind or SqlTotalsArticleCommand.HistoryKind or
            SqlTotalsArticleCommand.ClientKind or SqlTotalsArticleCommand.ClientHistoryKind) &&
            adapter is not SqlTotalsArticleCommand)
            throw new ArgumentException("Totals article kinds require the exact article adapter.", nameof(adapter));
        if ((intent.Kind is SqlSmrModeCommand.CommandKind or SqlSmrModeCommand.HistoryKind) &&
            adapter is not SqlSmrModeCommand)
            throw new ArgumentException("Safe SMR mode kinds require the exact mode adapter.", nameof(adapter));
        if ((intent.Kind is SqlSystemSmrTransferCommand.CommandKind or SqlSystemSmrTransferCommand.HistoryKind) &&
            adapter is not SqlSystemSmrTransferCommand)
            throw new ArgumentException("System SMR transfer kinds require the exact transfer adapter.", nameof(adapter));
        if ((intent.Kind is SqlSectionRenameCommand.CommandKind or SqlSectionRenameCommand.HistoryKind) &&
            adapter is not SqlSectionRenameCommand)
            throw new ArgumentException("Section rename kinds require the exact section adapter.", nameof(adapter));
        var domain = adapter.PrepareScope(intent);
        var estimateColorSelection = adapter is SqlSchema32NoteCommand { IsEstimateColorSelection: true } &&
            fixtureNonce is not null && intent.Changes.All(change => change.Target.Entity == SqlWriteEntity.Position &&
                change.Target.Field == "cost_color");
        var financialSelection = (adapter is SqlPurchasePriceKeyCommand { IsOwnedFinancialSelection: true } or SqlFinancialGraphCommand or SqlEstimateIdentityCommand or
            SqlProcurementFieldCommand { IsOwnedLargeMaterialSupplier: true } or SqlMixedCellWriteCommand {UsesStagedSummaryWorkbook:true}) && fixtureNonce is not null;
        SqlWriteScopeLocks.RequireDomainBudget(domain, estimateColorSelection, financialSelection);
        var plan = domain.WithExecutorPrefix(intent.OperationId);
        return new(intent, adapter, domain, plan, fixtureNonce);
    }

    internal static SqlWriteExecutionResult ExecutePrepared(string connectionString, SqlWritePreparedCommand prepared)
    {
        using var timing = StartupTrace.LiveMeasure("s01_sql_execute_prepared");
        ArgumentNullException.ThrowIfNull(prepared);
        var intent = prepared.Intent;
        var adapter = prepared.Adapter;
        if(intent.Kind is SqlServerLetters.DraftCommand.FixtureKind or SqlServerLetters.DraftCommand.FileAppendFixtureKind)
        {
            intent.RequireDurableTargets();
            if(adapter is not SqlServerLetters.DraftCommand draft || !ReferenceEquals(draft.Intent,intent) ||
                draft.FixtureNonce!=prepared.FixtureNonce || !intent.NativeLetterDraft ||
                draft.AppendsFile!=(intent.Kind==SqlServerLetters.DraftCommand.FileAppendFixtureKind) ||
                draft.AppendsFile && !SqlWriteIntent.HasExactLetterFileAppendShape(intent))
                throw new InvalidOperationException("The exact registered letter draft command is required.");
        }
        if(intent.Kind==SqlServerLetters.DraftCreateCommand.FixtureKind &&
            (adapter is not SqlServerLetters.DraftCreateCommand createDraft || !ReferenceEquals(createDraft.Intent,intent) ||
             createDraft.FixtureNonce!=prepared.FixtureNonce || !intent.NativeLetterDraft))
            throw new InvalidOperationException("The exact first letter draft command is required.");
        if (intent.Kind == SqlCarActiveCommand.PersonFixtureKind &&
            (adapter is not SqlCarActiveCommand { IsPerson:true } personActive ||
             !ReferenceEquals(personActive.Intent,intent) || personActive.FixtureNonce!=prepared.FixtureNonce))
            throw new InvalidOperationException("The exact registered employee active command is required.");
        if (intent.Kind==SqlPersonCreateCommand.FixtureKind &&
            (adapter is not SqlPersonCreateCommand personCreate || !ReferenceEquals(personCreate.Intent,intent) ||
             personCreate.FixtureNonce!=prepared.FixtureNonce || !SqlPersonCreateCommand.HasExactIntentShape(intent)))
            throw new InvalidOperationException("The exact employee creation command is required.");
        if (intent.Kind==SqlCarCreateCommand.FixtureKind &&
            (adapter is not SqlCarCreateCommand carCreate || !ReferenceEquals(carCreate.Intent,intent) ||
             carCreate.FixtureNonce!=prepared.FixtureNonce || !SqlCarCreateCommand.HasExactIntentShape(intent)))
            throw new InvalidOperationException("The exact car creation command is required.");
        if ((intent.Kind is SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind) &&
            (adapter is not SqlDirectoryReorderCommand reorder || reorder.Kind!=intent.Kind || !ReferenceEquals(reorder.Intent,intent) ||
             reorder.FixtureNonce!=prepared.FixtureNonce || !SqlDirectoryReorderCommand.HasExactIntentShape(intent)))
            throw new InvalidOperationException("The exact directory reorder command is required.");
        if ((intent.Kind is SqlPersonDeleteCommand.FixtureKind or SqlCarDeleteCommand.FixtureKind) &&
            !SqlDirectoryDeleteCommand.OwnsIntent(adapter,intent,prepared.FixtureNonce))
            throw new InvalidOperationException("The exact unreferenced directory deletion command is required.");
        if(SqlShipmentFixAdmission.IsKind(intent.Kind)&&!SqlShipmentFixAdmission.MatchesBinding(intent,adapter,prepared.FixtureNonce))
            throw new InvalidOperationException("The exact registered shipment Fix/Unfix command and nonce are required.");
        if(intent.Kind==SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind&&
            !SqlServerProcurement.OwnedFirstReceipt.MatchesObjectReturnBinding(intent,adapter,prepared.FixtureNonce))
            throw new InvalidOperationException("The exact registered object return command and nonce are required.");
        if(intent.Kind==SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind &&
            (adapter is not SqlServerShipments.OwnedShipmentDraftQuantity quantity || !ReferenceEquals(quantity.Intent,intent) ||
             quantity.FixtureNonce!=prepared.FixtureNonce || !SqlServerShipments.OwnedShipmentDraftQuantity.HasExactIntentShape(intent)))
            throw new InvalidOperationException("The exact existing draft line quantity command is required.");
        if (intent.Kind == SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind &&
            (adapter is not SqlServerShipments.OwnedShipmentRemoveRows shipmentRemoval ||
             !ReferenceEquals(shipmentRemoval.Intent,intent) || shipmentRemoval.FixtureNonce!=prepared.FixtureNonce))
            throw new InvalidOperationException("The exact registered draft removal command is required.");
        if (intent.Kind == SqlServerShipments.OwnedShipmentAddRows.FixtureKind &&
            (adapter is not SqlServerShipments.OwnedShipmentAddRows shipmentAddition ||
             !ReferenceEquals(shipmentAddition.Intent,intent) || shipmentAddition.FixtureNonce!=prepared.FixtureNonce))
            throw new InvalidOperationException("The exact registered draft addition command is required.");
        if (intent.Kind == SqlCatalogRenameCommand.FixtureKind &&
            (adapter is not SqlCatalogRenameCommand catalog || catalog.FixtureNonce != prepared.FixtureNonce ||
             catalog.Intent.RequestFingerprint != intent.RequestFingerprint))
            throw new InvalidOperationException("Переименование требует своей команды и допуска справочника.");
        if((intent.Kind is SqlCatalogUnusedMergeCommand.FixtureKind or SqlCatalogUnusedMergeCommand.HistoryKind) &&
            (adapter is not SqlCatalogUnusedMergeCommand catalogMerge || catalogMerge.Kind!=intent.Kind || catalogMerge.FixtureNonce!=prepared.FixtureNonce ||
             !ReferenceEquals(catalogMerge.Intent,intent)))
            throw new InvalidOperationException("Объединение требует своей точной команды справочника.");
        if(intent.Kind==SqlCatalogLeafMergeCommand.FixtureKind &&
            (adapter is not SqlCatalogLeafMergeCommand catalogLeaf || catalogLeaf.FixtureNonce!=prepared.FixtureNonce ||
             !ReferenceEquals(catalogLeaf.Intent,intent)))
            throw new InvalidOperationException("Объединение требует своей точной команды позиции.");
        if(intent.Kind==SqlCatalogDeleteCommand.FixtureKind &&
            (adapter is not SqlCatalogDeleteCommand catalogDelete || catalogDelete.FixtureNonce!=prepared.FixtureNonce ||
             !ReferenceEquals(catalogDelete.Intent,intent)))
            throw new InvalidOperationException("Удаление требует своей точной команды справочника.");
        if(intent.Kind==SqlCompanyContactCommand.FixtureKind &&
            (adapter is not SqlCompanyContactCommand contacts || contacts.FixtureNonce!=prepared.FixtureNonce ||
             !ReferenceEquals(contacts.Intent,intent)))
            throw new InvalidOperationException("Контакты требуют своей точной команды организации.");
        if(intent.Kind==SqlCompanyDeleteCommand.FixtureKind &&
            (adapter is not SqlCompanyDeleteCommand companyDelete || companyDelete.FixtureNonce!=prepared.FixtureNonce ||
             !ReferenceEquals(companyDelete.Intent,intent)))
            throw new InvalidOperationException("Удаление требует своей точной команды организации.");
        if(intent.Kind==SqlCompanyMetadataCommand.FixtureKind &&
            (adapter is not SqlCompanyMetadataCommand metadata || metadata.FixtureNonce!=prepared.FixtureNonce ||
             !ReferenceEquals(metadata.Intent,intent)))
            throw new InvalidOperationException("Реквизиты требуют своей точной команды организации.");
        if (adapter is SqlServerRateTransfer.OwnedCommand rateTransfer &&
            (!SqlWriteProtocolAdmission.IsFixture32Kind(rateTransfer.Kind) || prepared.FixtureNonce is null ||
             !string.Equals(prepared.FixtureNonce, rateTransfer.FixtureNonce, StringComparison.Ordinal)))
            throw new InvalidOperationException("Перенос цены требует отдельно установленного допуска S-01.");
        // Copy validates its exact intent, nonce and serialized lock plan in Run.
        if (intent.Kind != SqlKpCopyCommand.FixtureKind &&
            SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(intent.Kind) &&
            (adapter.Kind != intent.Kind || !string.Equals(
                SqlWriteProtocolAdmission.RequireFixtureNonce(intent.Kind, adapter), prepared.FixtureNonce, StringComparison.Ordinal)))
            throw new InvalidOperationException("The exact registered S-01 command and nonce are required.");
        return Run(connectionString, intent, prepared.ExecutionScope, (conn, tx, prior) =>
        {
            if (prior.State != SqlWriteJournalState.NotRecorded)
            {
                StartupTrace.LiveMark(prior.State == SqlWriteJournalState.Recorded
                    ? "s01_sql_prior_recorded" : "s01_sql_prior_fenced");
                if(prior.State==SqlWriteJournalState.Recorded && adapter is SqlMixedCellWriteCommand {UsesStagedSummaryWorkbook:true} recorded)
                    prior=SqlWriteJournalResult.Recorded(recorded.HydrateRecordedStagedSummary(conn,tx,prior.Receipt!));
                return (prior, prior.State == SqlWriteJournalState.Recorded);
            }
            using (StartupTrace.LiveMeasure("s01_sql_adapter_validate")) adapter.Validate(conn, tx, intent);
            // Many native adapters own their DML, journal and exact terminal
            // read in one route. Time that real route rather than guessing SQL steps.
            using var applyTiming = StartupTrace.LiveMeasure("s01_sql_adapter_apply_and_terminal");
            if(adapter is SqlMixedCellWriteCommand {UsesStagedSummaryWorkbook:true} workbook)
                return (SqlWriteJournalResult.Recorded(workbook.ApplyAndRecordStagedSummary(conn,tx,intent)),false);
            if (adapter is SqlEstimateIdentityCommand identity)
                return (SqlWriteJournalResult.Recorded(identity.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlFinancialGraphCommand financial)
                return (SqlWriteJournalResult.Recorded(financial.ApplyAndRecord(conn, tx, intent)), false);
            if(adapter is SqlTotalsArticleCommand {RequiresLegalTransportJournalProof:true} legalTransport)
                return (SqlWriteJournalResult.Recorded(legalTransport.ApplyAndRecordLegalTransport(conn,tx,intent)),false);
            if (adapter is SqlSectionCreateCommand creation)
                return (SqlWriteJournalResult.Recorded(creation.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlPositionToSectionCommand promote)
                return (SqlWriteJournalResult.Recorded(promote.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlRootPositionInsertCommand root)
                return (SqlWriteJournalResult.Recorded(root.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlProcurementFieldCommand { IsMaterialInvoiceFact: true } fact)
                return (SqlWriteJournalResult.Recorded(fact.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlProcurementFieldCommand { IsMaterialSupplier: true } materialSupplier)
                return (SqlWriteJournalResult.Recorded(materialSupplier.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlExcelCreateCommand excelCreate)
                return (SqlWriteJournalResult.Recorded(excelCreate.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlObjectCreateCommand objectCreate)
                return (SqlWriteJournalResult.Recorded(objectCreate.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlKpApplicationCommand kpApplication)
                return (SqlWriteJournalResult.Recorded(kpApplication.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlEmptyDopCreateCommand emptyDop)
                return (SqlWriteJournalResult.Recorded(emptyDop.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlSystemCopyCommand systemCopy)
                return (SqlWriteJournalResult.Recorded(systemCopy.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlKpCopyCommand kpCopy)
                return (SqlWriteJournalResult.Recorded(kpCopy.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlEmptyKpCreateCommand emptyKp)
                return (SqlWriteJournalResult.Recorded(emptyKp.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerRateTransfer.OwnedCommand customerRate)
                return (SqlWriteJournalResult.Recorded(customerRate.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlAreaBySystemCommand areaBySystem)
                return (SqlWriteJournalResult.Recorded(areaBySystem.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlExcelAppendCommand append)
                return (SqlWriteJournalResult.Recorded(append.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlActLifecycleCommand { IsCreation: true } actCreation)
                return (SqlWriteJournalResult.Recorded(actCreation.ApplyAndRecordCreation(conn, tx, intent)), false);
            if (adapter is SqlActLifecycleCommand { IsCreation: false } actDeletion)
                return (SqlWriteJournalResult.Recorded(actDeletion.ApplyAndRecordDeletion(conn, tx, intent)), false);
            if (adapter is SqlActSignatureCommand signature)
                return (SqlWriteJournalResult.Recorded(signature.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlContractLockCommand estimateSignature)
                return (SqlWriteJournalResult.Recorded(estimateSignature.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlKsGroupCommand ksGroup)
                return (SqlWriteJournalResult.Recorded(ksGroup.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlActPropertiesCommand properties)
                return (SqlWriteJournalResult.Recorded(properties.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlActAdjustmentCommand adjustment)
                return (SqlWriteJournalResult.Recorded(adjustment.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlContractDiscountCommand discount)
                return (SqlWriteJournalResult.Recorded(discount.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlObjectArchiveCommand objectArchive)
                return (SqlWriteJournalResult.Recorded(objectArchive.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlKpArchiveCommand kpArchive)
                return (SqlWriteJournalResult.Recorded(kpArchive.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlEmptyObjectTrashCommand emptyObjectTrash)
                return (SqlWriteJournalResult.Recorded(emptyObjectTrash.ApplyAndRecord(conn,tx,intent)),false);
            if (adapter is SqlServerWorkspace.SqlEmptyKpTrashCommand emptyKpTrash)
                return (SqlWriteJournalResult.Recorded(emptyKpTrash.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlKsSitePartCommand part)
                return (SqlWriteJournalResult.Recorded(part.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlContractHeaderCommand header)
                return (SqlWriteJournalResult.Recorded(header.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlActChargeCommand { RequiresTerminalGraph: true } charge)
                return (SqlWriteJournalResult.Recorded(charge.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlActQuantityCommand { RequiresTerminalGraph: true } quantity)
                return (SqlWriteJournalResult.Recorded(quantity.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlActExtraCommand { IsDeletion: true } extraDeletion)
                return (SqlWriteJournalResult.Recorded(extraDeletion.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlActExtraCommand { RequiresTerminalEditMove: true } extraEditMove)
                return (SqlWriteJournalResult.Recorded(extraEditMove.ApplyAndRecordEditMove(conn, tx, intent)), false);
            if (adapter is SqlActExtraCommand { RequiresTerminalClone: true } extraClone)
                return (SqlWriteJournalResult.Recorded(extraClone.ApplyAndRecordClone(conn, tx, intent)), false);
            if (adapter is SqlSmrModeCommand { RequiresTerminalProof: true } smrMode)
                return (SqlWriteJournalResult.Recorded(smrMode.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlObjectHeaderCommand { IsEmptyMode: true } emptyMode)
                return (SqlWriteJournalResult.Recorded(emptyMode.ApplyAndRecordEmptyMode(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlObjectHeaderCommand objectHeader)
                return (SqlWriteJournalResult.Recorded(objectHeader.ApplyAndRecordHeader(conn, tx, intent)), false);
            if (adapter is SqlSystemSmrTransferCommand { DirectSystemId: not null } directSystem)
                return (SqlWriteJournalResult.Recorded(directSystem.ApplyAndRecordDirect(conn, tx, intent)), false);
            if (adapter is SqlSystemSmrTransferCommand systemSmr)
                return (SqlWriteJournalResult.Recorded(systemSmr.ApplyAndRecordBulk(conn, tx, intent)), false);
            if (adapter is SqlPositionTransferCommand transfer)
                return (SqlWriteJournalResult.Recorded(transfer.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlPurchasePriceKeyCommand { RequiresOwnedClipboardPriceJournalProof: true } or
                SqlPurchasePriceKeyCommand { RequiresOwnedMaterialsJournalProof: true } or
                SqlPurchasePriceKeyCommand { RequiresOwnedEstimatePriceLikeJournalProof: true } or
                SqlPurchasePriceKeyCommand { RequiresOwnedSummarySaleJournalProof: true } or
                SqlPurchasePriceKeyCommand { RequiresOwnedSummaryWorkJournalProof: true } or
                SqlPurchasePriceKeyCommand { IsIndependentSummaryWork: true } or
                SqlPurchasePriceKeyCommand { RequiresOwnedFormulaCreationJournalProof: true } or
                SqlPurchasePriceKeyCommand { RequiresOwnedAreaClearJournalProof: true })
                return (SqlWriteJournalResult.Recorded(((SqlPurchasePriceKeyCommand)adapter)
                    .ApplyAndRecordOwnedPurchaseGroup(conn, tx, intent)), false);
            if (adapter is SqlStageCreationCommand { RequiresRestTagProof: true } stageRest)
                return (SqlWriteJournalResult.Recorded(stageRest.ApplyAndRecord(conn, tx, intent)), false);
            if(adapter is SqlServerLetters.DraftCommand letterDraft)
                return (SqlWriteJournalResult.Recorded(letterDraft.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlServerLetters.DraftCreateCommand firstDraft)
                return (SqlWriteJournalResult.Recorded(firstDraft.ApplyAndRecord(conn,tx,intent)),false);
            if (adapter is SqlStageDeleteCommand stageDeletion)
                return (SqlWriteJournalResult.Recorded(stageDeletion.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlStageRestoreCommand restoration)
                return (SqlWriteJournalResult.Recorded(restoration.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlStageTargetCommand stageTarget)
                return (SqlWriteJournalResult.Recorded(stageTarget.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlPurchasePriceKeyCommand { IsOwnedSummarySupplierWorkCost: true } summarySupplier)
                return (SqlWriteJournalResult.Recorded(summarySupplier.ApplyAndRecordOwnedSummarySupplier(conn, tx, intent)), false);
            if (adapter is SqlServerTrash.SqlEmptyDopTrashCommand emptyDopTrash)
                return (SqlWriteJournalResult.Recorded(emptyDopTrash.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerTrash.SqlEmptyDopTrashRestoreCommand emptyDopRestore)
                return (SqlWriteJournalResult.Recorded(emptyDopRestore.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlOwnedLegalTransfer legalTransfer)
                return (SqlWriteJournalResult.Recorded(legalTransfer.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerProcurement.OwnedFirstReceipt firstReceipt)
                return (SqlWriteJournalResult.Recorded(firstReceipt.ApplyAndRecord(conn,tx,intent)), false);
            if (adapter is SqlServerProcurement.OwnedSheetInvoiceWrite invoice)
                return (SqlWriteJournalResult.Recorded(invoice.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerProcurement.OwnedExtraCreate extraCreation)
                return (SqlWriteJournalResult.Recorded(extraCreation.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerProcurement.OwnedExtraDelete deletion)
                return (SqlWriteJournalResult.Recorded(deletion.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerProcurement.OwnedLinkedNoteCreate linkedNote)
                return (SqlWriteJournalResult.Recorded(linkedNote.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlMaterialComponentUnitCommand componentUnit)
                return (SqlWriteJournalResult.Recorded(componentUnit.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlMaterialSupplierCreateCommand createSupplier)
                return (SqlWriteJournalResult.Recorded(createSupplier.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlKsCustomerSignerCommand customerSigner)
                return (SqlWriteJournalResult.Recorded(customerSigner.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlAgreementCompanyCommand contractor)
                return (SqlWriteJournalResult.Recorded(contractor.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerWorkspace.SqlAgreementDateCommand agreementDate)
                return (SqlWriteJournalResult.Recorded(agreementDate.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlOwnedAgreementSubjectCommand subject)
                return (SqlWriteJournalResult.Recorded(subject.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlOwnedEmptyAgreementCreate legalCreate)
                return (SqlWriteJournalResult.Recorded(legalCreate.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlAgreementPdfRegisterCommand agreementPdf)
                return (SqlWriteJournalResult.Recorded(agreementPdf.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlAccessListIssueCommand listIssue)
            {
                if (!ReferenceEquals(listIssue.Intent, intent) || listIssue.FixtureNonce != prepared.FixtureNonce)
                    throw new InvalidOperationException("The exact list issue plan and nonce are required.");
                return (SqlWriteJournalResult.Recorded(listIssue.ApplyAndRecord(conn, tx, intent)), false);
            }
            if (adapter is SqlOrderIssueCommand orderIssue)
            {
                if (orderIssue.Intent.RequestFingerprint != intent.RequestFingerprint ||
                    orderIssue.FixtureNonce != prepared.FixtureNonce)
                    throw new InvalidOperationException("The exact order issue execution is required.");
                return (SqlWriteJournalResult.Recorded(orderIssue.ApplyAndRecord(conn, tx, intent)), false);
            }
            if (adapter is SqlStageAllocationCommand allocation)
                return (SqlWriteJournalResult.Recorded(allocation.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlSectionRenameCommand { RequiresOwnedJournalProof: true } sectionRename)
                return (SqlWriteJournalResult.Recorded(sectionRename.ApplyAndRecordOwned(conn, tx, intent)), false);
            if (adapter is SqlSectionOrderCommand sectionOrder)
                return (SqlWriteJournalResult.Recorded(sectionOrder.ApplyAndRecordOwned(conn, tx, intent)), false);
            if (adapter is SqlStandaloneTrashRestoreCommand standaloneRestore)
                return (SqlWriteJournalResult.Recorded(standaloneRestore.ApplyAndRecord(conn, tx, intent)), false);
            if(adapter is SqlCatalogDeleteCommand deleteCatalog)
                return (SqlWriteJournalResult.Recorded(deleteCatalog.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlCatalogLeafMergeCommand mergeLeaf)
                return (SqlWriteJournalResult.Recorded(mergeLeaf.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlCatalogUnusedMergeCommand mergeCatalog)
                return (SqlWriteJournalResult.Recorded(mergeCatalog.ApplyAndRecord(conn,tx,intent)),false);
            if (adapter is SqlCatalogRenameCommand catalogRename)
                return (SqlWriteJournalResult.Recorded(catalogRename.ApplyAndRecord(conn, tx, intent)), false);
            if(adapter is SqlCompanyCreateCommand companyCreate)
                return (SqlWriteJournalResult.Recorded(companyCreate.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlSupplierDirectoryCreateCommand supplierDirectoryCreate)
                return (SqlWriteJournalResult.Recorded(supplierDirectoryCreate.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlPersonCreateCommand personCreationWrite)
                return (SqlWriteJournalResult.Recorded(personCreationWrite.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlCarCreateCommand carCreationWrite)
                return (SqlWriteJournalResult.Recorded(carCreationWrite.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlDirectoryReorderCommand reorderWrite)
                return (SqlWriteJournalResult.Recorded(reorderWrite.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlDirectoryDeleteCommand directoryDeletion)
                return (SqlWriteJournalResult.Recorded(directoryDeletion.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlCompanyMetadataCommand companyMetadata)
                return (SqlWriteJournalResult.Recorded(companyMetadata.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlCompanyDeleteCommand companyDeletion)
                return (SqlWriteJournalResult.Recorded(companyDeletion.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlCompanyContactCommand companyContacts)
                return (SqlWriteJournalResult.Recorded(companyContacts.ApplyAndRecord(conn,tx,intent)),false);
            if (adapter is SqlTagUpdateCommand tag)
                return (SqlWriteJournalResult.Recorded(tag.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlCarActiveCommand car)
                return (SqlWriteJournalResult.Recorded(car.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerShipments.OwnedShipmentCreate shipmentCreate)
                return (SqlWriteJournalResult.Recorded(shipmentCreate.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerShipments.OwnedShipmentDelete shipmentDelete)
                return (SqlWriteJournalResult.Recorded(shipmentDelete.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerShipments.OwnedShipmentHeader shipmentHeader)
                return (SqlWriteJournalResult.Recorded(shipmentHeader.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerShipments.OwnedShipmentRemoveRows shipmentRemoveRows)
                return (SqlWriteJournalResult.Recorded(shipmentRemoveRows.ApplyAndRecord(conn, tx, intent)), false);
            if (adapter is SqlServerShipments.OwnedShipmentAddRows shipmentAddRows)
                return (SqlWriteJournalResult.Recorded(shipmentAddRows.ApplyAndRecord(conn, tx, intent)), false);
            if(adapter is SqlServerShipments.OwnedShipmentDraftQuantity shipmentQuantity)
                return (SqlWriteJournalResult.Recorded(shipmentQuantity.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlServerShipments.OwnedShipmentFix shipmentFix)
                return (SqlWriteJournalResult.Recorded(shipmentFix.ApplyAndRecord(conn,tx,intent)),false);
            if(adapter is SqlServerShipments.OwnedShipmentUnfix shipmentUnfix)
                return (SqlWriteJournalResult.Recorded(shipmentUnfix.ApplyAndRecord(conn,tx,intent)),false);
            if (adapter is SqlPositionOrderCommand { RequiresTerminalJournalProof:true } positionOrder)
                return (SqlWriteJournalResult.Recorded(positionOrder.ApplyAndRecordOwned(conn, tx, intent)), false);
            SqlWriteReceipt receipt;
            using (StartupTrace.LiveMeasure("s01_sql_adapter_apply")) receipt = adapter.Apply(conn, tx, intent);
            SqlWriteReceiptStore.Record(conn, tx, intent, receipt);
            using var terminalTiming = StartupTrace.LiveMeasure("s01_sql_adapter_verify_terminal");
            if (adapter is SqlStageRenameCommand stageRename)
                stageRename.VerifyTerminalRename(conn, tx);
            if (adapter is SqlAttachmentRegisterCommand attachmentRegister)
                attachmentRegister.VerifyTerminalRegistration(conn, tx, receipt);
            if (adapter is SqlAttachmentMetadataCommand attachmentMetadata)
                attachmentMetadata.RequireActiveOwnerAfterWrite(conn, tx);
            if (adapter is SqlTrashForgetCommand trashForget)
                trashForget.VerifyTerminalForget(conn, tx, default, forWrite: true);
            if (adapter is SqlServerProcurement.OwnedExtraEdit edit)
                edit.VerifyTerminalEdit(conn, tx);
            if (adapter is SqlProcurementFieldCommand procurement)
                procurement.VerifyTerminalOwnedFields(conn, tx);
            if (adapter is SqlMixedCellWriteCommand mixedProcurement)
            {
                mixedProcurement.VerifyTerminalOwnedProcurement(conn, tx);
                mixedProcurement.VerifyTerminalSummary(conn,tx,receipt);
            }
            if (adapter is SqlSchema32NoteCommand estimateText &&
                (estimateText.IsDirectEstimateTextReadback || estimateText.IsDirectEstimateColor))
                estimateText.VerifyTerminalEstimateText(conn, tx, receipt);
            if (adapter is SqlSchema32NoteCommand { IsIndependentEstimatePalette:true } palette)
                palette.VerifyTerminalEstimatePalette(conn,tx,receipt);
            if (adapter is SqlSchema32NoteCommand { IsMaterialNote: true } materialNote)
                materialNote.VerifyTerminalMaterialNote(conn, tx, receipt);
            return (SqlWriteJournalResult.Recorded(receipt), false);
        }, reconciling: false, requiredKinds: (adapter as SqlMixedCellWriteCommand)?.RequiredKinds,
            schema32FixtureNonce: prepared.FixtureNonce, kpCopy: adapter as SqlKpCopyCommand,
            stagedSummary:adapter is SqlMixedCellWriteCommand {UsesStagedSummaryWorkbook:true} staged?staged:null);
    }

    public static SqlWriteExecutionResult Reconcile(string connectionString, SqlWriteIntent intent) =>
        ReconcileCore(connectionString, intent, null);

    internal static SqlWriteExecutionResult ReconcileOwnedSchema32(string connectionString, string nonce, SqlWriteIntent intent)
    {
        // A missing nonce is not the ordinary recovery selector. Refuse before
        // parsing the connection or looking up/fencing an operation.
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))
            throw new InvalidOperationException("Schema32 fixture reconciliation requires exact owned route.");
        return ReconcileCore(connectionString, intent, nonce);
    }

    internal static SqlWriteExecutionResult ReconcileOwnedSchema32(string connectionString,string nonce,SqlMixedCellWriteCommand workbook)
    {
        if(!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce) || !workbook.UsesStagedSummaryWorkbook || workbook.FixtureNonce!=nonce)
            throw new InvalidOperationException("Exact staged Summary workbook recovery required.");
        return ReconcileCore(connectionString,workbook.Intent,nonce,workbook);
    }

    internal static SqlWriteExecutionResult ReconcileOwnedSchema32(string connectionString,string nonce,SqlWritePreparedCommand prepared)
    {
        if(prepared.Adapter is SqlMixedCellWriteCommand {UsesStagedSummaryWorkbook:true} workbook)
        {
            if(prepared.FixtureNonce!=nonce || !ReferenceEquals(prepared.Intent,workbook.Intent))
                throw new InvalidOperationException("Exact staged Summary workbook recovery required.");
            return ReconcileOwnedSchema32(connectionString,nonce,workbook);
        }
        return ReconcileOwnedSchema32(connectionString,nonce,prepared.Intent);
    }

    private static SqlWriteExecutionResult ReconcileCore(string connectionString, SqlWriteIntent intent, string? schema32FixtureNonce,
        SqlMixedCellWriteCommand? stagedSummary=null)
    {
        using var timing = StartupTrace.LiveMeasure("s01_sql_reconcile");
        ArgumentNullException.ThrowIfNull(intent);
        intent.RequireDurableTargets();
        if((intent.Kind is SqlServerLetters.DraftCommand.FixtureKind or SqlServerLetters.DraftCreateCommand.FixtureKind or SqlServerLetters.DraftCommand.FileAppendFixtureKind) &&
            (!intent.NativeLetterDraft || intent.Kind==SqlServerLetters.DraftCommand.FileAppendFixtureKind && !SqlWriteIntent.HasExactLetterFileAppendShape(intent)))
            throw new InvalidOperationException("The exact letter draft ticket is required.");
        if (SqlWriteProtocolAdmission.IsFixture32Kind(intent.Kind) != (schema32FixtureNonce is not null))
            throw new InvalidOperationException("Schema32 fixture reconciliation requires exact owned route.");
        if (intent.ProtocolEpoch is null) throw new ArgumentException("An epoch-bound intent is required.", nameof(intent));
        var plan = new SqlWriteScopePlan([
            new(SqlWriteScopeKey.ForOperation(intent.OperationId), SqlWriteLockMode.Exclusive),
            new(SqlWriteScopeKey.ForProtocol(), SqlWriteLockMode.Shared)]);
        return Run(connectionString, intent, plan, (conn, tx, found) =>
        {
            if (found.State != SqlWriteJournalState.NotRecorded)
            {
                if(found.State==SqlWriteJournalState.Recorded && stagedSummary is not null)
                    found=SqlWriteJournalResult.Recorded(stagedSummary.HydrateRecordedStagedSummary(conn,tx,found.Receipt!));
                return (found, found.State == SqlWriteJournalState.Recorded);
            }
            // Preparation already checked epoch and absence under the same exclusive operation lock.
            // An old epoch plus missing history never reaches the fence.
            return (SqlWriteReceiptStore.FenceKnownMissing(conn, tx, intent), false);
        }, reconciling: true, schema32FixtureNonce: schema32FixtureNonce);
    }

    private static SqlWriteExecutionResult Run(string connectionString, SqlWriteIntent intent, SqlWriteScopePlan plan,
        Func<SqlConnection, SqlTransaction, SqlWriteJournalResult, (SqlWriteJournalResult Journal, bool AlreadyRecorded)> work, bool reconciling, IReadOnlyList<string>? requiredKinds = null, string? schema32FixtureNonce = null, SqlKpCopyCommand? kpCopy = null,SqlMixedCellWriteCommand? stagedSummary=null)
    {
        using var timing = StartupTrace.LiveMeasure("s01_sql_transaction");
        // A direct prepared dispatch must not turn a copy into an ordinary writer.
        // Reconciliation remains an exact, journal-only route without a business adapter.
        if (!reconciling && intent.Kind == SqlKpCopyCommand.FixtureKind && kpCopy is null)
            throw new InvalidOperationException("The exact KP copy execution is required.");
        if (kpCopy is not null && (reconciling || !kpCopy.OwnsIntent(intent) || kpCopy.FixtureNonce != schema32FixtureNonce ||
            !kpCopy.OwnsExecutionPlan(plan) || !SqlWriteProtocolAdmission.IsFixture32Kind(intent.Kind)))
            throw new InvalidOperationException("The exact KP copy execution is required.");
        using (StartupTrace.LiveMeasure("s01_sql_client_admission"))
        {
            SqlWriteClientAdmission.RequireScopedPilot(connectionString);
            if (schema32FixtureNonce is not null)
                SqlWriteClientAdmission.RequireOwnedFixtureTarget(connectionString, schema32FixtureNonce);
        }

        SqlConnection? conn = null;
        SqlTransaction? tx = null;
        var commitStarted = false;
        var retire = false;
        // Until the locked journal lookup proves absence or a foreign identity,
        // even a successful rollback cannot exclude an earlier committed attempt.
        var priorOutcomeUnknown = true;
        try
        {
            using (StartupTrace.LiveMeasure("s01_sql_open"))
                conn = schema32FixtureNonce is null ? SqlServerDatabase.Open(connectionString) :
                    SqlWriteClientAdmission.OpenOwnedFixtureTransport(connectionString, schema32FixtureNonce);
            using (StartupTrace.LiveMeasure("s01_sql_begin_transaction"))
                tx = conn.BeginTransaction(kpCopy is null ? IsolationLevel.ReadCommitted : IsolationLevel.Serializable);
            SqlWriteJournalResult prior;
            // Locks, prior journal lookup and admission share one existing SQL
            // packet. Splitting it for diagnostics would alter the protocol.
            using (StartupTrace.LiveMeasure("s01_sql_lock_admission_lookup"))
                prior = SqlWritePreparation.Read(conn, tx, plan, intent, admitMissing: !reconciling,
                    requiredKinds: requiredKinds, schema32FixtureNonce: schema32FixtureNonce, kpCopy: kpCopy,stagedSummary:stagedSummary,
                    noMatchingTerminalObserved: () => priorOutcomeUnknown = false);
            (SqlWriteJournalResult Journal, bool AlreadyRecorded) outcome;
            using (StartupTrace.LiveMeasure("s01_sql_work")) outcome = work(conn, tx, prior);
            if (outcome.Journal.State == SqlWriteJournalState.NotRecorded)
                throw new InvalidOperationException("Transaction work did not produce a recorded or fenced outcome.");
            commitStarted = true;
            using (StartupTrace.LiveMeasure("s01_sql_commit")) tx.Commit();
            StartupTrace.LiveMark(outcome.Journal.State == SqlWriteJournalState.Recorded
                ? "s01_sql_confirmed" : "s01_sql_fenced");
            return outcome.Journal.State == SqlWriteJournalState.Recorded
                ? new(SqlWriteExecutionState.ConfirmedApplied, outcome.Journal.Receipt, outcome.AlreadyRecorded)
                : new(SqlWriteExecutionState.ConfirmedFenced);
        }
        catch (Exception ex)
        {
            var rollbackConfirmed = tx is null;
            if (!commitStarted && tx is not null)
                try
                {
                    using (StartupTrace.LiveMeasure("s01_sql_rollback")) tx.Rollback();
                    rollbackConfirmed = true;
                }
                catch { rollbackConfirmed = false; }
            // Only proven absence/foreign identity plus rollback permits rejection.
            // Prefix lock, connection and journal read failures leave the prior outcome unknown.
            var (state, retireConnection) = ClassifyFailure(reconciling, priorOutcomeUnknown, commitStarted, rollbackConfirmed);
            retire = retireConnection;
            StartupTrace.LiveMark(state == SqlWriteExecutionState.Rejected ? "s01_sql_rejected" : "s01_sql_unknown");
            return new(state, errorType: ex.GetType().Name, sqlErrorNumber: ex is SqlException sql ? sql.Number : null,
                conflict: state == SqlWriteExecutionState.Rejected && ex is SqlWriteConflictException conflict ? conflict.Conflict : null);
        }
        finally
        {
            using var cleanupTiming = StartupTrace.LiveMeasure("s01_sql_cleanup");
            // Cleanup cannot turn a received COMMIT ACK into an apparent failed mutation.
            try { tx?.Dispose(); }
            catch
            {
                retire = true;
                TraceCleanupFailure("SQL write transaction cleanup incomplete.");
            }
            if (conn is not null)
            {
                try
                {
                    if (conn.State == ConnectionState.Open)
                        SqlWriteProtocolAdmission.Clear(conn);
                }
                catch
                {
                    retire = true;
                    TraceCleanupFailure("SQL write protocol context cleanup incomplete; retiring pooled connection.");
                }
                if (retire)
                    try { SqlConnection.ClearPool(conn); }
                    catch { TraceCleanupFailure("SQL write connection pool retirement incomplete."); }
                try { conn.Dispose(); }
                catch { TraceCleanupFailure("SQL write connection cleanup incomplete."); }
            }
        }
    }

    // A failed COMMIT or rollback leaves the transaction/transport state uncertain.
    // Retire that pool before disposal, even if later cleanup appears successful.
    // An unknown prior outcome alone does not require retirement after a proven rollback.
    internal static (SqlWriteExecutionState State, bool RetireConnection) ClassifyFailure(
        bool reconciling, bool priorOutcomeUnknown, bool commitStarted, bool rollbackConfirmed)
    {
        var retire = commitStarted || !rollbackConfirmed;
        return (reconciling || priorOutcomeUnknown || retire
            ? SqlWriteExecutionState.Unconfirmed : SqlWriteExecutionState.Rejected, retire);
    }

    // A configured diagnostic listener may itself throw. Never let diagnostics
    // interrupt cleanup or replace the already classified transaction outcome.
    internal static void TraceCleanupFailure(string message)
    {
        try { Trace.TraceError(message); }
        catch { }
    }
}
