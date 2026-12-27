using System.Buffers;
using System.Reflection;

namespace GmcSmeta.App;

/// <summary>Apply a detached presentation to a live row, preserving bindings.
/// The caller owns identity, snapshot freshness and the allowed property list.</summary>
internal static class GridPresentationPatch
{
    internal static void Apply<T>(T current, T next, PropertyInfo[] properties,
        Action<string> notify, Action? beforeSet = null, PropertyInfo? changedCanonicalProperty = null) where T : class
    {
        if (ReferenceEquals(current, next)) return;
        // A refresh may patch thousands of rows. Borrow only for this call:
        // a synchronous notification may re-enter, and boxed values must not
        // survive in the shared buffer after success or a callback failure.
        var before = ArrayPool<object?>.Shared.Rent(properties.Length);
        try
        {
            for (var i = 0; i < properties.Length; i++)
                before[i] = properties[i].GetValue(current);
            beforeSet?.Invoke();
            for (var i = 0; i < properties.Length; i++)
            {
                var property = properties[i];
                if (property.SetMethod?.IsPublic != true) continue;
                var value = property.GetValue(next);
                // Equal member-ID order preserves both the binding and the write targets.
                if (value is long[] ids && before[i] is long[] oldIds && oldIds.AsSpan().SequenceEqual(ids)) continue;
                // A caller can prove one canonical backing changed even when
                // a live preview masks it as the incoming display value. Set
                // that property once, but still notify only effective changes.
                if (!Equals(before[i], value) || ReferenceEquals(changedCanonicalProperty, property))
                    property.SetValue(current, value);
            }
            // Derived properties are compared after every setter and parent update.
            for (var i = 0; i < properties.Length; i++)
                if (!Equals(before[i], properties[i].GetValue(current))) notify(properties[i].Name);
        }
        finally
        {
            ArrayPool<object?>.Shared.Return(before, clearArray: true);
        }
    }
}
