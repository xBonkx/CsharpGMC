using GmcSmeta.Core;
using GmcSmeta.Core.Demo;
using Microsoft.Win32;

namespace GmcSmeta.App;

/// <summary>Isolate implicit DEMO picker defaults, without restricting explicit file choices.</summary>
internal static class DemoFileDialogPolicy
{
    internal static T Apply<T>(T dialog) where T : CommonItemDialog
    {
        if (DemoMode.Active)
        {
            // Avoid the last office directory and the Windows Recent Documents list.
            dialog.InitialDirectory = AppConfig.DemoWorkspaceDirectory();
            dialog.AddToRecent = false;
        }
        return dialog;
    }
}
