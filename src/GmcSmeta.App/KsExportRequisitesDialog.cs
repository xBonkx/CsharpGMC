using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Warning before publication, not a financial or SQL mutation guard.</summary>
internal sealed class KsExportRequisitesDialog : Window
{
    private enum Choice { Cancel, Fill, Export }
    private Choice _choice;

    private KsExportRequisitesDialog(string message,bool allowFill)
    {
        Title = "Не заполнены реквизиты";
        Width = 530;
        MinWidth = 350;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Brushes.White;
        SetResourceReference(FontFamilyProperty, "UiFontFamily");
        SetResourceReference(FontSizeProperty, "UiBodySize");
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        var root = new DockPanel();
        var footer = new Border { Background = Brushes.WhiteSmoke, BorderBrush = Brushes.Gainsboro,
            BorderThickness = new Thickness(0, 1, 0, 0) };
        footer.SetResourceReference(Border.PaddingProperty, "LayoutPromptFooterPadding");
        DockPanel.SetDock(footer, Dock.Bottom);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        Button Add(string caption, Choice choice, string style)
        {
            var button = new Button { Content = caption };
            button.SetResourceReference(StyleProperty, style);
            button.SetResourceReference(MarginProperty, "LayoutDialogTrailingActionGap");
            button.Click += (_, _) => { _choice = choice; DialogResult = true; };
            actions.Children.Add(button);
            return button;
        }
        var cancel = Add("Отмена", Choice.Cancel, "PythonToolbarButton");
        cancel.IsCancel = true;
        Add("Выгрузить всё равно", Choice.Export, "PythonToolbarButton");
        var primary = allowFill ? Add("Заполнить", Choice.Fill, "PrimaryButton") : cancel;
        primary.IsDefault = true;
        footer.Child = actions;
        root.Children.Add(footer);

        var body = new StackPanel();
        body.SetResourceReference(MarginProperty, "LayoutFormDialogMargin");
        var heading = new TextBlock { Text = "Не все реквизиты заполнены", FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(TextBlock.FontSizeProperty, "UiH2Size");
        body.Children.Add(heading);
        var details = new TextBlock { Text = "В КС останутся незаполненные поля:\n\n" + message,
            TextWrapping = TextWrapping.Wrap };
        details.SetResourceReference(MarginProperty, "LayoutDialogMessageGap");
        body.Children.Add(details);
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 380 });
        Content = root;
        DynamicFormLayout.Apply(this);
        Loaded += (_, _) => primary.Focus();
    }

    internal static bool Confirm(FrameworkElement origin, string connection,
        IReadOnlyList<SqlServerKsPrintData.Package> packages, Func<bool> isCurrent,bool allowFill=true)
    {
        var incomplete = packages.Select(p => (Package: p, Missing: KsExportRequisitesAudit.Missing(p)))
            .Where(item => item.Missing.Count > 0).ToArray();
        if (incomplete.Length == 0) return true;
        var message = string.Join("\n", incomplete.SelectMany(x => x.Missing).Distinct().Select(s => "• " + s));
        var owner = Window.GetWindow(origin);
        var dialog = new KsExportRequisitesDialog(message,allowFill);
        if (owner is not null) dialog.Owner = owner;
        dialog.ShowDialog();
        if (!isCurrent()) return false;
        if (allowFill && dialog._choice == Choice.Fill)
        {
            var package = incomplete[0].Package;
            if (owner is not MainWindow main || !main.TryOpenKsExportRequisites(connection, package))
                MessageBox.Show(owner, "Карточка реквизитов недоступна для редактирования.", "Реквизиты",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return false; // Never publish the old snapshot after opening the editor.
        }
        return dialog._choice == Choice.Export;
    }
}
