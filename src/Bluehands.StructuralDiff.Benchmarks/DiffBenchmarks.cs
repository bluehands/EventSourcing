using BenchmarkDotNet.Attributes;
using Bluehands.StructuralDiff;

namespace Bluehands.StructuralDiff.Benchmarks;

[MemoryDiagnoser]
public class DiffBenchmarks
{
    ScenarioData sameReference = null!;
    ScenarioData unchangedSharedCopy = null!;
    ScenarioData equalSeparateInstances = null!;
    ScenarioData oneDeepChange = null!;
    ScenarioData oneKeyedElementChange = null!;
    ScenarioData manyDictionaryChanges = null!;
    ScenarioData unorderedTagsReordered = null!;
    RegistryData largeStructKeyDictionary = null!;
    DiffSettings? settings;

    [Params(false, true)]
    public bool WithIgnoreList { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        sameReference = Scenarios.SameReference();
        unchangedSharedCopy = Scenarios.UnchangedSharedCopy();
        equalSeparateInstances = Scenarios.EqualSeparateInstances();
        oneDeepChange = Scenarios.OneDeepChange();
        oneKeyedElementChange = Scenarios.OneKeyedElementChange();
        manyDictionaryChanges = Scenarios.ManyDictionaryChanges();
        unorderedTagsReordered = Scenarios.UnorderedTagsReordered();
        largeStructKeyDictionary = Scenarios.LargeStructKeyDictionaryOneChange();
        settings = Scenarios.Settings(WithIgnoreList);
    }

    [Benchmark] public object SameReference() => Run(sameReference);
    [Benchmark] public object UnchangedSharedCopy() => Run(unchangedSharedCopy);
    [Benchmark] public object EqualSeparateInstances() => Run(equalSeparateInstances);
    [Benchmark] public object OneDeepChange() => Run(oneDeepChange);
    [Benchmark] public object OneKeyedElementChange() => Run(oneKeyedElementChange);
    [Benchmark] public object ManyDictionaryChanges() => Run(manyDictionaryChanges);

    [Benchmark] public object UnorderedTagsReordered() => Run(unorderedTagsReordered);
    [Benchmark] public bool HasDifferencesUnorderedTagsReordered() => Has(unorderedTagsReordered);

    [Benchmark] public bool HasDifferencesSameReference() => Has(sameReference);
    [Benchmark] public bool HasDifferencesUnchangedSharedCopy() => Has(unchangedSharedCopy);
    [Benchmark] public bool HasDifferencesEqualSeparateInstances() => Has(equalSeparateInstances);
    [Benchmark] public bool HasDifferencesOneDeepChange() => Has(oneDeepChange);
    [Benchmark] public bool HasDifferencesOneKeyedElementChange() => Has(oneKeyedElementChange);
    [Benchmark] public bool HasDifferencesManyDictionaryChanges() => Has(manyDictionaryChanges);

    [Benchmark] public object LargeStructKeyDictionaryOneChange() => Comparisons.Diff(largeStructKeyDictionary.Old, largeStructKeyDictionary.New, null, settings);
    [Benchmark] public bool HasDifferencesLargeStructKeyDictionaryOneChange() => Comparisons.HasDifferences(largeStructKeyDictionary.Old, largeStructKeyDictionary.New, settings);

    object Run(ScenarioData data) => Comparisons.Diff(data.Old, data.New, null, settings);

    bool Has(ScenarioData data) => Comparisons.HasDifferences(data.Old, data.New, settings);
}
