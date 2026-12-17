using System.Windows;
using GmcSmeta.Core.Db;

namespace GmcSmeta.App;

/// <summary>Standalone compatibility host; the same live module is also used in the contract tabs.</summary>
public partial class ProcurementWindow : Window
{
    public ProcurementWindow(string connectionString, int contractId, string title)
        : this(connectionString, contractId, title, null) { }

    internal ProcurementWindow(string connectionString, int contractId, string title, string? scopedNonce, SqlWriteFeedCursor? displayed = null,
        Func<bool>? legacyAdmission = null, int reportObjectId = 0, Func<SqlWriteFeedCursor?>? scopedReportOwner = null)
    {
        InitializeComponent();
        var pane = new ProcurementPane(connectionString, contractId, title, scopedNonce, displayed, legacyAdmission,
            reportObjectId, scopedReportOwner);
        InlinePaneHost.Content = pane;
        // Both the standalone host and its owner chain must retain the
        // live editor until its input and any write/readback are settled.
        Closing += (_, e) => { if (!pane.TryAllowStandaloneClose()) e.Cancel = true; };
        ReferenceWindowOperation.ProtectOwnerCloseWhile(this, () => !pane.TryAllowStandaloneClose());
    }
}
