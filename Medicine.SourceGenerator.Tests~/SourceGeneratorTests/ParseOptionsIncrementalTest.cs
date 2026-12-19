using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

static class ParseOptionsIncrementalTest
{
    public static readonly DiagnosticTest Case =
        new("A reused driver matches a fresh one after the preprocessor symbols change", Run);

    static void Run()
    {
        Check(
            "TrackSourceGenerator",
            """
            [Medicine.Track(
            #if UNITY_EDITOR
                manual: true
            #endif
            )]
            public sealed partial class Tracked : UnityEngine.MonoBehaviour { }
            """
        );

        Check(
            "UnmanagedInvokeSourceGenerator",
            """
            public struct Data
            {
            #if UNITY_EDITOR
                public string value;
            #else
                public int value;
            #endif
            }

            public static partial class Access
            {
                [Medicine.UnmanagedInvoke]
                public static void Run(Data data) { }
            }
            """
        );

        Check(
            "WrapValueEnumerableSourceGenerator",
            """
            #if UNITY_EDITOR
            using Number = System.Int64;
            #else
            using Number = System.Int32;
            #endif

            readonly struct Enumerator<T>
            {
                public bool MoveNext() => false;
                public T Current => default!;
            }

            readonly struct Enumerable<TState, TElement>
            {
                public Enumerator<TState> GetEnumerator() => default;
            }

            static partial class Wrap
            {
                [Medicine.WrapValueEnumerable]
                public static Query Wrapped() => default(Enumerable<Number, Number>);
            }
            """
        );
    }

    static void Check(string generator, string source)
    {
        var compilation = RoslynHarness.CreateCompilation(Stubs.Core, source);
        var options = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        var editorOptions = options.WithPreprocessorSymbols(options.PreprocessorSymbolNames.Append("UNITY_EDITOR"));
        var editor = compilation
            .RemoveAllSyntaxTrees()
            .AddSyntaxTrees(compilation.SyntaxTrees.Select(x => CSharpSyntaxTree.ParseText(x.GetText(), editorOptions, x.FilePath)));

        var driver = CreateDriver(options).RunGenerators(compilation);
        var original = RoslynHarness.Describe(driver);
        var reused = RoslynHarness.Describe(driver.WithUpdatedParseOptions(editorOptions).RunGenerators(editor));
        var fresh = RoslynHarness.Describe(CreateDriver(editorOptions).RunGenerators(editor));
        if (original == fresh || reused != fresh)
            throw new InvalidOperationException($"{generator} returned stale output after defining UNITY_EDITOR:{Environment.NewLine}{reused}");

        GeneratorDriver CreateDriver(CSharpParseOptions parseOptions)
            => CSharpGeneratorDriver.Create(generators: [SourceGeneratorFactory.Create(generator).AsSourceGenerator()], parseOptions: parseOptions);
    }
}
