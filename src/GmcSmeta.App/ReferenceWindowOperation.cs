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
    // without retaining closed dialogs in their ancestor's handlers.
    internal static void ProtectOwnerCloseWhile(Window window, Func<bool> pending)
    {
        window.Dispatcher.VerifyAccess();
        IDisposable? ancestors = null;
        void Guard(object? sender, CancelEventArgs e)
        {
            if (pending()) e.Cancel = true;
        }
        void Attach(object sender, RoutedEventArgs e)
        {
            window.Loaded -= Attach;
            ancestors ??= ProtectAncestorClose(window, Guard);
        }
        void Detach(object? sender, EventArgs e)
        {
            window.Loaded -= Attach;
            window.Closed -= Detach;
            ancestors?.Dispose();
            ancestors = null;
        }
        window.Closed += Detach;
        if (window.IsLoaded) ancestors = ProtectAncestorClose(window, Guard);
        else window.Loaded += Attach;
    }

    // A fixed embedded host can lease its own subscription and every
    // ancestor together; standalone dialogs may already guard their own close.
    internal static IDisposable ProtectAncestorClose(Window window, CancelEventHandler guard,
        bool includeWindow = false)
    {
        window.Dispatcher.VerifyAccess();
        var lease = new AncestorCloseLease(guard);
        lease.Include(includeWindow ? window : window.Owner);
        return lease;
    }

    internal sealed class AncestorCloseLease(CancelEventHandler guard) : IDisposable
    {
        private readonly HashSet<Window> owners = new();

        internal void Include(Window? window)
        {
            for (var owner = window; owner is not null; owner = owner.Owner)
                if (owners.Add(owner)) owner.Closing += guard;
        }

        public void Dispose()
        {
            foreach (var owner in owners) owner.Closing -= guard;
            owners.Clear();
        }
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
