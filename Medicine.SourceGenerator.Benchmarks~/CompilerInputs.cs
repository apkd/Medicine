using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

sealed record InputSummary(int Sources, int Newer, string Fingerprint, string[] Warnings);

sealed class CompilerInputs
{
    // Report failed callbacks even when the response file suppresses compiler warnings.
    public static readonly string[] ExceptionIds = ["CS8784", "CS8785", "AD0001", "MED911"];

    readonly CSharpCommandLineArguments arguments;
    readonly CSharpCompilationOptions compilationOptions;
    readonly (string Path, SourceText Text)[] sources;
    readonly MetadataReference[] references;

    public InputSummary Summary { get; }
    public ImmutableArray<AdditionalText> AdditionalTexts { get; }
    public AnalyzerConfigOptionsProvider Options { get; }

    public CompilerInputs(string root, string responseFile)
    {
        arguments = UnityProject.Parse(root, responseFile);
        var errors = arguments.Errors.Where(x => x.Severity is DiagnosticSeverity.Error).ToArray();
        if (errors.Length > 0)
            throw new ArgumentException($"{Path.GetFileName(responseFile)}: {errors[0]}");

        var options = arguments.CompilationOptions;
        compilationOptions = options
            .WithWarningLevel(Math.Max(options.WarningLevel, 1))
            .WithSpecificDiagnosticOptions(options.SpecificDiagnosticOptions.SetItems(ExceptionIds.Select(x => KeyValuePair.Create(x, ReportDiagnostic.Error))));

        var paths = arguments.SourceFiles.Select(x => x.Path).ToArray();
        if (paths.Length is 0)
            throw new ArgumentException($"No source files in {responseFile}.");

        var metadata = arguments.MetadataReferences.Select(x => (Path: Path.GetFullPath(x.Reference, root), x.Properties)).ToArray();
        var missing = paths.Concat(metadata.Select(x => x.Path))
            .Concat(arguments.AdditionalFiles.Select(x => x.Path))
            .Concat(arguments.AnalyzerConfigPaths)
            .FirstOrDefault(path => !File.Exists(path));
        if (missing is not null)
            throw new ArgumentException($"Missing input {missing}. Refresh the Unity project before measuring.");

        var written = File.GetLastWriteTimeUtc(responseFile);
        int changed = paths.Count(x => File.GetLastWriteTimeUtc(x) > written);
        sources = paths.AsParallel().AsOrdered().Select(path => (path, Read(path))).ToArray();
        references = metadata.Select(x => (MetadataReference)MetadataReference.CreateFromFile(x.Path, x.Properties)).ToArray();
        AdditionalTexts = [.. arguments.AdditionalFiles.Select(x => new FileText(x.Path, Read(x.Path)))];
        var configs = arguments.AnalyzerConfigPaths.Select(path => (Path: path, Text: File.ReadAllText(path))).ToArray();
        var set = AnalyzerConfigSet.Create(configs.Select(x => AnalyzerConfig.Parse(x.Text, x.Path)).ToArray());
        var provider = new ConfigOptionsProvider(set, paths.Concat(AdditionalTexts.Select(x => x.Path)));
        Options = provider;
        if (configs.Length > 0)
            compilationOptions = compilationOptions.WithSyntaxTreeOptionsProvider(new TreeOptionsProvider(provider));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(File.ReadAllBytes(responseFile));
        if (File.Exists(responseFile + "2"))
            hash.AppendData(File.ReadAllBytes(responseFile + "2"));
        foreach (var (path, text) in sources)
            Append(path, text);
        foreach (var file in AdditionalTexts)
            Append(file.Path, file.GetText()!);
        foreach (var (path, text) in configs)
            hash.AppendData(Encoding.UTF8.GetBytes(path + "\0" + text));
        foreach (var (path, _) in metadata)
        {
            var file = new FileInfo(path);
            hash.AppendData(Encoding.UTF8.GetBytes($"{path}\0{file.Length}:{file.LastWriteTimeUtc.Ticks}"));
        }

        Summary = new(paths.Length, changed, Convert.ToHexString(hash.GetHashAndReset()), arguments.Errors.Select(x => x.ToString()).ToArray());

        SourceText Read(string path)
        {
            using var stream = File.OpenRead(path);
            return SourceText.From(stream, checksumAlgorithm: arguments.ChecksumAlgorithm);
        }

        void Append(string path, SourceText text)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path));
            hash.AppendData(text.GetChecksum().AsSpan());
        }
    }

    public Compilation CreateCompilation()
    {
        var trees = sources.AsParallel().AsOrdered().Select(x => CSharpSyntaxTree.ParseText(x.Text, arguments.ParseOptions, x.Path)).ToArray();
        return CSharpCompilation.Create(arguments.CompilationName, trees, references, compilationOptions);
    }

    public GeneratorDriver CreateDriver(PluginBuild build, bool trackSteps = false, bool probe = false)
        => CSharpGeneratorDriver.Create(probe ? [.. build.Generators, build.Observer] : build.Generators,
            AdditionalTexts, arguments.ParseOptions, Options, new(IncrementalGeneratorOutputKind.None, trackSteps));

    public Edit CreateEdit(Options options)
    {
        int index;
        if (options.EditFile is { } path)
        {
            var suffix = path.Replace('\\', '/');
            var matches = Enumerable.Range(0, sources.Length)
                .Where(i => sources[i].Path.Replace('\\', '/').EndsWith(suffix, StringComparison.Ordinal))
                .ToArray();
            if (matches is not [var match])
                throw new ArgumentException($"--edit={path} matches {matches.Length} files. Use a unique suffix.");
            index = match;
        }
        else
        {
            int unrelated = Array.FindIndex(sources, x => x.Text.Length > 2000 && !x.Text.ToString().Contains('['));
            index = Math.Max(0, unrelated);
        }

        var (file, original) = sources[index];
        string description = "comment";
        TextChange change = new(new(original.Length, 0), "\n// benchmark edit\n");
        if (options.Replace is { } replace)
        {
            if (replace.Split("=>", 2) is not [var before, var after] || before.Length is 0)
                throw new ArgumentException("Use --replace=OLD=>NEW with a nonempty OLD value.");

            var text = original.ToString();
            int at = text.IndexOf(before, StringComparison.Ordinal);
            if (at < 0 || text.LastIndexOf(before, StringComparison.Ordinal) != at)
                throw new ArgumentException($"The text to replace must occur exactly once in {file}.");
            change = new(new(at, before.Length), after);
            description = "replace";
        }
        else if (options.With is { } replacement)
        {
            change = new(new(0, original.Length), File.ReadAllText(replacement));
            description = "file";
        }

        var edited = original.WithChanges(change);
        if (edited.ContentEquals(original))
            throw new ArgumentException("The edit would leave the input unchanged.");
        return new(index, file, description, original, edited);
    }

    sealed class FileText(string path, SourceText text) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken ct = default) => text;
    }

    sealed class ConfigOptionsProvider(AnalyzerConfigSet set, IEnumerable<string> paths) : AnalyzerConfigOptionsProvider
    {
        readonly Dictionary<string, DictionaryOptions> files = paths.Distinct()
            .ToDictionary(path => path, path => new DictionaryOptions(set.GetOptionsForSourcePath(path)));

        public override DictionaryOptions GlobalOptions { get; } = new(set.GlobalConfigOptions);
        public override DictionaryOptions GetOptions(SyntaxTree tree) => files.GetValueOrDefault(tree.FilePath, DictionaryOptions.Empty);
        public override DictionaryOptions GetOptions(AdditionalText textFile) => files.GetValueOrDefault(textFile.Path, DictionaryOptions.Empty);
    }

    sealed class TreeOptionsProvider(ConfigOptionsProvider provider) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken ct)
            => provider.GetOptions(tree).TryGetValue("generated_code", out var value) && bool.TryParse(value, out var generated)
                ? generated ? GeneratedKind.MarkedGenerated : GeneratedKind.NotGenerated
                : GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(SyntaxTree tree, string id, CancellationToken ct, out ReportDiagnostic severity)
            => provider.GetOptions(tree).Diagnostics.TryGetValue(id, out severity);

        public override bool TryGetGlobalDiagnosticValue(string id, CancellationToken ct, out ReportDiagnostic severity)
            => provider.GlobalOptions.Diagnostics.TryGetValue(id, out severity);
    }

    sealed class DictionaryOptions(AnalyzerConfigOptionsResult result) : AnalyzerConfigOptions
    {
        public static readonly DictionaryOptions Empty = new(default);
        readonly ImmutableDictionary<string, string> values = result.AnalyzerOptions ?? ImmutableDictionary<string, string>.Empty;
        public ImmutableDictionary<string, ReportDiagnostic> Diagnostics { get; } = result.TreeOptions ?? ImmutableDictionary<string, ReportDiagnostic>.Empty;

        public override IEnumerable<string> Keys => values.Keys;

        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
            => values.TryGetValue(key, out value);
    }
}

sealed record Edit(int Index, string Path, string Kind, SourceText Original, SourceText Modified);
