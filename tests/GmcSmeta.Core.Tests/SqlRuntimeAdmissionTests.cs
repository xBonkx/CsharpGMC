using System.Data;
using System.Transactions;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class SqlRuntimeAdmissionTests
{
    [Fact]
    public void Audit2500RuntimeIdentityPrecedesLockAndJournalWithoutRequiringCurrentEpoch()
    {
        using var command = new Microsoft.Data.SqlClient.SqlCommand("SELECT 123;");
        var deployment = Guid.NewGuid().ToString("N");
        SqlRuntimeAdmission.PrependWriterIdentity(command, deployment);
        Assert.StartsWith("IF CASE WHEN (", command.CommandText);
        Assert.Contains(SqlRuntimeSecurity.IdentityPredicate, command.CommandText);
        Assert.DoesNotContain(SqlRuntimeSecurity.ActiveDeploymentPredicate, command.CommandText);
        Assert.EndsWith("SELECT 123;", command.CommandText);
        Assert.Equal(deployment, command.Parameters["@nonce"].Value);
    }

    private const string Deployment = "abcdef1234567890abcdef1234567890";
    private const string Epoch = "1234567890abcdef1234567890abcdef";
    private const string Target = "Server=tcp:reviewed-server,1433;Database=GmcSmetaPilot_Cutover_Office;Integrated Security=true;Encrypt=true;TrustServerCertificate=false";
    private static SqlRuntimeAdmission.LaunchBinding Binding() => new(Target, Deployment, Guid.ParseExact(Epoch, "N"));

    [Fact]
    public void RuntimeIsAnExplicitOrdinaryEntryInTheReservedNamespace()
    {
        string[] args = [SqlRuntimeAdmission.Switch, Deployment, Epoch];
        Assert.True(SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested(args));
        Assert.True(SqlRuntimeAdmission.TryParse(args, out var deployment, out var epoch));
        Assert.Equal(Deployment, deployment);
        Assert.Equal(Guid.ParseExact(Epoch, "N"), epoch);
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedLaunch(args, out _, out _));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedProbe(args, out _, out _));
    }

    [Theory]
    [InlineData("--s01-runtime",1)]
    [InlineData("--s01-runtime-guid",2)]
    public void RuntimeContractGenerationIsAnExplicitImmutableLaunchChoice(string selector,int version)
    {
        string[] args=[selector,Deployment,Epoch];
        Assert.True(SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested(args));
        Assert.True(SqlRuntimeAdmission.TryParse(args,out var deployment,out var epoch,out var generation));
        Assert.Equal(version,generation);
        Assert.Equal(Deployment,deployment);
        var binding=new SqlRuntimeAdmission.LaunchBinding(Target,deployment!,epoch,generation);
        Assert.Equal(version,binding.ContractVersion);
        Assert.True(binding.AllowsCursor(new(epoch,5,1,7)));
        Assert.False(binding.AllowsCursor(new(Guid.NewGuid(),5,1,7)));
        Assert.False(SqlWorkspaceStartupAdmission.TryParseOwnedLaunch(args,out _,out _));
        Assert.False(SqlRuntimeAdmission.TryParse([selector,Deployment,Epoch,"--demo"],out _,out _,out _));
        Assert.False(SqlRuntimeAdmission.TryParse(["--s01-runtime-guid3",Deployment,Epoch],out _,out _,out _));
        Assert.Throws<InvalidOperationException>(()=>new SqlRuntimeAdmission.LaunchBinding(Target,Deployment,epoch,3));
    }

    [Fact]
    public void OnlyFreshGuidRuntimeUsesTheFixedTrustedPersistentGeneration()
    {
        var old=SqlRuntimeSecurity.IdentityPredicateFor(1);
        var newer=SqlRuntimeSecurity.IdentityPredicateFor(2);
        Assert.Equal(SqlRuntimeSecurity.IdentityPredicate,old);
        Assert.Contains("r.contract_version=1",old);
        Assert.Contains("r.contract_version=2",newer);
        Assert.DoesNotContain("r.contract_version=1",newer);
        Assert.Contains(SqlRuntimeSecurity.GuidGenerationConstraint,newer);
        Assert.Contains("cc.is_disabled=0 AND cc.is_not_trusted=0 AND cc.is_not_for_replication=0",newer);
        Assert.Contains("cc.definition",newer);
        Assert.Contains("N'contract_version=2'",newer);
        Assert.DoesNotContain("gmc_write_adapters",newer); // disabling registry cannot downgrade reader fence
        Assert.Equal(SqlRuntimeSecurity.DeploymentSql,SqlRuntimeSecurity.DeploymentSqlFor(1));
        var ddl=SqlRuntimeSecurity.DeploymentSqlFor(2);
        Assert.Contains("CONSTRAINT "+SqlRuntimeSecurity.GuidGenerationConstraint+" CHECK(contract_version=2)",ddl);
        Assert.Contains("INSERT dbo.gmc_write_runtime VALUES(1,2,@deployment,@epoch",ddl);
        Assert.DoesNotContain("CHECK(contract_version=1)",ddl);
        Assert.DoesNotContain("DROP ",ddl);
        Assert.DoesNotContain("ALTER ",ddl);
        Assert.Contains("protocol_version=2 AND epoch=@epoch",ddl);
        Assert.Equal(2,SqlWriteProtocolSchema.Version);
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlRuntimeSecurity.DeploymentSqlFor(3));
        Assert.Throws<ArgumentOutOfRangeException>(()=>SqlRuntimeSecurity.IdentityPredicateFor(3));
        Assert.Contains(newer,SqlRuntimeAdmission.IdentityPredicateFor(2));
        Assert.Contains(SqlRuntimeSecurity.ActiveDeploymentPredicate,SqlRuntimeAdmission.IdentityPredicateFor(2));
    }

    [Fact]
    public void GuidReaderGenerationKeepsBinaryDomainsDistinctButDoesNotAdmitAnyWriter()
    {
        var id=Guid.NewGuid();var session=Guid.NewGuid();var epoch=Guid.NewGuid();
        SqlWriteTarget[] addresses=[new(SqlWriteEntity.Position,2,"name"),new(SqlWriteEntity.Letter,id,"state"),
            new(SqlWriteEntity.LetterFile,id,"state"),new(SqlWriteEntity.LetterSending,id,"state")];
        SqlWriteNotification Decode(SqlWriteTarget[] targets)
        {
            var intent=new SqlWriteIntent(Guid.NewGuid(),session,"native_guid_probe",
                targets.Select(t=>new SqlWriteChange(t,SqlWriteValue.From(null),SqlWriteValue.From("checked"))),protocolEpoch:epoch);
            if(intent.HasGuidTargets)Assert.Throws<SqlWriteDependencyException>(intent.RequireDurableTargets);
            var receipt=new SqlWriteReceipt(intent,intent.Changes.Select(c=>new SqlWriteAppliedChange(c.Target,c.Expected,c.Desired)));
            return SqlWriteNotificationCodec.Decode(SqlWriteNotificationCodec.Encode(receipt,epoch),intent.OperationId,session,epoch,intent.RequestFingerprint,5);
        }
        var numeric=Decode([addresses[0]]);
        Assert.True(SqlWriteNotificationFeed.SupportsAddressDomain(numeric,false));
        var mixed=Decode(addresses);
        Assert.False(SqlWriteNotificationFeed.SupportsAddressDomain(mixed,false)); // v1 and fixtures
        Assert.True(SqlWriteNotificationFeed.SupportsAddressDomain(mixed,true));
        Assert.Equal(addresses,mixed.Targets);
        Assert.Equal(3,mixed.Targets.Where(t=>t.GuidId==id).Distinct().Count());
        Assert.DoesNotContain("native_guid_probe",SqlWriteProtocolAdmission.RuntimeInstallKinds);
    }

    [Fact]
    public void GuidFenceIsWiredToFreshInstallLauncherAdmissionAndFeedWithoutWriterAdmission()
    {
        string Source(string file)
        {
            DirectoryInfo? root=new(AppContext.BaseDirectory);
            while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx")))root=root.Parent;
            Assert.NotNull(root);
            return File.ReadAllText(Path.Combine(root!.FullName,file));
        }
        var core="src/GmcSmeta.Core/Db/";
        var setup=Source("tools/runtime-setup/GmcSmeta.RuntimeSetup/Program.cs");
        Assert.Contains("args[0]==\"--install-guid-runtime\"",setup);
        Assert.Contains("SqlRuntimeInstaller.Install(conn, tx, target, deployment, epoch,config.PrepareLegacyStorage,contractVersion)",setup);
        Assert.Contains("DurableGuidWriterReady=false",setup);
        var install=Source(core+"SqlRuntimeInstaller.cs");
        Assert.Contains("target.RequireIdentity(conn, tx); RequireIdle(conn, tx); RequirePristine(conn, tx);",install);
        Assert.Contains("SqlRuntimeSecurity.DeploymentSqlFor(contractVersion)",install);
        Assert.Contains("SqlRuntimeSecurity.IdentityPredicateFor(contractVersion)",install);
        Assert.Contains("SqlLetterOwnerRanges.Ensure(conn,tx,requireNativeOwnerShape:true)",install);
        var launch=Source("tools/runtime-setup/Launch-S01Application.ps1");
        Assert.Contains("$runtimeSwitch=if($contractVersion -eq 2) { '--s01-runtime-guid' } else { '--s01-runtime' }",launch);
        Assert.Contains("ArgumentList @($runtimeSwitch,$config.Deployment,$config.Epoch)",launch);
        Assert.Contains("SqlRuntimeAdmission.TryParseCurrent",Source("src/GmcSmeta.App/App.xaml.cs"));
        var runtime=Source(core+"SqlRuntimeAdmission.cs");
        Assert.Contains("SqlRuntimeSecurity.IdentityPredicateFor(ContractVersion)",runtime);
        Assert.Contains("ContractVersion=contractVersion",runtime);
        Assert.Contains("SqlWriteProtocolAdmission.BindSchema32RuntimeManifest(cmd)",runtime);
        var feed=Source(core+"SqlWriteNotificationFeed.cs");
        Assert.Contains("SqlRuntimeAdmission.BindFeedAdmission(command)",feed);
        var domain=feed.IndexOf("if(!SupportsAddressDomain(notification,SqlRuntimeAdmission.GuidReaderReady))",StringComparison.Ordinal);
        Assert.True(domain>0 && domain<feed.IndexOf("events.Add(notification)",StringComparison.Ordinal));
        Assert.Contains("return new(cursor,[],reason:\"NativeGuidReaderNotAdmitted\")",feed);
        Assert.Contains("SqlRuntimeAdmission.PrependJournalIdentity(command)",Source(core+"SqlWriteReceiptStore.cs"));
        Assert.Contains("intent.RequireDurableTargets();",Source(core+"SqlWriteExecutor.cs"));
        Assert.Contains("intent.RequireDurableTargets();",Source(core+"SqlWriteReceiptStore.cs"));
    }

    [Theory]
    [InlineData("--s01-runtime ", Deployment, Epoch)]
    [InlineData(" --s01-runtime", Deployment, Epoch)]
    [InlineData("--s01-runtime", "ABCDEF1234567890abcdef1234567890", Epoch)]
    [InlineData("--s01-runtime", Deployment, "1234567890ABCDEF1234567890abcdef")]
    [InlineData("--s01-runtime", "00000000000000000000000000000000", Epoch)]
    [InlineData("--s01-runtime", Deployment, "00000000000000000000000000000000")]
    [InlineData("--s01-runtime", Deployment, "12345678-90ab-cdef-1234-567890abcdef")]
    public void MalformedRuntimeArgumentsRemainReservedAndNeverSelectLegacy(string selector, string deployment, string epoch)
    {
        string[] args = [selector, deployment, epoch];
        Assert.True(SqlWorkspaceStartupAdmission.IsOwnedLaunchRequested(args));
        Assert.False(SqlRuntimeAdmission.TryParse(args, out _, out _));
    }

    [Fact]
    public void ConflictingOrIncompleteLaunchIsRejected()
    {
        foreach (var args in new string[][]
        {
            [], [SqlRuntimeAdmission.Switch], [SqlRuntimeAdmission.Switch, Deployment],
            [SqlRuntimeAdmission.Switch, Deployment, Epoch, "--demo"],
            [SqlRuntimeAdmission.Switch, Deployment, Epoch, "--s01-owned-startup"]
        }) Assert.False(SqlRuntimeAdmission.TryParse(args, out _, out _));
    }

    [Theory]
    [InlineData("Data Source", "tcp:another-server,1433")]
    [InlineData("Initial Catalog", "gmcsmetapilot_cutover_office")]
    [InlineData("Initial Catalog", "Other")]
    [InlineData("Integrated Security", false)]
    [InlineData("TrustServerCertificate", true)]
    [InlineData("Encrypt", false)]
    [InlineData("MultipleActiveResultSets", true)]
    [InlineData("Failover Partner", "another-server")]
    [InlineData("User Instance", true)]
    [InlineData("ApplicationIntent", "ReadOnly")]
    [InlineData("AttachDBFilename", "C:/outside/data.mdf")]
    public void ReconnectCannotReplaceTheTargetOrItsSecurityOptions(string key, object value)
    {
        var binding = Binding();
        var changed = new SqlConnectionStringBuilder(Target) { [key] = value };
        Assert.Throws<InvalidOperationException>(() => binding.RequireTarget(changed));
    }

    [Theory]
    [InlineData("master")]
    [InlineData("model")]
    [InlineData("msdb")]
    [InlineData("tempdb")]
    [InlineData("GmcSmetaPilot_SqlConcur_abcdef123456")]
    public void RuntimeDoesNotReclassifySystemOrFixtureDatabases(string catalog)
    {
        var target = new SqlConnectionStringBuilder(Target) { InitialCatalog = catalog };
        Assert.Throws<InvalidOperationException>(() => new SqlRuntimeAdmission.LaunchBinding(target.ConnectionString, Deployment, Guid.NewGuid()));
    }

    [Fact]
    public void RuntimeReusesTransportOverridesAndPinsDeploymentAndGeneration()
    {
        var binding = Binding();
        var normalized = new SqlConnectionStringBuilder(Target)
        {
            Pooling = false, ConnectRetryCount = 0, Enlist = false, ConnectTimeout = 5,
            ApplicationName = "GMC S1 owned fixture"
        };
        binding.RequireTarget(normalized);
        binding.RequireDeployment(Deployment);
        Assert.Throws<InvalidOperationException>(() => binding.RequireDeployment(Deployment.ToUpperInvariant()));
        var cursor = new SqlWriteFeedCursor(Guid.ParseExact(Epoch, "N"), 100, 10, 500);
        binding.RetainCursor(cursor);
        Assert.Same(cursor, binding.Cursor);
        Assert.True(binding.AllowsCursor(new(cursor.ProtocolEpoch, 101, 10, 500)));
        Assert.False(binding.AllowsCursor(new(cursor.ProtocolEpoch, 99, 10, 500)));
        Assert.False(binding.AllowsCursor(new(cursor.ProtocolEpoch, 101, 11, 500)));
        Assert.False(binding.AllowsCursor(new(cursor.ProtocolEpoch, 101, 10, 501)));
        Assert.False(binding.AllowsCursor(new(Guid.NewGuid(), 101, 10, 500)));
        Assert.Throws<InvalidOperationException>(() => binding.RetainCursor(cursor));
    }

    [Fact]
    public void PartialCursorAndAmbientTransactionsCannotEstablishRuntimeOwnership()
    {
        var binding = Binding();
        var epoch = Guid.ParseExact(Epoch, "N");
        Assert.Throws<InvalidOperationException>(() => binding.RetainCursor(new(epoch, 10, 1, 50, 20, 15, Guid.NewGuid())));
        using var ambient = new TransactionScope();
        Assert.Throws<InvalidOperationException>(() => binding.RequireTarget(new(Target)));
        Assert.Null(binding.Cursor);
    }

    [Fact]
    public void CancellationDoesNotSelectAProcessProtocolOrOpenSql()
    {
        var active = SqlRuntimeAdmission.Active;
        Assert.Throws<OperationCanceledException>(() =>
        {
            _ = SqlWorkspaceStartupAdmission.OwnedStartupLease.ReadForRuntimeAsync(
                "invalid", Deployment, Guid.NewGuid(), new CancellationToken(true));
        });
        Assert.Equal(active, SqlRuntimeAdmission.Active);
    }

    [Fact]
    public void SnapshotPinsLiveAdmissionButTerminalLookupRetainsItsOriginalIdentity()
    {
        var cursor = new SqlWriteFeedCursor(Guid.ParseExact(Epoch, "N"), 100, 10, 500);
        using var read = new SqlCommand();
        SqlRuntimeAdmission.BindIdentity(read, Deployment, snapshot: true, cursor);
        Assert.DoesNotContain("HAS_PERMS_BY_NAME", read.CommandText);
        Assert.DoesNotContain("gmc_s01_writer", read.CommandText);
        Assert.DoesNotContain("SUSER_SID", read.CommandText);
        Assert.Contains(SqlRuntimeSecurity.ActiveDeploymentPredicate, read.CommandText);
        Assert.Contains("launchTracking.begin_version=@s01LaunchBegin", read.CommandText);
        Assert.Equal(10L, read.Parameters["@s01LaunchBegin"].Value);
        Assert.Equal(Deployment, read.Parameters["@nonce"].Value);
        using var lookup = new SqlCommand();
        SqlRuntimeAdmission.BindIdentity(lookup, Deployment, snapshot: false, cursor);
        Assert.Contains(SqlRuntimeSecurity.IdentityPredicate, lookup.CommandText);
        Assert.DoesNotContain("gmc_write_protocol", lookup.CommandText);
        Assert.DoesNotContain("gmc_write_adapters", lookup.CommandText);
        Assert.DoesNotContain("launchTracking", lookup.CommandText);
        Assert.Single(lookup.Parameters.Cast<SqlParameter>());
        using var missing = new SqlCommand();
        SqlRuntimeAdmission.AppendWriteAdmission(missing, Deployment);
        Assert.Contains("CASE WHEN", missing.CommandText);
        Assert.Contains("THEN 1 ELSE 0 END<>1 THROW", missing.CommandText);
        Assert.DoesNotContain("HAS_PERMS_BY_NAME", missing.CommandText);
        Assert.DoesNotContain("runtime_principals", missing.CommandText);
        Assert.Contains("r.deployment_id=@runtimeDeployment", missing.CommandText);
        Assert.Equal(SqlDbType.NVarChar, missing.Parameters["@runtimeDeployment"].SqlDbType);
        Assert.Equal(Deployment, missing.Parameters["@runtimeDeployment"].Value);
    }

    [Fact]
    public void DeploymentPinsInstallationWithoutManagingSqlUsersOrPermissions()
    {
        Assert.DoesNotContain("SESSION_CONTEXT", SqlRuntimeSecurity.IdentityPredicate);
        Assert.DoesNotContain("SUSER_SID", SqlRuntimeSecurity.IdentityPredicate);
        Assert.DoesNotContain("IS_ROLEMEMBER", SqlRuntimeSecurity.IdentityPredicate);
        Assert.DoesNotContain("sys.database_principals", SqlRuntimeSecurity.IdentityPredicate);
        Assert.DoesNotContain("CREATE ROLE", SqlRuntimeSecurity.DeploymentSql);
        Assert.DoesNotContain("runtime_principals", SqlRuntimeSecurity.DeploymentSql);
        Assert.Contains("@LockMode=N'Exclusive'", SqlRuntimeSecurity.DeploymentSql);
        Assert.Contains("@Resource=N'" + SqlWriteScopeKey.ForProtocol().Resource + "'", SqlRuntimeSecurity.DeploymentSql);
        Assert.Contains("@@TRANCOUNT=0 THROW", SqlRuntimeSecurity.DeploymentSql);
        Assert.DoesNotContain("GRANT ALTER", SqlRuntimeSecurity.DeploymentSql);
        Assert.DoesNotContain("GRANT CONTROL", SqlRuntimeSecurity.DeploymentSql);
        Assert.DoesNotContain("GRANT EXECUTE", SqlRuntimeSecurity.DeploymentSql);
        Assert.DoesNotContain("COMMIT", SqlRuntimeSecurity.DeploymentSql);
        Assert.DoesNotContain("DROP ", SqlRuntimeSecurity.DeploymentSql);
        foreach (var table in new[] { "gmc_write_runtime", "gmc_write_runtime_principals" })
        {
            Assert.Contains(table, SqlWriteClientAdmission.ProtocolFootprintSql);
            Assert.Contains(table, SqlWriteProtocolSchema.BusinessTablePredicate);
        }
    }

    [Fact]
    public void OrdinaryEntryReusesTheRetainedLeaseAndCannotEnterFixtureAdministration()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/StartupEntryPoint.cs"))) root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", file));
        var entry = Source("GmcSmeta.App/StartupEntryPoint.cs");
        var selector = entry.IndexOf("SqlRuntimeAdmission.TryParse(args", StringComparison.Ordinal);
        Assert.True(selector > 0 && selector < entry.IndexOf("TryParseOwnedLaunch(args", StringComparison.Ordinal));
        var runtimeStart = entry[entry.IndexOf("private static int RunRuntimeApplication", StringComparison.Ordinal)..];
        Assert.Contains(".ReadForRuntimeAsync(", runtimeStart);
        Assert.Contains("return RunApplication(lease, officeLaunchArgs, officeInvocationArgs);",runtimeStart);
        Assert.Contains("else app = new App(lease, officeLaunchArgs, officeInvocationArgs);",runtimeStart);
        Assert.DoesNotContain("ConfigureOwnedProcess", runtimeStart);
        Assert.DoesNotContain("RunApplication();", runtimeStart);
        var admission = Source("GmcSmeta.Core/Db/SqlWorkspaceStartupAdmission.cs");
        Assert.Equal(2, admission.Split("return ReadRetainedLaunchAsync(").Length - 1);
        Assert.Contains("private static Task<OwnedStartupLease> ReadRetainedLaunchAsync", admission);
        var read = admission[admission.IndexOf("private static Task<OwnedStartupLease> ReadRetainedLaunchAsync", StringComparison.Ordinal)..];
        Assert.True(read.IndexOf("tx.Commit();", StringComparison.Ordinal) < read.IndexOf("SqlRuntimeAdmission.RetainCursor(cursor)", StringComparison.Ordinal));
        Assert.Contains("SqlRuntimeAdmission.AppendWriteAdmission(command)", Source("GmcSmeta.Core/Db/SqlWriteProtocolAdmission.cs"));
        Assert.Contains("SqlRuntimeAdmission.AppendWriteAdmission(command)", Source("GmcSmeta.Core/Db/SqlWritePreparation.cs"));
        foreach (var file in new[] { "SqlWriteProtocolFixtureInstaller.cs", "SqlWriteProtocolFreeze.cs" })
        {
            var admin = Source("GmcSmeta.Core/Db/" + file);
            var guard = admin.IndexOf("if (SqlRuntimeAdmission.Active)", StringComparison.Ordinal);
            Assert.True(guard >= 0 && guard < admin.IndexOf("RequireOwnedFixtureTarget(connectionString, nonce)", StringComparison.Ordinal));
        }
    }
}
