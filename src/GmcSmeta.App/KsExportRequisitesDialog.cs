using System.Data;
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

    private KsExportRequisitesDialog(string message, string? fillLabel)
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
        var primary = fillLabel is not null ? Add(fillLabel, Choice.Fill, "PrimaryButton") : cancel;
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

    internal static async Task<Func<bool>?> PrepareOwnedFillAsync(FrameworkElement origin, string connection,
        string nonce, long documentId, long agreementId, IReadOnlyList<SqlServerKsPrintData.Package> packages,
        Func<SqlWriteFeedCursor?> currentFloor, CancellationToken token,
        Action<SqlWriteFeedCursor>? afterEditor = null)
    {
        var owner = Window.GetWindow(origin);
        if (owner is not { IsLoaded: true, IsVisible: true } || currentFloor() is not { } floor ||
            KsExportRequisitesAudit.OwnedSignerFillObject(packages, documentId, agreementId, floor) is not long objectId)
            return null;

        var shown = packages[0];
        try
        {
            var (values, cursor, editable, signerEditable, signerStatus) = await SqlServerKsRequisites.ReadOwnedEditableSnapshotAsync(
                connection, nonce, documentId, objectId, agreementId, shown.ReadCursor!, token);
            bool Current() => !token.IsCancellationRequested && ReferenceEquals(Window.GetWindow(origin), owner) &&
                owner.IsLoaded && owner.IsVisible && cursor.IsCompletedContinuationOf(currentFloor());
            if (!Current() || !cursor.IsCompletedContinuationOf(shown.ReadCursor) ||
                !KsExportRequisitesAudit.CanFillOwnedSigner(signerEditable, shown.Requisites, values)) return null;

            return () =>
            {
                if (!Current()) return false;
                var print = new AllContractActsWindow.OwnedPrintRequisitesTarget(objectId, agreementId, cursor);
                var dialog = new KsRequisitesWindow(connection, documentId, nonce, print, currentFloor);
                if (!Current())
                {
                    dialog.Close();
                    return false;
                }
                dialog.Owner = owner;
                dialog.PublishPreparedOwned(values, cursor, editable, signerEditable, signerStatus);
                if (!Current())
                {
                    dialog.Close();
                    return false;
                }
                dialog.ShowDialog();
                if (dialog.ExportRefreshFloor is { } latest)
                    afterEditor?.Invoke(latest);
                return true;
            };
        }
        catch (Exception ex) when (ex is SqlWriteDependencyException or DBConcurrencyException)
        {
            // Optional editing is not a new export requirement.
            return null;
        }
    }

    internal static bool Confirm(FrameworkElement origin, string connection,
        IReadOnlyList<SqlServerKsPrintData.Package> packages, Func<bool> isCurrent, bool allowFill = true,
        Func<bool>? openOwnedFill = null)
    {
        var incomplete = packages.Select(p => (Package: p, Missing: KsExportRequisitesAudit.Missing(p)))
            .Where(item => item.Missing.Count > 0).ToArray();
        if (incomplete.Length == 0) return true;
        var message = string.Join("\n", incomplete.SelectMany(x => x.Missing).Distinct().Select(s => "• " + s));
        var owner = Window.GetWindow(origin);
        var dialog = new KsExportRequisitesDialog(message, openOwnedFill is not null
            ? "Заполнить данные подписанта…" : allowFill ? "Заполнить" : null);
        if (owner is not null) dialog.Owner = owner;
        dialog.ShowDialog();
        if (!isCurrent()) return false;
        if (dialog._choice == Choice.Fill)
        {
            if (openOwnedFill is not null)
            {
                if (!openOwnedFill())
                    MessageBox.Show(owner, "Данные КС изменились. Откройте экспорт заново.", "Реквизиты",
                        MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (allowFill && (owner is not MainWindow main || !main.TryOpenKsExportRequisites(connection, incomplete[0].Package)))
                MessageBox.Show(owner, "Карточка реквизитов недоступна для редактирования.", "Реквизиты",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            return false; // Never publish the old snapshot after opening the editor.
        }
        return dialog._choice == Choice.Export;
    }
}
