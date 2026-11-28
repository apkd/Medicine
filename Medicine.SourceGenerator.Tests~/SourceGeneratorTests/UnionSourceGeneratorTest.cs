using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

static class UnionSourceGeneratorTest
{
    public static readonly DiagnosticTest Case =
        new("Union generator adds source for [UnionHeader] and [Union]", Run);

    public static readonly DiagnosticTest NoDerivedHeaderCase =
        new("Union generator supports [UnionHeader] without derived [Union] structs", RunNoDerivedHeader);

    public static readonly DiagnosticTest HeaderFieldForwardingCase =
        new("Union generator forwards header fields to [Union] structs", RunHeaderFieldForwarding);

    public static readonly DiagnosticTest HeaderPropertyAccessorForwardingCase =
        new("Union generator forwards only accessible header property accessors", RunHeaderPropertyAccessorForwarding);

    public static readonly DiagnosticTest SignatureAwareDispatchCase =
        new("Union generator only uses direct dispatch for exact method and property signatures", RunSignatureAwareDispatch);

    public static readonly DiagnosticTest ReleaseGuardCase =
        new("Union casts without DEBUG skip the tag check while dispatch still rejects unknown tags", RunReleaseGuards);

    public static readonly DiagnosticTest NonNullableReferenceConstructorInitializerCase =
        new("Union generator suppresses nullable warnings for generated constructor defaults", RunNonNullableReferenceConstructorInitializer);

    public static readonly DiagnosticTest WrapperCase =
        new("Union generator emits Wrapper for non-generic headers", RunWrapper);

    public static readonly DiagnosticTest SerializedWrapperCase =
        new("Union generator emits Unity-serializable Wrapper storage", RunSerializedWrapper);

    public static readonly DiagnosticTest GenericWrapperSkipCase =
        new("Union generator does not emit Wrapper for generic headers", RunGenericWrapperSkip);

    static void Run()
        => SourceGeneratorTester.AssertGeneratesSource(
            source: """
using Medicine;

public enum ContractTypeIDs : byte
{
    None = 0,
    A = 1,
}

[UnionHeader]
public partial struct ContractUnion
{
    public interface Interface
    {
        int Value { get; }
    }

    public ContractTypeIDs TypeID;
}

[Union(1)]
public partial struct ContractUnionA : ContractUnion.Interface
{
    public ContractUnion Header;
    public int Value => 42;
}
""",
            generator: new UnionStructSourceGenerator()
        );

