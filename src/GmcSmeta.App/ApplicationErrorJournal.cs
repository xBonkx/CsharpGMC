using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using GmcSmeta.Core;

namespace GmcSmeta.App;

/// <summary>Observe unhandled failures; never mark them handled or retry database work.</summary>
internal sealed class ApplicationErrorJournal : IDisposable
{
    private readonly Application _app;
    private readonly CrashJournal _journal;

    internal ApplicationErrorJournal(Application app, CrashJournal journal)
    {
        _app = app;
        _journal = journal;
        _app.DispatcherUnhandledException += OnDispatcher;
        AppDomain.CurrentDomain.UnhandledException += OnDomain;
        TaskScheduler.UnobservedTaskException += OnTask;
    }

    private void OnDispatcher(object sender, DispatcherUnhandledExceptionEventArgs args) =>
        _journal.Record(CrashOrigin.Dispatcher, args.Exception, terminating: true);

    private void OnDomain(object sender, UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception error)
            _journal.Record(CrashOrigin.AppDomain, error, args.IsTerminating);
    }

    private void OnTask(object? sender, UnobservedTaskExceptionEventArgs args) =>
        _journal.Record(CrashOrigin.UnobservedTask, args.Exception, terminating: false);

    internal void RecordHandledRead(CrashOrigin phase, Exception error) =>
        _journal.Record(phase, error, terminating: false);

    public void Dispose()
    {
        _app.DispatcherUnhandledException -= OnDispatcher;
        AppDomain.CurrentDomain.UnhandledException -= OnDomain;
        TaskScheduler.UnobservedTaskException -= OnTask;
    }
}
