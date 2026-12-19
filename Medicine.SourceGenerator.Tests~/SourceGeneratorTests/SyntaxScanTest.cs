using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

static class SyntaxScanTest
{
    public static readonly DiagnosticTest Case =
        new("ForAttribute finds the attribute targets that Roslyn's ForAttributeWithMetadataName finds", Run);

    static void Run()
    {
        var compilation = RoslynHarness.CreateCompilation(
            """
            [assembly: Test.@class.Mark]
            [module: Test.@class.Mark]

            namespace Test.@class
            {
                using System;

                [AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
                sealed class MarkAttribute : Attribute { }

                sealed class MarkerAttribute : Attribute { }

                // [Mark] in a comment
                [Mark, Test.@class.Mark, global::Test.@class.MarkAttribute]
                partial class Marked<[Mark] T>
                {
                    [Mark] int first, second;
                    [Mark] int third = ((Func<int>)([Mark] () => 1))(), fourth;
                    [Mark] event Action Changed;
                    [Mark] int Property { [Mark] get; set; }

                    [return: Mark]
                    int Method([Mark] int parameter)
                    {
                        [Mark] static int Local(int x) => x;
                        Func<int, int> lambda = [Mark] (x) => x;
                        var text = "[Mark]";
                        return typeof(MarkAttribute) is null ? Local(first + second) : lambda(parameter);
                    }

                    [@Mark] struct Escaped { }
            #if false
                    [Mark] class Disabled { }
            #endif
                    [Marker] class Other { }
                }
            }

            namespace Elsewhere
            {
                sealed class MarkAttribute : System.Attribute { }

                [Mark] class SameName { }
            }
            """,
            """
            namespace Test.@class
            {
                [Mark] partial class Marked<T> { }
            }
            """
        );

        var probe = new Probe();
        CSharpGeneratorDriver.Create(probe).RunGenerators(compilation);
        if (probe.Found.Length is 0 || !probe.Found.SequenceEqual(probe.Expected))
            throw new InvalidOperationException(
                $"ForAttribute found:{Environment.NewLine}{string.Join(Environment.NewLine, probe.Found)}{Environment.NewLine}" +
                $"ForAttributeWithMetadataName found:{Environment.NewLine}{string.Join(Environment.NewLine, probe.Expected)}"
            );
    }

    sealed class Probe : IIncrementalGenerator
    {
        public string[] Found = [];
        public string[] Expected = [];

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.RegisterSourceOutput(
                context.ForAttribute("Test.class.MarkAttribute", static (_, _) => true).Select(static (x, _) => Describe(x)).Collect(),
                (_, x) => Found = [.. x]
            );

            context.RegisterSourceOutput(
                context.SyntaxProvider
                    .ForAttributeWithMetadataName(
                        "Test.class.MarkAttribute",
                        static (_, _) => true,
                        static (x, _) => Describe(new(x.TargetNode, x.TargetSymbol, x.SemanticModel, x.Attributes))
                    )
                    .Collect(),
                (_, x) => Expected = [.. x]
            );
        }

        static string Describe(AttributeSyntaxContext context)
            => $"{context.TargetNode.SyntaxTree.FilePath} {context.TargetNode.Kind()} {context.TargetSymbol.ToDisplayString()}: " +
               string.Join(", ", context.Attributes.Select(x => x.ApplicationSyntaxReference!.Span));
    }
}
