using System.Data;
using GmcSmeta.Core.Isolation;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

internal static class SqlWriteProtocolAdmission
{
    internal static void RequireEpoch(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        using var command = new SqlCommand { Connection = conn, Transaction = tx };
        AppendRequireEpoch(command, intent);
        command.ExecuteNonQuery();
    }

    internal static void AppendRequireEpoch(SqlCommand command, SqlWriteIntent intent)
    {
        if (intent.ProtocolEpoch is not Guid epoch) throw new InvalidOperationException("Epoch-bound write intent required.");
        IsolatedProfile.RequireOwnedProcessEpoch(epoch);
        command.CommandText += "IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol WHERE id=1 AND protocol_version=2 AND epoch=@epoch" +
            BindOwnedLaunchGeneration(command) + ") THROW 51006,'Write protocol epoch mismatch',1; ";
        command.Parameters.Add("@epoch", SqlDbType.UniqueIdentifier).Value = epoch;
    }

    // Reuse the same generation check inside the existing Snapshot provenance
    // query and missing-operation admission batch. No extra SQL command and
    // no check of retention minimum: expired local history is recovered by
    // the existing full read, but a different journal generation is not.
    internal static string BindOwnedLaunchGeneration(SqlCommand command) =>
        BindOwnedLaunchGeneration(command, IsolatedProfile.OwnedLaunchCursor);

    internal static string BindOwnedLaunchGeneration(SqlCommand command, SqlWriteFeedCursor? launch)
    {
        if (launch is null) return "";
        if (launch.IsPartial) throw new InvalidOperationException("Complete launch generation required.");
        command.Parameters.Add("@s01LaunchEpoch", SqlDbType.UniqueIdentifier).Value = launch.ProtocolEpoch;
        command.Parameters.Add("@s01LaunchBegin", SqlDbType.BigInt).Value = launch.TrackingStartVersion;
        command.Parameters.Add("@s01LaunchTable", SqlDbType.Int).Value = launch.JournalTableObjectId;
        command.Parameters.Add("@s01LaunchFloor", SqlDbType.BigInt).Value = launch.Version;
        return """
             AND EXISTS(SELECT 1 FROM dbo.gmc_write_protocol launchProtocol
                JOIN sys.change_tracking_tables launchTracking
                  ON launchTracking.object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U')
                WHERE launchProtocol.id=1 AND launchProtocol.protocol_version=2
                  AND launchProtocol.epoch=@s01LaunchEpoch
                  AND launchTracking.begin_version=@s01LaunchBegin
                  AND launchTracking.object_id=@s01LaunchTable
                  AND CHANGE_TRACKING_CURRENT_VERSION()>=@s01LaunchFloor)
            """;
    }

    internal static void Enter(SqlConnection conn, SqlTransaction tx, SqlWriteIntent intent)
    {
        using var command = new SqlCommand { Connection = conn, Transaction = tx };
        AppendEnter(command, intent);
        command.ExecuteNonQuery();
    }

    // Synthetic fixtures still prove their owned provenance. Ordinary SQL
    // users are trusted by the owner; application role/privilege screens do not apply.
    internal static void AppendRequireSchema28RuntimePrincipal(SqlCommand command)
    {
        if (SqlWriteClientAdmission.IsSchema28FixtureTransportCandidate(command.Connection))
        {
            // Pin the configured catalog, not just another valid fixture on
            // the same LocalDB instance. No caller-supplied SQL identifiers.
            var catalog = new SqlConnectionStringBuilder(command.Connection!.ConnectionString).InitialCatalog;
            command.Parameters.Add("@s01PrincipalFixtureCatalog", SqlDbType.NVarChar, 128).Value = catalog;
            command.CommandText += """
                DECLARE @s01PrincipalFixtureNonce nvarchar(40);
                SET @s01PrincipalFixtureNonce=(SELECT token FROM dbo.__pilot_provenance);
                IF CASE WHEN DATALENGTH(@s01PrincipalFixtureNonce)=64
                    AND @s01PrincipalFixtureNonce COLLATE Latin1_General_100_BIN2 NOT LIKE N'%[^0-9a-f]%'
                    AND @s01PrincipalFixtureNonce<>N'00000000000000000000000000000000'
                    AND DATALENGTH(DB_NAME())=DATALENGTH(@s01PrincipalFixtureCatalog)
                    AND CONVERT(varbinary(256),DB_NAME())=CONVERT(varbinary(256),@s01PrincipalFixtureCatalog)
                    AND DATALENGTH(DB_NAME())=DATALENGTH(N'GmcSmetaPilot_SqlConcur_'+LEFT(@s01PrincipalFixtureNonce,12))
                    AND CONVERT(varbinary(256),DB_NAME())=CONVERT(varbinary(256),N'GmcSmetaPilot_SqlConcur_'+LEFT(@s01PrincipalFixtureNonce,12))
                    AND (
                """ + " " + SqlWriteClientAdmission.OwnedFixturePredicate.Replace("@nonce", "@s01PrincipalFixtureNonce", StringComparison.Ordinal) +
                " ) THEN 1 ELSE 0 END<>1 THROW 51006,'Schema28 owned fixture provenance is not admitted',1; ";
            return;
        }
    }

