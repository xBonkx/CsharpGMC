using GmcSmeta.Launcher;

namespace GmcSmeta.Core.Tests;

public sealed class DemoLauncherPolicyTests
{
    private const string Db = DemoReleasePolicy.Prefix + "123456abcdef";

    [Fact]
    public void TestExecutableCannotFallThroughToOfficeMode()
    {
        Assert.True(DemoReleasePolicy.IsDemoEntry([], DemoReleasePolicy.ExecutableName));
        Assert.True(DemoReleasePolicy.IsDemoEntry(["--demo-launch"], "any.exe"));
        Assert.True(DemoReleasePolicy.IsDemoEntry(["--DEMO"], "any.exe"));
        Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.Parse(["--demo", Db]));
        Assert.False(DemoReleasePolicy.IsDemoEntry([], "GMC-Smeta-CSharp-Start.exe"));
        Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.Parse([]));
    }

    [Fact]
    public void TestChildDoesNotInheritOfficePathsOrSql()
    {
        var environment = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["GMC_SMETA_SQL_CONNECTION"] = "office", ["GMC_SMETA_SQL_DATABASE"] = "office",
            ["GMC_SMETA_HOME"] = "office", ["GMC_SMETA_LAUNCHER"] = "office",
            ["GMC_SMETA_STARTUP_TRACE_DIR"] = "office", ["GMC_SMETA_PTO_ROOT"] = "office",
            ["GMC_SMETA_LETTERS_ROOT"] = "office", ["GMC_SMETA_PASSPORTS_ROOT"] = "office",
            ["GMC_SMETA_NO_UPDATE"] = "0", ["GMC_SMETA_AUTO_RESTART"] = "1", ["PATH"] = "runtime"
        };
        DemoReleasePolicy.PrepareChildEnvironment(environment);
        Assert.Equal(3, environment.Count);
        Assert.Equal("1", environment["GMC_SMETA_NO_UPDATE"]);
        Assert.Equal("0", environment["GMC_SMETA_AUTO_RESTART"]);
        Assert.Equal("runtime", environment["PATH"]);
    }

    [Fact]
    public void OnlyExactDemoArgumentsAreAllowed()
    {
        Assert.Equal((Db, false), DemoReleasePolicy.Parse(["--demo-launch", Db]));
        Assert.Equal((Db, true), DemoReleasePolicy.Parse(["--demo-launch", Db, "--no-update"]));
        Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.Parse(["--demo-launch", "GmcSmetaPilot_Cutover_20261125"]));
        Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.Parse(["--demo-launch", Db, "--dev"]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("GMC-DEMO-1\nschema=33\n")]
    [InlineData("GMC-DEMO-1\nschema=32\nschema=33\n")]
    public void RejectsUnknownOrIncompatibleRelease(string? capability) =>
        Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.RequireCapability(capability));

    [Fact]
    public void AcceptsExplicitCompatibleRelease() =>
        DemoReleasePolicy.RequireCapability("GMC-DEMO-1\r\nschema=32\r\n");

    [Theory]
    [InlineData("seed-20261128-123456-abcdef12", "0.0.0", "sc", "", true)]
    [InlineData("seed-20261128-123456-abcdef12", "1.2.3", "sc", "", false)]
    [InlineData("seed-20261128-123456-abcdef12", "0.0.0", "fx", "", false)]
    [InlineData("seed-20261128-123456-abcdef12", "0.0.0", "sc", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    [InlineData("seed-other", "0.0.0", "sc", "", false)]
    public void OnlyExplicitDemoReaderAcceptsInstallerSeed(string folder, string version, string flavor, string hash, bool valid)
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-demo-seed-" + Guid.NewGuid().ToString("N"));
        var apps = Path.Combine(root, "apps");
        var directory = Path.Combine(apps, folder);
        Directory.CreateDirectory(directory);
        try
        {
            var exe = Path.Combine(directory, "GMC-Smeta-Next.exe");
            File.WriteAllText(exe, "placeholder");
            var state = Path.Combine(root, "installed.txt");
            File.WriteAllLines(state, ["version=" + version, "flavor=" + flavor, "directory=" + directory,
                "exe=" + exe, "sha256=" + hash]);
            Assert.Null(InstalledApp.Read(apps, state));
            var installed = InstalledApp.Read(apps, state, allowDemoSeed: true);
            Assert.Equal(valid, installed is not null);
            if (installed is not null)
            {
                var previous = Path.Combine(root, "previous-installed.txt");
                var newDirectory = Path.Combine(apps, "1.2.3-sc");
                Directory.CreateDirectory(newDirectory);
                var newExe = Path.Combine(newDirectory, "GMC-Smeta-Next.exe");
                File.WriteAllText(newExe, "new");
                (installed with { Version = "1.2.3", Directory = newDirectory, Exe = newExe })
                    .Publish(apps, state, previous, allowDemoSeed: true);
                Assert.Equal(exe, InstalledApp.Read(apps, previous, allowDemoSeed: true)?.Exe);
                Assert.Null(InstalledApp.Read(apps, previous));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("1.2.3", "32", true)]
    [InlineData("1.2.4", "32", false)]
    [InlineData("1.2.3", "33", false)]
    [InlineData("1.2.3", null, false)]
    public void CandidateMetadataMustMatchReleaseAndDemoSchema(string declared, string? schema, bool valid)
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-demo-metadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, PackageIntegrity.VersionFile), declared);
            if (schema is not null) File.WriteAllText(Path.Combine(root, PackageIntegrity.SchemaFile), schema);
            if (valid) DemoReleasePolicy.RequireCandidateMetadata(root, "1.2.3");
            else Assert.NotNull(Record.Exception(() => DemoReleasePolicy.RequireCandidateMetadata(root, "1.2.3")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void LocalSeedAndUpdatesCannotEscapeAppsDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "demo-apps");
        Assert.True(DemoReleasePolicy.IsInside(root, Path.Combine(root, "seed")));
        Assert.False(DemoReleasePolicy.IsInside(root, root + "-office"));
        Assert.False(DemoReleasePolicy.IsInside(root, Path.Combine(root, "..", "office")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DemoRecoveryPreservesPreviousPointerAndRejectsTamperedRelease(bool tamper)
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-demo-recovery-" + Guid.NewGuid().ToString("N"));
        var apps = Path.Combine(root, "apps");
        var directory = Path.Combine(apps, "1.2.3-sc");
        Directory.CreateDirectory(directory);
        try
        {
            var exe = Path.Combine(directory, "GMC-Smeta-Next.exe");
            File.WriteAllText(exe, "original");
            File.WriteAllText(Path.Combine(directory, DemoReleasePolicy.CapabilityFile), "GMC-DEMO-1\nschema=32\n");
            File.WriteAllText(Path.Combine(directory, PackageIntegrity.VersionFile), "1.2.3");
            File.WriteAllText(Path.Combine(directory, PackageIntegrity.SchemaFile), "32");
            var seal = PackageIntegrity.Seal(directory, "1.2.3");
            var previous = Path.Combine(root, "previous-installed.txt");
            var state = Path.Combine(root, "installed.txt");
            new InstalledApp { Version = "1.2.3", Flavor = "sc", Directory = directory, Exe = exe,
                Sha256 = new string('a', 64), PackageSchema = seal.Schema, ManifestHash = seal.ManifestHash }
                .Publish(apps, previous, Path.Combine(root, "unused.txt"), allowDemoSeed: true);
            File.WriteAllText(state, "damaged");
            var previousBytes = File.ReadAllBytes(previous);
            if (tamper)
            {
                File.WriteAllText(exe, "changed");
                var recorded = InstalledApp.Read(apps, previous, allowDemoSeed: true)!;
                Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.RequireInstalledIntegrity(recorded, verifyFiles: true));
                Assert.Throws<InvalidOperationException>(() => InstalledApp.RecoverDemoPrevious(apps, state, previous));
                Assert.Equal("damaged", File.ReadAllText(state));
            }
            else
            {
                Assert.Throws<InvalidOperationException>(() => InstalledApp.RecoverDemoPrevious(apps, state, previous, exe));
                Assert.Equal("damaged", File.ReadAllText(state));
                Assert.Equal(exe, InstalledApp.RecoverDemoPrevious(apps, state, previous).Exe);
                Assert.Equal(exe, InstalledApp.Read(apps, state, allowDemoSeed: true)?.Exe);
            }
            Assert.Equal(previousBytes, File.ReadAllBytes(previous));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("GMC-Smeta-Next.exe", false)]
    [InlineData("extra.dll", false)]
    [InlineData(PackageIntegrity.SchemaFile, false)]
    [InlineData(PackageIntegrity.ManifestFile, false)]
    [InlineData("missing-metadata", false)]
    public void CandidateSealCannotBeRedefinedBySmoke(string? changed, bool valid)
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-candidate-seal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "GMC-Smeta-Next.exe"), "original");
            if (changed != "missing-metadata")
            {
                File.WriteAllText(Path.Combine(root, PackageIntegrity.VersionFile), "1.2.3");
                File.WriteAllText(Path.Combine(root, PackageIntegrity.SchemaFile), "32");
            }
            var called = false;
            void Smoke(string directory)
            {
                called = true;
                Assert.True(File.Exists(Path.Combine(directory, PackageIntegrity.ManifestFile)));
                if (changed is not null) File.WriteAllText(Path.Combine(directory, changed), "changed");
            }
            if (valid)
            {
                var seal = PackageIntegrity.SealAndValidateCandidate(root, "1.2.3", Smoke);
                Assert.True(PackageIntegrity.Verify(root, "1.2.3", 32, seal.ManifestHash));
            }
            else
                Assert.Throws<InvalidOperationException>(() => PackageIntegrity.SealAndValidateCandidate(root, "1.2.3", Smoke));
            Assert.Equal(changed != "missing-metadata", called);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true, "GMC-DEMO-1\nschema=32\n", true)]
    [InlineData(false, "GMC-DEMO-1\nschema=32\n", false)]
    [InlineData(true, null, false)]
    [InlineData(true, "GMC-DEMO-1\nschema=33\n", false)]
    public void LocalSeedRequiresExeAndCompatibleCapability(bool hasExe, string? capability, bool valid)
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-seed-integrity-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "seed-20261128-123456-abcdef12");
        Directory.CreateDirectory(Path.Combine(directory, "resources"));
        try
        {
            var exe = Path.Combine(directory, "GMC-Smeta-Next.exe");
            if (hasExe) File.WriteAllText(exe, "seed");
            if (capability is not null)
                File.WriteAllText(Path.Combine(directory, DemoReleasePolicy.CapabilityFile), capability);
            File.WriteAllText(Path.Combine(directory, "resources", "asset.txt"), "asset");
            var app = new InstalledApp { Version = "0.0.0", Flavor = "sc", Directory = directory, Exe = exe };
            if (valid) DemoReleasePolicy.RequireInstalledIntegrity(app, verifyFiles: true);
            else Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.RequireInstalledIntegrity(app, verifyFiles: true));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StatePointerRefusesDirectoryOrRedirect(bool redirected)
    {
        if (redirected && OperatingSystem.IsWindows()) return; // Windows link privileges vary.
        var root = Path.Combine(Path.GetTempPath(), "gmc-launcher-pointer-" + Guid.NewGuid().ToString("N"));
        var apps = Path.Combine(root, "apps");
        var directory = Path.Combine(apps, "1.2.3-sc");
        Directory.CreateDirectory(directory);
        try
        {
            var exe = Path.Combine(directory, "GMC-Smeta-Next.exe");
            File.WriteAllText(exe, "placeholder");
            var app = new InstalledApp { Version = "1.2.3", Flavor = "sc", Directory = directory, Exe = exe };
            var target = Path.Combine(root, "target.txt");
            var state = Path.Combine(root, "installed.txt");
            var previous = Path.Combine(root, "previous-installed.txt");
            app.Publish(apps, target, previous);
            var original = File.ReadAllBytes(target);
            if (redirected) File.CreateSymbolicLink(state, target);
            else Directory.CreateDirectory(state);
            Assert.Null(InstalledApp.Read(apps, state));
            Assert.Throws<InvalidOperationException>(() => app.Publish(apps, state, previous));
            Assert.Equal(original, File.ReadAllBytes(target));
            Assert.False(File.Exists(previous));
            if (redirected) Assert.True((File.GetAttributes(state) & FileAttributes.ReparsePoint) != 0);
            else Assert.True(Directory.Exists(state));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(PackageIntegrity.VersionFile)]
    [InlineData(PackageIntegrity.SchemaFile)]
    [InlineData(PackageIntegrity.ManifestFile)]
    public void MetadataDirectoryIsNotAnAbsentLegacyFile(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-metadata-directory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, name));
            // With a schema directory, provide the other metadata so ReadSchema reaches it.
            if (name == PackageIntegrity.SchemaFile)
                File.WriteAllText(Path.Combine(root, PackageIntegrity.VersionFile), "1.2.3");
            Assert.Throws<InvalidOperationException>(() => PackageIntegrity.Seal(root, "1.2.3"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RedirectedMetadataIsNotRead()
    {
        if (OperatingSystem.IsWindows()) return; // Windows link privileges vary.
        var root = Path.Combine(Path.GetTempPath(), "gmc-metadata-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var target = Path.Combine(root, "target.txt");
            File.WriteAllText(target, "1.2.3");
            File.CreateSymbolicLink(Path.Combine(root, PackageIntegrity.VersionFile), target);
            File.WriteAllText(Path.Combine(root, PackageIntegrity.SchemaFile), "32");
            Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.RequireCandidateMetadata(root, "1.2.3"));
            Assert.Throws<InvalidOperationException>(() => PackageIntegrity.Seal(root, "1.2.3"));
            Assert.Equal("1.2.3", File.ReadAllText(target));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void RecoveryRejectsIdenticalStatePathsBeforeReading()
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-recovery-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var state = Path.Combine(root, "installed.txt");
            File.WriteAllText(state, "preserve");
            var alias = Path.Combine(root, ".", "installed.txt");
            Assert.Throws<InvalidOperationException>(() => InstalledApp.RecoverDemoPrevious(root, state, alias));
            Assert.Throws<InvalidOperationException>(() => InstalledApp.Rollback(root, state, alias));
            Assert.Equal("preserve", File.ReadAllText(state));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void UnredirectedTreeRejectsFileAsRoot()
    {
        var file = Path.GetTempFileName();
        try { Assert.Throws<InvalidOperationException>(() => PackageIntegrity.RequireUnredirectedTree(file)); }
        finally { File.Delete(file); }
    }

    [Fact]
    public void OfficeInstallNeverFallsBackToTemporaryProfile()
    {
        Assert.Throws<InvalidOperationException>(() => AppPaths.ResolveInstallBase("", office: true));
        Assert.Throws<InvalidOperationException>(() => AppPaths.ResolveInstallBase(" ", office: true));
        Assert.Equal(Path.GetTempPath(), AppPaths.ResolveInstallBase("", office: false));
        var profile = Path.Combine(Path.GetTempPath(), "profile");
        Assert.Equal(profile, AppPaths.ResolveInstallBase(profile, office: true));
    }

    [Fact]
    public void LauncherDirectoriesAreCreatedOnlyUnderOwnedSegments()
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-launcher-paths-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            AppPaths.EnsureUnredirectedDirectories(root, "demo", "launcher", "apps");
            Assert.True(Directory.Exists(Path.Combine(root, "demo", "launcher", "apps")));
            Assert.Throws<InvalidOperationException>(() => AppPaths.EnsureUnredirectedDirectories(root, "..", "office"));
            Assert.Throws<InvalidOperationException>(() => AppPaths.EnsureUnredirectedDirectories(root, Path.GetFullPath(root)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void LauncherRejectsFileInsteadOfDirectoryBeforeCreatingChildren()
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-launcher-paths-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var existing = Path.Combine(root, "launcher");
            File.WriteAllText(existing, "do not replace");
            Assert.Throws<InvalidOperationException>(() => AppPaths.EnsureUnredirectedDirectories(root, "launcher", "apps"));
            Assert.Equal("do not replace", File.ReadAllText(existing));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("directory", false)]
    [InlineData("incompatible", false)]
    [InlineData("valid", true)]
    public void PackageCapabilityMustBeRegularAndCompatible(string kind, bool valid)
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-capability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var marker = Path.Combine(root, DemoReleasePolicy.CapabilityFile);
            if (kind == "directory") Directory.CreateDirectory(marker);
            else if (kind != "missing")
                File.WriteAllText(marker, "GMC-DEMO-1\nschema=" + (valid ? "32" : "33") + "\n");
            if (valid) DemoReleasePolicy.RequirePackageCapability(root);
            else Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.RequirePackageCapability(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void PackageCapabilityRejectsRedirectedMarker()
    {
        if (OperatingSystem.IsWindows()) return; // Windows link privileges vary.
        var root = Path.Combine(Path.GetTempPath(), "gmc-capability-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var target = Path.Combine(root, "external.txt");
            File.WriteAllText(target, "GMC-DEMO-1\nschema=32\n");
            File.CreateSymbolicLink(Path.Combine(root, DemoReleasePolicy.CapabilityFile), target);
            Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.RequirePackageCapability(root));
            Assert.Equal("GMC-DEMO-1\nschema=32\n", File.ReadAllText(target));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ExistingDirectoryCannotBeMistakenForMissingInstallationPointer()
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-state-entry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var state = Path.Combine(root, "installed.txt");
            Assert.False(DemoReleasePolicy.HasPathEntry(state));
            Directory.CreateDirectory(state);
            Assert.True(DemoReleasePolicy.HasPathEntry(state));
            Directory.Delete(state);
            File.WriteAllText(state, "existing");
            Assert.True(DemoReleasePolicy.HasPathEntry(state));
            Assert.False(DemoReleasePolicy.HasPathEntry(Path.Combine(root, "absent", "previous-installed.txt")));
        }
        finally { Directory.Delete(root, true); }
    }


    [Fact]
    public void DemoUpdateRequiresSmokeValidator()
    {
        Assert.Throws<InvalidOperationException>(() => DemoReleasePolicy.RequireSmokeValidator(null));
        DemoReleasePolicy.RequireSmokeValidator(_ => { });
    }

    [Theory]
    [InlineData("success", true)]
    [InlineData("tampered", false)]
    [InlineData("schema", false)]
    [InlineData("outside", false)]
    public void FinalCandidateVerificationPrecedesPointerSwitch(string outcome, bool valid)
    {
        var root = Path.Combine(Path.GetTempPath(), "gmc-final-candidate-" + Guid.NewGuid().ToString("N"));
        var apps = Path.Combine(root, "apps");
        Directory.CreateDirectory(apps);
        try
        {
            InstalledApp Create(string version, string parent)
            {
                var folder = Path.Combine(parent, version + "-sc");
                Directory.CreateDirectory(folder);
                var exe = Path.Combine(folder, "GMC-Smeta-Next.exe");
                File.WriteAllText(exe, "verified package");
                File.WriteAllText(Path.Combine(folder, DemoReleasePolicy.CapabilityFile), "GMC-DEMO-1\nschema=32\n");
                File.WriteAllText(Path.Combine(folder, PackageIntegrity.VersionFile), version);
                File.WriteAllText(Path.Combine(folder, PackageIntegrity.SchemaFile), "32");
                var seal = PackageIntegrity.Seal(folder, version);
                return new InstalledApp { Version = version, Flavor = "sc", Directory = folder, Exe = exe,
                    Sha256 = new string('a', 64), PackageSchema = seal.Schema, ManifestHash = seal.ManifestHash };
            }
            var old = Create("1.2.3", apps);
            var older = Create("1.2.2", apps);
            var candidate = Create("1.2.4", outcome == "outside" ? root : apps);
            var current = Path.Combine(root, "installed.txt");
            var previous = Path.Combine(root, "previous-installed.txt");
            older.Publish(apps, current, previous, allowDemoSeed: true);
            old.Publish(apps, current, previous, allowDemoSeed: true);
            var currentBytes = File.ReadAllBytes(current);
            var previousBytes = File.ReadAllBytes(previous);
            if (outcome == "tampered") File.WriteAllText(candidate.Exe, "changed after staging");
            if (outcome == "schema") candidate = candidate with { PackageSchema = 33 };
            if (valid)
            {
                DemoReleasePolicy.PublishVerifiedCandidate(candidate, apps, current, previous);
                Assert.Equal(candidate.Exe, InstalledApp.Read(apps, current, allowDemoSeed: true)?.Exe);
                Assert.Equal(currentBytes, File.ReadAllBytes(previous));
            }
            else
            {
                Assert.Throws<InvalidOperationException>(() =>
                    DemoReleasePolicy.PublishVerifiedCandidate(candidate, apps, current, previous));
                Assert.Equal(currentBytes, File.ReadAllBytes(current));
                Assert.Equal(previousBytes, File.ReadAllBytes(previous));
            }
            Assert.True(File.Exists(old.Exe));
            Assert.True(File.Exists(older.Exe));
        }
        finally { Directory.Delete(root, true); }
    }

}
