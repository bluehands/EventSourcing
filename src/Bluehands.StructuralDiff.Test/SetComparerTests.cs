using System.Collections.Frozen;
using System.Collections.Immutable;

namespace Bluehands.StructuralDiff.Test;

public class SetComparerTests
{
    static readonly PropertyPath Tags = PropertyPath.Empty.Push("Tags");

    static (ImmutableArray<Difference> Differences, List<DiffFallback> Fallbacks) Run(ISet<string> o, ISet<string> n)
    {
        var fallbacks = new List<DiffFallback>();
        var settings = new DiffSettings { OnFallback = fallbacks.Add };
        var differences = DiffCollector.Collect(o, n, Tags, settings, (a, b, c) => c.Set(a, b));
        Assert.Equal(!differences.IsEmpty, DiffCollector.HasDifferences(o, n, Tags, null, (a, b, c) => c.Set(a, b)));
        return (differences, fallbacks);
    }

    static (ImmutableArray<Difference> Differences, List<DiffFallback> Fallbacks) RunReadOnly(IReadOnlySet<string> o, IReadOnlySet<string> n)
    {
        var fallbacks = new List<DiffFallback>();
        var settings = new DiffSettings { OnFallback = fallbacks.Add };
        var differences = DiffCollector.Collect(o, n, Tags, settings, (a, b, c) => c.Set(a, b));
        Assert.Equal(!differences.IsEmpty, DiffCollector.HasDifferences(o, n, Tags, null, (a, b, c) => c.Set(a, b)));
        return (differences, fallbacks);
    }

    static void AssertMismatch(List<DiffFallback> fallbacks)
    {
        var fallback = Assert.Single(fallbacks);
        Assert.Equal(DiffFallbackReason.KeyComparerMismatch, fallback.Reason);
        Assert.Equal(Tags, fallback.Path);
    }

    [Fact]
    public void Old_ignore_case_and_new_ordinal_reports_the_added_member()
    {
        var old = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" };
        var @new = new HashSet<string>(StringComparer.Ordinal) { "a", "A" };
        foreach (var (differences, fallbacks) in new[] { Run(old, @new), RunReadOnly(old, @new) })
        {
            Assert.Equal([Difference.Added(Tags, "A")], differences);
            AssertMismatch(fallbacks);
        }
    }

    [Fact]
    public void Reverse_direction_collapses_old_members_onto_the_new_one()
    {
        var old = new HashSet<string>(StringComparer.Ordinal) { "a", "A" };
        var @new = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a" };
        foreach (var (differences, fallbacks) in new[] { Run(old, @new), RunReadOnly(old, @new) })
        {
            Assert.Empty(differences);
            AssertMismatch(fallbacks);
        }
    }

    [Fact]
    public void Members_missing_under_the_new_comparer_are_removed()
    {
        var old = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a", "b" };
        var @new = new HashSet<string>(StringComparer.Ordinal) { "A", "b" };
        var (differences, fallbacks) = Run(old, @new);
        Assert.Equal([Difference.Removed(Tags, "a"), Difference.Added(Tags, "A")], differences);
        AssertMismatch(fallbacks);
    }

    [Fact]
    public void Immutable_and_frozen_sets_are_detected()
    {
        var ordinal = new[] { "a", "A" };
        var ignoreCase = new[] { "a" };
        var (immutable, immutableFallbacks) = Run(ignoreCase.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase), ordinal.ToImmutableHashSet(StringComparer.Ordinal));
        Assert.Equal([Difference.Added(Tags, "A")], immutable);
        AssertMismatch(immutableFallbacks);

        var (frozen, frozenFallbacks) = RunReadOnly(ignoreCase.ToFrozenSet(StringComparer.OrdinalIgnoreCase), ordinal.ToFrozenSet(StringComparer.Ordinal));
        Assert.Equal([Difference.Added(Tags, "A")], frozen);
        AssertMismatch(frozenFallbacks);

        var (mixed, mixedFallbacks) = Run(new HashSet<string>(ignoreCase, StringComparer.OrdinalIgnoreCase), ordinal.ToImmutableHashSet(StringComparer.Ordinal));
        Assert.Equal([Difference.Added(Tags, "A")], mixed);
        AssertMismatch(mixedFallbacks);
    }

    [Fact]
    public void Different_ignore_case_comparer_kinds_report_a_fallback_but_match_members_case_insensitively()
    {
        var (differences, fallbacks) = Run(
            new HashSet<string>(["a"], StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(["A", "b"], StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, true)));
        Assert.Equal([Difference.Added(Tags, "b")], differences);
        AssertMismatch(fallbacks);
    }

    [Fact]
    public void Distinct_but_equal_ignore_case_comparer_instances_match()
    {
        var (differences, fallbacks) = Run(
            new HashSet<string>(["a"], StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, true)),
            new HashSet<string>(["A", "b"], StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, true)));
        Assert.Equal([Difference.Added(Tags, "b")], differences);
        Assert.Empty(fallbacks);
    }

    [Fact]
    public void Same_comparer_and_ordinal_default_do_not_report_a_fallback()
    {
        var ignoreCase = StringComparer.OrdinalIgnoreCase;
        var (differences, fallbacks) = Run(new HashSet<string>(["a"], ignoreCase), new HashSet<string>(["A"], ignoreCase));
        Assert.Empty(differences);
        Assert.Empty(fallbacks);

        (differences, fallbacks) = Run(new HashSet<string>(["a"]), new HashSet<string>(["a", "b"], StringComparer.Ordinal));
        Assert.Equal([Difference.Added(Tags, "b")], differences);
        Assert.Empty(fallbacks);

        (differences, fallbacks) = Run(new SortedSet<string>(["a"]), new HashSet<string>(["a", "b"]));
        Assert.Equal([Difference.Added(Tags, "b")], differences);
        Assert.Empty(fallbacks);
    }
}