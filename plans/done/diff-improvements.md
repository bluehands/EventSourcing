# Diff package improvements: done

> Note: the package was later renamed from `Bluehands.EventSourcing.Diff` (namespace `EventSourcing.Diff`, diagnostics `ESDIFF###`) to `Bluehands.StructuralDiff` (`SDIFF###`). Names in this and related plans use the new names.

Completed parts of the original improvement plan. Open items are in `../open/diff-improvements.md`.

## Sets compared by membership

Part of the original "unordered comparison" item. `ISet<T>`/`IReadOnlySet<T>` properties are compared with `SetEquals`; differing elements are reported as `Added`/`Removed` at the set path. Set elements are not traversed. Implemented in `diff-fixes.md`, step 3.

## Unordered comparison for atomic collections

Done in 1.1.0, replacing the open "unordered comparison for atomic lists" item. Implemented differently from the original plan:

- **Configuration:** compile time, `[Diff(typeof(T), Unordered = [nameof(T.Tags)])]`, per comparison class and declaring type (also subclasses and implementations). Callers needing ordered and unordered semantics for the same model use two comparison classes.
- **Semantics:** multiset with default element equality; duplicates counted, `null` elements supported. Reordering alone produces no difference.
- **Reporting:** one row per surplus element at the collection path, like sets (`Removed` in old order, then `Added` in new order), instead of the planned single whole-collection difference. This fits the existing set reporting and lets consumers such as change logs render per-element rows.
- **Restrictions:** complex elements without `MatchBy` and dictionaries are rejected (`SDIFF009`); unknown or non-collection names are `SDIFF008`. Elements with a custom `Diff` are not atomic, so custom element comparisons are never bypassed. Null/empty/default transitions behave as for ordered collections.
- **Not done:** a custom `IEqualityComparer<T>` for elements (see the open plan).

Covered by `UnorderedTests` and a benchmark scenario. Documented in the package README, "Unordered collections".

## Key-based matching for complex collections

Done via `[Diff(typeof(T), MatchBy = nameof(T.Id))]` (`SDIFF006`/`SDIFF007`, `CollectionDiff.Keyed`). Implemented in `diff-fixes.md`, step 4.

- Explicit key selection per element type, also applied to subclasses and implementations.
- Matched objects are compared recursively with keyed paths such as `Customers[customerId].Address.City`.
- Additions and removals affect only their key; reordering produces no differences.
- Duplicate keys, null keys and null elements throw `InvalidOperationException` naming the path.
- Path exclusions work for added, removed and modified entries.

## Explicit difference kinds

Done: `DifferenceKind { Changed, Added, Removed }`, `Difference.Kind` (defaults to `Changed`) and the factories `Difference.Changed/Added/Removed`. Added and removed null-valued dictionary entries are now distinguishable. Implemented in `diff-fixes.md`, step 1.

## Diagnostics and dictionary hardening (done parts)

- **Ignored property names:** `SDIFF005` warns when an ignored name matches no public instance property of the type, its base types or interfaces.
- **Dictionary interfaces:** `IDictionary<TKey, TValue>` is matched by key like `IReadOnlyDictionary<TKey, TValue>`; types implementing both use the read-only interface.
- **Conflicting interface properties:** `SDIFF004` reports ambiguous inherited properties; ignoring the property resolves it, and `new` redeclarations are not ambiguous.
- **Custom comparisons and ignored paths:** generated call sites check ignored paths before invoking custom code (`DiffCollector.Enter`), for properties, dictionary values and collection elements. Implemented in `diff-runtime-performance.md`.

## Measure allocations before optimizing

Done and replaced by `diff-runtime-performance.md`: benchmark project `src/Bluehands.StructuralDiff.Benchmarks`, allocation-free comparisons for unchanged states, and `HasDifferences`.

## Mixed nullable generic usages

Done: the same generic type used with different nullable annotations (Box<string> and Box<string?>, List<Leaf> and List<Leaf?>, ImmutableArray, dictionary values, nested generics, #nullable disable models) is supported. C# cannot overload on nullable annotations, so one CollectDifferences/Diff overload is emitted per type ignoring annotations; the generated body never dereferences annotated values. Call sites that pass the other annotated form raised CS8620 in the generated tree, so the file now carries #pragma warning disable CS8620 when (and only when) such a mix occurs. Box<int> and Box<int?> are distinct types and need no special handling. Covered by Mixed_nullable_* and Nullable_oblivious_models_* in GeneratorTests.

## Dictionary key comparers

Done: keys are matched with the dictionaries' own comparer. When both sides expose a comparer (`Dictionary`, `ImmutableDictionary`, `ConcurrentDictionary`, `FrozenDictionary`) and they differ, the comparison reports a fallback (see below) and matches keys with the new dictionary's comparer. `StringComparer.Ordinal` counts as the default string comparer; comparers that aren't exposed are assumed to match. Covered by `DictionaryComparerTests`.

## Diffs never throw because of data

Done: invalid keyed lists (duplicate/null keys, null elements), dictionaries with different exposed key comparers and unknown runtime subtypes no longer throw. They report a `DiffFallback` through the optional `DiffSettings.OnFallback` callback and fall back to positional comparison, key matching with the new dictionary's comparer and `Equals` respectively. `HasDifferences` now equals `!Diff(...).IsEmpty` exactly; with early stop it may report fewer fallbacks. Covered by the fallback tests in `RuntimeTests`, `DictionaryComparerTests` and `GeneratorTests`.

## Review fixes

- Sets with different exposed comparers (HashSet, ImmutableHashSet, FrozenSet) report KeyComparerMismatch; membership is decided by the new set's comparer.
- Declined: buffering single-pass inputs for the keyed positional fallback. Immutable models use repeatable collections, buffering would allocate on every keyed comparison of non-list inputs, and the same model instance is compared repeatedly (previous → current, current → next), so a single-pass collection breaks on the next comparison anyway; the requirement is documented instead.
- Generated code casts to the declaring type when a more-derived member hides the diffed property (((global::Base)oldValue).Name).
