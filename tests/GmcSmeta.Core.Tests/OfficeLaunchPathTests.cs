using GmcSmeta.Core;

namespace GmcSmeta.Core.Tests;

public sealed class OfficeLaunchPathTests
{
    [Fact]
    public void OnlyInstalledOfficeVersionRedirectsToStableLauncher()
    {
        var local = Path.Combine(Path.GetTempPath(), "office-launch-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(local, "GMC-Smeta-Office");
        Directory.CreateDirectory(root);
        try
        {
            var launcher = Path.Combine(root, OfficeLaunchPath.LauncherFileName);
            File.WriteAllText(launcher, "");
            string Exe(string folder) => Path.Combine(root, "apps", folder, InstalledUpdateTarget.AppExeName);
            foreach (var folder in new[] { "1.0.2-fx", "1.0.3-sc-123456", "staging", "1.0.2-fx-bad" })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Exe(folder))!);
                File.WriteAllText(Exe(folder), "placeholder");
            }
            Assert.Null(OfficeLaunchPath.Resolve(local, Exe("1.0.4-fx")));
            Assert.Equal(launcher, OfficeLaunchPath.Resolve(local, Exe("1.0.2-fx")));
            Assert.Equal(launcher, OfficeLaunchPath.Resolve(local, Exe("1.0.3-sc-123456")));
            Assert.Null(OfficeLaunchPath.Resolve(local, Exe("staging")));
            Assert.Null(OfficeLaunchPath.Resolve(local, Exe("1.0.2-fx-bad")));
            Assert.Null(OfficeLaunchPath.Resolve(local, Path.Combine(local, "GMC-Smeta-Next", "apps",
                "1.0.2-fx", InstalledUpdateTarget.AppExeName)));
            Assert.Null(OfficeLaunchPath.Resolve(local, Path.Combine(root, "apps", "1.0.2-fx", "other.exe")));
            Assert.Null(OfficeLaunchPath.Resolve(local, "relative.exe"));
            Assert.Null(OfficeLaunchPath.Resolve(null, Exe("1.0.2-fx")));
            File.Delete(launcher);
            Assert.Null(OfficeLaunchPath.Resolve(local, Exe("1.0.2-fx")));
        }
        finally { Directory.Delete(local, true); }
    }
    [Theory]
    [InlineData("launcher")]
    [InlineData("apps")]
    [InlineData("version")]
    [InlineData("exe")]
    public void RedirectedOfficeEntryCannotBeUsed(string entry)
    {
        if (OperatingSystem.IsWindows()) return; // Windows link privileges vary.
        var local = Path.Combine(Path.GetTempPath(), "office-link-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(local, "GMC-Smeta-Office");
        var apps = Path.Combine(root, "apps");
        var folder = Path.Combine(apps, "1.0.2-fx");
        var exe = Path.Combine(folder, InstalledUpdateTarget.AppExeName);
        var launcher = Path.Combine(root, OfficeLaunchPath.LauncherFileName);
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(launcher, "launcher");
            File.WriteAllText(exe, "app");
            Assert.Equal(launcher, OfficeLaunchPath.Resolve(local, exe));
            var path = entry switch { "launcher" => launcher, "apps" => apps, "version" => folder, _ => exe };
            var target = path + ".real";
            if (Directory.Exists(path))
            {
                Directory.Move(path, target);
                Directory.CreateSymbolicLink(path, target);
            }
            else
            {
                File.Move(path, target);
                File.CreateSymbolicLink(path, target);
            }
            Assert.Null(OfficeLaunchPath.Resolve(local, exe));
        }
        finally { Directory.Delete(local, true); }
    }

}
