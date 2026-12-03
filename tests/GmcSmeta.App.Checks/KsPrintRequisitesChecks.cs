using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

internal static class KsPrintRequisitesChecks
{
    internal static void Run()
    {
        Require(Environment.GetEnvironmentVariable("GMC_RATE_TEST_ISOLATED_DESKTOP") == "1", "Isolated desktop required");
        var cs = Environment.GetEnvironmentVariable("GMC_KS_PRINT_CONNECTION") ?? throw new Exception("Owned fixture required");
        var nonce = Environment.GetEnvironmentVariable("GMC_KS_PRINT_NONCE") ?? "";
        var doc = long.Parse(Environment.GetEnvironmentVariable("GMC_KS_PRINT_DOCUMENT")!);
        var actId = long.Parse(Environment.GetEnvironmentVariable("GMC_KS_PRINT_ACT")!);
        var b = new SqlConnectionStringBuilder(cs);
        Require(nonce.Length == 32 && b.InitialCatalog == "GmcSmetaPilot_E2E_" + nonce[..12] &&
            SqlSchemaCompatibility.IsWritablePilot(b.InitialCatalog, b.DataSource), "Owned Pilot catalog required");
        using (var c = SqlServerDatabase.Open(cs))
        using (var guard = new SqlCommand("SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@token AND database_name=DB_NAME() AND server_name=@@SERVERNAME", c))
        {
            guard.Parameters.AddWithValue("@token", nonce);
            Require(Convert.ToInt32(guard.ExecuteScalar()) == 1, "Nonce/server/catalog guard");
        }

        Environment.SetEnvironmentVariable("GMC_SMETA_SQL_CONNECTION", cs);
        var main = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            main.InitializeWorkspaceNavigation();
            var init = main.InitializeWorkspaceAsync(offerRetry: false);
            Program.PumpUntil(() => init.IsCompleted, "initialize owned workspace");
            Require(init.GetAwaiter().GetResult(), "Workspace initialization");
            main.Show();
            var host = (ContentControl)main.FindName("PageHost");
            var scope = SqlServerKsContractScope.Read(cs, doc);
            var revision = scope.Revision ?? throw new Exception("Missing fixture revision");
            var single = SqlServerKsPrintData.ReadForAct(cs, doc, actId, revision);
            var all = SqlServerKsPrintData.ReadAll(cs, doc, revision);
            CheckPublication(host, cs, checked((int)doc), actId, revision);
            Require(!Choose("Выгрузить всё равно", () => KsExportRequisitesDialog.Confirm(host, cs, all, () => false)),
                "Continue accepted a stale editor context");

            var key = KsWorkspaceProjection.GroupKey(scope.Acts.Single(a => a.Id == actId));
            using var group = new KsGroupReportWindow(cs, doc, key, revision);
            host.Content = group;
            var pdf = (MenuItem)group.FindName("PdfButton");
            Program.PumpUntil(() => group.IsLoaded && pdf.IsEnabled, "load actual KS-3 group report");
            Choose("Заполнить", () => pdf.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));

            var card = host.Content as AgreementCardView ?? throw new Exception("Fill did not navigate to the agreement card");
            var selector = (ComboBox)card.FindName("LegalSelector");
            var company = (ComboBox)card.FindName("LegalCompanySelector");
            var save = (Button)card.FindName("SaveButton");
            var status = (TextBlock)card.FindName("StatusText");
            Program.PumpUntil(() => save.IsEnabled || status.Text.StartsWith("Не удалось загрузить:"), "load linked legal card");
            Require(save.IsEnabled && company.Items.Count == 2, status.Text);
            Require(selector.Items.Count == 2 && selector.SelectedValue is long selected &&
                selected == KsLegalRequisites.ForSummary(single).SourceId,
                "Fill opened a different legal card");
            company.SelectedIndex = 1;
            var saved = false;
            card.Saved += () => saved = true;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Program.PumpUntil(() => saved || status.Text.StartsWith("Сохранение не подтверждено:"), "save legal card");
            Require(saved, status.Text);

