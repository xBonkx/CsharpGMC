using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using GmcSmeta.App;

internal static class LazyContractActsChecks
{
    internal static void Run()
    {
        if (Application.Current.TryFindResource("NonBlankToolTip") is not NonBlankToolTipConverter)
            throw new Exception("KS tooltip converter must resolve from application resources before creating any KS view.");
        // Check the actual XAML, not a second hand-written copy of the page.
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.xaml")))
            root = root.Parent;
        if (root is null) throw new FileNotFoundException("Cannot find EstimateView.xaml");
        var document = XDocument.Load(Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.xaml"));
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var panel = document.Descendants(presentation + "Border")
            .Single(e => (string?)e.Attribute(xaml + "Name") == "ContractActsPanel");
        if (panel.Elements().Any() || (string?)panel.Attribute("Visibility") != "Collapsed" ||
            document.Descendants().Any(e => e.Name.LocalName == "ContractActsWorkspace"))
            throw new Exception("Estimate XAML eagerly creates the hidden KS workspace.");

        // Run the same factory used by the production tab, without Bind or SQL.
        var host = new Border { Visibility = Visibility.Collapsed };
        var first = EstimateView.EnsureContractActsWorkspace(host);
        if (!ReferenceEquals(host.Child, first) || first.HasCacheActivity ||
            first.FindName("EmbeddedEditor") is not ActsEditorView)
            throw new Exception("KS workspace did not initialize on first access.");
        host.Visibility = Visibility.Visible;
        host.Visibility = Visibility.Collapsed;
        var second = EstimateView.EnsureContractActsWorkspace(host);
        if (!ReferenceEquals(first, second) || !ReferenceEquals(host.Child, first))
            throw new Exception("Returning to KS must retain the same editor instance.");
        // Construct the KS-3 card independently: a child editor's resources cannot
        // supply its StaticResource references. Do not attach it (Loaded reads SQL).
        using var group = new KsGroupReportWindow("", 0, "resource-check");
        if (group.FindName("ActGrid") is not DataGrid)
            throw new Exception("KS-3 card did not initialize independently.");
        Console.WriteLine("Lazy KS workspace construction/reuse and independent KS-3 card OK (no SQL).");
    }
}
