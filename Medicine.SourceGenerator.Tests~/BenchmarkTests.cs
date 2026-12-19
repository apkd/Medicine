using System.Diagnostics;
using System.Text.Json;
using Microsoft.CodeAnalysis;

static class BenchmarkTests
{
    public static readonly DiagnosticTest Case =
        new("sgbench discovers a Unity plugin, isolates its dependencies and verifies edits", Run);

    static void Run()
    {
        var project = Directory.CreateTempSubdirectory("sgbench ");
        var tool = Path.Combine(project.FullName, "Library/PackageCache/pl.apkd.medicine@fixture/Tools~/sgbench.dll");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(tool)!);
            foreach (var suffix in new[] { ".dll", ".runtimeconfig.json" })
                File.Copy(Path.GetFullPath($"../../../../Tools~/sgbench{suffix}", AppContext.BaseDirectory), Path.ChangeExtension(tool, suffix));

            var plugins = project.CreateSubdirectory("Plugins").FullName;
            var baseline = project.CreateSubdirectory("Baseline").FullName;
            var helper = Path.Combine(plugins, "Helper.dll");
            Emit(helper, """public static class Helper { public static string Render(string source) => "// " + source; }""");
            Emit(Path.Combine(plugins, "Echo.dll"), """
                using Microsoft.CodeAnalysis;
                using System.Linq;

                [Generator]
                public class EchoGenerator : IIncrementalGenerator
                {
                    public void Initialize(IncrementalGeneratorInitializationContext context)
                        => context.RegisterSourceOutput(context.CompilationProvider, (output, compilation) =>
                            output.AddSource("Echo.g.cs", Helper.Render(compilation.SyntaxTrees.Single().ToString())));
                }
                """, MetadataReference.CreateFromFile(helper));

            File.Copy(Path.Combine(plugins, "Echo.dll"), Path.Combine(baseline, "Echo.dll"));
            Emit(Path.Combine(baseline, "Helper.dll"), """
                public static class Helper { public static string Render(string source) => "// fixed"; }
                """);

            var dag = project.CreateSubdirectory("Library/Bee/artifacts/test.dag").FullName;
            File.WriteAllText(Path.Combine(project.FullName, "File.cs"), "class Old {}");
            const string inputs = "-target:library\nFile.cs\n";
            File.WriteAllText(Path.Combine(dag, "Other.rsp"), inputs);
            var empty = Invoke(2, "compile", "--assembly=*", "--plugin=Plugins/Echo.dll", "--runs=1");
            if (string.IsNullOrWhiteSpace(empty.GetProperty("error").GetString()))
                throw new InvalidOperationException($"Expected an explanation for the empty selection: {empty}");

            File.WriteAllText(Path.Combine(dag, "Assembly-CSharp.rsp"), inputs + "-analyzer:Plugins/Echo.dll");
            var plugin = Invoke(0, "list").GetProperty("plugins").EnumerateArray().Single();
            if (plugin.GetProperty("name").GetString() != "Echo" || plugin.GetProperty("generators").GetArrayLength() != 1)
                throw new InvalidOperationException($"Expected the Echo plugin and its generator: {plugin}");

            var compile = Invoke(1, "compile", "--assembly=*", "--plugin=Echo", "--runs=1", "--baseline=Baseline/Echo.dll");
            var assembly = compile.GetProperty("assemblies").EnumerateArray().Single();
            if (assembly.GetProperty("name").GetString() != "Assembly-CSharp" ||
                assembly.GetProperty("builds").EnumerateArray().Count(b => b.GetProperty("generatedFiles").GetInt32() == 1) != 2)
                throw new InvalidOperationException($"Expected both builds to generate a file for the selected assembly: {compile}");

