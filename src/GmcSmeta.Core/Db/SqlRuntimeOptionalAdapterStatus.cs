using System.Data;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Db;

/// <summary>Metadata-only inspection of independent, optional capability extensions.</summary>
internal static class SqlRuntimeOptionalAdapterStatus
{
    internal sealed record Capability(string Kind, bool RequiresGeneratedIdentity);
    internal sealed record Entry(string Kind, string Status, string Reason, bool TypedAdapterRegistered)
    {
        public string DeploymentEvidence => (Status, Reason) switch
        {
            ("READY", _) => "ENABLED_METADATA_ONLY",
            ("MISSING", _) when TypedAdapterRegistered => "CODE_ONLY_NOT_INSTALLED",
            (_, "DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED" or "SNAPSHOT_OR_PROTOCOL_METADATA_UNAVAILABLE") => "NOT_ASSESSED",
            _ => "BLOCKED"
        };
    }

    // Administrative status is not authority to execute an operation. The
    // normal client verifies its own runtime admission and enabled server row.
    internal const string LiveActivation = "REQUIRES_ADMITTED_RUNTIME_CAPABILITY";

    internal static IReadOnlyList<Capability> Kinds { get; } = Array.AsReadOnly<Capability>(
    [
        new("fixture32_kp_copy", true),
        new("fixture32_kp_rate_transfer", false),
        new("fixture32_area_by_system", true),
        new("fixture32_empty_kp_to_trash", true),
        new(SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind, true),
        new(SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind, true),
        new(SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind, true),
        new(SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind, false),
        new(SqlCarActiveCommand.PersonFixtureKind, false),
        new(SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind,true),
        new(SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind, true),
        new(SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind, true),
        new(SqlServerShipments.OwnedShipmentAddRows.FixtureKind,true),
        new(SqlAccessListIssueCommand.FixtureKind,true),
        new(SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind,true),
        new(SqlServerLetters.DraftCreateCommand.FixtureKind,true),
        new(SqlSupplierDirectoryCreateCommand.FixtureKind,true),
        new(SqlPersonCreateCommand.FixtureKind,true),
        new(SqlCarCreateCommand.FixtureKind,true),
        new(SqlServerProcurement.OwnedFirstReceipt.FixtureKind,true),
        new(SqlServerLetters.DraftCommand.FileAppendFixtureKind,true),
        new(SqlDirectoryReorderCommand.PersonFixtureKind,false),
        new(SqlDirectoryReorderCommand.FixtureKind,false),
        new(SqlPersonDeleteCommand.FixtureKind,false),
        new(SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind,true),
        new(SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind,false),
        new(SqlCarDeleteCommand.FixtureKind,false),
        new(SqlShipmentFixAdmission.FixKind,true),
        new(SqlShipmentFixAdmission.UnfixKind,true)
    ]);

    // Separate opt-in inspection; the reviewed 18-kind office inventory and
    // its order remain unchanged. This is not an office cutover capability.
    internal static Capability OwnedLegalTransferCapability { get; } =
        new(SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind, true);

    // Date uses the existing legal identity; it allocates no new native ID.
    internal static Capability AgreementDateCapability { get; } =
        new(SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind, false);

    // Standalone return is independently opted in; do not extend the office or
    // generic reviewed inventory, or equate metadata with a live eligible issue.
    internal static Capability ObjectReturnCapability { get; } =
        new(SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind,true);

