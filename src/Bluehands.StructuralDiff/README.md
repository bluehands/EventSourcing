# Bluehands.StructuralDiff

Source-generated structural comparisons for immutable .NET models. The package contains its runtime and source generator; it does not depend on the event store, command layer, or a persistence provider.

Requires .NET 10. Generated code requires C# 12 or later. The generator targets .NET Standard 2.0 and references Roslyn 4.11.

## Usage

Reference `Bluehands.StructuralDiff`, then declare a top-level, non-generic static partial class:

```csharp
using Bluehands.StructuralDiff;

public record Address(string City);
public record Customer(string Name, Address Address, int Version);

[Diff(typeof(Customer), nameof(Customer.Version))]
public static partial class CustomerComparisons;
```

Call a generated `Diff` overload, or the extension methods for types named in `[Diff]`:

```csharp
var before = new Customer("Alice", new("Paris"), 1);
var after = new Customer("Alice", new("Berlin"), 2);

var differences = CustomerComparisons.Diff(before, after);
// One difference: Address.City, old value "Paris", new value "Berlin".

var same = before.Diff(after);              // extension, same result
bool changed = before.HasDifferences(after); // true
```

Results are `ImmutableArray<Difference>`. Each difference contains `PropertyPath`, `OldValue`, and `NewValue`. Nested model and collection overloads are generated automatically. No `partial` modifier or attributes are required on the models themselves.

## HasDifferences