            string[] edits = ["--edit=File.cs", "--replace=Old=>New", "--edits=2", "--expect-change"];
            var edit = Invoke(0, ["edit", "--plugin=Echo", .. edits]);
            var build = edit.GetProperty("assemblies")[0].GetProperty("builds")[0];
            if (build.GetProperty("verifiedEdits").GetInt32() != 2 || build.GetProperty("retained").GetInt32() != 1)
                throw new InvalidOperationException($"Expected both edits verified and only the current compilation alive: {edit}");
            Invoke(1, ["edit", "--plugin=Baseline/Echo.dll", .. edits]);

            Emit(Path.Combine(plugins, "Stale.dll"), """
                using Microsoft.CodeAnalysis;
                using System.Linq;

                [Generator]
                public class Stale : ISourceGenerator
                {
                    string cached;
                    public void Initialize(GeneratorInitializationContext context) { }
                    public void Execute(GeneratorExecutionContext context)
                        => context.AddSource("Cached.g.cs", cached ??= "// " + context.Compilation.SyntaxTrees.Single());
                }
                """);
            Invoke(1, "edit", "--plugin=Plugins/Stale.dll", "--edit=File.cs", "--replace=Old=>New", "--edits=2");

            var analyzer = Path.Combine(plugins, "Rules.dll");
            Emit(analyzer, """
                using System.Collections.Immutable;
                using System.Linq;
                using Microsoft.CodeAnalysis;
                using Microsoft.CodeAnalysis.Diagnostics;

                [DiagnosticAnalyzer(LanguageNames.CSharp)]
                public class Rule : DiagnosticAnalyzer
                {
                    static readonly DiagnosticDescriptor descriptor = new("TEST001", "Title", "Found", "Example", DiagnosticSeverity.Warning, true);
                    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(descriptor);
                    public override void Initialize(AnalysisContext context)
                        => context.RegisterSyntaxTreeAction(c =>
                        {
                            if (c.Options.AnalyzerConfigOptionsProvider.GetOptions(c.Tree).Keys.Contains("example"))
                                c.ReportDiagnostic(Diagnostic.Create(descriptor, c.Tree.GetRoot().GetLocation()));
                        });
                }
                """);
            var config = Path.Combine(project.FullName, ".editorconfig");
            File.AppendAllText(Path.Combine(dag, "Assembly-CSharp.rsp"), "\n-analyzerconfig:.editorconfig");
            File.WriteAllText(config, "root = true\n[*.cs]\nexample = true\n");
            if (Diagnostics() != 1)
                throw new InvalidOperationException("The selected analyzer did not see its per-file options.");
            File.AppendAllText(config, "dotnet_diagnostic.TEST001.severity = none\n");
            if (Diagnostics() != 0)
                throw new InvalidOperationException("The benchmark ignored the per-file diagnostic suppression.");

            int Diagnostics() => Invoke(0, "compile", $"--plugin={analyzer}", "--analyzers", "--runs=1")
                .GetProperty("assemblies")[0].GetProperty("builds")[0].GetProperty("diagnostics").GetInt32();
        }
        finally
        {
            project.Delete(recursive: true);
        }

        JsonElement Invoke(int expected, params string[] args)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = project.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { tool },
            };
            foreach (var arg in args)
                start.ArgumentList.Add(arg);
            start.ArgumentList.Add("--json");
            start.ArgumentList.Add($"--roslyn={Path.GetDirectoryName(typeof(Compilation).Assembly.Location)}");

            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != expected)
                throw new InvalidOperationException(
                    $"sgbench {string.Join(' ', args)} exited {process.ExitCode}, expected {expected}: {error}{output.Result}"
                );

            return JsonSerializer.Deserialize<JsonElement>(output.Result);
        }
    }

    static void Emit(string path, string source, params MetadataReference[] references)
    {
        var result = RoslynHarness.CreateCompilation(source)
            .WithAssemblyName(Path.GetFileNameWithoutExtension(path))
            .AddReferences(references)
            .Emit(path);
        if (!result.Success)
            throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
    }
}
