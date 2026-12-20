using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.Core;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App;

public partial class AllContractActsWindow
{
    private static bool TryInitialAmount(string text, out decimal amount)
    {
        var normalized = text.Trim().Replace(" ", "").Replace("\u00a0", "").Replace("\u202f", "").Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out amount);
    }

    private async void EditInitialCosts(Func<bool>? cardCurrent = null)
    {
        if (cardCurrent?.Invoke() == false || !CanUseTree || _scope is not { LegalAgreementId: not null } scope ||
            !HasGroupWriteSnapshot(scope) || _groups.FirstOrDefault() is not { } first) return;
        var owner = Window.GetWindow(this);
        if (scope.Opening is not null || scope.Acts.Any(a => a.Signed))
        {
            var reason = scope.Opening is not null
                ? "У договора уже есть импортированный остаток с НДС. Ручную корректировку без НДС нельзя смешивать с ним."
                : "Корректировка затронет подписанные КС. Сначала согласуйте изменение подписанных документов.";
            MessageBox.Show(owner, reason, "Начальные стоимости КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        KsGroupReport baseline;
        KsGroupReport current;
        try
        {
            baseline = KsGroupReport.Calculate(scope with { InitialCosts = null }, first.Key);
            current = KsGroupReport.Calculate(scope, first.Key);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, ex.Message, "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var start = new TextBox { Text = Money.Format(current.SinceStartNet), Margin = LayoutSpacing.Get("LayoutDialogFieldGap") };
        var year = new TextBox { Text = Money.Format(current.YearNet), Margin = LayoutSpacing.Get("LayoutDialogFieldGap") };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutDialogFieldGap") };
        var panel = new StackPanel { Margin = LayoutSpacing.Get("LayoutComfortableDialogInset") };
        panel.Children.Add(new TextBlock
        {
            Text = $"Первая КС-3 № {first.Key} от {current.Date:dd.MM.yyyy}",
            FontWeight = FontWeights.SemiBold, Margin = LayoutSpacing.Get("LayoutCompactSectionGap")
        });
        panel.Children.Add(new TextBlock
        {
            Text = "Введите требуемые итоговые суммы первой КС-3 без НДС. Разница будет сохранена как начальное выполнение по всему договору. Сумма за отчётный период и КС-2 не изменятся.",
            TextWrapping = TextWrapping.Wrap, Margin = LayoutSpacing.Get("LayoutDialogIntroGap")
        });
        panel.Children.Add(new TextBlock { Text = $"С начала работ (расчёт без корректировки: {Money.Format(baseline.SinceStartNet)} ₽)", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(start);
        panel.Children.Add(new TextBlock { Text = $"С начала {current.Date.Year} года (расчёт без корректировки: {Money.Format(baseline.YearNet)} ₽)", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(year);
        panel.Children.Add(info);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var reset = new Button { Content = "Сбросить", Margin = LayoutSpacing.Get("LayoutDialogActionGap") };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = LayoutSpacing.Get("LayoutDialogActionGap") };
        var save = new Button { Content = "Сохранить", IsDefault = false };
        save.SetResourceReference(StyleProperty, "PythonToolbarPrimary");
        buttons.Children.Add(reset);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "Скорректировать начальные стоимости", Width = 520, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner, Content = panel
        };
        decimal targetStart = 0m, targetYear = 0m;
        bool ValidateInput()
        {
            try
            {
                if (!TryInitialAmount(start.Text, out targetStart) || !TryInitialAmount(year.Text, out targetYear))
                    throw new InvalidOperationException("Введите денежные суммы.");
                var correction = Ks3InitialCosts.FromTargets(scope, first.Key, targetStart, targetYear);
                info.Text = $"Начальное выполнение: +{Money.Format(correction.StartNet)} ₽; из него за {correction.Year} год: +{Money.Format(correction.YearNet)} ₽.";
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
        start.TextChanged += (_, _) => ValidateInput();
        year.TextChanged += (_, _) => ValidateInput();
        reset.Click += (_, _) =>
        {
            start.Text = Money.Format(baseline.SinceStartNet);
            year.Text = Money.Format(baseline.YearNet);
            ValidateInput();
        };
        save.Click += (_, _) => { if (ValidateInput()) dialog.DialogResult = true; };
        ModalFormKeyboard.Configure(dialog, start, cancel, start, year, reset, cancel, save);
        dialog.Loaded += (_, _) => { if (start.IsKeyboardFocused) start.SelectAll(); };
        ValidateInput();
        if (dialog.ShowDialog() != true || !CanUseTree || !ReferenceEquals(scope, _scope)) return;
        // Capture plain values on the dispatcher. Do not access any WPF
        // control or dialog property from Task.Run.
        var firstKey = first.Key;
        var startValue = targetStart;
        var yearValue = targetYear;
        if (!TryBeginGroupMutation(cardCurrent)) return;
        OverviewStatus.Text = "Сохраняю начальные стоимости КС-3…";
        try
        {
            await RunGroupWriteAsync(scope,()=>SqlServerKsInitialCosts.Save(
                _connectionString,_contractId,firstKey,startValue,yearValue,scope.Revision!),
                basis=>SqlKsGroupCommand.CorrectInitialOwnedSchema32(_scopedNonce!,basis,firstKey,
                    startValue,yearValue,Guid.NewGuid(),_groupSession));
            RememberGroupMutationResult(scope, firstKey, first.Acts.Select(a => a.Id).ToArray());
        }
        catch (Exception ex)
        {
            if (!_closed) MessageBox.Show(owner, "Сохранение не подтверждено. Будет выполнена сверка без повтора.\n" + ex.Message,
                "КС-3", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (_mutating) await FinishGroupMutationAsync();
        }
    }
}
