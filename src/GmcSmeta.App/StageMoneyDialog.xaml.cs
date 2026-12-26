using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class StageMoneyDialog : Window
{
    private readonly SqlServerStages.StageMoneyInfo _stage;
    private bool _initializing = true;

    // A stage promoted from percent/position mode to a fixed sum must still
    // freeze its calculated SMR. A fixed or disabled field is not new input.
    internal bool WriteSmr { get; private set; }
    internal bool WriteTransport { get; private set; }
    private readonly string _initialSmr, _initialTransport;

    public decimal Smr { get; private set; }
    public decimal Transport { get; private set; }
    public decimal? ContractTarget { get; private set; }

    public StageMoneyDialog(SqlServerStages.StageMoneyInfo stage)
    {
        _stage = stage;
        InitializeComponent();
        StageTitle.Text = stage.Name;
        MaterialsText.Text = $"Материалы этапа: {stage.Materials:N2} ₽";
        SmrBox.Text = _initialSmr = StageMoneyDialogInput.Display(stage.Smr);
        TransportBox.Text = _initialTransport = StageMoneyDialogInput.Display(stage.Transport);
        TargetBox.Text = stage.ContractTarget is decimal target ? StageMoneyDialogInput.Display(target) : "";
        _initializing = false;
        RefreshEditState();
        Loaded += (_, _) =>
        {
            var initial = new[] { SmrBox, TransportBox, TargetBox }.FirstOrDefault(box => box.IsEnabled);
            if (initial is not null) { initial.Focus(); initial.SelectAll(); }
            else CancelButton.Focus();
        };
    }

    private void TargetChanged(object sender, TextChangedEventArgs e)
    {
        if (!_initializing) RefreshEditState();
    }

    private void RefreshEditState()
    {
        var permitted = _stage.CanEdit;
        var independent = _stage.Independent || !string.IsNullOrWhiteSpace(TargetBox.Text);
        SmrBox.IsEnabled = permitted && independent && _stage.Mode != "systems";
        TransportBox.IsEnabled = permitted && independent;
        TargetBox.IsEnabled = permitted;
        SaveButton.IsEnabled = permitted;
        NoteText.Text = !permitted
            ? "Этап подписан, заблокирован или является вычисляемым остатком. Денежные значения можно только просматривать."
            : _stage.Mode == "systems"
                ? "СМР рассчитывается по системам. Используйте меню этапа → «СМР по системам…»."
                : independent
                    ? "Сумма по договору фиксирует подписанный этап. После сохранения его объёмы и денежные условия защищены."
                    : "До подписания этапа СМР и транспорт берутся пропорционально из полного КП. Укажите сумму по договору, чтобы задать свои суммы.";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_stage.CanEdit) return;
        if (!StageMoneyDialogInput.TryRead(SmrBox.Text, out var smr) ||
            !StageMoneyDialogInput.TryRead(TransportBox.Text, out var transport))
        {
            MessageBox.Show(this, "Укажите корректные неотрицательные суммы СМР и транспорта.",
                "Проверка сумм", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        decimal? target = null;
        if (!string.IsNullOrWhiteSpace(TargetBox.Text))
        {
            if (!StageMoneyDialogInput.TryRead(TargetBox.Text, out var parsed))
            {
                MessageBox.Show(this, "Сумма договора указана неверно.",
                    "Проверка сумм", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            target = parsed;
        }
        WriteSmr = SmrBox.IsEnabled && ((_stage.Mode is "percent" or "pos") || SmrBox.Text != _initialSmr);
        WriteTransport = TransportBox.IsEnabled && TransportBox.Text != _initialTransport;
        Smr = smr;
        Transport = transport;
        ContractTarget = target;
        DialogResult = true;
    }
}

internal static class StageMoneyDialogInput
{
    internal static string Display(decimal value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    // Both stage dialogs edit money, not quantities: round directly to kopecks.
    internal static bool TryRead(string text, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (NumberText.Parse(text) is not decimal value || value < 0m) return false;
        amount = Money.Round2(value);
        return true;
    }
}
