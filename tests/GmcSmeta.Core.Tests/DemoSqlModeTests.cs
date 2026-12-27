using System.Data;
using GmcSmeta.Core.Demo;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.Core.Tests;

public sealed class DemoSqlModeTests
{
    private const string Db = DemoMode.Prefix + "123456abcdef";

    [Fact]
    public void SmokeDiagnosticsAreLimitedToDemoSmokeArguments()
    {
        Assert.False(DemoMode.IsSmokeRequested(["--smoke-test"]));
        Assert.False(DemoMode.IsSmokeRequested(["--demo", Db]));
        Assert.True(DemoMode.IsSmokeRequested(["--demo", Db, "--smoke-test"]));
    }

    [Fact]
    public void OnlyGeneratedDatabaseIsAllowed()
    {
        Assert.Equal(Db, DemoMode.DatabaseFromArgs(["--demo", Db]));
        Assert.Equal(Db, DemoMode.DatabaseFromArgs(["--demo", Db, "--smoke-test"]));
        Assert.Throws<InvalidOperationException>(() => DemoMode.DatabaseFromArgs(["--demo"]));
        Assert.Throws<InvalidOperationException>(() => DemoMode.DatabaseFromArgs(["--demo", "master"]));
        Assert.Throws<InvalidOperationException>(() => DemoMode.DatabaseFromArgs(["--demo", "GmcSmetaPilot_Cutover_20261125"]));
        Assert.Throws<InvalidOperationException>(() => DemoMode.DatabaseFromArgs(["--demo", Db, "--open", "1"]));
    }

    [Theory]
    [InlineData("--DEMO")]
    [InlineData("--Demo")]
    [InlineData("--demo-launch")]
    public void MalformedDemoSwitchIsDetectedAndRejected(string flag)
    {
        Assert.True(DemoMode.IsRequested([flag, Db]));
        Assert.Throws<InvalidOperationException>(() => DemoMode.DatabaseFromArgs([flag, Db]));
        Assert.Throws<InvalidOperationException>(() => DemoMode.ValidateConnection(
            new SqlConnectionStringBuilder(DemoMode.CreateConnectionString(Db)), [flag, Db]));
    }

