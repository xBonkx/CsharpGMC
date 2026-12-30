using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;
using Microsoft.Data.SqlClient;

namespace GmcSmeta.App;

public partial class ActsEditorView
{
    private sealed record ActMoreSnapshot(ActCommandTarget Target, object Sheet, KsRowVm[] Selection);

    private ActCommandTarget? CaptureMoreCommand(object sender, bool selectionRequired = false)
    {
        if (sender is not MenuItem item) return CaptureActCommand();
        if (!item.IsEnabled || item.Tag is not ActMoreSnapshot snapshot) return null;
        bool SameSnapshot() => IsVisible && IsCurrentActCommand(snapshot.Target) &&
            ReferenceEquals(snapshot.Sheet, _sheet) &&
            (!selectionRequired || ActSelectedRows().SequenceEqual(snapshot.Selection));
        if (!SameSnapshot() || !GridEditInteraction.TryCommitEditor(ActGrid) || !SameSnapshot())
        {
            SetStatus("Данные или выделение изменились. Откройте меню заново.", true);
            return null;
        }
        return snapshot.Target;
    }

    // Use the same numeric input as the grids and the existing AddExtraLine / SqlActExtraCommand limits.
    internal static (decimal? Quantity, decimal? Price) ReadExtraDraftAmounts(string quantityText, string priceText)
    {
        var quantity = NumberText.Parse(quantityText);
        var price = NumberText.Parse(priceText);
        return (quantity is > 0.000001m ? quantity : null, price is >= 0m ? price : null);
    }

    private bool _openingExtraAdd;

    /// <summary>«Добавить позицию вне сметы…» (acts.add_extra_line): позиция вне КП +
    /// строка акта одной операцией, сумма строки видна до сохранения.</summary>
    private async void AddExtra_Click(object sender, RoutedEventArgs e)
    {
        // Capture and readback run before the actual write is pending. Keep the
        // same Add route single-flight until its dialog/readback/write finishes.
        if (_openingExtraAdd) return;
        _openingExtraAdd = true;
        try { await AddExtraCoreAsync(sender); }
        finally { _openingExtraAdd = false; }
    }

