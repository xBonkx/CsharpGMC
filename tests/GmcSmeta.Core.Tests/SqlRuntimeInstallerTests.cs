using System.Reflection;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlRuntimeInstallerTests
{
    private const string Database="GmcSmetaPilot_Test_Explicit";
    private const string Connection="Server=localhost;Database="+Database+";Integrated Security=true;Encrypt=true;TrustServerCertificate=false";

    [Fact]
    public void ExactLocalWindowsTargetKeepsVerifiedTlsAndDisablesImplicitReconnect()
    {
        var target=new SqlRuntimeInstallTarget(Connection,Environment.MachineName,Database,Guid.NewGuid());
        var settings=new SqlConnectionStringBuilder(target.ConnectionString);
        Assert.False(settings.TrustServerCertificate);
        Assert.Equal(SqlConnectionEncryptOption.Mandatory,settings.Encrypt);
        Assert.False(settings.Pooling); Assert.False(settings.Enlist);
        Assert.Equal(0,settings.ConnectRetryCount);
    }

    [Theory]
    [InlineData("Data Source","other-server")]
    [InlineData("Data Source","(localdb)\\GmcSqlConcur_12345678")]
    [InlineData("Initial Catalog","Other")]
    [InlineData("TrustServerCertificate",true)]
    [InlineData("Encrypt",false)]
    [InlineData("MultipleActiveResultSets",true)]
    [InlineData("Integrated Security",false)]
    [InlineData("User ID","sa")]
    [InlineData("HostNameInCertificate","override")]
    public void AlteredTargetOrWeakenedTransportFailsBeforeSql(string key,object value)
    {
        var altered=new SqlConnectionStringBuilder(Connection) {[key]=value};
        Assert.Throws<InvalidOperationException>(()=>new SqlRuntimeInstallTarget(altered.ConnectionString,
            Environment.MachineName,Database,Guid.NewGuid()));
    }

    [Fact]
    public void EmptyGuidOrDifferentMachineCannotAuthorizeInstallation()
    {
        Assert.Throws<InvalidOperationException>(()=>new SqlRuntimeInstallTarget(Connection,Environment.MachineName,Database,Guid.Empty));
        Assert.Throws<InvalidOperationException>(()=>new SqlRuntimeInstallTarget(Connection,"other-machine",Database,Guid.NewGuid()));
        var working=new SqlConnectionStringBuilder(Connection){InitialCatalog="GmcSmetaPilot_Cutover_Office"};
        Assert.Throws<InvalidOperationException>(()=>new SqlRuntimeInstallTarget(working.ConnectionString,Environment.MachineName,working.InitialCatalog,Guid.NewGuid()));
    }

    [Fact]
    public void RuntimeInstallUsesTheClosedRegistryIncludingOptionalCreators()
    {
        var kinds=SqlWriteProtocolAdmission.RuntimeInstallKinds;
        // The 61 exact registered kinds plus system copy, position transfer,
        // order issue, agreement company, catalog rename and company contacts. The installer
        // still checks catalog's physical ranges before enabling that kind.
        Assert.Equal(74,kinds.Length);
        Assert.Contains(SqlCompanyContactCommand.FixtureKind,kinds);
        Assert.Contains(SqlCompanyCreateCommand.FixtureKind,kinds);
        Assert.Contains(SqlCompanyDeleteCommand.FixtureKind,kinds);
        Assert.Contains(SqlCompanyMetadataCommand.FixtureKind,kinds);
        Assert.Contains(SqlAgreementCompanyCommand.FixtureKind,kinds);
        Assert.Contains(SqlCatalogRenameCommand.FixtureKind,kinds);
        Assert.Contains(SqlCatalogUnusedMergeCommand.FixtureKind,kinds);
        Assert.Contains(SqlCatalogUnusedMergeCommand.HistoryKind,kinds);
        Assert.Contains(SqlCatalogLeafMergeCommand.FixtureKind,kinds);
        Assert.Contains(SqlCatalogDeleteCommand.FixtureKind,kinds);
        Assert.Contains(SqlOrderIssueCommand.FixtureKind,kinds);
        Assert.Contains(SqlFinancialGraphCommand.FixtureKind,kinds);
        using var manifest = new Microsoft.Data.SqlClient.SqlCommand();
        Assert.NotEmpty(SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(manifest));
        Assert.Contains(SqlPositionToSectionCommand.FixtureKind,kinds);
        Assert.DoesNotContain(SqlPositionToSectionCommand.FixtureKind,SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(SqlSystemCopyCommand.FixtureKind,kinds);
        Assert.DoesNotContain(SqlSystemCopyCommand.FixtureKind, SqlWriteProtocolAdmission.Fixture32Kinds);
        Assert.Contains(SqlServerWorkspace.SqlKpApplicationCommand.FixtureKind,kinds);
        Assert.Contains(SqlEmptyDopCreateCommand.FixtureKind,kinds);
        Assert.Equal(kinds.Length,kinds.Distinct(StringComparer.Ordinal).Count());
        Assert.All(kinds,k=>Assert.True(SqlWriteProtocolAdmission.IsFixture32Kind(k)));
        Assert.Contains(SqlEmptyKpCreateCommand.FixtureKind,kinds);
        Assert.Contains(SqlServerWorkspace.SqlObjectCreateCommand.FixtureKind,kinds);
    }

    [Fact]
    public void ExistingDatabaseHasASeparateAdministrativeInstallRoute()
    {
        var type = typeof(SqlWriteProtocolSchema).Assembly.GetType("GmcSmeta.Core.Db.SqlRuntimeInstaller");
        Assert.NotNull(type);
        Assert.NotNull(type.GetMethod("Install", BindingFlags.NonPublic | BindingFlags.Static));
    }

    [Fact]
    public void LegacyStoragePreparationIsSeparateFromAdmissionAndFixtureInstallers()
    {
        var type = typeof(SqlWriteProtocolSchema).Assembly.GetType("GmcSmeta.Core.Db.SqlRuntimeSchemaPreparation");
        Assert.NotNull(type);
        Assert.NotNull(type.GetMethod("PlannedShape", BindingFlags.NonPublic | BindingFlags.Static));
    }

    [Fact]
    public void StorageChangeMustCarryTheOriginalDefaultConstraint()
    {
        var column=new SqlWriteSchemaReview.Column("systems","order","int",4,10,0,false,false,false,null,true);
        var sql=SqlRuntimeSchemaPreparation.AlterSql(column,"DF_original]name","((0))");
        Assert.True(sql.IndexOf("NOT BETWEEN",StringComparison.Ordinal)<sql.IndexOf("DROP CONSTRAINT",StringComparison.Ordinal));
        Assert.Contains("DROP CONSTRAINT [DF_original]]name]",sql);
        Assert.Contains("ADD CONSTRAINT [DF_original]]name] DEFAULT ((0)) FOR [order]",sql);
        Assert.Throws<InvalidOperationException>(()=>SqlRuntimeSchemaPreparation.AlterSql(column,"DF_lost",null));
        Assert.DoesNotContain("DROP CONSTRAINT",SqlRuntimeSchemaPreparation.AlterSql(column,null,null));
    }
}
