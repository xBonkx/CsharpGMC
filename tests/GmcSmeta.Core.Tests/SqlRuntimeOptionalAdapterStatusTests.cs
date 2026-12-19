using System.Data;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlRuntimeOptionalAdapterStatusTests
{
    [Fact]
    public void PreflightReportsFourKindsWithoutChangingDefaultInstallOrFixtureManifest()
    {
        Assert.Equal(new[] { "fixture32_kp_copy", "fixture32_kp_rate_transfer", "fixture32_area_by_system", "fixture32_empty_kp_to_trash" },
            SqlRuntimeOptionalAdapterStatus.Kinds.Select(x => x.Kind));
        Assert.Equal(new[] { true, false, true, true },
            SqlRuntimeOptionalAdapterStatus.Kinds.Select(x => x.RequiresGeneratedIdentity));
        Assert.DoesNotContain(SqlWriteProtocolAdmission.RuntimeInstallKinds,
            name => SqlRuntimeOptionalAdapterStatus.Kinds.Any(x => x.Kind == name));
        Assert.DoesNotContain(SqlWriteProtocolAdmission.Fixture32Kinds,
            name => SqlRuntimeOptionalAdapterStatus.Kinds.Any(x => x.Kind == name));
        Assert.Equal(new[] { "fixture32_kp_rate_transfer" }, SqlRuntimeOptionalAdapterStatus.Kinds
            .Where(item => SqlWriteProtocolAdmission.IsFixture32Kind(item.Kind)).Select(item => item.Kind));
        Assert.Equal("REQUIRES_ADMITTED_RUNTIME_CAPABILITY", SqlRuntimeOptionalAdapterStatus.LiveActivation);
    }

    [Fact]
    public void StandardRuntimeManifestAcceptsOnlyTheExactProtectedRateExtension()
    {
        using var runtime = new SqlCommand();
        var predicate = SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(runtime);
        Assert.Equal("fixture32_kp_rate_transfer", runtime.Parameters["@manifestStandardRateTransferKind"].Value);
        Assert.Contains("protocol_version=2 AND DATALENGTH(kind)=DATALENGTH(@manifestStandardRateTransferKind)", predicate);
        Assert.Contains("CONVERT(varbinary(128),kind)=CONVERT(varbinary(128),@manifestStandardRateTransferKind)", predicate);
        Assert.Contains("(SELECT COUNT(*) FROM dbo.gmc_write_adapters)=", predicate);
        Assert.Equal(57, SqlWriteProtocolAdmission.RuntimeInstallKinds.Length);
        Assert.False(SqlWriteProtocolAdmission.IsFixture32Kind("FIXTURE32_KP_RATE_TRANSFER"));
        using var fixture = new SqlCommand();
        var fixturePredicate = SqlWriteProtocolAdmission.BindAdapterManifest(
            fixture, SqlWriteProtocolAdmission.Fixture32Kinds.ToArray(), requireDisabled: false);
        Assert.DoesNotContain("manifestStandardRateTransferKind", fixturePredicate);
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
