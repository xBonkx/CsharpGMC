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

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);
}
