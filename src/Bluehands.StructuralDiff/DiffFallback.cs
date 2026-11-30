namespace Bluehands.StructuralDiff;

/// <summary>Why a comparison fell back to a less precise strategy instead of failing.</summary>
public enum DiffFallbackReason
{
    /// <summary>A keyed collection contains the same key twice; it was compared by position.</summary>
    DuplicateKey,

    /// <summary>A keyed collection contains an element whose key is null; it was compared by position.</summary>
    NullKey,

    /// <summary>A keyed collection contains a null element; it was compared by position.</summary>
    NullElement,

    /// <summary>Two dictionaries or two sets expose different comparers; keys or members were matched with the new collection's comparer.</summary>
    KeyComparerMismatch,

    /// <summary>Two distinct instances of a runtime type unknown to the generator were compared with Equals.</summary>
    UnknownSubtype
}

/// <summary>A fallback taken during a comparison because the data could not be compared the usual way.</summary>
/// <param name="Path">The path of the affected value or collection.</param>
/// <param name="Reason">Why the fallback was taken.</param>
/// <param name="Message">A human-readable description, including the path.</param>
public sealed record DiffFallback(PropertyPath Path, DiffFallbackReason Reason, string Message);