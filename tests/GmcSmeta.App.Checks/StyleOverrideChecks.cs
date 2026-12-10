using System.IO;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;

/// <summary>
/// SPACE-18 acceptance: every compiled module keeps its own semantic styles in the
/// module resource dictionary, no module key is silently resolved from App.xaml, and
/// the shared keys those modules consume still resolve to the same application
/// instances. No SQL; the panes are created without being shown.
/// </summary>
internal static class StyleOverrideChecks
{
    private static readonly string[] SharedKeys =
    [
        "PythonIconSearch", "Segment", "PythonToolbarButton", "UiMutedTextBrush",
        "GridSelectionBrush", "UiPageHeading", "UiCaptionSize",
    ];

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space18"));
        if (writeEvidence) Directory.CreateDirectory(output);
        var rows = new List<string> { "element\tlocalStyles\tsharedResolved\tappShadow" };
        var totalShared = 0;
        var totalLocal = 0;

        foreach (var (name, control) in Cases())
        {
            var local = Keys(control.Resources)
                .Where(key => control.Resources[key] is Style)
                .ToArray();
            totalLocal += local.Length;
            Require(local.Length > 0, $"SPACE-18: {name} exposes no local module styles.");

            foreach (var key in local)
            {
                var resolved = control.TryFindResource(key);
                Require(resolved is Style,
                    $"SPACE-18: {name} cannot resolve its own style '{key}'.");
                Require(Application.Current.TryFindResource(key) is not Style appStyle ||
                    ReferenceEquals(appStyle, resolved),
                    $"SPACE-18: {name} style '{key}' shadows a different application style.");
            }

            var sharedResolved = 0;
            foreach (var key in SharedKeys)
            {
                var resolved = control.TryFindResource(key);
                if (resolved is null) continue;
                Require(ReferenceEquals(resolved, Application.Current.FindResource(key)),
                    $"SPACE-18: {name} does not inherit the shared style '{key}'.");
                sharedResolved++;
            }
            totalShared += sharedResolved;
            rows.Add($"{name}\t{local.Length}\t{sharedResolved}\t0");
            Console.WriteLine($"PASS SPACE-18 {name}: {local.Length} module styles, " +
                $"{sharedResolved} shared styles reference-equal, no application shadow.");
        }

        Require(totalLocal >= 20,
            $"SPACE-18: expected at least 20 compiled module styles, found {totalLocal}.");
        Require(totalShared > 0,
            "SPACE-18: the sampled modules do not resolve any shared application style.");
        if (writeEvidence) File.WriteAllLines(Path.Combine(output, "space18-style-overrides.tsv"), rows);

        Console.WriteLine($"PASS SPACE-18: {totalLocal} compiled module styles resolve locally, " +
            $"{totalShared} shared style lookups stay reference-equal to App.xaml, no shadowing key.");
    }

    private static IEnumerable<(string Name, FrameworkElement Control)> Cases()
    {
        yield return ("ProcurementPane", new ProcurementPane("", 0, "SPACE-18"));
        yield return ("ShipmentsPane", new ShipmentsPane("", 0, "SPACE-18"));
        yield return ("DeletePositionsDialog", new DeletePositionsDialog(new[] { "Позиция 1" }, 1));
        yield return ("ArchiveYearDialog", new ArchiveYearDialog("Объект", 2025, 2026));
    }

    private static IEnumerable<string> Keys(ResourceDictionary resources)
    {
        foreach (var key in resources.Keys)
            if (key is string text) yield return text;
        foreach (var merged in resources.MergedDictionaries)
        foreach (var key in Keys(merged))
            yield return key;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
