using System.Buffers;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

/// <summary>
/// Syntax queries that search the source text for a name instead of walking every syntax node.
/// </summary>
/// <remarks>
/// Roslyn 4.3, the compiler of Unity 6000.3 and older, walks every node of every syntax tree for each
/// <c>ForAttributeWithMetadataName</c> call: about 0.25 s per call on a 1,700-file assembly, on every compile.
/// Searching the text of the same trees takes milliseconds, and <see cref="SyntaxNode.FindToken"/> descends straight
/// to each match.
/// </remarks>
public static class SyntaxScan
{
    extension(IncrementalGeneratorInitializationContext context)
    {
        /// <summary>
        /// Finds what <see cref="SyntaxValueProvider.ForAttributeWithMetadataName{T}"/> finds in Roslyn 4.3:
        /// the same targets, symbols and attributes, in the same order.
        /// Unlike Roslyn, it doesn't find attributes applied through using aliases or names spelled with unicode escapes.
        /// </summary>
        /// <remarks>
        /// Each syntax tree is searched in its own pipeline step. An IDE reuses the result for every tree that an edit
        /// doesn't replace, so it searches only the edited file. Like Roslyn, it binds every target again for each compilation.
        /// </remarks>
        public IncrementalValuesProvider<AttributeSyntaxContext> ForAttribute(
            string fullyQualifiedMetadataName,
            Func<SyntaxNode, CancellationToken, bool> predicate
        )
        {
            var metadataName = fullyQualifiedMetadataName;
            var name = metadataName.Substring(metadataName.LastIndexOfAny(['.', '+']) + 1);
            if (name.IndexOf('`') is >= 0 and var arity)
                name = name.Substring(0, arity);

            var shortName = name.Length > "Attribute".Length && name.EndsWith("Attribute", StringComparison.Ordinal)
                ? name.Substring(0, name.Length - "Attribute".Length)
                : name;

            return context.CompilationProvider
                .SelectMany(static (compilation, _) => compilation.SyntaxTrees)
                .Select((tree, ct) => FindAttributeTargets(tree, name, shortName, predicate, ct))
                .WithTrackingName($"{name}.Find")
                .Where(static targets => !targets.IsEmpty)
                .Combine(context.CompilationProvider)
                .SelectMany((x, ct) => BindAttributeTargets(x.Right, x.Left, metadataName, ct))
                .WithTrackingName($"{name}.Bind");
        }
    }

    /// <summary>Whether <paramref name="span"/> of <paramref name="text"/> contains <paramref name="value"/>.</summary>
    public static bool Mentions(this SourceText text, string value, TextSpan span)
        => text.IndexOf(value, span.Start, span.End) >= 0;

    /// <summary>
    /// The position of the first occurrence of <paramref name="value"/> between <paramref name="start"/> and <paramref name="end"/>,
    /// or -1. Copies the text in pooled chunks to avoid allocating it as a string.
    /// </summary>
    static int IndexOf(this SourceText text, string value, int start, int end)
    {
        var chunk = ArrayPool<char>.Shared.Rent(8192);
        try
        {
            // consecutive chunks overlap by one character less than the value, so an occurrence across their boundary is found
            for (; start <= end - value.Length; start += chunk.Length - value.Length + 1)
            {
                int count = Math.Min(chunk.Length, end - start);
                text.CopyTo(start, chunk, 0, count);
                if (chunk.AsSpan(0, count).IndexOf(value.AsSpan()) is >= 0 and var index)
                    return start + index;
            }

            return -1;
        }
        finally
        {
            ArrayPool<char>.Shared.Return(chunk);
        }
    }

