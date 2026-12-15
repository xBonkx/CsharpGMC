using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;

namespace GmcSmeta.App;

/// <summary>One UI-owned operation through the SQL receipt and readback.
/// Disable only the content, not the owner Window needed by modal prompts.</summary>
internal sealed class ReferenceWindowOperation
{
    internal bool IsBusy { get; private set; }

    internal IDisposable? TryEnter(Window owner)
    {
        owner.Dispatcher.VerifyAccess();
        if (IsBusy || owner.Content is not UIElement content) return null;
        var wasEnabled = content.IsEnabled;
        IsBusy = true;
        content.IsEnabled = false;
        return new Lease(this, content, wasEnabled);
    }

    // WPF ignores cancellation of an owned window's Closing event when an
    // ancestor closes. Protect that same pending owner on every ancestor,
    // without keeping settled or closed dialogs alive.
    internal static void ProtectOwnerCloseWhile(Window window, Func<bool> pending, Action? blocked = null)
    {
        window.Dispatcher.VerifyAccess();
        var owners = new List<Window>();
        void Guard(object? sender, CancelEventArgs e)
        {
            if (!pending()) return;
            e.Cancel = true;
            blocked?.Invoke();
        }
        void Attach(object sender, RoutedEventArgs e)
        {
            window.Loaded -= Attach;
            for (var owner = window.Owner; owner is not null; owner = owner.Owner)
            {
                owners.Add(owner);
                owner.Closing += Guard;
            }
        }
        void Detach(object? sender, EventArgs e)
        {
            window.Loaded -= Attach;
            window.Closed -= Detach;
            foreach (var owner in owners) owner.Closing -= Guard;
            owners.Clear();
        }
        window.Loaded += Attach;
        window.Closed += Detach;
    }

    private sealed class Lease(ReferenceWindowOperation operation, UIElement content, bool wasEnabled) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            content.Dispatcher.VerifyAccess();
            operation.IsBusy = false;
            content.IsEnabled = wasEnabled;
        }
    }
}
