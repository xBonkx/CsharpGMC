using System.Windows;
using GmcSmeta.Core;

namespace GmcSmeta.App;

public partial class App
{
    private readonly ApplicationErrorJournal _errorJournal;

    public App() => _errorJournal = new ApplicationErrorJournal(this,
        new CrashJournal(typeof(App).Assembly.GetName().Version?.ToString() ?? "unknown"));

    internal static void RecordKsReadFailure(CrashOrigin phase, Exception error)
    {
        if (Current is App app) app._errorJournal.RecordHandledRead(phase, error);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _errorJournal.Dispose();
        base.OnExit(e);
    }
}
