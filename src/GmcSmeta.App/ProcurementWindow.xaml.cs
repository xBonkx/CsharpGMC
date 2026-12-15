using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Standalone compatibility host; the same live module is also used in the contract tabs.</summary>
public partial class ProcurementWindow : Window
{
    public ProcurementWindow(string connectionString, int contractId, string title)
        : this(connectionString, contractId, title, null) { }

    internal ProcurementWindow(string connectionString, int contractId, string title, string? scopedNonce, SqlWriteFeedCursor? displayed = null,
        Func<bool>? legacyAdmission = null)
    {
        InitializeComponent();
        var pane = new ProcurementPane(connectionString, contractId, title, scopedNonce, displayed, legacyAdmission);
        InlinePaneHost.Content = pane;
        if (scopedNonce is not null)
            ReferenceWindowOperation.ProtectOwnerCloseWhile(this, () => pane.HasPendingScopedBuyOutcome);
    }
}
