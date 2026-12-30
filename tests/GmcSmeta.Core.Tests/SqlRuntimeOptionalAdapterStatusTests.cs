using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlRuntimeOptionalAdapterStatusTests
{
    [Fact]
    public void PreflightReportsOptionalKindsWithoutChangingDefaultInstallOrFixtureManifest()
    {
        Assert.Equal(new[] { "fixture32_kp_copy", "fixture32_kp_rate_transfer", "fixture32_area_by_system", "fixture32_empty_kp_to_trash", "fixture32_populated_kp_to_trash", "fixture32_populated_kp_procurement_to_trash", "fixture32_populated_kp_legacy_area_to_trash", "fixture32_shipment_remove_rows", "fixture32_person_active", "fixture32_empty_object_to_trash", "fixture32_empty_dop_to_trash", "fixture32_empty_dop_restore", "fixture32_shipment_add_rows", "fixture32_list_issue", "fixture32_procurement_next_receipt", "runtime_letter_draft_create", "fixture32_supplier_directory_create", "fixture32_person_create", "fixture32_car_create", "fixture32_procurement_first_receipt", "runtime_letter_draft_file_append", "fixture32_person_reorder", "fixture32_car_reorder",  "fixture32_person_delete", "fixture32_procurement_third_receipt", "fixture32_shipment_draft_qty", "fixture32_car_delete", "fixture32_shipment_fix", "fixture32_shipment_unfix" },
            SqlRuntimeOptionalAdapterStatus.Kinds.Select(x => x.Kind));
        Assert.Equal(new[] { true, false, true, true, true, true, true, false, false, true, true, true, true, true, true, true, true, true, true, true, true, false, false, false, true, false, false, true, true },
            SqlRuntimeOptionalAdapterStatus.Kinds.Select(x => x.RequiresGeneratedIdentity));
        Assert.DoesNotContain(SqlWriteProtocolAdmission.RuntimeInstallKinds,
            name => SqlRuntimeOptionalAdapterStatus.Kinds.Any(x => x.Kind == name));
        Assert.DoesNotContain(SqlWriteProtocolAdmission.Fixture32Kinds,
            name => SqlRuntimeOptionalAdapterStatus.Kinds.Any(x => x.Kind == name));
        Assert.All(SqlRuntimeOptionalAdapterStatus.Kinds, item =>
            Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(item.Kind)));
        Assert.Equal("REQUIRES_ADMITTED_RUNTIME_CAPABILITY", SqlRuntimeOptionalAdapterStatus.LiveActivation);
    }

    [Theory]
    [InlineData(0,true,false,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(2,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(1,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(1,true,false,"INCOMPATIBLE","FIRST_RECEIPT_NATIVE_RANGES_NOT_VERIFIED")]
    [InlineData(1,true,true,"READY","METADATA_ONLY")]
    public void FirstReceiptRequiresItsOwnExplicitKindGeneratedSlotAndNativeRanges(
        int row,bool slot,bool shape,string expectedStatus,string expectedReason)
    {
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(k=>k.Kind=="fixture32_procurement_first_receipt");
        var entry=SqlRuntimeOptionalAdapterStatus.Classify(capability,true,row,true,slot,firstReceiptShape:shape);
        Assert.Equal(expectedStatus,entry.Status);
        Assert.Equal(expectedReason,entry.Reason);
    }

    [Theory]
    [InlineData("fixture32_empty_object_to_trash", "@manifestEmptyObjectTrashKind")]
    [InlineData("fixture32_list_issue", "@manifestListIssueKind")]
    [InlineData("fixture32_procurement_first_receipt", "@manifestFirstReceiptKind")]
    [InlineData("fixture32_person_active", "@manifestPersonActiveKind")]
    [InlineData("fixture32_kp_rate_transfer", "@manifestStandardRateTransferKind")]
    [InlineData("fixture32_catalog_rename", "@manifestCatalogRenameKind")]
    [InlineData("fixture32_catalog_merge_unused", "@manifestCatalogMergeKind")]
    [InlineData("fixture32_catalog_merge_history", "@manifestCatalogHistoryMergeKind")]
    [InlineData("fixture32_catalog_merge_leaf", "@manifestCatalogLeafMergeKind")]
    [InlineData("fixture32_catalog_delete", "@manifestCatalogDeleteKind")]
    [InlineData("fixture32_company_contact", "@manifestCompanyContactKind")]
    [InlineData("fixture32_company_create", "@manifestCompanyCreateKind")]
    [InlineData("fixture32_supplier_directory_create", "@manifestSupplierDirectoryCreateKind")]
    [InlineData("fixture32_person_create", "@manifestPersonCreateKind")]
    [InlineData("fixture32_car_create", "@manifestCarCreateKind")]
    [InlineData("fixture32_person_delete", "@manifestPersonDeleteKind")]
    [InlineData("fixture32_car_delete", "@manifestCarDeleteKind")]
    [InlineData("fixture32_procurement_third_receipt", "@manifestThirdReceiptKind")]
    [InlineData("fixture32_shipment_draft_qty", "@manifestShipmentDraftQuantityKind")]
    [InlineData("fixture32_company_delete", "@manifestCompanyDeleteKind")]
    [InlineData("fixture32_company_metadata", "@manifestCompanyMetadataKind")]
    [InlineData("fixture32_kp_copy", "@manifestKpCopyKind")]
    [InlineData("fixture32_system_copy", "@manifestSystemCopyKind")]
    [InlineData("fixture32_area_by_system", "@manifestAreaBySystemKind")]
    [InlineData("fixture32_position_to_section", "@manifestPositionToSectionKind")]
    [InlineData("fixture32_empty_kp_to_trash", "@manifestEmptyKpTrashKind")]
    [InlineData("fixture32_populated_kp_to_trash", "@manifestPopulatedKpTrashKind")]
    [InlineData("fixture32_populated_kp_procurement_to_trash", "@manifestProcurementKpTrashKind")]
    [InlineData("fixture32_populated_kp_legacy_area_to_trash", "@manifestLegacyAreaKpTrashKind")]
    public void StandardRuntimeManifestAcceptsOnlyExactProtectedExtensions(string kind, string parameter)
    {
        using var runtime = new SqlCommand();
        var predicate = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(runtime);
        Assert.Equal(kind, runtime.Parameters[parameter].Value);
        Assert.Contains("protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(" + parameter + ")", predicate);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128)," + parameter + ")", predicate);
        Assert.Contains("SELECT COUNT(*) AS total,MAX(CASE WHEN", predicate);
        Assert.Contains("FROM dbo.gmc_write_adapters) flags WHERE flags.total=(@manifestKindCount + CASE WHEN",predicate);
        Assert.Contains("expected(kind) EXCEPT SELECT DATALENGTH(kind),CONVERT(varbinary(128),kind)",predicate);
        Assert.Equal(74, SqlWriteProtocolAdmission.RuntimeInstallKinds.Length);
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        if(kind=="fixture32_procurement_third_receipt")
        {
            Assert.Contains(" + CASE WHEN "+ExactRuntimeFlag(predicate,"@manifestFirstReceiptKind")+
                " AND "+ExactRuntimeFlag(predicate,"@manifestNextReceiptKind")+
                " AND "+ExactRuntimeFlag(predicate,parameter)+" THEN 1 ELSE 0 END",predicate);
            Assert.DoesNotContain(" + CASE WHEN "+ExactRuntimeFlag(predicate,parameter)+" THEN 1 ELSE 0 END",predicate);
        }
        else if(kind=="fixture32_shipment_draft_qty")
        {
            Assert.Contains(" + CASE WHEN "+ExactRuntimeFlag(predicate,parameter)+" AND "+ExactRuntimeFlag(predicate,"@manifestShipmentAddRowsKind")+
                " AND "+ExactRuntimeFlag(predicate,"@manifestShipmentRemoveRowsKind")+" AND "+ExactRuntimeFlag(predicate,"@manifestShipmentHeaderKind")+
                " AND "+ExactRuntimeFlag(predicate,"@manifestShipmentDeleteKind")+" THEN 1 ELSE 0 END",predicate);
            Assert.DoesNotContain(" + CASE WHEN "+ExactRuntimeFlag(predicate,parameter)+" THEN 1 ELSE 0 END",predicate);
        }
        else Assert.Contains(" + CASE WHEN "+ExactRuntimeFlag(predicate,parameter)+" THEN 1 ELSE 0 END",predicate);
        using var fixture = new SqlCommand();
        var fixturePredicate = SqlWriteProtocolAdmission.BindAdapterManifest(
            fixture, SqlWriteProtocolAdmission.Fixture32Kinds.ToArray(), requireDisabled: false);
        Assert.DoesNotContain(parameter, fixturePredicate);
    }

    [Theory]
    [InlineData("fixture32_kp_copy")]
    [InlineData("fixture32_system_copy")]
    [InlineData("fixture32_company_create")]
    [InlineData("fixture32_area_by_system")]
    [InlineData("fixture32_empty_kp_to_trash")]
    [InlineData("fixture32_populated_kp_to_trash")]
    [InlineData("fixture32_populated_kp_procurement_to_trash")]
    [InlineData("fixture32_populated_kp_legacy_area_to_trash")]
    [InlineData("fixture32_shipment_add_rows")]
    [InlineData("fixture32_list_issue")]
    [InlineData("fixture32_supplier_directory_create")]
    [InlineData("fixture32_procurement_first_receipt")]
    public void GeneratedIdCommandsRejectGenericAdaptersAndUseExactEnabledKind(string kind)
    {
        Assert.Throws<ArgumentException>(() => SqlWriteProtocolAdmission.RequireFixtureNonce(kind, new GenericAdapter(kind)));
        var nonce = Guid.NewGuid().ToString("N");
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), kind,
            [new(new(SqlWriteEntity.Position, 10, "example"), SqlWriteValue.From(null), SqlWriteValue.From("x"))],
            protocolEpoch: Guid.NewGuid());
        using var normal = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolAdmission.AppendEnter(normal, intent));
        using var command = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(command, intent, schema32FixtureNonce: nonce);
        Assert.Contains("WHERE kind=@kind AND protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@kind)", command.CommandText);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)", command.CommandText);
        Assert.Contains("max_length=-1 AND is_nullable=1 AND is_computed=0", command.CommandText);
        Assert.Contains("default_object_id=0", command.CommandText);
    }

    [Theory]
    [InlineData(true,0,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,2,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,1,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,1,true,false,"INCOMPATIBLE","LIST_ISSUE_NATIVE_RANGE_NOT_VERIFIED")]
    [InlineData(false,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true,1,true,true,"READY","METADATA_ONLY")]
    public void ListIssueMetadataRequiresItsOwnExactRowGeneratedSlotAndPreparedNativeRange(
        bool installation, int state, bool generated, bool shape, string status, string reason)
    {
        var capability = SqlRuntimeOptionalAdapterStatus.Kinds.Single(row => row.Kind == SqlAccessListIssueCommand.FixtureKind);
        var result = SqlRuntimeOptionalAdapterStatus.Classify(capability, installation, state, true, generated, listIssueShape: shape);
        Assert.Equal(status, result.Status);
        Assert.Equal(reason, result.Reason);
        using var recovery = new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(recovery, capability.Kind);
        Assert.Equal(capability.Kind, recovery.Parameters["@generatedFenceKind"].Value);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate, recovery.CommandText);
    }

    [Theory]
    [InlineData(true,0,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,2,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,1,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,1,true,false,"INCOMPATIBLE","FIRST_RECEIPT_OR_NEXT_NATIVE_SHAPE_NOT_VERIFIED")]
    [InlineData(false,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true,1,true,true,"READY","METADATA_ONLY")]
    public void NextReceiptStatusRequiresFirstAdmissionAndReviewedNativeKeys(bool installation,int state,
        bool generated,bool shape,string status,string reason)
    {
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(row=>row.Kind==SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind);
        var result=SqlRuntimeOptionalAdapterStatus.Classify(capability,installation,state,true,generated,nextReceiptShape:shape);
        Assert.Equal(status,result.Status);Assert.Equal(reason,result.Reason);
    }

    [Theory]
    [InlineData(true,0,true,false,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,2,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(false,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true,1,false,true,"INCOMPATIBLE","TYPED_ADAPTER_NOT_REGISTERED")]
    [InlineData(true,1,true,false,"INCOMPATIBLE","SHIPMENT_DRAFT_QUANTITY_NATIVE_RANGES_NOT_VERIFIED")]
    [InlineData(true,1,true,true,"READY","METADATA_ONLY")]
    public void DraftQuantityRequiresExactOptionalAdmissionAndNativeSignedOffRanges(bool installation,int state,
        bool registered,bool shape,string status,string reason)
    {
        var kind=SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind;
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(row=>row.Kind==kind);
        Assert.False(capability.RequiresGeneratedIdentity);
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        var result=SqlRuntimeOptionalAdapterStatus.Classify(capability,installation,state,registered,false,shipmentShape:shape);
        Assert.Equal(status,result.Status);Assert.Equal(reason,result.Reason);
        using var recovery=new SqlCommand();
        SqlWriteProtocolAdmission.AppendOptionalRecoveryFence(recovery,kind);
        Assert.Equal(kind,recovery.Parameters["@catalogFenceKind"].Value);
        Assert.Equal(kind,recovery.Parameters["@manifestShipmentDraftQuantityKind"].Value);
        Assert.DoesNotContain(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate,recovery.CommandText);
    }

    [Theory]
    [InlineData(true,0,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,2,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,1,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,1,true,false,"INCOMPATIBLE","FIRST_NEXT_RECEIPT_OR_THIRD_NATIVE_SHAPE_NOT_VERIFIED")]
    [InlineData(false,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true,1,true,true,"READY","METADATA_ONLY")]
    public void ThirdReceiptStatusRequiresBothPriorAdmissionsAndExactNativeJournalKey(bool installation,int state,
        bool generated,bool shape,string status,string reason)
    {
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(row=>row.Kind==SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind);
        var result=SqlRuntimeOptionalAdapterStatus.Classify(capability,installation,state,true,generated,thirdReceiptShape:shape);
        Assert.Equal(status,result.Status);Assert.Equal(reason,result.Reason);
        using var recovery=new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(recovery,capability.Kind);
        Assert.Equal(capability.Kind,recovery.Parameters["@generatedFenceKind"].Value);
        Assert.Equal(capability.Kind,recovery.Parameters["@manifestThirdReceiptKind"].Value);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate,recovery.CommandText);
    }

    [Theory]
    [InlineData(true,0,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,2,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,-1,true,true,"INCOMPATIBLE","ADAPTER_METADATA_INVALID")]
    [InlineData(true,1,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,1,true,false,"INCOMPATIBLE","SUPPLIER_DIRECTORY_NATIVE_KEY_OR_RANGE_NOT_VERIFIED")]
    [InlineData(false,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true,1,true,true,"READY","METADATA_ONLY")]
    public void SupplierDirectoryStatusRequiresExactKindNativeNameKeyRangeAndGeneratedSlot(bool installation,int state,
        bool generated,bool shape,string status,string reason)
    {
        var capability=SqlRuntimeOptionalAdapterStatus.Kinds.Single(row=>row.Kind==SqlSupplierDirectoryCreateCommand.FixtureKind);
        var result=SqlRuntimeOptionalAdapterStatus.Classify(capability,installation,state,true,generated,supplierDirectoryShape:shape);
        Assert.Equal(status,result.Status);Assert.Equal(reason,result.Reason);
        using var recovery=new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(recovery,capability.Kind);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate,recovery.CommandText);
        Assert.Equal(capability.Kind,recovery.Parameters["@generatedFenceKind"].Value);
    }

    [Fact]
    public void MissingGeneratedOperationFenceRequiresTheSameProtectedCapability()
    {
        using var command = new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(command, "fixture32_kp_copy");
        Assert.Equal("fixture32_kp_copy", command.Parameters["@generatedFenceKind"].Value);
        Assert.Contains("protocol_version=2 AND enabled=1", command.CommandText);
        Assert.Contains("DATALENGTH(@generatedFenceKind)", command.CommandText);
        Assert.Contains("CONVERT(varbinary(128),@generatedFenceKind)", command.CommandText);
        Assert.Contains(SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate, command.CommandText);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate, command.CommandText);
        using var invalid = new SqlCommand();
        Assert.Throws<ArgumentException>(() =>
            SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(invalid, "fixture32_kp_rate_transfer"));
        Assert.Empty(invalid.Parameters);
    }

    [Fact]
    public void KsCustomerSignerIsAnExactRuntimeKindNotALegacyOrFixturePermission()
    {
        const string kind = "fixture32_ks_customer_signer";
        const string param = "@manifestKsCustomerSignerKind";
        Assert.Contains(kind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(kind));
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind(kind.ToUpperInvariant()));
        Assert.Throws<ArgumentException>(() => SqlWriteProtocolAdmission.RequireFixtureNonce(kind, new GenericAdapter(kind)));
        using var runtime = new SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(runtime);
        Assert.Equal(kind, runtime.Parameters[param].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128)," + param + ")", manifest);
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), kind,
            [new(new(SqlWriteEntity.Agreement, 1, "cust_name"), SqlWriteValue.From("Before"), SqlWriteValue.From("After"))],
            protocolEpoch: Guid.NewGuid());
        using var command = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolAdmission.AppendEnter(command, intent));
        SqlWriteProtocolAdmission.AppendEnter(command, intent, schema32FixtureNonce: Guid.NewGuid().ToString("N"));
        Assert.Contains("WHERE kind=@kind AND protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@kind)", command.CommandText);
    }

    [Fact]
    public void EmptyLegalTransferUsesProtectedGeneratedIdentityAndExactRuntimeAdmission()
    {
        const string kind = "fixture32_transfer_empty_legal_object";
        const string manifestParameter = "@manifestEmptyLegalTransferKind";
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
        Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind.ToUpperInvariant()));
        Assert.DoesNotContain(kind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(kind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Throws<ArgumentException>(() => SqlWriteProtocolAdmission.RequireFixtureNonce(kind, new GenericAdapter(kind)));
        using var bind = new SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(bind);
        Assert.Equal(kind, bind.Parameters[manifestParameter].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128)," + manifestParameter + ")", manifest);
        using var missing = new SqlCommand();
        SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(missing, kind);
        Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate, missing.CommandText);
        Assert.Equal(kind, missing.Parameters["@generatedFenceKind"].Value);
    }

    [Theory]
    [InlineData(true,0,true,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,2,true,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,-1,true,true,true,"INCOMPATIBLE","ADAPTER_METADATA_INVALID")]
    [InlineData(true,1,false,true,true,"INCOMPATIBLE","TYPED_ADAPTER_NOT_REGISTERED")]
    [InlineData(true,1,true,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,1,true,true,false,"INCOMPATIBLE","LEGAL_TRANSFER_NATIVE_MEMBERSHIP_OR_HISTORY_RANGES_NOT_VERIFIED")]
    [InlineData(false,1,true,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true,1,true,true,true,"READY","METADATA_ONLY")]
    public void LegalTransferRequiresItsOwnExplicitAdapterSlotAndNativeMembership(
        bool installation, int state, bool registered, bool generated, bool shape, string status, string reason)
    {
        var capability=SqlRuntimeOptionalAdapterStatus.OwnedLegalTransferCapability;
        Assert.Equal(SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind,capability.Kind);
        Assert.True(capability.RequiresGeneratedIdentity);
        Assert.DoesNotContain(capability,SqlRuntimeOptionalAdapterStatus.Kinds);
        Assert.Equal(29,SqlRuntimeOptionalAdapterStatus.Kinds.Count);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(capability.Kind));
        Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(capability.Kind));
        var entry=SqlRuntimeOptionalAdapterStatus.Classify(capability,installation,state,registered,generated,
            ownedLegalTransferShape:shape);
        Assert.Equal(status,entry.Status);
        Assert.Equal(reason,entry.Reason);
    }

    [Fact]
    public void SeparateTransferStatusUsesOnlyExactReviewedGeneratedCapability()
    {
        var capability=SqlRuntimeOptionalAdapterStatus.OwnedLegalTransferCapability;
        using var probe=new SqlCommand();
        SqlRuntimeOptionalAdapterStatus.BindAdapterProbe(probe,capability);
        Assert.Equal(capability.Kind,probe.Parameters["@kind"].Value);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)",probe.CommandText);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)",probe.CommandText);
        Assert.Contains("protocol_version=2 AND enabled=1",probe.CommandText);
        using var invalid=new SqlCommand();
        Assert.Throws<ArgumentException>(()=>SqlRuntimeOptionalAdapterStatus.BindAdapterProbe(invalid,
            capability with { RequiresGeneratedIdentity=false }));
        Assert.Throws<ArgumentException>(()=>SqlRuntimeOptionalAdapterStatus.BindAdapterProbe(invalid,
            capability with { Kind=capability.Kind.ToUpperInvariant() }));
        Assert.Empty(invalid.Parameters);
    }

    [Fact]
    public void LegalTransferActivationIsExplicitAndIndependentOfOfficeCutoverAndDefaultInstaller()
    {
        var app=AppResourceSource.AppDirectory();
        var db=Path.Combine(app,"..","GmcSmeta.Core","Db");
        var tools=Path.Combine(app,"..","..","tools","runtime-setup","GmcSmeta.RuntimeSetup");
        var upgrade=File.ReadAllText(Path.Combine(db,"SqlRuntimeObjectCreateUpgrade.cs"));
        var activation=upgrade.Split("internal static bool EnableOwnedLegalTransfer(")[1]
            .Split("private static bool HasExactGeneratedIdentitySlot(")[0];
        Assert.Contains("EnableKind(conn, tx, target, deployment, epoch, SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind",activation);
        Assert.Contains("SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind",activation);
        Assert.Contains("HasExactGeneratedIdentitySlot(c,t)",activation);
        Assert.Contains("SqlServerWorkspace.ReviewedOwnedLegalTransferShape(c,t)",activation);
        Assert.DoesNotContain("prepareMissing",activation);
        Assert.DoesNotContain("CREATE INDEX",activation);
        Assert.DoesNotContain("EnableOwnedLegalTransfer",File.ReadAllText(Path.Combine(db,"SqlRuntimeInstaller.cs")));
        Assert.DoesNotContain("EnableOwnedLegalTransfer",File.ReadAllText(Path.Combine(tools,"RuntimeOfficeProtocolApply.cs")));
        var status=File.ReadAllText(Path.Combine(db,"SqlRuntimeOptionalAdapterStatus.cs"));
        Assert.Contains("Read(target, deployment, epoch, [OwnedLegalTransferCapability])",status);
        Assert.Contains("bool standaloneTransfer = capabilities.Count == 1 && capabilities[0] == OwnedLegalTransferCapability",status);
        Assert.Contains("(state is 0 or 1) && registered && generated && capability == OwnedLegalTransferCapability",status);
        Assert.Contains("ownedLegalTransferShape = SqlServerWorkspace.ReviewedOwnedLegalTransferShape(conn,tx)",status);
        var setup=File.ReadAllText(Path.Combine(tools,"Program.cs"));
        Assert.Contains("or \"--enable-owned-legal-transfer\"",setup);
        Assert.Contains("var ownedLegalTransferStatus=args is [\"--owned-legal-transfer-status\", _, _, _]",setup);
        Assert.Contains("SqlRuntimeOptionalAdapterStatus.ReadOwnedLegalTransfer(target, optionalBinding.Deployment!, optionalBinding.Epoch)",setup);
        Assert.Contains("\"--enable-owned-legal-transfer\" => SqlRuntimeObjectCreateUpgrade.EnableOwnedLegalTransfer(conn,tx,target,args[2],upgradeEpoch)",setup);
        Assert.Contains("Inspect --owned-legal-transfer-status; do not retry an uncertain activation.",setup);
        var metadata=setup.Split("if (ownedLegalTransferStatus)")[1]
            .Split("if (optionalStatus || supplierDirectoryStatus || directoryCreateStatus || directoryReorderStatus || personDeleteStatus || carDeleteStatus)")[0];
        Assert.Contains("RuntimeStartupVerified = false",metadata);
        Assert.Contains("OwnerGraphVerified = false",metadata);
        Assert.Contains("proof.GeneratedIdentitySlotVerified",metadata);
        Assert.Contains("proof.NativeMembershipAndRangesVerified",metadata);
        Assert.DoesNotContain("Backup(",metadata);
        Assert.DoesNotContain("EnableOwnedLegalTransfer",metadata);
        var edit=setup.Split("if (upgrade)")[1];
        var backup=edit.IndexOf("var backupPath = Backup(",StringComparison.Ordinal);
        var enable=edit.IndexOf("EnableOwnedLegalTransfer(conn,tx,target,args[2],upgradeEpoch)",StringComparison.Ordinal);
        var commit=edit.IndexOf("try { tx.Commit(); }",StringComparison.Ordinal);
        Assert.True(backup>=0 && backup<enable && enable<commit);
    }

    [Fact]
    public void EmptyDopTrashAndRestoreAreAnOptionalPairWithProtectedReceipts()
    {
        const string move = "fixture32_empty_dop_to_trash";
        const string restore = "fixture32_empty_dop_restore";
        foreach (var kind in new[] { move, restore })
        {
            Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
            Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind.ToUpperInvariant()));
            Assert.DoesNotContain(kind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
            Assert.DoesNotContain(kind, SqlWriteProtocolAdmission.Fixture32Kinds);
            Assert.Throws<ArgumentException>(() => SqlWriteProtocolAdmission.RequireFixtureNonce(kind, new GenericAdapter(kind)));
            using var recovery = new SqlCommand();
            SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(recovery, kind);
            Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate, recovery.CommandText);
            Assert.Equal(kind, recovery.Parameters["@generatedFenceKind"].Value);
        }
        using var bind = new SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(bind);
        Assert.Equal(move, bind.Parameters["@manifestEmptyDopTrashKind"].Value);
        Assert.Equal(restore, bind.Parameters["@manifestEmptyDopRestoreKind"].Value);
        var moveFlag=ExactRuntimeFlag(manifest,"@manifestEmptyDopTrashKind");
        var restoreFlag=ExactRuntimeFlag(manifest,"@manifestEmptyDopRestoreKind");
        Assert.NotEqual(moveFlag,restoreFlag);
        Assert.Contains(" + CASE WHEN "+moveFlag+" AND "+restoreFlag+" THEN 2 ELSE 0 END",manifest);
        Assert.DoesNotContain(" + CASE WHEN "+moveFlag+" THEN",manifest);
        Assert.DoesNotContain(" + CASE WHEN "+restoreFlag+" THEN",manifest);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void PairedAdministrativeRegistrationAcceptsOnlyMatchingPresence(bool move, bool restore) =>
        SqlRuntimeObjectCreateUpgrade.RequirePairedAdapterPresence(move, restore);

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void PairedAdministrativeRegistrationNeverRepairsHalfInstalledPair(bool move, bool restore) =>
        Assert.Throws<InvalidOperationException>(() => SqlRuntimeObjectCreateUpgrade.RequirePairedAdapterPresence(move, restore));

    [Theory]
    [InlineData(true,0,0,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,0,1,true,true,"INCOMPATIBLE","EMPTY_DOP_PAIR_NOT_VERIFIED")]
    [InlineData(true,1,0,true,true,"INCOMPATIBLE","EMPTY_DOP_PAIR_NOT_VERIFIED")]
    [InlineData(true,1,2,true,true,"INCOMPATIBLE","EMPTY_DOP_PAIR_NOT_VERIFIED")]
    [InlineData(true,1,-1,true,true,"INCOMPATIBLE","EMPTY_DOP_PAIR_NOT_VERIFIED")]
    [InlineData(true,2,1,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,1,1,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,1,1,true,false,"INCOMPATIBLE","EMPTY_DOP_NATIVE_SHAPE_NOT_VERIFIED")]
    [InlineData(false,1,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true,1,1,true,true,"READY","METADATA_ONLY")]
    public void EmptyDopMetadataStatusRequiresBothExactRowsAndNativeShape(bool installation, int own, int partner,
        bool generated, bool shape, string status, string reason)
    {
        foreach (var capability in SqlRuntimeOptionalAdapterStatus.Kinds.Where(c =>
            SqlRuntimeObjectCreateUpgrade.IsReviewedEmptyDopTrashKind(c.Kind)))
        {
            var actual = SqlRuntimeOptionalAdapterStatus.Classify(capability, installation, own, true, generated,
                dopPair: partner, dopShape: shape);
            Assert.Equal(status, actual.Status);
            Assert.Equal(reason, actual.Reason);
        }
        Assert.False(SqlRuntimeObjectCreateUpgrade.IsReviewedEmptyDopTrashKind("fixture32_empty_dop_restore "));
        Assert.False(SqlRuntimeObjectCreateUpgrade.IsReviewedEmptyDopTrashKind("FIXTURE32_EMPTY_DOP_RESTORE"));
    }

    // Find the alias for the actual exact binary kind proof, so inserting
    // an unrelated optional kind does not change this assertion's meaning.
    private static string ExactRuntimeFlag(string predicate,string parameter,bool enabledOnly=false)
    {
        var proof="MAX(CASE WHEN protocol_version=2"+(enabledOnly?" AND enabled=1":"")+" AND DATALENGTH(kind)=DATALENGTH(" + parameter +
            ") AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128)," + parameter + ") THEN 1 ELSE 0 END) AS ";
        var match=System.Text.RegularExpressions.Regex.Match(predicate,
            System.Text.RegularExpressions.Regex.Escape(proof)+@"(k[0-9]+)\b");
        Assert.True(match.Success,"Missing the exact native adapter flag: "+parameter);
        return "flags."+match.Groups[1].Value+"=1";
    }

    [Fact]
    public void ShipmentFixPairUsesTwoEnabledNativeFlagsAndNeverDefaultInstallOrSeparateFence()
    {
        foreach(var kind in new[]{SqlShipmentFixAdmission.FixKind,SqlShipmentFixAdmission.UnfixKind})
        {
            Assert.True(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind));
            Assert.False(SqlWriteProtocolAdmission.IsStandardGeneratedIdentityKind(kind.ToUpperInvariant()));
            Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
            Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
            Assert.Throws<ArgumentException>(()=>SqlWriteProtocolAdmission.RequireFixtureNonce(kind,new GenericAdapter(kind)));
            using var recovery=new SqlCommand();
            SqlWriteProtocolAdmission.AppendRequireStandardGeneratedRecoveryFence(recovery,kind);
            Assert.Contains(SqlWriteGeneratedIds.StandardGeneratedIdentitySlotPredicate,recovery.CommandText);
            Assert.Equal(kind,recovery.Parameters["@generatedFenceKind"].Value);
            Assert.Contains("protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@manifestShipmentFixKind)",recovery.CommandText);
            Assert.Contains("protocol_version=2 AND enabled=1 AND DATALENGTH(kind)=DATALENGTH(@manifestShipmentUnfixKind)",recovery.CommandText);
        }
        using var bind=new SqlCommand();
        var manifest=SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(bind);
        Assert.Equal(SqlShipmentFixAdmission.FixKind,bind.Parameters["@manifestShipmentFixKind"].Value);
        Assert.Equal(SqlShipmentFixAdmission.UnfixKind,bind.Parameters["@manifestShipmentUnfixKind"].Value);
        var fix=ExactRuntimeFlag(manifest,"@manifestShipmentFixKind",enabledOnly:true);
        var unfix=ExactRuntimeFlag(manifest,"@manifestShipmentUnfixKind",enabledOnly:true);
        Assert.NotEqual(fix,unfix);
        Assert.Contains(" + CASE WHEN "+fix+" AND "+unfix+" AND "+ExactRuntimeFlag(manifest,"@manifestShipmentAddRowsKind")+
            " AND "+ExactRuntimeFlag(manifest,"@manifestShipmentRemoveRowsKind")+" AND "+ExactRuntimeFlag(manifest,"@manifestShipmentHeaderKind")+
            " AND "+ExactRuntimeFlag(manifest,"@manifestShipmentDeleteKind")+" THEN 2 ELSE 0 END",manifest);
        Assert.DoesNotContain(" + CASE WHEN "+fix+" THEN",manifest);
        Assert.DoesNotContain(" + CASE WHEN "+unfix+" THEN",manifest);
        using var fixture=new SqlCommand();
        var fixturePredicate=SqlWriteProtocolAdmission.BindAdapterManifest(fixture,
            SqlWriteProtocolAdmission.Fixture32Kinds.ToArray(),requireDisabled:false);
        Assert.DoesNotContain("@manifestShipmentFixKind",fixturePredicate);
        Assert.DoesNotContain("@manifestShipmentUnfixKind",fixturePredicate);
    }

    [Theory]
    [InlineData(true,0,0,true,true,"MISSING","ADAPTER_ROW_MISSING")]
    [InlineData(true,0,1,true,true,"INCOMPATIBLE","SHIPMENT_FIX_PAIR_NOT_VERIFIED")]
    [InlineData(true,1,0,true,true,"INCOMPATIBLE","SHIPMENT_FIX_PAIR_NOT_VERIFIED")]
    [InlineData(true,1,2,true,true,"INCOMPATIBLE","SHIPMENT_FIX_PAIR_NOT_VERIFIED")]
    [InlineData(true,2,1,true,true,"INCOMPATIBLE","ADAPTER_DISABLED")]
    [InlineData(true,1,1,false,true,"INCOMPATIBLE","GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true,1,1,true,false,"INCOMPATIBLE","SHIPMENT_FIX_NATIVE_RANGES_NOT_VERIFIED")]
    [InlineData(false,1,1,true,true,"INCOMPATIBLE","DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true,1,1,true,true,"READY","METADATA_ONLY")]
    public void ShipmentFixPairStatusRequiresExactBothAndNativeRanges(bool installation,int own,int partner,
        bool generated,bool shape,string status,string reason)
    {
        var pair=SqlRuntimeOptionalAdapterStatus.Kinds.Where(capability=>SqlShipmentFixAdmission.IsKind(capability.Kind)).ToArray();
        Assert.Equal(2,pair.Length);
        foreach(var capability in pair)
        {
            Assert.True(capability.RequiresGeneratedIdentity);
            var actual=SqlRuntimeOptionalAdapterStatus.Classify(capability,installation,own,true,generated,
                shipmentFixPartner:partner,shipmentFixShape:shape);
            Assert.Equal(status,actual.Status);Assert.Equal(reason,actual.Reason);
        }
    }

    private sealed class GenericAdapter(string kind) : ISqlWriteAdapter
    {
        public string Kind => kind;
        public SqlWriteScopePlan PrepareScope(SqlWriteIntent intent) => throw new NotSupportedException();
        public void Validate(SqlConnection cn, SqlTransaction tx, SqlWriteIntent intent) => throw new NotSupportedException();
        public SqlWriteReceipt Apply(SqlConnection cn, SqlTransaction tx, SqlWriteIntent intent) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(true, 0, true, true, true, "MISSING", "ADAPTER_ROW_MISSING")]
    [InlineData(true, 1, true, true, true, "READY", "METADATA_ONLY")]
    [InlineData(true, -1, true, true, true, "INCOMPATIBLE", "ADAPTER_METADATA_INVALID")]
    [InlineData(true, 2, true, true, true, "INCOMPATIBLE", "ADAPTER_DISABLED")]
    [InlineData(true, 1, false, true, true, "INCOMPATIBLE", "TYPED_ADAPTER_NOT_REGISTERED")]
    [InlineData(false, 0, true, true, true, "INCOMPATIBLE", "DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(false, 2, true, true, true, "INCOMPATIBLE", "DEPLOYMENT_OR_MANIFEST_NOT_VERIFIED")]
    [InlineData(true, 1, true, true, false, "INCOMPATIBLE", "GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(true, 1, true, false, false, "READY", "METADATA_ONLY")]
    public void StatusRequiresExplicitPositiveProofAndNeverConfusesMissingWithDisabled(
        bool installation, int adapter, bool registered, bool generatedRequired, bool generated,
        string state, string reason)
    {
        var result = SqlRuntimeOptionalAdapterStatus.Classify(new("fixture32_kp_copy", generatedRequired),
            installation, adapter, registered, generated);
        Assert.Equal(state, result.Status);
        Assert.Equal(reason, result.Reason);
    }

    [Theory]
    [InlineData(0, "INCOMPATIBLE", "TRASH_RESTORE_MISSING", "BLOCKED")]
    [InlineData(1, "READY", "METADATA_ONLY", "ENABLED_METADATA_ONLY")]
    [InlineData(2, "INCOMPATIBLE", "TRASH_RESTORE_DISABLED", "BLOCKED")]
    [InlineData(-1, "INCOMPATIBLE", "TRASH_RESTORE_METADATA_INVALID", "BLOCKED")]
    public void EmptyKpTrashCannotReportReadyWithoutTheExistingInverse(
        int restore, string state, string reason, string evidence)
    {
        var capability = SqlRuntimeOptionalAdapterStatus.Kinds.Single(x => x.Kind == "fixture32_empty_kp_to_trash");
        var entry = SqlRuntimeOptionalAdapterStatus.Classify(capability, true, 1, true, true, restore);
        Assert.Equal(state, entry.Status);
        Assert.Equal(reason, entry.Reason);
        Assert.Equal(evidence, entry.DeploymentEvidence);
        Assert.Equal("CODE_ONLY_NOT_INSTALLED",
            SqlRuntimeOptionalAdapterStatus.Classify(capability, true, 0, true, true, restore).DeploymentEvidence);
        Assert.Equal("NOT_ASSESSED",
            SqlRuntimeOptionalAdapterStatus.Classify(capability, false, 1, true, true, restore).DeploymentEvidence);
    }

    [Theory]
    [InlineData(0, true, true, "TRASH_RESTORE_MISSING")]
    [InlineData(2, true, true, "TRASH_RESTORE_DISABLED")]
    [InlineData(1, false, true, "GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(1, true, false, "POPULATED_KP_NATIVE_SHAPE_NOT_VERIFIED")]
    [InlineData(1, true, true, "METADATA_ONLY")]
    public void PopulatedMoveNeedsItsOwnCapabilityAndRecoveryProof(int restore, bool slot, bool shape, string reason)
    {
        var capability = SqlRuntimeOptionalAdapterStatus.Kinds.Single(x => x.Kind == "fixture32_populated_kp_to_trash");
        var result = SqlRuntimeOptionalAdapterStatus.Classify(capability, true, 1, true, slot, restore, shape);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(reason == "METADATA_ONLY" ? "READY" : "INCOMPATIBLE", result.Status);
        Assert.Equal("MISSING", SqlRuntimeOptionalAdapterStatus.Classify(capability, true, 0, true, slot, restore, shape).Status);
    }

    [Theory]
    [InlineData(0, true, true, "TRASH_RESTORE_MISSING")]
    [InlineData(2, true, true, "TRASH_RESTORE_DISABLED")]
    [InlineData(1, false, true, "GENERATED_ID_SLOT_NOT_VERIFIED")]
    [InlineData(1, true, false, "KP_PROCUREMENT_NATIVE_SHAPE_NOT_VERIFIED")]
    [InlineData(1, true, true, "METADATA_ONLY")]
    public void SpecialKpMoveNeedsSeparateCapabilityAndNativeRecoveryProof(int restore, bool slot, bool shape, string reason)
    {
        foreach (var kind in new[] { "fixture32_populated_kp_procurement_to_trash", "fixture32_populated_kp_legacy_area_to_trash" })
        {
            var capability = SqlRuntimeOptionalAdapterStatus.Kinds.Single(x => x.Kind == kind);
            var expected = kind.EndsWith("legacy_area_to_trash")
                ? reason.Replace("KP_PROCUREMENT_NATIVE_SHAPE", "KP_LEGACY_AREA_NATIVE_SHAPE") : reason;
            var result = SqlRuntimeOptionalAdapterStatus.Classify(capability, true, 1, true, slot, restore, shape);
            Assert.Equal(expected, result.Reason);
            Assert.Equal(reason == "METADATA_ONLY" ? "READY" : "INCOMPATIBLE", result.Status);
            Assert.Equal("MISSING", SqlRuntimeOptionalAdapterStatus.Classify(capability, true, 0, true, slot, restore, shape).Status);
        }
    }

    [Fact]
    public void TrashRestoreProbeUsesExactExistingBinaryKindAndNeverTakesWriteLocks()
    {
        using var command = new SqlCommand();
        SqlRuntimeOptionalAdapterStatus.BindTrashRestoreProbe(command);
        Assert.Equal("fixture32_trash_restore", command.Parameters["@kind"].Value);
        Assert.Contains("protocol_version=2 AND enabled=1", command.CommandText);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)", command.CommandText);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)", command.CommandText);
        Assert.StartsWith("SELECT", command.CommandText.Trim());
        Assert.DoesNotContain("HOLDLOCK", command.CommandText);
        Assert.DoesNotContain("UPDATE", command.CommandText);
    }

    [Fact]
    public void ProbeBindsNamesAsDataAndDistinguishesCaseOrSpaceAliases()
    {
        using var command = new SqlCommand();
        SqlRuntimeOptionalAdapterStatus.BindAdapterProbe(command, SqlRuntimeOptionalAdapterStatus.Kinds[0]);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind)", command.CommandText);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)", command.CommandText);
        Assert.Contains("COLLATE Latin1_General_100_CI_AI=@kind", command.CommandText);
        Assert.Contains("protocol_version=2", command.CommandText);
        Assert.Contains("enabled=1", command.CommandText);
        Assert.Contains("COUNT(*)", command.CommandText);
        Assert.StartsWith("SELECT", command.CommandText.Trim());
        Assert.DoesNotContain("UPDLOCK", command.CommandText);
        var parameter = Assert.Single(command.Parameters.Cast<SqlParameter>());
        Assert.Equal(SqlDbType.NVarChar, parameter.SqlDbType);
        Assert.Equal("fixture32_kp_copy", parameter.Value);
    }

    [Fact]
    public void PreflightRequiresSameSnapshotAndExactCanonicalDeploymentBeforeCatalogRead()
    {
        Assert.Throws<InvalidOperationException>(() => SqlRuntimeOptionalAdapterStatus.ParseBinding("junk", Guid.NewGuid().ToString("N")));
        Assert.Throws<InvalidOperationException>(() => SqlRuntimeOptionalAdapterStatus.ParseBinding(
            Guid.NewGuid().ToString("N"), "00000000000000000000000000000000"));
        Assert.Throws<InvalidOperationException>(() => SqlRuntimeOptionalAdapterStatus.ParseBinding(
            "A2000000000000000000000000000000", Guid.NewGuid().ToString("N")));
        var deployment = Guid.NewGuid().ToString("N");
        var epoch = Guid.NewGuid();
        Assert.Equal((deployment, epoch), SqlRuntimeOptionalAdapterStatus.ParseBinding(deployment, epoch.ToString("N")));
    }
}
