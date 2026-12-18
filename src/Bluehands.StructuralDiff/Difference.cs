using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Bluehands.StructuralDiff;

/// <summary>Describes how a value differs between the old and the new model.</summary>
public enum DifferenceKind
{
    /// <summary>A value changed, including transitions to or from null and runtime-type changes.</summary>
    Changed,

    /// <summary>A dictionary entry, collection item or set element exists only in the new value.</summary>
    Added,

    /// <summary>A dictionary entry, collection item or set element exists only in the old value.</summary>
    Removed
}

/// <summary>Returns the key to use in a rewritten path.</summary>
/// <param name="parent">The original (not rewritten) path up to the key.</param>
/// <param name="key">The original key.</param>
/// <returns>The new key, not null. Return <paramref name="key"/> to keep it.</returns>
public delegate object PathKeyMapper(PropertyPath parent, object key);

/// <summary>Post-processing helpers for diff results.</summary>
public static class DifferenceExtensions
{
    /// <summary>
    /// Rewrites keys in the paths of <paramref name="differences"/> (see <see cref="PropertyPath.MapKeys"/>).
    /// Returns the same array if no path changes; a default array is returned as is.
    /// Ignore paths in <see cref="DiffSettings"/> are unaffected. Mapped keys may collide; that is the caller's responsibility.
    /// </summary>
    public static ImmutableArray<Difference> MapKeys(this ImmutableArray<Difference> differences, PathKeyMapper map)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (differences.IsDefault) return differences;
        Difference[]? result = null;
        for (var i = 0; i < differences.Length; i++)
        {
            var difference = differences[i];
            var path = difference.PropertyPath.MapKeys(map);
            if (ReferenceEquals(path, difference.PropertyPath)) continue;
            result ??= differences.ToArray();
            result[i] = difference with { PropertyPath = path };
        }
        return result is null ? differences : ImmutableCollectionsMarshal.AsImmutableArray(result);
    }
}

/// <summary>A single difference at <paramref name="PropertyPath"/>. Values are references to the compared models, not snapshots.</summary>
/// <param name="PropertyPath">Location of the difference, relative to the compared root.</param>
/// <param name="OldValue">The old value; null for <see cref="DifferenceKind.Added"/>.</param>
/// <param name="NewValue">The new value; null for <see cref="DifferenceKind.Removed"/>.</param>
/// <param name="Kind">Whether the value changed or a collection member was added or removed.</param>
public sealed record Difference(PropertyPath PropertyPath, object? OldValue, object? NewValue, DifferenceKind Kind = DifferenceKind.Changed)
{
    /// <summary>Creates a <see cref="DifferenceKind.Changed"/> difference.</summary>
    public static Difference Changed(PropertyPath path, object? oldValue, object? newValue) => new(path, oldValue, newValue);

    /// <summary>Creates a <see cref="DifferenceKind.Added"/> difference for a collection member.</summary>
    public static Difference Added(PropertyPath path, object? value) => new(path, null, value, DifferenceKind.Added);

    /// <summary>Creates a <see cref="DifferenceKind.Removed"/> difference for a collection member.</summary>
    public static Difference Removed(PropertyPath path, object? value) => new(path, value, null, DifferenceKind.Removed);
}
