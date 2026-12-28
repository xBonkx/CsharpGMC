using System.Windows;
using System.Windows.Controls;

namespace GmcSmeta.App;

/// <summary>Choose a destination by its actual system ID, never by text or row number.</summary>
public sealed class SectionPickerDialog : Window
{
    private sealed record Choice(long Id, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly ComboBox _sections;

    internal bool CreateRequested { get; private set; }
    public long? SelectedSectionId => (_sections.SelectedItem as Choice)?.Id;

    public SectionPickerDialog(IEnumerable<(long Id, string Label)> sections,
        string title = "Перенести позицию в раздел",
        string instruction = "Куда перенести позицию вместе с комплектующими?",
        string action = "Перенести", string fieldName = "Раздел назначения",
        string? createAction = null, long? selectedId = null)
    {
        Title = title;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        Background = System.Windows.Media.Brushes.White;
        DynamicFormLayout.Apply(this);
        var root = new StackPanel();
        root.Children.Add(DynamicFormLayout.Secondary(instruction, "LayoutDialogIntroGap"));
        _sections = new ComboBox {
            ItemsSource = sections.Select(x => new Choice(x.Id, x.Label)).ToArray(), SelectedIndex = -1, TabIndex = 0 };
        DynamicFormLayout.Field(_sections);
        System.Windows.Automation.AutomationProperties.SetName(_sections, fieldName);
        _sections.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("SelectedItem.Label") { Source = _sections, Converter = new NonBlankToolTipConverter() });
        Button? create = null;
        if (createAction is null) root.Children.Add(_sections);
        else
        {
            var line = new DockPanel();
            create = new Button { Content = createAction, TabIndex = 1 };
            create.SetResourceReference(MarginProperty, "LayoutDialogActionGap");
            create.Click += (_, _) => { CreateRequested = true; DialogResult = true; };
            DockPanel.SetDock(create, Dock.Right);
            line.Children.Add(create);
            line.Children.Add(_sections);
            root.Children.Add(line);
        }
        var bar = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true, TabIndex = 2 };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        var ok = new Button { Content = action, IsEnabled = false, TabIndex = 1 };
        _sections.SelectionChanged += (_, _) => ok.IsEnabled = SelectedSectionId is not null;
        ok.Click += (_, _) =>
        {
            if (SelectedSectionId is not null) DialogResult = true;
        };
        bar.Children.Add(cancel);
        bar.Children.Add(ok);
        DynamicFormLayout.StyleActions(ok, cancel);
        Content = DynamicFormLayout.WithFooter(root, bar);
        if (create is not null)
        {
            ok.TabIndex = 2;
            cancel.TabIndex = 3;
            if (selectedId is long id)
                _sections.SelectedItem = _sections.Items.Cast<Choice>().FirstOrDefault(item => item.Id == id);
            _sections.IsEnabled = _sections.Items.Count != 0;
        }
        Loaded += (_, _) => { if (_sections.IsEnabled) _sections.Focus(); else create?.Focus(); };
    }
}
