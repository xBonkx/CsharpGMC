namespace GmcSmeta.Core.Tests;

public sealed class ConsequentialConfirmationSourceTests
{
    private static string Source(string file)
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", file)))
            root = root.Parent;
        Assert.NotNull(root);
        return File.ReadAllText(Path.Combine(root!.FullName, "src", "GmcSmeta.App", file));
    }

    [Theory]
    [InlineData("EstimateView.Import.cs", "MessageBoxImage.Question, MessageBoxResult.Cancel);", "if (mode == MessageBoxResult.Cancel || !RouteIdentityCurrent() || !CanAppendImport(revision)) return;")]
    [InlineData("PtoWindow.Packages.cs", "MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);", "if(kind==MessageBoxResult.Cancel)return;")]
    [InlineData("MetalRegisterWindow.cs", "\"Учёт металла\",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)", "!= MessageBoxResult.Yes) return;")]
    [InlineData("MetalRegisterWindow.cs", "\"Первоначальный импорт\",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)", "!= MessageBoxResult.Yes) return;")]
    [InlineData("MetalWarehouseWindow.xaml.cs", "MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)", "!= MessageBoxResult.Yes) return;")]
    public void ConsequentialMessageBoxesDefaultToNonMutation(string file, string expectedDefault, string cancelGuard)
    {
        var source = Source(file);
        var offset = source.IndexOf(expectedDefault, StringComparison.Ordinal);
        Assert.True(offset >= 0, $"Missing safe default in {file}");
        var suffix = source.Substring(offset + expectedDefault.Length);
        Assert.Contains(cancelGuard, suffix[..Math.Min(suffix.Length, 120)]);
    }

    [Fact]
    public void WorkshopBatchPromptRequiresExplicitConfirmationBeforeWrite()
    {
        var prompt = Source("PromptDialog.cs");
        Assert.Contains("IsDefault = allowDefault", prompt);
        Assert.Contains("IsCancel = true", prompt);
        Assert.Contains("DialogResult = false", prompt);

        var source = Source("ProcurementPane.Requests.cs");
        var start = source.IndexOf("private async void ProcurementToShop_Click", StringComparison.Ordinal);
        var end = source.IndexOf("private async void ProcurementOrder_Click", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var route = source[start..end];
        var dialog = route.IndexOf("allowDefault: false", StringComparison.Ordinal);
        var cancel = route.IndexOf("if (prompt.ShowDialog() != true) return;", StringComparison.Ordinal);
        var write = route.IndexOf("operation.BeginWrite()", StringComparison.Ordinal);
        Assert.True(dialog >= 0 && cancel > dialog && write > cancel);
        Assert.Contains("SqlServerProcurement.SetProc(", route[write..]);
    }

    [Theory]
    [InlineData("MainWindow.ContractTransfer.cs", "IsDefault=false", "ModalFormKeyboard.Configure(dialog,picker,cancel,picker,cancel,confirm)", "if(picker.SelectedItem is ObjectRow) dialog.DialogResult=true")]
    [InlineData("KsSelectedGroupDialog.cs", "IsDefault = false", "ModalFormKeyboard.Configure(this, _number, cancel, _number, cancel, ok)", "if (!string.IsNullOrWhiteSpace(GroupNumber)) DialogResult = true")]
    public void TransferAndGroupingRequireExplicitConfirmation(string file, string noDefault, string focus, string guard)
    {
        var source = Source(file);
        Assert.Contains(noDefault, source);
        Assert.DoesNotContain("IsDefault=true", source);
        Assert.DoesNotContain("IsDefault = true", source);
        Assert.Contains(focus, source);
        Assert.Contains(guard, source);
        Assert.Contains("IsCancel", source);
    }

    [Fact]
    public void InitialCostsRequireExplicitValidatedSaveAndCancelDoesNotWrite()
    {
        var source = Source("AllContractActsWindow.InitialCosts.cs");
        Assert.Contains("IsDefault = false", source);
        Assert.DoesNotContain("IsDefault = true", source);
        Assert.Contains("ModalFormKeyboard.Configure(dialog, start, cancel, start, year, reset, cancel, save)", source);
        Assert.Contains("if (start.IsKeyboardFocused) start.SelectAll()", source);
        Assert.Contains("save.Click += (_, _) => { if (ValidateInput()) dialog.DialogResult = true; };", source);
        var cancel = source.IndexOf("if (dialog.ShowDialog() != true", StringComparison.Ordinal);
        var write = source.IndexOf("SqlServerKsInitialCosts.Save(", StringComparison.Ordinal);
        Assert.True(cancel >= 0 && write > cancel);
        Assert.Contains("!ReferenceEquals(scope, _scope)", source[cancel..write]);
    }

    [Theory]
    [InlineData("ReplaceDialog.xaml", "Accept_Click")]
    [InlineData("ArchiveYearDialog.xaml", "Move_Click")]
    public void ConsequentialDialogDoesNotDefaultToApply(string file, string click)
    {
        var doc = System.Xml.Linq.XDocument.Parse(Source(file));
        var buttons = doc.Descendants().Where(e => e.Name.LocalName == "Button").ToArray();
        var apply = Assert.Single(buttons.Where(e => (string?)e.Attribute("Click") == click));
        Assert.NotEqual("True", (string?)apply.Attribute("IsDefault"));
        Assert.Contains(buttons, e => (string?)e.Attribute("IsCancel") == "True");
    }
}
