using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) yield return found;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var nested in Visuals<T>(VisualTreeHelper.GetChild(root, i)))
                yield return nested;
    }

    private static void AssertVisibleDistinctLabels(ComboBox picker, string first, string second)
    {
        Need(picker.IsLoaded && picker.IsVisible && picker.Items.Count == 2 && picker.SelectedIndex == -1 &&
            first != second, "two unselected explicit legal cards required");
        picker.IsDropDownOpen = true;
        try
        {
            Program.PumpUntil(() => picker.ItemContainerGenerator.ContainerFromIndex(0) is ComboBoxItem a &&
                picker.ItemContainerGenerator.ContainerFromIndex(1) is ComboBoxItem b &&
                Visuals<TextBlock>(a).Any(t => t.Text == first) && Visuals<TextBlock>(b).Any(t => t.Text == second),
                "actual visible legal dropdown labels");
            Need(picker.SelectedIndex == -1, "opening legal dropdown inferred a card");
        }
        finally { picker.IsDropDownOpen = false; }
    }

    private static void Check(string kind)
    {
        var baseline = new AgreementPresentation.Requisites("LEGACY", "01.01.2026", 1);
        CompanyInfo[] companies = [new(1, "Legacy company", 18m), new(2, "Selected company", 22m)];
        var print = new SqlServerKsRequisites.Values(13, "Synthetic", "", "", "", "", "", "", "", "", "", "", "", "");
        SqlServerAgreements.Values[] cards = [
            new(31, 13, "LEGAL-1", "02.02.2026", 1, "", "", "", "", "", "", print),
            new(32, 13, "LEGAL-2", "03.03.2026", 2, "", "", "", "", "", "", print)];
        bool duplicate = kind == "explicit-duplicate";
        if (duplicate) cards[1] = cards[1] with { Number = cards[0].Number, Date = cards[0].Date };
        var chosen = cards[1];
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
                    if (duplicate)
                    {
                        Need(cards[0].Caption == cards[1].Caption, "not equal canonical number/date");
                        AssertVisibleDistinctLabels(picker, cards[0].SelectionCaption, cards[1].SelectionCaption);
                    }
                    picker.SelectedValue = chosen.Id;
                    Need(number.IsReadOnly && date.IsReadOnly && !company.IsEnabled &&
                        number.Text == chosen.Number && date.Text == chosen.Date && dialog.SelectedCompanyId == 2,
                        "explicit selected legal requisites not applied");
                    defaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Need(number.Text == chosen.Number && date.Text == chosen.Date && dialog.SelectedCompanyId == 2 &&
                        Equals(picker.SelectedValue, chosen.Id), "stale legacy action replaced selected legal card");
                    kinds.SelectedIndex = 0; // КП
                    kinds.SelectedIndex = 1; // Приложение
                    Need(defaults.Visibility == Visibility.Collapsed && Equals(picker.SelectedValue, 32L),
                        "type switch re-enabled object-wide defaults");
                    defaults.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Need(number.Text == chosen.Number && date.Text == chosen.Date && dialog.SelectedCompanyId == 2,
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
            Need(value.AgreementId == chosen.Id && value.Number == chosen.Number && value.Date == chosen.Date &&
                value.CompanyId == 2 && value.VatRate == 22m && value.AnnexNumber == "A-2",
                "actual result mixed object-wide and explicit legal requisites");
        else
            Need(value.AgreementId is null && value.Number == baseline.Number && value.Date == baseline.Date &&
                value.CompanyId == baseline.CompanyId && value.VatRate == 18m, "legacy actual result changed");
    }

    private static void CheckActualCardAndExcel()
    {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var print = new SqlServerKsRequisites.Values(13, "Synthetic", "", "", "", "", "", "", "", "", "", "", "", "");
        var first = new SqlServerAgreements.Values(31, 13, "SAME", "03.03.2026", 1, "", "", "", "", "", "", print);
        var second = first with { Id = 32, CompanyId = 2 };
        var page = new AgreementCardView("detached", 13, legacyAdmission: () => true);
        var loadOnce = typeof(AgreementCardView).GetMethod("LoadOnce", members)!;
        page.Loaded -= (RoutedEventHandler)loadOnce.CreateDelegate(typeof(RoutedEventHandler), page);
        var host = new Window { Content = page, Width = 1000, Height = 750, ShowInTaskbar = false };
        try
        {
            host.Show();
            Program.PumpUntil(() => page.IsLoaded, "detached actual agreement card");
            var snapshot = new SqlServerWorkspace.AgreementCardSnapshot(new ObjectProperties("Synthetic"), print, null, "", [], "detached")
            { LegalEnabled = true, RequiresLegalSelection = true, LegalCards = [first, second] };
            typeof(AgreementCardView).GetField("_snapshot", members)!.SetValue(page, snapshot);
            typeof(AgreementCardView).GetMethod("InitializeLegal", members)!.Invoke(page, [snapshot]);
            typeof(AgreementCardView).GetMethod("SetSelectionOnly", members)!.Invoke(page, [true]);
            ((StackPanel)page.FindName("Fields")).IsEnabled = true;
            var picker = (ComboBox)page.FindName("LegalSelector");
            AssertVisibleDistinctLabels(picker, first.SelectionCaption, second.SelectionCaption);
            Console.WriteLine("PASS AGREEMENT CARD visible duplicate-number/date legal labels, no implicit selection");

            var imported = new ExcelImportResult { FileName = "synthetic-legal-only.xlsx" };
            var block = new ExcelImportBlock { Sheet = "Synthetic", Title = "Annex", Kind = "main",
                Number = first.Number, Date = first.Date, VolumesOnly = true };
            block.Checks.Add(new(true, "synthetic checks"));
            var section = new ExcelImportSection { Name = "System" };
            section.Positions.Add(new ExcelImportPosition { Name = "Duct", Unit = "pc", Quantity = 1m });
            block.Sections.Add(section);
            imported.Blocks.Add(block);
            ExcelImportLegalTarget[] targets = [
                new(first.Id,first.ObjectId,first.Number,first.Date,first.CompanyId,false),
                new(second.Id,second.ObjectId,second.Number,second.Date,second.CompanyId,false)];
            var preview = new ExcelImportPreviewWindow(host, imported, [new ObjectRow(13,"Synthetic","","",false,"")],
                [], 13, new Dictionary<long,IReadOnlySet<string>>(), [new(1,"Legacy company",18m),new(2,"Selected company",22m)], targets);
            try
            {
                preview.Show();
                Program.PumpUntil(() => preview.IsLoaded, "detached actual Excel create preview");
                var excelPicker = (ComboBox)typeof(ExcelImportPreviewWindow).GetField("_legalAgreement", members)!.GetValue(preview)!;
                AssertVisibleDistinctLabels(excelPicker, first.SelectionCaption, second.SelectionCaption);
                excelPicker.SelectedIndex = 1;
                Need(preview.Choices is [var choice] && choice.AgreementId == second.Id,
                    "Excel selected exact same-number legal card did not reach actual choice");
                Console.WriteLine("PASS EXCEL visible duplicate-number/date legal labels and exact selected choice");
            }
            finally { preview.Close(); }
        }
        finally { host.Close(); }
    }

    private static void CheckCompanyDefault(string kind)
    {
        CompanyInfo[] companies = [new(1, "Other company", 18m), new(2, "ГМЦ", 22m)];
        ObjectTag[] tags = [new("", "Synthetic")];
        bool newDocument = kind is "new-default" or "new-roundtrip";
        bool assigned = kind is "existing-assigned" or "existing-assigned-roundtrip" or "existing-assigned-final-change";
        bool choose = kind is "existing-explicit-assignment" or "existing-assigned-final-change";
        bool roundtrip = kind is "existing-assigned-roundtrip" or "existing-unassigned-roundtrip" or "new-roundtrip";
        long? beforeCompany = assigned ? 1L : null;
        var info = new ContractInfo(21, 13, "kp", "DOC", "02.02.2026", "Before",
            beforeCompany, null, 7.5, "Before note", "", false, null, "sum", 0, 0,
            0, "", 0, null, "", "");
        var dialog = newDocument
            ? new ContractDialog("Synthetic", Array.Empty<(long Id, string Title, string Kind)>(), companies, tags)
            : new ContractDialog("Synthetic", info, companies, tags, [], false);
        dialog.ShowInTaskbar = false;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Exception? failure = null;
        bool exercised = false;
        long? initialCompany = newDocument ? 2L : beforeCompany;
        var initialVat = newDocument ? 22m : 7.5m;
        dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try
            {
                Need(dialog.SelectedCompanyId == initialCompany && dialog.VatValue() == initialVat,
                    "opening dialog changed company or custom VAT: " + kind);
                var company = (ComboBox)dialog.FindName("CompanyCombo");
                if (choose) company.SelectedIndex = 2;
                if (roundtrip)
                {
                    company.SelectedIndex = newDocument ? 1 : 2;
                    Need(dialog.SelectedCompanyId == (newDocument ? 1L : 2L) &&
                         dialog.VatValue() == (newDocument ? 18m : 22m), "company change did not use the target default: " + kind);
                    company.SelectedIndex = newDocument ? 2 : assigned ? 1 : 0;
                    var hint = (TextBlock)dialog.FindName("VatHint");
                    Need(dialog.SelectedCompanyId == initialCompany && dialog.VatValue() == initialVat &&
                         (initialCompany is null ? hint.Text.Length == 0 : hint.Text.Contains(newDocument ? "22" : "18")),
                         "returning to the original company lost the document rate or retained a foreign hint: " + kind);
                }
                ((TextBox)dialog.FindName("NameBox")).Text = "Edited name";
                if (!newDocument) ((TextBox)dialog.FindName("NoteBox")).Text = "Edited note";
                exercised = true;
                ((Button)dialog.FindName("OkButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { failure = ex; dialog.Close(); }
        }));
        var accepted = dialog.ShowDialog();
        if (failure is not null) throw failure;
        Need(exercised && accepted == true && dialog.Result is not null, "actual company default OK: " + kind);
        var value = dialog.Result!;
        Need(value.Kind == "kp" && value.Name == "Edited name" && value.Note == (newDocument ? "" : "Edited note") &&
            value.CompanyId == (choose ? 2L : initialCompany) && value.VatRate == (choose ? 22m : initialVat),
            "actual company or VAT leaked from an unrelated edit: " + kind);
        Console.WriteLine("PASS CONTRACT COMPANY DEFAULT " + kind);
    }

    private static void CheckConfirmedAnnexBase()
    {
        const int objectId = 13;
        DocRow a = new(41, objectId, "main", "Main", "A", "A", "", "", false, 0m, 0m, 0m, 0);
        DocRow b = a with { Id = 42, Kind = "kp", KindTitle = "KP", Title = "B", Name = "B", Locked = true };
        DocRow[] metadata = [a, b];
        var dialog = new ContractDialog("Synthetic", metadata.Select(d => ((long)d.Id, d.Title, d.Kind)).ToArray(),
            [new CompanyInfo(1, "Synthetic company", 22m)], [new ObjectTag("", "Synthetic")],
            kind: "dop", baseId: a.Id, defaultCompany: 1,
            baseCompanies: new Dictionary<long, long?> { [a.Id] = 1, [b.Id] = 1 })
            { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        Exception? failure = null;
        var changed = false;
        dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try
            {
                var picker = (ComboBox)dialog.FindName("BaseCombo");
                Need(picker.IsEnabled && picker.SelectedIndex == 1 && picker.Items.Count == 3, "initial annex base A");
                picker.SelectedIndex = 2;
                ((TextBox)dialog.FindName("NumberBox")).Text = "DS-1";
                ((TextBox)dialog.FindName("NameBox")).Text = "Selected base B";
                changed = true;
                ((Button)dialog.FindName("OkButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { failure = ex; dialog.Close(); }
        }));
        var accepted = dialog.ShowDialog();
        if (failure is not null) throw failure;
        Need(changed && accepted == true && dialog.Result is { BaseContractId: 42, Kind: "dop" }, "actual confirmed base B");
        var value = dialog.Result!;
        var observed = new List<int>();
        bool admitted = MainWindow.LegacyNewContractBaseCurrent(value, metadata, objectId, d =>
        {
            observed.Add(d.Id);
            return d.Id == b.Id;
        });
        Need(admitted && observed.SequenceEqual([b.Id]), "happy B, no initial A substitution or additional lock restriction");
        Need(!MainWindow.LegacyNewContractBaseCurrent(value, metadata, objectId, d => d.Id == a.Id), "busy/stale B cannot use ready A");
        Need(!MainWindow.LegacyNewContractBaseCurrent(value, [a], objectId, _ => true), "missing B refused");
        Need(!MainWindow.LegacyNewContractBaseCurrent(value, [a, b with { ObjectId = 99 }], objectId, _ => true), "foreign B refused");
        Need(!MainWindow.LegacyNewContractBaseCurrent(value, [a, b with { StageOf = 41 }], objectId, _ => true), "stage B refused");
        Need(!MainWindow.LegacyNewContractBaseCurrent(value, [a, b with { KpArchivedOn = "archive" }], objectId, _ => true), "archived B refused");
        Need(MainWindow.LegacyNewContractBaseCurrent(value with { BaseContractId = null }, metadata, objectId,
            _ => throw new InvalidOperationException("null base must not probe members")), "null base unchanged");
        Console.WriteLine("CONTRACT_CONFIRMED_BASE_RESULT 7/7 actual modal A→B, exact local gate, null unchanged; no SQL");
    }

    private static void CheckEditedAnnexBase()
    {
        const int objectId = 13;
        DocRow a = new(41, objectId, "main", "Main", "A", "A", "", "", false, 0m, 0m, 0m, 0);
        DocRow b = a with { Id = 42, Kind = "kp", KindTitle = "KP", Title = "B", Name = "B", Locked = true };
        DocRow[] metadata = [a, b];
        var original = new ContractInfo(43, objectId, "dop", "DS-1", "02.02.2026", "Before", 1, a.Id,
            22, "Before note", "", false, null, "sum", 0, 0, 0, "", 0, null, "", "");
        var dialog = new ContractDialog("Synthetic", original, [new CompanyInfo(1, "Synthetic company", 22m)],
            [new ObjectTag("", "Synthetic")], metadata.Select(d => ((long)d.Id, d.Title)).ToArray(), makeContract: false,
            baseCompanies: new Dictionary<long, long?> { [a.Id] = 1, [b.Id] = 1 })
            { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        Exception? failure = null;
        dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try
            {
                var picker = (ComboBox)dialog.FindName("BaseCombo");
                Need(picker.IsEnabled && picker.SelectedIndex == 1 && picker.Items.Count == 3, "existing edit base A");
                picker.SelectedIndex = 2;
                ((TextBox)dialog.FindName("NameBox")).Text = "Changed base B";
                ((Button)dialog.FindName("OkButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception ex) { failure = ex; dialog.Close(); }
        }));
        var accepted = dialog.ShowDialog();
        if (failure is not null) throw failure;
        Need(accepted == true && dialog.Result is { BaseContractId: 42, Kind: "dop", Name: "Changed base B" },
            "actual existing modal confirmed changed base B");
        var value = dialog.Result!;
        var observed = new List<int>();
        Need(MainWindow.LegacyChangedContractBaseCurrent(original, value, "dop", metadata, objectId, d =>
            { observed.Add(d.Id); return d.Id == b.Id; }) && observed.SequenceEqual([b.Id]), "happy B, no initial A substitution");
        Need(!MainWindow.LegacyChangedContractBaseCurrent(original, value, "dop", metadata, objectId, d => d.Id == a.Id),
            "busy/stale changed B cannot use ready A");
        Need(!MainWindow.LegacyChangedContractBaseCurrent(original, value, "dop", [a], objectId, _ => true), "missing changed B refused");
        Need(!MainWindow.LegacyChangedContractBaseCurrent(original, value, "dop", [a, b with { ObjectId = 99 }], objectId, _ => true), "foreign changed B refused");
        Need(!MainWindow.LegacyChangedContractBaseCurrent(original, value, "dop", [a, b with { StageOf = 41 }], objectId, _ => true), "stage changed B refused");
        Need(!MainWindow.LegacyChangedContractBaseCurrent(original, value, "dop", [a, b with { KpArchivedOn = "archive" }], objectId, _ => true), "archived changed B refused");
        Need(!MainWindow.LegacyChangedContractBaseCurrent(original with { Kind = "kp", BaseContractId = b.Id }, value, "dop", metadata, objectId, _ => false),
            "new effective dop kind needs current B even if ID matches old non-dop metadata");
        static bool UnexpectedProbe(DocRow _) => throw new InvalidOperationException("untouched base must not probe members");
        Need(MainWindow.LegacyChangedContractBaseCurrent(original, value with { Name = "Title only", BaseContractId = a.Id }, "dop", metadata, objectId,
            UnexpectedProbe), "ordinary unchanged base edit preserves behavior");
        Need(MainWindow.LegacyChangedContractBaseCurrent(original, value with { BaseContractId = null }, "dop", metadata, objectId,
            UnexpectedProbe), "null changed base keeps native validation");
        Need(MainWindow.LegacyChangedContractBaseCurrent(original, value, "main", metadata, objectId,
            UnexpectedProbe), "non-dop effective kind does not check the base");
        Console.WriteLine("CONTRACT_EDITED_BASE_RESULT 10/10 actual existing modal A to B, current exact B only, unchanged/null/non-dop preserved; no SQL");
    }

    private static void CheckObjectPropertiesOwner()
    {
        foreach (var scenario in new[] { "current", "away-return", "different-page", "different-connection", "closed" })
        {
            var dialog = new ObjectDialog([new ObjectTag("", "Synthetic")], new ObjectProperties("Before"),
                mode: NavigationMode.Kp) { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            var sourcePage = new Border();
            var pageHost = new ContentControl { Content = sourcePage };
            using var sourceConnection = new Microsoft.Data.SqlClient.SqlConnection();
            using var replacementConnection = new Microsoft.Data.SqlClient.SqlConnection();
            var currentConnection = sourceConnection;
            const long sourceGeneration = 11;
            long currentGeneration = sourceGeneration;
            bool closed = false;
            Exception? failure = null;
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try
                {
                    ((TextBox)dialog.FindName("NameInput")).Text = "Changed object";
                    if (scenario == "away-return")
                    {
                        pageHost.Content = new Border();
                        currentGeneration++;
                        pageHost.Content = sourcePage;
                        currentGeneration++;
                    }
                    else if (scenario == "different-page") pageHost.Content = new Border();
                    else if (scenario == "different-connection") currentConnection = replacementConnection;
                    else if (scenario == "closed") closed = true;
                    ((Button)dialog.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception ex) { failure = ex; dialog.Close(); }
            }));
            var accepted = dialog.ShowDialog();
            if (failure is not null) throw failure;
            Need(accepted == true && dialog.Values is { Name: "Changed object" }, "actual ObjectDialog Save result " + scenario);
            Need(MainWindow.LegacyObjectPropertiesOwnerCurrent(closed, sourceGeneration, currentGeneration,
                sourcePage, pageHost.Content, sourceConnection, currentConnection) == (scenario == "current"),
                "object modal owner " + scenario);
        }
        Console.WriteLine("OBJECT_PROPERTIES_OWNER_RESULT 5/5 actual detached ObjectDialog Save, exact owner and away-return/page/connection/closed rejected; no SQL");
    }

    private static void CheckNewContractModalOwner()
    {
        foreach (var scenario in new[] { "current", "away-return", "different-page", "different-connection", "closed" })
        {
            bool copy = scenario == "away-return";
            bool excel = scenario == "different-page";
            long? copySourceId = copy ? 41L : null;
            var dialog = new ContractDialog("Synthetic", [(41L, "Existing estimate", "kp")],
                [new CompanyInfo(1, "Synthetic company", 22m)], [new ObjectTag("", "Synthetic")],
                kind: "kp", copyFromId: copySourceId, defaultCompany: 1, allowExcelImport: !copy)
                { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            dialog.ConfigureAgreements([]);
            var sourcePage = new Border();
            var pageHost = new ContentControl { Content = sourcePage };
            using var sourceConnection = new Microsoft.Data.SqlClient.SqlConnection();
            using var replacementConnection = new Microsoft.Data.SqlClient.SqlConnection();
            var currentConnection = sourceConnection;
            const long sourceGeneration = 11;
            long currentGeneration = sourceGeneration;
            bool closed = false;
            Exception? failure = null;
            bool OwnerCurrent() => MainWindow.LegacyObjectPropertiesOwnerCurrent(closed, sourceGeneration,
                currentGeneration, sourcePage, pageHost.Content, sourceConnection, currentConnection);
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try
                {
                    Need(OwnerCurrent(), "same visit must admit new/copy/Excel modal context");
                    if (scenario == "away-return")
                    {
                        pageHost.Content = new Border();
                        currentGeneration++;
                        pageHost.Content = sourcePage;
                        currentGeneration++;
                    }
                    else if (scenario == "different-page") pageHost.Content = new Border();
                    else if (scenario == "different-connection") currentConnection = replacementConnection;
                    else if (scenario == "closed") closed = true;
                    if (excel)
                    {
                        var import = (Button)dialog.FindName("ImportExcelButton");
                        Need(import.IsVisible, "actual Excel outcome must be offered");
                        import.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    else
                    {
                        ((TextBox)dialog.FindName("NameBox")).Text = "New estimate";
                        ((TextBox)dialog.FindName("NumberBox")).Text = "KP-1";
                        ((TextBox)dialog.FindName("DateBox")).Text = "02.02.2026";
                        ((Button)dialog.FindName("OkButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                }
                catch (Exception ex) { failure = ex; dialog.Close(); }
            }));
            var accepted = dialog.ShowDialog();
            if (failure is not null) throw failure;
            Need(accepted == true && (excel
                ? dialog.ImportExcelRequested && dialog.Result is null
                : !dialog.ImportExcelRequested && dialog.Result is { Name: "New estimate", Kind: "kp" } result &&
                    result.CopyFrom == copySourceId), "actual new/copy/Excel confirmed outcome " + scenario);
            Need(OwnerCurrent() == (scenario == "current"), "new contract modal owner " + scenario);
        }
        Console.WriteLine("NEW_CONTRACT_MODAL_OWNER_RESULT 5/5 actual detached create/copy/Excel outcomes, exact visit and four stale contexts; no SQL");
    }

    internal static void Run()
    {
        foreach (var kind in new[] {"legacy-empty","explicit-selected","explicit-unselected","explicit-duplicate"})
        {
            Check(kind);
            Console.WriteLine("PASS CONTRACT LEGAL DEFAULTS " + kind);
        }
        Console.WriteLine("CONTRACT_LEGAL_DEFAULTS_RESULT 4/4 actual modal, explicit/legacy results and distinct labels; no SQL");
        CheckConfirmedAnnexBase();
        CheckEditedAnnexBase();
        CheckObjectPropertiesOwner();
        CheckNewContractModalOwner();
        CheckActualCardAndExcel();
        Console.WriteLine("LEGAL_SELECTION_CAPTION_RESULT 3/3 actual ContractDialog/card/Excel distinct labels and exact selected IDs; no SQL/workbook I/O");
        foreach (var kind in new[] {"existing-unassigned", "existing-assigned", "existing-explicit-assignment", "new-default",
            "existing-assigned-roundtrip", "existing-unassigned-roundtrip", "existing-assigned-final-change", "new-roundtrip"})
            CheckCompanyDefault(kind);
        Console.WriteLine("CONTRACT_COMPANY_DEFAULT_RESULT 8/8 existing NULL/assigned/explicit choice, VAT roundtrips and new default; actual modal no SQL");
    }
}
