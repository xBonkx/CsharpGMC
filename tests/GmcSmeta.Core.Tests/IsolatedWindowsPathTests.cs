using System.Runtime.InteropServices;
using GmcSmeta.Core.Isolation;

namespace GmcSmeta.Core.Tests;

public sealed class IsolatedWindowsPathTests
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
            IsolatedProfile.RequireUnredirectedProfilePath(root, root + "\\" + relative));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void WindowsDeviceAndNetworkNamespacesAreRejected()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var path in new[] { @"\\?\C:\temp\file", @"\\.\NUL", @"\\server\share\file", @"C:relative" })
            Assert.Throws<InvalidOperationException>(() => IsolatedWindowsPaths.Validate(path));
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
                IsolatedProfile.RequireUnredirectedProfilePath(root, alias));
            Assert.Equal("office", File.ReadAllText(original));
            File.Delete(alias);
            var own = Path.Combine(root, "own.txt");
            File.WriteAllText(own, "demo");
            Assert.Equal(own, IsolatedProfile.RequireUnredirectedProfilePath(root, own));
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void ContainmentRespectsVolumeRootAndHostCaseSensitivity()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "demo-case", "file"));
        Assert.True(IsolatedProfile.IsWithin(Path.GetPathRoot(path)!, path));
        var root = Path.GetDirectoryName(path)!;
        Assert.Equal(OperatingSystem.IsWindows(),
            IsolatedProfile.IsWithin(root, Path.Combine(Path.GetDirectoryName(root)!, "DEMO-CASE", "file")));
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
        var policy = source.IndexOf("return IsolatedFileDialogPolicy.Apply(new SaveFileDialog", factory, StringComparison.Ordinal);
        Assert.True(picker >= 0 && showDialog > picker && factory > showDialog && policy > factory);
        Assert.Contains("ExportFilePublication.Stage(destination, generate)", source);
        var common = AppResourceSource.ReadSource("IsolatedFileDialogPolicy.cs");
        var demoGuard = common.IndexOf("if (IsolatedProfile.Active)", StringComparison.Ordinal);
        var initial = common.IndexOf("dialog.InitialDirectory = AppConfig.IsolatedWorkspaceDirectory();", demoGuard, StringComparison.Ordinal);
        var recent = common.IndexOf("dialog.AddToRecent = false;", demoGuard, StringComparison.Ordinal);
        var returnDialog = common.IndexOf("return dialog;", demoGuard, StringComparison.Ordinal);
        Assert.True(demoGuard >= 0 && initial > demoGuard && recent > demoGuard &&
            returnDialog > initial && returnDialog > recent);
    }

    [Fact]
    public void EstimateExcelImportUsesSameIsolatedPickerInBothBranches()
    {
        var source = AppResourceSource.ReadSource("EstimateView.Import.cs");
        var scoped = source.IndexOf("var picker = CreateRowsImportDialog();", StringComparison.Ordinal);
        var scopedShow = source.IndexOf("picker.ShowDialog", scoped, StringComparison.Ordinal);
        var ordinary = source.IndexOf("var dialog = CreateRowsImportDialog();", scopedShow, StringComparison.Ordinal);
        var ordinaryShow = source.IndexOf("dialog.ShowDialog", ordinary, StringComparison.Ordinal);
        var factory = source.IndexOf("internal static Microsoft.Win32.OpenFileDialog CreateRowsImportDialog()", ordinaryShow, StringComparison.Ordinal);
        var policy = source.IndexOf("IsolatedFileDialogPolicy.Apply(new Microsoft.Win32.OpenFileDialog", factory, StringComparison.Ordinal);
        Assert.True(scoped >= 0 && scopedShow > scoped && ordinary > scopedShow &&
            ordinaryShow > ordinary && factory > ordinaryShow && policy > factory);
        Assert.Equal(1, source.Split("new Microsoft.Win32.OpenFileDialog", StringSplitOptions.None).Length - 1);
        Assert.Contains("Excel (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls", source[factory..]);
    }

    [Fact]
    public void ObjectFolderPickerUsesSharedDemoDefaultWithoutChangingChosenFolder()
    {
        var source = AppResourceSource.ReadSource("ObjectDialog.xaml.cs");
        var browse = source.IndexOf("var dialog = CreateFolderPicker(FolderInput.Text);", StringComparison.Ordinal);
        var selection = source.IndexOf("if (dialog.ShowDialog(this) == true) FolderInput.Text = dialog.FolderName;", browse, StringComparison.Ordinal);
        var factory = source.IndexOf("internal static OpenFolderDialog CreateFolderPicker(string folder)", selection, StringComparison.Ordinal);
        var nativeOfficeDefault = source.IndexOf("dialog.InitialDirectory = folder;", factory, StringComparison.Ordinal);
        var sharedPolicy = source.IndexOf("return IsolatedFileDialogPolicy.Apply(dialog);", nativeOfficeDefault, StringComparison.Ordinal);
        Assert.True(browse >= 0 && selection > browse && factory > selection && nativeOfficeDefault > factory && sharedPolicy > nativeOfficeDefault);
        Assert.Contains("System.IO.Path.IsPathFullyQualified(folder) && !folder.StartsWith(@\"\\\\\")", source);
        Assert.Contains("Multiselect = false", source[factory..]);
        Assert.Equal(1, source.Split("new OpenFolderDialog", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void NewEstimateExcelCreateUsesSharedDemoPickerOnlyAfterRecoveryGate()
    {
        var source = AppResourceSource.ReadSource("MainWindow.ExcelImport.cs");
        var factory = source.IndexOf("internal static Microsoft.Win32.OpenFileDialog CreateExcelCreatePicker()", StringComparison.Ordinal);
        var policy = source.IndexOf("IsolatedFileDialogPolicy.Apply(new Microsoft.Win32.OpenFileDialog", factory, StringComparison.Ordinal);
        var import = source.IndexOf("private async Task ImportExcelForObjectAsync(", policy, StringComparison.Ordinal);
        var recovery = source.IndexOf("return; // A recovery request never re-opens or resubmits the workbook.", import, StringComparison.Ordinal);
        var picker = source.IndexOf("var fileDialog = CreateExcelCreatePicker();", recovery, StringComparison.Ordinal);
        var showDialog = source.IndexOf("if (fileDialog.ShowDialog(this) != true || !ContextCurrent()) return;", picker, StringComparison.Ordinal);
        var explicitChoice = source.IndexOf("var fileName = fileDialog.FileName;", showDialog, StringComparison.Ordinal);
        var read = source.IndexOf("ExcelWorkbookReader.ReadWithFingerprint(fileName, cancel.Token)", explicitChoice, StringComparison.Ordinal);
        Assert.True(factory >= 0 && policy > factory && import > policy && recovery > import && picker > recovery &&
            showDialog > picker && explicitChoice > showDialog && read > explicitChoice);
        Assert.Contains("Книги Excel (*.xlsx;*.xlsm;*.xls)|*.xlsx;*.xlsm;*.xls", source[factory..import]);
        Assert.Contains("CheckFileExists = true", source[factory..import]);
        Assert.Equal(1, source.Split("new Microsoft.Win32.OpenFileDialog", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void OrdersUseOneDefaultFolderAndRetainItsGuardedDemoPickerLocation()
    {
        var legacy = AppResourceSource.ReadSource("OrdersWindow.xaml.cs");
        var scoped = AppResourceSource.ReadSource("OrdersWindow.Scoped.cs");
        Assert.Contains("var folder = DefaultFolder(site);", legacy);
        Assert.Contains("var folder = DefaultFolder(snapshot.Site);", scoped);
        Assert.DoesNotContain("PeopleRules.SafeFileName(site.Name)", legacy);
        var defaultFolder = scoped[scoped.IndexOf("private static string DefaultFolder(AccessSite site)", StringComparison.Ordinal)..
            scoped.IndexOf("private void UpdateScopedControls()", StringComparison.Ordinal)];
        Assert.Contains("IsolatedProfile.Active", defaultFolder);
        Assert.Contains("IsolatedProfile.ProfilePath(Path.Combine(GmcSmeta.Core.Isolation.IsolatedProfile.ProfileRoot,", defaultFolder);
        Assert.Contains("\"workspace\", \"orders\", PeopleRules.SafeFileName(site.Name), \"допуск\"", defaultFolder);
        Assert.Contains("Directory.Exists(site.Folder) ? Path.Combine(site.Folder, \"допуск\")", defaultFolder);
        Assert.Contains("Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)", defaultFolder);

        var output = legacy[legacy.IndexOf("private async void OutputFolder_Click(", StringComparison.Ordinal)..
            legacy.IndexOf("internal static OpenFolderDialog CreateOutputFolderPicker(", StringComparison.Ordinal)];
        Assert.Contains("IsolatedProfile.EnsureProfileDirectory(folder)", output);
        Assert.Contains("var choose = CreateOutputFolderPicker(initial);", output);
        Assert.Contains("if (choose.ShowDialog(this) == true && !_closed)", output);
        Assert.Contains("_folder = GmcSmeta.Core.Isolation.IsolatedProfile.ProfilePath(choose.FolderName);", output);
        var factory = legacy.IndexOf("internal static OpenFolderDialog CreateOutputFolderPicker(", StringComparison.Ordinal);
        var recheck = legacy.IndexOf("IsolatedProfile.ProfilePath(initial);", factory, StringComparison.Ordinal);
        var policy = legacy.IndexOf("IsolatedFileDialogPolicy.Apply(new OpenFolderDialog", recheck, StringComparison.Ordinal);
        var initial = legacy.IndexOf("choose.InitialDirectory = safeInitial;", policy, StringComparison.Ordinal);
        Assert.True(factory >= 0 && recheck > factory && policy > recheck && initial > policy);
    }

    [Fact]
    public void CompanyLogoPickerUsesSharedDemoDefaultAndPreservesExplicitImageSource()
    {
        var source = AppResourceSource.ReadSource("WorkspaceReferenceWindows.cs");
        var picker = source.IndexOf("var dialog = CreateLogoPicker();", StringComparison.Ordinal);
        var choice = source.IndexOf("if (dialog.ShowDialog(this) != true) return;", picker, StringComparison.Ordinal);
        var path = source.IndexOf("var path = dialog.FileName;", choice, StringComparison.Ordinal);
        var reader = source.IndexOf("await Task.Run(() => ReadLogoImage(path));", path, StringComparison.Ordinal);
        var factory = source.IndexOf("internal static OpenFileDialog CreateLogoPicker()", reader, StringComparison.Ordinal);
        var policy = source.IndexOf("IsolatedFileDialogPolicy.Apply(new OpenFileDialog", factory, StringComparison.Ordinal);
        Assert.True(picker >= 0 && choice > picker && path > choice && reader > path && factory > reader && policy > factory);
        Assert.Contains("Изображения (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp", source[factory..]);
        Assert.Equal(1, source.Split("new OpenFileDialog", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void StrictWindowsRootBoundaryDoesNotAcceptCaseVariant()
    {
        if (!OperatingSystem.IsWindows()) return;
        var parent = Path.GetFullPath(Path.GetTempPath());
        var root = Path.Combine(parent, "demo-case");
        Assert.Throws<InvalidOperationException>(() =>
            IsolatedProfile.RequireUnredirectedProfilePath(root, Path.Combine(parent, "DEMO-CASE", "file")));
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
            Assert.Equal(file, IsolatedProfile.RequireUnredirectedProfilePath(root, file));
            Assert.Equal(root, IsolatedProfile.RequireUnredirectedProfilePath(root, root));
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
                IsolatedProfile.RequireUnredirectedProfilePath(root, Path.Combine(alias, "new.txt")));
        }
        finally { Directory.Delete(root, true); }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathName(string path, System.Text.StringBuilder buffer, uint capacity);

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newFileName, string existingFileName, IntPtr securityAttributes);
}
