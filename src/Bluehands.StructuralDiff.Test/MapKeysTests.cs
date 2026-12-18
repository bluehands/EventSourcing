using System.Collections.Immutable;

namespace Bluehands.StructuralDiff.Test;

public class MapKeysTests
{
    static readonly PropertyPath Entries = PropertyPath.Empty.Push("Entries");

    static object Upper(PropertyPath _, object key) => ((string)key).ToUpperInvariant();

    [Fact]
    public void Keys_are_rewritten_and_kind_values_and_keyless_differences_are_kept()
    {
        var keyless = new Difference(Entries.Push("X"), 1, 2);
        var diffs = ImmutableArray.Create(
            new Difference(Entries.PushKey("a"), 1, 2),
            Difference.Added(Entries.PushKey("b"), 3),
            Difference.Removed(Entries.PushKey("c"), 4),
            keyless);

        var mapped = diffs.MapKeys(Upper);

        Assert.Equal(
            [new Difference(Entries.PushKey("A"), 1, 2), Difference.Added(Entries.PushKey("B"), 3), Difference.Removed(Entries.PushKey("C"), 4), keyless],
            mapped);
        Assert.Same(keyless, mapped[3]);
    }

    [Fact]
    public void Mapper_receives_the_original_parent_and_property_and_index_segments_are_kept()
    {
        var path = PropertyPath.Empty.Push("A").PushKey("k1").Push("B").PushKey("k2").PushIndex(3);
        var seen = new List<(PropertyPath, object)>();

        var result = path.MapKeys((p, k) => { seen.Add((p, k)); return k + "!"; });

        Assert.Equal(PropertyPath.Empty.Push("A").PushKey("k1!").Push("B").PushKey("k2!").PushIndex(3), result);
        Assert.Equal(
            [(PropertyPath.Empty.Push("A"), (object)"k1"), (PropertyPath.Empty.Push("A").PushKey("k1").Push("B"), "k2")],
            seen);
    }

    [Fact]
    public void Unchanged_path_returns_the_same_instance()
    {
        var keyed = Entries.PushKey(42).Push("X");
        Assert.Same(keyed, keyed.MapKeys((_, k) => (object)(int)k)); // equal key, new box

        var keyless = PropertyPath.Empty.Push("A").PushIndex(1);
        Assert.Same(keyless, keyless.MapKeys((_, _) => throw new Exception("not called")));
    }

    [Fact]
    public void Unchanged_array_returns_the_same_array()
    {
        var diffs = ImmutableArray.Create(Difference.Added(Entries.PushKey("a"), 1));
        Assert.True(diffs.MapKeys((_, k) => k) == diffs);
        Assert.True(default(ImmutableArray<Difference>).MapKeys(Upper).IsDefault);
    }

    [Fact]
    public void Null_mapper_result_throws_with_the_path()
    {
        var path = Entries.PushKey("a");
        var ex = Assert.Throws<InvalidOperationException>(() => path.MapKeys((_, _) => null!));
        Assert.Contains(path.ToString(), ex.Message);
    }

    [Fact]
    public void Null_mapper_argument_throws()
    {
        Assert.Throws<ArgumentNullException>(() => Entries.MapKeys(null!));
        Assert.Throws<ArgumentNullException>(() => ImmutableArray<Difference>.Empty.MapKeys(null!));
    }
}