    /// <summary>
    /// The nodes in the tree that carry an attribute named <paramref name="name"/> or <paramref name="shortName"/> and pass the predicate,
    /// each once, in the order of their position.
    /// </summary>
    static ImmutableArray<SyntaxNode> FindAttributeTargets(
        SyntaxTree tree,
        string name,
        string shortName,
        Func<SyntaxNode, CancellationToken, bool> predicate,
        CancellationToken ct
    )
    {
        var text = tree.GetText(ct);
        var root = default(SyntaxNode);
        var targets = default(ImmutableArray<SyntaxNode>.Builder);
        for (int position = -1; (position = text.IndexOf(shortName, position + 1, text.Length)) >= 0;)
        {
            var token = (root ??= tree.GetRoot(ct)).FindToken(position);
            if (token.ValueText != name && token.ValueText != shortName)
                continue;

            if (token.Parent is not SimpleNameSyntax simpleName)
                continue;

            NameSyntax attributeName = simpleName.Parent switch
            {
                QualifiedNameSyntax qualified when qualified.Right == simpleName => qualified,
                AliasQualifiedNameSyntax aliasQualified when aliasQualified.Name == simpleName => aliasQualified,
                _ => simpleName,
            };

            if (attributeName.Parent is not AttributeSyntax { Parent: AttributeListSyntax { Parent: { } owner } } attribute || attribute.Name != attributeName)
                continue;

            if (owner is BaseFieldDeclarationSyntax field)
                foreach (var variable in field.Declaration.Variables)
                    Add(variable);
            else
                Add(owner);
        }

        if (targets is null)
            return ImmutableArray<SyntaxNode>.Empty;

        // Roslyn sorts the targets of each tree too; text order differs when the variables of a field enclose another target
        targets.Sort(static (x, y) => x.FullSpan.Start.CompareTo(y.FullSpan.Start));
        return targets.ToImmutable();

        void Add(SyntaxNode target)
        {
            if (targets?.Contains(target) is not true && predicate(target, ct))
                (targets ??= ImmutableArray.CreateBuilder<SyntaxNode>()).Add(target);
        }
    }

    /// <summary>Binds the targets, all from one tree, and keeps those with attributes of the requested type applied in that tree.</summary>
    static ImmutableArray<AttributeSyntaxContext> BindAttributeTargets(
        Compilation compilation,
        ImmutableArray<SyntaxNode> targets,
        string metadataName,
        CancellationToken ct
    )
    {
        var tree = targets[0].SyntaxTree;
        var model = compilation.GetSemanticModel(tree);
        var contexts = ImmutableArray.CreateBuilder<AttributeSyntaxContext>(targets.Length);
        var attributes = ImmutableArray.CreateBuilder<AttributeData>();
        foreach (var target in targets)
        {
            var symbol = target switch
            {
                CompilationUnitSyntax       => compilation.Assembly,
                LambdaExpressionSyntax      => model.GetSymbolInfo(target, ct).Symbol,
                _                           => model.GetDeclaredSymbol(target, ct),
            };

            if (symbol is null)
                continue;

            AddMatches(symbol.GetAttributes());
            if (symbol is IMethodSymbol method)
                AddMatches(method.GetReturnTypeAttributes());

            if (symbol is IAssemblySymbol assembly)
                foreach (var module in assembly.Modules)
                    AddMatches(module.GetAttributes());

            if (attributes.Count > 0)
                contexts.Add(new(target, symbol, model, attributes.ToImmutable()));

            attributes.Clear();
        }

        return contexts.ToImmutable();

        void AddMatches(ImmutableArray<AttributeData> candidates)
        {
            foreach (var attribute in candidates)
                if (attribute.ApplicationSyntaxReference?.SyntaxTree == tree && attribute.AttributeClass is { } type && HasMetadataName(type, metadataName, metadataName.Length))
                    attributes.Add(attribute);
        }
    }

    /// <summary>
    /// Whether the first <paramref name="end"/> characters of <paramref name="metadataName"/> are the metadata name of
    /// <paramref name="symbol"/>, with <c>+</c> before nested types and unescaped keywords, as Roslyn compares it.
    /// </summary>
    static bool HasMetadataName(INamespaceOrTypeSymbol symbol, string metadataName, int end)
    {
        var name = symbol.MetadataName;
        if (!metadataName.AsSpan(0, end).EndsWith(name.AsSpan()))
            return false;

        int separator = end - name.Length - 1;
        return symbol switch
        {
            { ContainingType: { } type }                                 => separator >= 0 && metadataName[separator] is '+' && HasMetadataName(type, metadataName, separator),
            { ContainingNamespace: { IsGlobalNamespace: false } parent } => separator >= 0 && metadataName[separator] is '.' && HasMetadataName(parent, metadataName, separator),
            _                                                            => separator is -1,
        };
    }
}

/// <summary>The members of <see cref="GeneratorAttributeSyntaxContext"/>, whose constructor is internal.</summary>
/// <param name="TargetNode">The node that the attribute is applied to.</param>
/// <param name="TargetSymbol">The symbol declared by <paramref name="TargetNode"/>.</param>
/// <param name="SemanticModel">The semantic model of the tree that contains <paramref name="TargetNode"/>.</param>
/// <param name="Attributes">The attributes of the requested type applied to <paramref name="TargetSymbol"/> in that tree.</param>
public readonly record struct AttributeSyntaxContext(
    SyntaxNode TargetNode,
    ISymbol TargetSymbol,
    SemanticModel SemanticModel,
    ImmutableArray<AttributeData> Attributes
);
