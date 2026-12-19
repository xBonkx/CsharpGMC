namespace GmcSmeta.Core.Tests;

public sealed class NewContractExcelImportSourceTests
{
    [Theory]
    [InlineData("Из Excel")]
    [InlineData("Загрузить КП из Excel")]
    public void ShellExcelButtonsUseTheImportCommandEvenWhenObjectCreationIsDisabled(string caption)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "MainWindow.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        var markup = System.Xml.Linq.XDocument.Load(Path.Combine(app, "MainWindow.xaml"));
        var button = Assert.Single(markup.Descendants().Where(n => n.Name.LocalName == "Button" && (string?)n.Attribute("Content") == caption));
        Assert.DoesNotContain(button.AncestorsAndSelf(), node =>
            ((string?)node.Attribute("IsEnabled"))?.Contains("NewObjectButton", StringComparison.Ordinal) == true);
        var binding = Assert.Single(markup.Descendants().Where(n => n.Name.LocalName == "CommandBinding" &&
            (string?)n.Attribute("Command") == (string?)button.Attribute("Command") &&
            (string?)n.Attribute("Executed") == "ImportExcelFromObject_Click"));
        Assert.Equal("ImportExcel_CanExecute", (string?)binding.Attribute("CanExecute"));
        var import = File.ReadAllText(Path.Combine(app, "MainWindow.ExcelImport.cs"));
        Assert.Contains("e.CanExecute = CanOpenExcelImport", import);
        Assert.Contains("!CanOpenExcelImport", import); // also recheck before opening a file on click
        Assert.Contains("CurrentMode != NavigationMode.Archive && CommandObject() is { Archived: false }", import);

