using System.Diagnostics;
using System.Text;
using System.Text.Json;
using GmcSmeta.Core.Db;
using GmcSmeta.Launcher;

namespace GmcSmeta.Core.Tests;

public sealed class OfficeRuntimeLaunchTests : IDisposable
{
    private const string Deployment = "abcdef1234567890abcdef1234567890";
    private const string Epoch = "1234567890abcdef1234567890abcdef";
    private const string Connection = "Server=tcp:reviewed-server.invalid,1433;Database=ReviewedTest;Integrated Security=true;Encrypt=true;TrustServerCertificate=false;MultipleActiveResultSets=false;Enlist=false;Pooling=false;ConnectRetryCount=0";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gmc-office-runtime-" + Guid.NewGuid().ToString("N"));
    private string Apps => Path.Combine(_root, "apps");
    private string Current => Path.Combine(_root, "installed.txt");
    private string Previous => Path.Combine(_root, "previous-installed.txt");
    private string Config => Path.Combine(_root, OfficeRuntimeLaunch.ConfigName);

    public OfficeRuntimeLaunchTests() => Directory.CreateDirectory(_root);

    private void Write(string connection = Connection, string deployment = Deployment, string epoch = Epoch,
        int? contractVersion = null, bool bom = false)
    {
        var fields = new Dictionary<string, object> { ["ConnectionString"] = connection, ["Deployment"] = deployment, ["Epoch"] = epoch };
        if (contractVersion.HasValue) fields["ContractVersion"] = contractVersion.Value;
        File.WriteAllText(Config, JsonSerializer.Serialize(fields), new UTF8Encoding(bom));
    }

    private InstalledApp Package(string version, bool capability = true, string? content = null, int schema = 32, string flavor = "sc")
    {
        var directory = Path.Combine(Apps, version + "-" + flavor);
        Directory.CreateDirectory(directory);
        foreach (var name in new[] { "GMC-Smeta-Next.exe", "GMC-Smeta-Next.dll", "GmcSmeta.Core.dll", "GMC-Smeta-Next.deps.json", "GMC-Smeta-Next.runtimeconfig.json" })
            File.WriteAllText(Path.Combine(directory, name), "synthetic placeholder: " + name); // Never executed.
        File.WriteAllText(Path.Combine(directory, PackageIntegrity.VersionFile), version);
        File.WriteAllText(Path.Combine(directory, PackageIntegrity.SchemaFile), schema.ToString());
        if (capability) File.WriteAllText(Path.Combine(directory, OfficeRuntimeLaunch.CapabilityFile), content ?? "GMC-S01-RUNTIME-1\nschema=32\ncontracts=1,2\n");
        var seal = PackageIntegrity.Seal(directory, version);
        return new InstalledApp { Version = version, Flavor = flavor, Directory = directory,
            Exe = Path.Combine(directory, "GMC-Smeta-Next.exe"), Sha256 = new string('a',64),
            PackageSchema = seal.Schema, ManifestHash = seal.ManifestHash };
    }

    [Theory]
    [InlineData(null, 1, false)]
    [InlineData(1, 1, true)]
    [InlineData(2, 2, false)]
    [InlineData(2, 2, true)]
    public void RuntimeUsesExistingExactStartupContractAndDoesNotPassLegacyRestart(int? configuredVersion, int expectedVersion, bool bom)
    {
        Write(contractVersion: configuredVersion, bom: bom);
        var runtime = Assert.IsType<OfficeRuntimeLaunch>(OfficeRuntimeLaunch.Read(true, _root));
        var app = Package("1.2.3");
        var info = app.CreateStartInfo("legacy ignored", true, runtime);
        Assert.Equal(app.Exe, info.FileName);
        Assert.Equal(app.Directory, info.WorkingDirectory);
        Assert.False(info.UseShellExecute);
        Assert.Equal(Connection, info.Environment["GMC_SMETA_SQL_CONNECTION"]);
        Assert.Equal("0", info.Environment["GMC_SMETA_AUTO_RESTART"]);
        Assert.False(info.Environment.ContainsKey("GMC_S01_STRICT_META_REV"));
        Assert.False(info.Environment.ContainsKey("GMC_SMETA_DEMO"));
        Assert.False(info.Environment.ContainsKey("GMC_SMETA_STARTUP_TRACE_DIR"));
        Assert.Equal(new[]{ expectedVersion == 2 ? "--s01-runtime-guid" : "--s01-runtime", Deployment, Epoch }, info.ArgumentList);
        // Validate the actual application selector/transport as well; no SQL connection.
        Assert.True(SqlRuntimeAdmission.TryParse(info.ArgumentList.ToArray(), out var deployment, out var epoch, out var generation));
        Assert.Equal(expectedVersion, generation);
        _ = new SqlRuntimeAdmission.LaunchBinding(info.Environment["GMC_SMETA_SQL_CONNECTION"]!, deployment!, epoch, generation);
        Assert.DoesNotContain(Connection, info.ArgumentList);
    }

