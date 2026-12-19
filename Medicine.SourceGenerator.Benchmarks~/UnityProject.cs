using System.Diagnostics;
using Microsoft.CodeAnalysis.CSharp;

sealed record UnityProject(string Root, string Roslyn, Dictionary<string, string> Responses)
{
    public static UnityProject Open(string project, string? roslyn)
    {
        var root = Path.GetFullPath(project);
        var bee = Path.Combine(root, "Library", "Bee");
        var artifacts = new DirectoryInfo(Path.Combine(bee, "artifacts"));
        var directories = artifacts.Exists ? artifacts.EnumerateDirectories("*.dag") : [];

        // Bee emits separate editor (E) and player (P) graphs. Never mix their defines or references.
        var graphs = directories
            .Select(d => (
                Graph: new FileInfo(Path.Combine(bee, d.Name + ".json")),
                Files: d.EnumerateFiles("*.rsp")
                    .Where(f => !f.Name.EndsWith(".mvfrm.rsp", StringComparison.OrdinalIgnoreCase))
                    .ToArray()
            ))
            .Where(g => g.Files.Length != 0)
            .OrderByDescending(g => g.Graph.Name.EndsWith("E.dag.json", StringComparison.Ordinal))
            .ThenByDescending(g => g.Graph.Exists ? g.Graph.LastWriteTimeUtc : g.Files.Max(f => f.LastWriteTimeUtc))
            .ThenBy(g => g.Graph.Name, StringComparer.Ordinal);

        string? failure = null;
        foreach (var (graph, files) in graphs)
        {
            var compiler = roslyn switch
            {
                null => GraphCompiler(root, graph),
                "sdk" => SdkCompiler(),
                _ => Path.GetFullPath(roslyn),
            };
            if (compiler != null &&
                File.Exists(Path.Combine(compiler, "Microsoft.CodeAnalysis.dll")) &&
                File.Exists(Path.Combine(compiler, "Microsoft.CodeAnalysis.CSharp.dll")))
            {
                var responses = files.ToDictionary(f => Path.GetFileNameWithoutExtension(f.Name),
                    f => f.FullName, StringComparer.OrdinalIgnoreCase);
                return new(root, compiler, responses);
            }

            failure ??= $"Cannot find Roslyn in {compiler ?? graph.FullName}. Pass --roslyn=sdk or --roslyn=DIR.";
            if (roslyn != null)
                break;
        }

        throw new ArgumentException(failure ?? $"No Unity compiler responses in {artifacts}. Let Unity compile the project first.");
    }

    static string? GraphCompiler(string root, FileInfo graph)
    {
        if (!graph.Exists)
            return null;

        // The Bee graph can be tens of MB. Stop at the first quoted csc.dll invocation.
        foreach (var line in File.ReadLines(graph.FullName))
        {
            int end = line.IndexOf("csc.dll\\\"", StringComparison.OrdinalIgnoreCase);
            if (end < 0)
                continue;
            int start = line.LastIndexOf("\\\"", end, StringComparison.Ordinal);
            if (start >= 0)
            {
                var directory = line[(start + 2)..end].Replace(@"\\", @"\");
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory, root));
            }
        }
        return null;
    }

    static string SdkCompiler()
    {
        var version = Dotnet("--version");
        var prefix = version + " [";
        foreach (var sdk in Dotnet("--list-sdks").Split('\n', StringSplitOptions.TrimEntries))
            if (sdk.StartsWith(prefix, StringComparison.Ordinal) && sdk.EndsWith(']'))
                return Path.Combine(sdk[prefix.Length..^1], version, "Roslyn", "bincore");

        throw new ArgumentException("Cannot locate the active .NET SDK. Pass --roslyn=DIR.");

        static string Dotnet(string argument)
        {
            using var process = Process.Start(new ProcessStartInfo("dotnet", argument) { RedirectStandardOutput = true })!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return output.Trim();
        }
    }

    public static CSharpCommandLineArguments Parse(string root, string responseFile)
    {
        var response = "@" + responseFile;
        return CSharpCommandLineParser.Default.Parse(
            File.Exists(responseFile + "2") ? [response, response + "2"] : [response], root, sdkDirectory: null);
    }

    public string[] AnalyzerPaths(string response)
        => Parse(Root, response).AnalyzerReferences
            .Select(reference => Path.GetFullPath(reference.FilePath, Root))
            .ToArray();
}
