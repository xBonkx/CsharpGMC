using System.Xml.Linq;

namespace GmcSmeta.Core.Tests;

/// <summary>
/// Source assertions inspect resources actually reachable from App.xaml or EstimateView.xaml,
/// not arbitrary files in Theme. Merged dictionaries are read in declaration
/// order before local entries, matching WPF lookup precedence. This is a source
/// inspection helper, not a substitute for loading BAML on Windows.
/// </summary>
internal static class AppResourceSource
{
    private static readonly XNamespace W = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    // Resolve the checkout consistently for source tests, regardless of the
    // test runner's working directory. Do not cache mutable XML documents.
    internal static string AppDirectory()
    {
        DirectoryInfo? root = new(AppContext.BaseDirectory);
        while (root is not null &&
            !File.Exists(Path.Combine(root.FullName, "src", "GmcSmeta.App", "App.xaml")))
            root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root!.FullName, "src", "GmcSmeta.App");
    }

    internal static string ReadSource(string name) =>
        File.ReadAllText(Path.Combine(AppDirectory(), name));

    internal static string ReadResourceSource(string name) =>
        ReadAllText(Path.Combine(AppDirectory(), name));

    internal static IEnumerable<string> EnumerateSources(string app, string pattern) =>
        Directory.EnumerateFiles(app, pattern, SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(app, file).Split(Path.DirectorySeparatorChar)
                .Any(part => part is "obj" or "bin"));

    internal static string ReadAllText(string path) =>
        IsApplication(path) ? Load(path).ToString() : File.ReadAllText(path);

    internal static XDocument Load(string path)
    {
        var document = XDocument.Load(path);
        if (!IsApplication(path) && !IsEstimateView(path))
            return document;

        var appDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var rootDictionary = document.Root!.Element(W + (IsApplication(path) ? "Application.Resources" : "UserControl.Resources"))!
            .Element(W + "ResourceDictionary")!;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<XElement>();
        var sources = new List<XElement>();

        Visit(rootDictionary, appDirectory);
        rootDictionary.ReplaceNodes(new XElement(W + "ResourceDictionary.MergedDictionaries", sources), entries);
        return document;

        void Visit(XElement dictionary, string directory)
        {
            foreach (var merged in dictionary.Elements(W + "ResourceDictionary.MergedDictionaries")
                         .Elements(W + "ResourceDictionary"))
            {
                var source = (string?)merged.Attribute("Source");
                if (string.IsNullOrWhiteSpace(source))
                {
                    Visit(merged, directory);
                    continue;
                }

                var fullPath = Path.GetFullPath(Path.Combine(directory, source));
                var relative = Path.GetRelativePath(appDirectory, fullPath);
                if (Path.IsPathRooted(source) || Path.IsPathRooted(relative) ||
                    relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidDataException("Unexpected application resource source: " + source);
                if (!visited.Add(fullPath))
                    throw new InvalidDataException("Repeated or cyclic application resource source: " + relative);

                var child = XDocument.Load(fullPath).Root!;
                if (child.Name != W + "ResourceDictionary")
                    throw new InvalidDataException("Not a resource dictionary: " + relative);
                sources.Add(new XElement(W + "ResourceDictionary",
                    new XAttribute("Source", relative.Replace(Path.DirectorySeparatorChar, '/'))));
                Visit(child, Path.GetDirectoryName(fullPath)!);
            }

            entries.AddRange(dictionary.Elements()
                .Where(e => e.Name != W + "ResourceDictionary.MergedDictionaries")
                .Select(e => new XElement(e)));
        }
    }

    private static bool IsApplication(string path) =>
        string.Equals(Path.GetFileName(path), "App.xaml", StringComparison.OrdinalIgnoreCase);

    private static bool IsEstimateView(string path) =>
        string.Equals(Path.GetFileName(path), "EstimateView.xaml", StringComparison.OrdinalIgnoreCase);

    internal static string ResourceKey(XElement element) =>
        (string?)element.Attribute(X + "Key") ??
        (element.Name == W + "Style" && (string?)element.Attribute("TargetType") is string target
            ? "{x:Type " + target + "}"
            : throw new InvalidDataException("Missing key: " + element.Name));
}
