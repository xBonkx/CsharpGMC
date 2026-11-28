using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace GmcSmeta.App;

/// <summary>Opt-in maximum size on the actual monitor, shared by XAML and code-created windows.
/// Keep intentional minimums and caller maximums; do not constrain native maximization.
/// MainWindow deliberately does not opt in.</summary>
public static class WindowWorkArea
{
    private static readonly ConditionalWeakTable<Window, Bounds> Attached = new();

    public static readonly DependencyProperty FitProperty = DependencyProperty.RegisterAttached(
        "Fit", typeof(bool), typeof(WindowWorkArea), new PropertyMetadata(false, OnFitChanged));

    public static bool GetFit(DependencyObject target) => (bool)target.GetValue(FitProperty);
    public static void SetFit(DependencyObject target, bool value) => target.SetValue(FitProperty, value);

    private static void OnFitChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not Window window) return;
        if (e.NewValue is true)
        {
            if (Attached.TryGetValue(window, out _)) return;
            var bounds = new Bounds(window);
            Attached.Add(window, bounds);
            bounds.Attach();
        }
        else if (Attached.TryGetValue(window, out var old))
        {
            old.Detach(restore: true);
            Attached.Remove(window);
        }
    }

    // Code-created windows that do not use the shared chrome still receive
    // normal-window bounds once loaded. Explicit XAML opt-ins attach earlier.
    internal static void Install()
    {
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, e) =>
            {
                if (sender is Window window && window is not MainWindow &&
                    ReferenceEquals(e.OriginalSource, window) && !GetFit(window))
                    SetFit(window, true);
            }));
    }

    internal static double Cap(double minimum, double requested, double available) =>
        Math.Max(minimum, Math.Min(requested, available));

    private sealed class Bounds(Window window)
    {
        private double requestedHeight = window.MaxHeight, requestedWidth = window.MaxWidth;
        private double lastHeight = window.MaxHeight, lastWidth = window.MaxWidth;
        private bool fitting, detached, queued;

        internal void Attach()
        {
            window.SourceInitialized += Changed;
            window.Loaded += Loaded;
            window.LocationChanged += Changed;
            window.DpiChanged += DpiChanged;
            window.StateChanged += Changed;
            window.Closed += Closed;
            // Do not clamp an unshown window against the wrong monitor. The
            // XAML/constructor may still set local maximums and minimums.
            if (PresentationSource.FromVisual(window) is HwndSource) Fit();
        }

        private void Loaded(object sender, RoutedEventArgs e) => Fit();
        private void Changed(object? sender, EventArgs e) => Fit();
        private void DpiChanged(object sender, DpiChangedEventArgs e)
        {
            if (queued || detached) return;
            queued = true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                queued = false;
                Fit();
            }));
        }
        private void Closed(object? sender, EventArgs e)
        {
            Detach(restore: false);
            Attached.Remove(window);
        }

        private void ReadRequested()
        {
            if (window.MaxHeight != lastHeight) requestedHeight = window.MaxHeight;
            if (window.MaxWidth != lastWidth) requestedWidth = window.MaxWidth;
        }

        private void Fit()
        {
            if (fitting || detached || window.WindowState == WindowState.Minimized ||
                PresentationSource.FromVisual(window) is not HwndSource) return;
            ReadRequested();
            var workArea = DynamicFormLayout.WorkAreaFor(window);
            var maxHeight = window.WindowState == WindowState.Maximized
                ? Math.Max(window.MinHeight, requestedHeight) : Cap(window.MinHeight, requestedHeight, workArea.Height);
            var maxWidth = window.WindowState == WindowState.Maximized
                ? Math.Max(window.MinWidth, requestedWidth) : Cap(window.MinWidth, requestedWidth, workArea.Width);
            Apply(maxHeight, maxWidth);
        }

        private void Apply(double height, double width)
        {
            fitting = true;
            try
            {
                if (window.MaxHeight != height)
                    window.SetCurrentValue(FrameworkElement.MaxHeightProperty, height);
                if (window.MaxWidth != width)
                    window.SetCurrentValue(FrameworkElement.MaxWidthProperty, width);
                lastHeight = height;
                lastWidth = width;
            }
            finally { fitting = false; }
        }

        internal void Detach(bool restore)
        {
            if (detached) return;
            detached = true;
            window.SourceInitialized -= Changed;
            window.Loaded -= Loaded;
            window.LocationChanged -= Changed;
            window.DpiChanged -= DpiChanged;
            window.StateChanged -= Changed;
            window.Closed -= Closed;
            if (restore)
            {
                ReadRequested();
                Apply(requestedHeight, requestedWidth);
            }
        }
    }
}
