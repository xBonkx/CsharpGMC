using GmcSmeta.Launcher;

namespace GmcSmeta.Core.Tests;

public sealed class LauncherStoragePolicyTests
{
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
}
