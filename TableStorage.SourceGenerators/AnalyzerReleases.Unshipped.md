; Shipped analyzer releases
; https://github.com/dotnet/roslyn/blob/main/src/RoslynAnalyzers/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules
Rule ID | Category | Severity | Notes
--------|----------|----------|------------------------------------
TSG002  | TableStorage.SourceGenerators | Info | Polymorphic base class with [TableDerivedType] is not partial
TSG003  | TableStorage.SourceGenerators | Error | [TableDerivedType] target does not inherit from the base class
