using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace GmcSmeta.App.Checks;

internal static class ControlVisualStates
{
    internal static void MountFocusVisual(AdornerLayer layer, FrameworkElement control)
    {
        var template = (ControlTemplate)((Style)control.FocusVisualStyle).Setters.OfType<Setter>()
            .First(setter => setter.Property == Control.TemplateProperty).Value;
        layer.Add(new FrameAdorner(control, new Control { Template = template, IsTabStop = false, Focusable = false, IsHitTestVisible = false }));
    }

    /// <summary>Lays a focus visual out over its element exactly like the framework adorner does.</summary>
    private sealed class FrameAdorner(UIElement adorned, UIElement child) : Adorner(adorned)
    {
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => child;
        protected override Size MeasureOverride(Size availableSize)
        {
            child.Measure(availableSize);
            return AdornedElement.RenderSize;
        }
        protected override Size ArrangeOverride(Size finalSize)
        {
            child.Arrange(new Rect(finalSize));
            return finalSize;
        }
    }

    internal static void Force(FrameworkElement element, string keyName, object value)
    {
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var field = typeof(UIElement).GetField(keyName, flags) ?? typeof(ButtonBase).GetField(keyName, flags)
            ?? throw new MissingFieldException(keyName);
        element.SetValue((DependencyPropertyKey)field.GetValue(null)!, value);
    }

    /// <summary>The frame WPF draws after keyboard traversal; the parameterless method reads the focus.</summary>
    internal static void ShowFocusVisual(FrameworkElement element)
    {
        if (!element.IsKeyboardFocused) throw new InvalidOperationException("Focus visual needs keyboard focus: " + element.Name);
        typeof(KeyboardNavigation).GetMethod("ShowFocusVisual", BindingFlags.Static | BindingFlags.NonPublic)
            ?.Invoke(null, null);
    }

}
