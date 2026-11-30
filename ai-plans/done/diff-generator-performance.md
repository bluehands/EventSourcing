# Diff generator IDE performance: done

Status: done (steps 1-3). Step 4 was not justified by the measurements.

## Problem

DiffGenerator.Initialize used hosts.Collect().Combine(context.CompilationProvider). On every edit, the generator rebuilt every comparison class from scratch, scanned all types of the assembly once per comparison class to find subtypes, and re-added every generated source, even when unchanged.

## Implemented

- **Equatable model per comparison class.** The pipeline is now hosts.Combine(index).Select(Emit). The model (HostModel) holds the hint name, the generated source text and the diagnostics as equatable data (descriptor id, message arguments, file path, text span and line span); it contains no ISymbol, Location or Compilation. RegisterSourceOutput only reports diagnostics and adds the source, so Roslyn skips it when the model is unchanged.
- **One subtype index per compilation.** SubtypeIndex maps each base type/interface to its non-abstract, closed derived types. It is built lazily on first use, once per compilation, so projects without comparison classes never scan their types.
- **One output per host.** Partial declarations carrying the attribute produce a single model: only the declaration of the first [Diff] attribute is primary.
- **Tracking names** Hosts, Index, Models make the steps observable in tests (	rackIncrementalGeneratorSteps).
- Generated output is byte-identical to before for all existing scenarios (compared against a snapshot of the generated text of every generator test model).

## Measurement

Synthetic compilation: 50 files, 40 record types each (2,000 types, 50 comparison classes, abstract base per host, List<string> and nested properties), GeneratorTests-style compilation, release build, tracking enabled. Each scenario edits the compilation 7 times on the same driver; median per RunGenerators call. Machine-dependent, compare only relative numbers.

Before (hosts.Collect().Combine(CompilationProvider)):

```text
initial run (2000 types, 50 comparison classes): 1093 ms
method body edit: median 3388,9 ms, min 3063,6 ms, max 4817,8 ms (models n/a)
add subtype: median 3370,5 ms, min 2183,9 ms, max 3572,5 ms (models n/a)
change property type: median 3383,7 ms, min 3291,3 ms, max 3565,3 ms (models n/a)
```

After:

```text
initial run (2000 types, 50 comparison classes): 314 ms
method body edit: median 1259,5 ms, min 640,8 ms, max 2819,5 ms (models Unchanged:50)
add subtype: median 1066,2 ms, min 969,2 ms, max 1139,1 ms (models Unchanged:49,Modified:1)
change property type: median 1030,6 ms, min 719,4 ms, max 1279,1 ms (models Unchanged:49,Modified:1)
```

Models after an edit: a method-body edit leaves all 50 models Unchanged; adding a subtype or changing a property type modifies only the affected host's model. Remaining time per edit is dominated by rebuilding the 50 models from the new compilation (semantic data cannot be compared before it is read) and by Roslyn itself. Step 4 (syntax-based subtype discovery) would not avoid that work, so it was not pursued.

Reproduce with the explicit test GeneratorIncrementalityTests.Measure_generator_timings_on_a_large_synthetic_compilation (xUnit `Explicit`; run with `--explicit only`). Set `DIFF_GENERATOR_DLL` to measure another build of the generator, e.g. a baseline. It writes diff-generator-timings.txt to the temp folder. Not part of the regular run because absolute times are machine-dependent.

## Acceptance (covered by GeneratorIncrementalityTests)

- Editing a method body leaves all models Unchanged and the generated tree identical.
- Adding a subtype or changing a property type in another file regenerates only the affected host.
- Regenerates_when_a_property_changes_on_the_same_driver still passes.
- Diagnostics are reported again after unrelated edits; partial declarations with the attribute generate once.

## Diagnostics keep real source locations

Diagnostics are stored in the model as equatable data (id, arguments, file path, spans). They are reported by a second RegisterSourceOutput that combines the collected diagnostics with the compilation and maps each one back to a syntax-tree location (looked up by file path; an external-file location is only the fallback). #pragma warning disable ESDIFFnnn and SuppressMessage therefore still suppress them and IDE locations stay in source. This step reruns on every edit but is cheap; the source output depends only on the models and stays Unchanged. Covered by Diagnostics_have_in_source_locations and Pragma_and_SuppressMessage_suppress_generator_diagnostics.