    [Fact]
    public void DemoProfileRequiresAbsoluteLocalRoot()
    {
        var local = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "demo-local"));
        Assert.Equal(Path.Combine(local, "GMC-Smeta-Demo", "CSharp", Db), DemoMode.ResolveProfileRoot(local, Db));
        Assert.Throws<InvalidOperationException>(() => DemoMode.ResolveProfileRoot("", Db));
        Assert.Throws<InvalidOperationException>(() => DemoMode.ResolveProfileRoot("relative", Db));
        Assert.Throws<InvalidOperationException>(() => DemoMode.ResolveProfileRoot(local, "master"));
        Assert.NotEqual(DemoMode.ResolveProfileRoot(local, Db),
            DemoMode.ResolveProfileRoot(local, DemoMode.Prefix + "abcdef123456"));
    }

    [Fact]
    public void DemoCannotUseFailoverPartnerOrAttachedDatabase()
    {
        var builder = new SqlConnectionStringBuilder(DemoMode.CreateConnectionString(Db));
        builder.FailoverPartner = "another-server";
        Assert.Throws<InvalidOperationException>(() => DemoMode.ValidateConnection(builder, ["--demo", Db]));
        builder.FailoverPartner = "";
        builder.AttachDBFilename = "foreign.mdf";
        Assert.Throws<InvalidOperationException>(() => DemoMode.ValidateConnection(builder, ["--demo", Db]));
    }

    [Fact]
    public void ConnectionCannotRedirectToAnotherDatabaseOrServer()
    {
        var builder = new SqlConnectionStringBuilder(DemoMode.CreateConnectionString(Db));
        DemoMode.ValidateConnection(builder, ["--demo", Db]);
        Assert.True(SqlSchemaCompatibility.IsAgreementTestDatabase(Db, builder.DataSource));
        Assert.Throws<InvalidOperationException>(() => DemoMode.ValidateConnection(builder, []));
        builder.DataSource = "tcp:192.168.1.46,1433";
        Assert.Throws<InvalidOperationException>(() => DemoMode.ValidateConnection(builder, ["--demo", Db]));
        builder.DataSource = DemoMode.LocalServer;
        builder.InitialCatalog = "master";
        Assert.Throws<InvalidOperationException>(() => DemoMode.ValidateConnection(builder, ["--demo", Db]));
    }

    [Theory]
    [InlineData(0, "master")]
    [InlineData(1, "OTHER")]
    [InlineData(2, "SQLEXPRESS")]
    [InlineData(3, "TCP")]
    [InlineData(4, "")]
    [InlineData(5, "28")]
    public void ServerIdentityAndReadinessMustMatch(int index, string bad)
    {
        var table = new DataTable();
        for (var i = 0; i < 6; i++) table.Columns.Add("c" + i, typeof(string));
        object[] good = [Db, "LOCAL", "MSSQLSERVER", "Shared memory", Db, "32"];
        table.Rows.Add(good);
        var wrong = good.ToArray();
        wrong[index] = bad;
        table.Rows.Add(wrong);
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        DemoMode.ValidateIdentity(reader, Db, "LOCAL");
        Assert.True(reader.Read());
        Assert.Throws<InvalidOperationException>(() => DemoMode.ValidateIdentity(reader, Db, "LOCAL"));
    }

    [Fact]
    public void UnnamedDefaultInstanceIsAccepted()
    {
        var table = new DataTable();
        for (var i = 0; i < 6; i++) table.Columns.Add("c" + i, typeof(string));
        table.Rows.Add(Db, "LOCAL", DBNull.Value, "Shared memory", Db, "32");
        using var reader = table.CreateDataReader();
        Assert.True(reader.Read());
        DemoMode.ValidateIdentity(reader, Db, "LOCAL");
    }

    [Fact]
    public void InstalledDemoExecutableWithoutArgumentsCannotBecomeOfficeApp()
    {
        var local = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "local"));
        var root = DemoMode.ResolveProfileRoot(local, Db);
        var executable = Path.Combine(root, "launcher", "apps", "1.2.3-sc", "GMC-Smeta-Next.exe");
        Assert.Throws<InvalidOperationException>(() => DemoMode.RequireExplicitLaunch([], local, executable));
        Assert.Throws<InvalidOperationException>(() => DemoMode.RequireExplicitLaunch(["--smoke-test"], local, executable));
        DemoMode.RequireExplicitLaunch(["--demo", Db], local, executable);
        DemoMode.RequireExplicitLaunch([], local, Path.Combine(local, "GMC-Smeta-Office", "apps", "1.2.3-sc", "GMC-Smeta-Next.exe"));
        DemoMode.RequireExplicitLaunch([], local, Path.Combine(local, "GMC-Smeta-Demo", "CSharp-other", "GMC-Smeta-Next.exe"));
    }

    [Fact]
    public void DemoWorkspacePathCheckRejectsRelativeAndSiblingPaths()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "demo-workspace"));
        Assert.True(DemoMode.IsWithin(root, root));
        Assert.True(DemoMode.IsWithin(root, Path.Combine(root, "sub", "example.xlsx")));
        Assert.False(DemoMode.IsWithin(root, root + "-office"));
        Assert.False(DemoMode.IsWithin(root, Path.Combine(root, "..", "office")));
        Assert.False(DemoMode.IsWithin(root, "relative"));
        Assert.False(DemoMode.IsWithin(root, null));
    }

    [Fact]
    public void ProfileWritePathRejectsSiblingAndAcceptsMissingPrivateChild()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var child = Path.Combine(root, "profile", "settings.json");
        Assert.Equal(child, DemoMode.RequireUnredirectedProfilePath(root, child));
        Assert.Throws<InvalidOperationException>(() =>
            DemoMode.RequireUnredirectedProfilePath(root, root + "-office"));
        Assert.False(DemoMode.IsUnredirectedProfilePath(root, "relative"));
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
                DemoMode.RequireUnredirectedProfilePath(root, Path.Combine(link, "settings.json")));
            Assert.False(DemoMode.IsUnredirectedProfilePath(root, link));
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
            Assert.Equal(new[] { file }, DemoArchivePaths.EnumerateUnredirectedFiles(root, archive).ToArray());
            Assert.Throws<InvalidOperationException>(() =>
                DemoArchivePaths.EnumerateUnredirectedFiles(root, root + "-office").ToArray());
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
                DemoArchivePaths.EnumerateUnredirectedFiles(root, Path.Combine(root, "archive")).ToArray());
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
                    DemoMode.RequireUnredirectedProfilePath(root, target));
            }
            Assert.Equal("office", File.ReadAllText(original));
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void LocalSettingsAndErrorLogRoutesUseDemoGuards()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string project, string file) =>
            File.ReadAllText(Path.Combine(root!.FullName, "src", project, file));

        Assert.Contains("DemoMode.ProfilePath(FilePath + \".bak\")", Source("GmcSmeta.Core", "SettingsStore.cs"));
        Assert.Contains("DemoMode.ProfilePath(FilePath + \".previous\")", Source("GmcSmeta.Core", "ErrorLog.cs"));
        Assert.Contains("DemoMode.EnsureProfileDirectory(Path.GetDirectoryName(target)!)", Source("GmcSmeta.Core", "Db/RemoteSqlProfiles.cs"));
        Assert.Contains("DemoMode.ProfilePath(temporary)", Source("GmcSmeta.App", "EstimateUiSettings.cs"));
        Assert.Contains("DemoMode.ProfilePath(path + \".tmp\")", Source("GmcSmeta.App", "NameWrapPreference.cs"));
    }

    [Fact]
    public void ModuleOwnedFilesUseDemoProfileGuards()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string file) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));

        Assert.Contains("DemoMode.ProfilePath(PathName)", Source("PtoWindow.xaml.cs"));
        Assert.Contains("DemoMode.ProfilePath(ModePath)", Source("PtoWindow.xaml.cs"));
        Assert.Contains("DemoMode.ProfilePath(SettingsFile)", Source("LettersWindow.xaml.cs"));
        Assert.Contains("DemoMode.EnsureProfileDirectory(TemplatesFolder)", Source("PeopleDocuments.cs"));
        var orders = Source("OrdersWindow.xaml.cs");
        var scopedOrders = Source("OrdersWindow.Scoped.cs");
        Assert.Contains("var folder = DefaultFolder(site);", orders);
        Assert.Contains("var folder = DefaultFolder(snapshot.Site);", scopedOrders);
        var defaultFolder = scopedOrders[scopedOrders.IndexOf("private static string DefaultFolder(AccessSite site)", StringComparison.Ordinal)..
            scopedOrders.IndexOf("private void UpdateScopedControls()", StringComparison.Ordinal)];
        Assert.Contains("DemoMode.Active", defaultFolder);
        Assert.Contains("DemoMode.ProfilePath(Path.Combine(GmcSmeta.Core.Demo.DemoMode.ProfileRoot,", defaultFolder);
        Assert.Contains("\"workspace\", \"orders\", PeopleRules.SafeFileName(site.Name)", defaultFolder);
        Assert.Contains("Directory.Exists(site.Folder)", defaultFolder);
        Assert.Contains("DemoMode.ProfilePath(choose.FolderName)", orders);
        Assert.Contains("DemoMode.ProfilePath(initial)", orders);
        Assert.Contains("DemoFileDialogPolicy.Apply(new OpenFolderDialog", orders);
        Assert.Contains("choose.InitialDirectory = safeInitial;", orders);
        Assert.Contains("DemoMode.ProfilePath(PathName)", Source("TableColumnMenu.cs"));
        Assert.Contains("DemoArchivePaths.DeleteProfileTree(conversionDir)", Source("LettersPdf.cs"));
    }

    [Fact]
    public void StartupConfiguresDemoBeforeApplicationOrTraceInitialization()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string relative = "src/GmcSmeta.App/StartupEntryPoint.cs";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, relative)))
            root = root.Parent;
        Assert.NotNull(root);
        var entry = File.ReadAllText(Path.Combine(root!.FullName, relative));
        var guard = entry.IndexOf("DemoMode.RequireExplicitLaunch", StringComparison.Ordinal);
        var configure = entry.IndexOf("DemoMode.ConfigureProcess(args)", StringComparison.Ordinal);
        var trace = entry.IndexOf("StartupTrace.Mark", StringComparison.Ordinal);
        var application = entry.IndexOf("app = new App()", StringComparison.Ordinal);
        Assert.True(guard >= 0 && guard < configure && configure < trace && trace < application);
        Assert.Contains("MethodImplOptions.NoInlining", entry);
        var demo = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/Demo/DemoMode.cs"));
        Assert.Contains("Environment.SetEnvironmentVariable(\"GMC_SMETA_STARTUP_TRACE_DIR\", null)", demo);
        var config = File.ReadAllText(Path.Combine(root.FullName, "src/GmcSmeta.Core/AppConfig.cs"));
        Assert.Contains("GmcSmeta.Core.Demo.DemoMode.IsWithin(docs, demoValue.GetString())", config);
    }


    [Fact]
    public void DirectDocumentWritersUseGuardedDemoPublication()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string name) => File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
        Assert.Contains("ExportFilePublication.Write", Source("PtoExcel.cs"));
        Assert.Contains("ExportFilePublication.Write", Source("LettersPdf.cs"));
        Assert.Contains("prepared.Publish(overwrite: false)", Source("PeopleDocuments.cs"));
        Assert.Contains("DemoArchivePaths.CreateTemporaryDirectory", Source("PtoEditorWindow.xaml.cs"));
    }


    [Fact]
    public void AttachmentAndArchivePublicationChecksDemoPathsAtMutation()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App")))
            root = root.Parent;
        Assert.NotNull(root);
        string Source(string project,string name) => File.ReadAllText(Path.Combine(root!.FullName,"src",project,name));
        Assert.Contains("DemoStorageFolder(", Source("GmcSmeta.Core","Db/SqlServerAttachments.cs"));
        Assert.Contains("DemoMode.ProfilePath(dst);", Source("GmcSmeta.App","AttachmentWindow.cs"));
        Assert.Contains("DemoMode.ProfilePath(published);", Source("GmcSmeta.App","PtoArchive.cs"));
        Assert.Contains("DemoMode.ProfilePath(destination);", Source("GmcSmeta.App","LettersArchive.cs"));
        Assert.Contains("DemoMode.ProfilePath(dest);", Source("GmcSmeta.App","PtoBackup.cs"));
    }

}
