using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;

namespace GmcSmeta.App.Checks;

// Detached WPF controls only: no window is shown and no SQL reader is started.
internal static class KsEmbeddedLifecycleChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        var workspace = new ContractActsWorkspace();
        var host = (ContentControl)workspace.FindName("EditorGroupHost");
        var native = (ActsEditorView)workspace.FindName("EmbeddedEditor");
        var version = typeof(ContractActsWorkspace).GetField("_groupPresentationVersion", Private)!;
        var close = typeof(ContractActsWorkspace).GetMethod("CloseEditorGroupReport", Private,
            null, [typeof(long), typeof(bool)], null)!;
        var suspend = typeof(ContractActsWorkspace).GetMethod("SuspendEditorGroupReport", Private)!;
        var windows = Application.Current.Windows.Count;

        void Mount(object content)
        {
            host.Content = content;
            host.Visibility = Visibility.Visible;
            native.Visibility = Visibility.Collapsed;
        }
        void RequireClosed()
        {
            Require(host.Content is null && host.Visibility == Visibility.Collapsed &&
                native.Visibility == Visibility.Visible, "Did not restore the original editor");
            Require(Application.Current.Windows.Count == windows, "Created another window");
        }

        // A linked KS-2 used to be left attached: the old close method only handled KS-3.
        var linked = new ActsEditorView();
        Mount(linked);
        close.Invoke(workspace, [0L, false]);
        RequireClosed();
        Require(ReferenceEquals(native, workspace.FindName("EmbeddedEditor")), "Replaced the writable editor");

        // A delayed cleanup from the previous presentation must not dispose its replacement.
        var group = new KsGroupReportWindow("", 1, "1");
        group.IsEmbeddedInstalled = true;
        Mount(group);
        version.SetValue(workspace, 2L);
        close.Invoke(workspace, [1L, false]);
        Require(ReferenceEquals(host.Content, group) && group.IsEmbeddedInstalled,
            "An old visit disposed or detached the current KS-3");
        close.Invoke(workspace, [2L, false]);
        Require(!group.IsEmbeddedInstalled, "KS-3 was not disposed on departure");
        RequireClosed();

        // Hiding or unloading the workspace uses the same suspend path for either control.
        foreach (var content in new object[] { new ActsEditorView(), new KsGroupReportWindow("", 1, "2") })
        {
            Mount(content);
            suspend.Invoke(workspace, null);
            RequireClosed();
            if (content is KsGroupReportWindow report)
                Require(!report.IsEmbeddedInstalled, "Suspended report retained installation admission");
        }
        Console.WriteLine("PASS embedded KS lifecycle: linked detach, writable editor preserved, stale cleanup rejected, KS-3 disposed, suspend restores host; no SQL/windows");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
