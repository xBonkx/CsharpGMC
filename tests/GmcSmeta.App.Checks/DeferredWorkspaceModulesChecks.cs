using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;

internal static class DeferredWorkspaceModulesChecks
{
    internal static void Run()
    {
        var window = new MainWindow();
        try
        {
            Require(!WorkspaceModules.PtoAvailable && !WorkspaceModules.PassportsAvailable && !WorkspaceModules.MetalAvailable,
                "Owner-deferred modules must stay unavailable");
            foreach (var name in new[] { "PtoModeToggle", "PtoMenuItem", "MetalRegisterMenuItem", "MetalWarehouseMenuItem" })
                Require(((FrameworkElement)window.FindName(name)).Visibility == Visibility.Collapsed, "Hidden launch command: " + name);
            var mode = (MenuItem)window.FindName("PtoModeToggle");
            mode.IsChecked = true; // Simulates a stale toggle or programmatic invoke.
            Call("PtoMode_Click", mode, new RoutedEventArgs());
            Require(!mode.IsChecked && window.PtoModeVisibility == Visibility.Collapsed, "Old mode cannot re-enable PTO or write a new preference");
            var initialWindows = Application.Current.Windows.Count;
            foreach (var method in new[] { "Pto_Click", "ObjectPto_Click", "ObjectPassports_Click", "MetalRegister_Click", "MetalWarehouse_Click" })
                Call(method, window, new RoutedEventArgs());
            Require(Application.Current.Windows.Count == initialWindows, "Direct handlers must not open a deferred module");
            Require(WorkspaceModules.PassportsVisibility == Visibility.Collapsed && WorkspaceModules.MetalVisibility == Visibility.Collapsed,
                "Object actions and metal menu use collapsed availability");
            Console.WriteLine("Deferred PTO/AOSR/passports/metal/register modules: hidden commands, rejected mode re-enable and direct handlers PASS (no SQL, no Show).");
        }
        finally { window.Close(); }
        void Call(string method, params object[] args) => typeof(MainWindow).GetMethod(method,
            BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