    internal static void AppendEnter(SqlCommand command, SqlWriteIntent intent, IReadOnlyList<string>? requiredKinds = null,
        string? schema32FixtureNonce = null,SqlMixedCellWriteCommand? stagedSummary=null)
    {
        if(stagedSummary is not null && !stagedSummary.OwnsStagedSummaryAdmission(intent,schema32FixtureNonce,requiredKinds))
            throw new InvalidOperationException("Exact staged Summary workbook admission required.");
        if(intent.Kind is SqlServerLetters.DraftCommand.FixtureKind or SqlServerLetters.DraftCreateCommand.FixtureKind or SqlServerLetters.DraftCommand.FileAppendFixtureKind)
        {
            if(!intent.NativeLetterDraft || intent.Kind==SqlServerLetters.DraftCommand.FileAppendFixtureKind &&
                !SqlWriteIntent.HasExactLetterFileAppendShape(intent))throw new SqlWriteDependencyException("Exact letter draft intent required.");
            intent.RequireDurableTargets();
        }
        if (intent.Kind is SqlCarActiveCommand.PersonFixtureKind or SqlPersonCreateCommand.FixtureKind or SqlCarCreateCommand.FixtureKind or
            SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind or SqlPersonDeleteCommand.FixtureKind or SqlCarDeleteCommand.FixtureKind or
            SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind) intent.RequireDurableTargets();
        if(SqlShipmentFixAdmission.IsKind(intent.Kind)) intent.RequireDurableTargets();
        if (schema32FixtureNonce is null) SqlWriteClientAdmission.RequireLegacyProcess();
        else IsolatedProfile.RequireOwnedProcessNonce(schema32FixtureNonce);
        AppendRequireEpoch(command, intent);
        // Ordinary reviewed domain candidates target schema28. Only
        // explicitly reserved kinds with exact owned provenance use the
        // synthetic schema32 route. Normal client compatibility is not admission.
        if (schema32FixtureNonce is null)
        {
            if (IsFixture32Kind(intent.Kind))
                throw new InvalidOperationException("Schema32 fixture adapter requires owned admission.");
            command.CommandText += "IF NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'28') " +
                "THROW 51006,'Scoped business schema is not admitted',1; ";
            AppendRequireSchema28RuntimePrincipal(command);
        }
        else
        {
            if (!IsFixture32Kind(intent.Kind) ||
                (intent.Kind == SqlMixedCellWriteCommand.FixtureKind) != (requiredKinds is not null) ||
                !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(schema32FixtureNonce))
                throw new InvalidOperationException("Only an exact reviewed fixture32 kind may enter this route.");
            // The executor already checked actual fixture provenance before
            // journal lookup. Check the reviewed schema and manifest here, too.
            AppendRequireFixture32Schema(command);
            SqlRuntimeAdmission.AppendWriteAdmission(command);
            command.CommandText += "IF NOT (" + BindSchema32RuntimeManifest(command) +
                ") THROW 51006,'Schema32 adapter manifest is not admitted',1; ";
        }
        // A compound adapter cannot silently re-enable a disabled constituent.
        // This is executed only for missing journal evidence, in the same admission batch.
        if (requiredKinds is not null)
        {
            var fixtureMixed = intent.Kind == SqlMixedCellWriteCommand.FixtureKind;
            if (requiredKinds.Count < (fixtureMixed ? 1 : 2) || requiredKinds.Count > SqlMixedCellWriteCommand.MaxCells ||
                (fixtureMixed && requiredKinds.Any(k => k is not (SqlSchema32NoteCommand.CommandKind or
                    SqlPurchasePriceKeyCommand.FixtureKind or SqlProcurementFieldCommand.FixtureKind) &&
                    !(stagedSummary is not null && k is (SqlMaterialSupplierCreateCommand.FixtureKind or SqlTotalsArticleCommand.FixtureKind)))))
                throw new ArgumentException("Exact bounded constituent kinds required.", nameof(requiredKinds));
            for (var i = 0; i < requiredKinds.Count; i++)
            {
                var parameter = "@requiredKind" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                command.Parameters.Add(parameter, SqlDbType.NVarChar, 64).Value = SqlWriteTarget.Identifier(requiredKinds[i]);
                command.CommandText += "IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=" +
                    parameter + " AND protocol_version=2 AND enabled=1) THROW 51006,'Constituent write adapter is not admitted',1; ";
            }
        }
        if(stagedSummary is not null)command.CommandText+=SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql;
        if (intent.Kind == SqlMaterialComponentUnitCommand.FixtureKind) command.CommandText += SqlWriteGeneratedIds.RequireFixtureColumnSql;
        var standardGeneratedIdentity = IsStandardGeneratedIdentityKind(intent.Kind);
        if (standardGeneratedIdentity) command.CommandText += SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql;
        var exactLinkedNoteKind = standardGeneratedIdentity || intent.Kind is SqlOwnedAgreementSubjectCommand.AddressKind or SqlAgreementCompanyCommand.FixtureKind or SqlCatalogRenameCommand.FixtureKind or SqlCatalogUnusedMergeCommand.FixtureKind or SqlCatalogUnusedMergeCommand.HistoryKind or SqlCatalogLeafMergeCommand.FixtureKind or SqlCatalogDeleteCommand.FixtureKind or SqlCompanyContactCommand.FixtureKind or SqlCompanyDeleteCommand.FixtureKind or SqlCompanyMetadataCommand.FixtureKind or StandardRateTransferKind or SqlMaterialComponentUnitCommand.FixtureKind or SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind or SqlSectionCreateCommand.FixtureKind or SqlMaterialSupplierCreateCommand.FixtureKind or SqlExcelCreateCommand.FixtureKind or SqlEmptyKpCreateCommand.FixtureKind or SqlEmptyDopCreateCommand.FixtureKind or SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind or SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind or SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind or SqlOwnedAgreementSubjectCommand.FixtureKind or SqlKsCustomerSignerCommand.FixtureKind or SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind or SqlServerShipments.OwnedShipmentDelete.FixtureKind or SqlServerShipments.OwnedShipmentHeader.FixtureKind or SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind or SqlCarActiveCommand.PersonFixtureKind or
            SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind or SqlPersonDeleteCommand.FixtureKind or SqlCarDeleteCommand.FixtureKind or
            SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind or SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind
            ? " AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)"
            : "";
        command.CommandText +=
            "IF NOT EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE kind=@kind AND protocol_version=2 AND enabled=1" +
            exactLinkedNoteKind + ") THROW 51006,'Write adapter is not admitted',1; " +
            "IF NOT " + SqlWriteProtocolSchema.ActiveTrackingPredicate + " THROW 51006,'Journal tracking admission changed',1; " +
            "IF NOT (" + CompleteGuardCoveragePredicate + ") THROW 51006,'Write guard coverage or metadata visibility changed',1; " +
            """
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Protocol',@value=2;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Operation',@value=@operation;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Session',@value=@session;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Epoch',@value=@epoch;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Kind',@value=@kind;
            """;
        if (!command.Parameters.Contains("@operation"))
            command.Parameters.Add("@operation", SqlDbType.UniqueIdentifier).Value = intent.OperationId;
        command.Parameters.Add("@session", SqlDbType.UniqueIdentifier).Value = intent.ClientSessionId;
        command.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = intent.Kind;
    }

