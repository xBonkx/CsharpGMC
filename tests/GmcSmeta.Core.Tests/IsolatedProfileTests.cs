using System.Data;
using GmcSmeta.Core.Isolation;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class IsolatedProfileTests
{
    [Theory]
    [InlineData("--demo")]
    [InlineData("--DEMO-LAUNCH")]
    public void RetiredLaunchIsRejected(string flag)
    {
        Assert.Throws<InvalidOperationException>(() => IsolatedProfile.RequireExplicitLaunch([flag, "old"], null, null));
        Assert.Throws<InvalidOperationException>(() => IsolatedProfile.ValidateConnection(
            new SqlConnectionStringBuilder { InitialCatalog = IsolatedProfile.Prefix + "123456abcdef" }));
    }

    [Fact]
    public void IsolatedWorkspacePathCheckRejectsRelativeAndSiblingPaths()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "demo-workspace"));
        Assert.True(IsolatedProfile.IsWithin(root, root));
        Assert.True(IsolatedProfile.IsWithin(root, Path.Combine(root, "sub", "example.xlsx")));
        Assert.False(IsolatedProfile.IsWithin(root, root + "-office"));
        Assert.False(IsolatedProfile.IsWithin(root, Path.Combine(root, "..", "office")));
        Assert.False(IsolatedProfile.IsWithin(root, "relative"));
        Assert.False(IsolatedProfile.IsWithin(root, null));
    }

    [Fact]
    public void ProfileWritePathRejectsSiblingAndAcceptsMissingPrivateChild()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var child = Path.Combine(root, "profile", "settings.json");
        Assert.Equal(child, IsolatedProfile.RequireUnredirectedProfilePath(root, child));
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedProfile.RequireUnredirectedProfilePath(root, root + "-office"));
        Assert.False(IsolatedProfile.IsUnredirectedProfilePath(root, "relative"));
    }

    [Fact]
    public void ProfileWritePathRejectsRedirectedAncestor()
    {
        // Windows symlink creation requires optional developer mode or privilege;
        // the Windows junction case belongs to the explicit local acceptance run.
        if (OperatingSystem.IsWindows()) return;
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "demo");
        var office = Path.Combine(parent, "office");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(office);
        try
        {
            var link = Path.Combine(root, "profile");
            Directory.CreateSymbolicLink(link, office);
            Assert.Throws<InvalidOperationException>(() =>
                IsolatedProfile.RequireUnredirectedProfilePath(root, Path.Combine(link, "settings.json")));
            Assert.False(IsolatedProfile.IsUnredirectedProfilePath(root, link));
            Assert.Empty(Directory.GetFileSystemEntries(office));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public void ArchiveTraversalChecksNestedDirectoriesBeforeReadingFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var archive = Path.Combine(root, "archive");
        Directory.CreateDirectory(Path.Combine(archive, "nested"));
        try
        {
            var file = Path.Combine(archive, "nested", "private.pdf");
            File.WriteAllText(file, "private");
            Assert.Equal(new[] { file }, IsolatedArchivePaths.EnumerateUnredirectedFiles(root, archive).ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                IsolatedArchivePaths.EnumerateUnredirectedFiles(root, root + "-office").ToArray());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ArchiveTraversalRejectsNestedRedirectInsteadOfReadingOfficeFiles()
    {
        if (OperatingSystem.IsWindows()) return; // Windows junction fixture requires local acceptance.
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "demo");
        var office = Path.Combine(parent, "office");
        Directory.CreateDirectory(Path.Combine(root, "archive"));
        Directory.CreateDirectory(office);
        try
        {
            File.WriteAllText(Path.Combine(office, "office.pdf"), "office");
            Directory.CreateSymbolicLink(Path.Combine(root, "archive", "redirect"), office);
            Assert.Throws<InvalidOperationException>(() =>
                IsolatedArchivePaths.EnumerateUnredirectedFiles(root, Path.Combine(root, "archive")).ToArray());
            Assert.Equal("office", File.ReadAllText(Path.Combine(office, "office.pdf")));
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void RedirectedExistingSettingsBackupAndLogTargetsAreRejected()
    {
        if (OperatingSystem.IsWindows()) return; // Windows junction fixture: local acceptance.
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "demo");
        var office = Path.Combine(parent, "office");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(office);
        try
        {
            var original = Path.Combine(office, "original.json");
            File.WriteAllText(original, "office");
            foreach (var name in new[] { "settings.json.bak", "errors.jsonl.previous", "wrap-names.txt.tmp" })
            {
                var target = Path.Combine(root, name);
                File.CreateSymbolicLink(target, original);
                Assert.Throws<InvalidOperationException>(() =>
                    IsolatedProfile.RequireUnredirectedProfilePath(root, target));
            }
            Assert.Equal("office", File.ReadAllText(original));
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void LocalSettingsAndErrorLogRoutesUseProfileGuards()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string project, string file) =>
            File.ReadAllText(Path.Combine(root!.FullName, "src", project, file));

        Assert.Contains("IsolatedProfile.ProfilePath(FilePath + \".bak\")", Source("GmcSmeta.Core", "SettingsStore.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(FilePath + \".previous\")", Source("GmcSmeta.Core", "ErrorLog.cs"));
        Assert.Contains("IsolatedProfile.EnsureProfileDirectory(Path.GetDirectoryName(target)!)", Source("GmcSmeta.Core", "Db/RemoteSqlProfiles.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(temporary)", Source("GmcSmeta.App", "EstimateUiSettings.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(path + \".tmp\")", Source("GmcSmeta.App", "NameWrapPreference.cs"));
    }

    [Fact]
    public void ModuleOwnedFilesUseIsolatedProfileGuards()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        Assert.Contains("IsolatedProfile.ProfilePath(PathName)", Source("PtoWindow.xaml.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(ModePath)", Source("PtoWindow.xaml.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(SettingsFile)", Source("LettersWindow.xaml.cs"));
        Assert.Contains("IsolatedProfile.EnsureProfileDirectory(TemplatesFolder)", Source("PeopleDocuments.cs"));
        var orders = Source("OrdersWindow.xaml.cs");
        var scopedOrders = Source("OrdersWindow.Scoped.cs");
        Assert.Contains("var folder = DefaultFolder(site);", orders);
        Assert.Contains("var folder = DefaultFolder(snapshot.Site);", scopedOrders);
        var defaultFolder = scopedOrders[scopedOrders.IndexOf("private static string DefaultFolder(AccessSite site)", StringComparison.Ordinal)..
            scopedOrders.IndexOf("private void UpdateScopedControls()", StringComparison.Ordinal)];
        Assert.Contains("IsolatedProfile.Active", defaultFolder);
        Assert.Contains("IsolatedProfile.ProfilePath(Path.Combine(GmcSmeta.Core.Isolation.IsolatedProfile.ProfileRoot,", defaultFolder);
        Assert.Contains("\"workspace\", \"orders\", PeopleRules.SafeFileName(site.Name)", defaultFolder);
        Assert.Contains("Directory.Exists(site.Folder)", defaultFolder);
        Assert.Contains("IsolatedProfile.ProfilePath(choose.FolderName)", orders);
        Assert.Contains("IsolatedProfile.ProfilePath(initial)", orders);
        Assert.Contains("IsolatedFileDialogPolicy.Apply(new OpenFolderDialog", orders);
        Assert.Contains("choose.InitialDirectory = safeInitial;", orders);
        Assert.Contains("IsolatedProfile.ProfilePath(PathName)", Source("TableColumnMenu.cs"));
        Assert.Contains("IsolatedArchivePaths.DeleteProfileTree(conversionDir)", Source("LettersPdf.cs"));
    }

    [Fact]
    public void StartupRejectsRetiredLaunchBeforeApplicationOrTraceInitialization()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/StartupEntryPoint.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var entry = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var guard = entry.IndexOf("IsolatedProfile.RequireExplicitLaunch", StringComparison.Ordinal);
        var trace = entry.IndexOf("StartupTrace.Mark", StringComparison.Ordinal);
        var application = entry.IndexOf("app = new App()", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < trace && trace < application);
        Assert.Contains("MethodImplOptions.NoInlining", entry);
        var demo = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Isolation/IsolatedProfile.cs"));
        Assert.Contains("Environment.SetEnvironmentVariable(\"GMC_SMETA_STARTUP_TRACE_DIR\", null)", demo);
        var config = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/AppConfig.cs"));
        Assert.Contains("GmcSmeta.Core.Isolation.IsolatedProfile.IsWithin(docs, isolatedValue.GetString())", config);
    }


    [Fact]
    public void DirectDocumentWritersUseGuardedIsolatedPublication()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        Assert.Contains("ExportFilePublication.Write", Source("PtoExcel.cs"));
        Assert.Contains("ExportFilePublication.Write", Source("LettersPdf.cs"));
        Assert.Contains("prepared.Publish(overwrite: false)", Source("PeopleDocuments.cs"));
        Assert.Contains("IsolatedArchivePaths.CreateTemporaryDirectory", Source("PtoEditorWindow.xaml.cs"));
    }


    [Fact]
    public void AttachmentAndArchivePublicationChecksIsolatedPathsAtMutation()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string project,string name) => File.ReadAllText(Path.Combine(root!.FullName,"src",project,name));
        Assert.Contains("IsolatedStorageFolder(", Source("GmcSmeta.Core","Db/SqlServerAttachments.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(dst);", Source("GmcSmeta.App","AttachmentWindow.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(published);", Source("GmcSmeta.App","PtoArchive.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(destination);", Source("GmcSmeta.App","LettersArchive.cs"));
        Assert.Contains("IsolatedProfile.ProfilePath(dest);", Source("GmcSmeta.App","PtoBackup.cs"));
    }

}
