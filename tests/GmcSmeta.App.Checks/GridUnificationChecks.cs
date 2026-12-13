namespace GmcSmeta.App.Checks;

/// <summary>Fast synthetic grid acceptance without the full offline or SQL suite.</summary>
internal static class GridUnificationChecks
{
    internal static void Run()
    {
        var application = Program.CreateApplication();
        try
        {
            GridEditingChecks.Run();
            GridSelectionScopeChecks.Run();
            GridSearchShortcutChecks.Run();
            SummaryFilterChecks.Run(null, writeEvidence: false);
        }
        finally
        {
            application.Shutdown();
        }
    }
}
