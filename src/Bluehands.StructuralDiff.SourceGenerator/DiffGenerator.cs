using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Bluehands.StructuralDiff.SourceGenerator;

[Generator]
public sealed class DiffGenerator : IIncrementalGenerator
{
    const string AttributeName = "Bluehands.StructuralDiff.DiffAttribute";
    const string Runtime = "global::Bluehands.StructuralDiff.";
    const string Result = "global::System.Collections.Immutable.ImmutableArray<global::Bluehands.StructuralDiff.Difference>";

    static readonly DiagnosticDescriptor InvalidHost = new("SDIFF001", "Invalid comparison class",
        "'{0}' must be a non-generic, top-level static partial class that is not file-local", "StructuralDiff", DiagnosticSeverity.Error, true);
    static readonly DiagnosticDescriptor UnsupportedType = new("SDIFF002", "Unsupported comparison type",
        "Cannot generate a comparison for '{0}' (reached via '{1}'): {2}", "StructuralDiff", DiagnosticSeverity.Error, true);
    static readonly DiagnosticDescriptor InvalidCustomMethod = new("SDIFF003", "Invalid custom comparison",
        "'{0}' must have signature: static ImmutableArray<Difference> Diff(T oldValue, T newValue, PropertyPath? path, DiffSettings? settings)",
        "StructuralDiff", DiagnosticSeverity.Error, true);
    static readonly DiagnosticDescriptor AmbiguousProperty = new("SDIFF004", "Ambiguous interface property",
        "'{0}' has ambiguous property '{1}' inherited from '{2}' and '{3}'; ignore it or provide a custom comparison",
        "StructuralDiff", DiagnosticSeverity.Error, true);
    static readonly DiagnosticDescriptor UnknownIgnoredProperty = new("SDIFF005", "Unknown ignored property",
        "Ignored property '{1}' does not match a public instance property of '{0}'", "StructuralDiff", DiagnosticSeverity.Warning, true);
    static readonly DiagnosticDescriptor InvalidMatchBy = new("SDIFF006", "Invalid MatchBy property",
        "MatchBy '{1}' must name a readable public instance property of '{0}' (or its base types) whose type is not a collection",
        "StructuralDiff", DiagnosticSeverity.Error, true);
    static readonly DiagnosticDescriptor ConflictingMatchBy = new("SDIFF007", "Conflicting MatchBy values",
        "'{0}' is configured with different MatchBy values in '{1}'", "StructuralDiff", DiagnosticSeverity.Error, true);

    static readonly DiagnosticDescriptor InvalidUnordered = new("SDIFF008", "Invalid Unordered property",
        "Unordered '{1}' must name a collection property of '{0}' (or its base types); strings and other non-collections cannot be unordered",
        "StructuralDiff", DiagnosticSeverity.Error, true);
    static readonly DiagnosticDescriptor UnsupportedUnordered = new("SDIFF009", "Unsupported Unordered collection",
        "Unordered '{1}' of '{0}' cannot ignore order: {2}", "StructuralDiff", DiagnosticSeverity.Error, true);

    static readonly SymbolDisplayFormat NamespaceFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    static readonly DiagnosticDescriptor[] Descriptors = [InvalidHost, UnsupportedType, InvalidCustomMethod, AmbiguousProperty,
        UnknownIgnoredProperty, InvalidMatchBy, ConflictingMatchBy, InvalidUnordered, UnsupportedUnordered];

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var hosts = context.SyntaxProvider.ForAttributeWithMetadataName(AttributeName,
                static (node, _) => node is TypeDeclarationSyntax,
                static (attributeContext, ct) => (Host: (INamedTypeSymbol)attributeContext.TargetSymbol,
                    IsPrimary: IsPrimaryDeclaration((INamedTypeSymbol)attributeContext.TargetSymbol, attributeContext.TargetNode, ct)))
            .Where(static host => host.IsPrimary)
            .Select(static (host, _) => host.Host)
            .WithTrackingName(TrackingNames.Hosts);

        // One shared index per compilation; it is built lazily so projects without comparison classes never scan their types.
        var index = context.CompilationProvider
            .Select(static (compilation, _) => new SubtypeIndex(compilation))
            .WithTrackingName(TrackingNames.Index);

        // Models contain only value-equatable data, so unchanged comparison classes skip the output step.
        var models = hosts.Combine(index)
            .Select(static (input, ct) => new Emitter(input.Right, input.Left, ct).Emit())
            .WithTrackingName(TrackingNames.Models);

        context.RegisterSourceOutput(models, static (output, model) =>
        {
            if (model.Source is not null) output.AddSource(model.HintName, model.Source);
        });

