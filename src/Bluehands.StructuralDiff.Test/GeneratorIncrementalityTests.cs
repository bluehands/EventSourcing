using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Bluehands.StructuralDiff.Test;

public class GeneratorIncrementalityTests
{
    const string ModelsStep = "Models";

    static string ModelFile(int host, string extra = "", string nextType = "Item{h}_1") =>
        $$"""
        using Bluehands.StructuralDiff;
        public abstract record Base{{host}}(int Id);
        public record Item{{host}}_0(int Id, string Name, {{nextType.Replace("{h}", host.ToString())}}? Next) : Base{{host}}(Id);
        public record Item{{host}}_1(int Id, string Name) : Base{{host}}(Id);
        {{extra}}
        [Diff(typeof(Base{{host}}))] public static partial class Comparisons{{host}};
        """;

    static CSharpCompilation Synthetic(int hosts, out SyntaxTree[] trees)
    {
        var compilation = GeneratorTests.Compilation("");
        trees = Enumerable.Range(0, hosts).Select(h => Parse(ModelFile(h), $"Model{h}.cs")).ToArray();
        return compilation.RemoveAllSyntaxTrees().AddSyntaxTrees(trees).AddSyntaxTrees(Parse(Util(1), "Util.cs"));
    }

    static string Util(int value) => $"public static class Util {{ public static int Value() {{ return {value}; }} }}";

    static SyntaxTree Parse(string text, string path) =>
        CSharpSyntaxTree.ParseText(text, path: path, cancellationToken: TestContext.Current.CancellationToken);

    static GeneratorDriver TrackingDriver(IIncrementalGenerator? generator = null) => CSharpGeneratorDriver.Create(
        [(generator ?? new SourceGenerator.DiffGenerator()).AsSourceGenerator()], driverOptions:
        new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    static IncrementalStepRunReason[] ModelReasons(GeneratorDriver driver) =>
        driver.GetRunResult().Results[0].TrackedSteps[ModelsStep].SelectMany(s => s.Outputs).Select(o => o.Reason).ToArray();

    [Fact]
    public void Editing_a_method_body_leaves_models_unchanged_and_the_generated_tree_identical()
    {
        var compilation = Synthetic(3, out _);
        var driver = TrackingDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var before = driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()).ToArray();
        Assert.Equal(3, before.Length);
        Assert.All(ModelReasons(driver), r => Assert.Equal(IncrementalStepRunReason.New, r));

        var edited = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Single(t => t.FilePath == "Util.cs"), Parse(Util(2), "Util.cs"));
        driver = driver.RunGenerators(edited, TestContext.Current.CancellationToken);

