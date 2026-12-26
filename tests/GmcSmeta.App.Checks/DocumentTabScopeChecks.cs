using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Xml.Linq;
using GmcSmeta.App;

internal static class DocumentTabScopeChecks
{
    internal static void Run()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(System.IO.Path.Combine(root.FullName, "GmcSmeta.slnx"))) root = root.Parent;
        if (root is null) throw new InvalidOperationException("Repository missing");
        var source = XDocument.Load(System.IO.Path.Combine(root.FullName, "src/GmcSmeta.App/EstimateView.xaml"));
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var assembly = typeof(EstimateView).Assembly.GetName().Name;
        // Use the two actual buttons and their resource dictionary. Reset local
        // active-state brushes exactly as the production view does.
        foreach (var name in new[] { "GroupButton", "SortButton" })
        {
            var copy = new XElement(source.Descendants(ui + "Button").Single(e => (string?)e.Attribute(x + "Name") == name));
            copy.Attribute("Click")?.Remove();
            var container = new XElement(ui + "StackPanel", new XAttribute(XNamespace.Xmlns + "x", x.NamespaceName));
            container.Add(new XElement(ui + "StackPanel.Resources", new XElement(ui + "ResourceDictionary",
                new XElement(ui + "ResourceDictionary.MergedDictionaries", new XElement(ui + "ResourceDictionary",
                    new XAttribute("Source", $"pack://application:,,,/{assembly};component/EstimateViewResources.xaml"))))));
            container.Add(copy);
            var button = (Button)((StackPanel)XamlReader.Parse(container.ToString())).Children[0];
            button.Background = Brushes.LightBlue;
            button.BorderBrush = Brushes.Blue;
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.BorderBrushProperty);
            Require(button.Background is SolidColorBrush fill && fill.Color == Colors.White &&
                button.BorderBrush is SolidColorBrush border && border.Color == Color.FromRgb(0xE4, 0xE8, 0xEF),
                name + ": resetting the active view must restore a white background and light border");
        }
        foreach (var firstName in new[] { "EstimateModeTab", "ContractEstimateTab", "ContractMaterialsModeTab" })
        {
            var origin = source.Descendants(ui + "RadioButton").Single(item => (string?)item.Attribute(x + "Name") == firstName).Parent!;
            StackPanel CopyTabs()
            {
                var copy = new XElement(origin);
                foreach (var element in copy.DescendantsAndSelf())
                    // Preserve actual controls, scoped radio grouping and styles. Only
                    // remove the known owner-bound handlers: this detached fixture
                    // has no EstimateView code-behind (including the new input guard).
                    foreach (var attribute in element.Attributes().Where(a => a.Name.LocalName is
                        "Checked" or "Unchecked" or "Click" or "PreviewMouseLeftButtonDown" or "PreviewGotKeyboardFocus" or "ToolTip").ToArray()) attribute.Remove();
                copy.AddFirst(new XElement(ui + "StackPanel.Resources", new XElement(ui + "ResourceDictionary",
                    new XElement(ui + "ResourceDictionary.MergedDictionaries", new XElement(ui + "ResourceDictionary",
                        new XAttribute("Source", $"pack://application:,,,/{assembly};component/EstimateViewResources.xaml"))))));
                copy.SetAttributeValue(XNamespace.Xmlns + "x", x.NamespaceName);
                return (StackPanel)XamlReader.Parse(copy.ToString());
            }
            var first = CopyTabs();
            var second = CopyTabs();
            var host = new StackPanel(); host.Children.Add(first); host.Children.Add(second);
            var window = new Window { Content = host, Width = 1000, Height = 220, ShowInTaskbar = false };
            try
            {
                window.Show(); window.UpdateLayout();
                var firstTabs = first.Children.OfType<RadioButton>().ToArray();
                var secondTabs = second.Children.OfType<RadioButton>().ToArray();
                firstTabs[0].IsChecked = true;
                first.Visibility = Visibility.Collapsed;
                secondTabs[1].IsChecked = true;
                first.Visibility = Visibility.Visible;
                window.UpdateLayout();
                Require(firstTabs[0].IsChecked == true, firstName + ": another cached document cleared the active tab");
                Require(firstTabs.Count(tab => tab.IsChecked == true) == 1 && secondTabs.Count(tab => tab.IsChecked == true) == 1,
                    firstName + ": each document needs its own selected tab");
                if (firstName != "ContractMaterialsModeTab")
                {
                    Require(((SolidColorBrush)firstTabs[0].Foreground).Color == Colors.White, firstName + ": active label/icon is not white");
                    var glyph = Descendants(firstTabs[0]).OfType<System.Windows.Shapes.Path>().FirstOrDefault();
                    Require(glyph?.Stroke is SolidColorBrush brush && brush.Color == Colors.White, firstName + ": active glyph did not follow selection");
                }
                secondTabs[0].IsChecked = true;
                Require(secondTabs[0].IsChecked == true && secondTabs[1].IsChecked == false,
                    firstName + ": tabs inside one document no longer exclude each other");
            }
            finally { window.Close(); }
        }
        Console.WriteLine("PASS document tab scope: cached KP, contract and cost navigation retain independent selection and active glyph colors");
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
    private static void Require(bool passed, string message)
    { if (!passed) throw new InvalidOperationException(message); }
}