        // Diagnostics need real syntax-tree locations (pragma and SuppressMessage suppression, IDE squiggles), which depend on the
        // compilation. They are reported separately so the source output above stays cached.
        var diagnostics = models.Select(static (model, _) => model.Diagnostics).Collect()
            .Combine(context.CompilationProvider);
        context.RegisterSourceOutput(diagnostics, static (output, input) =>
        {
            foreach (var group in input.Left)
                foreach (var diagnostic in group) output.ReportDiagnostic(diagnostic.ToDiagnostic(input.Right));
        });
    }

    // Several partial declarations may carry the attribute; only the first one produces output.
    static bool IsPrimaryDeclaration(INamedTypeSymbol host, SyntaxNode target, CancellationToken cancellationToken)
    {
        foreach (var attribute in host.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != AttributeName) continue;
            var syntax = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken);
            return syntax is null || syntax.FirstAncestorOrSelf<TypeDeclarationSyntax>() == target;
        }
        return true;
    }

    internal static class TrackingNames
    {
        public const string Hosts = nameof(Hosts);
        public const string Index = nameof(Index);
        public const string Models = nameof(Models);
    }

    internal readonly struct EquatableArray<T>(T[] items) : IEquatable<EquatableArray<T>>, IEnumerable<T> where T : IEquatable<T>
    {
        readonly T[]? items = items;

        public bool Equals(EquatableArray<T> other) =>
            (items ?? []).AsSpan().SequenceEqual((other.items ?? []).AsSpan());

        public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

        public override int GetHashCode()
        {
            var hash = 17;
            foreach (var item in items ?? []) hash = unchecked(hash * 31 + item.GetHashCode());
            return hash;
        }

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)(items ?? [])).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed record DiagnosticData(string Id, EquatableArray<string> Arguments, string? FilePath, TextSpan Span, LinePositionSpan LineSpan)
    {
        public Diagnostic ToDiagnostic(Compilation compilation)
        {
            Location location = Location.None;
            if (FilePath is not null)
            {
                var tree = compilation.SyntaxTrees.FirstOrDefault(t => t.FilePath == FilePath);
                location = tree is not null && Span.End <= tree.Length ? Location.Create(tree, Span) : Location.Create(FilePath, Span, LineSpan);
            }
            return Diagnostic.Create(Descriptors.First(d => d.Id == Id), location, Arguments.Cast<object>().ToArray());
        }
    }

    internal sealed record HostModel(string HintName, string? Source, EquatableArray<DiagnosticData> Diagnostics);

    // Subtypes are discovered in the consumer assembly (any base type) and in the assembly that declares the base type itself. Other assemblies
    // are not scanned. Referenced assemblies are scanned lazily, once per compilation, and only when one of their types is reached.
    sealed class SubtypeIndex(Compilation compilation)
    {
        readonly ConcurrentDictionary<IAssemblySymbol, Lazy<Dictionary<ITypeSymbol, List<INamedTypeSymbol>>>> derived = new(SymbolEqualityComparer.Default);

        public Compilation Compilation { get; } = compilation;

        public IReadOnlyList<INamedTypeSymbol> DerivedFrom(ITypeSymbol type)
        {
            var own = Of(Compilation.Assembly).TryGetValue(CanonicalType(Compilation, type), out var ownList) ? ownList : [];
            var declaring = type.ContainingAssembly;
            if (declaring is null || SymbolEqualityComparer.Default.Equals(declaring, Compilation.Assembly)) return own;
            return Of(declaring).TryGetValue(CanonicalType(Compilation, type), out var declaredList) ? [.. own, .. declaredList] : own;
        }

        Dictionary<ITypeSymbol, List<INamedTypeSymbol>> Of(IAssemblySymbol assembly) =>
            derived.GetOrAdd(assembly, a => new(() => Build(a))).Value;

        Dictionary<ITypeSymbol, List<INamedTypeSymbol>> Build(IAssemblySymbol assembly)
        {
            var own = SymbolEqualityComparer.Default.Equals(assembly, Compilation.Assembly);
            var result = new Dictionary<ITypeSymbol, List<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
            foreach (var type in AllTypes(assembly.GlobalNamespace))
            {
                if (type.IsAbstract || HasOpenType(type) || !own && !Compilation.IsSymbolAccessibleWithin(type, Compilation.Assembly)) continue;
                foreach (var related in RelatedTypes(type).Skip(1))
                {
                    if (!own && !SymbolEqualityComparer.Default.Equals(related.ContainingAssembly, assembly)) continue;
                    var key = CanonicalType(Compilation, related);
                    if (!result.TryGetValue(key, out var list)) result.Add(key, list = []);
                    list.Add(type);
                }
            }
            return result;
        }
    }
    sealed class Configuration
    {
        public readonly HashSet<string> IgnoredProperties = new(StringComparer.Ordinal);
        public readonly HashSet<string> UnorderedProperties = new(StringComparer.Ordinal);
        public bool Atomic;
        public IPropertySymbol? Key;
        public Location? Location;
    }

    sealed class Emitter(SubtypeIndex index, INamedTypeSymbol host, CancellationToken cancellationToken)
    {
        readonly Compilation compilation = index.Compilation;
        readonly List<DiagnosticData> diagnostics = [];
        readonly Dictionary<ITypeSymbol, Configuration> configurations = new(SymbolEqualityComparer.Default);
        readonly Dictionary<ITypeSymbol, IMethodSymbol> customMethods = new(SymbolEqualityComparer.Default);
        readonly Dictionary<ITypeSymbol, TypeModel> models = new(SymbolEqualityComparer.Default);
        readonly StringBuilder source = new();
        readonly List<(ITypeSymbol Type, string Name, Location? Location)> unorderedRequests = [];
        bool failed;
        bool mixedNullability;

        public HostModel Emit()
        {
            if (!host.IsStatic || host.IsFileLocal || host.Arity != 0 || host.ContainingType is not null ||
                !host.DeclaringSyntaxReferences.All(r => r.GetSyntax(cancellationToken) is ClassDeclarationSyntax declaration &&
                    declaration.Modifiers.Any(SyntaxKind.PartialKeyword)))
            {
                Report(InvalidHost, host.Locations.FirstOrDefault(), host.Name);
                return Outcome();
            }

            foreach (var attribute in host.GetAttributes().Where(a => a.AttributeClass?.ToDisplayString() == AttributeName))
            {
                if (attribute.ConstructorArguments.Length == 0 || attribute.ConstructorArguments[0].Value is not ITypeSymbol type) continue;
                var location = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken).GetLocation() ?? host.Locations.FirstOrDefault();
                if (!configurations.TryGetValue(type, out var configuration)) configurations.Add(type, configuration = new());
                configuration.Location ??= location;
                if (attribute.ConstructorArguments.Length > 1 && !attribute.ConstructorArguments[1].IsNull)
                    foreach (var ignored in attribute.ConstructorArguments[1].Values)
                        if (ignored.Value is string name)
                        {
                            configuration.IgnoredProperties.Add(name);
                            if (!RelatedTypes(type).Any(t => t.GetMembers(name).OfType<IPropertySymbol>()
                                    .Any(p => !p.IsStatic && p.DeclaredAccessibility == Accessibility.Public)))
                                Report(UnknownIgnoredProperty, location, Name(type), name);
                        }
                if (attribute.NamedArguments.FirstOrDefault(p => p.Key == "Unordered").Value is { IsNull: false, Kind: TypedConstantKind.Array } unordered)
                    foreach (var unorderedName in unordered.Values)
                        if (unorderedName.Value is string propertyName && configuration.UnorderedProperties.Add(propertyName))
                            unorderedRequests.Add((type, propertyName, location));
                configuration.Atomic |= attribute.NamedArguments.Any(p => p.Key == "TreatAsValue" && p.Value.Value is true);
                if (attribute.NamedArguments.FirstOrDefault(p => p.Key == "MatchBy").Value.Value is not string matchBy) continue;
                if (configuration.Key is not null && configuration.Key.Name != matchBy)
                {
                    failed = true;
                    Report(ConflictingMatchBy, location, Name(type), host.Name);
                    continue;
                }
                var key = RelatedTypes(type).SelectMany(t => t.GetMembers(matchBy).OfType<IPropertySymbol>())
                    .FirstOrDefault(p => !p.IsStatic && !p.IsIndexer && p.GetMethod?.DeclaredAccessibility == Accessibility.Public);
                if (key is null || key.Type.SpecialType != SpecialType.System_String && FindInterface(key.Type, "System.Collections.Generic.IEnumerable<T>") is not null)
                {
                    failed = true;
                    Report(InvalidMatchBy, location, Name(type), matchBy);
                }
                else configuration.Key = key;
            }

            foreach (var method in host.GetMembers("Diff").OfType<IMethodSymbol>())
            {
                if (!IsCustomComparison(method))
                {
                    failed = true;
                    Report(InvalidCustomMethod, method.Locations.FirstOrDefault(), method.Name);
                }
                else customMethods[Canonical(method.Parameters[0].Type)] = method;
            }
            foreach (var (requestType, requestName, requestLocation) in unorderedRequests) ValidateUnordered(requestType, requestName, requestLocation);
            foreach (var pair in configurations.ToArray()) Visit(pair.Key, pair.Key.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat), pair.Value.Location);
            if (failed) return Outcome();

            Line("// <auto-generated/>");
            Line("#nullable enable");
            if (mixedNullability) Line("#pragma warning disable CS8620");
            if (!host.ContainingNamespace.IsGlobalNamespace)
                Line("namespace " + host.ContainingNamespace.ToDisplayString(NamespaceFormat) + ";");
            Line((host.DeclaredAccessibility == Accessibility.Public ? "public" : "internal") + " static partial class " + Escape(host.Name));
            Line("{");
            foreach (var model in models.Values.OrderBy(m => Name(m.Type), StringComparer.Ordinal))
                EmitMethod(model);
            Line("}");

            // The hash keeps case-only variants apart because hint names are compared case-insensitively.
            var fullName = host.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat.WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.None));
            var hash = 2166136261;
            foreach (var c in fullName) hash = unchecked((hash ^ c) * 16777619);
            return Outcome($"{fullName}.{hash:x8}.Diff.g.cs", source.ToString());
        }

        HostModel Outcome(string hintName = "", string? generated = null) =>
            new(hintName, generated, new(diagnostics.ToArray()));

        void Report(DiagnosticDescriptor descriptor, Location? location, params string[] arguments)
        {
            var span = location?.GetLineSpan().Span ?? default;
            diagnostics.Add(new(descriptor.Id, new(arguments), location?.SourceTree?.FilePath, location?.SourceSpan ?? default, span));
        }

        bool IsCustomComparison(IMethodSymbol method)
        {
            var parameters = method.Parameters;
            return method.IsStatic && !method.IsGenericMethod && !method.IsExtern &&
                (!method.IsPartialDefinition || method.PartialImplementationPart is not null) &&
                parameters.Length == 4 && parameters.All(p => p.RefKind == RefKind.None) &&
                SymbolEqualityComparer.Default.Equals(parameters[0].Type, parameters[1].Type) &&
                IsRuntimeType(parameters[2].Type, "PropertyPath") && IsRuntimeType(parameters[3].Type, "DiffSettings") &&
                method.ReturnType is INamedTypeSymbol result &&
                result.OriginalDefinition.ToDisplayString() == "System.Collections.Immutable.ImmutableArray<T>" &&
                IsRuntimeType(result.TypeArguments[0], "Difference");
        }

        static bool IsRuntimeType(ITypeSymbol type, string name) => type.Name == name &&
            type.ContainingNamespace.ToDisplayString() == "Bluehands.StructuralDiff";

        void Visit(ITypeSymbol original, string via, Location? root)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var type = Canonical(original).WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (models.TryGetValue(type, out var existing))
            {
                mixedNullability |= Name(type) != Name(existing.Type);
                return;
            }
            if (HasOpenType(type) || type.TypeKind is TypeKind.Error or TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Dynamic ||
                type.IsRefLikeType || type is INamedTypeSymbol { IsFileLocal: true } ||
                type.SpecialType == SpecialType.System_Void || type is IArrayTypeSymbol { Rank: not 1 } ||
                !compilation.IsSymbolAccessibleWithin(type, host))
            {
                Fail(type, via, root, "the type must be accessible, closed, and usable as a generic argument; otherwise use [Diff(typeof(...), TreatAsValue = true)] or a custom comparison");
                return;
            }

            var model = new TypeModel(type);
            models.Add(type, model);
            if (IsCustom(type))
            {
                model.Atomic = true;
                return;
            }
            if (IsNullableStruct(type, out var underlying) && (IsCustom(underlying) || !IsAtomic(underlying)))
            {
                model.Underlying = underlying;
                Visit(underlying, via, root);
                return;
            }
            if (IsAtomic(type))
            {
                model.Atomic = true;
                return;
            }
            var dictionary = FindInterface(type, "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>");
            var readOnlyDictionary = dictionary is not null;
            dictionary ??= FindInterface(type, "System.Collections.Generic.IDictionary<TKey, TValue>");
            if (dictionary is not null)
            {
                model.Dictionary = dictionary;
                model.ReadOnlyDictionary = readOnlyDictionary;
                Visit(dictionary.TypeArguments[1], via + "[]", root);
                return;
            }
            var enumerable = FindInterface(type, "System.Collections.Generic.IEnumerable<T>");
            if (enumerable is not null)
            {
                model.Element = enumerable.TypeArguments[0];
                model.Key = ResolveKey(model.Element);
                if (model.Key is not null) Visit(model.Element, via + "[]", root);
                else if (FindInterface(type, "System.Collections.Generic.IReadOnlySet<T>") is not null) model.Set = "IReadOnlySet";
                else if (FindInterface(type, "System.Collections.Generic.ISet<T>") is not null) model.Set = "ISet";
                else Visit(model.Element, via + "[]", root);
                return;
            }
            if (type.TypeKind is not (TypeKind.Class or TypeKind.Interface))
            {
                Fail(type, via, root, "use [Diff(typeof(...), TreatAsValue = true)] or a custom comparison");
                return;
            }

            var ignored = new HashSet<string>(RelatedTypes(type).Where(configurations.ContainsKey)
                .SelectMany(t => configurations[t].IgnoredProperties), StringComparer.Ordinal);
            var properties = new List<IPropertySymbol>();
            foreach (var group in RelatedTypes(type).Where(t => type.TypeKind == TypeKind.Interface || t.TypeKind != TypeKind.Interface)
                .SelectMany(t => t.GetMembers().OfType<IPropertySymbol>())
                .Where(p => !p.IsStatic && !p.IsIndexer && p.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
                    compilation.IsSymbolAccessibleWithin(p.GetMethod, host) && !ignored.Contains(p.Name))
                .GroupBy(p => p.Name, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var candidates = group.ToList();
                var winner = type.TypeKind != TypeKind.Interface ? candidates[0] : candidates.FirstOrDefault(p =>
                    candidates.All(q => SymbolEqualityComparer.Default.Equals(q.ContainingType, p.ContainingType) ||
                        p.ContainingType.AllInterfaces.Contains(q.ContainingType, SymbolEqualityComparer.Default)));
                if (winner is null)
                {
                    failed = true;
                    var first = candidates[0].ContainingType;
                    var second = candidates.First(p => !SymbolEqualityComparer.Default.Equals(p.ContainingType, first)).ContainingType;
                    Report(AmbiguousProperty, root, Name(type), group.Key, Name(first), Name(second));
                }
                else properties.Add(winner);
            }
            model.Properties = properties.ToArray();
            foreach (var property in model.Properties) Visit(property.Type, via + "." + property.Name, root);

            if (!type.IsSealed)
            {
                model.Derived = index.DerivedFrom(type).Where(t => compilation.IsSymbolAccessibleWithin(t, host))
                    .OrderByDescending(t => RelatedTypes(t).Count()).ThenBy(Name, StringComparer.Ordinal).ToArray();
                foreach (var derived in model.Derived) Visit(derived, via, root);
            }
        }

        // Validated after all attributes are read, because TreatAsValue and MatchBy declarations may follow the Unordered declaration.
        void ValidateUnordered(ITypeSymbol type, string name, Location? location)
        {
            if (RelatedTypes(type).Any(t => configurations.TryGetValue(t, out var configuration) && configuration.IgnoredProperties.Contains(name))) return;
            var property = RelatedTypes(type).SelectMany(t => t.GetMembers(name).OfType<IPropertySymbol>())
                .FirstOrDefault(p => !p.IsStatic && !p.IsIndexer && p.GetMethod?.DeclaredAccessibility == Accessibility.Public);
            var kind = property is null ? UnorderedKind.NotCollection : Classify(property.Type);
            if (kind is UnorderedKind.NotCollection or UnorderedKind.Dictionary or UnorderedKind.Complex) failed = true;
            if (kind == UnorderedKind.NotCollection) Report(InvalidUnordered, location, Name(type), name);
            else if (kind == UnorderedKind.Dictionary)
                Report(UnsupportedUnordered, location, Name(type), name, "dictionaries are matched by key and are not order-sensitive; remove it from Unordered");
            else if (kind == UnorderedKind.Complex)
                Report(UnsupportedUnordered, location, Name(type), name, "its elements are complex; use MatchBy on the element type to match them by key, or TreatAsValue to compare them by equality");
        }

        UnorderedKind Classify(ITypeSymbol type)
        {
            var original = type;
            if (IsNullableStruct(type, out var underlying)) type = underlying;
            var enumerable = FindInterface(type, "System.Collections.Generic.IEnumerable<T>");
            if (enumerable is null || type.SpecialType == SpecialType.System_String) return UnorderedKind.NotCollection;
            if (HasCustom(original)) return UnorderedKind.NoOp;
            if (IsAtomic(type)) return UnorderedKind.NoOp;
            if (FindInterface(type, "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>") is not null ||
                FindInterface(type, "System.Collections.Generic.IDictionary<TKey, TValue>") is not null) return UnorderedKind.Dictionary;
            var element = enumerable.TypeArguments[0];
            if (ResolveKey(element) is not null || FindInterface(type, "System.Collections.Generic.IReadOnlySet<T>") is not null ||
                FindInterface(type, "System.Collections.Generic.ISet<T>") is not null) return UnorderedKind.NoOp;
            return IsAtomic(element) && !HasCustom(element) ? UnorderedKind.Multiset : UnorderedKind.Complex;
        }

        IPropertySymbol? ResolveKey(ITypeSymbol element) => RelatedTypes(element)
            .Select(t => configurations.TryGetValue(t, out var configuration) ? configuration.Key : null).FirstOrDefault(k => k is not null);

        static bool IsNullableStruct(ITypeSymbol type, out ITypeSymbol underlying)
        {
            var nullable = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } named ? named : null;
            underlying = nullable?.TypeArguments[0]!;
            return nullable is not null;
        }

        bool HasCustom(ITypeSymbol type) => IsCustom(type) ||
            IsNullableStruct(type, out var underlying) && IsCustom(underlying);

        bool IsFrameworkType(ITypeSymbol type)
        {
            if (type is not INamedTypeSymbol || SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly)) return false;
            var ns = type.ContainingNamespace;
            while (ns is { ContainingNamespace.IsGlobalNamespace: false }) ns = ns.ContainingNamespace;
            return ns?.Name is "System" or "Microsoft" && FindInterface(type, "System.Collections.Generic.IEnumerable<T>") is null;
        }

        bool IsAtomic(ITypeSymbol type) =>
            IsNullableStruct(type, out var underlying) ? IsAtomic(underlying) :
            RelatedTypes(type).Any(t => configurations.TryGetValue(t, out var configuration) && configuration.Atomic) ||
            type.SpecialType is SpecialType.System_String or SpecialType.System_Object ||
            type.TypeKind == TypeKind.Delegate || IsFrameworkType(type) ||
            type.IsValueType && FindInterface(type, "System.Collections.Generic.IEnumerable<T>") is null;

        void EmitMethod(TypeModel model)
        {
            var type = model.Type;
            var parameterType = Name(type) + (type.IsReferenceType ? "?" : "");
            var accessibility = IsPublic(type) ? "public" : "internal";
            var extension = configurations.ContainsKey(type) ? "this " : "";
            var immutableArray = type is INamedTypeSymbol named && named.OriginalDefinition.ToDisplayString() == "System.Collections.Immutable.ImmutableArray<T>";
            var custom = IsCustom(type);
            Line($"    private static void CollectDifferences({parameterType} oldValue, {parameterType} newValue, {Runtime}DiffCollector collector)");
            Line("    {");
            if (custom)
            {
                var bang = type.IsReferenceType ? "!" : "";
                Line($"        collector.AddRange(Diff(oldValue{bang}, newValue{bang}, collector.Path, collector.Settings));");
            }
            else if (model.Atomic)
            {
                Line($"        if (!global::System.Collections.Generic.EqualityComparer<{parameterType}>.Default.Equals(oldValue, newValue)) collector.Changed(oldValue, newValue);");
            }
            else if (model.Underlying is not null)
            {
                Line("        if (!oldValue.HasValue || !newValue.HasValue)");
                Line("        {");
                Line("            if (oldValue.HasValue != newValue.HasValue) collector.Changed(oldValue, newValue);");
                Line("            return;");
                Line("        }");
                Line("        CollectDifferences(oldValue.Value, newValue.Value, collector);");
            }
            else if (model.Dictionary is not null)
            {
                var args = model.Dictionary.TypeArguments;
                var exact = type is INamedTypeSymbol exactType && exactType.OriginalDefinition.ToDisplayString() is
                    "System.Collections.Immutable.ImmutableDictionary<TKey, TValue>" or "System.Collections.Generic.Dictionary<TKey, TValue>";
                var contract = $"global::System.Collections.Generic.{(model.ReadOnlyDictionary ? "IReadOnlyDictionary" : "IDictionary")}<{Name(args[0])}, {NullableName(args[1])}>?";
                var cast = exact ? "" : $"({contract})";
                Line($"        collector.Dictionary<{Name(args[0])}, {NullableName(args[1])}>({cast}oldValue, {cast}newValue, CollectDifferences);");
            }
            else if (model.Element is not null)
            {
                if (immutableArray)
                {
                    Line("        if (oldValue.IsDefault || newValue.IsDefault)");
                    Line("        {");
                    Line("            if (!oldValue.Equals(newValue)) collector.Changed(oldValue, newValue);");
                    Line("            return;");
                    Line("        }");
                }
                var element = NullableName(model.Element);
                var atomic = IsAtomic(model.Element) && !HasCustom(model.Element) ? "true" : "false";
                if (model.Key is not null)
                {
                    var keyType = IsNullableStruct(model.Key.Type, out _) ? "object" : Name(model.Key.Type);
                    if (immutableArray) Line("        if (oldValue == newValue) return;");
                    Line($"        collector.Keyed<{element}, {keyType}>(oldValue, newValue, static x => (({Name(model.Key.ContainingType)})x!).{Escape(model.Key.Name)}!, CollectDifferences);");
                }
                else if (model.Set is not null)
                {
                    var contract = $"global::System.Collections.Generic.{model.Set}<{element}>?";
                    Line($"        collector.Set<{element}>(({contract})oldValue, ({contract})newValue);");
                }
                else if (immutableArray || type is IArrayTypeSymbol)
                    Line($"        collector.Array<{element}>(oldValue, newValue, CollectDifferences, {atomic});");
                else if (FindInterface(type, "System.Collections.Generic.IReadOnlyList<T>") is { } list && SymbolEqualityComparer.Default.Equals(list.TypeArguments[0], model.Element))
                {
                    var contract = $"global::System.Collections.Generic.IReadOnlyList<{element}>?";
                    Line($"        collector.List<{element}>(({contract})oldValue, ({contract})newValue, CollectDifferences, {atomic});");
                }
                else
                    Line($"        collector.Enumerable<{element}>(oldValue, newValue, CollectDifferences, {atomic});");
            }
            else
            {
                Line("        if (global::System.Object.ReferenceEquals(oldValue, newValue)) return;");
                Line("        if (oldValue is null || newValue is null || oldValue.GetType() != newValue.GetType())");
                Line("        {");
                Line("            collector.Changed(oldValue, newValue);");
                Line("            return;");
                Line("        }");
                for (var index = 0; index < model.Derived.Length; index++)
                {
                    var derived = Name(model.Derived[index]);
                    Line($"        if (oldValue is {derived} derived{index})");
                    Line("        {");
                    Line($"            CollectDifferences(derived{index}, ({derived})newValue, collector);");
                    Line("            return;");
                    Line("        }");
                }
                Line($"        if (oldValue.GetType() != typeof({Name(type)})) {{ collector.UnknownSubtype(oldValue, newValue); return; }}");
                var unordered = new HashSet<string>(RelatedTypes(type).Where(configurations.ContainsKey)
                    .SelectMany(t => configurations[t].UnorderedProperties), StringComparer.Ordinal);
                foreach (var property in model.Properties)
                {
                    var name = Escape(property.Name);
                    var qualify = HidesProperty(type, property) && compilation.IsSymbolAccessibleWithin(property.ContainingType, host)
                        ? Name(property.ContainingType) : null;
                    string Access(string value) => qualify is null ? $"{value}.{name}" : $"(({qualify}){value}).{name}";
                    var oldAccess = Access("oldValue");
                    var newAccess = Access("newValue");
                    var literal = SymbolDisplay.FormatLiteral(property.Name, true);
                    var propertyType = NullableName(property.Type);
                    var hasCustom = HasCustom(property.Type);
                    if (unordered.Contains(property.Name) && Classify(property.Type) == UnorderedKind.Multiset)
                    {
                        // Unordered is per property, so the call is emitted at the property site and the shared per-type method stays ordered.
                        var shortcut = property.Type.IsReferenceType ? $"!global::System.Object.ReferenceEquals({oldAccess}, {newAccess}) && " : "";
                        Line($"        if ({shortcut}collector.Enter({literal}))");
                        Line("        {");
                        var nullable = IsNullableStruct(property.Type, out var collection);
                        collection ??= property.Type;
                        var element = NullableName(FindInterface(collection, "System.Collections.Generic.IEnumerable<T>")!.TypeArguments[0]);
                        var indent = nullable ? "                " : "            ";
                        if (nullable)
                        {
                            Line($"            if (!{oldAccess}.HasValue || !{newAccess}.HasValue)");
                            Line("            {");
                            Line($"                if ({oldAccess}.HasValue != {newAccess}.HasValue) collector.Changed({oldAccess}, {newAccess});");
                            Line("            }");
                            Line("            else");
                            Line("            {");
                        }
                        var valueSuffix = nullable ? ".Value" : "";
                        var exactArray = collection is INamedTypeSymbol arrayType && arrayType.OriginalDefinition.ToDisplayString() == "System.Collections.Immutable.ImmutableArray<T>";
                        var cast = exactArray ? "" : $"(global::System.Collections.Generic.IEnumerable<{element}>?)";
                        Line($"{indent}collector.Unordered<{element}>({cast}{oldAccess}{valueSuffix}, {cast}{newAccess}{valueSuffix});");
                        if (nullable) Line("            }");
                        Line("            collector.Exit();");
                        Line("        }");
                    }
                    else if (!hasCustom && models.TryGetValue(Canonical(property.Type).WithNullableAnnotation(NullableAnnotation.NotAnnotated), out var propertyModel) && propertyModel.Atomic)
                        Line($"        if (!global::System.Collections.Generic.EqualityComparer<{propertyType}>.Default.Equals({oldAccess}, {newAccess})) collector.Changed({literal}, {oldAccess}, {newAccess});");
                    else
                    {
                        var shortcut = property.Type.IsReferenceType ? $"!global::System.Object.ReferenceEquals({oldAccess}, {newAccess}) && " : "";
                        Line($"        if ({shortcut}collector.Enter({literal}))");
                        Line("        {");
                        Line($"            CollectDifferences({oldAccess}, {newAccess}, collector);");
                        Line("            collector.Exit();");
                        Line("        }");
                    }
                    Line("        if (collector.Stopped) return;");
                }
            }
            Line("    }");
            if (!custom)
                Line($"    {accessibility} static {Result} Diff({extension}{parameterType} oldValue, {parameterType} newValue, {Runtime}PropertyPath? path = null, {Runtime}DiffSettings? settings = null)" +
                    $" => {Runtime}DiffCollector.Collect<{parameterType}>(oldValue, newValue, path, settings, CollectDifferences);");
            if (!host.GetMembers("HasDifferences").OfType<IMethodSymbol>().Any(m => m.Parameters.Length >= 2 &&
                    SymbolEqualityComparer.Default.Equals(Canonical(m.Parameters[0].Type), type) && SymbolEqualityComparer.Default.Equals(Canonical(m.Parameters[1].Type), type)))
                Line($"    {accessibility} static bool HasDifferences({extension}{parameterType} oldValue, {parameterType} newValue, {Runtime}DiffSettings? settings = null)" +
                    $" => {Runtime}DiffCollector.HasDifferences<{parameterType}>(oldValue, newValue, null, settings, CollectDifferences);");
        }

        ITypeSymbol Canonical(ITypeSymbol type) => CanonicalType(compilation, type);

        bool IsCustom(ITypeSymbol type) => customMethods.ContainsKey(Canonical(type));

        string Name(ITypeSymbol type) => Canonical(type).WithNullableAnnotation(NullableAnnotation.NotAnnotated)
            .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));

        string NullableName(ITypeSymbol type) => Name(type) +
            (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated ? "?" : "");

        void Fail(ITypeSymbol type, string via, Location? root, string reason)
        {
            failed = true;
            Report(UnsupportedType, root ?? host.Locations.FirstOrDefault(), Name(type), via, reason);
        }

        void Line(string line) => source.AppendLine(line);
    }

    // Tuples that differ only in element names are one type; the names are stripped so they share one comparison and one overload.
    static ITypeSymbol CanonicalType(Compilation compilation, ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                var element = CanonicalType(compilation, array.ElementType);
                return ReferenceEquals(element, array.ElementType) ? type : compilation.CreateArrayTypeSymbol(element, array.Rank, array.NullableAnnotation);
            case INamedTypeSymbol { IsTupleType: true, TupleUnderlyingType: { } underlying }:
                return CanonicalType(compilation, underlying).WithNullableAnnotation(type.NullableAnnotation);
            case INamedTypeSymbol { IsGenericType: true } or INamedTypeSymbol { ContainingType.IsGenericType: true }:
                var named = (INamedTypeSymbol)type;
                var container = named.ContainingType is { } outer ? (INamedTypeSymbol)CanonicalType(compilation, outer) : null;
                var arguments = named.TypeArguments.Select(a => CanonicalType(compilation, a)).ToImmutableArray();
                if (ReferenceEquals(container, named.ContainingType) && !arguments.Where((a, i) => !ReferenceEquals(a, named.TypeArguments[i])).Any()) return type;
                var definition = container is null ? named.ConstructedFrom : container.GetTypeMembers(named.Name, named.Arity).First();
                var rebuilt = named.Arity > 0 ? definition.Construct(arguments, named.TypeArgumentNullableAnnotations) : definition;
                return rebuilt.WithNullableAnnotation(named.NullableAnnotation);
            default:
                return type;
        }
    }

    enum UnorderedKind { NotCollection, NoOp, Dictionary, Complex, Multiset }

    sealed class TypeModel(ITypeSymbol type)
    {
        public readonly ITypeSymbol Type = type;
        public bool Atomic;
        public INamedTypeSymbol? Dictionary;
        public bool ReadOnlyDictionary;
        public ITypeSymbol? Underlying;
        public IPropertySymbol? Key;
        public string? Set;
        public ITypeSymbol? Element;
        public IPropertySymbol[] Properties = [];
        public INamedTypeSymbol[] Derived = [];
    }

    static INamedTypeSymbol? FindInterface(ITypeSymbol type, string definition) =>
        type is INamedTypeSymbol named && named.OriginalDefinition.ToDisplayString() == definition ? named :
            type.AllInterfaces.FirstOrDefault(i => i.OriginalDefinition.ToDisplayString() == definition);

    // True when "value.Name" on the model type would not bind to the selected property, because a more-derived type declares another member of that name.
    static bool HidesProperty(ITypeSymbol type, IPropertySymbol property)
    {
        var declaring = property.ContainingType;
        if (SymbolEqualityComparer.Default.Equals(declaring, type)) return false;
        if (type.TypeKind != TypeKind.Interface)
        {
            for (ITypeSymbol? current = type; current is not null && !SymbolEqualityComparer.Default.Equals(current, declaring); current = current.BaseType)
                if (current.GetMembers(property.Name).Length > 0) return true;
            return false;
        }
        return RelatedTypes(type).Any(t => !SymbolEqualityComparer.Default.Equals(t, declaring) &&
            (SymbolEqualityComparer.Default.Equals(t, type) || t.AllInterfaces.Contains(declaring, SymbolEqualityComparer.Default)) &&
            t.GetMembers(property.Name).Length > 0);
    }

    static IEnumerable<ITypeSymbol> RelatedTypes(ITypeSymbol type)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType) yield return current;
        foreach (var contract in type.AllInterfaces) yield return contract;
    }

    static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceOrTypeSymbol parent)
    {
        foreach (var member in parent.GetMembers().OfType<INamespaceOrTypeSymbol>())
        {
            if (member is INamedTypeSymbol type) yield return type;
            foreach (var nested in AllTypes(member)) yield return nested;
        }
    }

    static bool HasOpenType(ITypeSymbol type) => type.TypeKind == TypeKind.TypeParameter ||
        type is INamedTypeSymbol named && (named.IsUnboundGenericType || named.TypeArguments.Any(HasOpenType) ||
            named.ContainingType is not null && HasOpenType(named.ContainingType)) ||
        type is IArrayTypeSymbol array && HasOpenType(array.ElementType);

    static bool IsPublic(ITypeSymbol type) => type is IArrayTypeSymbol array ? IsPublic(array.ElementType) :
        type.DeclaredAccessibility == Accessibility.Public &&
        (type.ContainingType is null || IsPublic(type.ContainingType)) &&
        (type is not INamedTypeSymbol named || named.TypeArguments.All(IsPublic));

    static string Escape(string identifier) => "@" + identifier;
}
