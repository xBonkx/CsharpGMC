using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private async void EditDeductions(KsWorkspaceProjection.Ks3Group group, Func<bool>? cardCurrent = null)
    {
        if (!CanUseTree || _scope is not { LegalAgreementId: not null } scope ||
            !HasGroupWriteSnapshot(scope) || group.Acts.Any(a => a.Signed) ||
            !_groups.Any(g => ReferenceEquals(g, group))) return;

        var report = KsGroupReport.Calculate(scope, group.Key);
        var existing = report.Deductions ?? new Ks3Deductions(0m, 0m);
        var owner = Window.GetWindow(this);
        var body = new StackPanel();
        body.Children.Add(WorkspaceWindowUi.Heading($"КС-3 № {group.Key}"));
        var gross = DynamicFormLayout.Secondary($"Всего с НДС: {Money.Format(report.PeriodGross)} ₽",
            "LayoutDialogIntroGap");
        body.Children.Add(gross);
        TextBox AmountField(string caption, decimal amount)
        {
            body.Children.Add(DynamicFormLayout.Secondary(caption, "LayoutCompactCaptionGap"));
            var box = new TextBox { Text = amount == 0m ? "" : Money.Format(amount),
                HorizontalContentAlignment = HorizontalAlignment.Right };
            DynamicFormLayout.Field(box);
            box.SetResourceReference(FrameworkElement.MarginProperty, "LayoutFormFieldMargin");
            System.Windows.Automation.AutomationProperties.SetName(box, caption);
            body.Children.Add(box);
            return box;
        }
        var advance = AmountField("Удержание аванса, ₽", existing.Advance);
        var warranty = AmountField("Гарантийное удержание, ₽", existing.Warranty);
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap };
        info.SetResourceReference(FrameworkElement.MarginProperty, "LayoutReferenceFormFieldGap");
        info.SetResourceReference(FrameworkElement.StyleProperty, "UiSecondaryText");
        body.Children.Add(info);
        var hint = DynamicFormLayout.Secondary("Пустое поле или ноль скрывает соответствующую строку. Суммы КС-2 и НДС не изменяются.");
        hint.TextWrapping = TextWrapping.Wrap;
        body.Children.Add(hint);
        if (report.Deductions is null && group.Acts.All(a => scope.Documents.Any(d => d.Id == a.ContractId &&
            d.Form.Trim().Equals("r4", StringComparison.OrdinalIgnoreCase))))
        {
            var legacyHint = DynamicFormLayout.Secondary("Для формы Р4 сохранение заменит прежние шаблонные проценты на введённые суммы.");
            legacyHint.TextWrapping = TextWrapping.Wrap;
            body.Children.Add(legacyHint);
        }
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        cancel.SetResourceReference(FrameworkElement.MarginProperty, "LayoutDialogActionGap");
        var save = new Button { Content = "Сохранить" };
        DynamicFormLayout.StyleActions(save, cancel);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        var dialog = new Window
        {
            Title = "Удержания КС-3", Width = 430, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = owner,
            ShowInTaskbar = false, Content = DynamicFormLayout.WithFooter(body, buttons)
        };
        DynamicFormLayout.Apply(dialog);

        Ks3Deductions value = existing;
        bool Parse(string text, out decimal amount)
        {
            if (string.IsNullOrWhiteSpace(text)) { amount = 0m; return true; }
            return TryInitialAmount(text, out amount);
        }
        bool Validate()
        {
            try
            {
                if (!Parse(advance.Text, out var a) || !Parse(warranty.Text, out var w))
                    throw new InvalidOperationException("Введите денежные суммы.");
                value = new Ks3Deductions(a, w);
                value.Validate();
                info.Text = $"Итого к оплате, в т.ч. НДС: {Money.Format(value.Payable(report.PeriodGross))} ₽";
                save.IsEnabled = true;
                return true;
            }
            catch (Exception ex)
            {
                info.Text = ex.Message;
                save.IsEnabled = false;
                return false;
            }
        }
        advance.TextChanged += (_, _) => Validate();
        warranty.TextChanged += (_, _) => Validate();
        save.Click += (_, _) => { if (Validate()) dialog.DialogResult = true; };
        dialog.Loaded += (_, _) => { advance.Focus(); advance.SelectAll(); };
        Validate();
        if (dialog.ShowDialog() != true || !CanUseTree || !ReferenceEquals(scope, _scope) ||
            !_groups.Any(g => ReferenceEquals(g, group))) return;
        var ids = group.Acts.Select(a => a.Id).ToArray();
        var key = group.Key;
        var connection = _connectionString;
        var document = _contractId;
        if (!TryBeginGroupMutation(cardCurrent)) return;
        OverviewStatus.Text = "Сохраняю удержания КС-3…";
        try
        {
            await RunGroupWriteAsync(scope,()=>SqlServerKsExplicitGroups.SaveDeductions(
                connection,document,key,ids,value,scope.Revision!,scope),
                basis=>SqlKsGroupCommand.CreateOwnedSchema32(_scopedNonce!,basis,
                    SqlServerKsExplicitGroups.GroupOperation.Deductions,key,ids,Guid.NewGuid(),_groupSession,deductions:value));
            RememberGroupMutationResult(scope, key, ids);
        }
        catch (Exception ex)
        {
            if (!_closed) MessageBox.Show(owner,
                "Сохранение не подтверждено. Будет выполнена сверка без повтора.\n" + ex.Message,
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (_mutating) await FinishGroupMutationAsync();
        }
    }
}