    [Fact]
    public void RuntimeReplacesInheritedConnectionAndClearsOnlyRuntimeConflictingFlags()
    {
        Write();
        var runtime = OfficeRuntimeLaunch.Read(true, _root)!;
        var start = new ProcessStartInfo("unused.exe");
        start.Environment["GMC_SMETA_SQL_CONNECTION"] = "foreign";
        start.Environment["GMC_S01_STRICT_META_REV"] = "1";
        start.Environment["GMC_SMETA_DEMO"] = "1";
        start.Environment["GMC_SMETA_STARTUP_TRACE_DIR"] = "foreign";
        start.Environment["GMC_SMETA_AUTO_RESTART"] = "1";
        start.Environment["GMC_OFFICE_TEST_CONTROL"] = "unchanged";
        runtime.Apply(start);
        Assert.Equal(Connection, start.Environment["GMC_SMETA_SQL_CONNECTION"]);
        Assert.Equal("unchanged", start.Environment["GMC_OFFICE_TEST_CONTROL"]);
        Assert.Equal("0", start.Environment["GMC_SMETA_AUTO_RESTART"]);
        Assert.False(start.Environment.ContainsKey("GMC_S01_STRICT_META_REV"));
        Assert.False(start.Environment.ContainsKey("GMC_SMETA_DEMO"));
        Assert.False(start.Environment.ContainsKey("GMC_SMETA_STARTUP_TRACE_DIR"));
    }

