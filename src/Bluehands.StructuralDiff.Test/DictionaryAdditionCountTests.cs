using System.Collections.Immutable;

namespace Bluehands.StructuralDiff.Test;

/// <summary>The additions pass is derived from key counts; each case guards one way a wrong count loses or invents an addition.</summary>
public class DictionaryAdditionCountTests
{
    static void ValueWalk(string oldValue, string newValue, DiffCollector c)
    {
        if (oldValue != newValue) c.Changed(oldValue, newValue);
    }

    // kind 0: IReadOnlyDictionary, 1: ImmutableDictionary, 2: Dictionary (the exact-type overloads).
    static void Walk(int kind, Dictionary<string, string> o, Dictionary<string, string> n, DiffCollector c)
    {
        switch (kind)
        {
            case 0: c.Dictionary((IReadOnlyDictionary<string, string>)o, n, ValueWalk); break;
            case 1: c.Dictionary(o.ToImmutableDictionary(), n.ToImmutableDictionary(), ValueWalk); break;
            default: c.Dictionary(o, n, ValueWalk); break;
        }
    }

    static string[] Run(int kind, Dictionary<string, string> o, Dictionary<string, string> n, params string[] ignored)
    {
        var settings = new DiffSettings([.. ignored.Select(k => PropertyPath.Empty.PushKey(k))]);
        var all = DiffCollector.Collect(o, n, null, settings, (a, b, c) => Walk(kind, a, b, c));
        var any = DiffCollector.HasDifferences(o, n, null, settings, (a, b, c) => Walk(kind, a, b, c));
        Assert.Equal(all.Length > 0, any);
        return [.. all.Select(d => d.PropertyPath.ToString().Trim('[', ']')).Order()];
    }

    static Dictionary<string, string> D(params string[] keys) => keys.ToDictionary(k => k, _ => "v");

    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void Addition_is_found_when_counts_are_equal_because_a_key_was_replaced(int kind) =>
        Assert.Equal(["a", "b"], Run(kind, D("a"), D("b")));

    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void Every_addition_is_found_when_removals_make_the_count_difference_smaller(int kind) =>
        Assert.Equal(["a", "b", "c"], Run(kind, D("a"), D("b", "c")));

    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void Addition_is_found_next_to_a_changed_value(int kind) =>
        Assert.Equal(["a", "c"], Run(kind, new() { ["a"] = "1", ["b"] = "x" }, new() { ["a"] = "2", ["b"] = "x", ["c"] = "x" }));

    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void Ignored_removed_key_still_counts_as_removed(int kind) =>
        Assert.Equal(["c", "d"], Run(kind, D("a", "b"), D("b", "c", "d"), "a"));

    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public void Equal_and_value_only_changes_are_exact(int kind)
    {
        Assert.Empty(Run(kind, D("a", "b"), D("b", "a")));
        Assert.Equal(["b"], Run(kind, new() { ["a"] = "v", ["b"] = "1" }, new() { ["a"] = "v", ["b"] = "2" }));
    }
}
