# Tree diff for immutable collections: open

Status: open, candidate for 1.2. Experimental opt-in, off by default. Not part of 1.1.0.

## Problem

Dictionary diffs are O(n) in the number of entries, even when old and new share almost everything. Projections built on `ImmutableDictionary` produce exactly that: each event replaces a few entries, and the rest of the tree is shared by reference.

Measured in ScriptRunner's `Executions.Diff` (about 9–10K live executions, full-state diff on every event, 100K-event exec mix, see `C:\Projects\DiffReplayBench`):

| variant | total | mean µs | B/call |
|---|---:|---:|---:|
| old in-repo generator | 148 s | 1,481 | 937 |
| 1.1.0 with F1 (`Count`-based additions skip) | 95 s | 954 | 591 |
| tree diff prototype | 0.2 s | 2.0 | 2,625 |

The path hash (`FCD6BF0915CB`) is identical in all variants. Nearly all remaining time in the linear diff is enumeration and lookups in the BCL dictionary, not collector code.

## Idea

Walk the persistent trees of old and new in parallel with two cursors in key-hash order. Whenever both cursors reach the same node reference, skip the whole subtree. Cost becomes O(changes × log n). It stays a full-state diff: every difference between the two states is found, no matter how a projection produced them.

Prototype: `C:\Users\wiedemann\AppData\Local\Temp\opencode\diff-analysis\pkgpatch\src\Bluehands.StructuralDiff\TreeDiff.cs`, wired from `Dictionary(ImmutableDictionary…)` after the comparer check.

## Risks

- **Private BCL internals.** The prototype uses compiled accessors over private `ImmutableDictionary` members (`_root`, `SortedInt32KeyNode`, `HashBucket`). Any .NET release may change them.
- **Trimming and Native AOT.** Reflection on private members is likely incompatible; must be detected and fall back.
- **Ordering.** Removed and added entries come out in hash order, not enumeration order. Path sets are equal, sequences are not. Must be documented or normalized.

## Design requirements

1. **Opt-in, marked experimental.** For example an option on `[Diff]` or `DiffSettings`; off by default. Mark with `[Experimental("SDIFF…")]` so consumers acknowledge it.
2. **Safe fallback.** Resolve accessors once per closed type. If anything is missing or has an unexpected shape, use the linear path silently (optionally report through `OnFallback`).
3. **Guard test** that fails when the .NET layout changes, so a framework update can't silently turn the feature off.
4. **Same results as the linear path.** Same comparer branch only. `HasDifferences` exact. Ignores, `Stopped` and key rewriting behave as today.
5. **Unwrapping wrappers.** Consumers often wrap the immutable dictionary (ScriptRunner's `ConfigCollection` exposes `.Items`), so the generator picks the `IReadOnlyDictionary` overload. Add a generator option such as `[Diff(typeof(ExecutionCollection), DictionarySource = nameof(ExecutionCollection.Items))]` that emits a null/reference precheck on the wrapper, then calls the exact overload on the unwrapped dictionaries. This also removes the two boxed enumerators per call (~337 B).
6. **Allocation.** Pool cursor stacks and lists in the collector; the prototype allocates ~2.6 KB per call from closures, stacks and lists.

## Possible extensions

`ImmutableHashSet` and `ImmutableSortedDictionary` share the node structure and could use the same walk. In ScriptRunner, the ChangeLog collections (Actions, Queries, Credentials) would benefit too.

## Acceptance checks

- Diff results equal the linear path for: unchanged, changed value, added, removed, hash-collision buckets, different comparers (falls back), empty/null transitions, ignored keys.
- Guard test for the internal layout.
- Fallback test with the accessors forced missing.
- Package benchmark: large dictionary with one change, before/after.
- ScriptRunner replay: exec mix path hash unchanged, time and allocation reported.
- README documents the experimental status, ordering, and AOT/trimming limits.
