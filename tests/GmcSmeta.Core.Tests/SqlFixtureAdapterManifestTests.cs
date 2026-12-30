using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlFixtureAdapterManifestTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ManifestPredicateRequiresExactCompleteKindSetAtExactVersion(bool requireDisabled)
    {
        using var command = new SqlCommand();
        var sql = SqlWriteProtocolAdmission.BindAdapterManifest(command, ["kind_a", "kind_b"], requireDisabled);
        Assert.StartsWith("(SELECT COUNT(*) FROM sys.columns", sql);
        Assert.Contains("OBJECT_ID(N'dbo.gmc_write_adapters',N'U')", sql);
        Assert.Contains("user_type_id=system_type_id AND is_nullable=0 AND is_computed=0", sql);
        Assert.Contains("name=N'kind' AND system_type_id=TYPE_ID(N'nvarchar') AND max_length=128", sql);
        Assert.Contains("name=N'protocol_version' AND system_type_id=TYPE_ID(N'int') AND max_length=4", sql);
        Assert.Contains("name=N'enabled' AND system_type_id=TYPE_ID(N'bit') AND max_length=1", sql);
        Assert.EndsWith("(SELECT COUNT(*) FROM dbo.gmc_write_adapters)=@manifestKindCount AND " +
            "NOT EXISTS(SELECT DATALENGTH(expected.kind),CONVERT(varbinary(128),expected.kind) FROM (VALUES (@manifestKind0),(@manifestKind1)) expected(kind) " +
            "EXCEPT SELECT DATALENGTH(kind),CONVERT(varbinary(128),kind) FROM dbo.gmc_write_adapters WHERE protocol_version=2" +
            (requireDisabled ? " AND enabled=0" : "") + ")", sql);
        Assert.Equal(2, command.Parameters["@manifestKindCount"].Value);
        Assert.Equal("kind_a", command.Parameters["@manifestKind0"].Value);
        Assert.Equal("kind_b", command.Parameters["@manifestKind1"].Value);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SqlWriteProtocolAdmission.BindAdapterManifest(command, [], requireDisabled));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SqlWriteProtocolAdmission.BindAdapterManifest(command, new string[513], requireDisabled));
        using var rejected = new SqlCommand();
        Assert.Throws<ArgumentException>(() =>
            SqlWriteProtocolAdmission.BindAdapterManifest(rejected, ["kind_a", "kind_a"], requireDisabled));
        Assert.Throws<ArgumentException>(() =>
            SqlWriteProtocolAdmission.BindAdapterManifest(rejected, ["KIND_A"], requireDisabled));
        Assert.Empty(rejected.Parameters);
    }

    [Fact]
    public void RuntimeBindsPreviousKeysAndIndependentOptionalArchive()
    {
        using var command = new SqlCommand();
        var sql = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command, guidRuntime: false);
        var extension = SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind;
        var prior = SqlWriteProtocolAdmission.Fixture32Kinds.Where(k => k != extension).ToArray();
        Assert.Equal(44, command.Parameters["@manifestKindCount"].Value);
        Assert.Equal(prior, Enumerable.Range(0, 44)
            .Select(i => (string)command.Parameters["@manifestKind" + i].Value!));
        // A same-count rename/replacement must not silently redefine the installed 44-key contract.
        var sortedPrior = System.Text.Encoding.UTF8.GetBytes(string.Join("\n", prior.Order(StringComparer.Ordinal)));
        Assert.Equal("b9a9f12a925b9e6b6aab9aa6627b89e6f3b9efd3d8c6d4734f5442c865889ec8",
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(sortedPrior)));

        // Explicit oracle for all independently reviewed extensions in the legacy
        // runtime manifest, including the previous catalog/people/trash families
        // and the new draft removal. The optional list never changes the 44-key
        // base or its fingerprint, and an absent optional row is not a failure.
        (string Parameter,string Kind)[] extensions =
        [
            ("@manifestLinkedNoteKind", SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind),
            ("@manifestContractHeaderKind", SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind),
            ("@manifestSystemCreateKind", SqlSectionCreateCommand.FixtureKind),
            ("@manifestMaterialSupplierCreateKind", SqlMaterialSupplierCreateCommand.FixtureKind),
            ("@manifestExcelCreateKind", SqlExcelCreateCommand.FixtureKind),
            ("@manifestObjectCreateKind", SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind),
            ("@manifestKpApplicationKind", SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind),
            ("@manifestEmptyDopCreateKind", SqlEmptyDopCreateCommand.FixtureKind),
            ("@manifestEmptyKpCreateKind", SqlEmptyKpCreateCommand.FixtureKind),
            ("@manifestKpArchiveKind", SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind),
            ("@manifestLegalCompany", SqlAgreementCompanyCommand.FixtureKind),
            ("@manifestAgreementAddressKind", SqlOwnedAgreementSubjectCommand.AddressKind),
            ("@manifestAgreementSubjectKind", SqlOwnedAgreementSubjectCommand.FixtureKind),
            ("@manifestKsCustomerSignerKind", "fixture32_ks_customer_signer"),
            ("@manifestObjectArchiveKind", SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind),
            ("@manifestMaterialUnitKind", SqlMaterialComponentUnitCommand.FixtureKind),
            ("@manifestCatalogRenameKind", SqlCatalogRenameCommand.FixtureKind),
            ("@manifestCatalogMergeKind", SqlCatalogUnusedMergeCommand.FixtureKind),
            ("@manifestCatalogHistoryMergeKind", SqlCatalogUnusedMergeCommand.HistoryKind),
            ("@manifestCatalogLeafMergeKind", SqlCatalogLeafMergeCommand.FixtureKind),
            ("@manifestCatalogDeleteKind", SqlCatalogDeleteCommand.FixtureKind),
            ("@manifestCompanyContactKind", SqlCompanyContactCommand.FixtureKind),
            ("@manifestCompanyCreateKind", SqlCompanyCreateCommand.FixtureKind),
            ("@manifestCompanyDeleteKind", SqlCompanyDeleteCommand.FixtureKind),
            ("@manifestCompanyMetadataKind", SqlCompanyMetadataCommand.FixtureKind),
            ("@manifestStandardRateTransferKind", SqlServerRateTransfer.OwnedCommand.FixtureKind),
            ("@manifestKpCopyKind", SqlKpCopyCommand.FixtureKind),
            ("@manifestSystemCopyKind", SqlSystemCopyCommand.FixtureKind),
            ("@manifestPositionToSectionKind", SqlPositionToSectionCommand.FixtureKind),
            ("@manifestAreaBySystemKind", SqlAreaBySystemCommand.FixtureKind),
            ("@manifestEmptyKpTrashKind", SqlServerWorkspace.SqlEmptyKpTrashCommand.FixtureKind),
            ("@manifestPopulatedKpTrashKind", SqlServerWorkspace.SqlEmptyKpTrashCommand.PopulatedFixtureKind),
            ("@manifestProcurementKpTrashKind", SqlServerWorkspace.SqlEmptyKpTrashCommand.ProcurementFixtureKind),
            ("@manifestLegacyAreaKpTrashKind", SqlServerWorkspace.SqlEmptyKpTrashCommand.LegacyAreaFixtureKind),
            ("@manifestFirstReceiptKind", SqlServerProcurement.OwnedFirstReceipt.FixtureKind),
            ("@manifestEmptyLegalTransferKind", SqlServerWorkspace.SqlOwnedLegalTransfer.FixtureKind),
            ("@manifestEmptyDopTrashKind", SqlServerTrash.SqlEmptyDopTrashCommand.FixtureKind),
            ("@manifestEmptyDopRestoreKind", SqlServerTrash.SqlEmptyDopTrashRestoreCommand.FixtureKind),
            ("@manifestShipmentCreateKind", SqlServerShipments.OwnedShipmentCreate.FixtureKind),
            ("@manifestShipmentDeleteKind", SqlServerShipments.OwnedShipmentDelete.FixtureKind),
            ("@manifestShipmentHeaderKind", SqlServerShipments.OwnedShipmentHeader.FixtureKind),
            ("@manifestShipmentRemoveRowsKind", SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind),
            ("@manifestOrderIssueKind", SqlOrderIssueCommand.FixtureKind),
            ("@manifestPersonActiveKind", SqlCarActiveCommand.PersonFixtureKind),
            ("@manifestEmptyObjectTrashKind",SqlServerWorkspace.SqlEmptyObjectTrashCommand.FixtureKind),
            ("@manifestShipmentAddRowsKind",SqlServerShipments.OwnedShipmentAddRows.FixtureKind),
            ("@manifestListIssueKind", SqlAccessListIssueCommand.FixtureKind),
            ("@manifestNextReceiptKind",SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind),
            ("@manifestSupplierDirectoryCreateKind",SqlSupplierDirectoryCreateCommand.FixtureKind),
            ("@manifestPersonCreateKind",SqlPersonCreateCommand.FixtureKind),
            ("@manifestCarCreateKind",SqlCarCreateCommand.FixtureKind),
            ("@manifestPersonReorderKind",SqlDirectoryReorderCommand.PersonFixtureKind),
            ("@manifestCarReorderKind",SqlDirectoryReorderCommand.FixtureKind),
            ("@manifestPersonDeleteKind",SqlPersonDeleteCommand.FixtureKind),
            ("@manifestThirdReceiptKind",SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind),
            ("@manifestShipmentDraftQuantityKind",SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind),
            ("@manifestCarDeleteKind",SqlCarDeleteCommand.FixtureKind),
            ("@manifestShipmentFixKind",SqlShipmentFixAdmission.FixKind),
            ("@manifestShipmentUnfixKind",SqlShipmentFixAdmission.UnfixKind),
            ("@manifestAgreementDateKind",SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind),
            ("@manifestObjectReturnKind",SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind)
        ];
        Assert.Equal(61, extensions.Length);
        Assert.Equal(106, command.Parameters.Count); // 44 base keys + one count + 57 previous, two paired, DATE and object return.
        Assert.Equal(61, extensions.Select(item=>item.Kind).Distinct(StringComparer.Ordinal).Count());
        var expectedNames = Enumerable.Range(0, 44).Select(i => "@manifestKind" + i)
            .Append("@manifestKindCount").Concat(extensions.Select(e => e.Parameter)).Order(StringComparer.Ordinal);
        Assert.Equal(expectedNames, command.Parameters.Cast<SqlParameter>().Select(p=>p.ParameterName).Order(StringComparer.Ordinal));
        var independent = Enumerable.Range(5, 40).Except([15, 36, 37, 41]).Append(46).Append(48).Append(49).Append(50).Append(51).Append(52).Append(53).Append(56).Append(59).Append(60).ToHashSet();
        for (var index=0; index<extensions.Length; index++)
        {
            var (name,kind)=extensions[index];
            var parameter=command.Parameters[name];
            Assert.Equal(kind,parameter.Value);
            Assert.Equal(System.Data.SqlDbType.NVarChar,parameter.SqlDbType);
            Assert.Equal(64,parameter.Size);
            Assert.DoesNotContain(kind,prior);
            var enabledOnly=index is 57 or 58 or 59 or 60 ? " AND enabled=1" : "";
            Assert.Contains($"MAX(CASE WHEN protocol_version=2{enabledOnly} AND DATALENGTH(kind)=DATALENGTH({name}) AND CONVERT(varbinary(128),kind)=" +
                $"CONVERT(varbinary(128),{name}) THEN 1 ELSE 0 END) AS k{index}",sql);
            if(independent.Contains(index))
                Assert.Contains($" + CASE WHEN flags.k{index}=1 THEN 1 ELSE 0 END",sql);
        }

        Assert.StartsWith("(SELECT COUNT(*) FROM sys.columns", sql);
        Assert.Contains("SELECT COUNT(*) AS total,MAX(CASE WHEN", sql);
        Assert.Contains("flags.total=(@manifestKindCount + CASE WHEN flags.k0=1", sql);
        Assert.Contains("flags.k0=1 THEN CASE WHEN flags.k1=1",sql);
        Assert.Contains("flags.k1=1 THEN CASE WHEN flags.k2=1",sql);
        Assert.Contains("flags.k2=1 THEN CASE WHEN flags.k3=1",sql);
        Assert.Contains("flags.k3=1 THEN CASE WHEN flags.k4=1",sql);
        Assert.Contains("THEN 5 ELSE 4 END ELSE 3 END ELSE 2 END ELSE 1 END ELSE 0 END + CASE WHEN", sql);
        Assert.Contains(" + CASE WHEN flags.k2=1 AND flags.k15=1 THEN 1 ELSE 0 END",sql);
        Assert.Contains(" + CASE WHEN flags.k36=1 AND flags.k37=1 THEN 2 ELSE 0 END",sql);
        Assert.Contains(" + CASE WHEN flags.k41=1 AND flags.k40=1 AND flags.k39=1 THEN 1 ELSE 0 END", sql);
        Assert.Contains(" + CASE WHEN flags.k45=1 AND flags.k41=1 AND flags.k40=1 AND flags.k39=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(" + CASE WHEN flags.k45=1 THEN 1 ELSE 0 END",sql);
        Assert.Contains(" + CASE WHEN flags.k55=1 AND flags.k45=1 AND flags.k41=1 AND flags.k40=1 AND flags.k39=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(" + CASE WHEN flags.k55=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlServerShipments.OwnedShipmentDraftQuantity.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        // Same-count unknown/renamed keys fail: exact base set AND the
        // aggregate of recognized binary optional flags are required.
        Assert.Contains("expected(kind) EXCEPT SELECT DATALENGTH(kind),CONVERT(varbinary(128),kind)", sql);
        Assert.DoesNotContain("EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifest",sql);
        Assert.DoesNotContain("enabled=0", sql);
        Assert.DoesNotContain(SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlServerShipments.OwnedShipmentRemoveRows.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(SqlServerShipments.OwnedShipmentAddRows.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlServerShipments.OwnedShipmentAddRows.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(SqlAccessListIssueCommand.FixtureKind, SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlAccessListIssueCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(" + CASE WHEN flags.k46=1 THEN 1 ELSE 0 END", sql);
        Assert.Contains(" + CASE WHEN flags.k34=1 AND flags.k47=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(" + CASE WHEN flags.k47=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlServerProcurement.OwnedFirstReceipt.NextFixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(" + CASE WHEN flags.k34=1 AND flags.k47=1 AND flags.k54=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(" + CASE WHEN flags.k54=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlServerProcurement.OwnedFirstReceipt.ThirdFixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(" + CASE WHEN flags.k48=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlSupplierDirectoryCreateCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlSupplierDirectoryCreateCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(" + CASE WHEN flags.k49=1 THEN 1 ELSE 0 END",sql);
        Assert.Contains(" + CASE WHEN flags.k50=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlPersonCreateCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlPersonCreateCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(SqlCarCreateCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlCarCreateCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(" + CASE WHEN flags.k51=1 THEN 1 ELSE 0 END",sql);
        Assert.Contains(" + CASE WHEN flags.k52=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlDirectoryReorderCommand.PersonFixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlDirectoryReorderCommand.PersonFixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(SqlDirectoryReorderCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlDirectoryReorderCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(" + CASE WHEN flags.k53=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlPersonDeleteCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlPersonDeleteCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(" + CASE WHEN flags.k56=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlCarDeleteCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlCarDeleteCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(" + CASE WHEN flags.k57=1 AND flags.k58=1 AND flags.k45=1 AND flags.k41=1 AND flags.k40=1 AND flags.k39=1 THEN 2 ELSE 0 END",sql);
        Assert.DoesNotContain(" + CASE WHEN flags.k57=1 THEN",sql);
        Assert.DoesNotContain(" + CASE WHEN flags.k58=1 THEN",sql);
        Assert.Contains(" + CASE WHEN flags.k59=1 THEN 1 ELSE 0 END",sql);
        Assert.Contains(" + CASE WHEN flags.k60=1 THEN 1 ELSE 0 END",sql);
        Assert.DoesNotContain(SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlServerProcurement.OwnedFirstReceipt.ObjectReturnFixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.DoesNotContain(SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
        Assert.DoesNotContain(SqlServerWorkspace.SqlAgreementDateCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        foreach(var kind in new[]{SqlShipmentFixAdmission.FixKind,SqlShipmentFixAdmission.UnfixKind})
        {
            Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.RuntimeInstallKinds);
            Assert.DoesNotContain(kind,SqlWriteProtocolAdmission.Fixture32Kinds);
        }
    }

    [Fact]
    public void NewInstallStillRequiresAll45DisabledAndNewWritesRequireExplicitEnabledKind()
    {
        using var installer = new SqlCommand();
        var kinds = SqlWriteProtocolAdmission.Fixture32Kinds.ToArray();
        var installSql = SqlWriteProtocolAdmission.BindAdapterManifest(installer, kinds, requireDisabled: true);
        Assert.Equal(45, installer.Parameters["@manifestKindCount"].Value);
        Assert.Contains(SqlCarActiveCommand.FixtureKind, kinds);
        Assert.DoesNotContain(SqlSectionCreateCommand.FixtureKind, kinds);
        Assert.DoesNotContain(SqlMaterialSupplierCreateCommand.FixtureKind, kinds);
        Assert.DoesNotContain(SqlExcelCreateCommand.FixtureKind, kinds);
        Assert.DoesNotContain(SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind, kinds);
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind));
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlExcelCreateCommand.FixtureKind));
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlMaterialSupplierCreateCommand.FixtureKind));
        Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(SqlSectionCreateCommand.FixtureKind));
        Assert.EndsWith("WHERE protocol_version=2 AND enabled=0)", installSql);
        Assert.DoesNotContain("@manifestLinkedNoteKind", installSql);
        using var writer = new SqlCommand();
        var extension = SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind;
        var intent = new SqlWriteIntent(Guid.NewGuid(), Guid.NewGuid(), extension,
            [new(new(SqlWriteEntity.Position, 1, "procurement_note_create"), SqlWriteValue.From(null), SqlWriteValue.From("x"))],
            protocolEpoch: Guid.NewGuid());
        SqlWriteProtocolAdmission.AppendEnter(writer, intent, schema32FixtureNonce: Guid.NewGuid().ToString("N"));
        Assert.Contains("@manifestLinkedNoteKind", writer.CommandText);
        Assert.Contains("WHERE kind=@kind AND protocol_version=2 AND enabled=1", writer.CommandText);
        Assert.Contains("DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)",
            writer.CommandText);
        Assert.Equal(extension, writer.Parameters["@kind"].Value);
    }

    [Fact]
    public void AgreementSubjectAdmitsExactlyOneOwnedManifestWithoutDuplicateParameters()
    {
        var nonce = Guid.NewGuid().ToString("N");
        var subject = new SqlOwnedAgreementSubjectCommand(nonce,
            new(Guid.NewGuid(), 5, 6, 7, "ДС-7", "Старый предмет"), "Новый предмет",
            Guid.NewGuid(), Guid.NewGuid());
        using var expected = new SqlCommand();
        var manifest = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(expected);
        using var command = new SqlCommand();
        SqlWriteProtocolAdmission.AppendEnter(command, subject.Intent, schema32FixtureNonce: nonce);
        var parameters = command.Parameters.Cast<SqlParameter>().ToArray();
        Assert.Equal(parameters.Length, parameters.Select(p => p.ParameterName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(expected.Parameters.Cast<SqlParameter>().Select(Shape),
            parameters.Where(p => p.ParameterName.StartsWith("@manifest", StringComparison.Ordinal)).Select(Shape));
        Assert.Single(command.CommandText.Split("IF NOT (" + manifest + ")", StringSplitOptions.None).Skip(1));
        Assert.Contains(SqlWriteProtocolAdmission.Fixture32SchemaPredicate, command.CommandText);
        Assert.Contains("WHERE kind=@kind AND protocol_version=2 AND enabled=1" +
            " AND DATALENGTH(kind)=DATALENGTH(@kind) AND CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@kind)",
            command.CommandText);
        Assert.Equal(subject.Kind, command.Parameters["@kind"].Value);
        Assert.Contains(SqlWriteProtocolAdmission.CompleteGuardCoveragePredicate, command.CommandText);

        using var legacy = new SqlCommand();
        Assert.Throws<InvalidOperationException>(() => SqlWriteProtocolAdmission.AppendEnter(legacy, subject.Intent));
        Assert.DoesNotContain("sp_set_session_context", legacy.CommandText);

        static (string Name, System.Data.SqlDbType Type, int Size, object? Value) Shape(SqlParameter p) =>
            (p.ParameterName, p.SqlDbType, p.Size, p.Value);
    }
}
