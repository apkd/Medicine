using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

static class UnionFormatterTest
{
    public static readonly DiagnosticTest GenericHeaderCase =
        new("Union formatter infers constrained type parameters from nested headers", RunGenericHeader);

    public static readonly DiagnosticTest PublicPartialHeaderCase =
        new("Union formatter on a public partial header is usable from another assembly", RunPublicPartialHeader);

    public static readonly DiagnosticTest RenamedVariantCase =
        new("Union formatter updates its name and capacity when another file renames a variant", RunRenamedVariant);

    public static readonly DiagnosticTest TagMappingCase =
        new("Union formatter follows external tag constants and nested header membership", RunTagMapping);

    static void RunGenericHeader()
        => CheckConsumer(RoslynHarness.CreateCompilation(Stubs.Core, """
            using System;
            using System.Collections.Generic;
            using Medicine;

            internal partial class Outer<T, TElement> where T : unmanaged where TElement : IEquatable<TElement>
            {
                [UnionHeader]
                public partial struct Header<T> where T : List<TElement>, new()
                {
                    public TypeIDs TypeID;
                    public interface Interface { }
                }

                [UnionHeader]
                partial struct PrivateHeader
                {
                    public TypeIDs TypeID;
                    public interface Interface { }
                }
            }

            public static class Consumer
            {
                public static string Format() => Outer<int, string>.Header<List<string>>.TypeIDs.Unset.ToFixedString().ToString();
            }
            """), "Unset");

    static void RunPublicPartialHeader()
    {
        var parts = RoslynHarness.CreateCompilation(Stubs.Core,
            """
            [Medicine.UnionHeader] partial struct Header { public TypeIDs TypeID; public interface Interface { } }
            [Medicine.Union(1)] internal partial struct Leaf : Header.Interface { public Header Header; }
            internal partial class Container
            {
                [Medicine.UnionHeader] partial struct Nested { public TypeIDs TypeID; public interface Interface { int Read(); } }
            }
            """,
            "public partial struct Header { } internal partial class Container { public partial struct Nested { } }");
        CreateDriver(parts).RunGeneratorsAndUpdateCompilation(parts, out var library, out _);
        var consumer = RoslynHarness.CreateCompilation("class Consumer { string Format() => Header.TypeIDs.Unset.ToFixedString().ToString(); }")
            .AddReferences(library.ToMetadataReference());
        var errors = library.GetDiagnostics().Concat(consumer.GetDiagnostics()).Where(x => x.Severity == DiagnosticSeverity.Error).ToArray();
        if (errors.Length != 0)
            throw new InvalidOperationException(RoslynHarness.FormatDiagnostics(errors));
    }

    static void RunRenamedVariant()
    {
        const string variant = """
            [Medicine.Union(1)]
            public partial struct Small : Header.Interface { public Header Header; }

            public static class Consumer
            {
                public static string Format()
                {
                    Unity.Collections.FixedString32Bytes text = Header.TypeIDs.Small.ToFixedString();
                    return text.ToString();
                }
            }
            """;
        var compilation = RoslynHarness.CreateCompilation(Stubs.Core, """
            [Medicine.UnionHeader]
            public partial struct Header
            {
                public TypeIDs TypeID;
                public interface Interface { }
            }
            """, variant);
        var driver = CheckConsumer(compilation, "Small");
        const string renamed = "VariantWhoseNameNeedsMoreThanThirtyTwoBytes";
        CheckConsumer(ReplaceFile(compilation, compilation.SyntaxTrees.Last(),
            variant.Replace("Small", renamed).Replace("32Bytes", "64Bytes")), renamed, driver);
    }

    static void RunTagMapping()
    {
        const string ids = "public static class Tags { public const byte Id = 12; }";
        const string nested = """
            [Medicine.UnionHeader] public partial struct Nested
            {
                public Left Parent;
                public interface Interface : Left.Interface { }
            }
            """;
        var compilation = RoslynHarness.CreateCompilation(Stubs.Core, """
            [Medicine.UnionHeader] public partial struct Left { public TypeIDs TypeID; public interface Interface { } }
            [Medicine.UnionHeader] public partial struct Right { public TypeIDs TypeID; public interface Interface { } }
            [Medicine.Union(Tags.Id)] public partial struct Leaf : Nested.Interface { public Nested Header; }
            public static class Consumer
            {
                public static string Format()
                    => $"{((Left.TypeIDs)Tags.Id).ToFixedString()},{((Right.TypeIDs)Tags.Id).ToFixedString()}";
            }
            """, ids, nested);
        var files = compilation.SyntaxTrees.ToArray();
        var driver = CheckConsumer(compilation, "Leaf,12");
        compilation = ReplaceFile(compilation, files[^2], ids.Replace("12", "29"));
        driver = CheckConsumer(compilation, "Leaf,29", driver);
        compilation = ReplaceFile(compilation, files[^1], nested.Replace("Left", "Right"));
        CheckConsumer(compilation, "29,Leaf", driver);
    }

    static CSharpCompilation ReplaceFile(CSharpCompilation compilation, SyntaxTree file, string source)
        => compilation.ReplaceSyntaxTree(file, CSharpSyntaxTree.ParseText(source, (CSharpParseOptions)file.Options, file.FilePath));

    static GeneratorDriver CheckConsumer(CSharpCompilation compilation, string expected, GeneratorDriver? driver = null)
    {
        driver ??= CreateDriver(compilation);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _);
        using var assembly = new MemoryStream();
        var result = generated.Emit(assembly);
        if (!result.Success)
            throw new InvalidOperationException(RoslynHarness.FormatDiagnostics(result.Diagnostics.ToArray()));

        var format = System.Reflection.Assembly.Load(assembly.ToArray()).GetType("Consumer")!
            .GetMethod("Format")!.CreateDelegate<Func<string>>();
        string actual = format();
        if (actual != expected)
            throw new InvalidOperationException($"Expected union tag '{expected}', got '{actual}'.");
        return driver;
    }

    static GeneratorDriver CreateDriver(CSharpCompilation compilation)
        => CSharpGeneratorDriver.Create([new UnionStructSourceGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.First().Options);
}
