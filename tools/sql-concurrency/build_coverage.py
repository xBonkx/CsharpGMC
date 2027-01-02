"""S-1.03 coverage assignment for the SQL-CONCUR writer inventory.

Joins every inventory owner to exactly one assignment: a profile subtask (.19 reads, .21 legacy
clients, .23-.36 write families) or an explicit justified exclusion. The script refuses to write
when an owner has no rule, when the compact registry is not the same run as inventory.json, or
when no arguments are given, so a new writer cannot disappear into an unnamed remainder.

Kind: W  = SQL write evidence in this owner (ExecuteNonQuery, bulk copy, DML/DDL literal)
      WR = no write SQL itself, but calls a W/WR owner of the same file/type by name
           or a source-reviewed qualified Core writer from the external CLI
      U  = no write evidence resolved; NOT proof of read-only behavior. Cross-type calls,
           generic execution and runtime reachability still require review.
Generic names are never used as sinks: Execute may run reads; Add and Register also belong to
collections, parameters and SqlReadCancellation.Register. A missed wrapper stays visible as U.

Usage: python tools/sql-concurrency/build_coverage.py <inventory.json> <registry.csv> <coverage.csv>
"""
import csv
import fnmatch
import json
import sys
from collections import OrderedDict

READS = "19"
WRITE_EVIDENCE = ("ExecuteNonQuery", "BulkWrite", "SqlWriteLiteralCandidate", "SchemaLiteralCandidate")
GENERIC_SINKS = {"Execute", "Add", "Register"}
# The only reviewed false positives are trace messages. Keep the exception tied
# to the exact owner signature and scanner evidence, not the containing file.
# Line numbers may move; new evidence or a different table requires review.
FALSE_POSITIVE_EVIDENCE = {
    ("src/GmcSmeta.App/UpdateRestartCoordinator.cs",
     "UpdateRestartCoordinator/Tick(object? sender,EventArgs e)"): ("close",),
    ("src/GmcSmeta.App/EstimateView.BulkInsertPreview.cs",
     "EstimateView/RestoreRejectedBulkInsert()"): ("rollback",),
}
# file pattern, owner names (None = whole file), family, owner, extra cross tags of write paths,
# assignment of every row (exclusions and shared mechanism are not write operations).
# Owner-deferred inventory reviewed against the retained 842-row registry.
# Exact signatures, SQL table tokens and evidence (without source line numbers).
# New or changed candidates require review; never exclude by filename prefix.
DEFERRED_EVIDENCE = {
    "src/GmcSmeta.App/PtoSqlSource.cs": {
        "PtoSqlSource/ReadObjects(SqlConnection conn,long? objectId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "PtoSqlSource/SnapshotWithRevision(ObjectChoice obj,PtoContractContext? contract,IReadOnlyDictionary<string,string>? defaults)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "PtoSqlSource/Ks(long contractId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "PtoSqlSource/KsWorks(SqlConnection conn,long contractId,long actId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
    },
    "src/GmcSmeta.Core/Db/SqlServerMetalLegacyImport.cs": {
        "SqlServerMetalLegacyImport/Scalar(SqlConnection conn,SqlTransaction? tx,string sql)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalLegacyImport/Revision(SqlConnection conn,SqlTransaction? tx)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalLegacyImport/ReadHistory(SqlConnection conn,SqlTransaction? tx)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerMetalLegacyImport/Preview()": ("", "BeginTransaction:BeginTransaction"),
        "SqlServerMetalLegacyImport/Lock(SqlConnection conn,SqlTransaction tx)": ("", "CommandConstruction:SqlCommand;SqlExecutionCandidate:EXEC/permissions;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalLegacyImport/field:ImportSchema": ("", "SchemaLiteralCandidate:DDL"),
        "SqlServerMetalLegacyImport/ValidateObjectReferences(SqlConnection conn,SqlTransaction tx,IReadOnlyList<MetalLegacyEntry> rows)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerMetalLegacyImport/InsertMaterial(SqlConnection conn,SqlTransaction tx,string category,string material)": ("dbo.gmc_metal_materials", "CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalLegacyImport/InsertLot(SqlConnection conn,SqlTransaction tx,long materialId,MetalLegacyEntry row,DateTime createdUtc)": ("dbo.gmc_metal_lots", "CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalLegacyImport/InsertMovement(SqlConnection conn,SqlTransaction tx,long materialId,long? lotId,MetalLegacyEntry row,DateTime createdUtc)": ("dbo.gmc_metal_movements", "CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalLegacyImport/InsertProvenance(SqlConnection conn,SqlTransaction tx,MetalLegacyEntry row,long movementId,long? targetLotId,string hash)": ("dbo.gmc_metal_legacy_events", "CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerMetalLegacyImport/Import(string expectedServer,string expectedDatabase,string expectedRevision,string expectedSourceSha256,TimeSpan legacyUtcOffset,bool confirmedByOperator)": ("dbo.gmc_metal_legacy_import", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;RevisionHelper:BumpRevision"),
        "SqlServerMetalLegacyImport/ReadbackOnConnection(SqlConnection conn,SqlTransaction? tx)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
    },
    "src/GmcSmeta.Core/Db/SqlServerMetalWarehouse.Reads.cs": {
        "SqlServerMetalWarehouse/ReadSnapshot(CancellationToken token)": ("", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;CommandConstruction:SqlCommand;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerMetalWarehouse/ReadJournalCore(int page,int pageSize,string search,string category,bool lookAhead,long? beforeId,CancellationToken cancellationToken)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
    },
    "src/GmcSmeta.Core/Db/SqlServerMetalWarehouse.Writes.cs": {
        "SqlServerMetalWarehouse/ReadMaterialEntries(SqlConnection conn,SqlTransaction tx,long materialId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerMetalWarehouse/Post(MetalOperation operation,string expectedRevision)": ("", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalWarehouse/ImportOpening(IReadOnlyList<MetalOpening> records,string sourceName,byte[] originalFile,string expectedRevision)": ("dbo.gmc_metal_opening", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerMetalWarehouse/AddLot(string category,string material,string supplier,string invoice,decimal area,decimal pieces,string expectedRevision)": ("dbo.gmc_metal_lots", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalWarehouse/UpdateLot(long lotId,string expectedRevision,decimal? receiveArea,decimal? receivePieces,string destination)": ("", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerMetalWarehouse/ReadRegister(CancellationToken token)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerMetalWarehouse/SaveRegister(byte[] workbook,long? expectedRevision,string expectedMainRevision)": ("dbo.gmc_metal_register;dbo.gmc_metal_register_history", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
    },
    "src/GmcSmeta.Core/Db/SqlServerMetalWarehouse.cs": {
        "SqlServerMetalWarehouse/field:Schema": ("", "SchemaLiteralCandidate:DDL"),
        "SqlServerMetalWarehouse/EnsureSchema()": ("", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerMetalWarehouse/Lock(SqlConnection conn,SqlTransaction tx,string resource)": ("", "CommandConstruction:SqlCommand;SqlExecutionCandidate:EXEC/permissions;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalWarehouse/FindMaterial(SqlConnection conn,SqlTransaction? tx,string category,string material,bool create)": ("dbo.gmc_metal_materials", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalWarehouse/Append(SqlConnection conn,SqlTransaction tx,long materialId,string kind,long area,int pieces,long reservation,string source,string destination,long? objectId,string objectName,string note,long? lotId,string supplier,string invoice,Guid? operationId)": ("dbo.gmc_metal_movements", "CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalWarehouse/Finish(SqlConnection conn,SqlTransaction tx)": ("", "RevisionHelper:BumpRevision"),
        "SqlServerMetalWarehouse/IsInitialized()": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerMetalWarehouse/Objects()": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerMetalWarehouse/Materials()": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
    },
    "src/GmcSmeta.Core/Db/SqlServerPassports.cs": {
        "SqlServerPassports/Lock(SqlConnection conn,SqlTransaction tx,string resource)": ("", "CommandConstruction:SqlCommand;SqlExecutionCandidate:EXEC/permissions;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerPassports/field:Schema": ("", "SchemaLiteralCandidate:DDL"),
        "SqlServerPassports/EnsureSchema()": ("", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPassports/CheckObject(SqlConnection conn,SqlTransaction tx,long id)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerPassports/List(long objectId,CancellationToken token)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPassports/Get(long objectId,Guid passportId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPassports/Catalogue(CancellationToken token)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPassports/SaveBatch(long objectId,IReadOnlyList<VentPassport> batch)": ("dbo.gmc_passport_equipment_catalog;dbo.gmc_passport_history;dbo.gmc_passports", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPassports/Delete(long objectId,Guid passportId,long expectedRevision)": ("dbo.gmc_passport_history;dbo.gmc_passports", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPassports/RegisterExport(long objectId,ExportInfo export,long expectedRevision)": ("dbo.gmc_passport_exports", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPassports/HasAnyExports()": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerPassports/Exports(long objectId,Guid passportId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
    },
    "src/GmcSmeta.Core/Db/SqlServerPto.cs": {
        "SqlServerPto/Lock(SqlConnection conn,SqlTransaction tx,string resource)": ("", "CommandConstruction:SqlCommand;SqlExecutionCandidate:EXEC/permissions;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerPto/field:Schema": ("", "SchemaLiteralCandidate:DDL"),
        "SqlServerPto/EnsureSchema()": ("", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPto/CheckObject(SqlConnection conn,SqlTransaction tx,long objectId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerPto/Packages(long? objectId,long? contractId,CancellationToken token)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPto/Get(Guid id,long? objectId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPto/SaveCore(PtoPackage p,string? expectedSourceRevision,PtoPackage? copySource)": ("dbo.gmc_pto_history;dbo.gmc_pto_packages", "BeginTransaction:BeginTransaction;RevisionHelper:LockRevision;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPto/Delete(PtoPackage p)": ("dbo.gmc_pto_history;dbo.gmc_pto_packages", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPto/History(Guid id)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPto/Certificates(string query,CancellationToken token)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPto/SaveCertificate(PtoCertificate c)": ("dbo.gmc_pto_certificates", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPto/ReadObjectProfile(long id)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPto/SaveObjectProfile(long id,Dictionary<string,string> profile,long expectedRevision)": ("dbo.gmc_pto_object_profiles", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPto/RegisterRelease(PtoReleaseRecord release,long expectedRevision)": ("dbo.gmc_pto_releases", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
        "SqlServerPto/Releases(Guid packageId)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
    },
    "src/GmcSmeta.Core/Db/SqlServerPtoBackup.cs": {
        "SqlServerPtoBackup/Export(string connection)": ("", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
        "SqlServerPtoBackup/CheckEmpty(SqlConnection conn,SqlTransaction tx)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar"),
        "SqlServerPtoBackup/Import(string connection,PtoSqlSnapshot snapshot)": ("dbo.gmc_pto_certificates;dbo.gmc_pto_history;dbo.gmc_pto_object_profiles;dbo.gmc_pto_packages;dbo.gmc_pto_releases", "BeginTransaction:BeginTransaction;CommandConstruction:SqlCommand;SqlExecutionCandidate:EXEC/permissions;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteScalar;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery;CommandConstruction:SqlCommand;SqlWriteLiteralCandidate:DML;ExecuteNonQuery:ExecuteNonQuery"),
    },
    "src/GmcSmeta.Core/Db/SqlServerPtoContractContext.cs": {
        "SqlServerPtoContractContext/Read(SqlConnection conn,long? objectId,long? contractId,CancellationToken token)": ("", "CommandConstruction:SqlCommand;ExecuteScalarOrReader:ExecuteReader"),
    },
}

RULES = [
    # Justified exclusions.
    ("tools/sql-migrations/*", None, "schema-migration", "X-SCHEMA", "", "X-SCHEMA"),
    ("tools/*", None, "tooling", "X-TOOL", "", "X-TOOL"),
    ("src/GmcSmeta.App/UpdateRestartCoordinator.cs", {"Tick"}, "no-sql", "X-FALSEPOSITIVE", "", "X-FALSEPOSITIVE"),
    ("src/GmcSmeta.App/EstimateView.BulkInsertPreview.cs", {"RestoreRejectedBulkInsert"}, "no-sql", "X-FALSEPOSITIVE", "", "X-FALSEPOSITIVE"),

    # Shared protocol mechanism, owned by S-1.07-.22 rather than by one write family.
    ("src/GmcSmeta.Core/Db/SqlWriteExecutor.cs", None, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWritePreparation.cs", None, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWriteProtocolAdmission.cs", None, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWriteProtocolSchema.cs", None, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWriteReceiptStore.cs", None, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWriteScopeLocks.cs", None, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWriteNotificationFeed.cs", None, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlDmlCount.cs", None, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    # R50: exact owners added by the refreshed inventory; preserve fail-closed lookup.
    ("src/GmcSmeta.Core/Db/SqlActAdjustmentCommand.cs", {"ReadNative"}, "acts", "32", "26", None),
    ("src/GmcSmeta.Core/Db/SqlActExtraCommand.cs", {"CreatedId", "Read", "ReadDeletionCascade"}, "acts", "32", "", None),
    ("src/GmcSmeta.Core/Db/SqlActLifecycleCommand.cs", {"Apply", "ReadCreatedId", "ReadIdentity"}, "acts", "32", "", None),
    ("src/GmcSmeta.Core/Db/SqlActPropertiesCommand.cs", {"ReadNative"}, "acts", "32", "", None),
    ("src/GmcSmeta.Core/Db/SqlActQuantityCommand.cs", {"Apply", "ReadRows"}, "acts", "32", "26", None),
    ("src/GmcSmeta.Core/Db/SqlAttachmentRegisterCommand.cs", {"Apply", "Validate"}, "files-technical", "35", "33", None),
    # R50.05: new owned import and file metadata paths, reviewed by exact owner.
    # A wrapper without direct SQL evidence is still U, not proof of read-only.
    ("src/GmcSmeta.Core/Db/SqlExcelAppendCommand.cs", {"ReadOriginal", "RequireIndependent", "ExistingDigest", "ImportedDigest", "DigestRows", "Apply", "ReadAddedIds", "WriteMarker", "ReadMarker", "ReadReceiptValues"}, "import", "34", "29", None),
    ("src/GmcSmeta.Core/Db/SqlAttachmentMetadataCommand.cs", {"Validate", "Apply"}, "files-technical", "35", "33", None),
    ("src/GmcSmeta.Core/Db/SqlAgreementPdfRegisterCommand.cs", {"Validate", "Apply"}, "files-technical", "35", "33", None),
    ("src/GmcSmeta.Core/Db/SqlContractDiscountCommand.cs", {"Read", "ReadRates"}, "acts", "32", "26", None),
    ("src/GmcSmeta.Core/Db/SqlRootPositionInsertCommand.cs", {"Read", "ReadCreatedId", "RemoveExactOwnRoot", "ReadRemovedId"}, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlEmptyObjectAgreementCreate.cs", {"Apply", "VerifyCreated"}, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlOwnedEmptyAgreementCreate.cs", {"Apply", "Read", "ReadCreatedId"}, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlKsGroupCommand.cs", {"Read"}, "acts", "32", "33", None),
    ("src/GmcSmeta.Core/Db/SqlSchema32NoteCommand.cs", {"CaptureOwned"}, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCompare.cs", {"CompareOwnedSchema32"}, "reads", "19", "", None),
    ("src/GmcSmeta.Core/Db/SqlStageAllocationCommand.cs", {"Read", "ReadSourceIds"}, "stages", "31", "", None),
    ("src/GmcSmeta.Core/Db/SqlStageCreationCommand.cs", {"Read", "ReadCreatedId", "ReadRestDigest"}, "stages", "31", "", None),
    ("src/GmcSmeta.Core/Db/SqlStageDeleteCommand.cs", {"ReadReceiptValues"}, "stages", "31", "35", None),
    ("src/GmcSmeta.Core/Db/SqlStageRenameCommand.cs", {"Read"}, "stages", "31", "", None),
    ("src/GmcSmeta.Core/Db/SqlStageRestoreCommand.cs", {"Read", "ReadRestoredId", "ReadSnapshotSmr"}, "stages", "31", "35", None),
    ("src/GmcSmeta.Core/Db/SqlStageTargetCommand.cs", {"ReadNative"}, "stages", "31", "", None),
    ("src/GmcSmeta.Core/Db/SqlStandaloneTrashRestoreCommand.cs", {"Read", "ReadRestoredId"}, "files-technical", "35", "", None),
    ("src/GmcSmeta.Core/Db/SqlTrashForgetCommand.cs", {"ReadReceiptValues"}, "files-technical", "35", "", None),
    ("src/GmcSmeta.Core/Db/SqlWriteClientAdmission.cs", {"RequireLegacyWorkspace"}, "legacy-admission", "21", "", "21"),
    ("src/GmcSmeta.Core/Db/SqlWriteClientAdmission.cs", {"RequireOwnedFixture"}, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWriteProtocolFixtureInstaller.cs", {"InstallCore"}, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWriteProtocolFreeze.cs", {"FreezeCore"}, "protocol", "X-MECHANISM", "", "X-MECHANISM"),
    ("src/GmcSmeta.Core/Db/SqlWriteSchemaReview.cs", {"CaptureCore", "CaptureOwned", "CaptureRestoredReviewCopy"}, "schema-review", "X-MECHANISM", "", "X-MECHANISM"),
    # Owner-level overrides inside files that serve several families.
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.cs", {"SaveCell", "SaveCellCore", "SetWorkPrice"}, "cells", "23", "", None),
    # Shared act recalculation: called from nine files of several families; the data belongs to acts.
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.cs", {"SyncActWork"}, "acts", "32", "23", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.cs", {"TouchedUnsignedActs"}, "acts", "32", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.cs", {"Open", "OpenAsync", "Revision", "RevisionAsync"}, "reads", READS, "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.cs", {"AddPositionCore"}, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerEditorOps.cs", {"ClearFormula"}, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerEditorOps.cs", {"PositionsToSections"}, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerEditorOps.cs", {"ApplyDiscount"}, "acts", "32", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerSectionActions.cs", {"MovePositionToSection"}, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.DragDrop.cs", {"DragSectionCore"}, "sections", "30", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerProcurement.cs", {"DeleteMovement"}, "procurement-group", "28", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostOperations*.cs", {"SetSupplierBatch"}, "procurement-direct", "27", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostOperations*.cs", {"ClearMaterialCells", "MarkupMaterials", "FillPurchaseFromCatalog"}, "materials", "24", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostOperations*.cs", {"SaveTransport"}, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostSummary*.cs", {"SetSupplierWithRevision"}, "procurement-direct", "27", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostSummary*.cs", {"ApplySmrMarkupWithRevision", "ApplySmrMarkupBatch", "TransferSmrToSystemsWithOutcome"}, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerLetters.cs", {"EnsureSchema", "field:Schema"}, "cards", "35", "22", None),
    ("src/GmcSmeta.Core/Db/SqlServerPeopleAccess*.cs", {"Import", "Bulk"}, "cards", "33", "34", None),
    # File-level families. The family owns its write paths, their readback and its reads.
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.SpecialColumns.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerEditorOps.cs", None, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerPriceLike.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlNoteWriteSql.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlPurchasePriceWriteSql.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlPlainPositionRead.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlPositionFeedBootstrap.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlNoteWriteBaseline.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlPurchasePriceOriginal.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.App/GridEditInteraction.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.AreaCollapse.cs", None, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.DragDrop.cs", None, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.Indent.cs", None, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerPositions*.cs", None, "structure", "29", "", None),
    ("src/GmcSmeta.Core/Db/SqlPositionCopy.cs", None, "structure", "29", "30;33", None),
    ("src/GmcSmeta.Core/Db/SqlServerSections.cs", None, "sections", "30", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerSectionActions.cs", None, "sections", "30", "", None),
    ("src/GmcSmeta.Core/Db/SqlSectionRenameCommand.cs", None, "sections", "30", "", None),
    ("src/GmcSmeta.Core/Db/SqlSectionOrderCommand.cs", None, "sections", "30", "29", None),
    ("src/GmcSmeta.Core/Db/SqlPositionOrderCommand.cs", None, "structure", "29", "30", None),
    ("src/GmcSmeta.Core/Db/SqlScopedOrderWrite.cs", None, "structure", "29", "30", None),
    ("src/GmcSmeta.Core/Db/SqlActChargeCommand.cs", None, "acts", "32", "26", None),
    ("src/GmcSmeta.Core/Db/SqlServerSystemCopy.cs", None, "sections", "30", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerStages*.cs", None, "stages", "31", "", None),
    ("src/GmcSmeta.Core/Db/StageExistingRowReader.cs", None, "stages", "31", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerActs*.cs", None, "acts", "32", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerKs*.cs", None, "acts", "32", "", None),
    ("src/GmcSmeta.App/ActsEditorView*.cs", None, "acts", "32", "", None),
    ("src/GmcSmeta.App/MainWindow.ContractExport.cs", None, "acts", "32", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerShipments.cs", None, "procurement-group", "28", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerShipmentPrintData.cs", None, "procurement-group", "28", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerProcurement.Movements.cs", None, "procurement-group", "28", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerProcurement.Extras.cs", None, "procurement-group", "28", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerProcurement.BulkExtras.cs", None, "procurement-group", "28", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerProcurement.SheetImport.cs", None, "procurement-group", "28", "34", None),
    ("src/GmcSmeta.Core/Db/SqlServerProcurement*.cs", None, "procurement-direct", "27", "", None),
    ("src/GmcSmeta.Core/Db/ProcurementRequestPlanner*.cs", None, "procurement-direct", "27", "", None),
    ("src/GmcSmeta.Core/Db/SqlProcurementFieldOriginal.cs", None, "procurement-direct", "27", "", None),
    ("src/GmcSmeta.Core/Db/SqlProcurementFieldSql.cs", None, "procurement-direct", "27", "", None),
    ("src/GmcSmeta.Core/Db/SqlSupplierChoice.cs", None, "procurement-direct", "27", "", None),
    ("src/GmcSmeta.App/ProcurementPane.xaml.cs", None, "procurement-direct", "27", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostSummary.Materials.cs", None, "materials", "24", "", None),
    ("src/GmcSmeta.Core/Db/SqlCostGroupOriginal.cs", None, "materials", "24", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostSummary*.cs", None, "summary", "25", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostOperations*.cs", None, "summary", "25", "", None),
    ("src/GmcSmeta.App/CostSummaryPane.xaml.cs", None, "summary", "25", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCostTotals.cs", None, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerSmrExpenses.cs", None, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerSmrMode.cs", None, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Db/SqlSmrModeCommand.cs", None, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Db/SqlSystemSmrTransfer.cs", None, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Db/SqlTotalsArticleCommand.cs", None, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerWorkspace*.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerAgreements.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerLetters*.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerCatalog.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerPeopleAccess*.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerRateTransfer.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerSuppliers.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerKpRequisites.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerWorkspaceNavigation.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDirector.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.App/LetterEditorWindow.xaml.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.App/RateTransferDialog.xaml.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerExcel*.cs", None, "import", "34", "29", None),
    ("src/GmcSmeta.Core/Db/SqlServerPaste.cs", None, "import", "34", "29", None),
    ("src/GmcSmeta.Core/Db/SqlServerNumericPaste.cs", None, "import", "34", "23", None),
    ("src/GmcSmeta.Core/Db/SqlServerGroupEdit.cs", None, "import", "34", "23", None),
    ("src/GmcSmeta.Core/Db/SqlServerSpecUpdate.cs", None, "import", "34", "29", None),
    ("src/GmcSmeta.Core/Db/SqlServerSummaryExcel.Apply.cs", None, "import", "34", "25", None),
    ("src/GmcSmeta.App/MainWindow.ExcelImport.cs", None, "import", "34", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerAttachments.cs", None, "files-technical", "35", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerAgreementFiles.cs", None, "files-technical", "35", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerTrash*.cs", None, "files-technical", "35", "", None),
    ("src/GmcSmeta.Core/Db/TrashExternalDependencies.cs", None, "files-technical", "35", "", None),
    ("src/GmcSmeta.Core/Db/TrashRestoreReconciliation.cs", None, "files-technical", "35", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerUndo*.cs", None, "undo", "36", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerHistory.cs", None, "undo", "36", "", None),
    ("src/GmcSmeta.Core/Db/SqlServerDatabase.SnapshotRead.cs", None, "undo", "36", "", None),
    # The product CLI is a separate legacy client: its live checks reach Core writers (.21),
    # the bench writes positions and systems itself.
    ("src/GmcSmeta.Cli/SqlLive.cs", None, "cli", "21", "", "21"),
    ("src/GmcSmeta.Cli/*", None, "cli", "29", "21", None),
    # Read-only helpers and projections of the read scope.
    ("src/GmcSmeta.Core/Db/EstimateMutationScope.cs", None, "reads", READS, "", None),
    ("src/GmcSmeta.Core/Db/MigrationFinanceSnapshot.cs", None, "reads", READS, "", None),
    ("src/GmcSmeta.Core/Db/RemoteSqlProfiles.cs", None, "reads", READS, "", None),
    ("src/GmcSmeta.Core/Db/SqlReadCancellation.cs", None, "reads", READS, "", None),
    ("src/GmcSmeta.Core/Isolation/*", None, "reads", READS, "", None),
    ("src/GmcSmeta.Core/Domain/Estimate*.cs", None, "cells", "23", "", None),
    ("src/GmcSmeta.Core/Domain/Finance*.cs", None, "acts", "32", "", None),
    ("src/GmcSmeta.Core/Domain/TagRules.cs", None, "cards", "33", "", None),
    ("src/GmcSmeta.Core/Domain/Totals.cs", None, "totals", "26", "", None),
    ("src/GmcSmeta.Core/Domain/Workspace.cs", None, "cards", "33", "", None),
]


def owner_name(owner):
    head = owner.split("(")[0]
    return head if head.startswith(("local:", "field:", "<")) else head.rsplit("/", 1)[-1]


def owner_type(owner):
    head = owner.split("(")[0]
    return None if head.startswith(("local:", "field:", "<")) else head.rsplit("/", 1)[0]


def has_write_evidence(method):
    return any(item["Kind"] in WRITE_EVIDENCE for item in method["Evidence"])


def has_reviewed_cli_delegation(method):
    return (method["File"] in ("src/GmcSmeta.Cli/SqlLive.cs", "src/GmcSmeta.Cli/Bench.cs")
            and any(item["Kind"] == "ReviewedCliWriterCall" for item in method["Evidence"]))


def write_paths(methods):
    """Direct write evidence, reviewed CLI delegation, and same-file/type wrappers."""
    reached = {index for index, method in enumerate(methods)
               if has_write_evidence(method) or has_reviewed_cli_delegation(method)}
    sinks = {}
    for index in reached:
        method = methods[index]
        if owner_name(method["Owner"]) not in GENERIC_SINKS:
            sinks.setdefault(owner_name(method["Owner"]), set()).add((method["File"], owner_type(method["Owner"])))
    changed = True
    while changed:
        changed = False
        for index, method in enumerate(methods):
            if index in reached:
                continue
            kind = owner_type(method["Owner"])
            for call in method.get("Calls") or []:
                if any(path == method["File"] or kind is not None and kind == owner
                       for path, owner in sinks.get(call, ())):
                    reached.add(index)
                    if owner_name(method["Owner"]) not in GENERIC_SINKS:
                        sinks.setdefault(owner_name(method["Owner"]), set()).add((method["File"], kind))
                    changed = True
                    break
    return reached


def rule_for(method):
    if method["File"] in DEFERRED_EVIDENCE:
        if method["Owner"] in DEFERRED_EVIDENCE[method["File"]]:
            return "deferred", "X-DEFERRED", "", "X-DEFERRED"
        return None  # a new method in a retained file is not reviewed
    for pattern, owners, family, owner, cross, every in RULES:
        if fnmatch.fnmatchcase(method["File"], pattern) and (
                owners is None or owner_name(method["Owner"]) in owners):
            return family, owner, cross, every
    return None


def matches_deferred(method):
    expected = DEFERRED_EVIDENCE.get(method["File"], {}).get(method["Owner"])
    return expected == (";".join(method["DirectTables"]),
                        ";".join("%s:%s" % (e["Kind"], e["Name"]) for e in method["Evidence"]))


def matches_false_positive(method):
    expected_tables = FALSE_POSITIVE_EVIDENCE.get((method["File"], method["Owner"]))
    return (expected_tables is not None
            and tuple(method["DirectTables"]) == expected_tables
            and [(item["Kind"], item["Name"]) for item in method["Evidence"]]
                == [("SqlWriteLiteralCandidate", "DML")])


def main(inventory_path, registry_path, output_path, *, complete_inventory=True):
    with open(inventory_path, encoding="utf-8-sig") as source:
        inventory = json.load(source)
    methods = inventory["Methods"]
    # CLI always uses a full analyzer report. Small in-memory test fixtures
    # explicitly opt out of the presence check, never of evidence matching.
    if complete_inventory and (inventory.get("FormatVersion") != 1
            or not isinstance(inventory.get("Diagnostics"), list)
            or any(item["Kind"] != "DisabledPreprocessorText" for item in inventory["Diagnostics"])):
        print("Coverage refused: a complete successful analyzer report is required.")
        return 1
    with open(registry_path, encoding="utf-8-sig", newline="") as source:
        registry = list(csv.DictReader(source))
    identity = lambda item: (item["File"], item["Owner"], str(item["Line"]))
    if len({identity(method) for method in methods}) != len(methods):
        print("Coverage refused: duplicate inventory owners.")
        return 1
    def compact(method):
        return {"File": method["File"], "Owner": method["Owner"], "Line": str(method["Line"]),
                "Access": method["Access"], "Category": method["Category"],
                "DirectTables": ";".join(method["DirectTables"]),
                "Evidence": ";".join("%s:%s:%s" % (e["Line"], e["Kind"], e["Name"]) for e in method["Evidence"])}
    if [compact(method) for method in methods] != registry:
        print("Coverage refused: the compact registry is not the same inventory run as inventory.json.")
        return 1
    rules = [rule_for(method) for method in methods]
    unassigned = sorted({(method["File"], owner_name(method["Owner"])) for method, rule in zip(methods, rules) if rule is None})
    if unassigned:
        for path, owner in unassigned:
            print("UNASSIGNED %s :: %s" % (path, owner))
        print("Coverage refused: %d inventory owners have no rule." % len(unassigned))
        return 1
    changed_deferred = [method for method, rule in zip(methods, rules)
                        if rule[3] == "X-DEFERRED" and not matches_deferred(method)]
    if changed_deferred:
        for method in changed_deferred:
            print("REVIEW DEFERRED %s :: %s" % (method["File"], method["Owner"]))
        print("Coverage refused: reviewed deferred SQL evidence changed.")
        return 1
    changed_exclusions = [method for method, rule in zip(methods, rules)
                          if rule[3] == "X-FALSEPOSITIVE" and not matches_false_positive(method)]
    if changed_exclusions:
        for method in changed_exclusions:
            print("REVIEW FALSE POSITIVE %s :: %s" % (method["File"], method["Owner"]))
        print("Coverage refused: reviewed false-positive evidence changed.")
        return 1
    # The compact registry and JSON can agree while BOTH omit an excluded
    # owner. Check exact reviewed identities in both directions. A genuinely
    # removed method needs explicit re-review, not a silently smaller report.
    expected = {(file, owner) for file, owners in DEFERRED_EVIDENCE.items()
                for owner in owners} | set(FALSE_POSITIVE_EVIDENCE)
    reviewed = [(method["File"], method["Owner"]) for method, rule in zip(methods, rules)
                if rule[3] in ("X-DEFERRED", "X-FALSEPOSITIVE")]
    missing = expected - set(reviewed)
    if len(reviewed) != len(set(reviewed)) or (complete_inventory and missing):
        for file, owner in sorted(missing if complete_inventory else ()):
            print("MISSING REVIEWED EXCLUSION %s :: %s" % (file, owner))
        print("Coverage refused: reviewed exclusions missing or duplicated.")
        return 1
    writes = write_paths(methods)
    fields = ["File", "Owner", "Line", "Category", "Kind", "Family", "Assignment", "Cross"]
    summary = OrderedDict()
    with open(output_path, "w", encoding="utf-8", newline="") as target:
        writer = csv.DictWriter(target, fieldnames=fields, lineterminator="\n")
        writer.writeheader()
        for index, (method, (family, owner, cross, every)) in enumerate(zip(methods, rules)):
            kind = "W" if has_write_evidence(method) else "WR" if index in writes else "U"
            if every is not None:
                assignment, tags = every, ""
            else:
                assignment = owner
                # Every write path is also bound to scoped readback (.19) and Undo/Redo completeness (.36).
                tags = "19;36" + (";" + cross if cross else "") if kind != "U" else (READS if owner != READS else "")
            writer.writerow({"File": method["File"], "Owner": method["Owner"], "Line": method["Line"],
                             "Category": method["Category"], "Kind": kind, "Family": family,
                             "Assignment": assignment, "Cross": tags})
            entry = summary.setdefault(assignment, {"W": 0, "WR": 0, "U": 0, "files": set(), "families": set()})
            entry[kind] += 1
            entry["files"].add(method["File"])
            entry["families"].add(family)
    print("Assignment    W  WR   U  Files  Families")
    for assignment, entry in sorted(summary.items(), key=lambda item: (len(item[0]), item[0])):
        print("%-12s %3d %3d %3d %6d  %s" % (assignment, entry["W"], entry["WR"], entry["U"],
                                              len(entry["files"]), ",".join(sorted(entry["families"]))))
    total = {kind: sum(entry[kind] for entry in summary.values()) for kind in ("W", "WR", "U")}
    print("Rows=%d write SQL=%d wrappers of writes=%d unresolved=%d" % (len(methods), total["W"], total["WR"], total["U"]))
    return 0


if __name__ == "__main__":
    if len(sys.argv) != 4:
        print(__doc__)
        sys.exit(2)
    sys.exit(main(sys.argv[1], sys.argv[2], sys.argv[3]))