    [Fact]
    public void AbsentOfficeConfigAndOtherLauncherRemainLegacyWithoutReadingForeignConfig()
    {
        Assert.Null(OfficeRuntimeLaunch.Read(true, _root));
        var app = Package("1.2.3", capability: false);
        var info = app.CreateStartInfo("legacy", true);
        Assert.Empty(info.ArgumentList);
        Assert.Equal("legacy", info.Environment["GMC_SMETA_SQL_CONNECTION"]);
        Assert.Equal("1", info.Environment["GMC_SMETA_AUTO_RESTART"]);
        Assert.Equal("0", app.CreateStartInfo("legacy", false).Environment["GMC_SMETA_AUTO_RESTART"]);
        Write();
        Assert.Null(OfficeRuntimeLaunch.Read(false, _root));
        File.WriteAllText(Config, "bad config");
        Assert.Null(OfficeRuntimeLaunch.Read(false, _root));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"ConnectionString\":\"secret-probe\",\"ConnectionString\":\"other\"}")]
    public void InvalidJsonRefusesInsteadOfFallingBackAndDoesNotExposeContent(string json)
    {
        File.WriteAllText(Config, json);
        var error=Assert.Throws<InvalidOperationException>(() => OfficeRuntimeLaunch.Read(true, _root));
        Assert.DoesNotContain("secret-probe", error.Message);
        Assert.Null(error.InnerException);
    }

    [Theory]
    [InlineData("00000000000000000000000000000000", Epoch, 1)]
    [InlineData(Deployment, "12345678-90ab-cdef-1234-567890abcdef", 1)]
    [InlineData("ABCDEF1234567890abcdef1234567890", Epoch, 2)]
    [InlineData(Deployment, Epoch, 3)]
    public void InvalidPinsAndGenerationFailClosed(string deployment, string epoch, int version)
    {
        Write(deployment: deployment, epoch: epoch, contractVersion: version);
        Assert.Throws<InvalidOperationException>(() => OfficeRuntimeLaunch.Read(true, _root));
    }

    [Fact]
    public void ExportedPasswordFreeProfileAcceptsOnlyDisabledPersistSecurityInfo()
    {
        var cs=Connection+";Persist Security Info=False";
        Write(connection:cs, contractVersion:2);
        var profile=Assert.IsType<OfficeRuntimeLaunch>(OfficeRuntimeLaunch.Read(true,_root));
        var start=new ProcessStartInfo("not-executed.exe");
        profile.Apply(start);
        Assert.Equal(cs,start.Environment["GMC_SMETA_SQL_CONNECTION"]);
        Assert.Equal(new[]{"--s01-runtime-guid",Deployment,Epoch}, start.ArgumentList.ToArray());
        Write(connection:Connection+";Persist Security Info=True");
        Assert.Throws<InvalidOperationException>(()=>OfficeRuntimeLaunch.Read(true,_root));
    }

    [Theory]
    [InlineData("Encrypt=true", "Encrypt=Optional")]
    [InlineData("Encrypt=true", "Encrypt=false")]
    [InlineData("TrustServerCertificate=false", "TrustServerCertificate=true")]
    [InlineData("Integrated Security=true", "User ID=secret-probe;Password=secret-probe")]
    [InlineData("ReviewedTest", "master")]
    [InlineData("ReviewedTest", "GmcSmetaPilot_SqlConcur_123456abcdef")]
    [InlineData("tcp:reviewed-server.invalid,1433", "(localdb)\\Review")]
    [InlineData("MultipleActiveResultSets=false", "MultipleActiveResultSets=true")]
    [InlineData("Pooling=false", "Failover Partner=other.invalid")]
    [InlineData("Pooling=false", "AttachDBFilename=C:\\nope.mdf")]
    [InlineData("Pooling=false", "Data Source=other.invalid")]
    [InlineData("Pooling=false", "ApplicationIntent=ReadOnly")]
    public void InvalidOrAmbiguousWindowsTlsTargetIsNeverLaunched(string oldValue, string newValue)
    {
        Write(connection: Connection.Replace(oldValue,newValue, StringComparison.Ordinal));
        var ex = Assert.Throws<InvalidOperationException>(() => OfficeRuntimeLaunch.Read(true, _root));
        Assert.DoesNotContain("secret-probe", ex.Message);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public void DirectoryOrOversizedConfigIsNotTreatedAsAbsence()
    {
        Directory.CreateDirectory(Config);
        Assert.Throws<InvalidOperationException>(() => OfficeRuntimeLaunch.Read(true, _root));
        Directory.Delete(Config);
        File.WriteAllText(Config, new string('x', 20 * 1024));
        Assert.Throws<InvalidOperationException>(() => OfficeRuntimeLaunch.Read(true, _root));
    }

    [Theory]
    [InlineData(OfficeRuntimeLaunch.CapabilityFile)]
    [InlineData("GMC-Smeta-Next.exe")]
    [InlineData("GMC-Smeta-Next.dll")]
    [InlineData("GmcSmeta.Core.dll")]
    [InlineData("GMC-Smeta-Next.runtimeconfig.json")]
    [InlineData("GMC-Smeta-Next.deps.json")]
    [InlineData(PackageIntegrity.ManifestFile)]
    public void AlteredSealedCapabilityOrExecutableCannotFallBack(string name)
    {
        Write();
        var runtime=OfficeRuntimeLaunch.Read(true, _root)!;
        var app=Package("1.2.3");
        _=app.CreateStartInfo(null, true, runtime);
        File.AppendAllText(Path.Combine(app.Directory, name), "tampered");
        Assert.Throws<InvalidOperationException>(()=>app.CreateStartInfo("legacy", true, runtime));
    }

    [Fact]
    public void OlderPackageAndWrongCapabilitySchemaNeverEnterRuntime()
    {
        Write();
        var runtime=OfficeRuntimeLaunch.Read(true, _root)!;
        var old=Package("1.2.3", capability:false);
        File.WriteAllText(Path.Combine(old.Directory, OfficeRuntimeLaunch.CapabilityFile), "GMC-S01-RUNTIME-1\nschema=32\ncontracts=1,2\n");
        Assert.Throws<InvalidOperationException>(()=>old.CreateStartInfo(null, true, runtime)); // Not in original seal.
        var wrong=Package("1.2.4", content:"GMC-S01-RUNTIME-1\nschema=32\ncontracts=1\n");
        Assert.Throws<InvalidOperationException>(()=>wrong.CreateStartInfo(null, true, runtime));
        var otherSchema=Package("1.2.5", schema:31);
        Assert.Throws<InvalidOperationException>(()=>otherSchema.CreateStartInfo(null, true, runtime));
    }

    [Fact]
    public void RuntimeRollbackCannotPublishOldLegacyPackage()
    {
        Write();
        var runtime=OfficeRuntimeLaunch.Read(true, _root)!;
        var old=Package("1.2.3", capability:false);
        var current=Package("1.2.4");
        old.Publish(Apps, Current, Previous);
        current.Publish(Apps, Current, Previous);
        Assert.Throws<InvalidOperationException>(()=>InstalledApp.Rollback(Apps, Current, Previous, runtime));
        Assert.Equal(current.Exe, InstalledApp.Read(Apps, Current)!.Exe);
        Assert.Equal(old.Exe, InstalledApp.Read(Apps, Previous)!.Exe);
        // Legacy still rolls back using the unchanged verified package policy.
        Assert.Equal(old.Exe, InstalledApp.Rollback(Apps, Current, Previous).Exe);
    }

    [Fact]
    public void MissingRuntimeSelectsOnlyVerifiedScWithoutChangingPointerOrLegacyMode()
    {
        Write();
        var runtime=OfficeRuntimeLaunch.Read(true, _root)!;
        var previous=Package("1.2.3");
        var current=Package("1.2.4", flavor:"fx");
        previous.Publish(Apps, Current, Previous);
        current.Publish(Apps, Current, Previous);
        Assert.Same(current,InstalledApp.SelectLaunchable(current,Apps,Previous,true,runtime));
        var fallback=InstalledApp.SelectLaunchable(current,Apps,Previous,false,runtime);
        Assert.Equal(previous.Exe,fallback?.Exe);
        Assert.Equal("--s01-runtime",fallback!.CreateStartInfo("ignored",true,runtime).ArgumentList[0]);
        Assert.Equal(current.Exe,InstalledApp.Read(Apps,Current)!.Exe);
        File.WriteAllText(Path.Combine(previous.Directory,"GmcSmeta.Core.dll"),"tampered");
        Assert.Null(InstalledApp.SelectLaunchable(current,Apps,Previous,false,runtime));
        Assert.Equal(current.Exe,InstalledApp.Read(Apps,Current)!.Exe);
    }

    [Fact]
    public void MissingRuntimeNeverFallsBackToLegacyPackageForS01()
    {
        Write();
        var runtime=OfficeRuntimeLaunch.Read(true,_root)!;
        var old=Package("1.2.3", capability:false);
        var current=Package("1.2.4",flavor:"fx");
        old.Publish(Apps,Current,Previous);
        current.Publish(Apps,Current,Previous);
        Assert.Null(InstalledApp.SelectLaunchable(current,Apps,Previous,false,runtime));
        Assert.Equal(old.Exe,InstalledApp.SelectLaunchable(current,Apps,Previous,false,null)?.Exe);
        Assert.Equal(current.Exe,InstalledApp.Read(Apps,Current)!.Exe);
    }
    [Fact]
    public void OldOfficeRestartEnvelopeIsExactAndDoesNotAuthorizeArbitraryArguments()
    {
        bool Is(params string[] args)=>GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.IsOfficeTransitionArguments(args);
        Assert.True(Is());
        Assert.True(Is("--restart-after","123","638999000000000000"));
        Assert.True(Is("--restart-after","123","638999000000000000","--open","42"));
        Assert.False(Is("--open","42"));
        Assert.False(Is("--restart-after","0","638999000000000000"));
        Assert.False(Is("--restart-after","0123","638999000000000000"));
        Assert.False(Is("--restart-after","123","-1"));
        Assert.False(Is("--restart-after","123","638999000000000000","--open","0"));
        Assert.False(Is("--restart-after","123","638999000000000000","--other","42"));
        Assert.False(Is("--restart-after","123","638999000000000000","--open","42","--demo"));
    }

    [Fact]
    public void EveryOrdinaryLaunchUsesTheOneRuntimeAwareProcessContract()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null && !File.Exists(Path.Combine(root.FullName,"GmcSmeta.slnx"))) root=root.Parent;
        Assert.NotNull(root);
        var program=File.ReadAllText(Path.Combine(root!.FullName,"tools/launcher/GmcSmeta.Launcher/Program.cs"));
        Assert.Contains("OfficeRuntimeLaunch.Read(office && !options.UpdateOnly && !options.Check && !options.Dev, paths.Root)",program);
        Assert.Equal(6, program.Split("LaunchInstalled(",StringSplitOptions.None).Length-1);
        Assert.DoesNotContain("installed.Launch(",program);
        Assert.Contains("app.Launch(office && runtime is null ? OfficeLauncher.ConnectionString : null, autoRestart, runtime,office)",program);
        Assert.Contains("InstalledApp.Rollback(paths.Apps, paths.StateFile, paths.PreviousStateFile, runtime)",program);
        Assert.True(program.IndexOf("LauncherSelfUpdate.TryUpdate(releases, release, ui, paths, releaseChecksums)",StringComparison.Ordinal) <
            program.IndexOf("installer.Install(release, allowFramework: allowFramework",StringComparison.Ordinal));
        Assert.Contains("launcherReady && FrameworkReady(selectedReleaseSourceHash)",program);
        var packageCheckAt=program.IndexOf("OfficeRuntimePackageCheck.Run(packageDirectory,bindingSha256)",StringComparison.Ordinal);
        Assert.True(packageCheckAt>=0 && packageCheckAt<program.IndexOf("AppPaths.Create(office)",StringComparison.Ordinal));
        var retired = program.IndexOf("GMC-Smeta-CSharp-Test.exe",StringComparison.Ordinal);
        Assert.True(retired >= 0 && retired < program.IndexOf("OfficeRuntimeLaunch.Read",StringComparison.Ordinal));
        Assert.Contains("Environment.ExitCode = 2;", program[retired..program.IndexOf("LaunchOptions.Parse",StringComparison.Ordinal)]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ApprovedEmbeddedBindingUsesExactOfficeTargetAndNativeGeneration(int generation)
    {
        const string connection="Server=tcp:DIMA,1433;Database=GmcSmetaPilot_Cutover_20261125;Integrated Security=true;Encrypt=true;TrustServerCertificate=false";
        byte[] Bytes(string value,int? version) => JsonSerializer.SerializeToUtf8Bytes(new
            { ConnectionString=value,Deployment,Epoch,ContractVersion=version });
        var profile=GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.ReadApprovedBytes(Bytes(connection,generation));
        Assert.Equal(new[]{generation==2?"--s01-runtime-guid":"--s01-runtime",Deployment,Epoch},profile.Arguments);
        Assert.Throws<InvalidOperationException>(()=>GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.ReadApprovedBytes(Bytes(connection.Replace("tcp:DIMA,1433","tcp:other.invalid,1433"),generation)));
        Assert.Throws<InvalidOperationException>(()=>GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.ReadApprovedBytes(Bytes(connection.Replace("GmcSmetaPilot_Cutover_20261125","ReviewedTest"),generation)));
        Assert.Throws<InvalidOperationException>(()=>GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.ReadApprovedBytes(Bytes(connection+";Application Name=not-approved",generation)));
        Assert.Throws<InvalidOperationException>(()=>GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.ReadApprovedBytes(Bytes(connection+";Password=invalid",generation)));
        Assert.Throws<InvalidOperationException>(()=>GmcSmeta.RuntimeLaunch.OfficeRuntimeLaunchProfile.ReadApprovedBytes(JsonSerializer.SerializeToUtf8Bytes(new
            {ConnectionString=connection,Deployment,Epoch})));
    }

    public void Dispose()
    {
        var full=Path.GetFullPath(_root);
        if (string.Equals(Path.GetDirectoryName(full),Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(full).StartsWith("gmc-office-runtime-",StringComparison.Ordinal))
            Directory.Delete(full,true);
    }
}
