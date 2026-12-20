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
            #if FEATURE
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
            #if FEATURE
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
            #if FEATURE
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

        Check(
            "UnionStructSourceGenerator",
            """
            [Medicine.UnionHeader]
            public partial struct Header
            {
                public interface IDerived
                {
            #if FEATURE
                    long Value();
            #else
                    int Value();
            #endif
                }

                public TypeIDs TypeID;
            }

            [Medicine.Union]
            public partial struct Derived : Header.IDerived
            {
                public Header Header;

            #if FEATURE
                public long Value() => 0;
            #else
                public int Value() => 0;
            #endif
            }
            """
        );

        Check(
            "InjectSourceGenerator",
            """
            public sealed partial class Injected : UnityEngine.MonoBehaviour
            {
                [Medicine.Inject]
                void Awake()
                {
            #if FEATURE
                    Width = 1L;
            #else
                    Width = 1;
            #endif
                }
            }
            """
        );
    }

    static void Check(string generator, string source)
    {
        var compilation = RoslynHarness.CreateCompilation(Stubs.Core, source);
        var options = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
        var featureOptions = options.WithPreprocessorSymbols(options.PreprocessorSymbolNames.Append("FEATURE"));
        var featureCompilation = compilation
            .RemoveAllSyntaxTrees()
            .AddSyntaxTrees(compilation.SyntaxTrees.Select(x => CSharpSyntaxTree.ParseText(x.GetText(), featureOptions, x.FilePath)));

        var driver = CreateDriver(options).RunGenerators(compilation);
        var original = RoslynHarness.Describe(driver);
        var reused = RoslynHarness.Describe(driver.WithUpdatedParseOptions(featureOptions).RunGenerators(featureCompilation));
        var fresh = RoslynHarness.Describe(CreateDriver(featureOptions).RunGenerators(featureCompilation));
        if (original == fresh || reused != fresh)
            throw new InvalidOperationException($"{generator} returned stale output after defining FEATURE:{Environment.NewLine}{reused}");

        GeneratorDriver CreateDriver(CSharpParseOptions parseOptions)
            => CSharpGeneratorDriver.Create(generators: [SourceGeneratorFactory.Create(generator).AsSourceGenerator()], parseOptions: parseOptions);
    }
}
