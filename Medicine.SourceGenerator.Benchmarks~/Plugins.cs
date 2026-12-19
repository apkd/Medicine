using System.Diagnostics;
using System.Text;

sealed record Workload(string Name, string Response, string[] References, PluginInfo[] Builds, Options Options);

sealed class Plugins(UnityProject project, Options options) : IDisposable
{
    readonly Dictionary<string, PluginInfo?> inspected = [];
    readonly Dictionary<(string, string), PluginInfo> revisions = [];
    DirectoryInfo? scratch;

    public void Dispose() => scratch?.Delete(recursive: true);

    public int List()
    {
        var plugins = Assemblies(all: true)
            .SelectMany(a => project.AnalyzerPaths(a.Value).Select(path => (a.Key, Plugin: Inspect(path))))
            .Where(x => x.Plugin is not null)
            .GroupBy(x => x.Plugin!)
            .OrderBy(x => x.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                g.Key.Name, g.Key.Path, g.Key.Generators, g.Key.Analyzers,
                Assemblies = g.Select(x => x.Key).Distinct().Order().ToArray(),
            })
            .ToArray();

        if (options.Plugin is { } selector)
            plugins = plugins.Where(x => Matches(x.Name, selector) || x.Path == Path.GetFullPath(selector)).ToArray();
        if (plugins.Length is 0)
            throw new ArgumentException("No matching C# plugins in the selected assemblies. Run list without filters.");

