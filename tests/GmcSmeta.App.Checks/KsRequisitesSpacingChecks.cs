using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using Microsoft.Data.SqlClient;

/// <summary>
/// SPACE-13 acceptance: the top/bottom spacing of the KS requisites field
/// groups must come from the shared form metrics, not from random local
/// values. The compiled window is measured offline at its default and minimum
/// width (no SQL connection is opened). Consecutive fields, headings and group
/// separators are checked against their declared margins, the three-column
/// signer rows against LayoutFormColumnGap, the footer against
/// LayoutFormFooterGap, and every field against MinHeight instead of Height.
/// </summary>
internal static class KsRequisitesSpacingChecks
{
    private const double DefaultWidth = 780;
    private const double NarrowWidth = 650;
    private const double Height = 700;
    private const double Tolerance = 0.6;
    private static readonly HashSet<double> AllowedGroupGaps = [4, 7, 9, 10];

    internal static void Run(string? outputDirectory = null, bool writeEvidence = true)
    {
        CheckOwnedRequisitesControls();
        var output = Path.GetFullPath(outputDirectory ?? Path.Combine("outputs", "space13"));
        if (writeEvidence) Directory.CreateDirectory(output);
        var report = new List<string> { "scope\twidth\tleft\tright\tgap\texpected" };

        foreach (var (width, scope) in new[] { (DefaultWidth, "wide"), (NarrowWidth, "narrow") })
        {
            var window = CreateWindow();
            var content = (FrameworkElement)window.Content;
            var fields = Named<StackPanel>(window, "RequisitesFields");
            var body = Named<Border>(window, "RequisitesBody");
            var footer = Named<Grid>(window, "RequisitesFooter");
            var customerRow = Named<Grid>(window, "CustomerSignerRow");
            var secondRow = Named<Grid>(window, "SecondSignerRow");
            window.Content = null;
            var host = new Border { Background = Brushes.White, Child = content };
            try
            {
                Layout(host, width);
                CheckVertical(fields, width, scope, report);
                CheckColumns(customerRow, "customer", width, scope, report);
                CheckColumns(secondRow, "second", width, scope, report);
                CheckFooter(content, body, footer, width, scope, report);
                CheckFieldHeights(fields, scope);
                if (writeEvidence)
                    Render(host, Path.Combine(output, $"space13-requisites-{(int)width}.png"),
                        dpiVariants: width == DefaultWidth);
            }
            finally
            {
                host.Child = null;
            }
        }

        if (writeEvidence)
            File.WriteAllLines(Path.Combine(output, "space13-spacing.txt"), report);

        Console.WriteLine("PASS SPACE-13 field group spacing: label->field 4 DIP, field->next 9 DIP, " +
            "heading 7 DIP, separator 10 DIP, signer columns 8 DIP, footer 10 DIP; " +
            "multiline fields use MinHeight, not a fixed Height, at 780 and 650 DIP.");
        if (writeEvidence) Console.WriteLine("SPACE-13 evidence: " + output);
    }