    // One closed list for installation, admission, exact adapter identity
    // and transport selection. A fixture kind never falls back to schema28.
    private static readonly Dictionary<string, Func<ISqlWriteAdapter, string?>> Fixture32 = new(StringComparer.Ordinal)
    {
        { SqlSchema32NoteCommand.CommandKind, adapter => adapter switch
            { SqlSchema32NoteCommand note => note.Nonce,
              SqlEstimateIdentityCommand identity when identity.Kind == SqlSchema32NoteCommand.CommandKind => identity.Nonce, _ => null } },
        { SqlPurchasePriceKeyCommand.FixtureKind, adapter => adapter switch
            { SqlPurchasePriceKeyCommand number => number.FixtureNonce, SqlFinancialGraphCommand financial => financial.FixtureNonce,
              SqlEstimateIdentityCommand identity when identity.Kind == SqlPurchasePriceKeyCommand.FixtureKind => identity.Nonce, _ => null } },
        { SqlProcurementFieldCommand.FixtureKind, adapter => (adapter as SqlProcurementFieldCommand)?.FixtureNonce },
        { SqlServerProcurement.OwnedExtraDelete.FixtureKind, adapter => (adapter as SqlServerProcurement.OwnedExtraDelete)?.FixtureNonce },
        { SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind, adapter => (adapter as SqlServerProcurement.OwnedLinkedNoteCreate)?.FixtureNonce },
        { SqlServerProcurement.OwnedExtraCreate.FixtureKind, adapter => (adapter as SqlServerProcurement.OwnedExtraCreate)?.FixtureNonce },
        { SqlServerProcurement.OwnedExtraEdit.FixtureKind, adapter => (adapter as SqlServerProcurement.OwnedExtraEdit)?.FixtureNonce },
        { SqlServerProcurement.OwnedSheetInvoiceWrite.FixtureKind, adapter => (adapter as SqlServerProcurement.OwnedSheetInvoiceWrite)?.FixtureNonce },
        { SqlTotalsArticleCommand.FixtureKind, adapter => (adapter as SqlTotalsArticleCommand)?.FixtureNonce },
        { SqlSmrModeCommand.FixtureKind, adapter => (adapter as SqlSmrModeCommand)?.FixtureNonce },
        { SqlSystemSmrTransferCommand.FixtureKind, adapter => (adapter as SqlSystemSmrTransferCommand)?.FixtureNonce },
        { SqlSectionRenameCommand.FixtureKind, adapter => (adapter as SqlSectionRenameCommand)?.FixtureNonce },
        { SqlMixedCellWriteCommand.FixtureKind, adapter => (adapter as SqlMixedCellWriteCommand)?.FixtureNonce },
        { SqlSectionOrderCommand.FixtureKind, adapter => (adapter as SqlSectionOrderCommand)?.FixtureNonce },
        { SqlPositionOrderCommand.FixtureKind, adapter => (adapter as SqlPositionOrderCommand)?.FixtureNonce },
        { SqlPositionTransferCommand.FixtureKind, adapter => (adapter as SqlPositionTransferCommand)?.FixtureNonce },
        { SqlPositionIndentCommand.FixtureKind, adapter => (adapter as SqlPositionIndentCommand)?.FixtureNonce },
        { SqlRootPositionInsertCommand.FixtureKind, adapter => (adapter as SqlRootPositionInsertCommand)?.FixtureNonce },
        { SqlExcelAppendCommand.FixtureKind, adapter => (adapter as SqlExcelAppendCommand)?.FixtureNonce },
        { SqlExcelCreateCommand.FixtureKind, adapter => (adapter as SqlExcelCreateCommand)?.FixtureNonce },
        { SqlEmptyKpCreateCommand.FixtureKind, adapter => (adapter as SqlEmptyKpCreateCommand)?.FixtureNonce },
        { SqlEmptyDopCreateCommand.FixtureKind, adapter => (adapter as SqlEmptyDopCreateCommand)?.FixtureNonce },
        { SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind, adapter => (adapter as SqlServerWorkspace.SqlKpApplicationCommand)?.FixtureNonce },
        { SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind, adapter => (adapter as SqlServerWorkspace.SqlObjectCreateCommand)?.FixtureNonce },
        { SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind, adapter => (adapter as SqlServerWorkspace.SqlObjectArchiveCommand)?.FixtureNonce },
        { SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind, adapter => (adapter as SqlServerWorkspace.SqlKpArchiveCommand)?.FixtureNonce },
        { SqlActChargeCommand.FixtureKind, adapter => (adapter as SqlActChargeCommand)?.FixtureNonce },
        { SqlActQuantityCommand.FixtureKind, adapter => (adapter as SqlActQuantityCommand)?.FixtureNonce },
        { SqlActExtraCommand.FixtureKind, adapter => (adapter as SqlActExtraCommand)?.FixtureNonce },
        { SqlActSignatureCommand.FixtureKind, adapter => (adapter as SqlActSignatureCommand)?.FixtureNonce },
        { SqlActLifecycleCommand.FixtureKind, adapter => (adapter as SqlActLifecycleCommand)?.FixtureNonce },
        { SqlKsGroupCommand.FixtureKind, adapter => (adapter as SqlKsGroupCommand)?.FixtureNonce },
        { SqlActPropertiesCommand.FixtureKind, adapter => (adapter as SqlActPropertiesCommand)?.FixtureNonce },
        { SqlActAdjustmentCommand.FixtureKind, adapter => (adapter as SqlActAdjustmentCommand)?.FixtureNonce },
        { SqlContractDiscountCommand.FixtureKind, adapter => (adapter as SqlContractDiscountCommand)?.FixtureNonce },
        { SqlStageRenameCommand.FixtureKind, adapter => (adapter as SqlStageRenameCommand)?.FixtureNonce },
        { SqlStageTargetCommand.FixtureKind, adapter => (adapter as SqlStageTargetCommand)?.FixtureNonce },
        { SqlStageCreationCommand.FixtureKind, adapter => (adapter as SqlStageCreationCommand)?.FixtureNonce },
        { SqlStageAllocationCommand.FixtureKind, adapter => (adapter as SqlStageAllocationCommand)?.FixtureNonce },
        { SqlStageDeleteCommand.FixtureKind, adapter => (adapter as SqlStageDeleteCommand)?.FixtureNonce },
        { SqlStageRestoreCommand.FixtureKind, adapter => (adapter as SqlStageRestoreCommand)?.FixtureNonce },
        { SqlTrashForgetCommand.FixtureKind, adapter => (adapter as SqlTrashForgetCommand)?.FixtureNonce },
        { SqlStandaloneTrashRestoreCommand.FixtureKind, adapter => (adapter as SqlStandaloneTrashRestoreCommand)?.FixtureNonce },
        { SqlAttachmentRegisterCommand.FixtureKind, adapter => (adapter as SqlAttachmentRegisterCommand)?.FixtureNonce },
        { SqlAttachmentMetadataCommand.FixtureKind, adapter => (adapter as SqlAttachmentMetadataCommand)?.FixtureNonce },
        { SqlAgreementPdfRegisterCommand.FixtureKind, adapter => (adapter as SqlAgreementPdfRegisterCommand)?.FixtureNonce },
        { SqlTagUpdateCommand.FixtureKind, adapter => (adapter as SqlTagUpdateCommand)?.FixtureNonce },
        { SqlCarActiveCommand.FixtureKind, adapter => adapter is SqlCarActiveCommand { IsPerson:false } car ? car.FixtureNonce : null },
        { SqlServerShipments.OwnedShipmentCreate.FixtureKind, adapter => (adapter as SqlServerShipments.OwnedShipmentCreate)?.FixtureNonce },
        { SqlServerShipments.OwnedShipmentDelete.FixtureKind, adapter => (adapter as SqlServerShipments.OwnedShipmentDelete)?.FixtureNonce },
        { SqlServerShipments.OwnedShipmentHeader.FixtureKind, adapter => (adapter as SqlServerShipments.OwnedShipmentHeader)?.FixtureNonce },
        { SqlServerWorkspace.SqlObjectHeaderCommand.FixtureKind, adapter => adapter is SqlServerWorkspace.SqlObjectHeaderCommand h && !h.IsEmptyMode ? h.FixtureNonce : null },
        { SqlServerWorkspace.SqlObjectHeaderCommand.EmptyModeFixtureKind, adapter => adapter is SqlServerWorkspace.SqlObjectHeaderCommand h && h.IsEmptyMode ? h.FixtureNonce : null },
        { SqlOwnedEmptyAgreementCreate.FixtureKind, adapter => (adapter as SqlOwnedEmptyAgreementCreate)?.FixtureNonce },
        { SqlOwnedAgreementSubjectCommand.FixtureKind, adapter => (adapter as SqlOwnedAgreementSubjectCommand) is { IsAddress:false } subject ? subject.FixtureNonce : null },
        { SqlKsCustomerSignerCommand.FixtureKind, adapter => (adapter as SqlKsCustomerSignerCommand)?.FixtureNonce },
        { SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind, adapter => adapter switch
            { SqlServerWorkspace.SqlContractHeaderCommand header => header.FixtureNonce,
              SqlKsSitePartCommand part => part.FixtureNonce, _ => null } },
        { SqlSectionCreateCommand.FixtureKind, adapter => (adapter as SqlSectionCreateCommand)?.FixtureNonce },
        { SqlMaterialComponentUnitCommand.FixtureKind, adapter => (adapter as SqlMaterialComponentUnitCommand)?.FixtureNonce },
        { SqlMaterialSupplierCreateCommand.FixtureKind, adapter => (adapter as SqlMaterialSupplierCreateCommand)?.FixtureNonce },
        { SqlServerWorkspace.SqlContractLockCommand.FixtureKind, adapter => (adapter as SqlServerWorkspace.SqlContractLockCommand)?.FixtureNonce },
    };

