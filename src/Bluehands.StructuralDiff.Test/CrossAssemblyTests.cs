using System.Collections.Immutable;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Bluehands.StructuralDiff.Test;

public class CrossAssemblyTests
{
    [Fact]
    public void Discovers_accessible_subtypes_declared_in_the_base_types_assembly()
    {
        var consumerName = "Consumer_" + Guid.NewGuid().ToString("N");
        var fallbacks = new List<DiffFallback>();
        var result = Run($$"""
            using System.Runtime.CompilerServices;
            using System.Collections.Generic;
            [assembly: InternalsVisibleTo("{{consumerName}}")]
            public abstract record Shape;
            public record Circle(int Radius, List<string> Tags) : Shape;
            internal record Hidden(int Size) : Shape;
            public abstract record Closed;
            """, """
            using Bluehands.StructuralDiff;
            using System.Collections.Generic;
            public record Holder(Shape Shape);
            [Diff(typeof(Holder))] public static partial class Comparisons;
            public static class Scenario
            {
                public static object Run(List<DiffFallback> fallbacks)
                {
                    var settings = new DiffSettings { OnFallback = fallbacks.Add };
                    // Record equality compares the lists by reference, so Equals would report these as different.
                    return Comparisons.Diff(new Holder(new Circle(1, ["a"])), new Holder(new Circle(2, ["a"])), null, settings)
                        .AddRange(Comparisons.Diff(new Holder(new Hidden(1)), new Holder(new Hidden(2)), null, settings))
                        .AddRange(Comparisons.Diff(new Holder(new Circle(1, ["a"])), new Holder(new Circle(1, ["a"])), null, settings));
                }
            }
            """, consumerName, fallbacks);
        Assert.Equal(["Shape.Radius", "Shape.Size"], result.Select(d => d.PropertyPath.ToString()));
        Assert.Empty(fallbacks);
    }

    [Fact]
    public void Subtypes_of_other_assemblies_than_the_base_fall_back_and_internal_ones_without_access_stay_unknown()
    {
        var fallbacks = new List<DiffFallback>();
        var result = Run("""
            public abstract record Shape;
            internal record Hidden(int Size) : Shape;
            public static class Factory { public static Shape Create(int size) => new Hidden(size); }
            """, """
            using Bluehands.StructuralDiff;
            using System.Collections.Generic;
            public record Holder(Shape Shape);
            [Diff(typeof(Holder))] public static partial class Comparisons;
            public static class Scenario
            {
                public static object Run(List<DiffFallback> fallbacks) =>
                    Comparisons.Diff(new Holder(Factory.Create(1)), new Holder(Factory.Create(2)), null, new DiffSettings { OnFallback = fallbacks.Add });
            }
            """, "Consumer_" + Guid.NewGuid().ToString("N"), fallbacks);
        Assert.Equal(["Shape"], result.Select(d => d.PropertyPath.ToString()));
        Assert.Equal(DiffFallbackReason.UnknownSubtype, Assert.Single(fallbacks).Reason);
    }

    static ImmutableArray<Difference> Run(string library, string consumer, string consumerName, List<DiffFallback> fallbacks)
    {
        var libraryCompilation = GeneratorTests.Compilation(library);
        using var libraryImage = new MemoryStream();
        Assert.True(libraryCompilation.Emit(libraryImage, cancellationToken: TestContext.Current.CancellationToken).Success);
        var context = new AssemblyLoadContext(null, true);
        var loaded = context.LoadFromStream(new MemoryStream(libraryImage.ToArray()));
        context.Resolving += (_, name) => name.Name == loaded.GetName().Name ? loaded : null;

        var compilation = GeneratorTests.Compilation(consumer).WithAssemblyName(consumerName)
            .AddReferences(MetadataReference.CreateFromImage(libraryImage.ToArray()));
        GeneratorTests.Driver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(output.GetDiagnostics().Concat(diagnostics), d => d.Severity == DiagnosticSeverity.Error);
        using var image = new MemoryStream();
        var emitted = output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        try { return (ImmutableArray<Difference>)context.LoadFromStream(new MemoryStream(image.ToArray())).GetType("Scenario")!.GetMethod("Run")!.Invoke(null, [fallbacks])!; }
        finally { context.Unload(); }
    }
}