    // Actual WPF controls, without showing the dialog or connecting to SQL.
    private static void CheckOwnedRequisitesControls()
    {
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 10, 0, 7);
        var window = new KsRequisitesWindow("", 3, Guid.NewGuid().ToString("N"), new(1, 2, cursor), () => cursor);
        try
        {
            var values = new SqlServerKsRequisites.Values(1, "Объект", "", "", "", "", "Иванов", "", "", "", "", "", "", "Часть");
            var siteBasis = new SqlKsSitePartCommand.Basis(epoch, 3, 1, 2, "main", null, null, null, "0000000000000001", "Часть");
            var signerBasis = new SqlKsCustomerSignerCommand.Basis(epoch, 3, 1, 2, null, null, "0000000000000001", "Иванов");
            var publish = typeof(KsRequisitesWindow).GetMethod("PublishOwned",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("Нет публикации снимка реквизитов.");
            var field = Named<TextBox>(window, "SitePartBox");
            var signer = Named<TextBox>(window, "CustNameBox");
            var position = Named<TextBox>(window, "CustPostBox");
            var company = Named<TextBox>(window, "CustOrgBox");
            var reason = SqlKsCustomerSignerCommand.ReadOnlyReason.None;
            var save = Named<Button>(window, "SaveButton");
            publish.Invoke(window, [values, cursor, null, null, reason]);
            Require(field.IsReadOnly && signer.IsReadOnly && save.Visibility == Visibility.Collapsed, "Unadmitted requisites became writable.");
            publish.Invoke(window, [values, cursor, siteBasis, null, reason]);
            Require(!field.IsReadOnly && signer.IsReadOnly && save.Visibility == Visibility.Visible && !save.IsEnabled, "An unchanged or shared field is writable.");
            field.Text = "Цех";
            Require(save.IsEnabled, "Changing the admitted site part did not enable Save.");
            field.Text = "Часть";
            Require(!save.IsEnabled, "Restoring the original value left Save enabled.");
            publish.Invoke(window, [values, cursor, null, signerBasis, reason]);
            Require(field.IsReadOnly && !signer.IsReadOnly && position.IsReadOnly && !save.IsEnabled,
                "The signer admission did not stay independent of the site part and other requisites.");
            signer.Text = "";
            Require(save.IsEnabled, "Clearing the admitted signer did not enable Save.");
            publish.Invoke(window, [values, cursor, siteBasis, signerBasis, reason]);
            signer.Text = "Петров";
            Require(field.IsReadOnly && !signer.IsReadOnly && save.IsEnabled, "A signer edit did not lock the competing field.");
            field.Text = "Цех"; // Programmatic assignment still cannot make both eligible to save.
            Require(!save.IsEnabled, "Two changed fields were offered as one write.");
            signer.Text = "Иванов";
            Require(!field.IsReadOnly && signer.IsReadOnly && save.IsEnabled, "A site-part edit did not lock the competing field.");
            publish.Invoke(window, [values, cursor, siteBasis, signerBasis with
            { Position = new("", 255), Organization = new("", 2000) }, reason]);
            Require(!position.IsReadOnly && !company.IsReadOnly && !save.IsEnabled, "Printed fields were not independently enabled.");
            position.Text = "Директор";
            Require(company.IsReadOnly && signer.IsReadOnly && field.IsReadOnly && save.IsEnabled,
                "A printed position could not be saved separately.");
            position.Text = "";
            company.Text = "ООО Пример";
            Require(position.IsReadOnly && !company.IsReadOnly && save.IsEnabled && company.MaxLength == 2000,
                "The organization did not use its proved native width.");

            // This is the actual Save preparation without dispatching SQL.
            var padded = signerBasis with { Organization = new(" ООО ", 255) };
            publish.Invoke(window, [values with {CustomerOrganization=" ООО "}, cursor, siteBasis, padded, reason]);
            const System.Reflection.BindingFlags access = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var owned = typeof(KsRequisitesWindow).GetField("_owned",access)!.GetValue(window);
            var prepare = typeof(KsRequisitesWindow).GetMethod("PrepareOwnedEdit",access)!;
            object? Prepare() => prepare.Invoke(window,[owned,false]);
            Require(!save.IsEnabled && Prepare() is null, "Untouched native padding became a signer change.");
            signer.Text = "Иванов ";
            Require(save.IsEnabled && company.IsReadOnly && company.Text==" ООО ", "An exact one-field signer edit was disabled.");
            var prepared = Prepare() ?? throw new InvalidOperationException("The enabled signer edit produced no command.");
            var command = (SqlKsCustomerSignerCommand)prepared.GetType().GetProperty("Adapter")!.GetValue(prepared)!;
            var edit = command.Intent.Changes.Single();
            Require(edit.Target.Field=="cust_name" && (string?)edit.Expected.Value=="Иванов" &&
                (string?)edit.Desired.Value=="Иванов ", "The KS editor changed the native text before dispatch.");
            var receipt = new SqlWriteExecutionResult(SqlWriteExecutionState.ConfirmedApplied,
                new SqlWriteReceipt(command.Intent,[new(edit.Target,edit.Expected,edit.Desired)]));
            // Model a terminal SQL witness, not merely a receipt, for the offline own-inverse check.
            var after = padded with { CustomerName="Иванов ", LegalVersion="0000000000000002" };
            typeof(SqlKsCustomerSignerCommand).GetField("witnessed",access)!.SetValue(command,after);
            var session = command.Intent.ClientSessionId;
            Require(command.MatchesReadback(session,receipt,after) &&
                !command.MatchesReadback(session,receipt,after with { CustomerName="Иванов" }),
                "Signer readback accepted a different native string.");
            var inverse = command.CreateInverse(session,receipt,Guid.NewGuid()).Intent.Changes.Single();
            Require(inverse.Target==edit.Target && inverse.Expected.Equals(edit.Desired) && inverse.Desired.Equals(edit.Expected),
                "Own signer Undo did not restore the exact before image.");
            signer.Text="Иванов";
            Require(!save.IsEnabled && Prepare() is null, "Restoring the original signer left a pending change.");
        }
        finally { window.Close(); }
    }

