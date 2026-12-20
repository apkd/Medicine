using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

static class SameFileIncrementalTest
{
    public static readonly DiagnosticTest Case =
        new("A reused driver matches a fresh one after edits elsewhere in the attributed declaration's file", Run);

    static void Run()
    {
        const string union = """
            using Number = System.Int32;

            [Medicine.UnionHeader]
            public partial struct Header
            {
                public interface IDerived { Number Value(); }

                public TypeIDs TypeID;
            }

            [Medicine.Union]
            public partial struct Derived : Header.IDerived
            {
                public Header Header;
                public Number Value() => 0;
            }
            """;
        Check("UnionStructSourceGenerator", union, union.Replace("Int32", "Int64"));

        const string inject = """
            public sealed partial class Injected : UnityEngine.MonoBehaviour
            {
                [Medicine.Inject]
                void Awake() => Width = Missing();
            }
            """;
        Check("InjectSourceGenerator", inject, "class Moved { }\n" + inject);
    }

    static void Check(string generator, string source, string edited)
    {
        var compilation = RoslynHarness.CreateCompilation(Stubs.Core, source);
        var tree = compilation.SyntaxTrees.Last();
        var options = (CSharpParseOptions)tree.Options;
        var editedCompilation = compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(edited, options, tree.FilePath));

        var driver = CreateDriver().RunGenerators(compilation);
        var original = RoslynHarness.Describe(driver);
        var reused = RoslynHarness.Describe(driver.RunGenerators(editedCompilation));
        var fresh = RoslynHarness.Describe(CreateDriver().RunGenerators(editedCompilation));
        if (original == fresh || reused != fresh)
            throw new InvalidOperationException($"{generator} returned stale output after an edit outside the attributed declaration:{Environment.NewLine}{reused}");

        GeneratorDriver CreateDriver()
            => CSharpGeneratorDriver.Create(generators: [SourceGeneratorFactory.Create(generator).AsSourceGenerator()], parseOptions: options);
    }
}
