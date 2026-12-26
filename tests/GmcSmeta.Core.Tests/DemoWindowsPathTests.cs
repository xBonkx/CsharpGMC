using System.Runtime.InteropServices;
using GmcSmeta.Core.Demo;

namespace GmcSmeta.Core.Tests;

public sealed class DemoWindowsPathTests
{
    [Theory]
    [InlineData("data.txt:alternate")]
    [InlineData("NUL.txt")]
    [InlineData("COM1.docx")]
    [InlineData("LPT².xlsx")]
    [InlineData("directory.\\file.xlsx")]
    [InlineData("directory \\file.xlsx")]
    [InlineData("..\\office.xlsx")]
    public void WindowsAliasesAreRejectedBeforeFilesystemAccess(string relative)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(() =>
            DemoMode.RequireUnredirectedProfilePath(root, root + "\\" + relative));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void WindowsDeviceAndNetworkNamespacesAreRejected()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var path in new[] { @"\\?\C:\temp\file", @"\\.\NUL", @"\\server\share\file", @"C:relative" })
            Assert.Throws<InvalidOperationException>(() => DemoWindowsPaths.Validate(path));
    }

    [Fact]
    public void WindowsHardLinkToOfficeFileCannotPassProfileGuard()
    {
        if (!OperatingSystem.IsWindows()) return;
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "demo");
        Directory.CreateDirectory(root);
        try
        {
            var original = Path.Combine(parent, "office.txt");
            var alias = Path.Combine(root, "settings.json");
            File.WriteAllText(original, "office");
            Assert.True(CreateHardLink(alias, original, IntPtr.Zero),
                "NTFS hardlink fixture failed: " + Marshal.GetLastWin32Error());
            Assert.Throws<InvalidOperationException>(() =>
                DemoMode.RequireUnredirectedProfilePath(root, alias));
            Assert.Equal("office", File.ReadAllText(original));
            File.Delete(alias);
            var own = Path.Combine(root, "own.txt");
            File.WriteAllText(own, "demo");
            Assert.Equal(own, DemoMode.RequireUnredirectedProfilePath(root, own));
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void ContainmentRespectsVolumeRootAndHostCaseSensitivity()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "demo-case", "file"));
        Assert.True(DemoMode.IsWithin(Path.GetPathRoot(path)!, path));
        var root = Path.GetDirectoryName(path)!;
        Assert.Equal(OperatingSystem.IsWindows(),
            DemoMode.IsWithin(root, Path.Combine(Path.GetDirectoryName(root)!, "DEMO-CASE", "file")));
    }

    [Fact]
    public void ObjectAccessListExportSuggestsOnlyExistingOwnWorkspaceFoldersInDemo()
    {
        var root = Directory.CreateTempSubdirectory("gmc-demo-access-");
        try
        {
            var workspace = root.CreateSubdirectory("demo/workspace").FullName;
            var own = Directory.CreateDirectory(Path.Combine(workspace, "site")).FullName;
            var office = root.CreateSubdirectory("office-appdata/site").FullName;
            var other = root.CreateSubdirectory("other-demo/site").FullName;
            var missing = Path.Combine(workspace, "missing");
            Assert.Equal(own, AppConfig.InitialObjectExportDirectory(own, workspace));
            foreach (var outside in new[] { office, other, missing, "", null })
                Assert.Equal(workspace, AppConfig.InitialObjectExportDirectory(outside, workspace));
            Assert.False(Directory.Exists(missing));
            Assert.Empty(Directory.EnumerateFileSystemEntries(office));
            Assert.Empty(Directory.EnumerateFileSystemEntries(other));
            Assert.Equal(office, AppConfig.InitialObjectExportDirectory(office, null));
            Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                AppConfig.InitialObjectExportDirectory(missing, null));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void SharedContractExportPickerUsesIsolatedWorkspaceBeforeShowing()
    {
        var source = AppResourceSource.ReadSource("ContractDocumentSave.cs").Replace("\r\n", "\n");
        var picker = source.IndexOf("var dialog = CreateDestinationDialog(", StringComparison.Ordinal);
        var showDialog = source.IndexOf("dialog.ShowDialog(", picker, StringComparison.Ordinal);
        var factory = source.IndexOf("internal static SaveFileDialog CreateDestinationDialog(", StringComparison.Ordinal);
        var demoGuard = source.IndexOf("if (GmcSmeta.Core.Demo.DemoMode.Active)", factory, StringComparison.Ordinal);
        var initial = source.IndexOf("dialog.InitialDirectory = AppConfig.DemoWorkspaceDirectory();", demoGuard, StringComparison.Ordinal);
        var recent = source.IndexOf("dialog.AddToRecent = false;", demoGuard, StringComparison.Ordinal);
        var returnDialog = source.IndexOf("return dialog;", demoGuard, StringComparison.Ordinal);
        Assert.True(picker >= 0 && showDialog > picker && factory > showDialog && demoGuard > factory &&
            initial > demoGuard && recent > demoGuard && returnDialog > initial && returnDialog > recent);
        Assert.Contains("ExportFilePublication.Stage(destination, generate)", source);
    }

    [Fact]
    public void StrictWindowsRootBoundaryDoesNotAcceptCaseVariant()
    {
        if (!OperatingSystem.IsWindows()) return;
        var parent = Path.GetFullPath(Path.GetTempPath());
        var root = Path.Combine(parent, "demo-case");
        Assert.Throws<InvalidOperationException>(() =>
            DemoMode.RequireUnredirectedProfilePath(root, Path.Combine(parent, "DEMO-CASE", "file")));
    }

    [Fact]
    public void ExistingOrdinaryDirectoryAndFilePassCanonicalCheck()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "regular file.txt");
            File.WriteAllText(file, "demo");
            Assert.Equal(file, DemoMode.RequireUnredirectedProfilePath(root, file));
            Assert.Equal(root, DemoMode.RequireUnredirectedProfilePath(root, root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ExistingShortAliasIsRejectedWhenVolumeProvidesOne()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "Long folder name for demo");
        Directory.CreateDirectory(folder);
        try
        {
            var buffer = new System.Text.StringBuilder(32768);
            var count = GetShortPathName(folder, buffer, (uint)buffer.Capacity);
            // 8.3 generation can be disabled. Never create an alias on the user's behalf.
            if (count == 0 || count >= (uint)buffer.Capacity) return;
            var alias = buffer.ToString();
            if (string.Equals(folder, alias, StringComparison.OrdinalIgnoreCase)) return;
            Assert.Throws<InvalidOperationException>(() =>
                DemoMode.RequireUnredirectedProfilePath(root, Path.Combine(alias, "new.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string path, System.Text.StringBuilder buffer, uint capacity);

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);
}
