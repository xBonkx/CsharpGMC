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
        var sql = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(command);
        var extension = SqlServerProcurement.OwnedLinkedNoteCreate.FixtureKind;
        var prior = SqlWriteProtocolAdmission.Fixture32Kinds.Where(k => k != extension).ToArray();
        Assert.Equal(44, command.Parameters["@manifestKindCount"].Value);
        Assert.Equal(prior, Enumerable.Range(0, 44)
            .Select(i => (string)command.Parameters["@manifestKind" + i].Value!));
        // A same-count rename/replacement must not silently redefine the installed 44-key contract.
        var sortedPrior = System.Text.Encoding.UTF8.GetBytes(string.Join("\n", prior.Order(StringComparer.Ordinal)));
        Assert.Equal("b9a9f12a925b9e6b6aab9aa6627b89e6f3b9efd3d8c6d4734f5442c865889ec8",
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(sortedPrior)));
        Assert.Equal(84, command.Parameters.Count); // 44 keys, one count, thirty-nine named extensions.
        Assert.Equal(SqlOrderIssueCommand.FixtureKind, command.Parameters["@manifestOrderIssueKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestOrderIssueKind)", sql);
        Assert.Equal(SqlOwnedAgreementSubjectCommand.AddressKind,command.Parameters["@manifestAgreementAddressKind"].Value);
        Assert.Equal(SqlCatalogRenameCommand.FixtureKind, command.Parameters["@manifestCatalogRenameKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCatalogRenameKind)", sql);
        Assert.DoesNotContain(SqlCatalogRenameCommand.FixtureKind, prior);
        Assert.Equal(SqlCatalogUnusedMergeCommand.FixtureKind,command.Parameters["@manifestCatalogMergeKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCatalogMergeKind)",sql);
        Assert.DoesNotContain(SqlCatalogUnusedMergeCommand.FixtureKind,prior);
        Assert.Equal(SqlCatalogUnusedMergeCommand.HistoryKind,command.Parameters["@manifestCatalogHistoryMergeKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCatalogHistoryMergeKind)",sql);
        Assert.DoesNotContain(SqlCatalogUnusedMergeCommand.HistoryKind,prior);
        Assert.Equal(SqlCatalogLeafMergeCommand.FixtureKind,command.Parameters["@manifestCatalogLeafMergeKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCatalogLeafMergeKind)",sql);
        Assert.DoesNotContain(SqlCatalogLeafMergeCommand.FixtureKind,prior);
        Assert.Equal(SqlCatalogDeleteCommand.FixtureKind,command.Parameters["@manifestCatalogDeleteKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCatalogDeleteKind)",sql);
        Assert.DoesNotContain(SqlCatalogDeleteCommand.FixtureKind,prior);
        Assert.Equal(SqlCompanyContactCommand.FixtureKind,command.Parameters["@manifestCompanyContactKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCompanyContactKind)",sql);
        Assert.DoesNotContain(SqlCompanyContactCommand.FixtureKind,prior);
        Assert.Equal(SqlCompanyCreateCommand.FixtureKind,command.Parameters["@manifestCompanyCreateKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCompanyCreateKind)",sql);
        Assert.DoesNotContain(SqlCompanyCreateCommand.FixtureKind,prior);
        Assert.Equal(SqlCompanyDeleteCommand.FixtureKind,command.Parameters["@manifestCompanyDeleteKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCompanyDeleteKind)",sql);
        Assert.DoesNotContain(SqlCompanyDeleteCommand.FixtureKind,prior);
        Assert.Equal(SqlCompanyMetadataCommand.FixtureKind,command.Parameters["@manifestCompanyMetadataKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestCompanyMetadataKind)",sql);
        Assert.DoesNotContain(SqlCompanyMetadataCommand.FixtureKind,prior);
        Assert.Equal("fixture32_ks_customer_signer", command.Parameters["@manifestKsCustomerSignerKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestKsCustomerSignerKind)", sql);
        Assert.Equal(SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind, command.Parameters["@manifestKpApplicationKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestKpApplicationKind)", sql);
        Assert.DoesNotContain(SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind, prior);
        Assert.Equal(SqlEmptyDopCreateCommand.FixtureKind, command.Parameters["@manifestEmptyDopCreateKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestEmptyDopCreateKind)", sql);
        Assert.DoesNotContain(SqlEmptyDopCreateCommand.FixtureKind, prior);
        var extensionParameter = command.Parameters["@manifestLinkedNoteKind"];
        Assert.Equal(System.Data.SqlDbType.NVarChar, extensionParameter.SqlDbType);
        Assert.Equal(64, extensionParameter.Size);
        Assert.Equal(extension, extensionParameter.Value);
        Assert.StartsWith("(SELECT COUNT(*) FROM sys.columns", sql);
        Assert.Contains("flags.total=(@manifestKindCount + CASE WHEN flags.k0=1", sql);
        Assert.Contains("SELECT COUNT(*) AS total,MAX(CASE WHEN", sql);
        Assert.DoesNotContain("EXISTS(SELECT 1 FROM dbo.gmc_write_adapters WHERE protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifest",sql);
        Assert.Contains("MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifestLinkedNoteKind)", sql);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestLinkedNoteKind)", sql);
        Assert.Equal(SqlServerWorkspace.SqlContractHeaderCommand.FixtureKind, command.Parameters["@manifestContractHeaderKind"].Value);
        Assert.Contains("MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifestContractHeaderKind)", sql);
        Assert.Contains("flags.k0=1 THEN CASE WHEN flags.k1=1",sql);
        Assert.Equal(SqlSectionCreateCommand.FixtureKind, command.Parameters["@manifestSystemCreateKind"].Value);
        Assert.Contains("MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifestSystemCreateKind)", sql);
        Assert.Contains("flags.k1=1 THEN CASE WHEN flags.k2=1",sql);
        Assert.Equal(SqlMaterialSupplierCreateCommand.FixtureKind, command.Parameters["@manifestMaterialSupplierCreateKind"].Value);
        Assert.Contains("MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifestMaterialSupplierCreateKind)", sql);
        Assert.Contains("flags.k2=1 THEN CASE WHEN flags.k3=1",sql);
        Assert.Equal(SqlExcelCreateCommand.FixtureKind, command.Parameters["@manifestExcelCreateKind"].Value);
        Assert.Contains("MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifestExcelCreateKind)", sql);
        Assert.Contains("flags.k3=1 THEN CASE WHEN flags.k4=1",sql);
        Assert.Contains("THEN 5 ELSE 4 END ELSE 3 END ELSE 2 END ELSE 1 END ELSE 0 END + CASE WHEN", sql);
        Assert.Equal(SqlServerWorkspace.SqlKpArchiveCommand.FixtureKind, command.Parameters["@manifestKpArchiveKind"].Value);
        Assert.Contains("MAX(CASE WHEN protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifestKpArchiveKind) AND CONVERT(varbinary(128),kind)=" +
            "CONVERT(varbinary(128),@manifestKpArchiveKind) THEN 1 ELSE 0 END) AS k9",sql);
        Assert.Contains(" + CASE WHEN flags.k9=1 THEN 1 ELSE 0 END",sql);
        Assert.Equal(SqlOwnedAgreementSubjectCommand.FixtureKind, command.Parameters["@manifestAgreementSubjectKind"].Value);
        Assert.Equal(SqlServerWorkspace.SqlObjectArchiveCommand.FixtureKind, command.Parameters["@manifestObjectArchiveKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestObjectArchiveKind)", sql);
        Assert.Contains("expected(kind) EXCEPT SELECT DATALENGTH(kind),CONVERT(varbinary(128),kind)", sql);
        Assert.Equal(SqlServerShipments.OwnedShipmentCreate.FixtureKind, command.Parameters["@manifestShipmentCreateKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestShipmentCreateKind)", sql);
        Assert.Equal(SqlServerShipments.OwnedShipmentDelete.FixtureKind, command.Parameters["@manifestShipmentDeleteKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestShipmentDeleteKind)", sql);
        Assert.Equal(SqlServerShipments.OwnedShipmentHeader.FixtureKind, command.Parameters["@manifestShipmentHeaderKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestShipmentHeaderKind)", sql);
        Assert.Equal(SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind, command.Parameters["@manifestObjectCreateKind"].Value);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestObjectCreateKind)", sql);
        Assert.DoesNotContain(SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind, prior);
        Assert.DoesNotContain("enabled=0", sql);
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