    private static KsRequisitesWindow CreateWindow()
    {
        var connection = new SqlConnectionStringBuilder
        {
            DataSource = ".",
            InitialCatalog = "GmcSmetaPilot_E2E_Space13",
            IntegratedSecurity = true,
            TrustServerCertificate = true,
        }.ConnectionString;
        return new KsRequisitesWindow(connection, 1);
    }

    private static void CheckVertical(StackPanel fields, double width, string scope, List<string> report)
    {
        var children = fields.Children.OfType<FrameworkElement>()
            .Where(child => child.Visibility == Visibility.Visible).ToArray();
        Require(children.Length >= 20,
            $"{scope}: the requisites form was not fully realized ({children.Length} children).");
        for (var i = 0; i + 1 < children.Length; i++)
        {
            var previous = children[i];
            var next = children[i + 1];
            var expected = previous.Margin.Bottom + next.Margin.Top;
            var gap = Bounds(next, fields).Top - Bounds(previous, fields).Bottom;
            Require(AllowedGroupGaps.Contains(Math.Round(expected, 1)),
                $"{scope}: {Describe(previous)} -> {Describe(next)} uses an unexpected {expected:0.#}-DIP group gap.");
            Require(Math.Abs(gap - expected) <= Tolerance,
                $"{scope}: {Describe(previous)} -> {Describe(next)} gap is {gap:0.#} DIP, expected {expected:0.#} DIP.");
            report.Add($"{scope}\t{width:0}\t{Describe(previous)}\t{Describe(next)}\t{gap:0.##}\t{expected:0.##}");
        }
    }

    private static void CheckColumns(Grid row, string name, double width, string scope, List<string> report)
    {
        var columns = row.Children.OfType<StackPanel>().OrderBy(column => Grid.GetColumn(column)).ToArray();
        Require(columns.Length == 3, $"{scope}: the {name} signer row has {columns.Length} columns instead of 3.");
        var columnGap = (Thickness)row.FindResource("LayoutFormColumnGap");
        for (var i = 0; i + 1 < columns.Length; i++)
        {
            var gap = Bounds(columns[i + 1], row).Left - Bounds(columns[i], row).Right;
            Require(Math.Abs(gap - columnGap.Right) <= Tolerance,
                $"{scope}: {name} column {i}->{i + 1} gap is {gap:0.#} DIP, expected {columnGap.Right:0.#} DIP.");
            report.Add($"{scope}\t{width:0}\t{name}Col{i}\t{name}Col{i + 1}\t{gap:0.##}\t{columnGap.Right:0.##}");
        }
        foreach (var column in columns)
        {
            var label = column.Children.OfType<TextBlock>().First();
            var field = column.Children.OfType<TextBox>().First();
            var expected = field.Margin.Top;
            var gap = Bounds(field, column).Top - Bounds(label, column).Bottom;
            Require(expected == 4,
                $"{scope}: {name} {label.Text} label->field uses a {expected:0.#}-DIP margin instead of LayoutFormLabelFieldGap 4 DIP.");
            Require(Math.Abs(gap - expected) <= Tolerance,
                $"{scope}: {name} {label.Text} label->field gap is {gap:0.#} DIP, expected {expected:0.#} DIP.");
            report.Add($"{scope}\t{width:0}\t{name}:{label.Text}\t{field.Name}\t{gap:0.##}\t{expected:0.##}");
        }
    }

