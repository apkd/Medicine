using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

/// <summary>Only the selected plugin and its private dependencies live in this context.</summary>
sealed class PluginBuild : IDisposable
{
    readonly IsolatedLoadContext context;
    public string Label { get; }
    public CompilationProbe Probe { get; } = new();
    public ISourceGenerator Observer { get; }
    public ISourceGenerator[] Generators { get; }
    public DiagnosticAnalyzer[] Analyzers { get; }
    public Dictionary<ISourceGenerator, string> Names { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<DiagnosticAnalyzer, string> AnalyzerNames { get; } = new(ReferenceEqualityComparer.Instance);

    public static PluginBuild Load(string label, string path, string[] references, Options options)
        => new(label, Path.GetFullPath(path), references, options);

    PluginBuild(string label, string path, string[] references, Options options)
    {
        Label = label;
        Observer = Probe.AsSourceGenerator();
        context = new(new(path, references));
        var assembly = context.LoadFromAssemblyPath(path);

        // Resolve only the selected types: the same DLL can contain code fixes that require Workspaces, absent in compilers.
        foreach (var entry in PluginInfo.EntryPoints(path, out _))
        {
            var selected = entry.Analyzer
                ? options.Analyzers is { } analyzers && (analyzers.Count == 0 || analyzers.Contains(entry.Name))
                : options.Only?.Contains(entry.Name) is not false;
            if (!selected)
                continue;

            try
            {
                var type = assembly.ManifestModule.ResolveType(entry.Token);
                var instance = Activator.CreateInstance(type, nonPublic: true)!;
                if (entry.Analyzer)
                    AnalyzerNames.Add((DiagnosticAnalyzer)instance, entry.Name);
                else
                    Names.Add(instance is IIncrementalGenerator incremental ? incremental.AsSourceGenerator() : (ISourceGenerator)instance, entry.Name);
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException($"{path}: cannot load {entry.Name}: {exception.GetBaseException().Message}", exception);
            }
        }

        Generators = [.. Names.Keys];
        Analyzers = [.. AnalyzerNames.Keys];
    }

    public void Dispose() => context.Unload();

    sealed class IsolatedLoadContext(PluginFiles files) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
            => files.Resolve(name.Name!) is { } path ? LoadFromAssemblyPath(path) : null;
    }
}

sealed class CompilationProbe : IIncrementalGenerator
{
    public List<WeakReference<Compilation>> Seen { get; } = [];

    public void Initialize(IncrementalGeneratorInitializationContext context)
        => context.RegisterSourceOutput(context.CompilationProvider, (_, compilation) => Seen.Add(new(compilation)));
}