`HasDifferences(oldValue, newValue, settings)` returns whether any difference exists and stops at the first one, without building a result list. The contract is exact: `HasDifferences(a, b, s) == !Diff(a, b, null, s).IsEmpty`, also for data that needs a fallback (see [Fallbacks](#fallbacks)). Because it stops early, it may report fewer fallbacks to `OnFallback` than `Diff` does.

`Diff` and `HasDifferences` are generated as extension methods (`old.Diff(new)`, `old.HasDifferences(new)`) only for types named in a `[Diff(typeof(T))]` attribute. Overloads generated for types reached only through properties (e.g. `string`, collections) are plain static methods, so they don't appear on common types. `CustomerComparisons.Diff(a, b)` keeps working. `DiffCollector` and `DiffWalk` are public only because generated code uses them; don't call them directly.

## Performance

- Unchanged parts that are the same reference are skipped, so replay states that reuse unchanged substructure are cheap.
- Paths are only built for recorded differences (and custom comparisons).
- Ignore lists are checked without building paths.
- Comparing unchanged states allocates nothing, except keyed lists whose elements are not all reference-identical (they build key lookups).

Measurements are in [the benchmark README](https://github.com/bluehands/EventSourcing/blob/main/src/Bluehands.StructuralDiff.Benchmarks/README.md).

## Comparison contract

- **Objects:** readable public instance properties, including inherited properties, in ordinal property-name order. Indexers, static properties, and inaccessible getters are excluded. Shared references are skipped, so models must not be mutated in place.
- **Atomic values:** non-collection value types, strings, `object`, delegates, and framework types (`System.*`/`Microsoft.*` from referenced assemblies that are not `IEnumerable<T>`, e.g. `Uri`, `Version`, `Type`, `Encoding`, `CultureInfo`, `Exception`) use `EqualityComparer<T>.Default`. Structs are not traversed. A property typed as `object` is compared by equality, not by inspecting its runtime model.
- **Null or runtime-type changes:** one whole-object difference at the current path. A null collection is distinct from an empty collection.
- **Dictionaries:** types implementing `IReadOnlyDictionary<TKey, TValue>` or `IDictionary<TKey, TValue>` are matched by key with the dictionaries' own key comparer, so a case-insensitive dictionary matches case-insensitively. When both sides expose a comparer (`Dictionary`, `ImmutableDictionary`, `ConcurrentDictionary`, `FrozenDictionary`) and they differ, a `KeyComparerMismatch` fallback is reported and keys are matched with the new dictionary's comparer, because the diff describes the transition to the new state. If several old keys collapse onto one new key under that comparer, each old entry is compared with that new entry at its own old-key path. Only when both sides expose a comparer is a mismatch detected. Comparers that aren't exposed (e.g. `ReadOnlyDictionary`, custom implementations) are assumed to match. Removed and modified entries follow old enumeration order; additions follow new enumeration order.
- **Sets:** types implementing `IReadOnlySet<T>` or `ISet<T>` are compared by membership (`SetEquals`), ignoring order. Differences are reported at the set path as `Removed` (old elements missing from the new set) then `Added`; elements are not traversed. When both sets expose a comparer (`HashSet`, `ImmutableHashSet`, `FrozenSet`) and they differ, a `KeyComparerMismatch` fallback is reported and membership is decided by the new set's comparer: old elements the new set doesn't contain are `Removed`, new elements no old element equals under that comparer are `Added`; several old elements collapsing onto one new element are not reported as removed. Hidden comparers (e.g. `SortedSet`, custom sets) are assumed to match.
- **Enumerables:** types implementing `IEnumerable<T>` are ordered. Atomic-element collections report a whole-collection difference; complex elements are compared by index, with positions past the shorter list reported as `Added`/`Removed`. Insertions/removals can therefore produce positional differences (use key-based matching or [`Unordered`](#unordered-collections) to avoid this). Enumerables must be finite, safe to enumerate and enumerable more than once (key-based matching enumerates again when it falls back to positions).
- **Nullable structs and immutable arrays:** `T?` is compared like `T` when both have values (e.g. `ImmutableArray<int>?`); a null transition is one `Changed`. Default and empty immutable arrays are distinct; a default/non-default transition is one whole-array difference.
- **Nullable annotations:** a generic type used with different reference nullability (e.g. `Box<string>` and `Box<string?>`, `List<Leaf>` and `List<Leaf?>`) shares one generated comparison, since C# can't overload on annotations. Models in `#nullable disable` contexts are supported.
- **Polymorphism:** accessible, closed, concrete subclasses and interface implementations declared in the consumer assembly or in the assembly that declares the base type are discovered automatically (internal ones only with `InternalsVisibleTo`), most-specific first. Concrete base instances are compared normally. Two distinct instances of an unknown runtime subtype report an `UnknownSubtype` fallback and are compared with `Equals` (one `Changed` at their path if not equal), so changes are not silently lost. Subtypes declared in a third assembly are not discovered; use a declaration in the subtype's assembly, `TreatAsValue` or a custom comparison for external/open hierarchies to compare them structurally or deliberately.
- **Graphs:** acyclic immutable models only. Recursive model *definitions* are supported, but comparing distinct cyclic object graphs is not. Getters and custom comparisons can throw; exceptions propagate.

Results hold references to the original values, not serialized snapshots; the result is not an executable patch format. Values can contain secrets: filter or format them before logging.

`Difference.Kind` is `Added` or `Removed` for membership: dictionary entries, list positions past the shorter list, set elements, and keyed elements (`OldValue` or `NewValue` is `null` respectively, so null-valued entries stay distinguishable). Everything else is `Changed`, including null transitions, runtime-type changes, and whole-collection differences.

## Fallbacks

Diffs don't throw because of the data they compare (only for API misuse, such as null arguments, or exceptions from your own getters, custom comparisons and callbacks). Where data can't be compared the usual way, the comparison takes a defined fallback and still returns a result:

| Reason | Cause | Fallback |
|---|---|---|
| `DuplicateKey` | Keyed list contains a key twice | Positional comparison of the list |
| `NullKey` | Keyed list element has a null key | Positional comparison of the list |
| `NullElement` | Keyed list contains a null element | Positional comparison of the list |
| `KeyComparerMismatch` | Dictionaries or sets expose different comparers | Keys/members matched with the new collection's comparer |
| `UnknownSubtype` | Two distinct instances of a runtime type unknown to the generator | `Equals`; `Changed` if not equal |

Fallbacks are silent unless you set `DiffSettings.OnFallback`. It is called synchronously with a `DiffFallback` (`Path`, `Reason`, `Message`), once per affected collection or value and call; the path is only built when a fallback occurs. Exceptions thrown by the callback propagate. Callbacks must be thread-safe if the settings are shared between threads.

```csharp
var settings = new DiffSettings
{
    OnFallback = f => logger.LogWarning("Diff fallback {Reason} at {Path}: {Message}", f.Reason, f.Path, f.Message)
};
var differences = before.Diff(after, settings: settings);
```

This matters for reactive pipelines and event replay: a single malformed state (a duplicate key in a projection, a subtype from another assembly) degrades one comparison and is logged instead of faulting the observable or aborting the replay.

## Ignore properties and paths

`[Diff(typeof(T), nameof(T.Property))]` excludes a property at generation time. Declarations on base types and interfaces also apply to subclasses/implementations within the same comparison class. Multiple declarations for the same type combine their ignored properties.

For runtime exclusions, build typed paths:

```csharp
var settings = new DiffSettings([
    PropertyPath.Empty.Push("Address"),
    PropertyPath.Empty.Push("Customers").PushKey("internal")
]);
var differences = CustomerComparisons.Diff(before, after, settings: settings);
```

Comparison stops at an exactly ignored path, including its descendants. This applies to dictionary and complex-collection additions/removals too. Ignore an atomic collection at its collection path, not by index. Ignoring `PropertyPath.Empty` excludes the whole root.

Paths have structural equality and immutable `Segments` in root-to-leaf order. `Push`, `PushKey`, and `PushIndex` distinguish properties, dictionary keys, and collection indices. Keys must have stable equality and hash codes. `ToString()` returns a display path such as `Customers[internal].Address.City`; it is not an escaped, round-trippable serialization format.

## Treat a domain type as atomic

```csharp
public interface IEntityId { long Value { get; } }
public record CustomerId(long Value) : IEntityId;

[Diff(typeof(CustomerId))]
[Diff(typeof(IEntityId), TreatAsValue = true)]
public static partial class IdComparisons;
```

`TreatAsValue` applies to the selected type and its subclasses/implementations. This keeps domain IDs at one path without any application-specific rules in the generator.

## Key-based matching

Match complex collection elements by an explicit key instead of position:

```csharp
[Diff(typeof(Order))]
[Diff(typeof(OrderLine), MatchBy = nameof(OrderLine.Id))]
public static partial class OrderComparisons;
```

- `MatchBy` names a readable public instance property (not a collection) and is configured per element type. It applies to subclasses and implementations, so a key on a base interface works for polymorphic lists. Different `MatchBy` values for one type in a comparison class are an error.
- Applies to lists, arrays, immutable arrays, and sets of that element type, and takes precedence over set membership. Order is ignored.
- Matched elements are compared recursively with paths like `Lines[42].Quantity`; unmatched ones are `Removed`/`Added` at `Lines[42]`. Ignored paths apply to keyed entries too.
- Duplicate keys, null keys, and null elements (on either side) don't throw: one fallback (`DuplicateKey`, `NullKey` or `NullElement`) is reported at the collection path and the collection is compared by position, like a list without `MatchBy`. Validation only runs when the lists are not element-for-element reference-identical; identical lists return early without a fallback.

## Unordered collections

Ignore element order of atomic-element collection properties, configured at compile time:

```csharp
public record Customer(string Name, ImmutableArray<string> Tags);

[Diff(typeof(Customer), Unordered = [nameof(Customer.Tags)])]
public static partial class CustomerComparisons;
```

- Applies to the named collection properties of the type, its subclasses and implementations within the comparison class; multiple declarations combine. An ignored property wins. Other properties of the same collection type stay ordered.
- Elements are compared as a multiset (duplicates are counted, `null` elements work). Differences are reported at the collection path, like sets: first `Removed` for each surplus old occurrence (old order), then `Added` for each surplus new occurrence (new order). `["a", "a"]` to `["a"]` is one `Removed` `"a"`.
- Atomic elements include `TreatAsValue` types and exclude elements with a custom `Diff`. Collections with `MatchBy` elements and sets are already order-insensitive; listing them is allowed and changes nothing.
- Null collections, null-versus-empty and default immutable arrays behave as for ordered collections (one `Changed`).
- Complex elements without `MatchBy` (`SDIFF009`) and dictionaries (`SDIFF009`; they are matched by key already) are rejected: use `MatchBy` or `TreatAsValue`. Unknown or non-collection names are `SDIFF008`.
- The setting is per comparison class. To compare the same model ordered in one place and unordered in another, use two comparison classes.

### Whole-collection mode

By default sets and unordered multisets are reported per element. For a before/after display, set `DiffSettings.UnorderedMode` to `UnorderedDiffMode.WholeCollection`: a changed set or unordered multiset is then reported as one `Changed` difference at the collection path, carrying the complete old and new collection. Equal collections (and reordered multisets) report nothing. Keyed (`MatchBy`) collections, dictionaries and ordered collections are not affected.

```csharp
var settings = new DiffSettings { UnorderedMode = UnorderedDiffMode.WholeCollection };
```
## Rewriting keys

Keys in paths (dictionary keys, `MatchBy` keys) can be rewritten after the diff, e.g. to show a display name instead of an id:

```csharp
var differences = OrderComparisons.Diff(oldOrder, newOrder)
    .MapKeys((parent, key) => key is int id ? names[id] : key);
```

- Post-processing only: the diff itself runs on the raw keys. `PropertyPath.MapKeys` does the same for a single path.
- The mapper gets the original (not rewritten) parent path and the original key, and must return a non-null key; return the key itself to keep it. Property and index segments are untouched.
- If nothing changes, the same `PropertyPath` / `ImmutableArray` instance is returned.
- Ignore paths in `DiffSettings` always use raw keys and are not affected.
- Mapped keys may collide (two ids with the same name); handling that is the caller's concern.

## Custom comparisons

Supply a static `Diff` overload in the comparison class (any partial declaration). Its first two parameter types must match, followed by `PropertyPath?` and `DiffSettings?`, returning `ImmutableArray<Difference>`:

```csharp
using System;
using System.Collections.Immutable;

public static partial class CustomerComparisons
{
    public static ImmutableArray<Difference> Diff(
        string? oldValue, string? newValue,
        PropertyPath? path = null, DiffSettings? settings = null)
    {
        path ??= PropertyPath.Empty;
        if (settings?.PathsToIgnore.Contains(path) == true) return [];
        return StringComparer.OrdinalIgnoreCase.Equals(oldValue, newValue)
            ? []
            : [new(path, oldValue, newValue)];
    }
}
```

Custom methods own exclusions below their own path and their returned differences; generated code doesn't call them at an exactly ignored path. Comparing a value with itself never yields differences: custom methods aren't called for reference-equal inputs (including `null` vs `null`), neither for properties nor for collection elements and dictionary values. `null` vs non-null still reaches them, so they must handle it. (Before 1.1.0, custom methods were called for reference-equal properties.) Build results with `Difference.Changed(path, old, new)`, `Difference.Added(path, value)`, and `Difference.Removed(path, value)`; the `Difference` constructor defaults `Kind` to `Changed`. Collections with custom element comparisons are compared element-by-element, rather than bypassing those methods with `SequenceEqual`.

## Diagnostics and limits

| Diagnostic | Meaning |
|---|---|
| `SDIFF001` | Comparison class must be a non-file-local, top-level, non-generic static partial class |
| `SDIFF002` | Unsupported model (reported at the `[Diff]` attribute with the property path): inaccessible/file-local/open type, ref struct, multidimensional array, pointer, or dynamic |
| `SDIFF003` | Invalid custom comparison signature |
| `SDIFF004` | Ambiguous property inherited from several interfaces; ignore it or provide a custom comparison |
| `SDIFF005` | Warning: an ignored property name matches no property of the type |
| `SDIFF006` | Invalid `MatchBy` property (missing, not readable/public/instance, indexer, or a collection) |
| `SDIFF007` | Conflicting `MatchBy` values for the same type |
| `SDIFF008` | `Unordered` names a missing property or a non-collection (including `string`) |
| `SDIFF009` | `Unordered` collection has complex elements without `MatchBy`, or is a dictionary |

Limitations:

- Dictionaries with different key comparers are matched with the new dictionary's comparer; hidden comparers (custom implementations) must match on both sides.
- Structs (including record structs) are not traversed; they are compared by equality.
- Runtime subtypes declared in neither the consumer assembly nor the base type's assembly are compared with `Equals` only.
- Set elements are not traversed; keyed collections ignore order.
- Glob patterns, cycle detection, patch generation, and automatic serialization/redaction are not included.
## Development checks

```powershell
dotnet test --project src/Bluehands.StructuralDiff.Test/Bluehands.StructuralDiff.Test.csproj --configuration Release
dotnet pack src/Bluehands.StructuralDiff/Bluehands.StructuralDiff.csproj --configuration Release --output artifacts/diff-package
./src/Bluehands.StructuralDiff.Test/Test-Package.ps1 -PackageDirectory ./artifacts/diff-package -WorkingDirectory "$env:TEMP/diff-package-smoke"
```

The package smoke check uses an isolated NuGet cache and two consumer assemblies, without project references to this repository. It verifies analyzer loading, shared runtime type identity, nested comparisons of referenced models, packaged XML documentation, framework types, sets, keyed matching, `HasDifferences`, extension methods, a hierarchy declared in the models assembly and compared structurally by the consumer, and the `UnknownSubtype` fallback for runtime subclasses declared in a third assembly.
