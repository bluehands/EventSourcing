using System.Collections.Immutable;

namespace Bluehands.StructuralDiff.Test;

public class WholeCollectionModeTests
{
    static readonly PropertyPath P = PropertyPath.Empty.Push("P");
    static readonly DiffSettings Whole = new() { UnorderedMode = UnorderedDiffMode.WholeCollection };

    static ImmutableArray<Difference> Set(ISet<string>? o, ISet<string>? n, DiffSettings? s = null) =>
        DiffCollector.Collect(o, n, P, s ?? Whole, (a, b, c) => c.Set(a, b));

    static ImmutableArray<Difference> ReadOnlySet(IReadOnlySet<string>? o, IReadOnlySet<string>? n, DiffSettings? s = null) =>
        DiffCollector.Collect(o, n, P, s ?? Whole, (a, b, c) => c.Set(a, b));

    static ImmutableArray<Difference> Multiset(IEnumerable<string?>? o, IEnumerable<string?>? n, DiffSettings? s = null) =>
        DiffCollector.Collect(o, n, P, s ?? Whole, (a, b, c) => c.Unordered(a, b));

    static ImmutableArray<Difference> Array(ImmutableArray<string> o, ImmutableArray<string> n) =>
        DiffCollector.Collect(o, n, P, Whole, (a, b, c) => c.Unordered(a, b));

    [Fact]
    public void Removed_set_member_reports_the_complete_old_and_new_set()
    {
        var old = new HashSet<string> { "EndUser", "HelpDesk", "HelpDesk2" };
        var @new = new HashSet<string> { "EndUser", "HelpDesk" };
        Assert.Equal([Difference.Changed(P, old, @new)], Set(old, @new));
        Assert.Equal([Difference.Changed(P, old, @new)], ReadOnlySet(old, @new));
    }

    [Fact]
    public void Equal_sets_report_nothing()
    {
        Assert.Empty(Set(new HashSet<string> { "a", "b" }, new HashSet<string> { "b", "a" }));
        Assert.Empty(ReadOnlySet(new HashSet<string> { "a", "b" }, new HashSet<string> { "b", "a" }));
    }

    [Fact]
    public void Null_side_of_a_set_is_reported_as_a_change()
    {
        var set = new HashSet<string> { "a" };
        Assert.Equal([Difference.Changed(P, null, set)], Set(null, set));
        Assert.Equal([Difference.Changed(P, set, null)], Set(set, null));
    }

    [Fact]
    public void Different_set_comparers_report_the_mismatch_and_decide_equality_by_the_new_comparer()
    {
        var fallbacks = new List<DiffFallback>();
        var settings = new DiffSettings { UnorderedMode = UnorderedDiffMode.WholeCollection, OnFallback = fallbacks.Add };
        var old = new HashSet<string>(StringComparer.Ordinal) { "a", "A" };

        Assert.Empty(Set(old, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" }, settings));
        Assert.Equal(DiffFallbackReason.KeyComparerMismatch, Assert.Single(fallbacks).Reason);

        var @new = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a", "b" };
        Assert.Equal([Difference.Changed(P, old, @new)], Set(old, @new, settings));
    }

    [Fact]
    public void Default_mode_still_reports_per_element()
    {
        var differences = Set(new HashSet<string> { "a", "b" }, new HashSet<string> { "a" }, new DiffSettings());
        Assert.Equal([Difference.Removed(P, "b")], differences);
    }

    [Fact]
    public void Changed_multiset_counts_report_the_complete_old_and_new_collection()
    {
        string[] old = ["a", "a", "b"];
        string[] @new = ["a", "b"];
        Assert.Equal([Difference.Changed(P, old, @new)], Multiset(old, @new));
        ImmutableArray<string> oldArray = [.. old], newArray = [.. @new];
        Assert.Equal([Difference.Changed(P, oldArray, newArray)], Array(oldArray, newArray));
    }

    [Fact]
    public void Reordered_multiset_reports_nothing()
    {
        Assert.Empty(Multiset(["a", null, "b", "a"], ["a", "a", "b", null]));
        Assert.Empty(Array(["a", "b", "a"], ["b", "a", "a"]));
    }

    [Fact]
    public void Multiset_with_different_null_counts_is_a_change()
    {
        Assert.Single(Multiset(["a", null], ["a"]));
        Assert.Single(Multiset(["a"], ["a", null]));
    }

    [Fact]
    public void Default_mode_multiset_still_reports_per_element()
    {
        Assert.Equal([Difference.Removed(P, "a")], Multiset(["a", "a"], ["a"], new DiffSettings()));
    }

    [Theory]
    [InlineData(UnorderedDiffMode.PerElement)]
    [InlineData(UnorderedDiffMode.WholeCollection)]
    public void Covariant_arrays_behind_an_object_typed_multiset_are_compared(UnorderedDiffMode mode)
    {
        var settings = new DiffSettings { UnorderedMode = mode };
        object[] old = new string[] { "a", "b" };
        object[] @new = new string[] { "b", "a" };
        Assert.Empty(DiffCollector.Collect(old, @new, P, settings, (a, b, c) => c.Unordered<object>(a, b)));

        @new = new string[] { "a", "c" };
        Assert.NotEmpty(DiffCollector.Collect(old, @new, P, settings, (a, b, c) => c.Unordered<object>(a, b)));
        Assert.True(DiffCollector.HasDifferences(old, @new, P, settings, (a, b, c) => c.Unordered<object>(a, b)));
    }
}