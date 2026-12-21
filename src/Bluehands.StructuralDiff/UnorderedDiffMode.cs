namespace Bluehands.StructuralDiff;

/// <summary>How collections without element identity (sets and unordered multisets) are reported.</summary>
public enum UnorderedDiffMode
{
    /// <summary>One <see cref="DifferenceKind.Added"/> or <see cref="DifferenceKind.Removed"/> difference per changed element.</summary>
    PerElement,

    /// <summary>One <see cref="DifferenceKind.Changed"/> difference carrying the complete old and new collection, if they are not equal.</summary>
    WholeCollection
}
