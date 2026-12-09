using ClosedXML.Excel;

namespace GmcSmeta.App;

/// <summary>Keep the R4-tagged customer template's page geometry and typefaces.</summary>
internal static class KsR4FormLayout
{
    internal static void Print(IXLWorksheet ws, int end, string column)
    {
        ws.PageSetup.PrintAreas.Clear();
        ws.PageSetup.PrintAreas.Add("A1:" + column + end);
        // PageSetup serializes the built-in print area without a localized alias.
        // No landscape/FitToPages override: KS2 is landscape, KS3 is portrait.
        ws.ShowGridLines = false;
    }


}
