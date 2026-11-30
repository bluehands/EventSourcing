; Shipped analyzer releases
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 1.0.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
SDIFF001 | StructuralDiff | Error | Comparison host must be a non-generic top-level static partial class
SDIFF002 | StructuralDiff | Error | Model type is unsupported or inaccessible
SDIFF003 | StructuralDiff | Error | Custom comparison has an invalid signature
SDIFF004 | StructuralDiff | Error | Interface model has an ambiguous inherited property
SDIFF005 | StructuralDiff | Warning | Ignored property name matches no public instance property
SDIFF006 | StructuralDiff | Error | MatchBy property is missing, unreadable or a collection
SDIFF007 | StructuralDiff | Error | Conflicting MatchBy values for the same type
