using System.Collections.Immutable;

namespace Bluehands.StructuralDiff;

/// <summary>Runtime options for generated comparisons.</summary>
/// <param name="pathsToIgnore">Exact paths at which comparison stops, including all descendants.</param>
public sealed class DiffSettings(IEnumerable<PropertyPath>? pathsToIgnore = null)
{
    /// <summary>Exact paths at which comparison stops, including all descendants.</summary>
    public ImmutableHashSet<PropertyPath> PathsToIgnore { get; } = pathsToIgnore?.ToImmutableHashSet() ?? [];

    /// <summary>Called when a comparison falls back to a less precise strategy because of the data (see <see cref="DiffFallback"/>). Exceptions thrown by the callback propagate to the caller. Without a callback, fallbacks are silent.</summary>
    public Action<DiffFallback>? OnFallback { get; init; }

    Lazy<IgnoreNode?>? _ignoreRoot;

    internal IgnoreNode? IgnoreRoot => PathsToIgnore.IsEmpty ? null
        : (_ignoreRoot ?? Interlocked.CompareExchange(ref _ignoreRoot, new(() => IgnoreNode.Build(PathsToIgnore)), null) ?? _ignoreRoot).Value;
}
