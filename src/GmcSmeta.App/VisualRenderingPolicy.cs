using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GmcSmeta.App;

/// <summary>Apply shared rendering defaults to dynamic and XAML-created roots, without replacing
/// local bindings or deliberate style exceptions (e.g. Ideal/Grayscale popup text).</summary>
internal static class VisualRenderingPolicy
{
    private static bool _installed;

    internal static void Install()
    {
        if (_installed) return;
        _installed = true;

        // Windows and embedded UserControls are separate layout roots: UseLayoutRounding and
        // SnapsToDevicePixels are not inherited, so both root kinds must receive the policy.
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnRootLoaded));
        EventManager.RegisterClassHandler(typeof(UserControl), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnRootLoaded));
    }

    private static void OnRootLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement root && ReferenceEquals(args.OriginalSource, root))
            Apply(root);
    }

    internal static void Apply(FrameworkElement root)
    {
        // A Window is the inheritance root: inherited values there can only come from app
        // resources, so the shared defaults may replace them. An embedded UserControl may
        // inherit a deliberate Ideal/Grayscale exception from its host window, which must win.
        var replaceInherited = root is not UserControl;
        Default(root, FrameworkElement.UseLayoutRoundingProperty, true, replaceInherited);
        Default(root, UIElement.SnapsToDevicePixelsProperty, true, replaceInherited);
        Default(root, TextOptions.TextFormattingModeProperty, TextFormattingMode.Display, replaceInherited);
        Default(root, TextOptions.TextRenderingModeProperty, TextRenderingMode.ClearType, replaceInherited);
    }

    private static void Default(DependencyObject target, DependencyProperty property, object value,
        bool replaceInherited)
    {
        var source = DependencyPropertyHelper.GetValueSource(target, property);
        var take = source.BaseValueSource is BaseValueSource.Default ||
            (replaceInherited && source.BaseValueSource is BaseValueSource.Inherited);
        if (!source.IsExpression && !source.IsAnimated && take)
            target.SetCurrentValue(property, value);
    }
}
