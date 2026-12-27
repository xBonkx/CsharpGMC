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
        Assert.Contains("_excelCreatePending is not null ||", import);
        Assert.Contains("CurrentMode != NavigationMode.Archive && ExcelImportPageReady(PageHost.Content)", import);

        // Independent create buttons still fail closed: removing the panel's old binding
        // must not enable the second copy of «Новый договор» in a read-only shell.
        var emptyCreate = Assert.Single(markup.Descendants().Where(n => n.Attributes().Any(a =>
            a.Name.LocalName == "Name" && a.Value == "EmptyNewObjectButton")));
        Assert.Equal("{Binding IsEnabled, ElementName=NewObjectButton}", (string?)emptyCreate.Attribute("IsEnabled"));
    }

    [Fact]
    public void ScopedShellExcelCommandAndPrePickerUseTheSameCurrentEditorGateWithoutBlockingRecovery()
    {
        var import = ReadShellSource("MainWindow.ExcelImport.cs");
        var gate = import[import.IndexOf("private static bool ExcelImportPageReady(", StringComparison.Ordinal)..
            import.IndexOf("private bool CanOfferObjectExcelImport(", StringComparison.Ordinal)];
        Assert.Contains("page is not EstimateView editor || editor.CanTransferDocument", gate);
        Assert.Contains("_ready && !_startupClosed && !_excelCreateBusy", gate);
        Assert.Contains("SqlWritesEnabled || ScopedShellNonce is not null", gate);
        Assert.Contains("_excelCreatePending is not null ||", gate);
        Assert.Contains("CurrentMode != NavigationMode.Archive && ExcelImportPageReady(PageHost.Content)", gate);
        Assert.DoesNotContain("HasGridEdit", gate); // no duplicate editor policy
        var method = import[import.IndexOf("private async Task ImportExcelForObjectAsync(", StringComparison.Ordinal)..];
        var recovery = method.IndexOf("if (scopedNonce is not null && _excelCreatePending is not null)", StringComparison.Ordinal);
        var context = method.IndexOf("bool ContextCurrent()", StringComparison.Ordinal);
        var prePicker = method.IndexOf("if (scopedNonce is not null && !ContextCurrent()) return;", StringComparison.Ordinal);
        var picker = method.IndexOf("var fileDialog = CreateExcelCreatePicker();", StringComparison.Ordinal);
        var after = method.IndexOf("if (fileDialog.ShowDialog(this) != true || !ContextCurrent()) return;", StringComparison.Ordinal);
        Assert.True(recovery >= 0 && recovery < context && context < prePicker && prePicker < picker && picker < after);
        Assert.Contains("await RunOwnedExcelCreateAsync(scopedNonce, null, null, null, () => false);", method[recovery..context]);
        Assert.Contains("return; // A recovery request never re-opens or resubmits the workbook.", method[recovery..context]);
        Assert.Contains("if (scopedNonce is null && !SqlWritesEnabled) return;", method[..recovery]);
        Assert.Contains("scopedNonce is null ? SqlWritesEnabled :", method[context..prePicker]);
        Assert.Contains("scopedNonce == ScopedShellNonce && ExcelImportPageReady(page)", method[context..prePicker]);
        Assert.Contains("sourceCurrent?.Invoke() != false", method[context..prePicker]);
        Assert.Contains("ReferenceEquals(server, _serverConn) && ReferenceEquals(page, PageHost.Content)", method[context..prePicker]);
        Assert.Contains("visit == _estimateOpenGeneration && modeAtStart == CurrentMode", method[context..prePicker]);
        Assert.Contains("preferred is null || _objects.Any(obj => Equals(obj, preferred))", method[context..prePicker]);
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
    public void OwnedExcelLegalWitnessReadsTheOfficialNativeCreationTimestamp()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        const string schemaPath = "tools/sql-migrations/proposals/agreements/expand_v32.sql";
        while (root is not null && !File.Exists(Path.Combine(root.FullName, schemaPath)))
            root = root.Parent;
        Assert.NotNull(root);
        var schema = File.ReadAllText(Path.Combine(root!.FullName, schemaPath));
        var db = Path.Combine(root.FullName, "src", "GmcSmeta.Core", "Db");
        var legal = File.ReadAllText(Path.Combine(db, "SqlExcelCreateCommand.Legal.cs"));
        var entry = File.ReadAllText(Path.Combine(db, "SqlExcelCreateCommand.cs"));
        var read = legal[legal.IndexOf("internal static LegalChoice[] ReadLegal(", StringComparison.Ordinal)..
            legal.IndexOf("private static string LegalNativeDigest(", StringComparison.Ordinal)];
        Assert.Contains("created_utc datetime2 NOT NULL", schema);
        Assert.Contains("a.work_title,a.created_utc", read);
        Assert.DoesNotContain("a.created_at", read);
        Assert.Contains("SELECT TOP(101)", read);
        Assert.Contains("FORCESEEK(IX_s1_subject_agreement_owner(object_id))", read);
        Assert.Contains("locked ? \" WITH (HOLDLOCK) \"", read);
        Assert.Contains("ON co.id=a.company_id WHERE a.object_id=@owner AND a.archived=0", read);
        Assert.Contains("AND a.id=@agreement", read);
        Assert.Contains("values[i] = reader.GetValue(i)", read);
        Assert.Contains("var native = LegalNativeDigest(values);", read);
        Assert.Contains("rows.Count == 100) return []", read);
        Assert.Contains("if (reader.NextResult()) throw", read);
        Assert.Contains("actual.Count == 1 && actual[0] == expected", legal);
        Assert.Contains("MatchesLegal(legal, ReadLegal(conn, tx, original.ObjectId, legal.Target.Id, locked, token))", legal);
        Assert.Contains("if (objectId is not long id || !ReviewedLegalShape(conn, tx, token)) return basis;", entry);
        Assert.Contains("ReadLegal(conn, tx, id, null, locked: false, token)", entry);
        Assert.Contains("SqlExcelCreateCommand.CaptureAsync(connection, scopedNonce, preferred?.Id,", ReadShellSource("MainWindow.ExcelImport.cs"));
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