        var result = new { Version = 1, project.Root, project.Roslyn, Plugins = plugins };
        var file = Results.Write(result, options);
        if (!options.Json)
        {
            Console.WriteLine($"{Path.GetFileName(project.Root)} · generators/analyzers/assemblies");
            foreach (var plugin in plugins)
            {
                Console.WriteLine($"{plugin.Name} {plugin.Generators.Length}/{plugin.Analyzers.Length}/{plugin.Assemblies.Length}");
                if (options.Full || options.Plugin is not null)
                {
                    if (options.Full)
                        Console.WriteLine($"  {plugin.Path}");
                    foreach (var (kind, names) in new[] { ("gen", plugin.Generators), ("analyzers", plugin.Analyzers) })
                        if (names.Length > 0)
                            Console.WriteLine($"  {kind}: {string.Join(", ", names.Select(x => options.Full ? x : Results.Short(x)))}");
                    int count = options.Full ? plugin.Assemblies.Length : Math.Min(options.Top, plugin.Assemblies.Length);
                    var more = count < plugin.Assemblies.Length ? $" +{plugin.Assemblies.Length - count}" : "";
                    Console.WriteLine($"  {string.Join(", ", plugin.Assemblies.Take(count))}{more}");
                }
            }
            Console.WriteLine(file);
        }
        return 0;
    }

    public IEnumerable<Workload> Select()
    {
        bool wildcard = options.Assemblies is ["*"];
        bool git = options.Plugin?.StartsWith("git:", StringComparison.Ordinal) is true;
        string? path = options.Plugin is null || git ? BundledMedicine() : Dll(options.Plugin);
        var external = path is null ? null : Require(path);
        if (git)
            external = Revision(external ?? throw new ArgumentException("Git revisions need a local plugin build."), options.Plugin!);
        string name = external?.Name ?? options.Plugin ?? "Medicine";
        bool any = false;
        foreach (var (assembly, response) in Assemblies(all: false))
        {
            var references = project.AnalyzerPaths(response);
            var installed = references.Select(Inspect)
                .OfType<PluginInfo>()
                .Where(x => Matches(x.Name, name))
                .Distinct()
                .ToArray();

            if (installed.Length > 1)
                throw new ArgumentException($"Ambiguous plugin '{name}' on {assembly}: {string.Join(", ", installed.Select(x => x.Path))}");
            if (installed.Length is 0)
            {
                if (wildcard)
                    continue;
                if (external is null || options.Plugin is null)
                    throw new ArgumentException($"'{name}' is not referenced by {assembly}. Use list or pass a plugin DLL explicitly.");
            }

            var current = external ?? installed.Single();
            PluginInfo[] builds = options.Baseline switch
            {
                null => [current],
                "project" => [installed.SingleOrDefault() ?? throw new ArgumentException($"{assembly} has no project build of {name}."), current],
                var baseline => [Dll(baseline) is { } dll ? Require(dll) : Revision(current, baseline), current],
            };
            var generators = builds.SelectMany(x => x.Generators).ToArray();
            var analyzers = builds.SelectMany(x => x.Analyzers).ToArray();
            if (generators.Length is 0 && options.Analyzers is null)
                throw new ArgumentException($"No generators in {name}. Use compile --analyzers for an analyzer plugin.");
            if (options.Analyzers is not null && analyzers.Length is 0)
                throw new ArgumentException($"No analyzers in {name}.");

            any = true;
            yield return new(assembly, response, references, builds, options with
            {
                Only = Resolve(options.Only, generators, "generator"),
                Analyzers = Resolve(options.Analyzers, analyzers, "analyzer"),
            });
        }
        if (!any)
            throw new ArgumentException($"No assemblies reference '{name}'. Run list to see available plugins.");
    }

    IEnumerable<KeyValuePair<string, string>> Assemblies(bool all)
    {
        if (options.Assemblies is ["*"] || all && options.Assemblies is null)
            return project.Responses.OrderBy(x => x.Key, StringComparer.Ordinal);

        return (options.Assemblies ?? ["Assembly-CSharp"]).Select(name =>
            project.Responses.TryGetValue(name, out var path)
                ? KeyValuePair.Create(name, path)
                : throw new ArgumentException($"No response file for {name}. Use list or let Unity compile the project."));
    }

    static HashSet<string>? Resolve(HashSet<string>? requested, string[] names, string kind)
    {
        if (requested is null)
            return null;

        var result = new HashSet<string>();
        foreach (var token in requested)
        {
            var matches = names.Where(x => Matches(x, token)).Distinct().ToArray();
            if (matches is not [var name])
                throw new ArgumentException(matches.Length is 0
                    ? $"Unknown {kind} '{token}'. Use list --plugin=NAME for available names."
                    : $"Ambiguous {kind} '{token}': {string.Join(", ", matches)}");
            result.Add(name);
        }
        return result;
    }

    static bool Matches(string name, string token)
        => name.Equals(token, StringComparison.OrdinalIgnoreCase)
           || name.Equals($"{token}.SourceGenerator", StringComparison.OrdinalIgnoreCase)
           || name.Equals($"{token}SourceGenerator", StringComparison.OrdinalIgnoreCase)
           || name.Equals($"{token}Generator", StringComparison.OrdinalIgnoreCase)
           || name.Equals($"{token}Analyzer", StringComparison.OrdinalIgnoreCase);

    PluginInfo? Inspect(string path)
    {
        if (!inspected.TryGetValue(path, out var plugin))
            inspected.Add(path, plugin = File.Exists(path) ? PluginInfo.Inspect(path) : null);
        return plugin;
    }

    PluginInfo Require(string path)
        => Inspect(path) ?? throw new ArgumentException($"Not a C# generator or analyzer: {path}");

    static string? BundledMedicine()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "Medicine.SourceGenerator", "Medicine.SourceGenerator.dll");
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    string? Dll(string selector)
    {
        if (File.Exists(selector))
            return Path.GetFullPath(selector);
        if (Directory.Exists(selector))
        {
            var plugins = Directory.EnumerateFiles(Path.GetFullPath(selector), "*.dll").Where(x => Inspect(x) is not null).ToArray();
            return plugins is [var path] ? path : throw new ArgumentException($"Expected one plugin in {selector}. Specify a DLL.");
        }
        if (selector.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Plugin not found: {selector}");
        return null;
    }

    PluginInfo Revision(PluginInfo plugin, string revision)
    {
        if (revisions.TryGetValue((plugin.Path, revision), out var cached))
            return cached;

        var rev = revision.StartsWith("git:", StringComparison.Ordinal) ? revision[4..] : revision;
        var sha = Encoding.UTF8.GetString(Git("rev-parse", "--verify", "--end-of-options", $"{rev}^{{commit}}")).Trim();
        var files = Encoding.UTF8.GetString(Git("ls-tree", "-z", "--name-only", sha, "--", ".")).Split('\0');
        var file = Path.GetFileName(plugin.Path);
        if (!files.Contains(file))
            throw new ArgumentException($"{file} is not tracked at {rev}. Pass a built DLL instead.");

        scratch ??= Directory.CreateTempSubdirectory("sgbench-");
        var directory = Directory.CreateDirectory(Path.Combine(scratch.FullName, revisions.Count.ToString()));
        foreach (var name in files.Where(x => x.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            File.WriteAllBytes(Path.Combine(directory.FullName, name), Git("cat-file", "blob", $"{sha}:./{name}"));

        return revisions[(plugin.Path, revision)] = Require(Path.Combine(directory.FullName, file));

        byte[] Git(params string[] args)
        {
            using var git = Process.Start(new ProcessStartInfo("git", args)
            {
                WorkingDirectory = Path.GetDirectoryName(plugin.Path),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            using var output = new MemoryStream();
            var errors = git.StandardError.ReadToEndAsync();
            git.StandardOutput.BaseStream.CopyTo(output);
            git.WaitForExit();
            if (git.ExitCode != 0)
                throw new ArgumentException($"Cannot resolve {rev} beside {plugin.Path}. Specify a built DLL. {errors.Result.Trim()}");
            return output.ToArray();
        }
    }
}
