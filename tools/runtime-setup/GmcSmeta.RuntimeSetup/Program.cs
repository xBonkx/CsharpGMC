using System.Data;
using System.Text.Json;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

// An administrative tool, never an alternative application or startup bypass.
// All SQL connections use the explicitly selected existing database and verified TLS.
try
{
    if(args is ["--office-protocol-apply" or "--office-protocol-validate-evidence",_])return RuntimeOfficeProtocolApply.Run(args[1],validateOnly:args[0]=="--office-protocol-validate-evidence");
    if(args is ["--office-protocol-status",_])return RuntimeOfficeProtocolSetup.RunStatus(args[1]);
    if(args is ["--prepare-office-client-access" or "--office-client-access-status",_])
        return RuntimeOfficeAccessSetup.Run(args[1],apply:args[0]=="--prepare-office-client-access");
    if(args is ["--export-office-launch-config",_,_])
        return RuntimeOfficeAccessSetup.Run(args[1],apply:false,exportPath:args[2]);
    var exportLaunch = args is ["--export-launch-config", _, _];
    var prepareAccess = args is ["--prepare-client-access", _, _, _];
    var upgrade = prepareAccess || args is ["--enable-object-create" or "--enable-empty-dop" or "--enable-kp-application" or "--enable-empty-dop-trash" or "--enable-procurement-first-receipt" or "--enable-procurement-next-receipt" or "--enable-procurement-third-receipt" or "--enable-procurement-object-return" or "--enable-shipment-draft-remove" or "--enable-shipment-draft-add" or "--enable-shipment-draft-qty" or "--enable-shipment-fix-pair" or "--prepare-shipment-draft-qty-range" or "--enable-person-active" or "--enable-system-copy" or "--enable-rate-transfer" or "--enable-area-by-system" or "--enable-empty-kp-trash" or "--enable-populated-kp-trash" or "--enable-kp-procurement-trash" or "--enable-kp-legacy-area-trash" or "--enable-kp-copy" or "--enable-position-to-section" or "--enable-catalog-rename" or "--enable-catalog-unused-merge" or "--enable-catalog-history-merge" or "--enable-catalog-leaf-merge" or "--enable-catalog-delete" or "--enable-company-contact" or "--enable-company-create" or "--enable-company-delete" or "--enable-company-metadata" or "--prepare-catalog-purchase" or "--prepare-empty-kp-folder" or "--prepare-letter-ranges" or "--prepare-system-undo-ranges" or "--prepare-document-lifecycle-ranges" or "--prepare-empty-object-trash-ranges" or "--enable-empty-object-trash" or "--prepare-list-issue-range" or "--enable-list-issue" or "--enable-letter-draft-create" or "--enable-letter-file-append" or "--prepare-supplier-directory-range" or "--enable-supplier-directory-create" or "--enable-person-create" or "--enable-car-create" or "--enable-owned-legal-transfer" or "--enable-agreement-date" or "--prepare-legal-history-ranges" or "--enable-person-reorder" or "--enable-car-reorder" or "--enable-person-delete" or "--enable-car-delete", _, _, _];
    var catalogStatus = args is ["--catalog-purchase-status", _, _, _];
    var catalogRenameStatus = args is ["--catalog-rename-status", _, _, _];
    var catalogMergeStatus = args is ["--catalog-unused-merge-status", _, _, _];
    var catalogHistoryMergeStatus = args is ["--catalog-history-merge-status", _, _, _];
    var catalogLeafMergeStatus = args is ["--catalog-leaf-merge-status", _, _, _];
    var catalogDeleteStatus = args is ["--catalog-delete-status", _, _, _];
    var companyContactStatus = args is ["--company-contact-status", _, _, _];
    var companyCreateStatus = args is ["--company-create-status", _, _, _];
    var companyDeleteStatus = args is ["--company-delete-status", _, _, _];
    var companyMetadataStatus = args is ["--company-metadata-status", _, _, _];
    var optionalStatus = args is ["--optional-kinds-status", _, _, _];
    var folderStatus = args is ["--empty-kp-folder-status", _, _, _];
    var folderPrepare = args is ["--prepare-empty-kp-folder", _, _, _];
    var letterRangesStatus = args is ["--letter-ranges-status", _, _, _];
    var systemRangesStatus = args is ["--system-undo-ranges-status", _, _, _];
    var systemRangesPrepare = args is ["--prepare-system-undo-ranges", _, _, _];
    var documentRangesStatus = args is ["--document-lifecycle-ranges-status", _, _, _];
    var emptyObjectRangesPrepare = args is ["--prepare-empty-object-trash-ranges", _, _, _];
    var listIssueRangePrepare = args is ["--prepare-list-issue-range", _, _, _];
    var listIssueRangeStatus = args is ["--list-issue-range-status", _, _, _];
    var supplierDirectoryRangePrepare=args is ["--prepare-supplier-directory-range", _, _, _];
    var supplierDirectoryRangeStatus=args is ["--supplier-directory-range-status", _, _, _];
    var supplierDirectoryStatus=args is ["--supplier-directory-create-status", _, _, _];
    var ownedLegalTransferStatus=args is ["--owned-legal-transfer-status", _, _, _];
    var agreementDateStatus=args is ["--agreement-date-status", _, _, _];
    var objectReturnStatus=args is ["--procurement-object-return-status", _, _, _];
    var legalHistoryRangePrepare=args is ["--prepare-legal-history-ranges", _, _, _];
    var legalHistoryRangeStatus=args is ["--legal-history-ranges-status", _, _, _];
    var personCreateStatus=args is ["--person-create-status", _, _, _];
    var carCreateStatus=args is ["--car-create-status", _, _, _];
    var directoryCreateStatus=personCreateStatus||carCreateStatus;
    var personReorderStatus=args is ["--person-reorder-status", _, _, _];
    var carReorderStatus=args is ["--car-reorder-status", _, _, _];
    var directoryReorderStatus=personReorderStatus||carReorderStatus;
    var personDeleteStatus=args is ["--person-delete-status", _, _, _];
    var carDeleteStatus=args is ["--car-delete-status", _, _, _];
    var shipmentDraftQuantityStatus=args is ["--shipment-draft-qty-status", _, _, _];
    var shipmentFixPairStatus=args is ["--shipment-fix-pair-status", _, _, _];
    var shipmentDraftQuantityRangeStatus=args is ["--shipment-draft-qty-range-status", _, _, _];
    var shipmentDraftQuantityRangePrepare=args is ["--prepare-shipment-draft-qty-range", _, _, _];
    optionalStatus|=shipmentDraftQuantityStatus;
    var documentRangesPrepare = args is ["--prepare-document-lifecycle-ranges", _, _, _];
    if (!exportLaunch && !upgrade && !optionalStatus && !catalogStatus && !catalogRenameStatus && !catalogMergeStatus && !catalogHistoryMergeStatus && !catalogLeafMergeStatus && !catalogDeleteStatus && !companyContactStatus && !companyCreateStatus && !companyDeleteStatus && !companyMetadataStatus && !folderStatus && !letterRangesStatus && !systemRangesStatus && !documentRangesStatus && !listIssueRangeStatus && !supplierDirectoryRangeStatus && !supplierDirectoryStatus && !directoryCreateStatus && !directoryReorderStatus && !personDeleteStatus && !carDeleteStatus && !shipmentDraftQuantityRangeStatus && !shipmentFixPairStatus && !ownedLegalTransferStatus && !agreementDateStatus && !objectReturnStatus && !legalHistoryRangeStatus && args is not ["--inspect" or "--install" or "--install-guid-runtime" or "--status" or "--object-create-status", _])
        throw new InvalidOperationException("Usage: --office-protocol-status|--office-protocol-apply|--office-protocol-validate-evidence <approved office json> OR --prepare-office-client-access|--office-client-access-status <approved office json> OR --export-office-launch-config <approved office json> <absolute output runtime-launch.json> OR --export-launch-config <approved target json> <absolute output runtime-launch.json> OR --inspect|--install|--install-guid-runtime|--status|--object-create-status <approved target json> OR --prepare-client-access|--enable-object-create|--enable-empty-dop|--enable-kp-application|--enable-empty-dop-trash|--enable-procurement-first-receipt|--enable-procurement-next-receipt|--enable-procurement-third-receipt|--enable-procurement-object-return|--procurement-object-return-status|--enable-shipment-draft-remove|--enable-shipment-draft-add|--enable-shipment-draft-qty|--shipment-draft-qty-status|--prepare-shipment-draft-qty-range|--shipment-draft-qty-range-status|--enable-shipment-fix-pair|--shipment-fix-pair-status|--enable-person-active|--enable-system-copy|--enable-rate-transfer|--enable-area-by-system|--enable-empty-kp-trash|--enable-populated-kp-trash|--enable-kp-procurement-trash|--enable-kp-legacy-area-trash|--enable-kp-copy|--enable-position-to-section|--enable-catalog-rename|--catalog-rename-status|--enable-catalog-unused-merge|--catalog-unused-merge-status|--enable-catalog-history-merge|--catalog-history-merge-status|--enable-catalog-leaf-merge|--catalog-leaf-merge-status|--enable-catalog-delete|--catalog-delete-status|--enable-company-contact|--company-contact-status|--enable-company-create|--company-create-status|--enable-company-delete|--company-delete-status|--enable-company-metadata|--company-metadata-status|--prepare-catalog-purchase|--catalog-purchase-status|--optional-kinds-status|--prepare-empty-kp-folder|--empty-kp-folder-status|--prepare-letter-ranges|--letter-ranges-status|--prepare-system-undo-ranges|--system-undo-ranges-status|--prepare-document-lifecycle-ranges|--document-lifecycle-ranges-status|--prepare-empty-object-trash-ranges|--enable-empty-object-trash|--prepare-list-issue-range|--list-issue-range-status|--enable-list-issue|--enable-letter-draft-create|--enable-letter-file-append|--prepare-supplier-directory-range|--supplier-directory-range-status|--enable-supplier-directory-create|--supplier-directory-create-status|--enable-person-create|--person-create-status|--enable-car-create|--car-create-status|--enable-owned-legal-transfer|--owned-legal-transfer-status|--enable-agreement-date|--agreement-date-status|--prepare-legal-history-ranges|--legal-history-ranges-status|--enable-person-reorder|--person-reorder-status|--enable-car-reorder|--car-reorder-status|--enable-person-delete|--person-delete-status|--enable-car-delete|--car-delete-status <approved target json> <deployment> <epoch>");
    var optionalBinding = optionalStatus || catalogStatus || catalogRenameStatus || catalogMergeStatus || catalogHistoryMergeStatus || catalogLeafMergeStatus || catalogDeleteStatus || companyContactStatus || companyCreateStatus || companyDeleteStatus || companyMetadataStatus || folderStatus || folderPrepare || letterRangesStatus || systemRangesStatus || systemRangesPrepare || documentRangesStatus || documentRangesPrepare || emptyObjectRangesPrepare || listIssueRangePrepare || listIssueRangeStatus || supplierDirectoryRangePrepare || supplierDirectoryRangeStatus || supplierDirectoryStatus || directoryCreateStatus || directoryReorderStatus || personDeleteStatus || carDeleteStatus || shipmentDraftQuantityRangeStatus || shipmentFixPairStatus || ownedLegalTransferStatus || agreementDateStatus || objectReturnStatus || legalHistoryRangePrepare || legalHistoryRangeStatus ?
        SqlRuntimeOptionalAdapterStatus.ParseBinding(args[2], args[3]) : default;
    var contractVersion=args[0]=="--install-guid-runtime"?SqlRuntimeSecurity.GuidContractVersion:SqlRuntimeSecurity.LegacyContractVersion;
    var configPath = args[1];
    var config = JsonSerializer.Deserialize<Configuration>(File.ReadAllText(configPath))
        ?? throw new InvalidOperationException("Missing configuration.");
    var target = new SqlRuntimeInstallTarget(config.ConnectionString, config.Server, config.Database, config.DatabaseGuid);
    // Validate local output and password-free connection settings before opening SQL.
    var launchPath = exportLaunch ? RuntimeLaunchConfig.ValidateNewPath(args[2]) : null;
    var launchConnection = exportLaunch ? RuntimeLaunchConfig.Connection(config.ConnectionString) : null;
    if(shipmentFixPairStatus)
    {
        var proof=SqlRuntimeOptionalAdapterStatus.ReadShipmentFixPair(target,optionalBinding.Deployment!,optionalBinding.Epoch);
        Console.WriteLine(JsonSerializer.Serialize(new{Scope="DATABASE_METADATA_ONLY",RuntimeStartupVerified=false,
            LiveActivation=SqlRuntimeOptionalAdapterStatus.LiveActivation,proof.GeneratedIdentitySlotVerified,
            proof.NativeRangesVerified,proof.NativeBlocker,OwnerGraphVerified=false,Kinds=proof.Kinds}));
        return proof.Kinds.Length==2&&proof.Kinds.All(entry=>entry.Status=="READY")?0:1;
    }
    if (agreementDateStatus)
    {
        var proof=SqlRuntimeOptionalAdapterStatus.ReadAgreementDate(target,optionalBinding.Deployment!,optionalBinding.Epoch);
        Console.WriteLine(JsonSerializer.Serialize(new{Scope="DATABASE_METADATA_ONLY",RuntimeStartupVerified=false,
            LiveActivation=SqlRuntimeOptionalAdapterStatus.LiveActivation,proof.NativeDateAndRangesVerified,
            OwnerGraphVerified=false,Kinds=new[]{proof.Capability}}));
        return proof.Capability.Status=="READY"?0:1;
    }
    if (objectReturnStatus)
    {
        var proof=SqlRuntimeOptionalAdapterStatus.ReadObjectReturn(target,optionalBinding.Deployment!,optionalBinding.Epoch);
        Console.WriteLine(JsonSerializer.Serialize(new{Scope="DATABASE_METADATA_ONLY",RuntimeStartupVerified=false,
            LiveActivation=SqlRuntimeOptionalAdapterStatus.LiveActivation,proof.GeneratedIdentitySlotVerified,
            proof.NativeRangesVerified,OwnerGraphVerified=false,Kinds=new[]{proof.Capability}}));
        return proof.Capability.Status=="READY"?0:1;
    }
    if (ownedLegalTransferStatus)
    {
        // Separate native preflight, including a not-yet-installed adapter.
        // Status never implies that the current business graph is transferable.
        var proof=SqlRuntimeOptionalAdapterStatus.ReadOwnedLegalTransfer(target, optionalBinding.Deployment!, optionalBinding.Epoch);
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Scope = "DATABASE_METADATA_ONLY", RuntimeStartupVerified = false,
            LiveActivation = SqlRuntimeOptionalAdapterStatus.LiveActivation, proof.GeneratedIdentitySlotVerified,
            proof.NativeMembershipAndRangesVerified, OwnerGraphVerified = false, Kinds = new[] { proof.Capability }
        }));
        return proof.Capability.Status=="READY" ? 0 : 1;
    }
    if (optionalStatus || supplierDirectoryStatus || directoryCreateStatus || directoryReorderStatus || personDeleteStatus || carDeleteStatus)
    {
        var entries = SqlRuntimeOptionalAdapterStatus.Read(target, optionalBinding.Deployment!, optionalBinding.Epoch);
        if (supplierDirectoryStatus)
            entries=entries.Where(entry=>entry.Kind==SqlSupplierDirectoryCreateCommand.FixtureKind).ToArray();
        if (directoryCreateStatus)
            entries=entries.Where(entry=>entry.Kind==(personCreateStatus?SqlPersonCreateCommand.FixtureKind:SqlCarCreateCommand.FixtureKind)).ToArray();
        if (directoryReorderStatus)
            entries=entries.Where(entry=>entry.Kind==(personReorderStatus?SqlDirectoryReorderCommand.PersonFixtureKind:SqlDirectoryReorderCommand.FixtureKind)).ToArray();
        if (personDeleteStatus)
            entries=entries.Where(entry=>entry.Kind==SqlPersonDeleteCommand.FixtureKind).ToArray();
        if (carDeleteStatus)
            entries=entries.Where(entry=>entry.Kind==SqlCarDeleteCommand.FixtureKind).ToArray();
        if(shipmentDraftQuantityStatus)
            entries=entries.Where(entry=>entry.Kind==SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Scope = "DATABASE_METADATA_ONLY", RuntimeStartupVerified = false,
            LiveActivation = SqlRuntimeOptionalAdapterStatus.LiveActivation, Kinds = entries
        }));
        if (supplierDirectoryStatus || directoryCreateStatus || directoryReorderStatus || personDeleteStatus || carDeleteStatus || shipmentDraftQuantityStatus) return entries.Length==1 && entries[0].Status=="READY" ? 0 : 1;
        return entries.Any(x => x.Status == "INCOMPATIBLE") ? 1 : 0;
    }
    using var conn = new SqlConnection(target.ConnectionString);
    conn.Open(); target.RequireIdentity(conn);
    if (legalHistoryRangeStatus || legalHistoryRangePrepare)
    {
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn,tx);
        if (!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,optionalBinding.Deployment!,optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var status=SqlLegalHistoryRanges.ReadStatus(conn,tx);
        tx.Commit(); // metadata-only; no DDL, backup or activation
        if(legalHistoryRangeStatus || status.Ready || !status.NativeOwnerShape || status.IncompatibleSlots.Length!=0)
        {
            var missing=status.MissingSlots.Select(slot=>SqlLegalHistoryRanges.Labels[slot-1]).ToArray();
            var incompatible=status.IncompatibleSlots.Select(slot=>SqlLegalHistoryRanges.Labels[slot-1]).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new{Scope="DATABASE_METADATA_ONLY", RangeSet="LEGAL_HISTORY",
                status.NativeOwnerShape,Missing=missing,Incompatible=incompatible,NativeRangesReady=status.Ready,
                AdapterActivated=false,RuntimeStartupVerified=false}));
            return status.Ready?0:1;
        }
    }
    if (supplierDirectoryRangeStatus)
    {
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn,tx);
        if (!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,optionalBinding.Deployment!,optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var status=SqlSupplierDirectoryCreateCommand.ReadRangeStatus(conn,tx);
        tx.Commit(); // metadata-only; never back up, create an index, enable or create a supplier
        Console.WriteLine(JsonSerializer.Serialize(new{Status=status.Ready?"SUPPLIER_DIRECTORY_RANGE_PRESENT":status.NativeShape?"SUPPLIER_DIRECTORY_RANGE_MISSING":"INCOMPATIBLE",
            Scope="DATABASE_METADATA_ONLY",NativeShapeVerified=status.NativeShape,SupplierRangeVerified=status.Ready,RuntimeStartupVerified=false}));
        return status.Ready?0:1;
    }
    if (listIssueRangeStatus)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn, tx);
        if (!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn, tx, optionalBinding.Deployment!, optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var native = SqlServerPeopleAccess.ReviewedAccessListIssueShape(conn, tx, default);
        var ranges = SqlCatalogFillWorkRanges.IndexNames(conn, tx, SqlEmptyFolderTrashRanges.AccessListOwnerRangeProofSql, default);
        var ready = native && ranges.ContainsKey(1);
        tx.Commit(); // metadata-only; never back up, create an index, activate or issue a list here
        Console.WriteLine(JsonSerializer.Serialize(new { Status = ready ? "ACCESS_LIST_RANGE_PRESENT" : native ? "ACCESS_LIST_RANGE_MISSING" : "INCOMPATIBLE",
            Scope = "DATABASE_METADATA_ONLY", NativeShapeVerified = native, OwnerRangeVerified = ready, RuntimeStartupVerified = false }));
        return ready ? 0 : 1;
    }
    if (folderStatus || folderPrepare)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn, tx);
        if (!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn, tx, optionalBinding.Deployment!, optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var ready = SqlEmptyKpFolderIndex.Ready(conn, tx);
        tx.Commit(); // metadata only; never back up or perform DDL for a status check
        if (folderStatus || ready)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { Scope="DATABASE_METADATA_ONLY", Range="dbo.contracts(object_id)",
                Ready=ready, RuntimeStartupVerified=false }));
            return ready ? 0 : 1;
        }
    }
    if(systemRangesStatus || systemRangesPrepare || documentRangesStatus || documentRangesPrepare || emptyObjectRangesPrepare)
    {
        bool documentLifecycle=documentRangesStatus || documentRangesPrepare;
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn,tx);
        if(!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,optionalBinding.Deployment!,optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var ranges=emptyObjectRangesPrepare?SqlEmptyFolderTrashRanges.Preparable:documentLifecycle?SqlDocumentLifecycleRanges.Ranges:SqlGeneratedSystemRanges.Ranges;
        var missingSlots=emptyObjectRangesPrepare?SqlEmptyFolderTrashRanges.ReadMissing(conn,tx):documentLifecycle?SqlDocumentLifecycleRanges.ReadMissing(conn,tx):SqlGeneratedSystemRanges.ReadMissing(conn,tx);
        var missing=missingSlots.Select(slot=>ranges[slot-1].Table+"."+ranges[slot-1].Key).ToArray();
        tx.Commit(); // metadata-only: no backup, DDL, journal or adapter changes
        if(systemRangesStatus || documentRangesStatus || missing.Length==0)
        {
            Console.WriteLine(JsonSerializer.Serialize(new{Scope="DATABASE_METADATA_ONLY",RangeSet=emptyObjectRangesPrepare?"EMPTY_FOLDER_TRASH":documentLifecycle?"DOCUMENT_LIFECYCLE":"SYSTEM_UNDO",Missing=missing,
                NativeRangesReady=missing.Length==0,RuntimeStartupVerified=false}));
            return missing.Length==0?0:1;
        }
    }
    if(shipmentDraftQuantityRangeStatus)
    {
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn,tx);
        if(!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,optionalBinding.Deployment!,optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var proof=SqlShipmentDraftQuantityRanges.ReadRangeStatus(conn,tx);
        tx.Commit(); // read-only native inspection, never activation or repair.
        Console.WriteLine(JsonSerializer.Serialize(new{Scope="DATABASE_METADATA_ONLY",Range="dbo.shipment_lines(position_id)",
            proof.PrerequisitesReady,proof.PositionRangeReady,NativeRangesReady=proof.Ready,RuntimeStartupVerified=false}));
        return proof.Ready?0:1;
    }
    if (letterRangesStatus)
    {
        using var tx=conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn,tx);
        if (!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,optionalBinding.Deployment!,optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var status=SqlLetterOwnerRanges.ReadStatus(conn,tx);
        bool draftEnabled=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default).Contains(SqlServerLetters.DraftCommand.FixtureKind);
        var missing=status.MissingSlots.Select(slot=>SqlLetterOwnerRanges.Ranges[slot-1].Table+".letter_id").ToArray();
        tx.Commit(); // metadata only, never installs or enables letter writes
        Console.WriteLine(JsonSerializer.Serialize(new{Scope="DATABASE_METADATA_ONLY",status.NativeOwnerShape,
            Missing=missing,NativeRangesReady=status.Ready,LetterDraftKindEnabled=draftEnabled,DurableGuidWriterReady=false,RuntimeStartupVerified=false}));
        return status.Ready?0:1;
    }
    if (catalogStatus)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn, tx);
        if (!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn, tx, optionalBinding.Deployment!, optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var found = SqlCatalogFillWorkRanges.IndexNames(conn, tx, SqlCatalogPurchaseSource.IndexSql, default);
        var missing = SqlCatalogPurchaseIndexes.Ranges.Select((r,i) => (r,i))
            .Where(x => !found.ContainsKey(x.i+1)).Select(x => $"{x.r.Table}.{x.r.Key}").ToArray();
        tx.Commit();
        Console.WriteLine(JsonSerializer.Serialize(new { Scope="DATABASE_METADATA_ONLY", Missing=missing,
            Ready=missing.Length == 0, RuntimeStartupVerified=false }));
        return missing.Length == 0 ? 0 : 1;
    }
    if (catalogRenameStatus || catalogMergeStatus || catalogHistoryMergeStatus || catalogLeafMergeStatus || catalogDeleteStatus || companyContactStatus || companyCreateStatus || companyDeleteStatus || companyMetadataStatus)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn, tx);
        if (!SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn,tx,optionalBinding.Deployment!,optionalBinding.Epoch))
            throw new InvalidOperationException("The selected S-01 installation does not match.");
        var kind=catalogRenameStatus?SqlCatalogRenameCommand.FixtureKind:catalogMergeStatus?SqlCatalogUnusedMergeCommand.FixtureKind:catalogHistoryMergeStatus?SqlCatalogUnusedMergeCommand.HistoryKind:catalogLeafMergeStatus?SqlCatalogLeafMergeCommand.FixtureKind:catalogDeleteStatus?SqlCatalogDeleteCommand.FixtureKind:companyCreateStatus?SqlCompanyCreateCommand.FixtureKind:companyDeleteStatus?SqlCompanyDeleteCommand.FixtureKind:companyMetadataStatus?SqlCompanyMetadataCommand.FixtureKind:SqlCompanyContactCommand.FixtureKind;
        var kinds=SqlFeedSnapshot.ReadEnabledSchema32Kinds(conn,tx,default);
        var enabled=kinds.Contains(kind) && (!(catalogMergeStatus||catalogHistoryMergeStatus||catalogLeafMergeStatus||catalogDeleteStatus) || kinds.Contains(SqlCatalogRenameCommand.FixtureKind));
        var nativeRanges=catalogRenameStatus?SqlCatalogRenameCommand.ReviewedShape(conn,tx):catalogMergeStatus?SqlCatalogUnusedMergeCommand.ReviewedShape(conn,tx):catalogHistoryMergeStatus?SqlCatalogUnusedMergeCommand.ReviewedHistoryMode(conn,tx):catalogLeafMergeStatus?SqlCatalogLeafMergeCommand.ReviewedShape(conn,tx):catalogDeleteStatus?SqlCatalogDeleteCommand.ReviewedShape(conn,tx):companyCreateStatus?SqlCompanyCreateCommand.ReviewedShape(conn,tx):companyDeleteStatus?SqlCompanyDeleteCommand.ReviewedShape(conn,tx):companyMetadataStatus?SqlCompanyMetadataCommand.ReviewedShape(conn,tx):SqlCompanyContactCommand.ReviewedShape(conn,tx);
        tx.Commit(); // metadata-only: no DDL and no inferred live activation
        Console.WriteLine(JsonSerializer.Serialize(new { Scope="DATABASE_METADATA_ONLY", Kind=kind, AdapterEnabled=enabled,
            NativeRanges=nativeRanges, Ready=enabled&&nativeRanges, RuntimeStartupVerified=false }));
        return enabled&&nativeRanges?0:1;
    }
    if (args[0] == "--object-create-status")
    {
        // Metadata only: do not activate the capability, touch the journal,
        // export a config file or infer that the running app uses this cursor.
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        target.RequireIdentity(conn, tx);
        using var adapter = new SqlCommand("""
            SELECT protocol_version,enabled FROM dbo.gmc_write_adapters
            WHERE DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind);
            """, conn, tx) { CommandTimeout = 5 };
        adapter.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value =
            SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind;
        string capability;
        using (var reader = adapter.ExecuteReader())
        {
            capability = "MISSING";
            if (reader.Read())
            {
                capability = reader.IsDBNull(0) || reader.IsDBNull(1) || reader.GetInt32(0) != 2 ?
                    "INVALID" : reader.GetBoolean(1) ? "ENABLED" : "DISABLED";
                if (reader.Read()) capability = "INVALID";
            }
        }

        using var journal = new SqlCommand(SqlWriteGeneratedIds.FixtureColumnProbeSql, conn, tx) { CommandTimeout = 5 };
        var journalIdSlot = journal.ExecuteScalar() switch
        {
            1 => "PRESENT",
            0 => "MISSING",
            _ => "INVALID"
        };
        tx.Commit(); // closes the read-only Snapshot
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Scope = "DATABASE_METADATA_ONLY", ObjectCreateAdapter = capability, JournalIdSlot = journalIdSlot
        }));
        return 0;
    }
    if (upgrade)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(args[2]) || !Guid.TryParseExact(args[3], "N", out var upgradeEpoch) ||
            upgradeEpoch == Guid.Empty)
            throw new InvalidOperationException("Use the existing exact deployment and epoch (N format).");
        var backupPath = Backup(conn, target, Guid.NewGuid().ToString("N"));
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        var operation = args[0];
        List<MigrationFingerprint.Table>? rangeOriginals=null;
        Dictionary<string,MigrationFingerprint.Digest>? rangeBefore=null;
        void ReadRangeOriginalValues()
        {
            rangeOriginals=MigrationFingerprint.Describe(conn,tx);
            rangeBefore=MigrationFingerprint.Read(conn,rangeOriginals,transaction:tx);
        }
        bool kpCopyUndoSchemaEligible = false;
        var added = operation switch
        {
            "--prepare-client-access" => RuntimeClientAccessSetup.Install(conn, tx, target, args[2], upgradeEpoch),
            "--prepare-empty-kp-folder" => SqlRuntimeObjectCreateUpgrade.PrepareEmptyKpFolder(conn, tx, target, args[2], upgradeEpoch),
            "--prepare-system-undo-ranges" => SqlRuntimeObjectCreateUpgrade.PrepareSystemUndoRanges(conn,tx,target,args[2],upgradeEpoch,ReadRangeOriginalValues),
            "--prepare-empty-object-trash-ranges" => SqlRuntimeObjectCreateUpgrade.PrepareEmptyObjectTrashRanges(conn,tx,target,args[2],upgradeEpoch,ReadRangeOriginalValues),
            "--prepare-list-issue-range" => SqlRuntimeObjectCreateUpgrade.PrepareAccessListIssueRange(conn,tx,target,args[2],upgradeEpoch,ReadRangeOriginalValues),
            "--enable-list-issue" => SqlRuntimeObjectCreateUpgrade.EnableAccessListIssue(conn,tx,target,args[2],upgradeEpoch),
            "--prepare-supplier-directory-range" => SqlRuntimeObjectCreateUpgrade.PrepareSupplierDirectoryRange(conn,tx,target,args[2],upgradeEpoch,ReadRangeOriginalValues),
            "--enable-supplier-directory-create" => SqlRuntimeObjectCreateUpgrade.EnableSupplierDirectoryCreate(conn,tx,target,args[2],upgradeEpoch),
            "--enable-person-create" => SqlRuntimeObjectCreateUpgrade.EnablePersonCreate(conn,tx,target,args[2],upgradeEpoch),
            "--enable-car-create" => SqlRuntimeObjectCreateUpgrade.EnableCarCreate(conn,tx,target,args[2],upgradeEpoch),
            "--enable-person-reorder" => SqlRuntimeObjectCreateUpgrade.EnablePersonReorder(conn,tx,target,args[2],upgradeEpoch),
            "--enable-car-reorder" => SqlRuntimeObjectCreateUpgrade.EnableCarReorder(conn,tx,target,args[2],upgradeEpoch),
            "--enable-person-delete" => SqlRuntimeObjectCreateUpgrade.EnablePersonDelete(conn,tx,target,args[2],upgradeEpoch),
            "--enable-car-delete" => SqlRuntimeObjectCreateUpgrade.EnableCarDelete(conn,tx,target,args[2],upgradeEpoch),
            "--enable-owned-legal-transfer" => SqlRuntimeObjectCreateUpgrade.EnableOwnedLegalTransfer(conn,tx,target,args[2],upgradeEpoch),
            "--enable-agreement-date" => SqlRuntimeObjectCreateUpgrade.EnableAgreementDate(conn,tx,target,args[2],upgradeEpoch),
            "--prepare-legal-history-ranges" => SqlRuntimeObjectCreateUpgrade.PrepareLegalHistoryRanges(conn,tx,target,args[2],upgradeEpoch,ReadRangeOriginalValues),
            "--enable-letter-draft-create" => SqlRuntimeObjectCreateUpgrade.EnableLetterDraftCreation(conn,tx,target,args[2],upgradeEpoch),
            "--enable-letter-file-append" => SqlRuntimeObjectCreateUpgrade.EnableLetterFileAppend(conn,tx,target,args[2],upgradeEpoch),
            "--enable-empty-object-trash" => SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn,tx,target,args[2],upgradeEpoch,SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind),
            "--prepare-document-lifecycle-ranges" => SqlRuntimeObjectCreateUpgrade.PrepareDocumentLifecycleRanges(conn,tx,target,args[2],upgradeEpoch,ReadRangeOriginalValues),
            "--prepare-letter-ranges" => SqlRuntimeObjectCreateUpgrade.PrepareLetterRanges(conn,tx,target,args[2],upgradeEpoch),
            "--prepare-catalog-purchase" => SqlRuntimeObjectCreateUpgrade.PrepareCatalogPurchase(conn, tx, target, args[2], upgradeEpoch),
            "--enable-object-create" => SqlRuntimeObjectCreateUpgrade.Enable(conn, tx, target, args[2], upgradeEpoch),
            "--enable-procurement-first-receipt" => SqlRuntimeObjectCreateUpgrade.EnableFirstReceipt(conn, tx, target, args[2], upgradeEpoch),
            "--enable-procurement-next-receipt" => SqlRuntimeObjectCreateUpgrade.EnableNextReceipt(conn, tx, target, args[2], upgradeEpoch),
            "--enable-procurement-third-receipt" => SqlRuntimeObjectCreateUpgrade.EnableThirdReceipt(conn, tx, target, args[2], upgradeEpoch),
            "--enable-procurement-object-return" => SqlRuntimeObjectCreateUpgrade.EnableObjectReturn(conn,tx,target,args[2],upgradeEpoch),
            "--enable-shipment-draft-remove" => SqlRuntimeObjectCreateUpgrade.EnableShipmentDraftRemoval(conn,tx,target,args[2],upgradeEpoch),
            "--enable-shipment-draft-add" => SqlRuntimeObjectCreateUpgrade.EnableShipmentDraftAddition(conn,tx,target,args[2],upgradeEpoch),
            "--enable-shipment-draft-qty" => SqlRuntimeObjectCreateUpgrade.EnableShipmentDraftQuantity(conn,tx,target,args[2],upgradeEpoch),
            "--enable-shipment-fix-pair" => SqlRuntimeObjectCreateUpgrade.EnableShipmentFixPair(conn,tx,target,args[2],upgradeEpoch),
            "--prepare-shipment-draft-qty-range" => SqlRuntimeObjectCreateUpgrade.PrepareShipmentDraftQuantityRange(conn,tx,target,args[2],upgradeEpoch,ReadRangeOriginalValues),
            "--enable-person-active" => SqlRuntimeObjectCreateUpgrade.EnablePersonActive(conn,tx,target,args[2],upgradeEpoch),
            "--enable-system-copy" => SqlRuntimeObjectCreateUpgrade.EnableSystemCopy(conn, tx, target, args[2], upgradeEpoch),
            "--enable-rate-transfer" => SqlRuntimeObjectCreateUpgrade.EnableRateTransfer(conn, tx, target, args[2], upgradeEpoch),
            "--enable-area-by-system" => SqlRuntimeObjectCreateUpgrade.EnableAreaBySystem(conn, tx, target, args[2], upgradeEpoch),
            "--enable-empty-dop-trash" => SqlRuntimeObjectCreateUpgrade.EnableEmptyDopTrash(conn, tx, target, args[2], upgradeEpoch),
            "--enable-empty-kp-trash" => SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn, tx, target, args[2], upgradeEpoch, SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind),
            "--enable-populated-kp-trash" => SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn, tx, target, args[2], upgradeEpoch, SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind),
            "--enable-kp-procurement-trash" => SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn, tx, target, args[2], upgradeEpoch, SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind),
            "--enable-kp-legacy-area-trash" => SqlRuntimeObjectCreateUpgrade.EnableKpTrash(conn, tx, target, args[2], upgradeEpoch, SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind),
            "--enable-kp-copy" => SqlRuntimeObjectCreateUpgrade.EnableKpCopy(conn, tx, target, args[2], upgradeEpoch, out kpCopyUndoSchemaEligible),
            "--enable-position-to-section" => SqlRuntimeObjectCreateUpgrade.EnablePositionToSection(conn, tx, target, args[2], upgradeEpoch),
            "--enable-catalog-rename" => SqlRuntimeObjectCreateUpgrade.EnableCatalogRename(conn,tx,target,args[2],upgradeEpoch),
            "--enable-catalog-unused-merge" => SqlRuntimeObjectCreateUpgrade.EnableCatalogUnusedMerge(conn,tx,target,args[2],upgradeEpoch),
            "--enable-catalog-history-merge" => SqlRuntimeObjectCreateUpgrade.EnableCatalogHistoryMerge(conn,tx,target,args[2],upgradeEpoch),
            "--enable-catalog-leaf-merge" => SqlRuntimeObjectCreateUpgrade.EnableCatalogLeafMerge(conn,tx,target,args[2],upgradeEpoch),
            "--enable-catalog-delete" => SqlRuntimeObjectCreateUpgrade.EnableCatalogDelete(conn,tx,target,args[2],upgradeEpoch),
            "--enable-company-contact" => SqlRuntimeObjectCreateUpgrade.EnableCompanyContact(conn,tx,target,args[2],upgradeEpoch),
            "--enable-company-create" => SqlRuntimeObjectCreateUpgrade.EnableCompanyCreate(conn,tx,target,args[2],upgradeEpoch),
            "--enable-company-delete" => SqlRuntimeObjectCreateUpgrade.EnableCompanyDelete(conn,tx,target,args[2],upgradeEpoch),
            "--enable-company-metadata" => SqlRuntimeObjectCreateUpgrade.EnableCompanyMetadata(conn,tx,target,args[2],upgradeEpoch),
            _ => SqlRuntimeObjectCreateUpgrade.EnableDocumentAction(conn, tx, target, args[2], upgradeEpoch,
                kpApplication: operation == "--enable-kp-application")
        };
        if(systemRangesPrepare || documentRangesPrepare || emptyObjectRangesPrepare || listIssueRangePrepare || supplierDirectoryRangePrepare || legalHistoryRangePrepare || shipmentDraftQuantityRangePrepare)
        {
            if(rangeOriginals is null || rangeBefore is null)throw new InvalidOperationException("Missing original values fingerprint.");
            MigrationFingerprint.RequireSame(rangeBefore,MigrationFingerprint.Read(conn,rangeOriginals,transaction:tx),
                shipmentDraftQuantityRangePrepare?"S-01 shipment draft quantity exact range preparation before COMMIT":legalHistoryRangePrepare?"S-01 legal history exact range preparation before COMMIT":supplierDirectoryRangePrepare?"S-01 supplier-directory range preparation before COMMIT":listIssueRangePrepare?"S-01 access-list owner range preparation before COMMIT":emptyObjectRangesPrepare?"S-01 empty folder trash range preparation before COMMIT":documentRangesPrepare?"S-01 document-lifecycle range preparation before COMMIT":"S-01 generated-system range preparation before COMMIT");
        }
        try { tx.Commit(); }
        catch when (prepareAccess || operation is "--prepare-empty-object-trash-ranges" or "--enable-shipment-draft-remove" or "--enable-shipment-draft-add" or "--enable-shipment-draft-qty" or "--enable-shipment-fix-pair" or "--prepare-shipment-draft-qty-range" or "--enable-person-active" or "--prepare-system-undo-ranges" or "--prepare-document-lifecycle-ranges" or "--prepare-letter-ranges" or "--prepare-catalog-purchase" or "--prepare-empty-kp-folder" or "--enable-catalog-rename" or "--enable-catalog-unused-merge" or "--enable-catalog-history-merge" or "--enable-catalog-leaf-merge" or "--enable-catalog-delete" or "--enable-company-contact" or "--enable-company-create" or "--enable-company-delete" or "--enable-company-metadata" or "--enable-rate-transfer" or "--enable-area-by-system" or "--enable-empty-kp-trash" or "--enable-populated-kp-trash" or "--enable-kp-procurement-trash" or "--enable-kp-legacy-area-trash" or "--enable-kp-copy" or "--enable-empty-dop-trash" or "--enable-empty-object-trash" or "--prepare-list-issue-range" or "--enable-list-issue" or "--enable-procurement-next-receipt" or "--enable-procurement-third-receipt" or "--enable-procurement-object-return" or "--enable-letter-draft-create" or "--enable-letter-file-append" or "--prepare-supplier-directory-range" or "--enable-supplier-directory-create" or "--enable-person-create" or "--enable-car-create" or "--enable-owned-legal-transfer" or "--enable-agreement-date" or "--prepare-legal-history-ranges" or "--enable-person-reorder" or "--enable-car-reorder" or "--enable-person-delete" or "--enable-car-delete")
        {
            Console.Error.WriteLine("UNKNOWN_COMMIT_REQUIRES_INSPECTION");
            if (operation is "--enable-shipment-draft-remove" or "--enable-shipment-draft-add" or "--enable-person-active" or "--enable-rate-transfer" or "--enable-area-by-system" or "--enable-empty-kp-trash" or "--enable-populated-kp-trash" or "--enable-kp-procurement-trash" or "--enable-kp-legacy-area-trash" or "--enable-kp-copy" or "--enable-empty-dop-trash" or "--enable-empty-object-trash" or "--enable-list-issue" or "--enable-procurement-next-receipt" or "--enable-procurement-third-receipt" or "--enable-letter-draft-create" or "--enable-letter-file-append")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect the exact deployment with --optional-kinds-status; do not retry an uncertain activation.");
            if (operation == "--prepare-list-issue-range")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --list-issue-range-status; do not retry an uncertain preparation.");
            if (operation=="--prepare-supplier-directory-range")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --supplier-directory-range-status; do not retry an uncertain preparation.");
            if (operation=="--enable-supplier-directory-create")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --supplier-directory-create-status; do not retry an uncertain activation.");
            if (operation=="--enable-person-create")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --person-create-status; do not retry an uncertain activation.");
            if (operation=="--enable-car-create")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --car-create-status; do not retry an uncertain activation.");
            if (operation=="--enable-person-reorder")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --person-reorder-status; do not retry an uncertain activation.");
            if (operation=="--enable-car-reorder")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --car-reorder-status; do not retry an uncertain activation.");
            if (operation=="--enable-person-delete")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --person-delete-status; do not retry an uncertain activation.");
            if (operation=="--enable-car-delete")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --car-delete-status; do not retry an uncertain activation.");
            if(operation=="--enable-shipment-fix-pair")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --shipment-fix-pair-status; do not retry an uncertain activation.");
            if(operation=="--enable-shipment-draft-qty")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --shipment-draft-qty-status; do not retry an uncertain activation.");
            if(operation=="--prepare-shipment-draft-qty-range")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --shipment-draft-qty-range-status; do not retry an uncertain preparation.");
            if (operation=="--enable-owned-legal-transfer")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --owned-legal-transfer-status; do not retry an uncertain activation.");
            if (operation=="--enable-procurement-object-return")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --procurement-object-return-status; do not retry an uncertain activation.");
            if (operation=="--enable-agreement-date")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --agreement-date-status; do not retry an uncertain activation.");
            if(operation=="--prepare-legal-history-ranges")
                Console.Error.WriteLine($"Backup: {backupPath}. Inspect --legal-history-ranges-status; do not retry an uncertain preparation.");
            throw;
        }
        if (prepareAccess)
            Console.WriteLine(JsonSerializer.Serialize(new { Status = "CLIENT_ACCESS_READY_EMPTY_ROLE",
                Role = "gmc_s01_client", target.Database, Backup = backupPath }));
        else if (operation == "--prepare-empty-kp-folder")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "FOLDER_INDEX_CREATED" : "FOLDER_INDEX_PRESENT",
                target.Database, Backup = backupPath }));
        else if(operation=="--prepare-system-undo-ranges")
            Console.WriteLine(JsonSerializer.Serialize(new{Status=added?"SYSTEM_UNDO_RANGES_CREATED":"SYSTEM_UNDO_RANGES_PRESENT",
                target.Database,Backup=backupPath,OriginalValuesVerifiedBeforeCommit=true}));
        else if (operation == "--prepare-list-issue-range")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ACCESS_LIST_RANGE_CREATED" : "ACCESS_LIST_RANGE_PRESENT",
                target.Database, Backup = backupPath, OriginalValuesVerifiedBeforeCommit = true, AdapterActivated = false }));
        else if(operation=="--prepare-shipment-draft-qty-range")
            Console.WriteLine(JsonSerializer.Serialize(new{Status=added?"SHIPMENT_DRAFT_QUANTITY_RANGE_CREATED":"SHIPMENT_DRAFT_QUANTITY_RANGE_PRESENT",
                target.Database,Backup=backupPath,OriginalValuesVerifiedBeforeCommit=true,AdapterActivated=false}));
        else if(operation=="--prepare-legal-history-ranges")
            Console.WriteLine(JsonSerializer.Serialize(new{Status=added?"LEGAL_HISTORY_RANGES_CREATED":"LEGAL_HISTORY_RANGES_PRESENT",
                target.Database,Backup=backupPath,OriginalValuesVerifiedBeforeCommit=true,AdapterActivated=false}));
        else if (operation=="--prepare-supplier-directory-range")
            Console.WriteLine(JsonSerializer.Serialize(new{Status=added?"SUPPLIER_DIRECTORY_RANGE_CREATED":"SUPPLIER_DIRECTORY_RANGE_PRESENT",
                target.Database,Backup=backupPath,OriginalValuesVerifiedBeforeCommit=true,AdapterActivated=false}));
        else if(operation=="--prepare-empty-object-trash-ranges")
            Console.WriteLine(JsonSerializer.Serialize(new{Status=added?"EMPTY_OBJECT_RANGES_CREATED":"EMPTY_OBJECT_RANGES_PRESENT",
                target.Database,Backup=backupPath,OriginalValuesVerifiedBeforeCommit=true}));
        else if(operation=="--prepare-document-lifecycle-ranges")
            Console.WriteLine(JsonSerializer.Serialize(new{Status=added?"DOCUMENT_LIFECYCLE_RANGES_CREATED":"DOCUMENT_LIFECYCLE_RANGES_PRESENT",
                target.Database,Backup=backupPath,OriginalValuesVerifiedBeforeCommit=true}));
        else if (operation=="--prepare-letter-ranges")
            Console.WriteLine(JsonSerializer.Serialize(new{Status=added?"LETTER_RANGES_CREATED":"LETTER_RANGES_PRESENT",
                target.Database,Backup=backupPath,DurableGuidWriterReady=false}));
        else if (operation == "--prepare-catalog-purchase")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "CATALOG_INDEXES_CREATED" : "CATALOG_INDEXES_PRESENT",
                target.Database, Backup = backupPath }));
        else if (operation == "--enable-catalog-rename")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "CATALOG_RENAME_ENABLED" : "CATALOG_RENAME_READY",
                target.Database, Backup = backupPath }));
        else if (operation == "--enable-object-create")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "OBJECT_CREATE_ENABLED" : "OBJECT_CREATE_ALREADY_ENABLED",
                target.Database, Backup = backupPath }));
        else if (operation is "--enable-shipment-draft-remove" or "--enable-person-active" or "--enable-shipment-draft-qty")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeRangesVerifiedBeforeCommit = true, RuntimeStartupVerified = false }));
        else if (operation=="--enable-procurement-object-return")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeRangesVerifiedBeforeCommit=true,GeneratedIdentitySlotVerifiedBeforeCommit=true,
                OwnerGraphVerified=false,RuntimeStartupVerified=false }));
        else if (operation is "--enable-agreement-date")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeDateAndRangesVerifiedBeforeCommit = true, OwnerGraphVerified = false, RuntimeStartupVerified = false }));
        else if (operation is "--enable-person-reorder" or "--enable-car-reorder" or "--enable-person-delete" or "--enable-car-delete")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeShapeVerifiedBeforeCommit = true, RuntimeStartupVerified = false }));
        else if (operation is "--enable-person-create" or "--enable-car-create")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeShapeVerifiedBeforeCommit = true, GeneratedIdentitySlotVerifiedBeforeCommit = true,
                RuntimeStartupVerified = false }));
        else if (operation is "--enable-rate-transfer" or "--enable-shipment-draft-add" or "--enable-list-issue" or "--enable-procurement-next-receipt" or "--enable-procurement-third-receipt" or "--enable-letter-draft-create" or "--enable-letter-file-append" or "--enable-supplier-directory-create" or "--enable-owned-legal-transfer")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeRangesVerifiedBeforeCommit = true, GeneratedIdentitySlotVerifiedBeforeCommit = true,
                RuntimeStartupVerified = false }));
        else if (operation == "--enable-area-by-system")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeRangesVerifiedBeforeCommit = true, GeneratedIdentitySlotVerifiedBeforeCommit = true,
                WholeSystemCreation = "CHECKED_PER_VARIANT", RuntimeStartupVerified = false }));
        else if (operation is "--enable-empty-object-trash" or "--enable-empty-kp-trash" or "--enable-populated-kp-trash" or "--enable-kp-procurement-trash" or "--enable-kp-legacy-area-trash")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeRangesVerifiedBeforeCommit = true, GeneratedIdentitySlotVerifiedBeforeCommit = true,
                RestoreAdapterVerifiedBeforeCommit = true, SafeIncomingSchemaVerifiedBeforeCommit = true,
                RuntimeStartupVerified = false }));
        else if(operation=="--enable-shipment-fix-pair")
            Console.WriteLine(JsonSerializer.Serialize(new{Status=added?"ADAPTER_PAIR_ENABLED":"ADAPTER_PAIR_ALREADY_ENABLED",
                Operation=operation,target.Database,Backup=backupPath,Scope="DATABASE_METADATA_ONLY",
                NativeRangesVerifiedBeforeCommit=true,GeneratedIdentitySlotVerifiedBeforeCommit=true,
                BothLifecycleAdaptersVerifiedBeforeCommit=true,RuntimeStartupVerified=false}));
        else if (operation == "--enable-empty-dop-trash")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_PAIR_ENABLED" : "ADAPTER_PAIR_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeRangesVerifiedBeforeCommit = true, GeneratedIdentitySlotVerifiedBeforeCommit = true,
                BothLifecycleAdaptersVerifiedBeforeCommit = true, SafeIncomingSchemaVerifiedBeforeCommit = true,
                RuntimeStartupVerified = false }));
        else if (operation == "--enable-kp-copy")
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath, Scope = "DATABASE_METADATA_ONLY",
                NativeRangesVerifiedBeforeCommit = true, GeneratedIdentitySlotVerifiedBeforeCommit = true,
                UndoSchemaVerifiedBeforeCommit = kpCopyUndoSchemaEligible, RuntimeStartupVerified = false }));
        else
            Console.WriteLine(JsonSerializer.Serialize(new { Status = added ? "ADAPTER_ENABLED" : "ADAPTER_ALREADY_ENABLED",
                Operation = operation, target.Database, Backup = backupPath }));
        return 0;
    }
    if(args[0]=="--status" || exportLaunch)
    {
        var (installed, installedEpoch, installedVersion) = RuntimeLaunchConfig.ReadInstalled(conn, target, requireExactManifest: exportLaunch);
        bool guidFence = installedVersion == SqlRuntimeSecurity.GuidContractVersion;
        if (exportLaunch)
        {
            RuntimeLaunchConfig.WriteNew(launchPath!, launchConnection!, installed, installedEpoch, installedVersion);
            Console.WriteLine("RUNTIME_LAUNCH_CONFIG_CREATED; DATABASE_METADATA_ONLY; runtime startup not verified.");
            return 0;
        }
        Directory.CreateDirectory(config.EvidenceDirectory);
        var checks=new Dictionary<string,string> {
            ["Identity"]=SqlRuntimeSecurity.IdentityPredicateFor(installedVersion),["ActiveDeployment"]=SqlRuntimeSecurity.ActiveDeploymentPredicate,
            ["RuntimeAdmission"]=SqlRuntimeAdmission.IdentityPredicateFor(installedVersion)
        };
        var sql="SET NOCOUNT ON; DECLARE @nonce nvarchar(32)=N'"+installed+"'; SELECT ORIGINAL_LOGIN() AS actual_login,USER_NAME() AS actual_user; "+
            string.Join(" ",checks.Select(c=>"SELECT CASE WHEN ("+c.Value+") THEN 1 ELSE 0 END AS ["+c.Key+"];"));
        File.WriteAllText(Path.Combine(config.EvidenceDirectory,"runtime-readonly-check.sql"),sql);
        Console.WriteLine(JsonSerializer.Serialize(new{target.Server,target.Database,target.DatabaseGuid,Deployment=installed,Epoch=installedEpoch,ContractVersion=installedVersion,GuidReaderFenceInstalled=guidFence,DurableGuidWriterReady=false}));
        return 0;
    }
    SqlRuntimeInstaller.RequirePristine(conn); SqlRuntimeInstaller.RequireIdle(conn);
    using (var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted))
    {
        var schema = SqlWriteSchemaReview.CaptureRuntimeInstallation(conn, tx, target);
        if(config.PrepareLegacyStorage) schema=SqlRuntimeSchemaPreparation.PlannedShape(schema);
        SqlWriteSchemaReview.RequireRuntimeInstallShape(schema, runtimeOptionsReady: false);
        tx.Commit();
        Console.WriteLine("Exact schema32 structural preflight passed.");
    }
    if (args[0] == "--inspect") return 0;
    var output = Path.GetFullPath(config.EvidenceDirectory);
    Directory.CreateDirectory(output);
    var attempt = Path.Combine(output, "installation-attempt.json");
    // Durable intent before BACKUP/options/DDL. Existing attempts require explicit
    // investigation, including unknown COMMIT; never automatically repeat them.
    var deployment = Guid.NewGuid().ToString("N"); var epoch = Guid.NewGuid();
    using (var file = new FileStream(attempt, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
    {
        JsonSerializer.Serialize(file, new { target.Server, target.Database, target.DatabaseGuid, deployment, epoch,ContractVersion=contractVersion });
        file.Flush(flushToDisk: true);
    }
    var backup = Backup(conn, target, deployment);
    SqlRuntimeInstaller.PrepareOptions(conn, target);
    SqlRuntimeInstaller.Result result;
    var commitAttempted = false;
    try
    {
        using var tx = conn.BeginTransaction(IsolationLevel.ReadCommitted);
        var originals = MigrationFingerprint.Describe(conn, tx);
        var canonical=config.PrepareLegacyStorage?SqlRuntimeSchemaPreparation.CanonicalStorage:null;
        Func<string,string,MigrationFingerprint.Column,int?>? legacy=canonical is null?null:
            (key,type,c)=>SqlRuntimeSchemaPreparation.LegacyCanonicalLength(key,type,c.Type,c.MaxLength,c.Precision,c.Scale,c.Nullable);
        var before = MigrationFingerprint.Read(conn, originals, transaction: tx,canonicalStorage:canonical,canonicalLegacy:legacy);
        result = SqlRuntimeInstaller.Install(conn, tx, target, deployment, epoch,config.PrepareLegacyStorage,contractVersion);
        var allowed = SqlRuntimeInstaller.AddedTables.Select(t => "[dbo].[" + t + "]").ToHashSet(StringComparer.Ordinal);
        MigrationFingerprint.RequireSame(before, MigrationFingerprint.Read(conn, originals, transaction: tx,
            allowedAddedTables: allowed,canonicalStorage:canonical,canonicalLegacy:legacy), "S-01 installation before COMMIT");
        commitAttempted = true;
        tx.Commit();
    }
    catch
    {
        File.WriteAllText(Path.Combine(output,"installation-status.json"), JsonSerializer.Serialize(new {
            Status = commitAttempted ? "UNKNOWN_COMMIT_REQUIRES_INSPECTION" : "ROLLED_BACK_PROTOCOL_OPTIONS_RETAINED",
            backup, deployment, epoch,ContractVersion=contractVersion }));
        throw;
    }
    var evidence = new { Status="INSTALLED_NOT_FUNCTIONALLY_ACCEPTED", target.Server, target.Database, target.DatabaseGuid,
        result.Deployment, result.Epoch, result.Guards, result.Adapters,result.ContractVersion,
        GuidReaderFenceInstalled=result.ContractVersion==SqlRuntimeSecurity.GuidContractVersion,
        LetterDraftKindRegistered=result.ContractVersion==SqlRuntimeSecurity.GuidContractVersion,DurableGuidWriterReady=false,Backup=backup,
        OriginalValuesVerifiedBeforeCommit=true };
    File.WriteAllText(Path.Combine(output,"installation-status.json"), JsonSerializer.Serialize(evidence,
        new JsonSerializerOptions { WriteIndented=true }));
    Console.WriteLine(JsonSerializer.Serialize(evidence));
    return 0;
}
catch (Exception ex)
{
    // Metadata/preflight messages contain no business rows or connection strings.
    // Raw SQL errors may contain unexpected input; retain them locally, no console dump.
    if(args is ["--office-protocol-status" or "--office-protocol-apply" or "--office-protocol-validate-evidence",..])
    {
        Console.Error.WriteLine(ex is SqlException inspectionSql ? $"Office protocol inspection refused: SQL {inspectionSql.Number}." :
            ex is InvalidOperationException ? ex.Message : "Office protocol inspection refused: validate exact approved configuration and local evidence path.");
        return 1;
    }
    if (args is ["--prepare-office-client-access" or "--office-client-access-status" or "--export-office-launch-config", ..])
    {
        Console.Error.WriteLine(ex is SqlException accessSql ? $"Office access refused: SQL {accessSql.Number}." :
            ex is InvalidOperationException ? ex.Message : "Office access refused: validate exact approved configuration and local evidence path.");
        return 1;
    }
    if (args is ["--export-launch-config", ..])
    {
        // Do not echo raw parsing, SQL or filesystem errors from the approved configuration.
        Console.Error.WriteLine(ex is SqlException query ? $"Launch config export refused: SQL {query.Number}." :
            "Launch config export refused: validate the approved local target, installed manifest and new output path.");
        return 1;
    }
    if (ex is SqlException sql)
        Console.Error.WriteLine((args is ["--optional-kinds-status", ..] ? "SQL inspection rejected: " : "SQL installation rejected: ") + sql.Number);
    else Console.Error.WriteLine(ex.Message);
    return 1;
}

static string Backup(SqlConnection conn, SqlRuntimeInstallTarget target, string stamp)
{
    return RuntimeDatabaseBackup.Create(conn,target.Database,()=>target.RequireIdentity(conn),stamp);
}

internal sealed record Configuration(string ConnectionString,string Server,string Database,Guid DatabaseGuid,string EvidenceDirectory,bool PrepareLegacyStorage=false);
