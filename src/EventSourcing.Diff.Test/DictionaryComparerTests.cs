using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;

namespace EventSourcing.Diff.Test;

public class DictionaryComparerTests
{
    static readonly DiffWalk<int> Walk = (o, n, c) => { if (o != n) c.Changed(o, n); };
    static readonly PropertyPath Entries = PropertyPath.Empty.Push("Entries");

    static ImmutableArray<Difference> Diff(Dictionary<string, int> o, Dictionary<string, int> n) =>
        DiffCollector.Collect(o, n, Entries, null, (a, b, c) => c.Dictionary(a, b, Walk));

    static ImmutableArray<Difference> Diff(ImmutableDictionary<string, int> o, ImmutableDictionary<string, int> n) =>
        DiffCollector.Collect(o, n, Entries, null, (a, b, c) => c.Dictionary(a, b, Walk));

    static ImmutableArray<Difference> Diff(IReadOnlyDictionary<string, int> o, IReadOnlyDictionary<string, int> n) =>
        DiffCollector.Collect(o, n, Entries, null, (a, b, c) => c.Dictionary(a, b, Walk));

    static ImmutableArray<Difference> Diff(IDictionary<string, int> o, IDictionary<string, int> n) =>
        DiffCollector.Collect(o, n, Entries, null, (a, b, c) => c.Dictionary(a, b, Walk));

    static bool HasDifferences(Dictionary<string, int> o, Dictionary<string, int> n) =>
        DiffCollector.HasDifferences(o, n, null, null, (a, b, c) => c.Dictionary(a, b, Walk));

    static Dictionary<string, int> Dict(IEqualityComparer<string>? comparer, string key, int value = 1) =>
        new(comparer) { [key] = value };

    [Fact]
    public void Different_key_comparers_throw_in_both_directions_naming_the_path()
    {
        var ignoreCase = Dict(StringComparer.OrdinalIgnoreCase, "A");
        var ordinal = Dict(null, "a");

        var forward = Assert.Throws<InvalidOperationException>(() => Diff(ignoreCase, ordinal));
        Assert.Contains("'Entries'", forward.Message);
        Assert.Throws<InvalidOperationException>(() => Diff(ordinal, ignoreCase));
        Assert.Throws<InvalidOperationException>(() => HasDifferences(ignoreCase, ordinal));
    }

    [Fact]
    public void Different_key_comparers_throw_for_immutable_and_interface_typed_dictionaries()
    {
        var ignoreCase = ImmutableDictionary.Create<string, int>(StringComparer.OrdinalIgnoreCase).Add("A", 1);
        var ordinal = ImmutableDictionary<string, int>.Empty.Add("a", 1);
        Assert.Throws<InvalidOperationException>(() => Diff(ignoreCase, ordinal));
        Assert.Throws<InvalidOperationException>(() => Diff((IReadOnlyDictionary<string, int>)ignoreCase, ordinal));
        Assert.Throws<InvalidOperationException>(() => Diff((IReadOnlyDictionary<string, int>)Dict(StringComparer.OrdinalIgnoreCase, "A"), ordinal));
        Assert.Throws<InvalidOperationException>(() => Diff((IDictionary<string, int>)Dict(StringComparer.OrdinalIgnoreCase, "A"), new ConcurrentDictionary<string, int>()));
        Assert.Throws<InvalidOperationException>(() => Diff(
            (IReadOnlyDictionary<string, int>)Dict(null, "a").ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            Dict(null, "a")));
    }

    [Fact]
    public void Same_custom_comparer_matches_keys_with_it()
    {
        var result = Diff(Dict(StringComparer.OrdinalIgnoreCase, "A"), Dict(StringComparer.OrdinalIgnoreCase, "a", 2));
        Assert.Equal([new Difference(Entries.PushKey("A"), 1, 2)], result);
        Assert.Empty(Diff(
            ImmutableDictionary.Create<string, int>(StringComparer.OrdinalIgnoreCase).Add("A", 1),
            ImmutableDictionary.Create<string, int>(StringComparer.OrdinalIgnoreCase).Add("a", 1)));
    }

    [Fact]
    public void Default_comparers_are_compatible_across_dictionary_types()
    {
        Assert.Empty(Diff((IReadOnlyDictionary<string, int>)Dict(null, "a"), ImmutableDictionary<string, int>.Empty.Add("a", 1)));
        Assert.Empty(Diff((IReadOnlyDictionary<string, int>)Dict(null, "a"), Dict(null, "a").ToFrozenDictionary()));
        Assert.Empty(Diff(Dict(StringComparer.Ordinal, "a"), Dict(null, "a")));
        Assert.Empty(Diff(Dict(EqualityComparer<string>.Default, "a"), Dict(null, "a")));
    }

    [Fact]
    public void Comparers_that_are_not_exposed_are_assumed_to_match()
    {
        var hidden = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(Dict(StringComparer.OrdinalIgnoreCase, "A"));
        Assert.Equal(DifferenceKind.Removed, Diff((IReadOnlyDictionary<string, int>)hidden, Dict(null, "a"))[0].Kind);
    }

    [Fact]
    public void Same_reference_and_null_transitions_skip_the_comparer_check()
    {
        var ignoreCase = Dict(StringComparer.OrdinalIgnoreCase, "A");
        Assert.Empty(Diff(ignoreCase, ignoreCase));
        Assert.Single(DiffCollector.Collect<Dictionary<string, int>?>(null, ignoreCase, null, null, (a, b, c) => c.Dictionary(a, b, Walk)));
    }
}