        // Independent create buttons still fail closed: removing the panel's old binding
        // must not enable the second copy of «Новый договор» in a read-only shell.
        var emptyCreate = Assert.Single(markup.Descendants().Where(n => n.Attributes().Any(a =>
            a.Name.LocalName == "Name" && a.Value == "EmptyNewObjectButton")));
        Assert.Equal("{Binding IsEnabled, ElementName=NewObjectButton}", (string?)emptyCreate.Attribute("IsEnabled"));
    }

    [Fact]
    public void FingerprintsAndScopePreparationRunOffDispatcherAndRecheckOwnerBeforeWrite()
    {
        var import = ReadShellSource("MainWindow.ExcelImport.cs");
        Assert.Contains("var fingerprint = await Task.Run(() => SqlServerExcelExistingUpdate.FileFingerprint(fileName));", import);
        Assert.Contains("if (!ContextCurrent()) return false;", import);
        Assert.Equal(4, import.Split("!await FileCurrentAsync()").Length - 1);
        var prepare = import.IndexOf("var (command, prepared) = await Task.Run", StringComparison.Ordinal);
        var recheck = import.IndexOf("if (!PublicationCurrent() || !admissionCurrent()) return;", prepare, StringComparison.Ordinal);
        var disable = import.IndexOf("RootLayout.IsEnabled = false;", prepare, StringComparison.Ordinal);
        Assert.True(prepare >= 0 && prepare < recheck && recheck < disable);
    }

    [Fact]
    public void ObjectPageMoreOffersExcelWithoutAnArchiveOrLegacyWritePath()
    {
        var card = ReadShellSource("MainWindow.ObjectCards.cs");
        var import = ReadShellSource("MainWindow.ExcelImport.cs");
        Assert.Contains("CanOfferObjectExcelImport(o, mode)", card);
        Assert.Contains("CanOfferObjectExcelImport(ObjectRow obj, NavigationMode mode)", import);
        Assert.Contains("_serverConn is not null && !obj.Archived", import);
        Assert.Contains("SqlWritesEnabled || ScopedShellNonce is not null && mode != NavigationMode.Archive", import);
    }

    [Fact]
    public void ObjectPageMoreExcelRechecksContextAndUsesTheExactCardObject()
    {
        var code = ReadShellSource("MainWindow.xaml.cs");
        var start = code.IndexOf("private void ObjectMore_Click(", StringComparison.Ordinal);
        var end = code.IndexOf("private (string Connection, string Revision, NavigationMode Mode)? CaptureObjectMutation(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var menu = code[start..end];
        Assert.Contains("CanImport(obj)", menu);
        Assert.Contains("if (CanImport(current)) _ = ImportExcelForObjectAsync(current.Id);", menu);
        Assert.Contains("visit == _estimateOpenGeneration && nonce == ScopedShellNonce", menu);
        Assert.Contains("ReferenceEquals(server, _serverConn)", menu);
        Assert.Contains("ReferenceEquals(PageHost.Content, ObjectPage)", menu);
        Assert.Contains("Equals(fresh, obj)", menu);
        Assert.Contains("CanOfferObjectExcelImport(target, mode)", menu);
        Assert.Contains("!_excelCreateBusy", menu);
        Assert.Contains("}, writes: false);", menu);
        Assert.Contains("delete.Click += (_, _) => Run(DeleteSqlServerObjectFlow);", menu);
    }

    private static string ReadShellSource(string name)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", name)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", name));
    }

    [Fact]
    public void WholeGraphProofRechecksNativeLegalBasisAfterFinalDml()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.Core")))
            root = root.Parent;
        Assert.NotNull(root);
        var db = Path.Combine(root!.FullName, "src", "GmcSmeta.Core", "Db");
        var import = File.ReadAllText(Path.Combine(db, "SqlServerExcelImport.cs"));
        var headers = File.ReadAllText(Path.Combine(db, "SqlServerExcelImport.Headers.cs"));
        var capture = import.IndexOf("var legalBasis = ", StringComparison.Ordinal);
        var insert = import.IndexOf("var contractId = InsertContract", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < insert);
        Assert.Contains("LegalBasis = legalBasis", import);
        Assert.Contains("DATALENGTH(CONVERT(nvarchar(max),a.number))=DATALENGTH(@legalNumber)", headers);
        Assert.Contains("a.agreement_date=@legalDate OR (a.agreement_date IS NULL AND @legalDate IS NULL)", headers);
        Assert.Contains("a.company_id=@legalCompany OR (a.company_id IS NULL AND @legalCompany IS NULL)", headers);
        Assert.Contains("header.LegalBasis", headers);
    }

    [Fact]
    public void NewKpButtonUsesExistingNewDocumentImporterWithoutCreatingEmptyKp()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "ContractDialog.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        var app = Path.Combine(root!.FullName, "src", "GmcSmeta.App");
        string Read(string name) => File.ReadAllText(Path.Combine(app, name));
        var xaml = Read("ContractDialog.xaml");
        var dialog = Read("ContractDialog.xaml.cs");
        var flow = Read("MainWindow.SqlServer.cs");
        var import = Read("MainWindow.ExcelImport.cs");
        Assert.Contains("x:Name=\"ImportExcelButton\"", xaml);
        Assert.Contains("Click=\"ImportExcel_Click\"", xaml);
        Assert.Contains("MinWidth=\"110\" Visibility=\"Collapsed\"", xaml);
        Assert.Contains("allowExcelImport ? Visibility.Visible : Visibility.Collapsed", dialog);
        Assert.Contains("if (!_isNew || ImportExcelButton.Visibility != Visibility.Visible) return;", dialog);
        Assert.Contains("ImportExcelRequested = true;", dialog);
        Assert.Contains("allowExcelImport: kind == \"kp\" && baseId is null && copyFrom is null", flow);
        var begin = flow.IndexOf("if (dialog.ImportExcelRequested)", StringComparison.Ordinal);
        var create = flow.IndexOf("SqlServerWorkspace.CreateEmptyContract", begin, StringComparison.Ordinal);
        Assert.True(begin >= 0 && create > begin);
        var branch = flow[begin..create];
        Assert.Contains("await ImportExcelForObjectAsync(objectId);", branch);
        Assert.Contains("return;", branch);
        Assert.DoesNotContain("Режим импорта Excel", import);
        Assert.DoesNotContain("Обновить существующую смету из Excel?", import);
        Assert.Contains("preferredObjectId, existing", import);
        Assert.Contains("SqlServerExcelImport.Import(", import);
    }
}
