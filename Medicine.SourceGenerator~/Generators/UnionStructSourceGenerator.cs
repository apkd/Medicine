using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static System.StringComparison;
using static Constants;
using static Microsoft.CodeAnalysis.Accessibility;

[Generator]
public sealed class UnionStructSourceGenerator : IIncrementalGenerator
{
    record struct InterfaceMemberInput
    {
        public string Name { get; init; }
        public string ReturnTypeFQN { get; init; }
        public EquatableArray<string> Parameters { get; init; }
        public EquatableArray<string> ParameterTypeFQNs { get; init; }
        public EquatableArray<byte> ParameterRefKinds { get; init; }
        public bool IsProperty { get; init; }
        public bool CanGet { get; init; }
        public bool CanSet { get; init; }
    }

    record struct HeaderFieldInput
    {
        public string Name { get; init; }
        public string TypeFQN { get; init; }
        public bool CanGet { get; init; }
        public bool CanSet { get; init; }
    }

    readonly record struct BaseDeferredInput(
        EquatableArray<InterfaceMemberInput> InterfaceMembers,
        EquatableArray<HeaderFieldInput> HeaderFields,
        int EstimatedSizeInBytes
    );

    record struct DerivedInput
    {
        public string Name { get; init; }
        public string FQN { get; init; }
        public EquatableArray<string> Declaration { get; init; }
        public byte AssignedId { get; init; }
        public int EstimatedSizeInBytes { get; init; }
        public bool HasDirectHeader { get; init; }
        public EquatableArray<string> PublicMethodSignatures { get; init; }
        public EquatableArray<string> PublicGettableProperties { get; init; }
        public EquatableArray<string> PublicSettableProperties { get; init; }
        public EquatableArray<string> MemberNames { get; init; }
        public EquatableArray<string> ConstructorMemberInitializers { get; init; }
        public bool HasParameterlessConstructor { get; init; }
    }

    record struct DerivedDeferredInput
    {
        public int EstimatedSizeInBytes { get; init; }
        public EquatableArray<string> PublicMethodSignatures { get; init; }
        public EquatableArray<string> PublicGettableProperties { get; init; }
        public EquatableArray<string> PublicSettableProperties { get; init; }
        public EquatableArray<string> MemberNames { get; init; }
        public EquatableArray<string> ConstructorMemberInitializers { get; init; }
        public bool HasParameterlessConstructor { get; init; }
    }

    readonly record struct DerivedFacts(
        EquatableArray<string> ImplementedInterfaceFQNs,
        EquatableArray<string> HeaderChainFQNs,
        string DirectHeaderFQN
    )
    {
        public bool BelongsTo(string interfaceFQN, string headerFQN)
            => ImplementedInterfaceFQNs.AsSpan().IndexOf(interfaceFQN) >= 0
               && HeaderChainFQNs.AsSpan().IndexOf(headerFQN) >= 0;
    }

    readonly record struct TagFormatter(string Access, string Signature);

    record struct Derived : ISourceGeneratorPassData
    {
        public string? SourceGeneratorOutputFilename { get; init; }
        public string? SourceGeneratorError { get; init; }
        public LocationInfo? SourceGeneratorLocation { get; set; }

        public string DerivedFQN { get; init; }
        public string DerivedName { get; init; }
        public EquatableArray<string> Declaration { get; init; }
        public byte? ForcedId { get; init; }
        public DerivedFacts Facts { get; init; }
        public DerivedDeferredInput DeferredInput { get; init; }

        /// <summary>
        /// Builds <see cref="DeferredInput"/> from the symbol; excluded from equality.
        /// </summary>
        public Defer<DerivedDeferredInput>? DeferredInputBuilder { get; init; }

        // ReSharper disable once UnusedAutoPropertyAccessor.Local
        public ulong DerivedTextCheckSumForCache { get; init; }

        // ReSharper disable once UnusedAutoPropertyAccessor.Local
        public ParseOptions? ParseOptions { get; init; }

        /// <summary>
        /// Runs <see cref="DeferredInputBuilder"/>. The step after the transform calls this, so the builder runs only for new
        /// or changed items, and then drops its factory. Roslyn keeps the transform's previous item when a new one equals it,
        /// and an unevaluated builder in that item would keep the symbol's compilation alive.
        /// </summary>
        public readonly Derived WithDeferredInput()
            => this with { DeferredInput = DeferredInputBuilder?.Value ?? default, DeferredInputBuilder = null };
    }

    record struct GeneratorInput : ISourceGeneratorPassData
    {
        public string? SourceGeneratorOutputFilename { get; init; }
        public string? SourceGeneratorError { get; init; }
        public LocationInfo? SourceGeneratorLocation { get; set; }
        public bool ShouldEmitDocs { get; init; }

        public LanguageVersion LangVersion { get; init; }
        public bool HasFixedStringBytes { get; init; }
        public TagFormatter? Formatter { get; init; }
        public EquatableArray<string> BaseDeclaration { get; init; }
        public string BaseTypeName { get; init; }
        public string BaseTypeFQN { get; init; }
        public string InterfaceFQN { get; init; }
        public string TypeIDEnumFQN { get; init; }
        public string TypeIDFieldName { get; init; }
        public string FormatterType { get; init; }
        public string RootTypeFQN { get; init; }
        public string RootInterfaceFQN { get; init; }
        public bool IsRootTypeIDOwner { get; init; }
        public bool HasParentHeader { get; init; }
        public string ParentTypeName { get; init; }
        public string ParentTypeFQN { get; init; }
        public bool ParentIsGenericType { get; init; }
        public bool IsPublic { get; init; }
        public bool IsGenericType { get; init; }

        public BaseDeferredInput DeferredInput { get; init; }
        public EquatableArray<DerivedInput> DerivedStructs { get; init; }

        /// <summary>
        /// Builds <see cref="DeferredInput"/> from the symbols; excluded from equality.
        /// </summary>
        public Defer<BaseDeferredInput>? DeferredInputBuilder { get; init; }

        // ReSharper disable once UnusedAutoPropertyAccessor.Local
        public ulong BaseTextCheckSumForCache { get; init; }

        // ReSharper disable once UnusedAutoPropertyAccessor.Local
        public ParseOptions? ParseOptions { get; init; }

        /// <inheritdoc cref="Derived.WithDeferredInput"/>
        public readonly GeneratorInput WithDeferredInput()
            => this with { DeferredInput = DeferredInputBuilder?.Value ?? default, DeferredInputBuilder = null };
    }

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var compilationOptions = context.CompilationProvider.Select((c, _) => (
            LangVersion: c is CSharpCompilation comp ? comp.LanguageVersion : LanguageVersion.LatestMajor,
            HasFixedStringBytes: c.GetTypeByMetadataName("Unity.Collections.FixedString32Bytes") is not null
        ));

        var baseStructs = context
            .ForAttributeEx(
                fullyQualifiedMetadataName: UnionHeaderStructAttributeMetadataName,
                predicate: (node, _) => node is StructDeclarationSyntax,
                transform: TransformBase
            )
            .SelectEx(static (x, _) => x.WithDeferredInput());

        var candidateStructs = context
            .ForAttributeEx(
                fullyQualifiedMetadataName: UnionStructAttributeMetadataName,
                predicate: (node, _) => node is StructDeclarationSyntax { BaseList.Types.Count: > 0 },
                transform: TransformDerivedCandidate
            )
            .SelectEx(static (x, _) => x.WithDeferredInput())
            .Collect();

