using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Bluehands.StructuralDiff.Test;

public class UnorderedTests
{
    const string Prelude = """
        using Bluehands.StructuralDiff;
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        """;

    static string[] Paths(string source) => GeneratorTests.Run(Prelude + source)
        .Select(d => d.Kind == DifferenceKind.Changed ? $"Changed:{d.PropertyPath}" : $"{d.Kind}:{d.PropertyPath}:{(d.Kind == DifferenceKind.Removed ? d.OldValue : d.NewValue) ?? "null"}").ToArray();

    static string[] Errors(string source) => GeneratorTests.Diagnose(Prelude + source, out _)
        .Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).ToArray();

    // Elements are rebuilt so equal strings are distinct references (guards reference equality); 'a' is duplicated and null is counted.
    // Expected order: removals in old order, then additions in new order; the surplus new 'a' is the third occurrence.
    [Theory]
    [InlineData("List<string?>")]
    [InlineData("string?[]")]
    [InlineData("ImmutableArray<string?>")]
    [InlineData("IReadOnlyList<string?>")]
    [InlineData("IEnumerable<string?>")]
    public void Compares_as_multiset_at_the_collection_path(string type)
    {
        Assert.Equal(["Removed:P:b", "Removed:P:c", "Removed:P:null", "Added:P:e", "Added:P:a", "Added:P:f"], Paths($$"""
            public record Model({{type}} P);
            [Diff(typeof(Model), Unordered = ["P"])] public static partial class Comparisons;
            public static class Scenario
            {
                static string? S(string? s) => s is null ? null : new string(s.AsSpan());
                public static object Run() => Comparisons.Diff(
                    new Model([S("b"), S("c"), S("a"), S("a"), null, null]),
                    new Model([S("e"), S("a"), S("a"), S("a"), null, S("f")]));
            }
            """));
    }

    // HasDifferences must agree with Diff for both emitted runtime overloads, including "only additions" and "reordered".
    [Theory]
    [InlineData("List<int>", "[1, 2]", "[2, 1]", false)]
    [InlineData("List<int>", "[1, 2]", "[2, 3]", true)]
    [InlineData("ImmutableArray<int>", "[1]", "[1, 1]", true)]
    [InlineData("ImmutableArray<int>", "[1, 2, 2]", "[2, 1, 2]", false)]
    public void HasDifferences_agrees_with_Diff(string type, string before, string after, bool expected)
    {
        var result = Assert.Single(GeneratorTests.Run(Prelude + $$"""
            public record Model({{type}} P);
            [Diff(typeof(Model), Unordered = ["P"])] public static partial class Comparisons;
            public static class Scenario
            {
                public static object Run()
                {
                    var a = new Model({{before}}); var b = new Model({{after}});
                    return ImmutableArray.Create(new Difference(PropertyPath.Empty, Comparisons.HasDifferences(a, b), !Comparisons.Diff(a, b).IsEmpty));
                }
            }
            """));
        Assert.Equal(expected, result.OldValue);
        Assert.Equal(expected, result.NewValue);
    }

    [Fact]
    public void Scope_covers_base_class_and_interface_declarations_and_combines_multiple_attributes_but_not_other_properties()
    {
        Assert.Equal(["Removed:A:1", "Added:A:3", "Removed:B:1", "Added:B:3", "Removed:C:1", "Added:C:3", "Changed:Ordered"],
            Paths("""
                public interface IHas { List<int> A { get; } }
                public abstract record Base(List<int> B, List<int> C);
                public record Derived(List<int> A, List<int> B, List<int> C, List<int> Ordered) : Base(B, C), IHas;
                [Diff(typeof(IHas), Unordered = ["A"])]
                [Diff(typeof(Base), Unordered = ["B"])]
                [Diff(typeof(Base), Unordered = ["C"])]
                [Diff(typeof(Derived))] public static partial class Comparisons;
                public static class Scenario { public static object Run() => Comparisons.Diff(
                    new Derived([1, 2], [1, 2], [1, 2], [1, 2]), new Derived([2, 3], [2, 3], [2, 3], [2, 1])); }
                """));
    }

    [Fact]
    public void Ignored_property_wins_over_Unordered()
    {
        Assert.Empty(Paths("""
            public record Model(List<int> Tags);
            [Diff(typeof(Model), "Tags", Unordered = ["Tags"])] public static partial class Comparisons;
            public static class Scenario { public static object Run() => Comparisons.Diff(new Model([1]), new Model([2])); }
            """));
    }

    [Fact]
    public void Runtime_ignore_path_at_the_collection_suppresses_the_difference()
    {
        Assert.Empty(Paths("""
            public record Model(List<int> Tags);
            [Diff(typeof(Model), Unordered = ["Tags"])] public static partial class Comparisons;
            public static class Scenario { public static object Run() => Comparisons.Diff(new Model([1]), new Model([2]), null, new DiffSettings([PropertyPath.Empty.Push("Tags")])); }
            """));
    }

    [Fact]
    public void Null_default_and_nullable_array_transitions_are_single_changes_and_nullable_values_compare_unordered()
    {
        Assert.Equal(["Changed:Imm", "Changed:Opt", "Changed:Tags", "Removed:Opt:1", "Added:Opt:3"], Paths("""
            public record Model(List<int>? Tags, ImmutableArray<int> Imm, ImmutableArray<int>? Opt);
            [Diff(typeof(Model), Unordered = ["Tags", "Imm", "Opt"])] public static partial class Comparisons;
            public static class Scenario { public static object Run() =>
                Comparisons.Diff(new Model(null, default, null), new Model([], [1], ImmutableArray.Create(1))).AddRange(
                    Comparisons.Diff(new Model([], [], ImmutableArray.Create(1, 2)), new Model([], [], ImmutableArray.Create(2, 3)))); }
            """));
    }

    [Fact]
    public void TreatAsValue_elements_compare_by_equality_regardless_of_attribute_order()
    {
        Assert.Equal(["Removed:Ids:Id { V = 1 }", "Added:Ids:Id { V = 3 }"], Paths("""
            public record Id(int V);
            public record Model(List<Id> Ids);
            [Diff(typeof(Model), Unordered = ["Ids"])] [Diff(typeof(Id), TreatAsValue = true)] public static partial class Comparisons;
            public static class Scenario { public static object Run() => Comparisons.Diff(new Model([new(1), new(2)]), new Model([new(2), new(3)])); }
            """));
    }

    [Fact]
    public void MatchBy_collections_and_sets_stay_as_they_were()
    {
        Assert.Equal(["Changed:Lines[1].Qty", "Removed:Set:1"], Paths("""
            public record Line(int Id, int Qty);
            public record Model(List<Line> Lines, HashSet<int> Set);
            [Diff(typeof(Model), Unordered = ["Lines", "Set"])] [Diff(typeof(Line), MatchBy = "Id")] public static partial class Comparisons;
            public static class Scenario { public static object Run() => Comparisons.Diff(new Model([new(2, 1), new(1, 1)], [1]), new Model([new(1, 2), new(2, 1)], [])); }
            """));
    }

    [Fact]
    public void Ignore_declared_on_a_related_type_satisfies_Unordered_validation() =>
        Assert.Empty(Errors("""
            public record Item(int A);
            public record Base(List<Item> Items);
            public record Derived(List<Item> Items) : Base(Items);
            [Diff(typeof(Base), "Items")] [Diff(typeof(Derived), Unordered = ["Items"])] public static partial class Comparisons;
            """));

    [Fact]
    public void Unordered_on_a_string_with_a_custom_comparison_is_still_reported() =>
        Assert.Equal(["SDIFF008"], Errors("""
            public record Model(string Name);
            [Diff(typeof(Model), Unordered = ["Name"])] public static partial class Comparisons
            {
                public static ImmutableArray<Difference> Diff(string? a, string? b, PropertyPath? path = null, DiffSettings? settings = null) => [];
            }
            """));

    [Theory]
    [InlineData("string Name, List<int> Tags", "Missing", "SDIFF008")]
    [InlineData("string Name, List<int> Tags", "Name", "SDIFF008")]
    [InlineData("List<Item> Items", "Items", "SDIFF009")]
    [InlineData("Dictionary<string, int> Map", "Map", "SDIFF009")]
    public void Invalid_Unordered_is_reported(string members, string name, string id) =>
        Assert.Equal([id], Errors($$"""
            public record Item(int A);
            public record Model({{members}});
            [Diff(typeof(Model), Unordered = ["{{name}}"])] public static partial class Comparisons;
            """));

    [Fact]
    public void HasDifferences_stops_at_the_first_unmatched_element()
    {
        Assert.Equal(true, Assert.Single(GeneratorTests.Run(Prelude + """
            public record Model(IEnumerable<int> P);
            [Diff(typeof(Model), Unordered = ["P"])] public static partial class Comparisons;
            public static class Scenario
            {
                static IEnumerable<int> Throwing() { yield return 1; throw new InvalidOperationException("enumerated past the first element"); }
                public static object Run() => ImmutableArray.Create(new Difference(PropertyPath.Empty, Comparisons.HasDifferences(new Model([]), new Model(Throwing())), null));
            }
            """)).OldValue);
    }
    [Fact]
    public void Custom_nullable_collection_comparison_wins_over_Unordered_even_for_complex_elements()
    {
        Assert.Equal(["Changed:P"], Paths("""
            public record Item(int A);
            public record Model(ImmutableArray<Item>? P);
            [Diff(typeof(Model), Unordered = ["P"])] public static partial class Comparisons
            {
                public static ImmutableArray<Difference> Diff(ImmutableArray<Item>? a, ImmutableArray<Item>? b, PropertyPath? path = null, DiffSettings? settings = null) =>
                    [Difference.Changed(path ?? PropertyPath.Empty, 1, 2)];
            }
            public static class Scenario { public static object Run() => Comparisons.Diff(new Model(ImmutableArray.Create(new Item(1))), new Model(ImmutableArray.Create(new Item(1)))); }
            """));
    }}
