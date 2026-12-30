namespace GmcSmeta.App;

public partial class MainWindow
{
    // Menu wiring is separate: only offer this view in the strict shell.
    // The creation button additionally requires its reviewed server adapter.
    private void OpenScopedSupplierDirectory()
    {
        if (_sqlConnectionString is not { } connection || ScopedShellNonce is not { } nonce) return;
        bool Current()=>!_startupClosed && connection==_sqlConnectionString && nonce==ScopedShellNonce;
        var displayed=RequireScopedShellCursor();
        var dialog=new SupplierDirectoryWindow(connection,nonce,displayed,()=>Current()?ScopedShellCursor:null) { Owner=this };
        dialog.ShowDialog();
    }
}
