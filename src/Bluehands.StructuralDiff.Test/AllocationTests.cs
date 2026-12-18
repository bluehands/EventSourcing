using System.Collections.Immutable;

namespace Bluehands.StructuralDiff.Test;

public class AllocationTests
{
    readonly record struct Id(int Value);
    sealed record Payload(int Number);

    // Real replays share unchanged values between states. Entering a key per entry boxes struct keys, so unchanged entries must be skipped before.
    [Fact]
    public void Unchanged_reference_values_in_a_large_dictionary_do_not_allocate_per_entry()
    {
        var oldValue = Enumerable.Range(0, 5000).ToImmutableDictionary(i => new Id(i), i => new Payload(i));
        var newValue = oldValue.Remove(new Id(7)).Add(new Id(7), oldValue[new Id(7)]);
        DiffWalk<Payload> walk = (o, n, c) => { if (!ReferenceEquals(o, n)) c.Changed(o, n); };
        ImmutableArray<Difference> Diff() => DiffCollector.Collect(oldValue, newValue, null, null, (a, b, c) => c.Dictionary(a, b, walk));
        bool Has() => DiffCollector.HasDifferences(oldValue, newValue, null, null, (a, b, c) => c.Dictionary(a, b, walk));

        Diff();
        Has();
        var before = GC.GetAllocatedBytesForCurrentThread();
        var differences = Diff();
        var has = Has();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Empty(differences);
        Assert.False(has);
        Assert.InRange(allocated, 0, 2048);
    }

    [Fact]
    public void Ignored_removed_and_changed_struct_keys_keep_their_semantics()
    {
        var oldValue = ImmutableDictionary<Id, Payload>.Empty.Add(new(1), new(1)).Add(new(2), new(2)).Add(new(3), new(3));
        var newValue = oldValue.Remove(new(1)).SetItem(new(2), new(20));
        DiffWalk<Payload> walk = (o, n, c) => { if (!ReferenceEquals(o, n)) c.Changed(o, n); };
        var path = PropertyPath.Empty.Push("Map");
        ImmutableArray<Difference> Diff(DiffSettings? settings) => DiffCollector.Collect(oldValue, newValue, path, settings, (a, b, c) => c.Dictionary(a, b, walk));

        Assert.Equal([path.PushKey(new Id(1)), path.PushKey(new Id(2))], Diff(null).Select(d => d.PropertyPath).Order(Comparer<PropertyPath>.Create((a, b) => string.CompareOrdinal(a.ToString(), b.ToString()))));
        Assert.Empty(Diff(new DiffSettings([path.PushKey(new Id(1)), path.PushKey(new Id(2))])));
    }
}