    private static void CheckFooter(FrameworkElement content, Border body, Grid footer,
        double width, string scope, List<string> report)
    {
        var expected = (Thickness)footer.FindResource("LayoutFormFooterGap");
        var gap = Bounds(footer, content).Top - Bounds(body, content).Bottom;
        Require(Math.Abs(gap - expected.Top) <= Tolerance,
            $"{scope}: footer top gap is {gap:0.#} DIP, expected LayoutFormFooterGap {expected.Top:0.#} DIP.");
        report.Add($"{scope}\t{width:0}\tRequisitesBody\tRequisitesFooter\t{gap:0.##}\t{expected.Top:0.##}");
        var legacyUndo = footer.Children.OfType<Button>().Single(button => button.Name == "UndoSitePartButton");
        Require(legacyUndo.Visibility == Visibility.Collapsed, $"{scope}: S-01 Undo appeared in the legacy form.");
        var buttons = footer.Children.OfType<Button>().Where(button => button.Visibility == Visibility.Visible)
            .OrderBy(button => Grid.GetColumn(button)).ToArray();
        Require(buttons.Length == 2, $"{scope}: the footer has {buttons.Length} action buttons instead of 2.");
        var actionGap = (Thickness)footer.FindResource("LayoutDialogActionGap");
        var buttonGap = Bounds(buttons[1], footer).Left - Bounds(buttons[0], footer).Right;
        Require(Math.Abs(buttonGap - actionGap.Right) <= Tolerance,
            $"{scope}: footer action gap is {buttonGap:0.#} DIP, expected LayoutDialogActionGap {actionGap.Right:0.#} DIP.");
        report.Add($"{scope}\t{width:0}\tCloseButton\tSaveButton\t{buttonGap:0.##}\t{actionGap.Right:0.##}");
    }

    private static void CheckFieldHeights(StackPanel fields, string scope)
    {
        var boxes = Descendants<TextBox>(fields).ToArray();
        Require(boxes.Length >= 12, $"{scope}: expected all requisites fields, got {boxes.Length}.");
        foreach (var box in boxes)
        {
            Require(double.IsNaN(box.Height),
                $"{scope}: {box.Name} uses a fixed Height {box.Height:0.#} instead of MinHeight.");
            Require(box.MinHeight > 0, $"{scope}: {box.Name} has no MinHeight.");
        }
        TextBox Find(string name) =>
            boxes.FirstOrDefault(box => box.Name == name)
            ?? throw new InvalidOperationException(name + " was not found.");
        foreach (var name in new[] { "CustomerFullBox", "SiteFullBox" })
        {
            var box = Find(name);
            Require(box.MinHeight == 54,
                $"{scope}: {name} MinHeight {box.MinHeight:0.#} differs from the reviewed 54 DIP.");
        }
        foreach (var name in new[] { "SitePartBox", "CustOrgBox", "CustPostBox", "CustNameBox", "SecondRoleBox",
            "SecondOrgBox", "SecondPostBox", "SecondNameBox", "WorkTitleBox", "WorksStartBox" })
        {
            var box = Find(name);
            Require(box.MinHeight == 32,
                $"{scope}: {name} MinHeight {box.MinHeight:0.#} differs from LayoutFieldMinHeight 32 DIP.");
        }
    }

    private static void Layout(Border host, double width)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            host.Measure(new Size(width, Height));
            host.Arrange(new Rect(0, 0, width, Height));
            host.UpdateLayout();
        }
    }

    private static Rect Bounds(FrameworkElement element, FrameworkElement ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(element.RenderSize));

    private static string Describe(FrameworkElement element)
    {
        if (!string.IsNullOrEmpty(element.Name)) return element.Name;
        if (element is TextBlock text)
            return (text.FontWeight.ToOpenTypeWeight() >= FontWeights.Bold.ToOpenTypeWeight() ? "Heading:" : "Label:") + Short(text.Text);
        if (element is TextBox) return "TextBox";
        if (element is Separator) return "Separator";
        if (element is Grid) return "Grid";
        return element.GetType().Name;
    }

    private static string Short(string value) =>
        value.Length <= 24 ? value : value[..21] + "…";

    private static T Named<T>(FrameworkElement root, string name) where T : FrameworkElement =>
        root.FindName(name) as T ?? throw new InvalidOperationException(name + " was not found.");

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Render(FrameworkElement root, string path, bool dpiVariants)
    {
        var dpiValues = dpiVariants ? new[] { 96, 120, 144 } : new[] { 96 };
        foreach (var dpi in dpiValues)
        {
            var bitmap = new RenderTargetBitmap(
                Math.Max(1, (int)Math.Ceiling(root.ActualWidth * dpi / 96d)),
                Math.Max(1, (int)Math.Ceiling(root.ActualHeight * dpi / 96d)),
                dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var target = dpi == 96 ? path : Path.Combine(
                Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + $"-{dpi}.png");
            using var stream = File.Create(target);
            encoder.Save(stream);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
