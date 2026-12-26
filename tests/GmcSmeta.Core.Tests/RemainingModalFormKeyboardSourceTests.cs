namespace GmcSmeta.Core.Tests;

public sealed class RemainingModalFormKeyboardSourceTests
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
    [InlineData("LettersWindow.xaml.cs", 1)]
    [InlineData("PtoWindow.Packages.cs", 2)]
    [InlineData("PassportsWindow.Operations.cs", 1)]
    [InlineData("PtoEditorWindow.xaml.cs", 4)]
    [InlineData("PassportsWindow.xaml.cs", 1)]
    [InlineData("LetterEditorWindow.xaml.cs", 3)]
    [InlineData("RateTransferDialog.xaml.cs", 1)]
    [InlineData("ProcurementPane.SheetImport.cs", 2)]
    [InlineData("ActsEditorView.MoreCommands.cs", 1)]
    [InlineData("ActsEditorView.xaml.cs", 1)]
    [InlineData("ActsEditorView.ExtraMenu.cs", 1)]
    [InlineData("PtoVorWindow.cs", 1)]
    public void RemainingDynamicDialogsExplicitlyConfigureFocusAndCancel(string file, int count)
    {
        var code = Source(file);
        Assert.Equal(count, code.Split("ModalFormKeyboard.Configure(", StringSplitOptions.None).Length - 1);
    }

    [Theory]
    [InlineData("ActsEditorView.xaml.cs", "dialog, nameBox, cancel, nameBox, unitBox, priceBox, ok, cancel")]
    [InlineData("ActsEditorView.ExtraMenu.cs", "dialog, picker, cancel, picker, ok, cancel")]
    [InlineData("LettersWindow.xaml.cs", "picker, list, cancel, list, attach, cancel")]
    [InlineData("LetterEditorWindow.xaml.cs", "dialog, date, cancel, date, channel, destination, confirm, cancel")]
    [InlineData("PassportsWindow.Operations.cs", "window, multiline, cancel, multiline, ok, cancel")]
    [InlineData("RateTransferDialog.xaml.cs", "dialog, search, cancel, search, choice, ok, cancel")]
    [InlineData("ProcurementPane.SheetImport.cs", "dialog, combo, cancel, combo, ok, cancel")]
    [InlineData("ProcurementPane.SheetImport.cs", "dialog,cancel,cancel,review,apply")]
    public void CommandDialogsKeepActualInputBeforeExplicitAction(string file, string order)
    {
        Assert.Contains("ModalFormKeyboard.Configure(" + order + ")", Source(file));
    }

    [Fact]
    public void SharedModalPolicyNeverAssignsDefaultWriteAndOnlyFocusesEligibleControls()
    {
        var code = Source("ModalFormKeyboard.cs");
        Assert.Contains("cancel.IsCancel = true", code);
        Assert.Contains("action.IsDefault = false", code);
        Assert.Contains("order[index].TabIndex = index", code);
        Assert.Contains("window.Loaded -= InitialFocus", code);
        Assert.Contains("control is not Button && TryFocus(control)", code);
        Assert.Contains("field.IsEnabled && field.IsVisible && field.Focusable && field.IsTabStop && field.Focus()", code);
        Assert.DoesNotContain("PreviewKeyDown", code);
    }

    [Theory]
    [InlineData("ObjectDialog.xaml", "NameInput", "SaveButton", 8)]
    [InlineData("ContractDialog.xaml", "LegalAgreementCombo", "OkButton", 17)]
    public void StandaloneFormsHaveExplicitTabOrderAndNoDefaultWrite(string file, string first, string save, int last)
    {
        var xaml = System.Xml.Linq.XDocument.Parse(Source(file));
        System.Xml.Linq.XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var controls = xaml.Descendants().Where(e => e.Attribute("TabIndex") is not null).ToArray();
        Assert.Equal(Enumerable.Range(0, last + 1), controls.Select(e => int.Parse(e.Attribute("TabIndex")!.Value)).Order());
        Assert.Contains(controls, e => (string?)e.Attribute(x + "Name") == first && (string?)e.Attribute("TabIndex") == "0");
        var action = Assert.Single(controls.Where(e => (string?)e.Attribute(x + "Name") == save));
        Assert.Equal("False", (string?)action.Attribute("IsDefault"));
        Assert.Contains(controls, e => (string?)e.Attribute("IsCancel") == "True" && (string?)e.Attribute("TabIndex") == last.ToString());
    }
}