    static void RunReleaseGuards()
    {
        var options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview)
            .WithPreprocessorSymbols("ENABLE_UNITY_COLLECTIONS_CHECKS", "UNITY_DOTS_DEBUG");
        var compilation = RoslynHarness.CreateCompilation(options, Stubs.Core, """
            using System;
            using Medicine;

            [UnionHeader]
            public partial struct Header
            {
                public TypeIDs TypeID;
                public bool ThrowUnknownTypeManaged() => false;
                public int Value() => 0;
                public void Value(int value) { }

                public interface Interface
                {
                    bool Read(out int Header, out int ThrowUnknownTypeManaged);
                    bool ThrowUnknownTypeManaged();
                    int Value { get; set; }
                }
            }

            [Union(1)]
            public partial struct Variant : Header.Interface
            {
                public Header Header;
                public bool Read(out int first, out int second) { first = second = 0; return true; }
                public bool ThrowUnknownTypeManaged() => true;
                public int Value { get; set; }
            }

            public static class Consumer
            {
                public static bool Run()
                {
                    var storage = default(Header.Wrapper);
                    storage.AsVariant().Header.TypeID = Variant.TypeID;
                    if (!storage.ThrowUnknownTypeManaged())
                        throw new Exception("Expected dispatch to reach the variant member.");
                    storage.Header.TypeID = default;
                    return Rejects(() => storage.Read(out _, out _))
                        && Rejects(() => _ = storage.Value)
                        && Rejects(() => storage.Value = 1);
                }

                static bool Rejects(Action dispatch)
                {
                    try { dispatch(); }
                    catch (InvalidOperationException) { return true; }
                    return false;
                }
            }
            """);
        var driver = CSharpGeneratorDriver.Create([new UnionStructSourceGenerator().AsSourceGenerator()], parseOptions: options);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var generated, out _);
        using var assembly = new MemoryStream();
        var result = generated.Emit(assembly);
        if (!result.Success)
            throw new InvalidOperationException(RoslynHarness.FormatDiagnostics(result.Diagnostics.ToArray()));

        var run = System.Reflection.Assembly.Load(assembly.ToArray()).GetType("Consumer")!
            .GetMethod("Run")!.CreateDelegate<Func<bool>>();
        if (!run())
            throw new InvalidOperationException("An unknown tag returned from union dispatch without DEBUG.");
    }

    static void RunNoDerivedHeader()
    {
        const string source = """
using Medicine;

[UnionHeader]
public partial struct ContractUnion
{
    public interface Interface
    {
        int Value();
    }

    public TypeIDs TypeID;
}

public static class Consumer
{
    public static Unity.Collections.FixedString32Bytes Format(ContractUnion.TypeIDs tag) => tag.ToFixedString();
}
""";

        foreach (string typeName in new[] { "FixedString32", "FixedString32Bytes" })
        {
            var compilation = RoslynHarness.CreateCompilation(
                Stubs.Core.Replace("FixedString32Bytes", typeName), source.Replace("FixedString32Bytes", typeName));
            var run = RoslynHarness.RunGenerators(compilation, [new UnionStructSourceGenerator()]);
            var errors = run.GeneratorDiagnostics.Concat(run.CompilationDiagnostics)
                .Where(x => x.Severity == DiagnosticSeverity.Error)
                .ToArray();
            if (errors.Length != 0)
                throw new InvalidOperationException($"Empty union with {typeName}:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(errors)}");
        }
    }

    static void RunHeaderFieldForwarding()
    {
        var compilation = RoslynHarness.CreateCompilation(
            Stubs.Core,
            """
using Medicine;

[UnionHeader]
public partial struct ContractUnion
{
    public interface Interface
    {
        int Value { get; }
    }

    public TypeIDs TypeID;
    public int Version { get; set; }
    public bool Enabled { get; set; }
}

[Union(1)]
public partial struct ContractUnionA : ContractUnion.Interface
{
    public ContractUnion Header;
    public int Value => 42;
}

static class Usage
{
    public static int Run()
    {
        var item = new ContractUnionA();
        item.Version = 7;
        item.Enabled = true;
        return item.Version + (item.Enabled ? 1 : 0);
    }
}
"""
        );

        var run = RoslynHarness.RunGenerators(
            compilation,
            [new UnionStructSourceGenerator()],
            []
        );

        RoslynHarness.AssertDoesNotContainDiagnostic(
            diagnostics: run.GeneratorDiagnostics,
            id: "MED911",
            because: "header-field forwarding should not throw in generator"
        );

        var missingForwardingMembers = run.CompilationDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Where(x => x.Id is "CS1061")
            .Where(x =>
                x.GetMessage().Contains("Version", StringComparison.Ordinal) ||
                x.GetMessage().Contains("Enabled", StringComparison.Ordinal)
            )
            .ToArray();

        if (missingForwardingMembers.Length == 0)
            return;

        throw new InvalidOperationException(
            "Expected [Union] structs to expose [UnionHeader] fields via generated forwarding properties." + Environment.NewLine +
            $"Actual diagnostics:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(missingForwardingMembers)}"
        );
    }

    static void RunHeaderPropertyAccessorForwarding()
    {
        var compilation = RoslynHarness.CreateCompilation(
            Stubs.Core,
            """
using Medicine;

[UnionHeader]
public partial struct ContractUnion
{
    public interface Interface
    {
        int Value { get; }
    }

    public TypeIDs TypeID;
    public int ReadOnlyForUnion { get; private set; }
    public int WriteOnlyForUnion { private get; set; }

    public void Initialize()
    {
        ReadOnlyForUnion = 11;
        WriteOnlyForUnion = 22;
    }
}

[Union(1)]
public partial struct ContractUnionA : ContractUnion.Interface
{
    public ContractUnion Header;
    public int Value => 42;
}

static class UsagePositive
{
    public static int Run()
    {
        var item = new ContractUnionA();
        item.Header.Initialize();
        item.WriteOnlyForUnion = 33;
        return item.ReadOnlyForUnion;
    }
}

static class UsageNegative
{
    public static int Run()
    {
        var item = new ContractUnionA();
        item.ReadOnlyForUnion = 5;
        return item.WriteOnlyForUnion;
    }
}
"""
        );

        var run = RoslynHarness.RunGenerators(
            compilation,
            [new UnionStructSourceGenerator()],
            []
        );

        RoslynHarness.AssertDoesNotContainDiagnostic(
            diagnostics: run.GeneratorDiagnostics,
            id: "MED911",
            because: "property accessor forwarding should not throw in generator"
        );

        var missingMembers = run.CompilationDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Where(x => x.Id is "CS1061")
            .Where(x =>
                x.GetMessage().Contains("ReadOnlyForUnion", StringComparison.Ordinal) ||
                x.GetMessage().Contains("WriteOnlyForUnion", StringComparison.Ordinal)
            )
            .ToArray();

        if (missingMembers.Length > 0)
            throw new InvalidOperationException(
                "Expected accessible property accessors to be forwarded to [Union] structs." + Environment.NewLine +
                $"Actual diagnostics:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(missingMembers)}"
            );

        var expectedInaccessibleAccessorErrors = run.CompilationDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Where(x => x.Id is "CS0200" or "CS0154")
            .Where(x =>
                x.GetMessage().Contains("ReadOnlyForUnion", StringComparison.Ordinal) ||
                x.GetMessage().Contains("WriteOnlyForUnion", StringComparison.Ordinal)
            )
            .ToArray();

        if (expectedInaccessibleAccessorErrors.Length == 2)
            return;

        throw new InvalidOperationException(
            "Expected inaccessible accessors to be omitted from forwarded properties." + Environment.NewLine +
            $"Actual diagnostics:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(expectedInaccessibleAccessorErrors)}"
        );
    }

    static void RunSignatureAwareDispatch()
    {
        var compilation = RoslynHarness.CreateCompilation(
            Stubs.Core,
            """
using Medicine;

public struct RawExecutionContext
{
    public int Value;
}

public struct ExecutionContext<TState>
{
    public RawExecutionContext Raw;
    public TState State;
}

[UnionHeader]
public partial struct DispatchUnion
{
    public interface Interface
    {
        void Execute(ref RawExecutionContext context)
        {
            var typedContext = new ExecutionContext<int>
            {
                Raw = context,
                State = context.Value,
            };

            Execute(ref typedContext);
            context = typedContext.Raw;
        }

        void Execute(ref ExecutionContext<int> context);

        int Count { get; set; }
    }

    public TypeIDs TypeID;
}

[Union(1)]
public partial struct DispatchUnionA : DispatchUnion.Interface
{
    public DispatchUnion Header;
    public string Count { get; set; }

    public void Execute(ref ExecutionContext<int> context)
        => context.Raw.Value = context.State + 1;

    int DispatchUnion.Interface.Count
    {
        get => Count.Length;
        set => Count = new string('x', value);
    }
}
"""
        );

        var run = RoslynHarness.RunGenerators(
            compilation,
            [new UnionStructSourceGenerator()],
            []
        );

        RoslynHarness.AssertDoesNotContainDiagnostic(
            diagnostics: run.GeneratorDiagnostics,
            id: "MED911",
            because: "signature-aware direct dispatch should not throw in generator"
        );

        var signatureDispatchErrors = run.CompilationDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Where(x => x.Location.GetLineSpan().Path.Contains("DispatchUnion", StringComparison.Ordinal))
            .Where(x => x.Id is "CS1503" or "CS0029" or "CS0266")
            .ToArray();

        if (signatureDispatchErrors.Length == 0)
            return;

        throw new InvalidOperationException(
            "Expected same-name but incompatible public members to fall back to interface dispatch helpers." + Environment.NewLine +
            $"Actual diagnostics:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(signatureDispatchErrors)}"
        );
    }

    static void RunNonNullableReferenceConstructorInitializer()
    {
        var compilation = RoslynHarness.CreateCompilation(
            Stubs.Core,
            """
#nullable enable
using Medicine;

public sealed class Unit
{
}

[UnionHeader]
public partial struct State
{
    public interface Interface
    {
        int Value { get; }
    }

    public TypeIDs TypeID;
}

[Union(1)]
public partial struct AttackState : State.Interface
{
    public State Header;
    public Unit Unit;
    public string Name;
    public string Description { get; set; }

    public int Value => Name.Length + Description.Length;
}
"""
        );

        var run = RoslynHarness.RunGenerators(
            compilation,
            [new UnionStructSourceGenerator()],
            []
        );

        RoslynHarness.AssertDoesNotContainDiagnostic(
            diagnostics: run.GeneratorDiagnostics,
            id: "MED911",
            because: "generated constructor defaults should not throw in generator"
        );

        var nullableDefaultWarnings = run.CompilationDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Warning)
            .Where(x => x.Id is "CS8625")
            .ToArray();

        if (nullableDefaultWarnings.Length == 0)
            return;

        throw new InvalidOperationException(
            "Expected generated parameterless constructors to suppress nullable default warnings." + Environment.NewLine +
            $"Actual diagnostics:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(nullableDefaultWarnings)}"
        );
    }

    static void RunWrapper()
    {
        var compilation = RoslynHarness.CreateCompilation(
            Stubs.Core,
            """
using Medicine;

[UnionHeader]
public partial struct ContractUnion
{
    public interface Interface
    {
        int Value { get; }
        int Scale(int amount);
    }

    public TypeIDs TypeID;
    public int Version { get; set; }
}

[Union(1)]
public partial struct ContractUnionA : ContractUnion.Interface
{
    public ContractUnion Header;
    public int Value => 42;
    public int Scale(int amount) => amount * 2;
}

static class Usage
{
    public static int Run()
    {
        var raw = new ContractUnion.Wrapper();
        raw.Version = 7;
        ref var typed = ref raw.AsContractUnionA();
        var variant = new ContractUnionA
        {
            Header =
            {
                TypeID = ContractUnion.TypeIDs.ContractUnionA,
            },
        };
        ref var wrappedVariant = ref variant.Wrap();
        wrappedVariant.Version = 5;
        ref var wrappedHeader = ref variant.Header.Wrap();
        wrappedHeader.Version = 6;

        ContractUnion.Interface wrapper = new ContractUnion.Wrapper
        {
            Header = new ContractUnion
            {
                TypeID = ContractUnion.TypeIDs.ContractUnionA,
            },
        };

        return raw.Version + typed.Scale(2) + wrappedVariant.Version + wrappedHeader.Version + wrapper.Value + wrapper.Scale(3);
    }
}
"""
        );

        var run = RoslynHarness.RunGenerators(
            compilation,
            [new UnionStructSourceGenerator()],
            []
        );

        RoslynHarness.AssertDoesNotContainDiagnostic(
            diagnostics: run.GeneratorDiagnostics,
            id: "MED911",
            because: "wrapper generation should not throw in generator"
        );

        var missingWrapperTypeErrors = run.CompilationDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Where(x => x.Id is "CS0426" && x.GetMessage().Contains("Wrapper", StringComparison.Ordinal))
            .ToArray();

        if (missingWrapperTypeErrors.Length > 0)
            throw new InvalidOperationException(
                "Expected generated Wrapper type to exist for non-generic [UnionHeader]." + Environment.NewLine +
                $"Actual diagnostics:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(missingWrapperTypeErrors)}"
            );

        var wrapperInterfaceErrors = run.CompilationDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .Where(x => x.Id is "CS0535" && x.GetMessage().Contains("Wrapper", StringComparison.Ordinal))
            .ToArray();

        if (wrapperInterfaceErrors.Length == 0)
            return;

        throw new InvalidOperationException(
            "Expected generated Wrapper to implement all interface members." + Environment.NewLine +
            $"Actual diagnostics:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(wrapperInterfaceErrors)}"
        );
    }

    static void RunSerializedWrapper()
    {
        var compilation = RoslynHarness.CreateCompilation(
            Stubs.Core,
            """
using Medicine;

[UnionHeader]
public partial struct CompactUnion
{
    public interface Interface
    {
        byte Value { get; }
    }

    public TypeIDs TypeID;
    public byte Payload;
}

[Union(1)]
public partial struct CompactUnionA : CompactUnion.Interface
{
    public CompactUnion Header;
    public byte Value => Header.Payload;
}
"""
        );

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new UnionStructSourceGenerator().AsSourceGenerator()],
            parseOptions: CSharpParseOptions.Default
                .WithLanguageVersion(LanguageVersion.Preview)
                .WithPreprocessorSymbols("MEDICINE_EXTENSIONS_LIB")
        );

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _);
        var run = driver.GetRunResult();

        RoslynHarness.AssertDoesNotContainDiagnostic(
            diagnostics: run.Diagnostics.ToArray(),
            id: "MED911",
            because: "serialized wrapper generation should not throw in generator"
        );

        var wrapperSource = run.Results
            .SelectMany(static x => x.GeneratedSources)
            .Select(static x => x.SourceText.ToString())
            .FirstOrDefault(x =>
                x.Contains("public struct Wrapper", StringComparison.Ordinal) &&
                x.Contains("CompactUnion", StringComparison.Ordinal)
            );

        if (wrapperSource is null)
            throw new InvalidOperationException("Expected generator to emit Wrapper source for CompactUnion.");

        RequirePattern(@"\[global::System\.Serializable\]");
        RequirePattern(@"StructLayout\(global::System\.Runtime\.InteropServices\.LayoutKind\.Explicit, Size = 8\)");
        RequirePattern(@"\[global::System\.NonSerialized\]\s+\[global::System\.Runtime\.InteropServices\.FieldOffset\(0\)\][\s\S]*?public global::CompactUnion Header;");
        RequirePattern(@"\[global::UnityEngine\.SerializeField\]\s+\[global::UnityEngine\.HideInInspector\]\s+\[global::System\.Runtime\.InteropServices\.FieldOffset\(0\)\]\s+ulong bytes0000;");

        if (wrapperSource.Contains("serialized0008", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Expected compact wrapper to round up to a single serialized ulong field." + Environment.NewLine +
                wrapperSource
            );

        void RequirePattern(string pattern)
        {
            if (Regex.IsMatch(wrapperSource, pattern, RegexOptions.CultureInvariant))
                return;

            throw new InvalidOperationException(
                $"Expected generated wrapper source to match regex: {pattern}" + Environment.NewLine +
                wrapperSource
            );
        }
    }

    static void RunGenericWrapperSkip()
    {
        var compilation = RoslynHarness.CreateCompilation(
            Stubs.Core,
            """
using Medicine;

[UnionHeader]
public partial struct ContractUnion<T>
{
    public interface Interface
    {
        int Value { get; }
    }

    public TypeIDs TypeID;
}

[Union(1)]
public partial struct ContractUnionA : ContractUnion<int>.Interface
{
    public ContractUnion<int> Header;
    public int Value => 42;
}

static class Usage
{
    public static object Run()
    {
        return new ContractUnion<int>.Wrapper();
    }
}
"""
        );

        var run = RoslynHarness.RunGenerators(
            compilation,
            [new UnionStructSourceGenerator()],
            []
        );

        RoslynHarness.AssertDoesNotContainDiagnostic(
            diagnostics: run.GeneratorDiagnostics,
            id: "MED911",
            because: "generic-wrapper suppression should not throw in generator"
        );

        var missingWrapperDiagnostic = run.CompilationDiagnostics
            .Where(x => x.Severity == DiagnosticSeverity.Error)
            .FirstOrDefault(x => x.Id is "CS0426" && x.GetMessage().Contains("Wrapper", StringComparison.Ordinal));

        if (missingWrapperDiagnostic is not null)
            return;

        throw new InvalidOperationException(
            "Expected generic [UnionHeader] to skip Wrapper emission and fail when Wrapper is referenced." + Environment.NewLine +
            $"Actual diagnostics:{Environment.NewLine}{RoslynHarness.FormatDiagnostics(run.CompilationDiagnostics)}"
        );
    }
}
