using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

static class UnmanagedInvokeIncrementalTest
{
    public static readonly DiagnosticTest Case =
        new("A reused UnmanagedInvoke driver matches a fresh one after edits to the method or its containing types", Run);

    static void Run()
    {
        const string access = "partial class Access { [Medicine.UnmanagedInvoke] public int Add(int x) => x + 1; }";
        Check([access, "[Medicine.UnmanagedAccess] partial class Access { }"], [access, "partial class Access { }"]);

        const string accessInterface = "partial interface IAccess { [Medicine.UnmanagedInvoke] int Add(int x); }";
        Check(
            [accessInterface, "public partial interface IAccess { }", "public partial interface IAccess { }"],
            [accessInterface, "internal partial interface IAccess { }", "internal partial interface IAccess { }"]
        );

        const string nestedInterface = "partial class Outer { public partial interface IAccess { [Medicine.UnmanagedInvoke] int Add(int x); } }";
        Check([nestedInterface, "public partial class Outer { }"], [nestedInterface, "internal partial class Outer { }"]);

        Check(
            ["public static partial class Access { [Medicine.UnmanagedInvoke] public static int Add(int aa, int bb) => aa + bb; }"],
            ["public static partial class Access { [Medicine.UnmanagedInvoke] public static int Add(int bb, int aa) => aa + bb; }"]
        );
    }

    static void Check(string[] sources, string[] editedSources)
    {
        var compilation = RoslynHarness.CreateCompilation([Stubs.Core, .. sources]);
        var trees = compilation.SyntaxTrees.ToArray();
        var parseOptions = (CSharpParseOptions)trees[0].Options;
        var edited = compilation;
        for (int i = 0; i < sources.Length; i++)
            if (editedSources[i] != sources[i])
                edited = edited.ReplaceSyntaxTree(trees[i + 1], CSharpSyntaxTree.ParseText(editedSources[i], parseOptions, trees[i + 1].FilePath));

        var driver = CreateDriver().RunGenerators(compilation);
        var original = RoslynHarness.Describe(driver);
        var reused = RoslynHarness.Describe(driver.RunGenerators(edited));
        var fresh = RoslynHarness.Describe(CreateDriver().RunGenerators(edited));
        if (original == fresh || reused != fresh)
            throw new InvalidOperationException($"Reused driver returned stale output after the edit to {string.Join(", ", editedSources.Except(sources))}:{Environment.NewLine}{reused}");

        GeneratorDriver CreateDriver()
            => CSharpGeneratorDriver.Create(generators: [new UnmanagedInvokeSourceGenerator().AsSourceGenerator()], parseOptions: parseOptions);
    }
}