    internal static IEnumerable<string> Fixture32Kinds => Fixture32.Keys.Where(kind =>
        kind is not (SqlMaterialComponentUnitCommand.FixtureKind or SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind or SqlSectionCreateCommand.FixtureKind or SqlMaterialSupplierCreateCommand.FixtureKind or SqlExcelCreateCommand.FixtureKind or SqlEmptyKpCreateCommand.FixtureKind or SqlEmptyDopCreateCommand.FixtureKind or SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind or SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind or SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind or SqlOwnedAgreementSubjectCommand.FixtureKind or SqlKsCustomerSignerCommand.FixtureKind or SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind or SqlServerShipments.OwnedShipmentCreate.FixtureKind or SqlServerShipments.OwnedShipmentDelete.FixtureKind or SqlServerShipments.OwnedShipmentHeader.FixtureKind));
    // Reviewed application extension only. It is not in the default installer
    // or synthetic fixture roster. The admitted server manifest must contain
    // the exact enabled row; no machine, catalog name, or launch flag adds it.
    private const string StandardRateTransferKind = SqlServerRateTransfer.OwnedCommand.FixtureKind;

    internal static bool IsStandardGeneratedIdentityKind(string kind) =>
        kind is SqlCompanyCreateCommand.FixtureKind or SqlSupplierDirectoryCreateCommand.FixtureKind or SqlPersonCreateCommand.FixtureKind or SqlCarCreateCommand.FixtureKind or SqlKpCopyCommand.FixtureKind or SqlSystemCopyCommand.FixtureKind or SqlAreaBySystemCommand.FixtureKind or
            SqlPositionToSectionCommand.FixtureKind or
            SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind or SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind or
            SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind or SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind or
            SqlServerProcurement.OwnedFirstReceipt.FixtureKind or SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind or SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind or
            SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind or SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind or
            SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind or SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind or
            SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind or SqlServerShipments.OwnedShipmentCreate.FixtureKind or
            SqlServerShipments.OwnedShipmentAddRows.FixtureKind or SqlAccessListIssueCommand.FixtureKind or SqlServerLetters.DraftCommand.FixtureKind or
            SqlServerLetters.DraftCreateCommand.FixtureKind or SqlServerLetters.DraftCommand.FileAppendFixtureKind or SqlShipmentFixAdmission.FixKind or SqlShipmentFixAdmission.UnfixKind;

    internal static bool IsFixture32Kind(string kind) =>
        Fixture32.ContainsKey(kind) || IsStandardGeneratedIdentityKind(kind) ||
        kind is StandardRateTransferKind or SqlCatalogRenameCommand.FixtureKind or SqlCatalogUnusedMergeCommand.FixtureKind or SqlCatalogUnusedMergeCommand.HistoryKind or SqlCatalogLeafMergeCommand.FixtureKind or SqlCatalogDeleteCommand.FixtureKind or SqlCompanyContactCommand.FixtureKind or SqlCompanyDeleteCommand.FixtureKind or SqlCompanyMetadataCommand.FixtureKind or SqlOwnedAgreementSubjectCommand.AddressKind or SqlAgreementCompanyCommand.FixtureKind or SqlOrderIssueCommand.FixtureKind or SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind or SqlCarActiveCommand.PersonFixtureKind or
            SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind or SqlPersonDeleteCommand.FixtureKind or SqlCarDeleteCommand.FixtureKind or
            SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind or SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind;
    // Ordinary administrative deployment uses this same closed adapter registry.
    internal static string[] RuntimeInstallKinds => Fixture32.Keys.Append(SqlSystemCopyCommand.FixtureKind)
        .Append(SqlPositionToSectionCommand.FixtureKind).Append(SqlOrderIssueCommand.FixtureKind)
        .Append(SqlAgreementCompanyCommand.FixtureKind)
        .Append(SqlCatalogRenameCommand.FixtureKind).Append(SqlCatalogUnusedMergeCommand.FixtureKind).Append(SqlCatalogUnusedMergeCommand.HistoryKind).Append(SqlCatalogLeafMergeCommand.FixtureKind).Append(SqlCatalogDeleteCommand.FixtureKind)
        .Append(SqlCompanyContactCommand.FixtureKind).Append(SqlCompanyCreateCommand.FixtureKind).Append(SqlCompanyDeleteCommand.FixtureKind).Append(SqlCompanyMetadataCommand.FixtureKind)
        .Order(StringComparer.Ordinal).ToArray();

    // Row equality alone accepts converted protocol values or a nullable /
    // computed policy column. Prove the physical registry shape first.
    private const string NativeAdapterRegistryPredicate =
        "(SELECT COUNT(*) FROM sys.columns WHERE object_id=OBJECT_ID(N'dbo.gmc_write_adapters',N'U') " +
        "AND user_type_id=system_type_id AND is_nullable=0 AND is_computed=0 " +
        "AND ((name=N'kind' AND system_type_id=TYPE_ID(N'nvarchar') AND max_length=128) " +
        "OR (name=N'protocol_version' AND system_type_id=TYPE_ID(N'int') AND max_length=4) " +
        "OR (name=N'enabled' AND system_type_id=TYPE_ID(N'bit') AND max_length=1)))=3";

    // Reuse the installer's exact binary set proof at runtime. Disabled
    // registered kinds remain valid read-only capabilities, but a missing,
    // extra, aliased or wrong-version row is not a complete manifest.
    internal static string BindAdapterManifest(SqlCommand command, IReadOnlyList<string> kinds, bool requireDisabled) =>
        BindAdapterManifest(command, kinds, requireDisabled, allowLinkedNoteExtension: false);

    private static readonly string[] Schema32PreviousKinds = Fixture32Kinds
        .Where(kind => kind != SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind).ToArray();

    // The base manifest is historical 45, ordinary 46, or an explicitly
    // installed runtime extensions; KP archive, subject, customer signer,
    // material unit, folder archive, object create, and empty KP are optional.
    internal static string BindSchema32RuntimeManifest(SqlCommand command,bool? guidRuntime=null)
    {
        if (Schema32PreviousKinds.Length != 44 || Fixture32.Count != 61 ||
            !Fixture32.ContainsKey(SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind))
            throw new InvalidOperationException("Re-review the exact schema32 runtime manifest versions.");
        return BindAdapterManifest(command, Schema32PreviousKinds, requireDisabled: false, allowLinkedNoteExtension: true,
            allowLetterDraft:guidRuntime??SqlRuntimeAdmission.ContractVersion==SqlRuntimeSecurity.GuidContractVersion);
    }

