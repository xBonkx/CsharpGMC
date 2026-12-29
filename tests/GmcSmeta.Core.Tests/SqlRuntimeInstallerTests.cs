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

    [Theory]
    [InlineData("contracts","form","nvarchar(32)","nvarchar",32,64,0)]
    [InlineData("contracts","locked","bit","bit",1,1,1)]
    [InlineData("contracts","locked_by","nvarchar(64)","nvarchar",128,128,0)]
    [InlineData("contracts","stage_rest","bit","bit",1,1,1)]
    [InlineData("contracts","discount_percent","float","float",8,8,53)]
    [InlineData("acts","pnr_amount","float","float",8,8,53)]
    [InlineData("acts","rows_exact","bit","bit",1,1,1)]
    [InlineData("acts","gross_adjustment_cents","bigint","bigint",8,8,19)]
    [InlineData("acts","discount_percent","float","float",8,8,53)]
    [InlineData("acts","section_amounts_json","nvarchar(max)","nvarchar",-1,-1,0)]
    [InlineData("acts","discount_override","bit","bit",1,1,1)]
    [InlineData("acts","manual_total_cents","bigint","bigint",8,8,19)]
    [InlineData("act_lines","work_price","float","float",8,8,53)]
    [InlineData("act_lines","qty_formula","nvarchar(max)","nvarchar",-1,-1,0)]
    [InlineData("objects","form","nvarchar(32)","nvarchar",64,64,0)]
    [InlineData("attachments","role","nvarchar(32)","nvarchar",64,64,0)]
    [InlineData("attachments","is_primary","bit","bit",1,1,1)]
    public void ActualLegacyStorageShapeOnlyPermitsLosslessNonNullPreparation(string table,string name,
        string sqlType,string nativeType,int sourceLength,int targetLength,int precision)
    {
        var key=$"[dbo].[{table}].[{name}]";
        Assert.Equal(targetLength,SqlRuntimeSchemaPreparation.LegacyCanonicalLength(key,sqlType,nativeType,sourceLength,precision,0,true));
        Assert.Equal(targetLength,SqlRuntimeSchemaPreparation.LegacyCanonicalLength(key,sqlType,nativeType,targetLength,precision,0,false));
        Assert.Null(SqlRuntimeSchemaPreparation.LegacyCanonicalLength(key,sqlType,nativeType,sourceLength+1,precision,0,true));
        Assert.Null(SqlRuntimeSchemaPreparation.LegacyCanonicalLength(key,sqlType,nativeType,sourceLength,precision+1,0,true));
        Assert.Null(SqlRuntimeSchemaPreparation.LegacyCanonicalLength(key,sqlType,nativeType,sourceLength,precision,1,true));
        Assert.Null(SqlRuntimeSchemaPreparation.LegacyCanonicalLength(key+"x",sqlType,nativeType,sourceLength,precision,0,true));
        var collation=nativeType=="nvarchar"?"Latin1_General_100_BIN2":null;
        var c=new SqlWriteSchemaReview.Column(table,name,nativeType,targetLength,precision,0,false,false,false,collation,true);
        var sql=SqlRuntimeSchemaPreparation.AlterSql(c,"DF_original","((0))");
        Assert.True(sql.IndexOf(" IS NULL",StringComparison.Ordinal)<sql.IndexOf("DROP CONSTRAINT",StringComparison.Ordinal));
        Assert.Contains("THROW 51006",sql);
        Assert.Contains("NOT NULL;",sql);
        Assert.Contains("ADD CONSTRAINT [DF_original] DEFAULT ((0))",sql);
        Assert.DoesNotContain("UPDATE ",sql);
        if(collation is not null)Assert.Contains(" COLLATE "+collation,sql);
        Assert.Throws<InvalidOperationException>(()=>SqlRuntimeSchemaPreparation.AlterSql(c with {Nullable=true},"DF_original","((0))"));
        Assert.Throws<InvalidOperationException>(()=>SqlRuntimeSchemaPreparation.AlterSql(c,null,null));
    }

}