    private async Task AddExtraCoreAsync(object sender)
    {
        var target = CaptureReadCommand(sender);
        if (target is null || _sheet is not { } sheet || Window.GetWindow(this) is not { IsLoaded: true } owner) return;
        var scoped = target.ScopedNonce is not null;
        // The scoped snapshot deliberately disables the legacy writer; only the
        // published act's actual signed/lock state and scoped capability apply here.
        bool CanAddHere() => IsVisible && owner.IsLoaded && ReferenceEquals(Window.GetWindow(this), owner) &&
            ReferenceEquals(_sheet, sheet) && IsCurrentReadCommand(target) && Current is { Signed: false } && !_signed &&
            (scoped ? ScopedExtraCanSubmit && _details is { Signed: false, ContractLocked: false } : !_contractLocked);
        if (!CanAddHere()) return;
        var selectedSystem = ActSelectedRows().FirstOrDefault()?.SystemId;
        List<(long Id, string Label)> systems;
        try
        {
            systems = scoped ? sheet.Systems.Select(s=>(s.SystemId,s.Label)).ToList() : await Task.Run(() =>
            {
                using var conn = SqlServerDatabase.Open(target.ConnectionString);
                var head = SqlServerDatabase.Revision(conn);
                if (string.IsNullOrWhiteSpace(head))
                    throw new InvalidOperationException("Нет подтверждённой ревизии КС.");
                if (head != target.Revision)
                {
                    var baseline = target.WriteBaseline;
                    var actual = baseline is null ? null :
                        SqlServerDatabase.ReadCellWriteBaseline(conn, null, target.ContractId);
                    if (baseline?.MatchesDocument(actual) != true || SqlServerDatabase.Revision(conn) != head)
                        throw new InvalidOperationException("Данные этого договора изменились. Обновите КС.");
                }
                var rows = new List<(long Id, string Label)>();
                using (var read = new SqlCommand(
                    "SELECT id, name FROM dbo.systems WHERE contract_id=@id ORDER BY [order], id", conn))
                {
                    read.Parameters.AddWithValue("@id", target.ContractId);
                    using var r = read.ExecuteReader();
                    while (r.Read()) rows.Add((SqlInteger.ReadInt64(r, 0), r.GetString(1)));
                }
                if (SqlServerDatabase.Revision(conn) != head)
                    throw new InvalidOperationException("Данные изменились во время чтения систем. Обновите КС.");
                return rows;
            });
            if (!CanAddHere()) return;
        }
        catch (Exception ex)
        {
            SetStatus("Ошибка чтения систем: " + ex.Message, true);
            return;
        }
        if (systems.Count == 0)
        {
            MessageBox.Show(owner, "В договоре нет систем — сначала создайте систему.",
                "Позиция вне сметы", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        long defaultSystem = selectedSystem ?? systems[0].Id;

        var dialog = new Window
        {
            Title = "Добавить позицию вне сметы",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
        };
        var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutPreviewInset") };
        panel.Children.Add(new TextBlock
        {
            Text = "Работа или материал, которых нет в подписанной смете. Строка войдёт только в этот акт; " +
                   "смета, договор и подписанные акты не изменятся.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B)),
        });
        var systemCombo = new ComboBox
        {
            ItemsSource = systems.Select(s => new ComboPair(s.Id, s.Label)).ToList(),
            DisplayMemberPath = "Label",
            SelectedIndex = Math.Max(0, systems.FindIndex(s => s.Id == defaultSystem)),
            Margin = LayoutSpacing.Get("LayoutCompactFooterGap"),
        };
        var nameBox = new TextBox { Margin = LayoutSpacing.Get("LayoutFormLabelFieldGap") };
        var unitBox = new TextBox { Text = "шт", MaxWidth = 120, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = LayoutSpacing.Get("LayoutFormLabelFieldGap") };
        var qtyBox = new TextBox { Margin = LayoutSpacing.Get("LayoutFormLabelFieldGap") };
        var priceBox = new TextBox { Margin = LayoutSpacing.Get("LayoutFormLabelFieldGap") };
        var sumLabel = new TextBlock { Text = "0,00 ₽", FontWeight = FontWeights.Bold, Margin = LayoutSpacing.Get("LayoutCompactTopGap") };
        panel.Children.Add(new TextBlock { Text = "Система", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(systemCombo);
        panel.Children.Add(new TextBlock { Text = "Наименование", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(nameBox);
        panel.Children.Add(new TextBlock { Text = "Единица", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(unitBox);
        panel.Children.Add(new TextBlock { Text = "Фактический объём", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(qtyBox);
        panel.Children.Add(new TextBlock { Text = "Цена за единицу, ₽", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(priceBox);
        panel.Children.Add(new TextBlock { Text = "Сумма строки", Margin = LayoutSpacing.Get("LayoutFormFooterGap") });
        panel.Children.Add(sumLabel);
        void UpdateSum()
        {
            var (q, p) = ReadExtraDraftAmounts(qtyBox.Text, priceBox.Text);
            sumLabel.Text = q is not null && p is not null
                ? Money.Format(decimal.Round(q.Value * p.Value, 2)) + " ₽" : "—";
        }
        qtyBox.TextChanged += (_, _) => UpdateSum();
        priceBox.TextChanged += (_, _) => UpdateSum();
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = LayoutSpacing.Get("LayoutDialogLargeFooterGap"),
        };
        var ok = new Button
        {
            Content = "Добавить в акт",
            Style = (Style)FindResource("PythonToolbarPrimary"),
            Padding = LayoutSpacing.Get("LayoutActActionPadding"),
        };
        var cancel = new Button { Content = "Отмена", Style = (Style)FindResource("PythonToolbarButton"),
            Margin = LayoutSpacing.Get("LayoutDialogTrailingActionGap") };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        (long SystemId, string Name, string Unit, decimal Qty, decimal Price)? draft = null;
        cancel.IsCancel = true;
        ModalFormKeyboard.Configure(dialog, nameBox, cancel,
            systemCombo, nameBox, unitBox, qtyBox, priceBox, ok, cancel);
        ok.Click += (_, _) =>
        {
            var name = nameBox.Text.Trim();
            var unit = unitBox.Text.Trim();
            var (q, p) = ReadExtraDraftAmounts(qtyBox.Text, priceBox.Text);
            if (name.Length == 0)
            {
                MessageBox.Show(dialog, "Впишите наименование позиции.", "Позиция вне сметы",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (unit.Length == 0)
            {
                MessageBox.Show(dialog, "Впишите единицу измерения.", "Позиция вне сметы",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (q is null)
            {
                MessageBox.Show(dialog, "Впишите количество больше 0,000001, например 4,11.",
                    "Позиция вне сметы", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (p is null)
            {
                MessageBox.Show(dialog, "Впишите цену числом, например 4 530,50.",
                    "Позиция вне сметы", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (systemCombo.SelectedItem is not ComboPair system || !systems.Any(s => s.Id == system.Id)) return;
            draft = (system.Id, name, unit, q.Value, p.Value);
            dialog.DialogResult = true;
        };
        if (dialog.ShowDialog() != true || draft is not { } value) return;
        try
        {
            if (!CanAddHere() || !systems.Any(s => s.Id == value.SystemId))
                throw new InvalidOperationException("Снимок акта изменился. Повторите команду.");
            if(scoped)
            {
                var clear=ShowExtraCreationDraft(sheet,value.Name,value.Unit,value.Qty,value.Price,copy:false);
                try
                {
                    var basis=await ReadScopedExtraAsync(target,sheet,value.SystemId);
                    if (!GridEditInteraction.TryCommitEditor(ActGrid) || !CanAddHere()) return;
                    await SubmitScopedExtraAsync(SqlActExtraCommand.Add(target.ScopedNonce!,basis,value.Name,value.Unit,
                        value.Qty,value.Price,Guid.NewGuid(),_scopedSession),value.Name);
                }
                finally { clear?.Invoke(); }
                return;
            }
        }
        catch (Exception ex) { SetStatus(ex.Message, true); return; }

        long createdId;
        try
        {
            createdId = await RunActWriteAsync(() => SqlServerActs.AddExtraLine(
                target.ConnectionString, target.ActId, value.SystemId, value.Name,
                value.Unit, value.Qty, value.Price, target.Revision, target.ContractId, target.WriteBaseline));
        }
        catch (Exception ex)
        {
            if (_connectionString != target.ConnectionString || _contractId != target.ContractId || _actId != target.ActId) return;
            _revision = "";
            SetStatus("Результат добавления не подтверждён: " + ex.Message + ". Перечитайте КС перед повтором.", true);
            await ReloadActAfterSave();
            return;
        }
        if (_connectionString != target.ConnectionString || _contractId != target.ContractId || _actId != target.ActId) return;
        _revision = "";
        SetStatus("Позиция вне сметы добавлена в акт: " + value.Name);
        await ReloadActAfterSave();
        if (_actId == target.ActId && _contractId == target.ContractId && _connectionString == target.ConnectionString &&
            _rows?.FirstOrDefault(r => r.PositionId == createdId && r.OutOfKp && r.InAct) is { } row)
        {
            GridSelectionScope.SelectRows(ActGrid, new[] { row });
            ActGrid.ScrollIntoView(row);
        }
    }

}