    private static string BindAdapterManifest(SqlCommand command, IReadOnlyList<string> kinds,
        bool requireDisabled, bool allowLinkedNoteExtension,bool allowLetterDraft=false)
    {
        if (kinds.Count is < 1 or > 512) throw new ArgumentOutOfRangeException(nameof(kinds));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in kinds)
            if (!string.Equals(kind, SqlWriteTarget.Identifier(kind), StringComparison.Ordinal) || !seen.Add(kind))
                throw new ArgumentException("Expected unique canonical adapter kinds.", nameof(kinds));
        command.Parameters.Add("@manifestKindCount", SqlDbType.Int).Value = kinds.Count;
        var values = new string[kinds.Count];
        for (var index = 0; index < kinds.Count; index++)
        {
            var parameter = "@manifestKind" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            command.Parameters.Add(parameter, SqlDbType.NVarChar, 64).Value = kinds[index];
            values[index] = "(" + parameter + ")";
        }
        var countPredicate = "(SELECT COUNT(*) FROM dbo.gmc_write_adapters)=@manifestKindCount";
        if (allowLinkedNoteExtension)
        {
            // Read native cardinality and every optional exact binary kind
            // flag in one aggregate of the CURRENT registry. MAX over a
            // matching row is the same EXISTS; NULL on an empty registry
            // is false in CASE WHEN, just like missing rows. Keep every
            // dependency and the base binary set/physical shape checks.
            var flags = new List<string>();
            string BindExtension(string parameter, string kind,bool enabledOnly=false)
            {
                command.Parameters.Add(parameter, SqlDbType.NVarChar, 64).Value = kind;
                var alias = "k" + flags.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                flags.Add("MAX(CASE WHEN protocol_version=2"+(enabledOnly?" AND enabled=1":"")+" AND DATALENGTH(kind)=DATALENGTH(" +
                    parameter + ") AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128)," + parameter +
                    ") THEN 1 ELSE 0 END) AS " + alias);
                return "flags." + alias + "=1";
            }
            var linkedNote = BindExtension("@manifestLinkedNoteKind", SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind);
            var contractHeader = BindExtension("@manifestContractHeaderKind", SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind);
            var systemCreate = BindExtension("@manifestSystemCreateKind", SqlSectionCreateCommand.FixtureKind);
            var supplierCreate = BindExtension("@manifestMaterialSupplierCreateKind", SqlMaterialSupplierCreateCommand.FixtureKind);
            var excelCreate = BindExtension("@manifestExcelCreateKind", SqlExcelCreateCommand.FixtureKind);
            var objectCreate = BindExtension("@manifestObjectCreateKind", SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind);
            var kpApplication = BindExtension("@manifestKpApplicationKind", SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind);
            var emptyDopCreate = BindExtension("@manifestEmptyDopCreateKind", SqlEmptyDopCreateCommand.FixtureKind);
            var emptyKpCreate = BindExtension("@manifestEmptyKpCreateKind", SqlEmptyKpCreateCommand.FixtureKind);
            var kpArchive = BindExtension("@manifestKpArchiveKind", SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind);
            var legalCompany = BindExtension("@manifestLegalCompany", SqlAgreementCompanyCommand.FixtureKind);
            var customerAddress = BindExtension("@manifestAgreementAddressKind", SqlOwnedAgreementSubjectCommand.AddressKind);
            var agreementSubject = BindExtension("@manifestAgreementSubjectKind", SqlOwnedAgreementSubjectCommand.FixtureKind);
            var ksCustomerSigner = BindExtension("@manifestKsCustomerSignerKind", SqlKsCustomerSignerCommand.FixtureKind);
            var objectArchive = BindExtension("@manifestObjectArchiveKind", SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind);
            var unit = BindExtension("@manifestMaterialUnitKind", SqlMaterialComponentUnitCommand.FixtureKind);
            var catalogRename = BindExtension("@manifestCatalogRenameKind", SqlCatalogRenameCommand.FixtureKind);
            var catalogMerge = BindExtension("@manifestCatalogMergeKind",SqlCatalogUnusedMergeCommand.FixtureKind);
            var catalogHistoryMerge = BindExtension("@manifestCatalogHistoryMergeKind",SqlCatalogUnusedMergeCommand.HistoryKind);
            var catalogLeafMerge = BindExtension("@manifestCatalogLeafMergeKind",SqlCatalogLeafMergeCommand.FixtureKind);
            var catalogDelete = BindExtension("@manifestCatalogDeleteKind",SqlCatalogDeleteCommand.FixtureKind);
            var companyContact = BindExtension("@manifestCompanyContactKind",SqlCompanyContactCommand.FixtureKind);
            var companyCreate = BindExtension("@manifestCompanyCreateKind",SqlCompanyCreateCommand.FixtureKind);
            var companyDelete = BindExtension("@manifestCompanyDeleteKind",SqlCompanyDeleteCommand.FixtureKind);
            var companyMetadata = BindExtension("@manifestCompanyMetadataKind",SqlCompanyMetadataCommand.FixtureKind);
            var standardRateTransfer = BindExtension("@manifestStandardRateTransferKind", StandardRateTransferKind);
            var kpCopy = BindExtension("@manifestKpCopyKind", SqlKpCopyCommand.FixtureKind);
            var systemCopy = BindExtension("@manifestSystemCopyKind", SqlSystemCopyCommand.FixtureKind);
            var positionToSection = BindExtension("@manifestPositionToSectionKind",SqlPositionToSectionCommand.FixtureKind);
            var areaBySystem = BindExtension("@manifestAreaBySystemKind", SqlAreaBySystemCommand.FixtureKind);
            var emptyKpTrash = BindExtension("@manifestEmptyKpTrashKind", SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind);
            var populatedKpTrash = BindExtension("@manifestPopulatedKpTrashKind", SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind);
            var procurementKpTrash = BindExtension("@manifestProcurementKpTrashKind", SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind);
            var legacyAreaKpTrash = BindExtension("@manifestLegacyAreaKpTrashKind", SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind);
            var firstReceipt = BindExtension("@manifestFirstReceiptKind", SqlServerProcurement.OwnedFirstReceipt.FixtureKind);
            var emptyLegalTransfer = BindExtension("@manifestEmptyLegalTransferKind", SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind);
            var emptyDopTrash = BindExtension("@manifestEmptyDopTrashKind", SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind);
            var emptyDopRestore = BindExtension("@manifestEmptyDopRestoreKind", SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind);
            var shipmentCreate = BindExtension("@manifestShipmentCreateKind", SqlServerShipments.OwnedShipmentCreate.FixtureKind);
            var shipmentDelete = BindExtension("@manifestShipmentDeleteKind", SqlServerShipments.OwnedShipmentDelete.FixtureKind);
            var shipmentHeader = BindExtension("@manifestShipmentHeaderKind", SqlServerShipments.OwnedShipmentHeader.FixtureKind);
            var shipmentRemoveRows = BindExtension("@manifestShipmentRemoveRowsKind", SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind);
            var orderIssue = BindExtension("@manifestOrderIssueKind", SqlOrderIssueCommand.FixtureKind);
            var personActive = BindExtension("@manifestPersonActiveKind", SqlCarActiveCommand.PersonFixtureKind);
            var emptyObjectTrash = BindExtension("@manifestEmptyObjectTrashKind",SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind);
            var shipmentAddRows = BindExtension("@manifestShipmentAddRowsKind",SqlServerShipments.OwnedShipmentAddRows.FixtureKind);
            var listIssue = BindExtension("@manifestListIssueKind", SqlAccessListIssueCommand.FixtureKind);
            var nextReceipt=BindExtension("@manifestNextReceiptKind",SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind);
            var supplierDirectoryCreate=BindExtension("@manifestSupplierDirectoryCreateKind",SqlSupplierDirectoryCreateCommand.FixtureKind);
            var personCreate=BindExtension("@manifestPersonCreateKind",SqlPersonCreateCommand.FixtureKind);
            var carCreate=BindExtension("@manifestCarCreateKind",SqlCarCreateCommand.FixtureKind);
            var personReorder=BindExtension("@manifestPersonReorderKind",SqlDirectoryReorderCommand.PersonFixtureKind);
            var carReorder=BindExtension("@manifestCarReorderKind",SqlDirectoryReorderCommand.FixtureKind);
            var letterDraft=allowLetterDraft?BindExtension("@manifestLetterDraftKind",SqlServerLetters.DraftCommand.FixtureKind):null;
            var letterCreate=allowLetterDraft?BindExtension("@manifestLetterDraftCreateKind",SqlServerLetters.DraftCreateCommand.FixtureKind):null;
            var letterAppend=allowLetterDraft?BindExtension("@manifestLetterFileAppendKind",SqlServerLetters.DraftCommand.FileAppendFixtureKind):null;
            var personDelete=BindExtension("@manifestPersonDeleteKind",SqlPersonDeleteCommand.FixtureKind);
            var thirdReceipt=BindExtension("@manifestThirdReceiptKind",SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind);
            var shipmentQuantity=BindExtension("@manifestShipmentDraftQuantityKind",SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind);
            var carDelete=BindExtension("@manifestCarDeleteKind",SqlCarDeleteCommand.FixtureKind);
            // No single or disabled direction is an admitted optional pair.
            var shipmentFix=BindExtension("@manifestShipmentFixKind",SqlShipmentFixAdmission.FixKind,enabledOnly:true);
            var shipmentUnfix=BindExtension("@manifestShipmentUnfixKind",SqlShipmentFixAdmission.UnfixKind,enabledOnly:true);
            var agreementDate=BindExtension("@manifestAgreementDateKind",SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind,enabledOnly:true);
            var objectReturn=BindExtension("@manifestObjectReturnKind",SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind,enabledOnly:true);
            var exactCount = "(@manifestKindCount + CASE WHEN " + linkedNote + " THEN CASE WHEN " + contractHeader +
                " THEN CASE WHEN " + systemCreate + " THEN CASE WHEN " + supplierCreate +
                " THEN CASE WHEN " + excelCreate + " THEN 5 ELSE 4 END ELSE 3 END ELSE 2 END ELSE 1 END ELSE 0 END + CASE WHEN " + kpArchive + " THEN 1 ELSE 0 END + CASE WHEN " + agreementSubject + " THEN 1 ELSE 0 END + CASE WHEN " + objectArchive + " THEN 1 ELSE 0 END + CASE WHEN " + systemCreate + " AND " + unit + " THEN 1 ELSE 0 END + CASE WHEN " + emptyKpCreate + " THEN 1 ELSE 0 END + CASE WHEN " + objectCreate + " THEN 1 ELSE 0 END + CASE WHEN " + emptyDopCreate + " THEN 1 ELSE 0 END + CASE WHEN " + kpApplication + " THEN 1 ELSE 0 END + CASE WHEN " + standardRateTransfer + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + legalCompany + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + customerAddress + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + catalogRename + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + catalogMerge + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + catalogHistoryMerge + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + catalogLeafMerge + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + catalogDelete + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + companyContact + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + companyCreate + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + companyDelete + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + companyMetadata + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + kpCopy + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + systemCopy + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + positionToSection + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + areaBySystem + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + emptyKpTrash + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + populatedKpTrash + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + procurementKpTrash + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + legacyAreaKpTrash + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + firstReceipt + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + ksCustomerSigner + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + emptyLegalTransfer + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + emptyObjectTrash + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + emptyDopTrash + " AND " + emptyDopRestore + " THEN 2 ELSE 0 END" +
                " + CASE WHEN " + shipmentCreate + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + shipmentDelete + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + shipmentHeader + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + shipmentRemoveRows + " AND " + shipmentHeader + " AND " + shipmentDelete + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + shipmentAddRows + " AND " + shipmentRemoveRows + " AND " + shipmentHeader + " AND " + shipmentDelete + " THEN 1 ELSE 0 END" +
                " + CASE WHEN " + orderIssue + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + personActive + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + listIssue + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + firstReceipt + " AND " + nextReceipt + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + supplierDirectoryCreate + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + personCreate + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + carCreate + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + personReorder + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + carReorder + " THEN 1 ELSE 0 END"+
                (letterDraft is null?"":" + CASE WHEN "+letterDraft+" THEN 1 ELSE 0 END")+
                (letterCreate is null?"":" + CASE WHEN "+letterDraft+" AND "+letterCreate+" THEN 1 ELSE 0 END")+
                (letterAppend is null?"":" + CASE WHEN "+letterDraft+" AND "+letterAppend+" THEN 1 ELSE 0 END")+
                " + CASE WHEN " + personDelete + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + firstReceipt + " AND " + nextReceipt + " AND " + thirdReceipt + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + shipmentQuantity + " AND " + shipmentAddRows + " AND " + shipmentRemoveRows + " AND " + shipmentHeader + " AND " + shipmentDelete + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + carDelete + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + shipmentFix + " AND " + shipmentUnfix + " AND " + shipmentAddRows + " AND " + shipmentRemoveRows + " AND " + shipmentHeader + " AND " + shipmentDelete + " THEN 2 ELSE 0 END"+
                " + CASE WHEN " + agreementDate + " THEN 1 ELSE 0 END"+
                " + CASE WHEN " + objectReturn + " THEN 1 ELSE 0 END)";
            countPredicate = "EXISTS(SELECT 1 FROM (SELECT COUNT(*) AS total," + string.Join(",",flags) +
                " FROM dbo.gmc_write_adapters) flags WHERE flags.total=" + exactCount + ")";
        }
        return NativeAdapterRegistryPredicate + " AND " + countPredicate + " AND " +
            "NOT EXISTS(SELECT DATALENGTH(expected.kind),CONVERT(varbinary(128),expected.kind) FROM (VALUES " +
            string.Join(",", values) + ") expected(kind) EXCEPT SELECT DATALENGTH(kind),CONVERT(varbinary(128),kind) " +
            "FROM dbo.gmc_write_adapters WHERE protocol_version=2" + (requireDisabled ? " AND enabled=0" : "") + ")";
    }

    internal static string? RequireFixtureNonce(string kind, ISqlWriteAdapter adapter)
    {
        string? nonce;
        if (kind == SqlAgreementCompanyCommand.FixtureKind) nonce = (adapter as SqlAgreementCompanyCommand)?.FixtureNonce;
        else if (kind == SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind) nonce = (adapter as SqlServerWorkspace.SqlAgreementDateCommand)?.FixtureNonce;
        else if (kind == SqlOwnedAgreementSubjectCommand.AddressKind) nonce = adapter is SqlOwnedAgreementSubjectCommand { IsAddress:true } address ? address.FixtureNonce : null;
        else if (kind == SqlCatalogRenameCommand.FixtureKind) nonce = (adapter as SqlCatalogRenameCommand)?.FixtureNonce;
        else if (kind is SqlCatalogUnusedMergeCommand.FixtureKind or SqlCatalogUnusedMergeCommand.HistoryKind)
            nonce = adapter is SqlCatalogUnusedMergeCommand merge && merge.Kind==kind?merge.FixtureNonce:null;
        else if(kind==SqlCatalogLeafMergeCommand.FixtureKind) nonce=(adapter as SqlCatalogLeafMergeCommand)?.FixtureNonce;
        else if(kind==SqlCatalogDeleteCommand.FixtureKind) nonce=(adapter as SqlCatalogDeleteCommand)?.FixtureNonce;
        else if (kind == SqlCompanyContactCommand.FixtureKind) nonce = (adapter as SqlCompanyContactCommand)?.FixtureNonce;
        else if (kind == SqlCompanyDeleteCommand.FixtureKind) nonce = (adapter as SqlCompanyDeleteCommand)?.FixtureNonce;
        else if (kind == SqlCompanyMetadataCommand.FixtureKind) nonce = (adapter as SqlCompanyMetadataCommand)?.FixtureNonce;
        else if (string.Equals(kind, StandardRateTransferKind, StringComparison.Ordinal))
            nonce = (adapter as SqlServerRateTransfer.OwnedCommand)?.FixtureNonce;
        else if (kind == SqlCarActiveCommand.PersonFixtureKind)
            nonce = adapter is SqlCarActiveCommand { IsPerson:true } person ? person.FixtureNonce : null;
        else if (kind is SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind)
            nonce=adapter is SqlDirectoryReorderCommand reorder && reorder.Kind==kind ? reorder.FixtureNonce:null;
        else if (kind==SqlPersonDeleteCommand.FixtureKind)
            nonce=(adapter as SqlPersonDeleteCommand)?.FixtureNonce;
        else if (kind==SqlCarDeleteCommand.FixtureKind)
            nonce=(adapter as SqlCarDeleteCommand)?.FixtureNonce;
        else if (kind == SqlOrderIssueCommand.FixtureKind)
            nonce = (adapter as SqlOrderIssueCommand)?.FixtureNonce;
        else if (kind == SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind)
            nonce = (adapter as SqlServerShipments.OwnedShipmentRemoveRows)?.FixtureNonce;
        else if(kind==SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind)
            nonce=adapter is SqlServerShipments.OwnedShipmentDraftQuantity quantity &&
                SqlServerShipments.OwnedShipmentDraftQuantity.HasExactIntentShape(quantity.Intent)?quantity.FixtureNonce:null;
        else if (IsStandardGeneratedIdentityKind(kind))
            nonce = kind switch
            {
                SqlCompanyCreateCommand.FixtureKind => (adapter as SqlCompanyCreateCommand)?.FixtureNonce,
                SqlSupplierDirectoryCreateCommand.FixtureKind => (adapter as SqlSupplierDirectoryCreateCommand)?.FixtureNonce,
                SqlPersonCreateCommand.FixtureKind => (adapter as SqlPersonCreateCommand)?.FixtureNonce,
                SqlCarCreateCommand.FixtureKind => (adapter as SqlCarCreateCommand)?.FixtureNonce,
                SqlServerLetters.DraftCommand.FixtureKind => SqlRuntimeAdmission.GuidReaderReady && adapter is SqlServerLetters.DraftCommand {AppendsFile:false} draft?draft.FixtureNonce:null,
                SqlServerLetters.DraftCommand.FileAppendFixtureKind => SqlRuntimeAdmission.GuidReaderReady && adapter is SqlServerLetters.DraftCommand {AppendsFile:true} append && SqlWriteIntent.HasExactLetterFileAppendShape(append.Intent)?append.FixtureNonce:null,
                SqlServerLetters.DraftCreateCommand.FixtureKind => SqlRuntimeAdmission.GuidReaderReady?(adapter as SqlServerLetters.DraftCreateCommand)?.FixtureNonce:null,
                SqlKpCopyCommand.FixtureKind => (adapter as SqlKpCopyCommand)?.FixtureNonce,
                SqlSystemCopyCommand.FixtureKind => (adapter as SqlSystemCopyCommand)?.FixtureNonce,
                SqlPositionToSectionCommand.FixtureKind => (adapter as SqlPositionToSectionCommand)?.FixtureNonce,
                SqlAreaBySystemCommand.FixtureKind => (adapter as SqlAreaBySystemCommand)?.FixtureNonce,
                SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind or SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind or
                    SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind or SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind =>
                    adapter is SqlServerWorkspace.SqlEmptyKpTrashCommand trash && trash.Kind==kind ? trash.FixtureNonce : null,
                SqlServerProcurement.OwnedFirstReceipt.FixtureKind or SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind or SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind =>
                    adapter is SqlServerProcurement.OwnedFirstReceipt receipt && receipt.Kind==kind ? receipt.FixtureNonce : null,
                SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind =>
                    adapter is SqlServerProcurement.OwnedFirstReceipt returned &&
                    SqlServerProcurement.OwnedFirstReceipt.MatchesObjectReturnBinding(returned.Intent,returned,returned.FixtureNonce)?returned.FixtureNonce:null,
                SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind =>
                    (adapter as SqlServerWorkspace.SqlOwnedLegalTransfer)?.FixtureNonce,
                SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind => (adapter as SqlServerWorkspace.SqlEmptyObjectTrashCommand)?.FixtureNonce,
                SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind =>
                    (adapter as SqlServerTrash.SqlEmptyDopTrashCommand)?.FixtureNonce,
                SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind =>
                    (adapter as SqlServerTrash.SqlEmptyDopTrashRestoreCommand)?.FixtureNonce,
                SqlServerShipments.OwnedShipmentCreate.FixtureKind =>
                    (adapter as SqlServerShipments.OwnedShipmentCreate)?.FixtureNonce,
                SqlServerShipments.OwnedShipmentAddRows.FixtureKind =>
                    (adapter as SqlServerShipments.OwnedShipmentAddRows)?.FixtureNonce,
                SqlAccessListIssueCommand.FixtureKind => (adapter as SqlAccessListIssueCommand)?.FixtureNonce,
                SqlShipmentFixAdmission.FixKind or SqlShipmentFixAdmission.UnfixKind => SqlShipmentFixAdmission.FixtureNonce(kind,adapter),
                _ => null
            };
        else
        {
            if (!Fixture32.TryGetValue(kind, out var nonceFor)) return null;
            nonce = nonceFor(adapter);
        }
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(nonce))
            throw new ArgumentException("Schema32 fixture kind requires its exact owned adapter.", nameof(adapter));
        return nonce;
    }

    // Existing terminal evidence is read before this check. A missing operation
    // may only create a recovery fence while the exact capability is still admitted.
    internal static void AppendRequireStandardGeneratedRecoveryFence(SqlCommand command, string kind)
    {
        if (!IsStandardGeneratedIdentityKind(kind)) throw new ArgumentException("Expected a reviewed generated kind.", nameof(kind));
        command.Parameters.Add("@generatedFenceKind", SqlDbType.NVarChar, 64).Value = kind;
        command.CommandText += "IF CASE WHEN (" + BindSchema32RuntimeManifest(command) + ") AND (" +
            SqlWriteProtocolSchema.ActiveTrackingPredicate + ") AND (" + CompleteGuardCoveragePredicate +
            ") AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1 " +
            "AND DATALENGTH(kind)=DATALENGTH(@generatedFenceKind) " +
            "AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@generatedFenceKind)) " +
            "THEN 1 ELSE 0 END<>1 THROW 51006,'Generated identity recovery fence is not admitted',1; " +
            SqlWriteGeneratedIds.RequireStandardGeneratedIdentitySlotSql;
    }

    internal static void AppendCatalogRenameRecoveryFence(SqlCommand command) =>
        AppendOptionalRecoveryFence(command,SqlCatalogRenameCommand.FixtureKind);
    internal static void AppendAddressRecoveryFence(SqlCommand command) =>
        AppendOptionalRecoveryFence(command,SqlOwnedAgreementSubjectCommand.AddressKind);
    internal static void AppendOptionalRecoveryFence(SqlCommand command,string kind)
    {
        command.Parameters.Add("@catalogFenceKind",SqlDbType.NVarChar,64).Value = kind;
        command.CommandText += "IF CASE WHEN (" + BindSchema32RuntimeManifest(command) + ") AND (" +
            SqlWriteProtocolSchema.ActiveTrackingPredicate + ") AND (" + CompleteGuardCoveragePredicate +
            ") AND EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND enabled=1 " +
            "AND DATALENGTH(kind)=DATALENGTH(@catalogFenceKind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@catalogFenceKind)) " +
            "THEN 1 ELSE 0 END<>1 THROW 51006,'Optional adapter recovery fence is not admitted',1; ";
    }

    internal const string Fixture32SchemaPredicate =
        "EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32' " +
        "AND DATALENGTH(CONVERT(nvarchar(max),[value]))=DATALENGTH(N'32')) AND " +
        "EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'agr10_schema_manifest' AND [value]=N'AGR10-expand-1' " +
        "AND CONVERT(nvarchar(max),[value]) COLLATE Latin1_General_100_BIN2=N'AGR10-expand-1' " +
        "AND DATALENGTH(CONVERT(nvarchar(max),[value]))=DATALENGTH(N'AGR10-expand-1'))";

    // Called only for missing journal evidence, so previously recorded ACKs
    // and fences can still be reconciled after a schema/admission change.
    internal static void AppendRequireFixture32Schema(SqlCommand command) =>
        command.CommandText += "IF NOT (" + Fixture32SchemaPredicate +
            ") THROW 51006,'Schema32 fixture manifest is not admitted',1; ";

    // Shared admission predicates: a financial reader cannot advance its
    // authoritative cursor when business protection is no longer complete.
    private const string GuardCoverageFailure =
        "EXISTS(SELECT 1 FROM sys.tables t LEFT JOIN dbo.gmc_write_guard_manifest m ON m.table_object_id=t.object_id " +
        "LEFT JOIN sys.triggers tr ON tr.object_id=m.trigger_object_id AND tr.parent_id=t.object_id " +
        "AND tr.parent_class=1 AND tr.name=N'gmc_v2_guard_'+CONVERT(nvarchar(16),t.object_id) " +
        // A manifest hash proves definition identity, not that the installed
        // guard was registered for every event in the reviewed protocol shape.
        // The unchanged exact total and INSERT count below allow at most
        // two non-INSERT events. Thus two DISTINCT UPDATE/DELETE types iff
        // both extrema are non-NULL and different. Avoid the per-trigger
        // DISTINCT worktable without accepting missing/duplicate/extra events.
        "OUTER APPLY (SELECT COUNT_BIG(*) AS total, " +
        "MIN(CASE WHEN e.type_desc IN(N'UPDATE',N'DELETE') THEN e.type END) AS first_change, " +
        "MAX(CASE WHEN e.type_desc IN(N'UPDATE',N'DELETE') THEN e.type END) AS last_change, " +
        "COUNT_BIG(CASE WHEN e.type_desc=N'INSERT' THEN 1 END) AS inserts " +
        "FROM sys.events e WHERE e.object_id=tr.object_id AND e.is_trigger_event=1) ev " +
        "WHERE " + SqlWriteProtocolSchema.ProtectedTablePredicate +
        " AND (tr.object_id IS NULL OR tr.type<>N'TR' OR tr.is_disabled=1 " +
        "OR tr.is_instead_of_trigger=1 OR tr.is_not_for_replication=1 " +
        "OR ev.first_change IS NULL OR ev.last_change IS NULL OR ev.first_change=ev.last_change " +
        "OR ev.total<>CASE WHEN t.name=N'gmc_write_operations' THEN 2 ELSE 3 END " +
        "OR ev.inserts<>CASE WHEN t.name=N'gmc_write_operations' THEN 0 ELSE 1 END OR " +
        "ISNULL(HASHBYTES('SHA2_256',CONVERT(varbinary(max),OBJECT_DEFINITION(tr.object_id))),0x)<>m.definition_hash OR " +
        "(t.name<>N'gmc_write_operations' AND ISNULL(CHARINDEX(N'" + SqlWriteProtocolSchema.BusinessGuardGeneration +
        "',OBJECT_DEFINITION(tr.object_id)),0)=0)))";

    private const string ExtraTriggerExists =
        "EXISTS(SELECT 1 FROM sys.triggers extra JOIN sys.tables t ON t.object_id=extra.parent_id " +
        "WHERE " + SqlWriteProtocolSchema.ProtectedTablePredicate +
        " AND extra.is_ms_shipped=0 AND extra.is_disabled=0 AND NOT EXISTS " +
        "(SELECT 1 FROM dbo.gmc_write_guard_manifest m WHERE m.table_object_id=t.object_id AND m.trigger_object_id=extra.object_id))";

    // Trusted full-access SQL connections are the owner's deployment model.
    // Check actual core catalog objects, not roles, grants, or effective rights.
    // Coverage separately verifies every manifest member and readable definition.
    internal const string MetadataVisiblePredicate =
        "OBJECT_ID(N'dbo.meta',N'U') IS NOT NULL AND OBJECT_ID(N'dbo.contracts',N'U') IS NOT NULL";

    // Forward coverage alone misses manifest rows whose table has been
    // dropped or hidden. An exact count plus the existing per-table proof
    // establishes both directions, without a second SQL command.
    private const string ExactGuardMembershipPredicate =
        "(SELECT COUNT_BIG(*) FROM dbo.gmc_write_guard_manifest)=" +
        "(SELECT COUNT_BIG(*) FROM sys.tables t WHERE " + SqlWriteProtocolSchema.ProtectedTablePredicate + ")";

    internal const string CompleteGuardCoveragePredicate =
        MetadataVisiblePredicate + " AND NOT " + GuardCoverageFailure + " AND NOT " + ExtraTriggerExists +
        " AND " + ExactGuardMembershipPredicate;

    internal static void Clear(SqlConnection conn)
    {
        using var command = new SqlCommand("""
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Protocol',@value=NULL;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Operation',@value=NULL;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Session',@value=NULL;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Epoch',@value=NULL;
            EXEC sys.sp_set_session_context @key=N'GMC.SqlWrite.Kind',@value=NULL;
            """, conn) { CommandTimeout = 5 };
        command.ExecuteNonQuery();
    }
}
