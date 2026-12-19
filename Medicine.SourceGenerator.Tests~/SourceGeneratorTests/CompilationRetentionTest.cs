using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

static class CompilationRetentionTest
{
    public static readonly DiagnosticTest Case =
        new("A reused generator driver keeps only the current compilation alive", Run);

    static void Run()
    {
        var (driver, compilations) = RunEdits();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        int alive = compilations.Count(x => x.TryGetTarget(out _));
        GC.KeepAlive(driver);
        if (alive is not 1)
            throw new InvalidOperationException($"{alive} of {compilations.Count} compilations are still alive; only the driver's current one should be.");
    }

    /// <summary>Runs every generator, moves the attributed declarations without changing their text, then edits an unrelated file a few times, like an IDE.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)] // the caller's frame must not hold the compilations
    static (GeneratorDriver Driver, List<WeakReference<Compilation>> Compilations) RunEdits()
    {
        var compilation = RoslynHarness.CreateCompilation(Stubs.Core, Source, "class Unrelated { }");
        var probe = new CompilationProbe();
        var generators = typeof(TrackSourceGenerator).Assembly.GetTypes()
            .Where(x => x.IsDefined(typeof(GeneratorAttribute), inherit: false))
            .Select(x => ((IIncrementalGenerator)Activator.CreateInstance(x, nonPublic: true)!).AsSourceGenerator())
            .Prepend(probe.AsSourceGenerator());

        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators, parseOptions: (CSharpParseOptions)compilation.SyntaxTrees.Last().Options);
        driver = driver.RunGenerators(compilation);
        Prepend(compilation.SyntaxTrees.ElementAt(1), "// moved\n");
        for (int i = 0; i < 3; i++)
            Prepend(compilation.SyntaxTrees.Last(), $"// edit {i}\n");

        return (driver, probe.Compilations);

        void Prepend(SyntaxTree tree, string text)
        {
            compilation = compilation.ReplaceSyntaxTree(tree, tree.WithChangedText(tree.GetText().WithChanges(new TextChange(new(0, 0), text))));
            driver = driver.RunGenerators(compilation);
        }
    }

    sealed class CompilationProbe : IIncrementalGenerator
    {
        public readonly List<WeakReference<Compilation>> Compilations = [];

        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterSourceOutput(context.CompilationProvider, (_, x) => Compilations.Add(new(x)));
    }

    const string Source = """
        using Medicine;
        using UnityEngine;

        [Track] interface ITrackedContract { }

        [Track] sealed partial class TrackedContract : MonoBehaviour, ITrackedContract { }

        [Singleton] sealed partial class SingletonContract : MonoBehaviour { }

        [UnmanagedAccess] sealed partial class AccessContract : MonoBehaviour { int value; }

        sealed partial class InjectContract : MonoBehaviour
        {
            [Inject]
            void Awake() => CachedTransform = GetComponent<Transform>();
        }

        [UnionHeader]
        public partial struct RetentionHeader
        {
            public interface IDerived { int Value(); }

            public TypeIDs TypeID;
        }

        [Union]
        public partial struct RetentionUnion : RetentionHeader.IDerived
        {
            public RetentionHeader Header;
            public int Value() => 0;
        }

        [Union]
        public partial struct HeaderlessUnion : System.IDisposable
        {
            public int Value;
            public void Dispose() { }
        }

        public static partial class InvokeContract
        {
            [UnmanagedInvoke]
            public static int Add(int a, int b) => a + b;
        }

        readonly struct RetentionEnumerator<TInner>
        {
            public bool MoveNext() => false;
            public TInner Current => default!;
        }

        readonly struct RetentionEnumerable<TState, TElement>
        {
            public RetentionEnumerator<TState> GetEnumerator() => default;
        }

        static partial class WrapContract
        {
            [WrapValueEnumerable]
            public static Query Wrapped() => default(RetentionEnumerable<int, int>);
        }
        """;
}