            var fresh = SqlServerKsContractScope.Read(cs, doc);
            var completed = SqlServerKsPrintData.Read(cs, doc, key, expectedRevision: fresh.Revision);
            Require(KsExportRequisitesAudit.Missing(single).Count > 0 &&
                KsExportRequisitesAudit.Missing(completed).Count == 0 &&
                KsExportRequisitesDialog.Confirm(host, cs, new[] { completed }, () => true),
                "Retry did not use the refreshed, complete prerequisites");
            Console.WriteLine("PASS WPF: cancel preserved file, batch XLSX published, stale context, group Fill, exact card, save, fresh snapshot");
        }
        finally { main.Close(); }
    }

    private static void CheckPublication(ContentControl host, string cs, int doc, long actId, string revision)
    {
        var editor = new ActsEditorView();
        host.Content = editor;
        Program.PumpUntil(() => editor.IsLoaded && editor.IsVisible, "attach live act editor");
        Require(editor.TryStartOverviewActLoad(cs, doc, "Приёмка КС", actId, out var load), "Start the live act editor");
        Program.PumpUntil(() => load.IsCompleted, "load live act editor");
        load.GetAwaiter().GetResult();
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var target = typeof(ActsEditorView).GetMethod("CaptureActCommand", privateInstance)!.Invoke(editor, null)
            ?? throw new Exception("Live act editor did not capture an export target. " +
                ((MainWindow)Window.GetWindow(editor)).StatusText.Text);
        var export = typeof(ActsEditorView).GetMethod("ExportActFileAsync", privateInstance)!;
        var prefix = Path.Combine(Path.GetTempPath(), "gmc-ks-print-" + Guid.NewGuid().ToString("N"));
        var pdf = prefix + ".pdf";
        var xlsx = prefix + ".xlsx";
        void Export<T>(string caption, string path, Func<CancellationToken, T> read,
            Func<T, Stream, CancellationToken, (long, long)> render)
        {
            var task = (Task)export.MakeGenericMethod(typeof(T)).Invoke(editor,
                new object[] { target, path, "приёмка КС", read, render, true })!;
            Choose(caption, () => Program.PumpUntil(() => task.IsCompleted, "finish live export with " + caption));
            task.GetAwaiter().GetResult();
        }

        try
        {
            File.WriteAllText(pdf, "previous file");
            Export("Отмена", pdf, token => SqlServerKsPrintData.ReadForAct(cs, doc, actId, revision, token),
                (package, stream, _) => { stream.Write(KsPdfForms.Create(package)); return (0L, 0L); });
            Require(File.ReadAllText(pdf) == "previous file", "Cancel changed the existing PDF");
            Export("Выгрузить всё равно", xlsx, token => SqlServerKsPrintData.ReadAll(cs, doc, revision, token),
                (packages, stream, _) => { using var book = KsCustomerForms.CreateAll(packages); book.SaveAs(stream); return (0L, 0L); });
            using var reopened = new ClosedXML.Excel.XLWorkbook(xlsx);
            Require(reopened.Worksheets.Count == 2, "Continue did not publish the expected XLSX");
        }
        finally
        {
            File.Delete(pdf);
            File.Delete(xlsx);
        }
    }

    private static bool Choose(string caption, Func<bool> show)
    {
        var result = false;
        Choose(caption, () => { result = show(); });
        return result;
    }

    private static void Choose(string caption, Action show)
    {
        var clicked = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<KsExportRequisitesDialog>().SingleOrDefault(w => w.IsVisible);
            if (dialog is null) return;
            timer.Stop();
            var button = FindButton(dialog, caption);
            if (button is null) { dialog.Close(); return; }
            clicked = true;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        timer.Start();
        try { show(); }
        finally { timer.Stop(); }
        Require(clicked, "KS export dialog did not offer " + caption);
    }

    private static Button? FindButton(DependencyObject root, string caption)
    {
        if (root is Button button && Equals(button.Content, caption)) return button;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindButton(VisualTreeHelper.GetChild(root, i), caption) is { } child) return child;
        return null;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