        Assert.All(ModelReasons(driver), r => Assert.True(r is IncrementalStepRunReason.Unchanged or IncrementalStepRunReason.Cached, r.ToString()));
        Assert.Equal(before, driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()));
    }

    [Fact]
    public void Adding_a_subtype_in_another_file_regenerates_only_the_affected_host()
    {
        var compilation = Synthetic(3, out _);
        var driver = TrackingDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var edited = compilation.AddSyntaxTrees(Parse("public record Item1_2(int Id, string Name, string Extra) : Base1(Id);", "Extra.cs"));
        driver = driver.RunGenerators(edited, TestContext.Current.CancellationToken);

        Assert.Equal([IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Modified, IncrementalStepRunReason.Unchanged], ModelReasons(driver));
        var generated = driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.Contains("Comparisons1")).ToString();
        Assert.Contains("oldValue.@Extra", generated);
    }

    [Fact]
    public void Changing_a_property_type_in_another_file_regenerates_only_the_affected_host()
    {
        var compilation = Synthetic(3, out var trees);
        var driver = TrackingDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var edited = compilation.ReplaceSyntaxTree(trees[2], Parse(ModelFile(2, "public record Other2(int Value);", "Other2"), "Model2.cs"));
        driver = driver.RunGenerators(edited, TestContext.Current.CancellationToken);

        Assert.Equal([IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Unchanged, IncrementalStepRunReason.Modified], ModelReasons(driver));
        var generated = driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.Contains("Comparisons2")).ToString();
        Assert.Contains("global::Other2?", generated);
    }

    [Fact]
    public void Diagnostics_are_reported_again_after_unrelated_edits()
    {
        var compilation = GeneratorTests.Compilation("""
            using Bluehands.StructuralDiff;
            public record Model(string Name);
            [Diff(typeof(Model), "Nmae")] public static partial class Comparisons;
            """);
        var driver = TrackingDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        Assert.Contains(driver.GetRunResult().Diagnostics, d => d.Id == "SDIFF005");
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(Parse(Util(1), "Util.cs")), TestContext.Current.CancellationToken);
        Assert.Contains(driver.GetRunResult().Diagnostics, d => d.Id == "SDIFF005");
        Assert.All(ModelReasons(driver), r => Assert.True(r is IncrementalStepRunReason.Unchanged or IncrementalStepRunReason.Cached));
    }

    [Fact]
    public void Diagnostics_have_in_source_locations()
    {
        var compilation = GeneratorTests.Compilation("""
            using Bluehands.StructuralDiff;
            public record Model(string Name);

            [Diff(typeof(Model), "Nmae")] public static partial class Comparisons;
            """);
        var driver = TrackingDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);
        var diagnostic = Assert.Single(driver.GetRunResult().Diagnostics, d => d.Id == "SDIFF005");
        Assert.True(diagnostic.Location.IsInSource);
        Assert.Equal(3, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Same(compilation.SyntaxTrees.Single(), diagnostic.Location.SourceTree);
    }

    [Theory]
    [InlineData("#pragma warning disable SDIFF005\n")]
    [InlineData("[System.Diagnostics.CodeAnalysis.SuppressMessage(\"Bluehands.StructuralDiff\", \"SDIFF005\")]\n")]
    public void Pragma_and_SuppressMessage_suppress_generator_diagnostics(string suppression)
    {
        var compilation = GeneratorTests.Compilation($$"""
            using Bluehands.StructuralDiff;
            public record Model(string Name);
            {{suppression}}[Diff(typeof(Model), "Nmae")] public static partial class Comparisons;
            """);
        var driver = TrackingDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics.Where(d => d.Id == "SDIFF005" && !d.IsSuppressed));
    }

    [Fact]
    public void Partial_declarations_with_the_attribute_generate_once()
    {
        var driver = TrackingDriver().RunGenerators(GeneratorTests.Compilation("""
            using Bluehands.StructuralDiff;
            public record A(int V);
            public record B(int V);
            [Diff(typeof(A))] public static partial class Comparisons;
            [Diff(typeof(B))] public static partial class Comparisons;
            """), TestContext.Current.CancellationToken);
        Assert.Single(driver.GetRunResult().GeneratedTrees);
        Assert.Empty(driver.GetRunResult().Diagnostics);
    }

    // Timing measurement; run explicitly (it is not part of the regular run because absolute times are machine-dependent).
    // Set DIFF_GENERATOR_DLL to measure another build of the generator, e.g. a baseline.
    [Fact(Explicit = true)]
    public void Measure_generator_timings_on_a_large_synthetic_compilation()
    {
        IIncrementalGenerator? generator = null;
        if (Environment.GetEnvironmentVariable("DIFF_GENERATOR_DLL") is { Length: > 0 } dll)
        {
            var assembly = new AssemblyLoadContext("baseline").LoadFromAssemblyPath(dll);
            generator = (IIncrementalGenerator)Activator.CreateInstance(assembly.GetType("Bluehands.StructuralDiff.SourceGenerator.DiffGenerator")!)!;
        }

        const int hosts = 50, typesPerHost = 40;
        var cancellation = TestContext.Current.CancellationToken;
        SyntaxTree[] trees = Enumerable.Range(0, hosts).Select(h => Parse(LargeFile(h, typesPerHost), $"Model{h}.cs")).ToArray();
        var compilation = GeneratorTests.Compilation("").RemoveAllSyntaxTrees().AddSyntaxTrees(trees).AddSyntaxTrees(Parse(Util(0), "Util.cs"));
        Assert.Empty(compilation.GetDiagnostics(cancellation).Where(d => d.Severity == DiagnosticSeverity.Error));

        var driver = TrackingDriver(generator);
        var watch = Stopwatch.StartNew();
        driver = driver.RunGenerators(compilation, cancellation);
        var report = new List<string> { $"initial run ({hosts * typesPerHost} types, {hosts} comparison classes): {watch.ElapsedMilliseconds} ms" };

        var scenarios = new (string Name, Func<int, Compilation, Compilation> Edit)[]
        {
            ("method body edit", (n, c) => c.ReplaceSyntaxTree(c.SyntaxTrees.Single(t => t.FilePath == "Util.cs"), Parse(Util(n), "Util.cs"))),
            ("add subtype", (n, c) => c.AddSyntaxTrees(Parse($"public record Added{n}(int Id, string Name, string X) : Base7(Id);", $"Added{n}.cs"))),
            ("change property type", (n, c) => c.ReplaceSyntaxTree(c.SyntaxTrees.Single(t => t.FilePath == "Model9.cs"),
                Parse(LargeFile(9, typesPerHost, n % 2 == 0 ? "string" : "int"), "Model9.cs"))),
        };
        foreach (var (name, edit) in scenarios)
        {
            var samples = new List<double>();
            var current = (Compilation)compilation;
            for (var run = 1; run <= 7; run++)
            {
                current = edit(run, current);
                watch.Restart();
                driver = driver.RunGenerators(current, cancellation);
                samples.Add(watch.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            var reasons = driver.GetRunResult().Results[0].TrackedSteps.TryGetValue(ModelsStep, out var steps)
                ? string.Join(",", steps.SelectMany(s => s.Outputs).GroupBy(o => o.Reason).Select(g => $"{g.Key}:{g.Count()}")) : "n/a";
            report.Add($"{name}: median {samples[samples.Count / 2]:F1} ms, min {samples[0]:F1} ms, max {samples[^1]:F1} ms (models {reasons})");
        }
        TestContext.Current.SendDiagnosticMessage(string.Join(Environment.NewLine, report));
        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "diff-generator-timings.txt"), report);
    }

    static string LargeFile(int host, int types, string tail = "int")
    {
        var text = new System.Text.StringBuilder("using Bluehands.StructuralDiff;\nusing System.Collections.Generic;\n");
        text.AppendLine($"public abstract record Base{host}(int Id);");
        for (var i = 0; i < types - 1; i++)
            text.AppendLine($"public record Item{host}_{i}(int Id, string Name, List<string> Tags, Item{host}_{i + 1}? Next) : Base{host}(Id);");
        text.AppendLine($"public record Item{host}_{types - 1}(int Id, {tail} Tail) : Base{host}(Id);");
        text.AppendLine($"[Diff(typeof(Base{host}))] public static partial class Comparisons{host};");
        return text.ToString();
    }
}
