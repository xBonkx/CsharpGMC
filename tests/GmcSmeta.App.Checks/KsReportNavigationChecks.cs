using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Selection = GmcSmeta.App.AllContractActsWindow.GroupSelection;

namespace GmcSmeta.App.Checks;

// Run only on the isolated desktop. Exercise the actual editor host and tree
// navigation, leaving the overview detached and the report SQL reader dormant.
internal static class KsReportNavigationChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        var workspace = new ContractActsWorkspace();
        var window = new Window { Content = workspace, Width = 1000, Height = 680, ShowInTaskbar = false };
        var host = (ContentControl)workspace.FindName("EditorGroupHost");
        var editor = (ActsEditorView)workspace.FindName("EmbeddedEditor");
        using var tree = new AllContractActsWindow("", 1, "Договор");
        var day = new DateTime(2026, 12, 1);
        SqlServerActs.ActInfo act = new(7, "7", day, day, day, false, 1, 120m, ContractId: 1);
        var other = act with { Id = 8, Number = "8" };
        var scope = new SqlServerKsContractScope.Scope(1, "D",
            [new(1, 1, "contract", "D", "Договор", null, "", 20m, "")], [act, other])
            { Revision = "v1", LegalAgreementId = 12 };
        var first = new Selection("1", 1, 7, 12, [7]);
        var second = new Selection("2", 1, 8, 12, [8]);
        static void Set(object owner, string name, object value) =>
            owner.GetType().GetField(name, Private)!.SetValue(owner, value);
        object? Call(string name, params object[] args) =>
            typeof(ContractActsWorkspace).GetMethod(name, Private, null,
                args.Select(a => a.GetType()).ToArray(), null)!.Invoke(workspace, args);
        void Check(bool ok, string step)
        {
            if (!ok) throw new InvalidOperationException("KS-3 navigation: " + step);
            Console.WriteLine("PASS 636 " + step);
        }
        bool Empty() => host.Content is null && host.Visibility == Visibility.Collapsed &&
            editor.Visibility == Visibility.Visible;
        bool Showing(string key) => host.Content is KsGroupReportWindow { IsEmbeddedInstalled: true } current &&
            current.GroupKey == key && host.IsVisible && !editor.IsVisible;

        tree.CanNavigate = () => editor.CanNavigateWorkspace;
        tree.ReportRequested += (_, report) =>
        {
            Set(report, "_initialReadStarted", true);
            Call("ShowEditorGroupReport", report);
        };
        var content = DependencyPropertyDescriptor.FromProperty(ContentControl.ContentProperty, typeof(ContentControl));
        Action? duringAttach = null;
        void Attached(object? sender, EventArgs args)
        {
            if (host.Content is not KsGroupReportWindow || duringAttach is not { } callback) return;
            duringAttach = null;
            callback();
        }
        content.AddValueChanged(host, Attached);
        try
        {
            window.Show();
            Program.PumpUntil(() => workspace.IsVisible && workspace.IsLoaded, "KS workspace");
            Set(workspace, "_allActs", tree);
            Set(workspace, "_bound", true);
            Set(workspace, "_contractId", 1);
            Set(tree, "_scope", scope);
            Set(tree, "_groups", new KsWorkspaceProjection.Ks3Group[]
                { new("1", 1, 120m, false, [act]), new("2", 1, 120m, false, [other]) });

            var open = typeof(AllContractActsWindow).GetMethod("OpenGroupKs3", Private)!;
            Check(open.Invoke(tree, ["1", null, 1L, 7L, null]) is true && Showing("1"), "direct open");
            var original = (KsGroupReportWindow)host.Content;
            workspace.Visibility = Visibility.Collapsed;
            Check(Empty() && !original.IsEmbeddedInstalled, "suspend");
            workspace.Visibility = Visibility.Visible;
            Call("TryRestorePendingGroup");
            Check(Empty(), "wait for current snapshot");
            Set(workspace, "_pendingGroupSnapshotReady", true);
            Call("TryRestorePendingGroup");
            Check(Showing("1") && !ReferenceEquals(original, host.Content), "return to saved group");
            Call("CloseEditorGroupReport", false);
            Check(Empty(), "return to editor");

            foreach (var (reason, invalid) in new[]
            {
                ("foreign agreement", first with { LegalAgreementId = 13 }),
                ("foreign document", first with { SourceDocumentId = 2 }),
                ("missing group", first with { Key = "missing" }),
                ("foreign act", first with { MemberActId = 8 }),
                ("empty membership", first with { ActIds = [] })
            })
                Check(!tree.TryRestoreGroup(invalid) && Empty(), "reject " + reason);

            duringAttach = () => Set(tree, "_scope", scope with { LegalAgreementId = 13 });
            Check(!tree.TryRestoreGroup(first) && duringAttach is null && Empty(), "contract changed during binding");
            Set(tree, "_scope", scope);
            duringAttach = () => tree.SyncGroupSelection("2");
            Check(!tree.TryRestoreGroup(first) && duringAttach is null && Empty(), "group changed during binding");
            duringAttach = () => { workspace.Visibility = Visibility.Collapsed; workspace.Visibility = Visibility.Visible; };
            Check(!tree.TryRestoreGroup(first) && duringAttach is null && Empty(), "tab A-B-A");
            duringAttach = () => Check(tree.TryRestoreGroup(second), "nested group accepted");
            Check(!tree.TryRestoreGroup(first) && duringAttach is null && Showing("2"), "old cleanup preserved replacement");
            Call("CloseEditorGroupReport", false);

            using var revoked = new KsGroupReportWindow("", 1, "1");
            var calls = 0;
            revoked.EmbeddedSourceCurrent = () => ++calls == 1;
            Check(Call("ShowEditorGroupReport", revoked) is false && calls == 2 && Empty(),
                "source revoked across editor commit");
        }
        finally
        {
            content.RemoveValueChanged(host, Attached);
            window.Close();
        }
    }
}
