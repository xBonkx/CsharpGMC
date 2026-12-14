using System.ComponentModel;
using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

public partial class ContractActsWorkspace
{
    private string? _ownedKs2Nonce;
    private Window? _ownedKs2Host;

    // This is the explicitly admitted owned schema32 mode only. It must not
    // mount the legacy overview, settings, or progress readers alongside KS2.
    internal void BindOwnedKs2(string connection, string nonce, int contractId, string title)
    {
        SqlWriteClientAdmission.RequireOwnedFixtureTarget(connection, nonce);
        if (contractId <= 0) throw new ArgumentOutOfRangeException(nameof(contractId));
        if (_bound)
        {
            if (_ownedKs2Nonce != nonce || _contractId != contractId || _connectionString != connection)
                throw new InvalidOperationException("Контекст КС-2 изменился. Откройте договор заново.");
            EmbeddedEditor.RefreshOnTabReturn();
            return;
        }

        _ownedKs2Nonce = nonce;
        _bound = true;
        _connectionString = connection;
        _contractId = contractId;
        _title = title;
        ModeBarPanel.Visibility = Visibility.Collapsed;
        ListToggleApply(true, save: false);
        ShowMode("acts");
        EmbeddedEditor.ShowActSelector(true);
        EmbeddedEditor.ShowListToggle(false);
        Loaded += (_, _) => AttachOwnedKs2CloseGuard();
        Unloaded += (_, _) => DetachOwnedKs2CloseGuard();
        AttachOwnedKs2CloseGuard();

        // The editor obtains its own authoritative Snapshot and verified
        // cursor before exposing writes; no revision is synthesized here.
        _ = EmbeddedEditor.BindOwnedSchema32EditableAsync(connection, nonce, contractId, title, 0);
    }

    private void EnsureOwnedKs3(string nonce)
    {
        var overview = AllContractActsWindow.CreateOwnedSchema32(_connectionString, nonce, _contractId, _title);
        overview.OwnedNavigationOnly = true;
        overview.CanReadOverview = () => ReferenceEquals(_allActs, overview) && IsLoaded && IsVisible &&
            ActsPage.IsVisible && !_creatingAct && !_treeCommandPending;
        overview.CanNavigate = () => ReferenceEquals(_allActs, overview) && IsLoaded && IsVisible &&
            ActsPage.IsVisible && !_creatingAct && !_treeCommandPending && EmbeddedEditor.CanNavigateWorkspace;
        overview.CanMutate = () => false;
        overview.OpenOwnedReadOnlyAct = target => OpenOwnedLinkedKs2(overview, target);
        overview.ReportRequested += (_, report) =>
        {
            bool CurrentHost() => ReferenceEquals(_allActs, overview) && IsLoaded && IsVisible &&
                ActsPage.IsVisible && _ownedKs2Nonce == nonce;
            var cursor = overview.ScopedOverviewCursor;
            if (!CurrentHost() || !report.IsScopedReadOnly || cursor is null ||
                !EmbeddedEditor.TryCommitWorkspaceNavigation() || !CurrentHost() ||
                !ReferenceEquals(cursor, overview.ScopedOverviewCursor))
            {
                report.Dispose();
                return;
            }

            var popup = CreateOwnedKsWindow("КС-3 · только просмотр", report);
            popup.Closed += (_, _) => report.Dispose();
            popup.Show();
        };
        _allActs = overview;
        AllActsHost.Content = overview;
    }

    private bool OpenOwnedLinkedKs2(AllContractActsWindow overview, AllContractActsWindow.OwnedReadOnlyActTarget target)
    {
        bool StaleTarget() => !ReferenceEquals(_allActs, overview) || !IsLoaded || !IsVisible ||
            !ActsPage.IsVisible ||
            target.Nonce != _ownedKs2Nonce || target.Connection != _connectionString ||
            target.OverviewDocumentId != _contractId || target.Act.ContractId <= 0 ||
            target.Act.ContractId > int.MaxValue ||
            !ReferenceEquals(target.Cursor, overview.ScopedOverviewCursor);
        if (StaleTarget() || !EmbeddedEditor.TryCommitWorkspaceNavigation() || StaleTarget()) return false;
        var editor = new ActsEditorView();
        editor.ShowActSelector(false);
        editor.ShowListToggle(false);
        var popup = CreateOwnedKsWindow("КС-2 · только просмотр", editor);
        RoutedEventHandler? load = null;
        load = async (_, _) =>
        {
            popup.Loaded -= load;
            try
            {
                await editor.BindOwnedLinkedSchema32ReadOnlyAsync(target.Connection, target.Nonce,
                    target.OverviewDocumentId, target.AgreementId, checked((int)target.Act.ContractId),
                    target.Act.SourceName, target.Act.Id, target.Cursor);
            }
            catch (Exception ex)
            {
                if (popup.IsLoaded) popup.Title = "Не удалось открыть КС-2: " + ex.Message;
            }
        };
        popup.Loaded += load;
        popup.Closed += (_, _) => popup.Content = null;
        popup.Show();
        return true;
    }

    private Window CreateOwnedKsWindow(string title, object content) => new()
    {
        Owner = Window.GetWindow(this),
        Title = title,
        Content = content,
        Width = 1080,
        Height = 760,
        ShowInTaskbar = false
    };

    private void AttachOwnedKs2CloseGuard()
    {
        var host = Window.GetWindow(this);
        if (ReferenceEquals(host, _ownedKs2Host)) return;
        DetachOwnedKs2CloseGuard();
        _ownedKs2Host = host;
        if (host is not null) host.Closing += GuardOwnedKs2Close;
    }

    private void DetachOwnedKs2CloseGuard()
    {
        if (_ownedKs2Host is { } host) host.Closing -= GuardOwnedKs2Close;
        _ownedKs2Host = null;
    }

    private void GuardOwnedKs2Close(object? sender, CancelEventArgs args)
    {
        if (!EmbeddedEditor.HasPendingOwnedKs2Outcome) return;
        args.Cancel = true;
        EmbeddedEditor.ReportPendingOwnedKs2Close();
    }
}

public partial class ActsEditorView
{
    internal bool HasPendingOwnedKs2Outcome =>
        _scopedReadNonce is not null && (ActWritePending || _scopedPending is not null);

    internal void ReportPendingOwnedKs2Close() =>
        SetStatus("Сначала завершите сверку записи КС-2.", true);
}
