using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Threading;
using ClosedXML.Excel;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Win32;

namespace GmcSmeta.App;

internal static class SummaryRoundTripUi
{
    internal sealed record Target(string ConnectionString, int ContractId, string Revision);
    internal sealed record ImportRequest(SummaryRoundTrip.ReadResult File, SummaryRoundTripPlan.Preview Preview);

    internal static bool PilotWritable(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        return SqlSchemaCompatibility.IsWritablePilot(builder.InitialCatalog, builder.DataSource);
    }

    internal static void OpenMenu(Button button, bool canImport, Action export, Action? import, Action report)
    {
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        void Add(string text, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        // Python cost_summary_view.py uses the download icon on the parent,
        // with plain text menu actions. Keep the existing C# report separately.
        Add(import is null ? "Выгрузить расчётную сводную (без обратной загрузки)…" : "Выгрузить сводную…", export);
        if (import is not null) Add("Загрузить изменения…", import, canImport);
        menu.Items.Add(new Separator());
        Add("Выгрузить текущий вид (отчёт)…", report);
        button.ContextMenu = menu;
        menu.IsOpen = true;
    }

    internal static string PlanOwnerTitle(string kind) => kind switch {"dop"=>"ДС","main"=>"приложения",_=>"КП"};

    internal static void AddPriceExchange(ContextMenu menu, Action export, Action import, bool transport = false, bool plan = false, bool mixed=false,string documentKind="kp",int? changeLimit=null,bool combinedTransport=false)
    {
        var planScope=documentKind is "dop" or "main"? $"полных систем {PlanOwnerTitle(documentKind)} без комплектующих. Факт по счёту сохраняется.":
            "без факта и комплектующих.";
        var group = new MenuItem { Header = mixed ? $"Цены клиенту + план закупки {PlanOwnerTitle(documentKind)}"+(combinedTransport?" + транспорт":"")+" (обмен S-01)" : plan ? $"План закупки материалов {PlanOwnerTitle(documentKind)} (обмен S-01)" : transport ? "Транспорт КП (обмен S-01)" : "Цены обычных материалов КП (обмен S-01)",
            ToolTip = mixed ? $"Одна книга, {(combinedTransport?3:2)} листа, одна запись и отмена. Исходные связи, цены и факт по счёту проверяются до записи." : plan ? $"Можно изменить до {changeLimit??SqlSummaryPriceExchange.MaxRows} плановых цен обычных позиций {planScope} Пустая ячейка удаляет плановую цену; 0 сохраняет нулевую цену." : transport ? "Закуп и сумма клиенту вместе. Пустая ячейка закупа удаляет стоимость, пустая сумма клиенту — 0. Смена закупа очищает прежний расчёт." : "Только числовая цена клиенту. Строки с комплектующими или формулой цены не входят в обмен." };
        var download = new MenuItem { Header = mixed ? (combinedTransport?"Выгрузить цены, план и транспорт для правки…":"Выгрузить цены клиенту и план для правки…") : plan ? "Выгрузить плановые цены для правки…" : transport ? "Выгрузить суммы транспорта для правки…" : "Выгрузить цены клиенту для правки…" };
        var upload = new MenuItem { Header = mixed ? (combinedTransport?"Загрузить цены, план и транспорт…":"Загрузить оба вида цен…") : plan ? "Загрузить изменения плановых цен…" : transport ? "Загрузить суммы транспорта…" : "Загрузить изменения цен…" };
        download.Click += (_, _) => export();
        upload.Click += (_, _) => import();
        group.Items.Add(download); group.Items.Add(upload); menu.Items.Insert(1,group);
    }

    internal static Task<bool> ExportAsync(Window? owner, Target target, CancellationToken token,
        Func<bool> isCurrent) =>
        ContractDocumentSave.XlsxAsync(owner, $"Сводная для правки — {target.ContractId}", () =>
        {
            var snapshot = SqlServerSummaryExcel.Capture(target.ConnectionString, target.ContractId, target.Revision, token);
            return SummaryRoundTripExport.Create(new(snapshot.Document.Identity, snapshot.Document.Title,
                snapshot.Summary, snapshot.Document.TransportCost, snapshot.Document.TransportAmount), token);
        }, token, isCurrent);

    internal static async Task<ImportRequest?> ReadPreviewAsync(Window? owner, Target target,
        CancellationToken token, Func<bool> isCurrent)
    {
        if (token.IsCancellationRequested || !isCurrent()) return null;
        var picker = new OpenFileDialog { Title = "Загрузить изменения сводной",
            Filter = "Excel (*.xlsx)|*.xlsx", CheckFileExists = true, Multiselect = false };
        IsolatedFileDialogPolicy.Apply(picker);
        if ((owner is null ? picker.ShowDialog() : picker.ShowDialog(owner)) != true ||
            token.IsCancellationRequested || !isCurrent()) return null;
        var path = picker.FileName;
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var book = new XLWorkbook(path);
            var file = SummaryRoundTripWorkbook.Read(book);
            token.ThrowIfCancellationRequested();
            var preview = SqlServerSummaryExcel.Preview(target.ConnectionString, target.ContractId,
                target.Revision, file, token);
            return new ImportRequest(file, preview);
        }, token);
    }

    private sealed record DisplayChange(string Position, string Field, string Old, string Current, string New, string Status);
    private static string Value(object? value) => value switch
    {
        null => "—",
        decimal n => n.ToString("0.###############", CultureInfo.CurrentCulture),
        _ => value.ToString() ?? ""
    };
    private static string Field(string field) => field switch
    {
        "name" => "Наименование", "unit" => "Ед.", "qty" => "Количество", "supplier" => "Поставщик",
        "purchase_price" => "Материалы: план закупа", "price" => "Материалы: клиенту",
        "work_cost" => "СМР: закуп", "work_sell" => "СМР: клиенту",
        "transport_note" => "Транспорт: примечание расчёта", "transport_cost" => "Транспорт: закуп", "transport_amount" => "Транспорт: клиенту",
        _ => field
    };
    private static string Status(SummaryRoundTripPlan.Status status) => status switch
    {
        SummaryRoundTripPlan.Status.Apply => "Будет загружено",
        SummaryRoundTripPlan.Status.AlreadyApplied => "Уже применено",
        SummaryRoundTripPlan.Status.MissingOrMoved => "Строка удалена или перемещена",
        SummaryRoundTripPlan.Status.IdentityChanged => "Изменены реквизиты строки",
        SummaryRoundTripPlan.Status.Linked => "Есть связанные акты или этапы",
        SummaryRoundTripPlan.Status.HasChildren => "Есть комплектующие",
        SummaryRoundTripPlan.Status.WorkType => "Изменение типа работ запрещено",
        SummaryRoundTripPlan.Status.StageMoney => "Сумма из этапов",
        SummaryRoundTripPlan.Status.StaleValue => "Значение изменено на сервере",
        SummaryRoundTripPlan.Status.QuantityChanged => "Не совпадает количество",
        _ => "Не будет загружено"
    };

    internal static bool Confirm(Window? owner, SummaryRoundTripPlan.Preview preview, string? detail = null)
    {
        var window = new Window
        {
            Title = "Предпросмотр изменений сводной", Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Width = 1040, Height = 580, MinWidth = 720, MinHeight = 360, ShowInTaskbar = false
        };
        var layout = new Grid { Margin = LayoutSpacing.Get("LayoutSummaryRoundTripMargin") };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var caption = new TextBlock { Text =
            $"Документ №{preview.Identity.ContractId}. Изменений: {preview.Changes.Count}; " +
            $"будет загружено: {preview.ApplicableCount}; остальные строки не изменятся." + (detail is null ? "" : "\n" + detail),
            TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutSummaryRoundTripCaptionGap") };
        layout.Children.Add(caption);
        var grid = new DataGrid { IsReadOnly = true, AutoGenerateColumns = false, CanUserAddRows = false,
            CanUserDeleteRows = false, EnableRowVirtualization = true, EnableColumnVirtualization = true,
            ItemsSource = preview.Changes.Select(c => new DisplayChange(
                $"{c.Edit.PositionId?.ToString() ?? "—"} · {c.Title}", Field(c.Edit.Field),
                Value(c.Edit.Old), Value(c.Current), Value(c.Edit.New), Status(c.Status))).ToArray() };
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        TableColumnMenu.SetKey(grid, "summary_round_trip");
        void Column(string header, string property, double width, bool star = false) =>
            grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(property),
                Width = new DataGridLength(width, star ? DataGridLengthUnitType.Star : DataGridLengthUnitType.Pixel) });
        Column("Позиция", nameof(DisplayChange.Position), 2, true);
        Column("Поле", nameof(DisplayChange.Field), 160);
        Column("В файле было", nameof(DisplayChange.Old), 115);
        Column("На сервере", nameof(DisplayChange.Current), 115);
        Column("Будет", nameof(DisplayChange.New), 115);
        Column("Статус", nameof(DisplayChange.Status), 190);
        Grid.SetRow(grid, 1);
        layout.Children.Add(grid);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = LayoutSpacing.Get("LayoutFormFooterGap") };
        var accept = new Button { Content = "Загрузить изменения", IsEnabled = preview.ApplicableCount > 0,
            IsDefault = false, MinWidth = 160, Padding = LayoutSpacing.Get("LayoutSummaryRoundTripButtonPadding"), Margin = LayoutSpacing.Get("LayoutSummaryRoundTripButtonGap") };
        var cancel = new Button { Content = "Отмена", IsCancel = true, IsDefault = true,
            MinWidth = 90, Padding = LayoutSpacing.Get("LayoutSummaryRoundTripButtonPadding") };
        accept.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        Grid.SetRow(buttons, 2);
        layout.Children.Add(buttons);
        window.Content = layout;
        window.Loaded += (_, _) => cancel.Focus();
        return window.ShowDialog() == true && preview.ApplicableCount > 0;
    }
}

// The document Undo manager is bound to the active main-window SQL connection.
// Never record a snapshot from another isolated pilot with the same contract ID.
public partial class MainWindow
{
    // The compatibility window has no owned adapter. Reject retained legacy
    // routes as soon as the shell binds an owned protocol, even on the same CS.
    // Standalone read-only legacy hosts still use server-side admission.
    internal static bool LegacySummaryRoundTripCurrent(string connectionString) =>
        Application.Current?.MainWindow is not MainWindow main ||
        (!main._startupClosed && main.ScopedShellNonce is null &&
         string.Equals(main._sqlConnectionString, connectionString, StringComparison.Ordinal));

    internal static UndoManager? GetSummaryRoundTripUndo(string connectionString) =>
        Application.Current?.MainWindow is MainWindow main &&
        !main._startupClosed && main.SqlWritesEnabled &&
        string.Equals(main._sqlConnectionString, connectionString, StringComparison.Ordinal) ? Undo : null;
}
