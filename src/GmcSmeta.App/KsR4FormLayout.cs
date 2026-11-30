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

    // Keep the existing customer's row-height rule. Excel stores its 32.2pt
    // two-line rows as 32.25pt in the owner's corrected reference workbook.
    internal static double RowHeight(IXLCell cell, string name) =>
        Math.Round(Math.Min(409.5,Math.Max(18.75,Math.Ceiling(name.Length/60d)*14.1+4))*4,
            MidpointRounding.AwayFromZero)/4;
}
