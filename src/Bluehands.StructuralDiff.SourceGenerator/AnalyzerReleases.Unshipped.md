; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SDIFF008 | StructuralDiff | Error | Unordered names a missing property or a non-collection
SDIFF009 | StructuralDiff | Error | Unordered collection has complex elements without MatchBy, or is a dictionary
