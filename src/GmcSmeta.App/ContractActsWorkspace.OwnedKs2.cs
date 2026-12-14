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
        ListToggleApply(false, save: false);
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
