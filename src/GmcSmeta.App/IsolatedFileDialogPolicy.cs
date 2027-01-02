using GmcSmeta.Core;
using GmcSmeta.Core.Isolation;
using Microsoft.Win32;

namespace GmcSmeta.App;

/// <summary>Isolate isolated picker defaults, without restricting explicit file choices.</summary>
internal static class IsolatedFileDialogPolicy
{
    internal static T Apply<T>(T dialog) where T : CommonItemDialog
    {
        if (IsolatedProfile.Active)
        {
            // Avoid the last office directory and the Windows Recent Documents list.
            dialog.InitialDirectory = AppConfig.IsolatedWorkspaceDirectory();
            dialog.AddToRecent = false;
        }
        return dialog;
    }
}
