using System.Windows;

namespace GmcSmeta.App;

/// <summary>
/// Modules deferred by the owner on 01.12.2026. Preserve their code and data,
/// but do not expose launch commands or let old local settings enable them.
/// </summary>
public static class WorkspaceModules
{
    public static bool PtoAvailable => false;
    public static bool PassportsAvailable => false;
    public static bool MetalAvailable => false;
    public static Visibility PtoVisibility => PtoAvailable ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility PassportsVisibility => PassportsAvailable ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility MetalVisibility => MetalAvailable ? Visibility.Visible : Visibility.Collapsed;
}
