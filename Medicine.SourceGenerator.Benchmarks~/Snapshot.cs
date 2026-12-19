using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;

sealed record FileCount(int Files, long Chars);

sealed class Snapshot
{
    readonly Dictionary<string, string> files = new(StringComparer.Ordinal);

    public Dictionary<string, FileCount> Counts { get; } = [];
    public int Diagnostics { get; }
    public string[] Errors { get; }

    public Snapshot(PluginBuild build, GeneratorDriverRunResult result, ImmutableArray<Diagnostic> analyzers, bool includeAnalyzers)
    {
        foreach (var generator in result.Results)
        {
            if (generator.Generator == build.Observer)
                continue;

            var name = build.Names[generator.Generator];
            var sources = generator.GeneratedSources;
            Counts.Add(name, new(sources.Length, sources.Sum(x => (long)x.SourceText.Length)));
            foreach (var source in sources)
                files.Add($"{name}/{source.HintName}", source.SourceText.ToString());
        }

        files.Add("diagnostics.txt", Format(result.Diagnostics));
        if (includeAnalyzers)
            files.Add("analyzer-diagnostics.txt", Format(analyzers));
        Diagnostics = result.Diagnostics.Length + analyzers.Length;
        Errors = result.Diagnostics.Concat(analyzers).Where(x => x.Severity is DiagnosticSeverity.Error)
            .Select(x => x.ToString()).ToArray();
    }

    static string Format(ImmutableArray<Diagnostic> diagnostics)
        => string.Join("\n", diagnostics.Select(x =>
            $"{x} {x.Location.SourceSpan} level:{x.WarningLevel} suppressed:{x.IsSuppressed}" +
            string.Concat(x.AdditionalLocations.Select(y => $" [{y.GetLineSpan().Path}:{y.SourceSpan}]")) +
            string.Concat(x.Properties.OrderBy(y => y.Key, StringComparer.Ordinal).Select(y => $" {y}")))
            .Order(StringComparer.Ordinal));

    public string? Difference(Snapshot other)
    {
        foreach (var (name, value) in files)
            if (!other.files.TryGetValue(name, out var text) || value != text)
                return name;
        return files.Count == other.files.Count ? null : other.files.Keys.First(key => !files.ContainsKey(key));
    }

    public Dictionary<string, string> Hashes()
        => files.ToDictionary(x => x.Key, x => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(x.Value))));

    public string Read(string path) => files[path];

    public void Write(string directory)
    {
        foreach (var (path, text) in files)
        {
            var file = Path.GetFullPath(path, directory);
            if (!file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Invalid generated path: {path}");

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
    }
}
