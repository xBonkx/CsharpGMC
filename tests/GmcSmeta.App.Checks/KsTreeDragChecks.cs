using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

internal static class KsTreeDragChecks
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    internal static void Run()
    {
        KsTreeOpeningChecks.Run();
        var date = new DateTime(2026, 12, 4);
        var acts = Enumerable.Range(1, 25).Select(i => new SqlServerActs.ActInfo(
            i, i.ToString(), date.AddDays(-i), date.AddDays(-30), date.AddDays(-i),
            i == 25, 1, 100m, 1)).ToArray();
        var scope = new SqlServerKsContractScope.Scope(1, "Тест",
            new[] { new SqlServerKsContractScope.Document(1, 7, "main", "Тест", "Приложение", null, "", 0, "") }, acts)
            { Revision = "synthetic-drag", LegalAgreementId = 7 };
        using var view = new AllContractActsWindow("", 1, "Синтетика")
            { CanReadOverview = () => false, CanNavigate = () => true };
        Set(view, "_scope", scope);
        Set(view, "_acts", acts);
        var groups = KsWorkspaceProjection.Build(acts);
        Set(view, "_groups", groups);
        Set(view, "_treeRows", AllContractActsWindow.TreeRows.Prepare(groups, default));
        Call(view, "PublishTreeRows", Type.Missing);
        var tree = (TreeView)view.FindName("ActsTree");
        var host = new Window { Content = view, Width = 350, Height = 460,
            ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
        try
        {
            host.Show();
            Layout(view);
            var parent = (TreeViewItem)tree.ItemContainerGenerator.ContainerFromIndex(0);
            var child = (TreeViewItem)parent.ItemContainerGenerator.ContainerFromIndex(0);
            if (!ReferenceEquals(AllContractActsWindow.GroupDragTarget(child), parent) ||
                !ReferenceEquals(AllContractActsWindow.GroupDragTarget(parent), parent))
                throw new Exception("A hovered act must snap to its receiving KS-3 header.");
            var layer = AdornerLayer.GetAdornerLayer(tree) ?? throw new Exception("Embedded KS tree has no adorner layer.");
            var header = (FrameworkElement)parent.Template.FindName("HeaderBorder", parent);
            var marker = new EstimateInsertionAdorner(tree);
            layer.Add(marker);
            marker.ShowHeader(header);
            Layout(view);
            foreach (var dpi in new[] { 96, 144, 192 })
            {
                var baseline = Render(view, dpi);
                using (var feedback = KsTreeDragFeedback.Start(tree, child) ?? throw new Exception("No moving act preview."))
                {
                    if (feedback.IsHitTestVisible) throw new Exception("Drag preview intercepts the drop target.");
                    feedback.Move(new Point(90, 150));
                    Layout(view);
                    var preview = Render(view, dpi);
                    if (baseline.SequenceEqual(preview)) throw new Exception("Moving act preview was not rendered.");
                    feedback.Hide();
                    Layout(view);
                    if (!baseline.SequenceEqual(Render(view, dpi))) throw new Exception("Drag preview remains after leaving the tree.");
                }
                if (layer.GetAdorners(tree)?.Length != 1) throw new Exception("Drag preview leaked after cancellation.");
            }
            using (var feedback = KsTreeDragFeedback.Start(tree, child)!)
            {
                var scroll = (ScrollViewer)feedback.GetType().GetField("_scroll", Private)!.GetValue(feedback)!;
                var before = scroll.VerticalOffset;
                feedback.Move(new Point(90, tree.ActualHeight - 1));
                Layout(view);
                if (scroll.VerticalOffset <= before) throw new Exception("No scrolling at the bottom edge of a long KS tree.");
            }
            // Validate the actual captured payload: older target date is confirmable,
            // same group / signed target / stale scope / another tree are rejected.
            var payload = Call(view, "CaptureTreeDrag", 1L) ?? throw new Exception("Cannot capture draft act.");
            if (!(bool)Call(view, "CanDropTreePayload", payload, "2")! ||
                (bool)Call(view, "CanDropTreePayload", payload, "1")! ||
                (bool)Call(view, "CanDropTreePayload", payload, "25")!)
                throw new Exception("Draft/same/signed target guard failed.");
            if ((DateTime?)Call(view, "RequiredTransferDate", "2", new long[] { 1 }) != acts[0].Date)
                throw new Exception("Earlier receiving KS-3 date requires the latest act date.");
            Set(view, "_scope", scope with { Revision = "new" });
            if ((bool)Call(view, "CanDropTreePayload", payload, "2")!) throw new Exception("Stale drag payload accepted.");
            Set(view, "_scope", scope);
            using var other = new AllContractActsWindow("", 1, "Другое дерево")
                { CanReadOverview = () => false, CanNavigate = () => true };
            if ((bool)Call(other, "CanDropTreePayload", payload, "2")!) throw new Exception("Foreign tree payload accepted.");
            layer.Remove(marker);
            Ks3GroupTransferMenuChecks.Run(view, tree, scope);
            Console.WriteLine("KS tree drag: embedded layer, snapped target, moving preview/cancel at 96/144/192 DPI, date/signed/stale/foreign guards PASS (no SQL).");
        }
        finally { host.Close(); }
    }

    private static void Layout(FrameworkElement view)
    {
        view.Measure(new Size(330, 420));
        view.Arrange(new Rect(0, 0, 330, 420));
        view.UpdateLayout();
    }

    private static byte[] Render(FrameworkElement view, int dpi)
    {
        var bitmap = new RenderTargetBitmap(330 * dpi / 96, 420 * dpi / 96, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        if (!Enumerable.Range(0, pixels.Length / 4).Any(i =>
            pixels[i * 4] == 255 && pixels[i * 4 + 1] == 144 && pixels[i * 4 + 2] == 30))
            throw new Exception("Shared estimate blue insertion line is missing at DPI " + dpi);
        return pixels;
    }

    private static void Set(object target, string name, object value) => target.GetType().GetField(name, Private)!.SetValue(target, value);
    private static object? Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, Private)!.Invoke(target, args);
}