    internal static (string Deployment, Guid Epoch) ParseBinding(string deployment, string epoch)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) ||
            !SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(epoch))
            throw new InvalidOperationException("Use the existing exact deployment and epoch (N format).");
        return (deployment, Guid.ParseExact(epoch, "N"));
    }

    private sealed record Inspection(Entry[] Entries, bool GeneratedIdentitySlotVerified, bool OwnedLegalTransferNativeShapeVerified,
        bool ShipmentFixNativeShapeVerified=false,string? ShipmentFixNativeBlocker=null,bool AgreementDateNativeShapeVerified=false,bool ObjectReturnNativeShapeVerified=false);
    internal sealed record ShipmentFixPairReadiness(Entry[] Kinds,bool GeneratedIdentitySlotVerified,bool NativeRangesVerified,string? NativeBlocker);
    internal sealed record OwnedLegalTransferReadiness(Entry Capability, bool GeneratedIdentitySlotVerified, bool NativeMembershipAndRangesVerified);
    internal sealed record AgreementDateReadiness(Entry Capability,bool NativeDateAndRangesVerified);

    internal sealed record ObjectReturnReadiness(Entry Capability,bool GeneratedIdentitySlotVerified,bool NativeRangesVerified);

    internal static Entry[] Read(SqlRuntimeInstallTarget target, string deployment, Guid epoch) =>
        Read(target, deployment, epoch, Kinds).Entries;

    internal static OwnedLegalTransferReadiness ReadOwnedLegalTransfer(SqlRuntimeInstallTarget target, string deployment, Guid epoch)
    {
        var proof=Read(target, deployment, epoch, [OwnedLegalTransferCapability]);
        return new(proof.Entries.Single(),proof.GeneratedIdentitySlotVerified,proof.OwnedLegalTransferNativeShapeVerified);
    }

    internal static AgreementDateReadiness ReadAgreementDate(SqlRuntimeInstallTarget target,string deployment,Guid epoch)
    {
        var proof=Read(target,deployment,epoch,[AgreementDateCapability]);
        return new(proof.Entries.Single(),proof.AgreementDateNativeShapeVerified);
    }

    internal static ObjectReturnReadiness ReadObjectReturn(SqlRuntimeInstallTarget target,string deployment,Guid epoch)
    {
        var proof=Read(target,deployment,epoch,[ObjectReturnCapability]);
        return new(proof.Entries.Single(),proof.GeneratedIdentitySlotVerified,proof.ObjectReturnNativeShapeVerified);
    }

    internal static ShipmentFixPairReadiness ReadShipmentFixPair(SqlRuntimeInstallTarget target,string deployment,Guid epoch)
    {
        var proof=Read(target,deployment,epoch,Kinds.Where(capability=>SqlShipmentFixAdmission.IsKind(capability.Kind)).ToArray());
        return new(proof.Entries,proof.GeneratedIdentitySlotVerified,proof.ShipmentFixNativeShapeVerified,proof.ShipmentFixNativeBlocker);
    }

    private static bool TypedRegistered(Capability capability) =>
        SqlWriteProtocolAdmission.IsFixture32Kind(capability.Kind) &&
        (capability != OwnedLegalTransferCapability && capability != ObjectReturnCapability && !SqlShipmentFixAdmission.IsKind(capability.Kind) || SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(capability.Kind));

    private static Inspection Read(SqlRuntimeInstallTarget target, string deployment, Guid epoch,
        IReadOnlyList<Capability> capabilities)
    {
        if (!SqlWriteClientAdmission.IsCanonicalOwnedFixtureNonce(deployment) || epoch == Guid.Empty)
            throw new InvalidOperationException("Use the existing exact deployment and epoch (N format).");
        // Same target/Windows/verified-TLS policy as other administrative inspections.
        using var conn = new SqlConnection(target.ConnectionString);
        conn.Open();
        target.RequireIdentity(conn);
        try
        {
            return ReadSnapshot(conn, target, deployment, epoch, capabilities);
        }
        catch (SqlException error) when (error.Number is 207 or 208 or 3952)
        {
            // Missing/malformed protocol catalog or Snapshot OFF. No repair and no fallback.
            return new(capabilities.Select(kind => new Entry(kind.Kind, "INCOMPATIBLE", "SNAPSHOT_OR_PROTOCOL_METADATA_UNAVAILABLE",
                TypedRegistered(kind))).ToArray(),false,false);
        }
    }

    private static Inspection ReadSnapshot(SqlConnection conn, SqlRuntimeInstallTarget target, string deployment, Guid epoch,
        IReadOnlyList<Capability> capabilities)
    {
        using var tx = conn.BeginTransaction(IsolationLevel.Snapshot);
        var proof=InspectCore(conn,tx,target,deployment,epoch,capabilities);
        tx.Commit(); // closes the read-only Snapshot; nothing was installed/enabled.
        return proof;
    }

    // The reviewed office cutover also uses this exact native status inside
    // its already-held transaction. This helper never owns COMMIT or activation.
    internal static Entry[] Inspect(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch, IReadOnlyList<Capability> capabilities) =>
        InspectCore(conn,tx,target,deployment,epoch,capabilities).Entries;

    private static Inspection InspectCore(SqlConnection conn, SqlTransaction tx, SqlRuntimeInstallTarget target,
        string deployment, Guid epoch, IReadOnlyList<Capability> capabilities)
    {
        bool standaloneTransfer = capabilities.Count == 1 && capabilities[0] == OwnedLegalTransferCapability;
        bool standaloneDate = capabilities.Count == 1 && capabilities[0] == AgreementDateCapability;
        bool standaloneReturn = capabilities.Count == 1 && capabilities[0] == ObjectReturnCapability;
        if(!ReferenceEquals(tx.Connection,conn) || capabilities.Count==0 ||
            capabilities.Distinct().Count()!=capabilities.Count ||
            (!standaloneTransfer && !standaloneDate && !standaloneReturn && capabilities.Any(kind=>!Kinds.Contains(kind))))
            throw new ArgumentException("Expected a distinct reviewed optional capability inventory.");
        target.RequireIdentity(conn, tx);
        var installation = SqlRuntimeObjectCreateUpgrade.HasExactInstallation(conn, tx, deployment, epoch);
        var generated = false;
        if (installation)
        {
            using var slot = new SqlCommand("SELECT CASE WHEN (" + SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate +
                ") THEN 1 ELSE 0 END;", conn, tx) { CommandTimeout = 5 };
            generated = Equals(slot.ExecuteScalar(), 1);
        }

        // One exact read-only native prerequisite probe for both directions,
        // including a not-yet-installed pair. MISSING never becomes READY.
        var shipmentFixShape=false;
        string? shipmentFixBlocker=null;
        if(capabilities.Any(capability=>SqlShipmentFixAdmission.IsKind(capability.Kind)))
        {
            if(!installation)shipmentFixBlocker="DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED";
            else if(!generated)shipmentFixBlocker="GENERATED_ID_SLOT_NOT_VERIFIED";
            else
            {
                try{SqlServerShipments.RequireOwnedFixNativeRanges(conn,tx);shipmentFixShape=true;}
                catch(SqlWriteDependencyException ex){shipmentFixBlocker=ex.Message;}
            }
        }
        var entries = new Entry[capabilities.Count];
        var ownedLegalTransferShape = false;
        var agreementDateShape = false;
        var objectReturnShape = false;
        for (var index = 0; index < entries.Length; index++)
        {
            var capability = capabilities[index];
            var registered = TypedRegistered(capability);
            int state = -1, restore = -1;
            var populatedShape = false;
            var shipmentShape = false;
            var personShape = false;
            var listIssueShape = false;
            var nextReceiptShape = false;
            var thirdReceiptShape = false;
            var letterCreateShape = false;
            var letterAppendShape = false;
            var supplierDirectoryShape=false;
            var directoryCreateShape=false;
            var directoryReorderShape=false;
            var personDeleteShape=false;
            var carDeleteShape=false;
            var firstReceiptShape = false;
            int dopPair = -1;
            int shipmentFixPartner=-1;
            bool dopShape = false;
            if (installation)
            {
                using var cmd = new SqlCommand { Connection = conn, Transaction = tx, CommandTimeout = 5 };
                BindAdapterProbe(cmd, capability);
                state = cmd.ExecuteScalar() is int exact ? exact : -1;
                // A KP move requires the independently enabled
                // inverse, not just its own row and the generated-ID slot.
                if (state == 1 && generated && SqlRuntimeObjectCreateUpgrade.UsesStandaloneTrashInverse(capability.Kind))
                {
                    cmd.Parameters.Clear();
                    BindTrashRestoreProbe(cmd);
                    restore = cmd.ExecuteScalar() is int inverse ? inverse : -1;
                    if (restore == 1 && capability.Kind != SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind)
                    {
                        try
                        {
                            SqlRuntimeObjectCreateUpgrade.RequireStandaloneMovePrerequisites(conn,tx,capability.Kind);
                            populatedShape = true;
                        }
                        catch (SqlWriteDependencyException) { /* Known incompatible metadata, never activate here. */ }
                    }
                }
                if (SqlRuntimeObjectCreateUpgrade.IsReviewedEmptyDopTrashKind(capability.Kind))
                {
                    cmd.Parameters.Clear();
                    BindExactAdapterProbe(cmd, capability.Kind == SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind
                        ? SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind
                        : SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind);
                    dopPair = cmd.ExecuteScalar() is int partner ? partner : -1;
                    if (state == 1 && dopPair == 1 && generated)
                    {
                        try
                        {
                            SqlRuntimeObjectCreateUpgrade.RequireEmptyDopTrashNativePrerequisites(conn, tx);
                            dopShape = true;
                        }
                        catch (SqlWriteDependencyException) { /* Known incompatible metadata, never activate here. */ }
                    }
                }
                if(SqlShipmentFixAdmission.IsKind(capability.Kind))
                {
                    cmd.Parameters.Clear();
                    BindExactAdapterProbe(cmd,capability.Kind==SqlShipmentFixAdmission.FixKind?
                        SqlShipmentFixAdmission.UnfixKind:SqlShipmentFixAdmission.FixKind);
                    shipmentFixPartner=cmd.ExecuteScalar() is int partner?partner:-1;
                }
                if (state == 1 && capability.Kind == SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind)
                {
                    shipmentShape=SqlShipmentDraftRemovalRanges.RequiredAdaptersEnabled(conn,tx) &&
                        SqlShipmentDraftRemovalRanges.ReviewedShape(conn,tx);
                }
                if (state == 1 && generated && capability.Kind == SqlServerShipments.OwnedShipmentAddRows.FixtureKind)
                    shipmentShape=SqlShipmentDraftAdditionRanges.RequiredAdaptersEnabled(conn,tx) &&
                        SqlShipmentDraftAdditionRanges.ReviewedShape(conn,tx);
                if(state==1 && capability.Kind==SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind)
                    shipmentShape=SqlShipmentDraftQuantityRanges.RequiredAdaptersEnabled(conn,tx) &&
                        SqlShipmentDraftQuantityRanges.ReviewedShape(conn,tx);
                if (state == 1 && generated && capability.Kind == SqlAccessListIssueCommand.FixtureKind)
                    listIssueShape = SqlServerPeopleAccess.ReviewedAccessListIssueReadyShape(conn,tx);
                if (state == 1 && generated && capability.Kind == SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind)
                    nextReceiptShape=SqlServerProcurement.OwnedFirstReceipt.ReviewedNextPrerequisites(conn,tx);
                if (state == 1 && generated && capability.Kind == SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind)
                    thirdReceiptShape=SqlServerProcurement.OwnedFirstReceipt.ReviewedThirdPrerequisites(conn,tx);
                if (state == 1 && generated && capability.Kind == SqlServerLetters.DraftCreateCommand.FixtureKind)
                    letterCreateShape=SqlServerLetters.ReviewedDraftCreatePrerequisites(conn,tx);
                if (state==1 && generated && capability.Kind==SqlServerLetters.DraftCommand.FileAppendFixtureKind)
                    letterAppendShape=SqlServerLetters.ReviewedDraftFileAppendPrerequisites(conn,tx);
                if (state==1 && generated && capability.Kind==SqlSupplierDirectoryCreateCommand.FixtureKind)
                    supplierDirectoryShape=SqlSupplierDirectoryCreateCommand.ReviewedShape(conn,tx);
                if (state==1 && generated && capability.Kind==SqlPersonCreateCommand.FixtureKind)
                    directoryCreateShape=SqlServerPeopleAccess.ReviewedPersonCreateShape(conn,tx);
                if (state==1 && generated && capability.Kind==SqlCarCreateCommand.FixtureKind)
                    directoryCreateShape=SqlServerPeopleAccess.ReviewedCarCreateShape(conn,tx);
                if (state == 1 && generated && capability.Kind == SqlServerProcurement.OwnedFirstReceipt.FixtureKind)
                    firstReceiptShape = SqlServerProcurement.OwnedFirstReceipt.ReviewedShape(conn,tx);
                // Probe native prerequisites before an adapter is installed as
                // well as after. MISSING is never READY, even if they pass.
                if ((state is 0 or 1) && registered && generated && capability == OwnedLegalTransferCapability)
                    ownedLegalTransferShape = SqlServerWorkspace.ReviewedOwnedLegalTransferShape(conn,tx);
                if ((state is 0 or 1) && registered && capability == AgreementDateCapability)
                    agreementDateShape = SqlServerWorkspace.SqlAgreementDateCommand.ReviewedDateShape(conn,tx,default);
                if ((state is 0 or 1) && registered && generated && capability == ObjectReturnCapability)
                    objectReturnShape = SqlServerProcurement.OwnedFirstReceipt.ReviewedObjectReturnShape(conn,tx);
            }
            if (installation && state == 1 && capability.Kind == SqlCarActiveCommand.PersonFixtureKind)
                personShape = SqlServerPeopleAccess.ReviewedPersonActiveShape(conn,tx);
            if (installation && state==1 && (capability.Kind is SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind))
                directoryReorderShape=SqlServerPeopleAccess.ReviewedDirectoryReorderShape(conn,tx,capability.Kind==SqlDirectoryReorderCommand.PersonFixtureKind);
            if (installation && state==1 && capability.Kind==SqlPersonDeleteCommand.FixtureKind)
                personDeleteShape=SqlServerPeopleAccess.ReviewedPersonDeleteShape(conn,tx);
            if (installation && state==1 && capability.Kind==SqlCarDeleteCommand.FixtureKind)
                carDeleteShape=SqlServerPeopleAccess.ReviewedCarDeleteShape(conn,tx);
            entries[index] = Classify(capability, installation, state, registered, generated, restore, populatedShape, shipmentShape, personShape, dopPair, dopShape, listIssueShape, nextReceiptShape, letterCreateShape, supplierDirectoryShape, firstReceiptShape, directoryCreateShape, ownedLegalTransferShape, letterAppendShape, directoryReorderShape, personDeleteShape, thirdReceiptShape, carDeleteShape,shipmentFixPartner,shipmentFixShape,agreementDateShape,objectReturnShape);
        }
        return new(entries,generated,ownedLegalTransferShape,shipmentFixShape,shipmentFixBlocker,agreementDateShape,objectReturnShape);
    }

    internal static void BindAdapterProbe(SqlCommand command, Capability capability)
    {
        if (!Kinds.Contains(capability) && capability != OwnedLegalTransferCapability && capability != AgreementDateCapability && capability != ObjectReturnCapability)
            throw new ArgumentException("Expected a reviewed optional kind.", nameof(capability));
        BindExactAdapterProbe(command, capability.Kind);
    }

    internal static void BindTrashRestoreProbe(SqlCommand command) =>
        BindExactAdapterProbe(command, SqlStandaloneTrashRestoreCommand.FixtureKind);

    private static void BindExactAdapterProbe(SqlCommand command, string kind)
    {
        const string exact = "DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)";
        command.CommandText = $"""
            SELECT CASE
              WHEN (SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE kind COLLATE Latin1_General_100_CI_AI=@kind)=0 THEN 0
              WHEN (SELECT COUNT(*) FROM dbo.gmc_write_adapters WHERE kind COLLATE Latin1_General_100_CI_AI=@kind)<>1 THEN -1
              WHEN EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE {exact} AND protocol_version=2 AND enabled=1) THEN 1
              WHEN EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE {exact} AND protocol_version=2 AND enabled=0) THEN 2
              ELSE -1 END;
            """;
        command.Parameters.Add("@kind", SqlDbType.NVarChar, 64).Value = kind;
    }

    internal static Entry Classify(Capability capability, bool installation, int state, bool registered, bool generated,
        int trashRestore = -1, bool populatedShape = false, bool shipmentShape = false, bool personShape = false,
        int dopPair = -1, bool dopShape = false, bool listIssueShape = false, bool nextReceiptShape = false, bool letterCreateShape = false, bool supplierDirectoryShape=false, bool firstReceiptShape=false, bool directoryCreateShape=false, bool ownedLegalTransferShape=false, bool letterAppendShape=false, bool directoryReorderShape=false, bool personDeleteShape=false, bool thirdReceiptShape=false, bool carDeleteShape=false,int shipmentFixPartner=-1,bool shipmentFixShape=false,bool agreementDateShape=false,bool objectReturnShape=false)
    {
        if (!installation) return new(capability.Kind, "INCOMPATIBLE", "DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED", registered);
        bool dop = SqlRuntimeObjectCreateUpgrade.IsReviewedEmptyDopTrashKind(capability.Kind);
        if (dop && state == 0 && dopPair != 0)
            return new(capability.Kind, "INCOMPATIBLE", "EMPTY_DOP_PAIR_NOT_VERIFIED", registered);
        if(SqlShipmentFixAdmission.IsKind(capability.Kind)&&state==0&&
            SqlShipmentFixAdmission.PairFailureReason(state,shipmentFixPartner,shipmentFixShape) is string missingPartner)
            return new(capability.Kind,"INCOMPATIBLE",missingPartner,registered);
        return state switch
        {
            0 => new(capability.Kind, "MISSING", "ADAPTER_ROW_MISSING", registered),
            2 => new(capability.Kind, "INCOMPATIBLE", "ADAPTER_DISABLED", registered),
            not 1 => new(capability.Kind, "INCOMPATIBLE", "ADAPTER_METADATA_INVALID", registered),
            _ when !registered => new(capability.Kind, "INCOMPATIBLE", "TYPED_ADAPTER_NOT_REGISTERED", false),
            _ when capability.RequiresGeneratedIdentity && !generated =>
                new(capability.Kind, "INCOMPATIBLE", "GENERATED_ID_SLOT_NOT_VERIFIED", true),
            _ when SqlShipmentFixAdmission.IsKind(capability.Kind)&&
                SqlShipmentFixAdmission.PairFailureReason(state,shipmentFixPartner,shipmentFixShape) is string fixBlocker =>
                new(capability.Kind,"INCOMPATIBLE",fixBlocker,true),
            _ when SqlRuntimeObjectCreateUpgrade.UsesStandaloneTrashInverse(capability.Kind) && trashRestore != 1 =>
                new(capability.Kind, "INCOMPATIBLE", trashRestore switch
                {
                    0 => "TRASH_RESTORE_MISSING",
                    2 => "TRASH_RESTORE_DISABLED",
                    _ => "TRASH_RESTORE_METADATA_INVALID"
                }, true),
            _ when capability.Kind==SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind && !populatedShape =>
                new(capability.Kind,"INCOMPATIBLE","EMPTY_FOLDER_NATIVE_SHAPE_NOT_VERIFIED",true),
            _ when dop && dopPair != 1 =>
                new(capability.Kind, "INCOMPATIBLE", "EMPTY_DOP_PAIR_NOT_VERIFIED", true),
            _ when dop && !dopShape =>
                new(capability.Kind, "INCOMPATIBLE", "EMPTY_DOP_NATIVE_SHAPE_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind && !populatedShape =>
                new(capability.Kind, "INCOMPATIBLE", "KP_LEGACY_AREA_NATIVE_SHAPE_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind && !populatedShape =>
                new(capability.Kind, "INCOMPATIBLE", "KP_PROCUREMENT_NATIVE_SHAPE_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind && !populatedShape =>
                new(capability.Kind, "INCOMPATIBLE", "POPULATED_KP_NATIVE_SHAPE_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind && !shipmentShape =>
                new(capability.Kind, "INCOMPATIBLE", "SHIPMENT_DRAFT_NATIVE_RANGES_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerShipments.OwnedShipmentAddRows.FixtureKind && !shipmentShape =>
                new(capability.Kind, "INCOMPATIBLE", "SHIPMENT_DRAFT_ADDITION_NATIVE_RANGES_NOT_VERIFIED", true),
            _ when capability.Kind==SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind && !shipmentShape =>
                new(capability.Kind,"INCOMPATIBLE","SHIPMENT_DRAFT_QUANTITY_NATIVE_RANGES_NOT_VERIFIED",true),
            _ when capability.Kind == SqlCarActiveCommand.PersonFixtureKind && !personShape =>
                new(capability.Kind, "INCOMPATIBLE", "PERSON_ACTIVE_NATIVE_SHAPE_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind && !nextReceiptShape =>
                new(capability.Kind, "INCOMPATIBLE", "FIRST_RECEIPT_OR_NEXT_NATIVE_SHAPE_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind && !thirdReceiptShape =>
                new(capability.Kind, "INCOMPATIBLE", "FIRST_NEXT_RECEIPT_OR_THIRD_NATIVE_SHAPE_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerLetters.DraftCommand.FileAppendFixtureKind && !letterAppendShape =>
                new(capability.Kind,"INCOMPATIBLE","GUID_DRAFT_OR_NATIVE_FILE_RANGES_NOT_VERIFIED",true),
            _ when capability.Kind == SqlServerLetters.DraftCreateCommand.FixtureKind && !letterCreateShape =>
                new(capability.Kind,"INCOMPATIBLE","GUID_DRAFT_OR_NATIVE_LEGAL_RANGES_NOT_VERIFIED",true),
            _ when capability.Kind==SqlSupplierDirectoryCreateCommand.FixtureKind && !supplierDirectoryShape =>
                new(capability.Kind,"INCOMPATIBLE","SUPPLIER_DIRECTORY_NATIVE_KEY_OR_RANGE_NOT_VERIFIED",true),
            _ when (capability.Kind is SqlPersonCreateCommand.FixtureKind or SqlCarCreateCommand.FixtureKind) && !directoryCreateShape =>
                new(capability.Kind,"INCOMPATIBLE","DIRECTORY_CREATE_NATIVE_SHAPE_OR_RIGHTS_NOT_VERIFIED",true),
            _ when (capability.Kind is SqlDirectoryReorderCommand.PersonFixtureKind or SqlDirectoryReorderCommand.FixtureKind) && !directoryReorderShape =>
                new(capability.Kind,"INCOMPATIBLE","DIRECTORY_REORDER_NATIVE_SHAPE_OR_RIGHTS_NOT_VERIFIED",true),
            _ when capability.Kind==SqlPersonDeleteCommand.FixtureKind && !personDeleteShape =>
                new(capability.Kind,"INCOMPATIBLE","PERSON_DELETE_NATIVE_SHAPE_OR_RIGHTS_NOT_VERIFIED",true),
            _ when capability.Kind==SqlCarDeleteCommand.FixtureKind && !carDeleteShape =>
                new(capability.Kind,"INCOMPATIBLE","CAR_DELETE_NATIVE_SHAPE_OR_RIGHTS_NOT_VERIFIED",true),
            _ when capability.Kind == SqlAccessListIssueCommand.FixtureKind && !listIssueShape =>
                new(capability.Kind, "INCOMPATIBLE", "LIST_ISSUE_NATIVE_RANGE_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerProcurement.OwnedFirstReceipt.FixtureKind && !firstReceiptShape =>
                new(capability.Kind, "INCOMPATIBLE", "FIRST_RECEIPT_NATIVE_RANGES_NOT_VERIFIED", true),
            _ when capability.Kind == SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind && !ownedLegalTransferShape =>
                new(capability.Kind, "INCOMPATIBLE", "LEGAL_TRANSFER_NATIVE_MEMBERSHIP_OR_HISTORY_RANGES_NOT_VERIFIED", true),
            _ when capability==AgreementDateCapability && !agreementDateShape =>
                new(capability.Kind,"INCOMPATIBLE","LEGAL_DATE_NATIVE_MEMBERSHIP_OR_HISTORY_RANGES_NOT_VERIFIED",true),
            _ when capability==ObjectReturnCapability && !objectReturnShape =>
                new(capability.Kind,"INCOMPATIBLE","OBJECT_RETURN_NATIVE_RANGES_NOT_VERIFIED",true),
            _ => new(capability.Kind, "READY", "METADATA_ONLY", true)
        };
    }
}
