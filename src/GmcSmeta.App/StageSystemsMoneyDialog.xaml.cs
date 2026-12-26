using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class StageSystemsMoneyDialog : Window
{
    public sealed class SystemRow
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        internal string InitialText { get; init; } = "";
        public string AmountText { get; set; } = "";
    }

    private readonly ObservableCollection<SystemRow> _rows = new();
    internal IReadOnlySet<long> ChangedIds { get; private set; } = new HashSet<long>();
    public IReadOnlyDictionary<long, decimal> Amounts { get; private set; } =
        new Dictionary<long, decimal>();

    public StageSystemsMoneyDialog(string title,
        IReadOnlyList<SqlServerStages.StageSystemMoney> systems)
    {
        InitializeComponent();
        CaptionText.Text = $"СМР по системам — {title}";
        foreach (var system in systems)
        {
            var text = StageMoneyDialogInput.Display(system.Amount);
            _rows.Add(new SystemRow
            {
                Id = system.Id, Name = system.Name,
                AmountText = text, InitialText = text
            });
        }
        SystemsGrid.ItemsSource = _rows;
        Loaded += (_, _) => SystemsGrid.Focus();
        SummaryText.Text = $"Систем: {_rows.Count}. После сохранения сумма систем станет СМР этапа.";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!GridEditInteraction.TryCommitEditor(SystemsGrid))
        {
            SummaryText.Text = "Исправьте ошибки в таблице. Ничего не сохранено.";
            return;
        }
        var values = new Dictionary<long, decimal>();
        var changed = new HashSet<long>();
        foreach (var row in _rows)
        {
            if (!StageMoneyDialogInput.TryRead(row.AmountText, out var sum))
            {
                SummaryText.Text = $"Проверьте сумму в системе «{row.Name}». Ничего не сохранено.";
                return;
            }
            values[row.Id] = sum;
            if (row.AmountText != row.InitialText) changed.Add(row.Id);
        }
        if (values.Count == 0)
        {
            SummaryText.Text = "В этапе нет систем с позициями.";
            return;
        }
        ChangedIds = changed;
        Amounts = values;
        DialogResult = true;
    }
}
