using System.Runtime.InteropServices;
using System.Collections.Immutable;
using System.ComponentModel;

namespace Bluehands.StructuralDiff;

/// <summary>Compares two values and records differences into <paramref name="collector"/> at its current path. For generated code.</summary>
public delegate void DiffWalk<in T>(T oldValue, T newValue, DiffCollector collector);

/// <summary>
/// Collects differences while generated code walks two models. For generated code only.
/// Tracks the current location as a segment stack, so paths are materialized only for recorded differences and custom comparisons.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class DiffCollector
{
    [ThreadStatic] static DiffCollector? cached;

    DiffSettings? _settings;
    PropertyPath _start = PropertyPath.Empty;
    bool _stopAtFirst;
    List<Difference>? _list;
    int _depth;
    byte[] _kinds = new byte[16];
    object?[] _values = new object?[16];
    int[] _indices = new int[16];
    IgnoreNode?[] _nodes = new IgnoreNode?[16];
    PropertyPath?[] _paths = new PropertyPath?[16];

    DiffCollector() { }

    /// <summary>The settings of the root call.</summary>
    public DiffSettings? Settings => _settings;

    /// <summary>True in stop-at-first mode once a difference was found. Walks should return when it is set.</summary>
    public bool Stopped { get; private set; }

    /// <summary>The current path: the start path plus the entered segments. Cached per stack level.</summary>
    public PropertyPath Path => Materialize(_depth);

    /// <summary>Collects all differences between two values. Runs <paramref name="walk"/> with a rented collector.</summary>
    public static ImmutableArray<Difference> Collect<T>(T oldValue, T newValue, PropertyPath? path, DiffSettings? settings, DiffWalk<T> walk)
    {
        ArgumentNullException.ThrowIfNull(walk);
        var collector = Rent();
        try
        {
            if (!collector.Init(path, settings, false)) return [];
            walk(oldValue, newValue, collector);
            return collector._list is null ? [] : [.. collector._list];
        }
        finally { Return(collector); }
    }

    /// <summary>Returns whether two values differ, stopping at the first difference. Keyed data after it is not validated.</summary>
    public static bool HasDifferences<T>(T oldValue, T newValue, PropertyPath? path, DiffSettings? settings, DiffWalk<T> walk)
    {
        ArgumentNullException.ThrowIfNull(walk);
        var collector = Rent();
        try
        {
            if (!collector.Init(path, settings, true)) return false;
            walk(oldValue, newValue, collector);
            return collector.Stopped;
        }
        finally { Return(collector); }
    }

    static DiffCollector Rent()
    {
        var collector = cached;
        if (collector is null) return new();
        cached = null;
        return collector;
    }

    static void Return(DiffCollector collector)
    {
        collector.Clear();
        cached = collector;
    }

    bool Init(PropertyPath? path, DiffSettings? settings, bool stopAtFirst)
    {
        _settings = settings;
        _start = path ??= PropertyPath.Empty;
        _stopAtFirst = stopAtFirst;
        _depth = 0;
        Stopped = false;
        _paths[0] = path;
        var node = settings?.IgnoreRoot;
        if (node is not null)
        {
            foreach (var segment in path.Segments)
            {
                node = node.Child(segment);
                if (node is null) break;
            }
            if (node?.Ignored == true) return false;
        }
        _nodes[0] = node;
        return true;
    }

    void Clear()
    {
        System.Array.Clear(_values, 0, _depth + 1);
        System.Array.Clear(_nodes, 0, _depth + 1);
        System.Array.Clear(_paths, 0, _depth + 1);
        _depth = 0;
        _list = null;
        _settings = null;
        _start = PropertyPath.Empty;
    }

    PropertyPath Materialize(int depth)
    {
        var path = _paths[depth];
        if (path is not null) return path;
        return _paths[depth] = PropertyPath.Create(Materialize(depth - 1), _kinds[depth], _values[depth], _indices[depth]);
    }

    void Push(byte kind, object? value, int index, IgnoreNode? node)
    {
        var depth = ++_depth;
        if (depth == _kinds.Length)
        {
            var size = depth * 2;
            System.Array.Resize(ref _kinds, size);
            System.Array.Resize(ref _values, size);
            System.Array.Resize(ref _indices, size);
            System.Array.Resize(ref _nodes, size);
            System.Array.Resize(ref _paths, size);
        }
        _kinds[depth] = kind;
        _values[depth] = value;
        _indices[depth] = index;
        _nodes[depth] = node;
        _paths[depth] = null;
    }

    /// <summary>Enters a property segment. Returns false, pushing nothing, when the child path is ignored.</summary>
    public bool Enter(string property)
    {
        IgnoreNode? child = null;
        if (_nodes[_depth] is { } node)
        {
            child = node.Property(property);
            if (child?.Ignored == true) return false;
        }
        Push(PropertyPath.PropertyKind, property, 0, child);
        return true;
    }

    /// <summary>Enters a key segment. Returns false, pushing nothing, when the child path is ignored.</summary>
    public bool EnterKey(object key)
    {
        IgnoreNode? child = null;
        if (_nodes[_depth] is { } node)
        {
            child = node.Key(key);
            if (child?.Ignored == true) return false;
        }
        Push(PropertyPath.KeyKind, key, 0, child);
        return true;
    }

    /// <summary>Enters an index segment. Returns false, pushing nothing, when the child path is ignored.</summary>
    public bool EnterIndex(int index)
    {
        IgnoreNode? child = null;
        if (_nodes[_depth] is { } node)
        {
            child = node.Index(index);
            if (child?.Ignored == true) return false;
        }
        Push(PropertyPath.IndexKind, null, index, child);
        return true;
    }

    /// <summary>Leaves the segment entered last.</summary>
    public void Exit()
    {
        var depth = _depth;
        _values[depth] = null;
        _nodes[depth] = null;
        _paths[depth] = null;
        _depth = depth - 1;
    }

    bool Begin()
    {
        if (Stopped) return false;
        if (!_stopAtFirst) return true;
        Stopped = true;
        return false;
    }

    void Add(Difference difference) => (_list ??= []).Add(difference);

    /// <summary>Records a changed value at the current path.</summary>
    public void Changed(object? oldValue, object? newValue)
    {
        if (Begin()) Add(new(Path, oldValue, newValue));
    }

    /// <summary>Records a changed child property, unless its path is ignored.</summary>
    public void Changed<T>(string property, T oldValue, T newValue)
    {
        if (_nodes[_depth]?.Property(property)?.Ignored == true) return;
        if (Begin()) Add(new(Path.Push(property), oldValue, newValue));
    }

    /// <summary>Records an added value at the current path.</summary>
    public void Added(object? value)
    {
        if (Begin()) Add(Difference.Added(Path, value));
    }

    /// <summary>Records a removed value at the current path.</summary>
    public void Removed(object? value)
    {
        if (Begin()) Add(Difference.Removed(Path, value));
    }

    /// <summary>Adds the result of a custom comparison. In stop mode a non-empty result stops the walk.</summary>
    public void AddRange(ImmutableArray<Difference> differences)
    {
        if (differences.IsDefaultOrEmpty || Stopped) return;
        if (_stopAtFirst) Stopped = true;
        else (_list ??= []).AddRange(differences);
    }

    bool Precheck(object? oldValue, object? newValue)
    {
        if (Stopped || ReferenceEquals(oldValue, newValue)) return true;
        if (oldValue is null || newValue is null)
        {
            Changed(oldValue, newValue);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Compares dictionaries by key at the current path; removed and added entries are reported as such.
    /// When both dictionaries expose different key comparers, a <see cref="DiffFallbackReason.KeyComparerMismatch"/> fallback is reported
    /// and keys are matched with the new dictionary's comparer, because the diff describes the transition to the new state.
    /// </summary>
    // Enumerating through the interface boxes a struct enumerator once per dictionary (not per entry). Exact overloads below avoid it for the common types;
    // a generic TDict overload cannot, because foreach over a type parameter binds to the interface's GetEnumerator and boxes as well.
    public void Dictionary<TKey, TValue>(IReadOnlyDictionary<TKey, TValue>? oldValue, IReadOnlyDictionary<TKey, TValue>? newValue, DiffWalk<TValue> walk) where TKey : notnull
    {
        if (Precheck(oldValue, newValue)) return;
        if (ComparersDiffer(KeyComparer<TKey, TValue>(oldValue), KeyComparer<TKey, TValue>(newValue), out var newComparer))
            DictionaryNewComparer(oldValue!, newValue!, newComparer, walk);
        else DictionaryEntries(oldValue!, newValue!, walk);
    }

    void DictionaryEntries<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> oldValue, IReadOnlyDictionary<TKey, TValue> newValue, DiffWalk<TValue> walk) where TKey : notnull
    {
        var removed = 0;
        foreach (var pair in oldValue)
        {
            if (Stopped) return;
            if (!DictionaryOld(pair.Key, pair.Value, newValue, walk)) removed++;
        }
        // Counts tell how many new keys are absent from the old dictionary, so the additions pass can be skipped or cut short.
        var additions = newValue.Count - (oldValue.Count - removed);
        if (additions == 0) return;
        foreach (var pair in newValue)
        {
            if (Stopped) return;
            if (DictionaryNew(pair.Key, pair.Value, oldValue) && --additions == 0) return;
        }
    }

    /// <summary>Compares dictionaries by key, like the <see cref="IReadOnlyDictionary{TKey, TValue}"/> overload.</summary>
    public void Dictionary<TKey, TValue>(IDictionary<TKey, TValue>? oldValue, IDictionary<TKey, TValue>? newValue, DiffWalk<TValue> walk) where TKey : notnull
    {
        if (Precheck(oldValue, newValue)) return;
        if (ComparersDiffer(KeyComparer<TKey, TValue>(oldValue), KeyComparer<TKey, TValue>(newValue), out var newComparer))
            DictionaryNewComparer(oldValue!, new ReadOnlyDictionaryAdapter<TKey, TValue>(newValue!), newComparer, walk);
        else DictionaryEntries(new ReadOnlyDictionaryAdapter<TKey, TValue>(oldValue!), new ReadOnlyDictionaryAdapter<TKey, TValue>(newValue!), walk);
    }

    /// <summary>Allocation-free overload for <see cref="ImmutableDictionary{TKey, TValue}"/>; call it with the exact static type.</summary>
    public void Dictionary<TKey, TValue>(ImmutableDictionary<TKey, TValue>? oldValue, ImmutableDictionary<TKey, TValue>? newValue, DiffWalk<TValue> walk) where TKey : notnull
    {
        if (Precheck(oldValue, newValue)) return;
        if (ComparersDiffer(oldValue!.KeyComparer, newValue!.KeyComparer, out var newComparer))
        {
            DictionaryNewComparer(oldValue, newValue!, newComparer, walk);
            return;
        }
        var removed = 0;
        foreach (var pair in oldValue)
        {
            if (Stopped) return;
            if (!DictionaryOld(pair.Key, pair.Value, newValue, walk)) removed++;
        }
        // Counts tell how many new keys are absent from the old dictionary, so the additions pass can be skipped or cut short.
        var additions = newValue.Count - (oldValue.Count - removed);
        if (additions == 0) return;
        foreach (var pair in newValue)
        {
            if (Stopped) return;
            if (DictionaryNew(pair.Key, pair.Value, oldValue) && --additions == 0) return;
        }
    }

    /// <summary>Allocation-free overload for <see cref="System.Collections.Generic.Dictionary{TKey, TValue}"/>; call it with the exact static type.</summary>
    public void Dictionary<TKey, TValue>(Dictionary<TKey, TValue>? oldValue, Dictionary<TKey, TValue>? newValue, DiffWalk<TValue> walk) where TKey : notnull
    {
        if (Precheck(oldValue, newValue)) return;
        if (ComparersDiffer(oldValue!.Comparer, newValue!.Comparer, out var newComparer))
        {
            DictionaryNewComparer(oldValue, newValue!, newComparer, walk);
            return;
        }
        var removed = 0;
        foreach (var pair in oldValue)
        {
            if (Stopped) return;
            if (!DictionaryOld(pair.Key, pair.Value, newValue, walk)) removed++;
        }
        // Counts tell how many new keys are absent from the old dictionary, so the additions pass can be skipped or cut short.
        var additions = newValue.Count - (oldValue.Count - removed);
        if (additions == 0) return;
        foreach (var pair in newValue)
        {
            if (Stopped) return;
            if (DictionaryNew(pair.Key, pair.Value, oldValue) && --additions == 0) return;
        }
    }

    static IEqualityComparer<TKey>? KeyComparer<TKey, TValue>(object? dictionary) where TKey : notnull => dictionary switch
    {
        Dictionary<TKey, TValue> d => d.Comparer,
        ImmutableDictionary<TKey, TValue> d => d.KeyComparer,
        System.Collections.Concurrent.ConcurrentDictionary<TKey, TValue> d => d.Comparer,
        System.Collections.Frozen.FrozenDictionary<TKey, TValue> d => d.Comparer,
        _ => null
    };

    // Keys are matched with the dictionaries' own comparers. With different comparers, the new dictionary's comparer decides.
    static bool ComparersDiffer<TKey>(IEqualityComparer<TKey>? oldComparer, IEqualityComparer<TKey>? newComparer, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IEqualityComparer<TKey>? newOut)
    {
        newOut = newComparer;
        return oldComparer is not null && newComparer is not null && !Normalize(oldComparer).Equals(Normalize(newComparer));

        static object Normalize(IEqualityComparer<TKey> comparer) =>
            typeof(TKey) == typeof(string) && ReferenceEquals(comparer, StringComparer.Ordinal) ? EqualityComparer<string>.Default : comparer;
    }

    // Several old keys can collapse onto one new key; each old entry is then compared with that new entry at its own old-key path.
    void DictionaryNewComparer<TKey, TValue>(IEnumerable<KeyValuePair<TKey, TValue>> oldValue, IReadOnlyDictionary<TKey, TValue> newValue, IEqualityComparer<TKey> newComparer, DiffWalk<TValue> walk) where TKey : notnull
    {
        if (_settings?.OnFallback is { } callback)
            callback(new(Path, DiffFallbackReason.KeyComparerMismatch,
                $"The dictionaries at '{Path}' use different key comparers; keys are matched with the new dictionary's comparer."));
        var oldKeys = new HashSet<TKey>(newComparer);
        foreach (var pair in oldValue)
        {
            if (Stopped) return;
            oldKeys.Add(pair.Key);
            DictionaryOld(pair.Key, pair.Value, newValue, walk);
        }
        foreach (var pair in newValue)
        {
            if (Stopped) return;
            if (oldKeys.Contains(pair.Key) || !EnterKey(pair.Key)) continue;
            Added(pair.Value);
            Exit();
        }
    }
    // Entering a key boxes struct keys, so values that are the same reference (shared between states) are skipped before.
    bool DictionaryOld<TKey, TValue>(TKey key, TValue value, IReadOnlyDictionary<TKey, TValue> newValue, DiffWalk<TValue> walk) where TKey : notnull
    {
        var found = newValue.TryGetValue(key, out var updated);
        if (found && Same(value, updated!) || !EnterKey(key)) return found;
        if (found) walk(value, updated!, this);
        else Removed(value);
        Exit();
        return found;
    }

    static bool Same<T>(T oldValue, T newValue) => !typeof(T).IsValueType && ReferenceEquals(oldValue, newValue);

    bool DictionaryNew<TKey, TValue>(TKey key, TValue value, IReadOnlyDictionary<TKey, TValue> oldValue) where TKey : notnull
    {
        if (oldValue.ContainsKey(key)) return false;
        if (!EnterKey(key)) return true; // ignored, but still an added key for the count
        Added(value);
        Exit();
        return true;
    }

    /// <summary>
    /// Compares sets by membership; differences are reported at the current path.
    /// When both sets expose different comparers, a <see cref="DiffFallbackReason.KeyComparerMismatch"/> fallback is reported
    /// and membership is decided by the new set's comparer, because the diff describes the transition to the new state:
    /// old items the new set doesn't contain are removed, new items no old item is equal to (under the new comparer) are added.
    /// Several old items that collapse onto one new item are not reported as removed.
    /// </summary>
    public void Set<T>(IReadOnlySet<T>? oldValue, IReadOnlySet<T>? newValue)
    {
        if (Precheck(oldValue, newValue)) return;
        if (WholeCollection)
        {
            var mismatch = ComparersDiffer(SetComparer<T>(oldValue), SetComparer<T>(newValue), out var wholeComparer);
            if (mismatch) ReportSetComparerMismatch();
            if (!(mismatch ? new HashSet<T>(oldValue!, wholeComparer).SetEquals(newValue!) : newValue!.SetEquals(oldValue!))) Changed(oldValue, newValue);
            return;
        }
        if (ComparersDiffer(SetComparer<T>(oldValue), SetComparer<T>(newValue), out var newComparer))
        {
            SetNewComparer(oldValue!, newValue!, newComparer);
            return;
        }
        if (newValue!.SetEquals(oldValue!)) return;
        foreach (var item in oldValue!)
        {
            if (Stopped) return;
            if (!newValue.Contains(item)) Removed(item);
        }
        foreach (var item in newValue)
        {
            if (Stopped) return;
            if (!oldValue.Contains(item)) Added(item);
        }
    }

    /// <summary>Compares sets by membership; differences are reported at the current path. Different exposed comparers are handled as described for <see cref="Set{T}(IReadOnlySet{T}?, IReadOnlySet{T}?)"/>.</summary>
    public void Set<T>(ISet<T>? oldValue, ISet<T>? newValue)
    {
        if (Precheck(oldValue, newValue)) return;
        if (WholeCollection)
        {
            var mismatch = ComparersDiffer(SetComparer<T>(oldValue), SetComparer<T>(newValue), out var wholeComparer);
            if (mismatch) ReportSetComparerMismatch();
            if (!(mismatch ? new HashSet<T>(oldValue!, wholeComparer).SetEquals(newValue!) : newValue!.SetEquals(oldValue!))) Changed(oldValue, newValue);
            return;
        }
        if (ComparersDiffer(SetComparer<T>(oldValue), SetComparer<T>(newValue), out var newComparer))
        {
            SetNewComparer(oldValue!, newValue!, newComparer);
            return;
        }
        if (newValue!.SetEquals(oldValue!)) return;
        foreach (var item in oldValue!)
        {
            if (Stopped) return;
            if (!newValue.Contains(item)) Removed(item);
        }
        foreach (var item in newValue)
        {
            if (Stopped) return;
            if (!oldValue.Contains(item)) Added(item);
        }
    }

    static IEqualityComparer<T>? SetComparer<T>(object? set) => set switch
    {
        HashSet<T> s => s.Comparer,
        ImmutableHashSet<T> s => s.KeyComparer,
        System.Collections.Frozen.FrozenSet<T> s => s.Comparer,
        _ => null
    };

    void SetNewComparer<T>(IEnumerable<T> oldValue, ICollection<T> newValue, IEqualityComparer<T> newComparer)
    {
        ReportSetComparerMismatch();
        var oldItems = new HashSet<T>(oldValue, newComparer);
        foreach (var item in oldValue)
        {
            if (Stopped) return;
            if (!newValue.Contains(item)) Removed(item);
        }
        foreach (var item in newValue)
        {
            if (Stopped) return;
            if (!oldItems.Contains(item)) Added(item);
        }
    }

    void SetNewComparer<T>(IEnumerable<T> oldValue, IReadOnlySet<T> newValue, IEqualityComparer<T> newComparer)
    {
        ReportSetComparerMismatch();
        var oldItems = new HashSet<T>(oldValue, newComparer);
        foreach (var item in oldValue)
        {
            if (Stopped) return;
            if (!newValue.Contains(item)) Removed(item);
        }
        foreach (var item in newValue)
        {
            if (Stopped) return;
            if (!oldItems.Contains(item)) Added(item);
        }
    }

    void ReportSetComparerMismatch()
    {
        if (_settings?.OnFallback is { } callback)
            callback(new(Path, DiffFallbackReason.KeyComparerMismatch,
                $"The sets at '{Path}' use different comparers; membership is decided by the new set's comparer."));
    }
    /// <summary>
    /// Compares collections matched by key, ignoring order. For null elements, null keys or duplicate keys on either side, one fallback is reported
    /// (<see cref="DiffFallbackReason.NullElement"/>, <see cref="DiffFallbackReason.NullKey"/> or <see cref="DiffFallbackReason.DuplicateKey"/>)
    /// and the collections are compared by position instead.
    /// Sides with the same references in the same order are skipped without validation.
    /// Both collections must be finite and enumerable more than once; the fallback enumerates them again.
    /// </summary>
    public void Keyed<T, TKey>(IEnumerable<T>? oldValue, IEnumerable<T>? newValue, Func<T, TKey> key, DiffWalk<T> walk) where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(walk);
        if (Precheck(oldValue, newValue) || SameElements(oldValue!, newValue!)) return;

        var oldItems = Index(oldValue!, key, out var problem);
        var newItems = oldItems is null ? null : Index(newValue!, key, out problem);
        if (oldItems is null || newItems is null)
        {
            if (_settings?.OnFallback is { } callback) callback(new(Path, problem.Reason, problem.Message(Path)));
            if (oldValue is IReadOnlyList<T> oldList && newValue is IReadOnlyList<T> newList) List(oldList, newList, walk, false);
            else Enumerable(oldValue, newValue, walk, false);
            return;
        }
        foreach (var (k, item) in oldItems)
        {
            if (Stopped) return;
            var found = newItems.TryGetValue(k, out var updated);
            if (found && Same(item, updated!) || !EnterKey(k)) continue;
            if (found) walk(item, updated!, this);
            else Removed(item);
            Exit();
        }
        foreach (var (k, item) in newItems)
        {
            if (Stopped) return;
            if (oldItems.ContainsKey(k) || !EnterKey(k)) continue;
            Added(item);
            Exit();
        }
    }

    static bool SameElements<T>(IEnumerable<T> oldValue, IEnumerable<T> newValue)
    {
        if (typeof(T).IsValueType || oldValue is not IReadOnlyList<T> o || newValue is not IReadOnlyList<T> n || o.Count != n.Count) return false;
        for (var i = 0; i < o.Count; i++)
            if (!ReferenceEquals(o[i], n[i])) return false;
        return true;
    }

    static Dictionary<TKey, T>? Index<T, TKey>(IEnumerable<T> items, Func<T, TKey> key, out KeyedProblem problem) where TKey : notnull
    {
        var result = new Dictionary<TKey, T>();
        foreach (var item in items)
        {
            if (item is null)
            {
                problem = new(DiffFallbackReason.NullElement, null);
                return null;
            }
            var k = key(item);
            if (k is null)
            {
                problem = new(DiffFallbackReason.NullKey, null);
                return null;
            }
            if (!result.TryAdd(k, item))
            {
                problem = new(DiffFallbackReason.DuplicateKey, k);
                return null;
            }
        }
        problem = default;
        return result;
    }

    readonly record struct KeyedProblem(DiffFallbackReason Reason, object? Key)
    {
        public string Message(PropertyPath path) => Reason switch
        {
            DiffFallbackReason.NullElement => $"Null element in the keyed collection at '{path}'; it is compared by position.",
            DiffFallbackReason.NullKey => $"Null key in the keyed collection at '{path}'; it is compared by position.",
            _ => $"Duplicate key '{Key}' in the keyed collection at '{path}'; it is compared by position."
        };
    }

    /// <summary>For generated code: reports <see cref="DiffFallbackReason.UnknownSubtype"/> for two distinct instances of a runtime type the generator doesn't know, then compares them with <see cref="object.Equals(object?, object?)"/>.</summary>
    public void UnknownSubtype(object? oldValue, object? newValue)
    {
        if (_settings?.OnFallback is { } callback)
        {
            var type = (oldValue ?? newValue)?.GetType();
            callback(new(Path, DiffFallbackReason.UnknownSubtype,
                $"Runtime type '{type}' at '{Path}' is not known to the diff generator; it is compared with Equals. Declare a comparison in the assembly of the type, provide a custom comparison, or use TreatAsValue."));
        }
        if (!Equals(oldValue, newValue)) Changed(oldValue, newValue);
    }
    /// <summary>
    /// Compares sequences as multisets at the current path: order is ignored, duplicates are counted. Surplus old occurrences are reported as
    /// removed (old enumeration order), then surplus new occurrences as added (new enumeration order). Elements are not traversed.
    /// </summary>
    public void Unordered<T>(IEnumerable<T>? oldValue, IEnumerable<T>? newValue)
    {
        if (Precheck(oldValue, newValue)) return;
        if (oldValue is T[] oldArray && newValue is T[] newArray ? ((ReadOnlySpan<T>)oldArray).SequenceEqual(newArray) :
            oldValue is List<T> oldList && newValue is List<T> newList ? CollectionsMarshal.AsSpan(oldList).SequenceEqual(CollectionsMarshal.AsSpan(newList)) :
            oldValue!.SequenceEqual(newValue!)) return;
        if (WholeCollection)
        {
            if (!MultisetEquals(oldValue!, newValue!)) Changed(oldValue, newValue);
            return;
        }
        Multiset(oldValue!, newValue!);
    }

    /// <summary>Allocation-free fast path for <see cref="ImmutableArray{T}"/>. A default array differs from a non-default one (one whole-array change).</summary>
    public void Unordered<T>(ImmutableArray<T> oldValue, ImmutableArray<T> newValue)
    {
        if (Stopped) return;
        if (oldValue.IsDefault || newValue.IsDefault)
        {
            if (!oldValue.Equals(newValue)) Changed(oldValue, newValue);
            return;
        }
        if (oldValue == newValue || oldValue.AsSpan().SequenceEqual(newValue.AsSpan())) return;
        if (WholeCollection)
        {
            if (!MultisetEquals(oldValue, newValue)) Changed(oldValue, newValue);
            return;
        }
        Multiset(oldValue, newValue);
    }

    bool WholeCollection => _settings?.UnorderedMode == UnorderedDiffMode.WholeCollection;

    static bool MultisetEquals<T>(IEnumerable<T> oldValue, IEnumerable<T> newValue)
    {
#pragma warning disable CS8714 // null items never reach the dictionary
        var counts = new Dictionary<T, int>();
#pragma warning restore CS8714
        var nulls = 0;
        foreach (var item in oldValue)
        {
            if (item is null) nulls++;
            else counts[item] = counts.GetValueOrDefault(item) + 1;
        }
        foreach (var item in newValue)
        {
            if (item is null)
            {
                if (nulls-- == 0) return false;
            }
            else if (!counts.TryGetValue(item, out var count) || count == 0) return false;
            else counts[item] = count - 1;
        }
        if (nulls != 0) return false;
        foreach (var count in counts.Values)
            if (count != 0) return false;
        return true;
    }
    void Multiset<T>(IEnumerable<T> oldValue, IEnumerable<T> newValue)
    {
        // Dictionary can't hold null keys, so nulls are counted separately. After the new pass, counts hold the surplus old occurrences.
#pragma warning disable CS8714 // null items never reach the dictionary
        var counts = new Dictionary<T, int>();
#pragma warning restore CS8714
        var nulls = 0;
        foreach (var item in oldValue)
        {
            if (item is null) nulls++;
            else counts[item] = counts.GetValueOrDefault(item) + 1;
        }
        List<T>? added = null;
        foreach (var item in newValue)
        {
            if (item is null)
            {
                if (nulls > 0) nulls--;
                else if (_stopAtFirst) { Added(item); return; }
                else (added ??= []).Add(item);
            }
            else if (counts.TryGetValue(item, out var count) && count > 0) counts[item] = count - 1;
            else if (_stopAtFirst) { Added(item); return; }
            else (added ??= []).Add(item);
        }
        foreach (var item in oldValue)
        {
            if (Stopped) return;
            if (item is null)
            {
                if (nulls > 0) { nulls--; Removed(item); }
            }
            else if (counts[item] > 0)
            {
                counts[item]--;
                Removed(item);
            }
        }
        if (added is null) return;
        foreach (var item in added)
        {
            if (Stopped) return;
            Added(item);
        }
    }
    /// <summary>Compares sequences by position; positions past the shorter sequence are reported as added or removed. With <paramref name="atomicElements"/>, the sequences are compared as one value.</summary>
    public void Enumerable<T>(IEnumerable<T>? oldValue, IEnumerable<T>? newValue, DiffWalk<T> walk, bool atomicElements)
    {
        ArgumentNullException.ThrowIfNull(walk);
        if (Precheck(oldValue, newValue)) return;
        if (atomicElements)
        {
            if (!oldValue!.SequenceEqual(newValue!)) Changed(oldValue, newValue);
            return;
        }
        using var oldItems = oldValue!.GetEnumerator();
        using var newItems = newValue!.GetEnumerator();
        for (var index = 0; ; index++)
        {
            var hasOld = oldItems.MoveNext();
            var hasNew = newItems.MoveNext();
            if (!hasOld && !hasNew) break;
            if (Stopped) return;
            if (hasOld && hasNew && Same(oldItems.Current, newItems.Current) || !EnterIndex(index)) continue;
            if (!hasOld) Added(newItems.Current);
            else if (!hasNew) Removed(oldItems.Current);
            else walk(oldItems.Current, newItems.Current, this);
            Exit();
        }
    }

    /// <summary>Allocation-free positional comparison for <see cref="ImmutableArray{T}"/>; the arrays must not be default.</summary>
    public void Array<T>(ImmutableArray<T> oldValue, ImmutableArray<T> newValue, DiffWalk<T> walk, bool atomicElements)
    {
        ArgumentNullException.ThrowIfNull(walk);
        if (Stopped || oldValue == newValue) return;
        if (Positional(oldValue.AsSpan(), newValue.AsSpan(), walk, atomicElements)) Changed(oldValue, newValue);
    }

    /// <summary>Allocation-free positional comparison for arrays.</summary>
    public void Array<T>(T[]? oldValue, T[]? newValue, DiffWalk<T> walk, bool atomicElements)
    {
        ArgumentNullException.ThrowIfNull(walk);
        if (Precheck(oldValue, newValue)) return;
        if (Positional(oldValue, newValue, walk, atomicElements)) Changed(oldValue, newValue);
    }

    /// <summary>Allocation-free positional comparison for <see cref="IReadOnlyList{T}"/> (index loops).</summary>
    public void List<T>(IReadOnlyList<T>? oldValue, IReadOnlyList<T>? newValue, DiffWalk<T> walk, bool atomicElements)
    {
        ArgumentNullException.ThrowIfNull(walk);
        if (Precheck(oldValue, newValue)) return;
        var oldCount = oldValue!.Count;
        var newCount = newValue!.Count;
        if (atomicElements)
        {
            var equal = oldCount == newCount;
            for (var i = 0; equal && i < oldCount; i++)
                equal = EqualityComparer<T>.Default.Equals(oldValue[i], newValue[i]);
            if (!equal) Changed(oldValue, newValue);
            return;
        }
        for (var i = 0; i < Math.Max(oldCount, newCount); i++)
        {
            if (Stopped) return;
            if (i < oldCount && i < newCount && Same(oldValue[i], newValue[i]) || !EnterIndex(i)) continue;
            if (i >= oldCount) Added(newValue[i]);
            else if (i >= newCount) Removed(oldValue[i]);
            else walk(oldValue[i], newValue[i], this);
            Exit();
        }
    }

    bool Positional<T>(ReadOnlySpan<T> oldValue, ReadOnlySpan<T> newValue, DiffWalk<T> walk, bool atomicElements)
    {
        if (atomicElements) return !oldValue.SequenceEqual(newValue);
        for (var i = 0; i < Math.Max(oldValue.Length, newValue.Length); i++)
        {
            if (Stopped) return false;
            if (i < oldValue.Length && i < newValue.Length && Same(oldValue[i], newValue[i]) || !EnterIndex(i)) continue;
            if (i >= oldValue.Length) Added(newValue[i]);
            else if (i >= newValue.Length) Removed(oldValue[i]);
            else walk(oldValue[i], newValue[i], this);
            Exit();
        }
        return false;
    }

    sealed class ReadOnlyDictionaryAdapter<TKey, TValue>(IDictionary<TKey, TValue> inner) : IReadOnlyDictionary<TKey, TValue> where TKey : notnull
    {
        public TValue this[TKey key] => inner[key];
        public IEnumerable<TKey> Keys => inner.Keys;
        public IEnumerable<TValue> Values => inner.Values;
        public int Count => inner.Count;
        public bool ContainsKey(TKey key) => inner.ContainsKey(key);
        public bool TryGetValue(TKey key, out TValue value) => inner.TryGetValue(key, out value!);
        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => inner.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
