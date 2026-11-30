using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;

namespace Bluehands.StructuralDiff.Test;

public class DictionaryComparerTests
{
    static readonly DiffWalk<int> Walk = (o, n, c) => { if (o != n) c.Changed(o, n); };
    static readonly PropertyPath Entries = PropertyPath.Empty.Push("Entries");

    static DiffSettings Recording(List<DiffFallback> fallbacks) => new() { OnFallback = fallbacks.Add };

    static ImmutableArray<Difference> Diff(Dictionary<string, int> o, Dictionary<string, int> n, DiffSettings? settings = null) =>
        DiffCollector.Collect(o, n, Entries, settings, (a, b, c) => c.Dictionary(a, b, Walk));

    static ImmutableArray<Difference> Diff(ImmutableDictionary<string, int> o, ImmutableDictionary<string, int> n, DiffSettings? settings = null) =>
        DiffCollector.Collect(o, n, Entries, settings, (a, b, c) => c.Dictionary(a, b, Walk));

    static ImmutableArray<Difference> Diff(IReadOnlyDictionary<string, int> o, IReadOnlyDictionary<string, int> n, DiffSettings? settings = null) =>
        DiffCollector.Collect(o, n, Entries, settings, (a, b, c) => c.Dictionary(a, b, Walk));

    static ImmutableArray<Difference> Diff(IDictionary<string, int> o, IDictionary<string, int> n, DiffSettings? settings = null) =>
        DiffCollector.Collect(o, n, Entries, settings, (a, b, c) => c.Dictionary(a, b, Walk));

    static bool HasDifferences(Dictionary<string, int> o, Dictionary<string, int> n, DiffSettings? settings = null) =>
        DiffCollector.HasDifferences(o, n, null, settings, (a, b, c) => c.Dictionary(a, b, Walk));

    static Dictionary<string, int> Dict(IEqualityComparer<string>? comparer, string key, int value = 1) =>
        new(comparer) { [key] = value };

    static void AssertMismatch(List<DiffFallback> fallbacks)
    {
        var fallback = Assert.Single(fallbacks);
        Assert.Equal(DiffFallbackReason.KeyComparerMismatch, fallback.Reason);
        Assert.Equal(Entries, fallback.Path);
        Assert.Contains("'Entries'", fallback.Message);
    }

    [Fact]
    public void Different_key_comparers_match_keys_with_the_new_dictionarys_comparer()
    {
        var fallbacks = new List<DiffFallback>();
        var ignoreCase = Dict(StringComparer.OrdinalIgnoreCase, "A");
        var ordinal = Dict(null, "a");
        Assert.Equal([Difference.Removed(Entries.PushKey("A"), 1), Difference.Added(Entries.PushKey("a"), 1)], Diff(ignoreCase, ordinal, Recording(fallbacks)));
        AssertMismatch(fallbacks);

        fallbacks.Clear();
        Assert.Equal([new Difference(Entries.PushKey("A"), 1, 2)], Diff(Dict(null, "A", 1), Dict(StringComparer.OrdinalIgnoreCase, "a", 2), Recording(fallbacks)));
        AssertMismatch(fallbacks);

        fallbacks.Clear();
        Assert.True(HasDifferences(ignoreCase, ordinal, Recording(fallbacks)));
        Assert.Single(fallbacks);
        Assert.False(HasDifferences(Dict(null, "A", 1), Dict(StringComparer.OrdinalIgnoreCase, "a", 1)));
    }

    [Fact]
    public void Old_keys_collapsing_onto_one_new_key_are_each_compared_at_their_own_path()
    {
        var old = new Dictionary<string, int> { ["A"] = 1, ["a"] = 2 };
        var fallbacks = new List<DiffFallback>();
        var result = Diff(old, Dict(StringComparer.OrdinalIgnoreCase, "a", 3), Recording(fallbacks));
        Assert.Equal([new Difference(Entries.PushKey("A"), 1, 3), new Difference(Entries.PushKey("a"), 2, 3)], result);
        AssertMismatch(fallbacks);
    }

    [Fact]
    public void Different_case_insensitive_comparer_instances_match_keys_by_case()
    {
        var invariant = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, true);
        var fallbacks = new List<DiffFallback>();
        Assert.Empty(Diff(Dict(StringComparer.OrdinalIgnoreCase, "A"), Dict(invariant, "a"), Recording(fallbacks)));
        AssertMismatch(fallbacks);
        Assert.Empty(Diff(Dict(invariant, "A"), Dict(StringComparer.OrdinalIgnoreCase, "a")));
    }

    [Fact]
    public void Different_key_comparers_use_the_new_comparer_for_immutable_and_interface_typed_dictionaries()
    {
        var ignoreCase = ImmutableDictionary.Create<string, int>(StringComparer.OrdinalIgnoreCase).Add("A", 1);
        var ordinal = ImmutableDictionary<string, int>.Empty.Add("a", 1);
        Difference[] split = [Difference.Removed(Entries.PushKey("A"), 1), Difference.Added(Entries.PushKey("a"), 1)];

        var fallbacks = new List<DiffFallback>();
        Assert.Equal(split, Diff(ignoreCase, ordinal, Recording(fallbacks)));
        Assert.Empty(Diff(ordinal, ignoreCase, Recording(fallbacks)));
        Assert.Equal(split, Diff((IReadOnlyDictionary<string, int>)ignoreCase, ordinal, Recording(fallbacks)));
        Assert.Equal(split, Diff((IReadOnlyDictionary<string, int>)Dict(StringComparer.OrdinalIgnoreCase, "A"), ordinal, Recording(fallbacks)));
        Assert.Empty(Diff(ordinal, (IReadOnlyDictionary<string, int>)Dict(StringComparer.OrdinalIgnoreCase, "A"), Recording(fallbacks)));
        Assert.Equal([Difference.Removed(Entries.PushKey("A"), 1)],
            Diff((IDictionary<string, int>)Dict(StringComparer.OrdinalIgnoreCase, "A"), new ConcurrentDictionary<string, int>(), Recording(fallbacks)));
        Assert.Equal(split, Diff(
            (IReadOnlyDictionary<string, int>)Dict(null, "A").ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            Dict(null, "a"), Recording(fallbacks)));
        Assert.Equal(7, fallbacks.Count);
        Assert.All(fallbacks, f => Assert.Equal(DiffFallbackReason.KeyComparerMismatch, f.Reason));
        Assert.Equal(split, Diff(ignoreCase, ordinal));
    }
    [Fact]
    public void Matching_or_hidden_comparers_do_not_report_fallbacks()
    {
        var fallbacks = new List<DiffFallback>();
        var settings = Recording(fallbacks);
        Assert.Empty(Diff(Dict(StringComparer.Ordinal, "a"), Dict(null, "a"), settings));
        Assert.Empty(Diff(Dict(StringComparer.OrdinalIgnoreCase, "A"), Dict(StringComparer.OrdinalIgnoreCase, "a"), settings));
        var hidden = new System.Collections.ObjectModel.ReadOnlyDictionary<string, int>(Dict(StringComparer.OrdinalIgnoreCase, "A"));
        Assert.Single(Diff((IReadOnlyDictionary<string, int>)hidden, Dict(null, "a"), settings), d => d.Kind == DifferenceKind.Removed);
        var ignoreCase = Dict(StringComparer.OrdinalIgnoreCase, "A");
        Assert.Empty(Diff(ignoreCase, ignoreCase, settings));
        Assert.Empty(fallbacks);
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
