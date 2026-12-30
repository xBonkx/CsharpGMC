using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using GmcSmeta.App;
using GmcSmeta.Core.Db;
using GmcSmeta.Core.Domain;

namespace GmcSmeta.App.Checks;

// The card receives only detached synthetic display state. Its real XAML Open
// PDF command and actual modal chooser run on the isolated QA desktop.
// The ordinary LoadOnce handler is removed, so no database is opened.
internal static class AgreementPdfCancelChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Nonce = "abcdef0123456789abcdef0123456789";
    private const string Connection = @"Server=(localdb)\GmcSqlConcur_12345678;Database=GmcSmetaPilot_SqlConcur_abcdef012345;Integrated Security=True";

    private static void Need(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException("PDF_CANCEL: " + why);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) yield return found;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Descendants<T>(child)) yield return nested;
    }

    private static object? Invoke(AgreementCardView page, string method, params object?[] args) =>
        typeof(AgreementCardView).GetMethod(method, Members)!.Invoke(page, args);

    private static FieldInfo SnapshotField => typeof(AgreementCardView).GetField("_snapshot", Members)!;

    private static void Check(string kind)
    {
        var epoch = Guid.NewGuid();
        var cursor = new SqlWriteFeedCursor(epoch, 10, 2, 1);
        SqlWriteFeedCursor? liveFloor = kind switch
        {
            "availability-revoked-floor" or "create-owner-preclick" => null,
            "availability-partial-floor" => new(epoch, 10, 2, 1, 12, 11, Guid.NewGuid()),
            "chooser-valid-continuation" => new(epoch, 9, 2, 1),
            _ => cursor
        };
        bool revokedChooser = kind.StartsWith("chooser-", StringComparison.Ordinal) && kind != "chooser-valid-continuation";
        bool subjectOwner = kind.StartsWith("subject-owner-", StringComparison.Ordinal);
        bool createOwner = kind.StartsWith("create-owner-", StringComparison.Ordinal);
        var print = new SqlServerKsRequisites.Values(13, "Synthetic", "", "", "", "", "", "", "", "", "", "", "", "");
        var legal = new SqlServerAgreements.Values(17, 13, "01", "", null, "original subject", "", "original address", "", "", "", print);
        var basis = new SqlOwnedAgreementSubjectCommand.Original(epoch, 13, 17, 19, "01", legal.Subject);
        var files = new SqlServerAgreementFiles.SignedFile[]
        {
            new(1, "first.pdf", @"X:\nonexistent-qa.pdf", DateTime.UnixEpoch)
                { Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("%PDF-1.7 synthetic A"u8)) },
            new(2, "second.pdf", @"X:\nonexistent-qa-2.pdf", DateTime.UnixEpoch)
                { Hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("%PDF-1.7 synthetic B"u8)) }
        };
        bool availability = kind.StartsWith("availability-", StringComparison.Ordinal);
        bool legacySelection = kind is "availability-legacy-selection-cleared" or "availability-legacy-selection-changed";
        bool legacy = kind == "legacy" || kind == "revoked" || kind == "availability-legacy-first" || legacySelection;
        bool admitted = true;
        bool editable = kind != "readonly" && !availability;
        bool selectedOwner = kind != "availability-selection-only" && !createOwner;
        bool history = !legacy && selectedOwner && kind != "availability-missing-history";
        files = kind switch
        {
            "availability-legacy-first" or "availability-scoped-first" => [],
            "availability-missing-history" or "availability-readonly-one" => files.Take(1).ToArray(),
            _ => files
        };
        var snapshot = new SqlServerWorkspace.AgreementCardSnapshot(new ObjectProperties("Synthetic"), print, null, "", [], "displayed")
        {
            LegalEnabled = true, SelectedLegal = selectedOwner ? legal : null, RequiresLegalSelection = !selectedOwner && !createOwner,
            LegalCards = createOwner ? [] : legacySelection || kind is "chooser-selection-changed" or "subject-owner-selection"
                ? [legal, legal with { Id = 18 }] : [legal],
            SignedLegalFiles = createOwner ? [] : files,
            OwnedLegalCreateBasis = createOwner ? new(epoch, 13, "Synthetic", "") : null,
            ScopedPdfHistory = history ? new(new(17,13,@"C:\synthetic-pdf-owner",cursor),files) : null,
            ScopedCursor = legacy ? null : cursor,
            OwnedSubjectBasis = kind == "subject" || kind == "stale" || subjectOwner || kind.StartsWith("chooser-", StringComparison.Ordinal) ? basis : null,
            OwnedAddressBasis = kind == "address" ? basis with { Subject = legal.CustomerAddress, Address = true, RowVersion = "0102030405060708" } : null,
            OwnedCompany = kind == "company" ? new(epoch, 13, 17, "0102030405060708", "synthetic", new(null, "", "", "")) : null
        };
        var constructor = typeof(AgreementCardView).GetConstructor(Members, null,
            [typeof(string), typeof(int), typeof(long?), typeof(string), typeof(SqlWriteFeedCursor),
             typeof(Func<bool>), typeof(Func<SqlWriteFeedCursor?>)], null)!;
        var page = (AgreementCardView)constructor.Invoke([Connection, 13, (long?)17, legacy ? null : Nonce,
            legacy ? null : cursor, (Func<bool>)(() => admitted), (Func<SqlWriteFeedCursor?>)(() => liveFloor)]);
        var loadOnce = typeof(AgreementCardView).GetMethod("LoadOnce", Members)!;
        page.Loaded -= (RoutedEventHandler)loadOnce.CreateDelegate(typeof(RoutedEventHandler), page);
        var host = new Window { Content = page, Width = 1000, Height = 750, ShowInTaskbar = false, ShowActivated = false };
        var fields = (StackPanel)page.FindName("Fields");
        var save = (Button)page.FindName("SaveButton");
        try
        {
            host.Show();
            host.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Need(page.IsLoaded, "card did not load");
            SnapshotField.SetValue(page, snapshot);
            if (createOwner) typeof(AgreementCardView).GetField("_ownedLegalCreateBasis", Members)!.SetValue(page, snapshot.OwnedLegalCreateBasis);
            Invoke(page, "InitializeLegal", snapshot);
            Invoke(page, "SetSelectionOnly", snapshot.RequiresLegalSelection);
            fields.IsEnabled = true;
            save.IsEnabled = editable; // state of the already-displayed detached card
            var subject = (TextBox)page.FindName("LegalSubjectBox");
            var address = (TextBox)page.FindName("LegalCustomerAddressBox");
            if (kind == "subject" || kind == "legacy") subject.Text = "unsaved subject";
            if (kind == "address") address.Text = "unsaved address";
            var beforeSubject = subject.Text;
            var beforeAddress = address.Text;
            var status = (TextBlock)page.FindName("StatusText");
            status.Text = "unchanged";
            var open = (Button)page.FindName("OpenLegalPdfButton");
            var add = (Button)page.FindName("AddLegalPdfButton");
            if (createOwner)
            {
                save.IsEnabled = (bool)Invoke(page, "CanSaveCard", snapshot, null)!;
                var create = (Button)page.FindName("NewLegalButton");
                var number = (TextBox)page.FindName("AgreementNumberBox");
                var date = (TextBox)page.FindName("AgreementDateBox");
                var draft = typeof(AgreementCardView).GetField("_ownedLegalCreateDraft", Members)!;
                bool preclick = kind == "create-owner-preclick";
                Need(create.IsEnabled == !preclick && !save.IsEnabled, "wrong empty card admission");
                create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (preclick)
                {
                    Need(!(bool)draft.GetValue(page)! && number.IsReadOnly && date.IsReadOnly && subject.IsReadOnly && !save.IsEnabled,
                        "revoked owner opened the first-legal draft");
                    return;
                }
                Need((bool)draft.GetValue(page)! && !create.IsEnabled && save.IsEnabled &&
                    !number.IsReadOnly && !date.IsReadOnly && !subject.IsReadOnly, "actual New failed to open valid draft");
                number.Text = "NEW-01";
                date.Text = "26.12.2026";
                subject.Text = "unsaved first agreement";
                bool revokedDuringPrepare = false;
                if (kind == "create-owner-reentrant")
                    save.IsEnabledChanged += (_, _) =>
                    {
                        if (!save.IsEnabled)
                        {
                            revokedDuringPrepare = true;
                            liveFloor = null;
                        }
                    };
                else liveFloor = null;
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(!(bool)typeof(AgreementCardView).GetField("_saving", Members)!.GetValue(page)! &&
                    typeof(AgreementCardView).GetField("_ownedLegalCreatePending", Members)!.GetValue(page) is null,
                    "revoked first-legal command entered queue or retained pending outcome");
                Need((bool)draft.GetValue(page)! && number.Text == "NEW-01" && date.Text == "26.12.2026" &&
                    subject.Text == "unsaved first agreement", "revoked draft lost input");
                Need(!save.IsEnabled && number.IsReadOnly && date.IsReadOnly && subject.IsReadOnly &&
                    status.Text.Contains("Карточка изменилась", StringComparison.Ordinal),
                    "revoked first-legal draft remained writable");
                if (kind == "create-owner-reentrant") Need(revokedDuringPrepare, "no actual reentrant post-Prepare revocation");
                return;
            }
            if (subjectOwner)
            {
                // Use the ordinary card's shared paint predicate; do not make a
                // detached subject writable by the test. The changed text is a
                // real editor input and Save is the actual XAML button.
                save.IsEnabled = (bool)Invoke(page, "CanSaveCard", snapshot, null)!;
                Need(save.IsEnabled && !subject.IsReadOnly, "current subject was not admitted");
                subject.Text = "unsaved subject edit";
                bool revokedDuringPrepare = false;
                if (kind == "subject-owner-reentrant")
                    save.IsEnabledChanged += (_, _) =>
                    {
                        if (!save.IsEnabled)
                        {
                            revokedDuringPrepare = true;
                            liveFloor = null;
                        }
                    };
                else if (kind == "subject-owner-selection")
                {
                    // A reentrant legal-selector bind may supersede this
                    // displayed snapshot before its editor event is delivered.
                    var binding = typeof(AgreementCardView).GetField("_loadingLegal", Members)!;
                    binding.SetValue(page, true);
                    ((ComboBox)page.FindName("LegalSelector")).SelectedValue = 18L;
                    binding.SetValue(page, false);
                }
                else liveFloor = null;
                if (kind != "subject-owner-reentrant")
                    Need(!(bool)Invoke(page, "CanSaveCard", snapshot, null)!, "stale subject remains admitted");
                save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(!(bool)typeof(AgreementCardView).GetField("_saving", Members)!.GetValue(page)! &&
                    typeof(AgreementCardView).GetField("_ownedLegalCreatePending", Members)!.GetValue(page) is null,
                    "stale subject entered an async write or pending recovery");
                Need(subject.Text == "unsaved subject edit", "unsubmitted subject text lost");
                if (kind == "subject-owner-reentrant")
                {
                    Need(revokedDuringPrepare && !save.IsEnabled && subject.IsReadOnly &&
                        status.Text.Contains("Карточка изменилась", StringComparison.Ordinal),
                        "late subject refusal restored stale edit rights or lost its refusal status");
                }
                return;
            }
            if (legacySelection)
            {
                var selector = (ComboBox)page.FindName("LegalSelector");
                var busy = typeof(AgreementCardView).GetField("_saving", Members)!;
                Need(Equals(selector.SelectedValue, legal.Id) && add.IsEnabled && open.IsEnabled &&
                    (bool)Invoke(page, "HasLegalPdfContext", snapshot)! && (bool)Invoke(page, "CanOpenLegalPdf", snapshot)!,
                    "matching legacy selection must still admit its PDF actions");
                if (kind == "availability-legacy-selection-cleared")
                    selector.SelectedIndex = -1; // SelectionChanged ignores an absent legal ID.
                else
                {
                    // The real selector can be rebound while a card is busy; its
                    // SelectionChanged handler cannot start another load in that state.
                    busy.SetValue(page, true);
                    try { selector.SelectedValue = 18L; }
                    finally { busy.SetValue(page, false); }
                }
                Need(!Equals(selector.SelectedValue, legal.Id) && ReferenceEquals(SnapshotField.GetValue(page), snapshot),
                    "legacy selector did not retain the old snapshot while changing the visible ID");
                // Baseline must fail here before forcing a command that might open a picker.
                Need(!(bool)Invoke(page, "HasLegalPdfContext", snapshot)! && !(bool)Invoke(page, "CanOpenLegalPdf", snapshot)!,
                    "legacy PDF context admitted a cleared or different legal selection");
                var windowCount = Application.Current.Windows.Count;
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(Application.Current.Windows.Count == windowCount && !(bool)busy.GetValue(page)! &&
                    ReferenceEquals(SnapshotField.GetValue(page), snapshot),
                    "wrong legacy agreement entered PDF UI/SQL work");
                busy.SetValue(page, true);
                try { selector.SelectedValue = legal.Id; }
                finally { busy.SetValue(page, false); }
                Need(Equals(selector.SelectedValue, legal.Id) && (bool)Invoke(page, "HasLegalPdfContext", snapshot)! &&
                    (bool)Invoke(page, "CanOpenLegalPdf", snapshot)!, "restoring the exact legacy agreement did not restore admission");
                return;
            }
            if (availability)
            {
                var expectAdd = kind is "availability-legacy-first" or "availability-scoped-first" or "availability-readonly-one";
                var expectOpen = kind == "availability-readonly-one";
                Need(open.IsEnabled == expectOpen && add.IsEnabled == expectAdd &&
                    Equals(open.ReadLocalValue(UIElement.IsEnabledProperty),expectOpen) &&
                    Equals(add.ReadLocalValue(UIElement.IsEnabledProperty),expectAdd),
                    "wrong availability for "+kind);
                var count=Application.Current.Windows.Count;
                if (!expectOpen) open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!expectAdd) add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Need(Application.Current.Windows.Count==count &&
                    !(bool)typeof(AgreementCardView).GetField("_saving", Members)!.GetValue(page)!,
                    "unavailable PDF command did not stop before UI/SQL work: "+kind);
                if (kind is "availability-revoked-floor" or "availability-partial-floor")
                {
                    // A valid prepared publication may return from the file
                    // worker after the route expires. Its metadata-only
                    // adapter must refuse before Prepare/queue, not be replayed.
                    var original = snapshot.ScopedPdfHistory!.Original;
                    var published = new SqlServerAgreementFiles.PublishedPdf("probe.pdf",
                        System.IO.Path.Combine(SqlServerAgreementFiles.OwnedSignedFolder(Connection, Nonce, original), "probe-copy.pdf"),
                        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("%PDF-1.7 synthetic late"u8)));
                    var session = (Guid)typeof(AgreementCardView).GetField("_pdfSession", Members)!.GetValue(page)!;
                    var visit = (long)typeof(AgreementCardView).GetField("_cardVisit", Members)!.GetValue(page)!;
                    var command = SqlAgreementPdfRegisterCommand.Create(Connection, Nonce, original, published, Guid.NewGuid(), session);
                    var busy = typeof(AgreementCardView).GetField("_saving", Members)!;
                    busy.SetValue(page, true);
                    try
                    {
                        var late = (Task<SqlWriteExecutionResult>)Invoke(page, "SubmitPdfAsync", command, visit, snapshot)!;
                        Need(late.IsCompleted, "revoked PDF owner entered async queue");
                        var outcome = late.GetAwaiter().GetResult();
                        Need(outcome.State == SqlWriteExecutionState.Rejected && outcome.ErrorType == "OwnerChanged" &&
                            outcome.Receipt is null &&
                            typeof(AgreementCardView).GetField("_pendingPdf", Members)!.GetValue(page) is null,
                            "late PDF submission was not refused before queue admission");
                    }
                    finally { busy.SetValue(page, false); }
                    Console.WriteLine("PASS PDF Add owner real blocked button and late pre-queue refusal: " + kind);
                }
                return;
            }
            Need(open.IsEnabled && save.IsEnabled == editable, "incorrect displayed state: " + kind);

            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
            bool cancelled = false;
            Exception? failure = null;
            timer.Tick += (_, _) =>
            {
                var dialog = Application.Current.Windows.OfType<Window>().SingleOrDefault(w => w.Owner == host && w.IsLoaded);
                if (dialog is null) return;
                timer.Stop();
                try
                {
                    Need(dialog.Title == "Подписанные PDF договора", "unexpected modal dialog");
                    Need(!fields.IsEnabled && !save.IsEnabled, "card was writable during modal chooser");
                    var list = Descendants<ListBox>(dialog).Single();
                    Need(list.SelectedIndex == -1, "unexpected selected PDF");
                    if (kind == "stale") SnapshotField.SetValue(page, snapshot with { });
                    if (kind == "revoked") admitted = false;
                    var action = Descendants<Button>(dialog).Single(b => b.IsCancel != revokedChooser);
                    if (revokedChooser)
                    {
                        list.SelectedIndex = 0;
                        Need(action.IsEnabled, "actual Open choice is not available");
                        switch (kind)
                        {
                            case "chooser-revoked-floor": liveFloor = null; break;
                            case "chooser-epoch-changed": liveFloor = new(Guid.NewGuid(), 10, 2, 1); break;
                            case "chooser-partial-floor": liveFloor = new(epoch, 10, 2, 1, 12, 11, Guid.NewGuid()); break;
                            case "chooser-selection-changed": ((ComboBox)page.FindName("LegalSelector")).SelectedValue = 18L; break;
                        }
                    }
                    cancelled = true;
                    // Invoke WPF's actual Cancel or selected Open button. A
                    // revoked owner must refuse before file verification/SQL.
                    typeof(Button).GetMethod("OnClick", Members)!.Invoke(action, null);
                }
                catch (Exception ex) { failure = ex; dialog.Close(); }
            };
            timer.Start();
            try { open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
            finally { timer.Stop(); }
            if (failure is not null) throw failure;
            Need(cancelled, "actual version chooser was not cancelled: " + kind);
            var current = kind != "stale" && kind != "revoked" && !revokedChooser;
            var expected = editable && current;
            Need(save.IsEnabled == expected, "save admission was not restored correctly: " + kind);
            Need(fields.IsEnabled == current, "invalid card restored: " + kind);
            Need(subject.Text == beforeSubject && address.Text == beforeAddress && status.Text == "unchanged",
                "cancel modified current display or attempted file verification: " + kind);
            Need(!(bool)typeof(AgreementCardView).GetField("_saving", Members)!.GetValue(page)!, "operation not released: " + kind);
        }
        finally { host.Close(); }
    }

    private static void CheckExactChooser(bool accept)
    {
        SqlServerAgreementFiles.SignedFile[] versions = [
            new(1, "first.pdf", @"X:
onexistent-qa.pdf", DateTime.UnixEpoch),
            new(2, "second.pdf", @"X:
onexistent-qa-2.pdf", DateTime.UnixEpoch)
        ];
        var host = new Window { Width = 400, Height = 300, ShowInTaskbar = false, ShowActivated = false };
        host.Show();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(20) };
        bool closingChanged = false;
        Exception? failure = null;
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<Window>().SingleOrDefault(w => w.Owner == host && w.IsLoaded);
            if (dialog is null) return;
            timer.Stop();
            try
            {
                var list = Descendants<ListBox>(dialog).Single();
                Need(list.SelectedIndex == -1, "implicit chooser selection");
                list.SelectedIndex = 1;
                Need(ReferenceEquals(list.SelectedItem, versions[1]), "actual selected version mismatch");
                dialog.Closing += (_, _) =>
                {
                    list.SelectedIndex = 0;
                    closingChanged = ReferenceEquals(list.SelectedItem, versions[0]);
                };
                var action = Descendants<Button>(dialog).Single(b => b.IsCancel != accept);
                Need(action.IsEnabled, "actual chooser action disabled");
                typeof(Button).GetMethod("OnClick", Members)!.Invoke(action, null);
            }
            catch (Exception ex) { failure = ex; dialog.Close(); }
        };
        try
        {
            timer.Start();
            var chosen = AgreementPdfVersionDialog.Choose(host, versions);
            if (failure is not null) throw failure;
            Need(closingChanged, "modal close did not really reenter selection");
            Need(accept ? ReferenceEquals(chosen, versions[1]) : chosen is null,
                "modal result retargeted the accepted PDF or returned a cancelled choice");
        }
        finally { timer.Stop(); host.Close(); }
    }

    internal static void Run()
    {
        foreach (var kind in new[] { "subject", "address", "company", "readonly", "legacy", "stale", "revoked" })
        {
            Check(kind);
            Console.WriteLine("PASS PDF chooser cancel: " + kind);
        }
        Console.WriteLine("PDF_CANCEL_RESULT 7/7 actual Open PDF/Cancel cases; no SQL, file verification or shell launch");
        foreach (var kind in new[] {"availability-legacy-first","availability-scoped-first","availability-missing-history",
            "availability-readonly-one","availability-selection-only"})
        {
            Check(kind);
            Console.WriteLine("PASS PDF action availability: "+kind);
        }
        Console.WriteLine("PDF_ACTION_RESULT 5/5 availability cases; no SQL, file selection or shell launch");
        var legacySelectionFailures = new List<string>();
        foreach (var kind in new[] {"availability-legacy-selection-cleared", "availability-legacy-selection-changed"})
        {
            try
            {
                Check(kind);
                Console.WriteLine("PASS PDF legacy selection owner: " + kind);
            }
            catch (Exception ex)
            {
                legacySelectionFailures.Add(kind + ": " + ex.Message);
                Console.WriteLine("FAIL PDF legacy selection owner: " + kind + ": " + ex.Message);
            }
        }
        Need(legacySelectionFailures.Count == 0, string.Join("; ", legacySelectionFailures));
        Console.WriteLine("PDF_LEGACY_SELECTION_RESULT 2/2 actual legacy selector refusal and recovery; no SQL, file selection or shell launch");
        foreach (var kind in new[] {"availability-revoked-floor","availability-partial-floor","chooser-valid-continuation",
            "chooser-revoked-floor","chooser-epoch-changed","chooser-partial-floor","chooser-selection-changed"})
        {
            Check(kind);
            Console.WriteLine("PASS PDF Open owner: "+kind);
        }
        Console.WriteLine("PDF_OPEN_OWNER_RESULT 7/7 initial and modal owner cases; exact selected Open refused before SQL/file verification");
        Console.WriteLine("PDF_ADD_OWNER_RESULT 2/2 actual forced Add and late rejected OwnerChanged; no SQL/file operations");
        foreach (var kind in new[] {"subject-owner-revoked","subject-owner-selection","subject-owner-reentrant"})
        {
            Check(kind);
            Console.WriteLine("PASS SUBJECT Save owner: " + kind);
        }
        Console.WriteLine("SUBJECT_SAVE_OWNER_RESULT 3/3 actual Save stale or reentrant before queue, input retained; no SQL");
        foreach (var kind in new[] {"create-owner-preclick","create-owner-after-type","create-owner-reentrant"})
        {
            Check(kind);
            Console.WriteLine("PASS FIRST LEGAL Create owner: " + kind);
        }
        Console.WriteLine("FIRST_LEGAL_CREATE_OWNER_RESULT 3/3 actual New and Save owner refusal before queue, draft retained; no SQL");
        CheckExactChooser(accept: true);
        Console.WriteLine("PASS PDF exact chosen version despite closing selection reentry");
        CheckExactChooser(accept: false);
        Console.WriteLine("PASS PDF cancelled version remains null despite closing selection reentry");
        Console.WriteLine("PDF_CHOICE_IDENTITY_RESULT 2/2 actual chooser Open and Cancel, captured version exact; no SQL/files");
    }
}
