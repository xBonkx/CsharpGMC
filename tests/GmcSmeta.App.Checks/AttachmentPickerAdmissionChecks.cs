using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using GmcSmeta.App;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App.Checks;

// A real AttachmentWindow and its actual footer button, held detached so its
// Loaded SQL handler never runs. No file launches or database operations.
internal static class AttachmentPickerAdmissionChecks
{
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private static void Need(bool condition, string why)
    {
        if (!condition) throw new InvalidOperationException("ATTACHMENT_PICKER: " + why);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found) yield return found;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in Descendants<T>(child)) yield return nested;
    }

    private static void Set(AttachmentWindow window, string name, object? value) =>
        typeof(AttachmentWindow).GetField(name, Members)!.SetValue(window, value);

    private static void Paint(AttachmentWindow window) =>
        typeof(AttachmentWindow).GetMethod("UpdateCommands", Members)!.Invoke(window, null);

    private static Button Existing(AttachmentWindow window) =>
        Descendants<Button>(window).Single(b => Equals(b.Content, "Из прикреплённых…"));

    private static bool Admission(AttachmentWindow window, out SqlWriteFeedCursor? floor)
    {
        object?[] args = [null];
        bool allowed = (bool)typeof(AttachmentWindow).GetMethod("CanOpenExisting", Members)!.Invoke(window, args)!;
        floor = (SqlWriteFeedCursor?)args[0];
        return allowed;
    }

    private static void AssertState(AttachmentWindow window, bool expected, SqlWriteFeedCursor? floor, string why)
    {
        Paint(window);
        var button = Existing(window);
        Need(button.IsEnabled == expected && Admission(window, out var actual) == expected &&
            ReferenceEquals(actual, floor), why);
        if (!expected)
        {
            // Even a delayed routed event from a previously enabled control
            // must not reopen a different/modal child.
            var count = Application.Current.Windows.Count;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Need(Application.Current.Windows.Count == count, "blocked click opened a child: " + why);
        }
        Console.WriteLine("PASS ATTACHMENT_PICKER " + why);
    }

    private static void CheckSelectedRowCurrent(AttachmentWindow window, SqlServerAttachments.Entry entry, string branch)
    {
        AttachmentRow Row() => new()
        {
            Id = entry.Id, Name = entry.Name, Path = entry.Path, Size = entry.Size,
            AddedBy = entry.AddedBy, AddedAt = entry.AddedAt, Note = entry.Note, Role = entry.Role, IsPrimary = entry.IsPrimary
        };
        var first = Row();
        var replacement = Row();
        var previousRows = new[] { first };
        var freshRows = new[] { replacement };
        var grid = (DataGrid)typeof(AttachmentWindow).GetField("_grid", Members)!.GetValue(window)!;
        Set(window, "_rows", previousRows);
        grid.ItemsSource = previousRows;
        grid.SelectedItem = first;
        Paint(window);
        var open = Descendants<Button>(window).Single(b => Equals(b.Content, "Открыть"));
        Need(open.IsEnabled, "current read-only Open unavailable: " + branch);

        // A real reload replaces _rows before rebinding the grid. A still
        // selected old row with identical ID/metadata is not the current image.
        Set(window, "_rows", freshRows);
        Need(ReferenceEquals(grid.SelectedItem, first) && first.Id == replacement.Id,
            "test did not retain the old selected row");
        Paint(window);
        Need(!open.IsEnabled, "old selected row still exposes Open: " + branch);
        var count = Application.Current.Windows.Count;
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Need(Application.Current.Windows.Count == count &&
            typeof(AttachmentWindow).GetField("_openCancellation", Members)!.GetValue(window) is null &&
            !(bool)typeof(AttachmentWindow).GetField("_loading", Members)!.GetValue(window)!,
            "old selected row started busy/file validation: " + branch);

        grid.ItemsSource = freshRows;
        grid.SelectedItem = replacement;
        Paint(window);
        Need(ReferenceEquals(grid.SelectedItem, replacement) && open.IsEnabled,
            "fresh exact same-ID row did not restore Open: " + branch);
        Console.WriteLine("PASS ATTACHMENT_CURRENT_ROW " + branch + " current/old/fresh actual Open");
    }

    private static void MutationOwner(string connection, string nonce, SqlServerAttachments.ScopedSnapshot active,
        bool scoped)
    {
        bool readOwner = true;
        bool legacyWrite = true;
        var signed = active.Entries.Single();
        var ordinary = signed with { Id = signed.Id + 1, Name = "ordinary.pdf", Role = "", IsPrimary = false };
        active = active with { Entries = [signed, ordinary] };
        var rows = new[] {
            new AttachmentRow { Id = signed.Id, Name = signed.Name, Path = signed.Path, Role = signed.Role, IsPrimary = signed.IsPrimary },
            new AttachmentRow { Id = ordinary.Id, Name = ordinary.Name, Path = ordinary.Path }
        };
        var window = new AttachmentWindow(connection, active.ContractId, "Synthetic", false,
            scoped ? nonce : null, active.ObjectId, scoped ? active.Cursor : null,
            legacyAdmission: () => legacyWrite, readAdmission: () => readOwner);
        try
        {
            Set(window, "_archived", false);
            Set(window, "_revision", "detached");
            if (scoped) Set(window, "_scopedBasis", active);
            Set(window, "_rows", rows);
            var grid = (DataGrid)typeof(AttachmentWindow).GetField("_grid", Members)!.GetValue(window)!;
            grid.ItemsSource = rows;
            Button Find(string name) => Descendants<Button>(window).Single(b => Equals(b.Content, name));
            var add = Find("Добавить файл…");
            var delete = Find("Убрать из списка");
            var mark = Find("Отметить как подписанный PDF");
            var primary = Find("Сделать основным PDF");
            var unmark = Find("Снять отметку");
            Button[] writes = [add, delete, mark, primary, unmark];

            grid.SelectedItem = rows[1];
            Paint(window);
            Need(add.IsEnabled && delete.IsEnabled && mark.IsEnabled && primary.IsEnabled && !unmark.IsEnabled,
                "active unsigned row controls were not admitted");
            grid.SelectedItem = rows[0];
            Paint(window);
            Need(add.IsEnabled && delete.IsEnabled && !mark.IsEnabled && !primary.IsEnabled && unmark.IsEnabled,
                "active signed row controls were not admitted");
            if (!scoped)
            {
                legacyWrite = false;
                Paint(window);
                Need(writes.All(button => !button.IsEnabled) && Find("Открыть").IsEnabled,
                    "legacy read owner incorrectly grants write permission");
                legacyWrite = true;
            }

            // The shell owner changes without replacing this still-detached
            // modal's local flags/basis. The same events must refuse, even if queued earlier.
            readOwner = false;
            Paint(window);
            Need(writes.All(button => !button.IsEnabled), "revoked owner exposes mutation commands");
            Need(!(bool)typeof(AttachmentWindow).GetField("_ownerRevoked", Members)!.GetValue(window)!,
                "test did not exercise external owner revocation");
            var count = Application.Current.Windows.Count;
            foreach (var button in writes) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            grid.SelectedItem = rows[1];
            Paint(window);
            Need(writes.All(button => !button.IsEnabled), "revoked owner exposes unsigned role commands");
            foreach (var button in writes) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Need(Application.Current.Windows.Count == count &&
                !(bool)typeof(AttachmentWindow).GetField("_loading", Members)!.GetValue(window)! &&
                typeof(AttachmentWindow).GetField("_pendingWrite", Members)!.GetValue(window) is null,
                "stale mutation event started an operation");
            Console.WriteLine("PASS ATTACHMENT_MUTATION_OWNER " + (scoped ? "scoped" : "legacy") +
                " current signed/unsigned controls; revoked 10 forced clicks refused");

            // A valid active adapter can already exist when a worker returns
            // to the dispatcher. Do not lose that original proof or acquire a
            // queue ticket after route revocation; no current writer is executed here.
            Set(window, "_loading", true);
            Task guarded;
            if (scoped)
            {
                var session = (Guid)typeof(AttachmentWindow).GetField("_writeSession", Members)!.GetValue(window)!;
                var command = SqlAttachmentMetadataCommand.CreateDelete(connection, nonce, active, [signed.Id], Guid.NewGuid(), session);
                guarded = (Task)typeof(AttachmentWindow).GetMethod("SubmitScopedAsync", Members)!.Invoke(window,
                    [active, command.Intent, command, Array.Empty<SqlServerAttachments.NewFile>()])!;
                Need(guarded.IsCompleted, "revoked scoped admission entered async queue");
            }
            else
            {
                guarded = (Task)typeof(AttachmentWindow).GetMethod("RequireLegacyAdmissionAsync", Members)!.Invoke(window, null)!;
                Program.PumpUntil(() => guarded.IsCompleted, "legacy mutation owner dispatcher gate");
            }
            bool refused = false;
            try { guarded.GetAwaiter().GetResult(); }
            catch (InvalidOperationException ex)
            {
                refused = ex.Message == (scoped ? "Карточка вложений изменилась." :
                    "Контекст вложений изменился. Откройте окно заново.");
            }
            Need(refused && typeof(AttachmentWindow).GetField("_pendingWrite", Members)!.GetValue(window) is null,
                "revoked late mutation did not refuse pre-queue");
            Console.WriteLine("PASS ATTACHMENT_MUTATION_OWNER " + (scoped ? "scoped" : "legacy") +
                " late worker exact gate refused, pending empty");
        }
        finally { Set(window, "_loading", false); window.Close(); }
    }

    internal static void Run()
    {
        var epoch = Guid.NewGuid();
        var launch = new SqlWriteFeedCursor(epoch, 10, 2, 1);
        var observed = new SqlWriteFeedCursor(epoch, 15, 2, 1);
        var partial = new SqlWriteFeedCursor(epoch, 15, 2, 1, 25, 16, Guid.NewGuid());
        var nonce = Guid.NewGuid().ToString("N");
        var instance = Guid.NewGuid().ToString("N")[..8];
        var connection = $@"Server=(localdb)\GmcSqlConcur_{instance};Database=GmcSmetaPilot_SqlConcur_{nonce[..12]};Integrated Security=True";
        var folder = @"\\s1-fixture.invalid\never-open";
        var entry = new SqlServerAttachments.Entry(41, "signed.pdf", @"\\s1-fixture.invalid\never-open\signed.pdf",
            12, "synthetic", DateTime.UnixEpoch, "", "signed_contract", true);
        var basis = new SqlServerAttachments.ScopedSnapshot(11, 7, folder, true, [entry], observed);
        var scopeRead = true;
        var window = new AttachmentWindow(connection, 11, "Synthetic", true, nonce, 7, launch,
            readAdmission: () => scopeRead);
        try
        {
            Set(window, "_scopedObservedCursor", observed);
            Set(window, "_scopedBasis", basis);
            Paint(window);
            Need(!Descendants<Button>(window).Single(b => Equals(b.Content, "Добавить файл…")).IsEnabled,
                "archived comparison unexpectedly writable");
            AssertState(window, true, observed, "archived current read-only");
            CheckSelectedRowCurrent(window, entry, "scoped archived read-only");
            scopeRead = false;
            AssertState(window, false, null, "external scoped read owner expired");
            scopeRead = true;

            Set(window, "_loading", true);
            AssertState(window, false, null, "loading/delayed click refused");
            Set(window, "_loading", false);
            Set(window, "_scopedBasis", null);
            AssertState(window, true, observed, "failed refresh reuses accepted floor");

            Set(window, "_scopedBasis", basis with { Cursor = launch });
            AssertState(window, true, observed, "older basis cannot downgrade accepted floor");
            Set(window, "_scopedBasis", basis with { ObjectId = 8 });
            AssertState(window, false, null, "other owner refused");
            Set(window, "_scopedBasis", basis);
            Set(window, "_scopedObservedCursor", partial);
            AssertState(window, false, null, "partial observation refused");
            Set(window, "_scopedObservedCursor", new SqlWriteFeedCursor(Guid.NewGuid(), 15, 2, 1));
            AssertState(window, false, null, "different generation refused");
            Set(window, "_scopedObservedCursor", observed);

            var session = Guid.NewGuid();
            var active = basis with { Archived = false };
            var deletion = SqlAttachmentMetadataCommand.CreateDelete(connection, nonce, active, [entry.Id], Guid.NewGuid(), session);
            var pendingType = typeof(AttachmentWindow).GetNestedType("PendingAttachmentWrite", BindingFlags.NonPublic)!;
            var pending = Activator.CreateInstance(pendingType, Members | BindingFlags.Public, null,
                [SqlWriteExecutor.Prepare(deletion.Intent, deletion), Array.Empty<SqlServerAttachments.NewFile>(),
                 new AttachmentReadbackOwner(active.ContractId, active.ObjectId, active.Cursor), null], null)!;
            Set(window, "_pendingWrite", pending);
            AssertState(window, false, null, "unconfirmed write retained; re-entry refused");
            Set(window, "_pendingWrite", null);

            Set(window, "_openedObjectId", null);
            AssertState(window, false, null, "no admitted owner refused");
            Set(window, "_openedObjectId", 7L);
            Set(window, "_ownerRevoked", true);
            AssertState(window, false, null, "revoked owner refused");
            Set(window, "_ownerRevoked", false);
            Set(window, "_closed", true);
            AssertState(window, false, null, "closed owner refused");
        }
        finally
        {
            Set(window, "_pendingWrite", null);
            Set(window, "_loading", false);
            window.Close();
        }
        var viewerRead = true;
        var viewer = new AttachmentWindow("invalid legacy read-only target", 11, "Synthetic", true, null,
            legacyAdmission: () => false, readAdmission: () => viewerRead);
        try
        {
            AssertState(viewer, true, null, "legacy viewer remains available without write admission");
            CheckSelectedRowCurrent(viewer, entry, "legacy read-only");
            Set(viewer, "_loading", true);
            AssertState(viewer, false, null, "legacy busy re-entry refused");
            Set(viewer, "_loading", false);
            var row = new AttachmentRow { Id=41, Name="probe.pdf", Path="relative-probe.pdf", Role="signed_contract", IsPrimary=true };
            var rows = new[] { row };
            Set(viewer,"_rows",rows);
            var grid = (DataGrid)typeof(AttachmentWindow).GetField("_grid", Members)!.GetValue(viewer)!;
            grid.ItemsSource=rows;
            grid.SelectedItem=row;
            Paint(viewer);
            var open=Descendants<Button>(viewer).Single(b=>Equals(b.Content,"Открыть"));
            Need(open.IsEnabled && !Descendants<Button>(viewer).Single(b=>Equals(b.Content,"Добавить файл…")).IsEnabled,
                "valid legacy viewer read permission conflated with write refusal");
            viewerRead=false;
            AssertState(viewer,false,null,"legacy external read owner expired");
            Need(!open.IsEnabled,"expired owner can still open selected file");
            var count=Application.Current.Windows.Count;
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Need(Application.Current.Windows.Count==count &&
                typeof(AttachmentWindow).GetField("_openCancellation",Members)!.GetValue(viewer) is null,
                "stale Open event started file validation or another window");
            Console.WriteLine("PASS ATTACHMENT_PICKER legacy valid read-only Open available; stale forced Open refused before file validation");
        }
        finally { Set(viewer, "_loading", false); viewer.Close(); }
        Console.WriteLine("ATTACHMENT_PICKER_RESULT 15/15 picker states plus selected-file read-owner guard; no SQL or file operations");
        MutationOwner(connection, nonce, basis with { Archived = false }, scoped: true);
        MutationOwner(connection, nonce, basis with { Archived = false }, scoped: false);
        Console.WriteLine("ATTACHMENT_MUTATION_OWNER_RESULT 4/4 scoped/legacy actual stale buttons and late refusal; no SQL or file operations");
        Console.WriteLine("ATTACHMENT_CURRENT_ROW_RESULT 2/2 current/old/fresh actual Open, no stale busy or file validation");
    }
}
