using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// The actual create-document dialog, with only detached synthetic inputs.
// The returned Result is checked, never routed to a SQL writer.
internal static class ContractDialogLegalDefaultsChecks
{
    private static void Need(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException("LEGAL_DEFAULTS: " + why);
    }

    private static void Check(string kind)
    {
        var baseline = new AgreementPresentation.Requisites("LEGACY", "01.01.2026", 1);
        CompanyInfo[] companies = [new(1, "Legacy company", 18m), new(2, "Selected company", 22m)];
        var print = new SqlServerKsRequisites.Values(13, "Synthetic", "", "", "", "", "", "", "", "", "", "", "", "");
        SqlServerAgreements.Values[] cards = [
            new(31, 13, "LEGAL-1", "02.02.2026", 1, "", "", "", "", "", "", print),
            new(32, 13, "LEGAL-2", "03.03.2026", 2, "", "", "", "", "", "", print)];
        var dialog = new ContractDialog("Synthetic", Array.Empty<(long Id, string Title, string Kind)>(),
            companies, [new ObjectTag("", "Synthetic")], kind: "main", defaultCompany: 1,
            agreement: baseline) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        bool explicitCards = kind != "legacy-empty";
        dialog.ConfigureAgreements(explicitCards ? cards : []);
        var defaults = (Button)dialog.FindName("AgreementDefaultsButton");
        var number = (TextBox)dialog.FindName("NumberBox");
        var date = (TextBox)dialog.FindName("DateBox");
        var company = (ComboBox)dialog.FindName("CompanyCombo");
        var picker = (ComboBox)dialog.FindName("LegalAgreementCombo");
        var kinds = (ComboBox)dialog.FindName("KindCombo");
        var ok = (Button)dialog.FindName("OkButton");
        Exception? failure = null;
        bool exercised = false;
        dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try
            {
                Need(defaults.Visibility == (explicitCards ? Visibility.Collapsed : Visibility.Visible), "wrong initial defaults action");
                Need(picker.SelectedIndex == -1, "implicit legal selection");
                number.Text = "draft";
                date.Text = "04.04.2026";
                company.SelectedIndex = 2;
                if (kind == "explicit-unselected")
                {
                    defaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Need(number.Text == "draft" && date.Text == "04.04.2026" && dialog.SelectedCompanyId == 2 &&
                        picker.SelectedIndex == -1, "hidden legacy action fabricated or replaced the unselected legal choice");
                    exercised = true;
                    dialog.Close();
                    return;
                }
                if (explicitCards)
                {
                    picker.SelectedValue = 32L;
                    Need(number.IsReadOnly && date.IsReadOnly && !company.IsEnabled &&
                        number.Text == "LEGAL-2" && date.Text == "03.03.2026" && dialog.SelectedCompanyId == 2,
                        "explicit selected legal requisites not applied");
                    defaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Need(number.Text == "LEGAL-2" && date.Text == "03.03.2026" && dialog.SelectedCompanyId == 2 &&
                        Equals(picker.SelectedValue, 32L), "stale legacy action replaced selected legal card");
                    kinds.SelectedIndex = 0; // КП
                    kinds.SelectedIndex = 1; // Приложение
                    Need(defaults.Visibility == Visibility.Collapsed && Equals(picker.SelectedValue, 32L),
                        "type switch re-enabled object-wide defaults");
                    defaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Need(number.Text == "LEGAL-2" && date.Text == "03.03.2026" && dialog.SelectedCompanyId == 2,
                        "selected legal card lost after type switch");
                }
                else
                {
                    defaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Need(number.Text == baseline.Number && date.Text == baseline.Date &&
                        dialog.SelectedCompanyId == baseline.CompanyId, "legacy defaults no longer function");
                }
                ((TextBox)dialog.FindName("NameBox")).Text = "Synthetic annex";
                ((TextBox)dialog.FindName("LegalAnnexNumberBox")).Text = explicitCards ? "A-2" : "";
                exercised = true;
                ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { failure = ex; dialog.Close(); }
        }));
        var accepted = dialog.ShowDialog();
        if (failure is not null) throw failure;
        Need(exercised, "modal controls not exercised");
        if (kind == "explicit-unselected")
        {
            Need(accepted != true && dialog.Result is null, "unselected legal choice produced a result");
            return;
        }
        Need(accepted == true && dialog.Result is { Kind: "main" } result, "actual OK rejected synthetic document");
        var value = dialog.Result!;
        if (explicitCards)
            Need(value.AgreementId == 32 && value.Number == "LEGAL-2" && value.Date == "03.03.2026" &&
                value.CompanyId == 2 && value.VatRate == 22m && value.AnnexNumber == "A-2",
                "actual result mixed object-wide and explicit legal requisites");
        else
            Need(value.AgreementId is null && value.Number == baseline.Number && value.Date == baseline.Date &&
                value.CompanyId == baseline.CompanyId && value.VatRate == 18m, "legacy actual result changed");
    }

    internal static void Run()
    {
        foreach (var kind in new[] {"legacy-empty","explicit-selected","explicit-unselected"})
        {
            Check(kind);
            Console.WriteLine("PASS CONTRACT LEGAL DEFAULTS " + kind);
        }
        Console.WriteLine("CONTRACT_LEGAL_DEFAULTS_RESULT 3/3 actual modal, explicit/legacy results and no implicit selection; no SQL");
    }
}