        context.RegisterSourceOutputEx(
            source: baseStructs
                .Combine(candidateStructs)
                .SelectEx(CombineBaseAndDerived)
                .Combine(compilationOptions)
                .Select((x, _) => x.Left with { LangVersion = x.Right.LangVersion, HasFixedStringBytes = x.Right.HasFixedStringBytes })
                .CombineWithGeneratorEnvironment(context)
                .Select((x, ct) => x.Values with { ShouldEmitDocs = x.Environment.ShouldEmitDocs }),
            action: GenerateSource
        );
    }

    static string? GetOutputFilename(AttributeSyntaxContext context)
    {
        if (context.TargetNode is not TypeDeclarationSyntax
            {
                ShortName: { Length: > 0 } name,
                FullName: { Length: > 0 } fullName,
                SyntaxTree.FilePath: { Length: > 0 } filePath,
            })
            return null;

        return Utility.GetOutputFilename(
            filePath: filePath,
            targetNodeName: name,
            additionalNameForHash: fullName,
            label: $"[Union]"
        );
    }

    static GeneratorInput TransformBase(AttributeSyntaxContext context, CancellationToken ct)
    {
        string? outputFilename = GetOutputFilename(context);

        if (context is not { TargetSymbol: ITypeSymbol symbol, TargetNode: StructDeclarationSyntax structDecl })
        {
            return new()
            {
                SourceGeneratorOutputFilename = outputFilename,
                SourceGeneratorError = "Unexpected target shape for [UnionHeader].",
                SourceGeneratorLocation = context.TargetNode.GetLocation(),
            };
        }

        if (symbol is not INamedTypeSymbol baseSymbol)
        {
            return new()
            {
                SourceGeneratorOutputFilename = outputFilename,
                SourceGeneratorError = "Unexpected target symbol for [UnionHeader].",
                SourceGeneratorLocation = context.TargetNode.GetLocation(),
            };
        }

        var symbolMembers = symbol.GetMembers().AsArray();
        var symbolTypeMembers = symbol.GetTypeMembers().AsArray();

        var interfaceSymbol = symbolTypeMembers.FirstOrDefault(x => x.Name is "Interface")
                              ?? symbolTypeMembers.FirstOrDefault(x => x.TypeKind is TypeKind.Interface);

        if (interfaceSymbol is null)
        {
            return new()
            {
                SourceGeneratorOutputFilename = outputFilename,
                SourceGeneratorLocation = context.TargetNode.GetLocation(),
            };
        }

        var typeIDEnumSymbol = symbolTypeMembers.FirstOrDefault(x => x.Name is "TypeIDs");
        var typeIDField = symbolMembers.FirstOrDefault(x => x is IFieldSymbol { Name: "TypeID", Type.Name: "TypeIDs" });
        var parentHeader = GetFirstHeaderFieldType(baseSymbol);

        var parentInterface = parentHeader is not null
            ? GetUnionInterface(parentHeader)
            : null;

        bool hasNestedParent
            = parentHeader is not null &&
              parentInterface is not null &&
              ImplementsInterface(interfaceSymbol, parentInterface);

        bool isRootTypeIdOwner = !hasNestedParent || typeIDField is not null;

        var rootHeader = isRootTypeIdOwner
            ? baseSymbol
            : GetRootHeader(baseSymbol, interfaceSymbol);

        var rootInterface = isRootTypeIdOwner
            ? interfaceSymbol
            : GetUnionInterface(rootHeader) ?? interfaceSymbol;

        var rootTypeIDEnumSymbol = rootHeader.GetTypeMembers().FirstOrDefault(x => x.Name is "TypeIDs");
        string baseTypeFQN = baseSymbol.FQN;
        string interfaceFQN = interfaceSymbol.FQN;
        string rootHeaderFQN = rootHeader.FQN;
        string rootInterfaceFQN = rootInterface.FQN;

        return new()
        {
            SourceGeneratorOutputFilename = outputFilename,
            BaseDeclaration = Utility.DeconstructTypeDeclaration(structDecl),
            BaseTypeName = symbol.Name,
            BaseTypeFQN = baseTypeFQN,
            InterfaceFQN = interfaceFQN,
            TypeIDEnumFQN = isRootTypeIdOwner
                ? typeIDEnumSymbol?.FQN ?? $"{baseTypeFQN}.TypeIDs"
                : rootTypeIDEnumSymbol?.FQN ?? $"{rootHeaderFQN}.TypeIDs",
            TypeIDFieldName = typeIDField?.Name ?? "TypeID",
            FormatterType = GetFormatterType(rootHeader.ContainingAssembly),
            Formatter = isRootTypeIdOwner ? GetTagFormatter(baseSymbol) : null,
            RootTypeFQN = rootHeaderFQN,
            RootInterfaceFQN = rootInterfaceFQN,
            IsRootTypeIDOwner = isRootTypeIdOwner,
            HasParentHeader = hasNestedParent,
            ParentTypeName = hasNestedParent ? parentHeader!.Name : "",
            ParentTypeFQN = hasNestedParent ? parentHeader!.FQN : "",
            ParentIsGenericType = hasNestedParent && parentHeader!.IsGenericType,
            IsPublic = structDecl.Modifiers.Any(SyntaxKind.PublicKeyword),
            IsGenericType = baseSymbol.IsGenericType,
            DeferredInputBuilder = new(() => new(
                BuildInterfaceMembers(interfaceSymbol),
                BuildHeaderFields(baseSymbol),
                StructSizeEstimator.EstimateTypeSizeInBytes(baseSymbol)
            )),
            BaseTextCheckSumForCache = structDecl.SyntaxTree.GetText(ct).CalculateChecksum64(),
            ParseOptions = structDecl.SyntaxTree.Options,
        };

        static bool ImplementsInterface(INamedTypeSymbol symbol, INamedTypeSymbol interfaceSymbol)
        {
            foreach (var x in symbol.AllInterfaces)
                if (SymbolEqualityComparer.Default.Equals(x, interfaceSymbol))
                    return true;

            return false;
        }
    }

    // Keep overloads from different assemblies distinct without putting user type names in the generated identifier.
    static string GetFormatterType(IAssemblySymbol assembly)
        => $"{m}UnionTagFormatter_{BitConverter.ToString(Encoding.UTF8.GetBytes(assembly.Name)).Replace("-", "")}";

    static TagFormatter? GetTagFormatter(INamedTypeSymbol header)
    {
        bool isPublic = true;
        for (var scope = header; scope is not null; scope = scope.ContainingType)
        {
            if (!scope.IsAccessible)
                return null;
            isPublic &= scope.DeclaredAccessibility == Public;
        }

        string access = isPublic ? "public" : "internal";
        if (!header.IsGenericType)
            return new(access, $"ToFixedString(this {header.FQN}.TypeIDs id)");

        var names = new Dictionary<ISymbol, string>(SymbolEqualityComparer.Default);
        var signature = new StringBuilder("ToFixedString<");
        var constraints = new StringBuilder();
        var qualified = SymbolDisplayFormat.FullyQualifiedFormat;
        var constrained = qualified.AddGenericsOptions(SymbolDisplayGenericsOptions.IncludeTypeConstraints)
            .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        CollectScope(header);
        signature.Append(">(this ").Append(Render(header.ToDisplayParts(qualified))).Append(".TypeIDs id)").Append(constraints);
        return new(access, signature.ToString());

        void CollectScope(INamedTypeSymbol scope)
        {
            if (scope.ContainingType is { } outer)
                CollectScope(outer);
            if (scope.TypeParameters.IsEmpty)
                return;

            foreach (var parameter in scope.TypeParameters)
            {
                if (names.Count != 0)
                    signature.Append(", ");
                string name = $"T{names.Count}";
                names.Add(parameter, name);
                signature.Append(name);
            }

            string clauses = Render(scope.ToDisplayParts(constrained)
                .SkipWhile(p => p.Kind != SymbolDisplayPartKind.Keyword || p.ToString() != "where"));
            if (clauses.Length > 0)
                constraints.Append(' ').Append(clauses);
        }

        string Render(IEnumerable<SymbolDisplayPart> parts)
            => string.Concat(parts.Select(p => p.Symbol is ITypeParameterSymbol t ? names[t] : p.ToString()));
    }

    static InterfaceMemberInput[] BuildInterfaceMembers(INamedTypeSymbol interfaceSymbol)
    {
        using var r1 = Scratch.RentA<List<InterfaceMemberInput>>(out var members);
        using var r2 = Scratch.RentA<HashSet<MethodSignatureKey>>(out var seenMethods);
        using var r3 = Scratch.RentA<HashSet<PropertySignatureKey>>(out var seenProperties);

        var interfaces = interfaceSymbol.AllInterfaces.AsArray();
        Array.Sort(interfaces, static (left, right) => left.FQN.CompareTo(right.FQN, Ordinal));

        AddMembers(interfaceSymbol);
        foreach (var @interface in interfaces)
            AddMembers(@interface);

        return members.ToArray();

        void AddMembers(INamedTypeSymbol @interface)
        {
            var declaredMembers = @interface.GetMembers()
                .OrderBy(x => x.Locations.FirstOrDefault()?.SourceTree?.FilePath, StringComparer.Ordinal)
                .ThenBy(x => x.Locations.FirstOrDefault()?.SourceSpan.Start ?? int.MaxValue)
                .ThenBy(x => x.Name, StringComparer.Ordinal);

            foreach (var member in declaredMembers)
            {
                if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method)
                {
                    if (!seenMethods.Add(new(method)))
                        continue;

                    int parameterCount = method.Parameters.Length;
                    var parameterRefKinds = new byte[parameterCount];
                    string[] parameterTypeFQNs = new string[parameterCount];
                    string[] parameters = new string[parameterCount];

                    for (int i = 0; i < parameterCount; i++)
                    {
                        var parameter = method.Parameters[i];
                        string parameterTypeFQN = parameter.Type.FQN;
                        parameterRefKinds[i] = (byte)parameter.RefKind;
                        parameters[i] = $"{parameterTypeFQN} {parameter.Name}";
                        parameterTypeFQNs[i] = parameterTypeFQN;
                    }

                    members.Add(
                        new()
                        {
                            Name = method.Name,
                            ReturnTypeFQN = method.ReturnType.FQN,
                            Parameters = parameters,
                            ParameterTypeFQNs = parameterTypeFQNs,
                            ParameterRefKinds = parameterRefKinds,
                            IsProperty = false,
                        }
                    );

                    continue;
                }

                if (member is not IPropertySymbol property)
                    continue;

                bool canGet = property.GetMethod is not null;
                bool canSet = property.SetMethod is not null;

                if (!canGet && !canSet)
                    continue;

                if (!seenProperties.Add(new(property)))
                    continue;

                members.Add(
                    new()
                    {
                        Name = property.Name,
                        ReturnTypeFQN = property.Type.FQN,
                        IsProperty = true,
                        CanGet = canGet,
                        CanSet = canSet,
                    }
                );
            }
        }
    }

    static HeaderFieldInput[] BuildHeaderFields(INamedTypeSymbol headerSymbol)
    {
        using var c1 = Scratch.RentA<List<HeaderFieldInput>>(out var result);

        var fieldsAndProperties = headerSymbol
            .GetMembers()
            .Where(x => x is IFieldSymbol or IPropertySymbol)
            .OrderBy(x => x.Locations.FirstOrDefault()?.SourceSpan.Start ?? int.MaxValue);

        foreach (var member in fieldsAndProperties)
        {
            switch (member)
            {
                case IFieldSymbol { IsStatic: false, IsImplicitlyDeclared: false } field:
                {
                    if (!field.IsAccessible)
                        break;

                    result.Add(
                        new()
                        {
                            Name = field.Name,
                            TypeFQN = field.Type.FQN,
                            CanGet = true,
                            CanSet = !field.IsReadOnly && !field.IsConst,
                        }
                    );

                    break;
                }
                case IPropertySymbol { IsStatic: false, IsIndexer: false } property:
                {
                    bool canGet = property.GetMethod is { IsAccessible: true };
                    bool canSet = property.SetMethod is { IsAccessible: true };

                    if (!canGet && !canSet)
                        break;

                    result.Add(
                        new()
                        {
                            Name = property.Name,
                            TypeFQN = property.Type.FQN,
                            CanGet = canGet,
                            CanSet = canSet,
                        }
                    );

                    break;
                }
            }
        }

        return result.ToArray();
    }

    static Derived TransformDerivedCandidate(AttributeSyntaxContext context, CancellationToken ct)
    {
        if (context.TargetNode is not StructDeclarationSyntax structDecl || context.TargetSymbol is not INamedTypeSymbol symbol)
            return default;

        byte? forcedId = context.Attributes
            .First()
            .GetAttributeConstructorArguments(ct)
            .Get<byte>("id", null);

        if (forcedId == 0)
            forcedId = null;

        ulong fileChecksum = structDecl.SyntaxTree.GetText(ct).CalculateChecksum64();

        return new()
        {
            SourceGeneratorOutputFilename = GetOutputFilename(context),
            DerivedFQN = symbol.FQN,
            DerivedName = symbol.Name,
            Declaration = Utility.DeconstructTypeDeclaration(structDecl),
            ForcedId = forcedId,
            Facts = BuildDerivedFacts(symbol),
            DeferredInputBuilder = new(() => BuildDerivedDeferredInput(symbol)),
            DerivedTextCheckSumForCache = fileChecksum,
            ParseOptions = structDecl.SyntaxTree.Options,
        };
    }

    static DerivedFacts BuildDerivedFacts(INamedTypeSymbol symbol)
        => new(
            ImplementedInterfaceFQNs: BuildImplementedInterfaceFQNs(symbol),
            HeaderChainFQNs: BuildHeaderChainFQNs(symbol, out var directHeaderFQN),
            DirectHeaderFQN: directHeaderFQN
        );

    static string[] BuildImplementedInterfaceFQNs(INamedTypeSymbol symbol)
    {
        var interfaces = symbol.AllInterfaces.AsArray();
        if (interfaces.Length == 0)
            return [];

        string[] values = new string[interfaces.Length];
        for (int i = 0; i < interfaces.Length; i++)
            values[i] = interfaces[i].FQN;

        Array.Sort(values, StringComparer.Ordinal);
        return values;
    }

    static string[] BuildHeaderChainFQNs(INamedTypeSymbol symbol, out string directHeaderFQN)
    {
        var directHeader = GetFirstHeaderFieldType(symbol);
        if (directHeader is null)
        {
            directHeaderFQN = "";
            return [];
        }

        directHeaderFQN = directHeader.FQN;

        using var c1 = Scratch.RentA<List<string>>(out var chain);
        using var c2 = Scratch.RentA<HashSet<string>>(out var seen);
        for (var current = directHeader; current is not null && current.HasAttribute(UnionHeaderStructAttributeFQN); current = GetFirstHeaderFieldType(current))
        {
            string fqn = current.FQN;
            if (!seen.Add(fqn))
                break;

            chain.Add(fqn);
        }

        return chain.ToArray();
    }

    static DerivedDeferredInput BuildDerivedDeferredInput(INamedTypeSymbol symbol)
    {
        using var r1 = Scratch.RentA<HashSet<string>>(out var publicMethodSignatures);
        using var r2 = Scratch.RentA<HashSet<string>>(out var publicGettableProperties);
        using var r3 = Scratch.RentA<HashSet<string>>(out var publicSettableProperties);

        foreach (var member in symbol.GetMembers())
        {
            switch (member)
            {
                case IMethodSymbol { DeclaredAccessibility: Public, MethodKind: MethodKind.Ordinary, IsStatic: false } method:
                    publicMethodSignatures.Add(BuildMethodDispatchKey(method));
                    break;
                case IPropertySymbol { IsIndexer: false, IsStatic: false } property:
                    if (property.GetMethod is { DeclaredAccessibility: Public, IsStatic: false })
                        publicGettableProperties.Add(BuildPropertyDispatchKey(property.Name, property.Type.FQN));

                    if (property.SetMethod is { DeclaredAccessibility: Public, IsStatic: false })
                        publicSettableProperties.Add(BuildPropertyDispatchKey(property.Name, property.Type.FQN));

                    break;
            }
        }

        return new()
        {
            EstimatedSizeInBytes = StructSizeEstimator.EstimateTypeSizeInBytes(symbol),
            PublicMethodSignatures = ToSortedArray(publicMethodSignatures),
            PublicGettableProperties = ToSortedArray(publicGettableProperties),
            PublicSettableProperties = ToSortedArray(publicSettableProperties),
            MemberNames = symbol.GetMembers()
                .Select(x => x.Name)
                .Distinct()
                .ToArray(),
            ConstructorMemberInitializers = BuildConstructorMemberInitializers(symbol),
            HasParameterlessConstructor = symbol.InstanceConstructors.Any(x => x is { Parameters.Length: 0, IsImplicitlyDeclared: false }),
        };
    }

    static string BuildMethodDispatchKey(IMethodSymbol method)
    {
        using var r1 = Scratch.RentA<List<string>>(out var parts);
        parts.Add(method.Name);
        parts.Add(method.ReturnType.FQN);

        foreach (var parameter in method.Parameters)
        {
            parts.Add(((byte)parameter.RefKind).ToString(CultureInfo.InvariantCulture));
            parts.Add(parameter.Type.FQN);
        }

        return parts.Join("|");
    }

    static string BuildMethodDispatchKey(in InterfaceMemberInput member)
    {
        using var r1 = Scratch.RentA<List<string>>(out var parts);
        parts.Add(member.Name);
        parts.Add(member.ReturnTypeFQN);

        var parameterRefKinds = member.ParameterRefKinds.AsArray();
        var parameterTypeFQNs = member.ParameterTypeFQNs.AsArray();
        for (int i = 0; i < parameterTypeFQNs.Length; i++)
        {
            parts.Add(parameterRefKinds[i].ToString(CultureInfo.InvariantCulture));
            parts.Add(parameterTypeFQNs[i]);
        }

        return parts.Join("|");
    }

    static string BuildPropertyDispatchKey(string name, string typeFQN)
        => $"{name}|{typeFQN}";

    static bool CanUseDirectGetterFastPath(in DerivedInput derived, in InterfaceMemberInput member)
        => member.IsProperty
            ? HasDispatchKey(derived.PublicGettableProperties, BuildPropertyDispatchKey(member.Name, member.ReturnTypeFQN))
            : HasDispatchKey(derived.PublicMethodSignatures, BuildMethodDispatchKey(in member));

    static bool CanUseDirectSetterFastPath(in DerivedInput derived, in InterfaceMemberInput member)
        => HasDispatchKey(derived.PublicSettableProperties, BuildPropertyDispatchKey(member.Name, member.ReturnTypeFQN));

    static bool HasDispatchKey(EquatableArray<string> values, string key)
        => Array.BinarySearch(values.AsArray(), key, StringComparer.Ordinal) >= 0;

    static string[] ToSortedArray(HashSet<string> values)
    {
        var result = values.ToArray();
        Array.Sort(result, StringComparer.Ordinal);
        return result;
    }

    static string[] BuildConstructorMemberInitializers(INamedTypeSymbol symbol)
    {
        using var r1 = Scratch.RentA<List<string>>(out var members);

        var declarations = symbol.DeclaringSyntaxReferences
            .Select(x => x.GetSyntax())
            .OfType<StructDeclarationSyntax>()
            .OrderBy(x => x.SyntaxTree.FilePath, StringComparer.Ordinal)
            .ThenBy(x => x.SpanStart);

        foreach (var declaration in declarations)
        foreach (var member in declaration.Members)
        {
            if (member is FieldDeclarationSyntax field)
                if (field.Modifiers.None(SyntaxKind.StaticKeyword, SyntaxKind.ConstKeyword, SyntaxKind.FixedKeyword))
                    foreach (var variable in field.Declaration.Variables)
                        if (variable.Initializer is null)
                            members.Add(variable.Identifier.Text);

            if (member is PropertyDeclarationSyntax
                {
                    Initializer: null,
                    ExplicitInterfaceSpecifier: null,
                    IsAutoProperty: true,
                    Modifiers.IsStatic: false,
                    Identifier.Text: { } text,
                })
                members.Add(text);
        }

        return members.ToArray();
    }

    static GeneratorInput CombineBaseAndDerived((GeneratorInput Base, ImmutableArray<Derived> Candidates) input, CancellationToken ct)
    {
        var result = input.Base;
        var candidates = input.Candidates.AsArray();

        var firstError = result.GetError();

        if (firstError is null)
            foreach (var candidate in candidates)
                if ((firstError = candidate.GetError()) is not null)
                    break;

        return result with
        {
            DerivedStructs = firstError is null
                ? BuildDerivedStructs(candidates, result.InterfaceFQN, result.RootInterfaceFQN, result.BaseTypeFQN, result.RootTypeFQN)
                : [],
            SourceGeneratorError = firstError?.error,
            SourceGeneratorLocation = firstError?.location,
        };
    }

    readonly record struct CandidateSortItem(int CandidateIndex, string CandidateName, bool HasForcedId);

    readonly record struct AssignedCandidate(int CandidateIndex, byte AssignedId);

    static DerivedInput[] BuildDerivedStructs(Derived[] candidates, string interfaceFQN, string rootInterfaceFQN, string headerFQN, string rootHeaderFQN)
    {
        using var r1 = Scratch.RentA<List<CandidateSortItem>>(out var rootCandidates);
        using var r2 = Scratch.RentA<HashSet<byte>>(out var usedIds);
        using var r3 = Scratch.RentA<List<AssignedCandidate>>(out var assignedRootCandidates);
        using var r4 = Scratch.RentA<List<DerivedInput>>(out var derivedStructs);
        rootCandidates.EnsureCapacity(candidates.Length);

        for (int i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            if (!candidate.Facts.BelongsTo(rootInterfaceFQN, rootHeaderFQN))
                continue;

            if (candidate.ForcedId is { } forcedId)
            {
                rootCandidates.Add(new(i, candidate.DerivedName, true));
                usedIds.Add(forcedId);
            }
            else
            {
                rootCandidates.Add(new(i, candidate.DerivedName, false));
            }
        }

        if (rootCandidates.Count == 0)
            return [];

        rootCandidates.Sort(static (left, right) =>
            {
                if (left.HasForcedId != right.HasForcedId)
                    return left.HasForcedId ? -1 : 1;

                if (left.CandidateName.CompareTo(right.CandidateName, Ordinal) is var nameCompare and not 0)
                    return nameCompare;

                return left.CandidateIndex.CompareTo(right.CandidateIndex);
            }
        );

        assignedRootCandidates.EnsureCapacity(rootCandidates.Count);
        byte nextId = 1;
        foreach (var rootCandidate in rootCandidates)
        {
            assignedRootCandidates.Add(
                new(
                    rootCandidate.CandidateIndex,
                    candidates[rootCandidate.CandidateIndex].ForcedId ?? GetNextAvailableId(usedIds, ref nextId)
                )
            );
        }

        derivedStructs.EnsureCapacity(assignedRootCandidates.Count);
        foreach (var assigned in assignedRootCandidates)
        {
            var candidate = candidates[assigned.CandidateIndex];
            if (!candidate.Facts.BelongsTo(interfaceFQN, headerFQN))
                continue;

            var deferredInput = candidate.DeferredInput;

            derivedStructs.Add(
                new()
                {
                    Name = candidate.DerivedName,
                    FQN = candidate.DerivedFQN,
                    Declaration = candidate.Declaration,
                    AssignedId = assigned.AssignedId,
                    EstimatedSizeInBytes = deferredInput.EstimatedSizeInBytes,
                    HasDirectHeader = candidate.Facts.DirectHeaderFQN.Equals(headerFQN, Ordinal),
                    PublicMethodSignatures = deferredInput.PublicMethodSignatures,
                    PublicGettableProperties = deferredInput.PublicGettableProperties,
                    PublicSettableProperties = deferredInput.PublicSettableProperties,
                    MemberNames = deferredInput.MemberNames,
                    ConstructorMemberInitializers = deferredInput.ConstructorMemberInitializers,
                    HasParameterlessConstructor = deferredInput.HasParameterlessConstructor,
                }
            );
        }

        var result = derivedStructs.ToArray();
        Array.Sort(
            result,
            static (left, right) =>
            {
                var byId = left.AssignedId.CompareTo(right.AssignedId);
                if (byId != 0)
                    return byId;

                return left.Name.CompareTo(right.Name, Ordinal);
            }
        );

        return result;
    }

    static byte GetNextAvailableId(HashSet<byte> usedIds, ref byte nextId)
    {
        while (usedIds.Contains(nextId))
            nextId++;

        return nextId++;
    }

    static IFieldSymbol? GetFirstHeaderField(INamedTypeSymbol symbol)
        => symbol.GetMembers()
            .OfType<IFieldSymbol>()
            .Where(x => !x.IsStatic)
            .OrderBy(x => x.Locations.FirstOrDefault()?.SourceSpan.Start ?? int.MaxValue)
            .FirstOrDefault();

    static INamedTypeSymbol? GetFirstHeaderFieldType(INamedTypeSymbol symbol)
    {
        var firstField = GetFirstHeaderField(symbol);

        return firstField is { Type: INamedTypeSymbol headerType } && headerType.HasAttribute(UnionHeaderStructAttributeFQN)
            ? headerType
            : null;
    }

    static INamedTypeSymbol? GetUnionInterface(INamedTypeSymbol headerType)
    {
        var typeMembers = headerType.GetTypeMembers().AsArray();
        return typeMembers.FirstOrDefault(x => x is { Name: "Interface", TypeKind: TypeKind.Interface, DeclaredAccessibility: Public }) ??
               typeMembers.FirstOrDefault(x => x is { TypeKind: TypeKind.Interface, DeclaredAccessibility: Public });
    }

    static INamedTypeSymbol GetRootHeader(INamedTypeSymbol headerSymbol, INamedTypeSymbol headerInterface)
    {
        var currentHeader = headerSymbol;
        var currentInterface = headerInterface;
        using var r1 = Scratch.RentA<HashSet<string>>(out var visited);

        while (visited.Add(currentHeader.FQN))
        {
            var parentHeader = GetFirstHeaderFieldType(currentHeader);
            if (parentHeader is null)
                break;

            var parentInterface = GetUnionInterface(parentHeader);
            if (parentInterface is null)
                break;

            if (!ImplementsInterface(currentInterface, parentInterface))
                break;

            currentHeader = parentHeader;
            currentInterface = parentInterface;
        }

        return currentHeader;

        static bool ImplementsInterface(INamedTypeSymbol symbol, INamedTypeSymbol interfaceSymbol)
        {
            foreach (var x in symbol.AllInterfaces)
                if (SymbolEqualityComparer.Default.Equals(x, interfaceSymbol))
                    return true;

            return false;
        }
    }

    static void GenerateSource(SourceProductionContext context, SourceWriter src, GeneratorInput input)
    {
        src.ShouldEmitDocs = input.ShouldEmitDocs;

        string extensionsName = $"{input.BaseTypeName}Extensions";
        var derivedStructs = input.DerivedStructs.AsArray();
        var (interfaceMembers, headerFields, wrapperSizeInBytes) = input.DeferredInput;

        foreach (var derived in derivedStructs)
            if (derived.EstimatedSizeInBytes > wrapperSizeInBytes)
                wrapperSizeInBytes = derived.EstimatedSizeInBytes;

        int wrapperUlongCount = wrapperSizeInBytes > 0
            ? (wrapperSizeInBytes + sizeof(ulong) - 1) / sizeof(ulong)
            : 0;

        wrapperSizeInBytes = wrapperUlongCount * sizeof(ulong);
        bool emitWrapper = !input.IsGenericType && wrapperUlongCount > 0;

        src.Line.Write(Alias.UsingInline);
        if (input.Formatter.HasValue)
            src.Line.Write("using global::Unity.Collections;");
        src.Line.Write($"using {m}UnsafeUtility = global::Unity.Collections.LowLevel.Unsafe.UnsafeUtility;");
        src.Line.Write($"using {m}IgnoreWarning = global::Unity.Burst.CompilerServices.IgnoreWarningAttribute;");
        src.Linebreak();

        // 1. derived structs generated members
        foreach (var derived in derivedStructs)
        {
            foreach (var x in derived.Declaration.AsSpan())
            {
                src.Line.Write(x);
                src.Line.Write('{');
                src.IncreaseIndent();
            }

            foreach (var headerField in headerFields)
            {
                if (input.IsRootTypeIDOwner)
                    if (headerField.Name.Equals(input.TypeIDFieldName, Ordinal))
                        continue;

                if (derived.MemberNames.AsArray().Contains(headerField.Name))
                    continue;

                src.Line.Write($"public {headerField.TypeFQN} {headerField.Name}");
                using (src.Braces)
                {
                    if (headerField.CanGet)
                        src.Line.Write($"get => {m}UnsafeUtility.As<{derived.FQN}, {input.BaseTypeFQN}>(ref this).{headerField.Name};");

                    if (headerField.CanSet)
                        src.Line.Write($"set => {m}UnsafeUtility.As<{derived.FQN}, {input.BaseTypeFQN}>(ref this).{headerField.Name} = value;");
                }

                src.Linebreak();
            }

            if (input.IsRootTypeIDOwner)
            {
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Type identifier value for this union variant.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write($"public const {input.TypeIDEnumFQN} TypeID = {input.TypeIDEnumFQN}.{derived.Name};");
                src.Linebreak();

                if (input.LangVersion >= LanguageVersion.CSharp10 && !derived.HasParameterlessConstructor)
                {
                    src.Line.Write($"public {derived.Name}()");
                    using (src.Braces)
                    {
                        foreach (var initializer in derived.ConstructorMemberInitializers.AsSpan())
                            src.Line.Write($"{initializer} = default!;");

                        src.Line.Write($"{m}UnsafeUtility.As<{derived.FQN}, {input.BaseTypeFQN}>(ref this).{input.TypeIDFieldName} = TypeID;");
                    }
                }
            }

            src.TrimEndWhitespace();

            foreach (var _ in derived.Declaration.AsSpan())
            {
                src.DecreaseIndent();
                src.Line.Write('}');
            }

            src.Linebreak();
        }

        // 2. base struct generated members
        {
            foreach (var x in input.BaseDeclaration.AsSpan())
            {
                src.Line.Write(x);
                src.Line.Write('{');
                src.IncreaseIndent();
            }

            if (input.IsRootTypeIDOwner)
            {
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Enumerates generated union type identifiers.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write("public enum TypeIDs : byte");
                using (src.Braces)
                {
                    src.Line.Write("Unset = 0,");
                    foreach (var derived in derivedStructs)
                        src.Line.Write($"{derived.Name} = {derived.AssignedId},");
                }

                src.Linebreak();

                src.Line.Write("static readonly int[] derivedStructSizes =");
                using (src.Braces)
                {
                    byte maxId = derivedStructs.Length > 0
                        ? derivedStructs[^1].AssignedId
                        : (byte)0;

                    var sizes = new string[maxId + 1];
                    for (int i = 0; i < sizes.Length; i++)
                        sizes[i] = "-1";

                    foreach (var derived in derivedStructs)
                        sizes[derived.AssignedId] = $"{m}UnsafeUtility.SizeOf<{derived.FQN}>()";

                    for (int i = 0; i < sizes.Length; i++)
                        src.Line.Write($"{sizes[i]},");
                }

                src.Write(';').Linebreak();

                src.Line.Write("static readonly string[] derivedStructNames =");
                using (src.Braces)
                {
                    byte maxId = derivedStructs.Length > 0
                        ? derivedStructs[^1].AssignedId
                        : (byte)0;

                    var names = new string[maxId + 1];
                    for (int i = 0; i < names.Length; i++)
                        names[i] = $"\"Undefined (TypeID={i})\"";

                    foreach (var derived in derivedStructs)
                        names[derived.AssignedId] = $"\"{derived.Name}\"";

                    for (int i = 0; i < names.Length; i++)
                        src.Line.Write($"{names[i]},");
                }

                src.Write(';').Linebreak();

                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Returns the estimated size in bytes of the current union value.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write("public int SizeInBytes");
                using (src.Indent)
                {
                    if (derivedStructs.Length > 0)
                    {
                        src.Line.Write("=> TypeID switch");
                        using (src.Braces)
                        {
                            src.Line.Write($"<= TypeIDs.{derivedStructs[^1].Name} => derivedStructSizes[(int)TypeID],");
                            src.Line.Write("_ => -1,");
                        }
                    }
                    else
                    {
                        src.Line.Write("=> -1");
                    }
                }

                src.Write(';').Linebreak();

                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Returns the display name of the actual union type.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write("public string TypeName");
                using (src.Indent)
                {
                    src.Line.Write("=> TypeID switch");
                    using (src.Braces)
                    {
                        if (derivedStructs.Length > 0)
                            src.Line.Write($"<= TypeIDs.{derivedStructs[^1].Name} => derivedStructNames[(int)TypeID],");
                        else
                            src.Line.Write("TypeIDs.Unset => \"Undefined (TypeID=0)\",");

                        src.Line.Write("var unknown => $\"Unknown (TypeID={(byte)unknown})\",");
                    }
                }

                src.Write(';').Linebreak();
            }
            else
            {
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Returns the type identifier of the actual union type.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write($"public {input.TypeIDEnumFQN} TypeID");
                using (src.Indent)
                    src.Line.Write($"=> {m}UnsafeUtility.As<{input.BaseTypeFQN}, {input.ParentTypeFQN}>(ref this).TypeID");

                src.Write(';').Linebreak();

                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Returns the estimated size in bytes of the actual union type.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write("public int SizeInBytes");
                using (src.Indent)
                    src.Line.Write($"=> {m}UnsafeUtility.As<{input.BaseTypeFQN}, {input.ParentTypeFQN}>(ref this).SizeInBytes");

                src.Write(';').Linebreak();

                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Returns the display name of the actual union type.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write("public string TypeName");
                using (src.Indent)
                    src.Line.Write($"=> {m}UnsafeUtility.As<{input.BaseTypeFQN}, {input.ParentTypeFQN}>(ref this).TypeName");

                src.Write(';').Linebreak();
            }

            if (emitWrapper)
            {
                src.Line.Write("[global::System.Serializable]");
                src.Line.Write($"[global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Explicit, Size = {wrapperSizeInBytes})]");
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Mutable wrapper that exposes the header through the generated union interface.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write("public struct Wrapper : " + input.InterfaceFQN);
                using (src.Braces)
                {
                    src.Line.Write("[global::System.NonSerialized]");
                    src.Line.Write("[global::System.Runtime.InteropServices.FieldOffset(0)]");
                    src.Doc?.Write($"/// <summary>");
                    src.Doc?.Write($"/// Underlying union header value.");
                    src.Doc?.Write($"/// </summary>");
                    src.Line.Write($"public {input.BaseTypeFQN} Header;");
                    src.Linebreak();

                    for (int i = 0; i < wrapperUlongCount; i++)
                    {
                        int offset = i * sizeof(ulong);

                        src.Line.Write("[global::UnityEngine.SerializeField]");
                        src.Line.Write("[global::UnityEngine.HideInInspector]");
                        src.Line.Write($"[global::System.Runtime.InteropServices.FieldOffset({offset})]");
                        src.Line.Write($"ulong bytes{offset:D4};");
                        src.Linebreak();
                    }

                    foreach (var headerField in headerFields)
                    {
                        if (input.IsRootTypeIDOwner)
                            if (headerField.Name.Equals(input.TypeIDFieldName, Ordinal))
                                continue;

                        if (headerField.Name.Equals("Header", Ordinal))
                            continue;

                        src.Line.Write($"public {headerField.TypeFQN} {headerField.Name}");
                        using (src.Braces)
                        {
                            if (headerField.CanGet)
                                src.Line.Write($"get => Header.{headerField.Name};");

                            if (headerField.CanSet)
                                src.Line.Write($"set => Header.{headerField.Name} = value;");
                        }

                        src.Linebreak();
                    }

                    foreach (var member in interfaceMembers)
                    {
                        static string GetParameterName(string parameterDeclaration)
                            => parameterDeclaration.LastIndexOf(' ') switch
                            {
                                0     => parameterDeclaration,
                                var i => parameterDeclaration[(i + 1)..]
                            };

                        var parametersEnumerable = member.Parameters
                            .AsArray()
                            .Zip(member.ParameterRefKinds.AsArray().Cast<RefKind>(), (call, refKind) => (call, refKind))
                            .Select(x => $"{x.refKind.AsRefString()}{x.call}");

                        string parameters = parametersEnumerable.Join(", ");

                        var callParametersEnumerable = member.Parameters
                            .AsArray()
                            .Zip(member.ParameterRefKinds.AsArray().Cast<RefKind>(), (call, refKind) => (call, refKind))
                            .Select(x => $"{x.refKind.AsRefString()}{GetParameterName(x.call)}");

                        string callParameters = callParametersEnumerable.Join(", ");

                        if (!member.IsProperty)
                        {
                            string arguments = callParameters.Length > 0 ? $", {callParameters}" : "";
                            src.Line.Write($"public {member.ReturnTypeFQN} {member.Name}({parameters})");
                            using (src.Indent)
                                src.Line.Write($"=> global::{extensionsName}.{member.Name}(ref this.Header{arguments})");

                            src.Write(';').Linebreak();
                            src.Linebreak();
                            continue;
                        }

                        src.Line.Write($"public {member.ReturnTypeFQN} {member.Name}");
                        using (src.Braces)
                        {
                            if (member.CanGet)
                                src.Line.Write($"get => global::{extensionsName}.{member.Name}(ref this.Header);");

                            if (member.CanSet)
                                src.Line.Write($"set => global::{extensionsName}.{member.Name}(ref this.Header, value);");
                        }

                        src.Linebreak();
                    }
                }

                src.Linebreak();
            }

            foreach (var _ in input.BaseDeclaration.AsSpan())
            {
                src.DecreaseIndent();
                src.Line.Write('}');
            }

            src.Linebreak();
        }

        if (input.Formatter is { } formatter)
        {
            string visibility = formatter.Access == "public" ? "public " : "";
            src.Line.Write($"{visibility}static partial class {input.FormatterType}");
            using (src.Braces)
            {
                int maxNameBytes = 0;
                foreach (var derived in derivedStructs)
                    maxNameBytes = Math.Max(maxNameBytes, Encoding.UTF8.GetByteCount(derived.Name));

                // FixedString storage includes a two-byte length and a trailing zero.
                int size = (maxNameBytes + sizeof(ushort) + 1) switch
                {
                    <= 32 => 32,
                    <= 64 => 64,
                    <= 128 => 128,
                    <= 512 => 512,
                    _ => 4096,
                };
                string fixedString = $"global::Unity.Collections.FixedString{size}{(input.HasFixedStringBytes ? "Bytes" : "")}";
                src.Doc?.Write("/// <summary>Returns the tag name, or its numeric value for an unnamed tag. Usable in Burst.</summary>");
                src.Line.Write($"{formatter.Access} static {fixedString} {formatter.Signature}");
                using (src.Braces)
                {
                    src.Line.Write("switch ((byte)id)");
                    using (src.Braces)
                    {
                        src.Line.Write("case 0: return \"Unset\";");
                        foreach (var derived in derivedStructs)
                            src.Line.Write($"case {derived.AssignedId}: return \"{derived.Name}\";");
                    }

                    src.Line.Write($"{fixedString} number = default;");
                    src.Line.Write("number.Append((int)id);");
                    src.Line.Write("return number;");
                }
            }

            src.Linebreak();
        }

        // 3. extensions class
        const string allowBurstPlayerAbort = $"[{m}IgnoreWarning(1370)]";
        string formatTypeId = $"global::{input.FormatterType}.ToFixedString";
        string @public = input.IsPublic ? "public " : "";
        src.Doc?.Write($"/// <summary>");
        src.Doc?.Write($"/// Generated extension helpers for <see cref=\"{input.BaseTypeFQN}\"/> union dispatch and casts.");
        src.Doc?.Write($"/// </summary>");
        src.Line.Write($"{@public}static partial class {extensionsName}");
        using (src.Braces)
        {
            // polymorphic methods/properties
            foreach (var member in interfaceMembers)
            {
                static string GetParameterName(string parameterDeclaration)
                    => parameterDeclaration.LastIndexOf(' ') switch
                    {
                        0     => parameterDeclaration,
                        var i => parameterDeclaration[(i + 1)..]
                    };

                var parametersEnumerable
                    = member
                        .Parameters
                        .AsArray()
                        .Zip(member.ParameterRefKinds.AsArray().Cast<RefKind>(), (call, refKind) => (call, refKind))
                        .Select(x => x.refKind.AsRefString() + x.call);

                string parameters = !member.IsProperty
                    ? parametersEnumerable.Join(", ")
                    : "";

                var callParametersEnumerable
                    = member
                        .Parameters
                        .AsArray()
                        .Zip(member.ParameterRefKinds.AsArray().Cast<RefKind>(), (call, refKind) => (call, refKind))
                        .Select(x => x.refKind.AsRefString() + GetParameterName(x.call));

                string callParameters = !member.IsProperty
                    ? callParametersEnumerable.Join(", ")
                    : "";

                string callParametersWithInvoke = !member.IsProperty
                    ? $"({callParameters})"
                    : "";

                string methodParameters = member is { IsProperty: false, Parameters.Length: > 0 }
                    ? $", {parameters}"
                    : "";

                bool emitGenericInvokeHelper = false;
                string genericInvokeName = $"{member.Name}_GenericInvoke";

                bool shouldEmitGetter = !member.IsProperty || member.CanGet;
                if (shouldEmitGetter)
                {
                    src.Doc?.Write($"/// <summary>");
                    src.Doc?.Write($"/// Dispatches to <c>{member.Name}</c> for the current union type.");
                    src.Doc?.Write($"/// </summary>");
                    src.Line.Write(allowBurstPlayerAbort);
                    src.Line.Write($"public static unsafe {member.ReturnTypeFQN} {member.Name}(this ref {input.BaseTypeFQN} self{methodParameters})");
                    using (src.Braces)
                    {
                        src.Line.Write($"switch (self.{input.TypeIDFieldName})");
                        using (src.Braces)
                        {
                            foreach (var derived in derivedStructs)
                            {
                                string receiver = $"{m}UnsafeUtility.As<{input.BaseTypeFQN}, {derived.FQN}>(ref self)";
                                string call;
                                if (CanUseDirectGetterFastPath(in derived, in member))
                                    call = $"{receiver}.{member.Name}{callParametersWithInvoke}";
                                else
                                {
                                    string arguments = callParameters.Length > 0 ? $", {callParameters}" : "";
                                    call = $"global::{extensionsName}.{genericInvokeName}(ref {receiver}{arguments})";
                                    emitGenericInvokeHelper = true;
                                }

                                src.Line.Write($"case {input.TypeIDEnumFQN}.{derived.Name}:");
                                using (src.Indent)
                                    src.Line.Write(member.ReturnTypeFQN is "void" ? $"{call}; return;" : $"return {call};");
                            }

                            WriteUnknownTypeCase();
                        }
                    }

                    src.Linebreak();

                    if (emitGenericInvokeHelper)
                    {
                        src.Line.Write($"static {member.ReturnTypeFQN} {genericInvokeName}<T>(this ref T self{methodParameters}) where T : struct, {input.InterfaceFQN}");
                        using (src.Indent)
                            src.Line.Write($"=> self.{member.Name}{callParametersWithInvoke};");

                        src.Linebreak();
                    }
                }

                if (member is not { IsProperty: true, CanSet: true })
                    continue;

                string setterGenericInvokeName = $"{member.Name}_Set_GenericInvoke";
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Dispatches assignment to <c>{member.Name}</c> for the actual union type.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write(allowBurstPlayerAbort);
                src.Line.Write($"public static unsafe void {member.Name}(this ref {input.BaseTypeFQN} self, {member.ReturnTypeFQN} value)");
                using (src.Braces)
                {
                    src.Line.Write($"switch (self.{input.TypeIDFieldName})");
                    using (src.Braces)
                    {
                        foreach (var derived in derivedStructs)
                        {
                            src.Line.Write($"case {input.TypeIDEnumFQN}.{derived.Name}:");
                            using (src.Indent)
                            {
                                if (CanUseDirectSetterFastPath(in derived, in member))
                                    src.Line.Write($"{m}UnsafeUtility.As<{input.BaseTypeFQN}, {derived.FQN}>(ref self).{member.Name} = value; return;");
                                else
                                    src.Line.Write($"global::{extensionsName}.{setterGenericInvokeName}(ref {m}UnsafeUtility.As<{input.BaseTypeFQN}, {derived.FQN}>(ref self), value); return;");
                            }
                        }

                        WriteUnknownTypeCase();
                    }
                }

                src.Linebreak();
                src.Line.Write($"static void {setterGenericInvokeName}<T>(this ref T self, {member.ReturnTypeFQN} value) where T : struct, {input.InterfaceFQN}");
                using (src.Indent)
                    src.Line.Write($"=> self.{member.Name} = value;");

                src.Linebreak();
            }

            // AsDerivedStruct methods
            if (emitWrapper)
            {
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Reinterprets the union header as its generated wrapper type.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write($"public static unsafe ref {input.BaseTypeFQN}.Wrapper Wrap(this ref {input.BaseTypeFQN} self)");
                using (src.Indent)
                    src.Line.Write($"=> ref {m}UnsafeUtility.As<{input.BaseTypeFQN}, {input.BaseTypeFQN}.Wrapper>(ref self);");

                src.Linebreak();

                foreach (var derived in derivedStructs)
                {
                    if (!derived.HasDirectHeader)
                        continue;

                    src.Doc?.Write($"/// <summary>");
                    src.Doc?.Write($"/// Returns the union struct as the full-size generated wrapper.");
                    src.Doc?.Write($"/// The wrapper struct has size that is max of all possible union types, making it safe for storage.");
                    src.Doc?.Write($"/// </summary>");
                    src.Line.Write($"public static unsafe ref {input.BaseTypeFQN}.Wrapper Wrap(this ref {derived.FQN} self)");
                    using (src.Indent)
                        src.Line.Write($"=> ref {m}UnsafeUtility.As<{derived.FQN}, {input.BaseTypeFQN}.Wrapper>(ref self);");

                    src.Linebreak();
                }
            }

            if (input.HasParentHeader)
            {
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Reinterprets <see cref=\"{input.BaseTypeFQN}\"/> as <see cref=\"{input.ParentTypeFQN}\"/>.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write($"public static unsafe ref {input.ParentTypeFQN} As{input.ParentTypeName}(this ref {input.BaseTypeFQN} self)");
                using (src.Indent)
                    src.Line.Write($"=> ref {m}UnsafeUtility.As<{input.BaseTypeFQN}, {input.ParentTypeFQN}>(ref self);");

                src.Linebreak();

                if (emitWrapper && !input.ParentIsGenericType)
                {
                    src.Doc?.Write($"/// <summary>");
                    src.Doc?.Write($"/// Reinterprets <see cref=\"{input.BaseTypeFQN}.Wrapper\"/> as <see cref=\"{input.ParentTypeFQN}.Wrapper\"/>.");
                    src.Doc?.Write($"/// </summary>");
                    src.Line.Write($"public static unsafe ref {input.ParentTypeFQN}.Wrapper As{input.ParentTypeName}(this ref {input.BaseTypeFQN}.Wrapper self)");
                    using (src.Indent)
                        src.Line.Write($"=> ref {m}UnsafeUtility.As<{input.BaseTypeFQN}.Wrapper, {input.ParentTypeFQN}.Wrapper>(ref self);");

                    src.Linebreak();
                }
            }

            // AsDerivedStruct methods
            foreach (var derived in derivedStructs)
            {
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Reinterprets the union header as <see cref=\"{derived.FQN}\"/>.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write($"public static unsafe ref {derived.FQN} As{derived.Name}(this ref {input.BaseTypeFQN} self)");
                WriteCheckedCast(input.BaseTypeFQN, derived.FQN,
                    $"self.{input.TypeIDFieldName} is not {input.TypeIDEnumFQN}.{derived.Name}",
                    $"Invalid struct type ID: expected {derived.Name}, got ");

                src.Linebreak();

                if (!emitWrapper)
                    continue;

                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Reinterprets the wrapper as <see cref=\"{derived.FQN}\"/>.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write($"public static unsafe ref {derived.FQN} As{derived.Name}(this ref {input.BaseTypeFQN}.Wrapper self)");
                using (src.Indent)
                    src.Line.Write($"=> ref As{derived.Name}(ref self.Header);");

                src.Linebreak();
            }
        }

        // parent header support
        if (input.HasParentHeader && derivedStructs.Length > 0)
        {
            string parentPublic = input.IsPublic ? "public " : "";

            src.Linebreak();
            src.Doc?.Write($"/// <summary>");
            src.Doc?.Write($"/// Generated helpers for casting <see cref=\"{input.ParentTypeFQN}\"/> values to <see cref=\"{input.BaseTypeFQN}\"/>.");
            src.Doc?.Write($"/// </summary>");
            src.Line.Write($"{parentPublic}static partial class {input.ParentTypeName}Extensions");
            using (src.Braces)
            {
                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Returns <c>true</c> when the parent header currently stores a <see cref=\"{input.BaseTypeFQN}\"/> compatible type.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write($"public static bool Is{input.BaseTypeName}(this in {input.ParentTypeFQN} self)");
                using (src.Indent)
                {
                    src.Line.Write("=> self.TypeID switch");
                    using (src.Braces)
                    {
                        foreach (var derived in derivedStructs)
                            src.Line.Write($"{input.TypeIDEnumFQN}.{derived.Name} => true,");

                        src.Line.Write("_ => false,");
                    }
                }

                src.Write(';').Linebreak();
                src.Linebreak();

                src.Doc?.Write($"/// <summary>");
                src.Doc?.Write($"/// Reinterprets a compatible <see cref=\"{input.ParentTypeFQN}\"/> value as <see cref=\"{input.BaseTypeFQN}\"/>.");
                src.Doc?.Write($"/// </summary>");
                src.Line.Write($"public static unsafe ref {input.BaseTypeFQN} As{input.BaseTypeName}(this ref {input.ParentTypeFQN} self)");
                WriteCheckedCast(input.ParentTypeFQN, input.BaseTypeFQN, $"!Is{input.BaseTypeName}(in self)",
                    $"Cannot cast {input.ParentTypeName} to {input.BaseTypeName} - type ID is not compatible: ");
            }

            src.Linebreak();
        }

        void WriteUnknownTypeCase()
        {
            src.Line.Write("default:");
            using (src.Indent)
                src.Line.Write($"throw new global::System.InvalidOperationException($\"Unknown {input.BaseTypeName} type ID: {{({formatTypeId}(self.{input.TypeIDFieldName}))}}\");");
        }

        void WriteCheckedCast(string from, string to, string mismatch, string message)
        {
            using (src.Braces)
            {
                src.Write("\n#if DEBUG");
                src.Line.Write($"if ({mismatch})");
                using (src.Indent)
                    src.Line.Write($"Throw(self.{input.TypeIDFieldName});");
                src.Linebreak();

                src.Line.Write(allowBurstPlayerAbort);
                src.Line.Write(Alias.NoInline);
                src.Line.Write($"static void Throw({input.TypeIDEnumFQN} actual)");
                using (src.Indent)
                    src.Line.Write($"=> throw new global::System.InvalidOperationException($\"{message}{{({formatTypeId}(actual))}}\");");
                src.Write("\n#endif");
                src.Line.Write($"return ref {m}UnsafeUtility.As<{from}, {to}>(ref self);");
            }
        }
    }
}
