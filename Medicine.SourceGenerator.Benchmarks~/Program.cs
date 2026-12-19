using System.Runtime.Loader;
using System.Text.Json;

const string usage = """
    sgbench list|compile|edit [unity-project] [options]   (default: current directory)
    sgbench hotspots TRACE.speedscope.json [frame] [caller] [--thread=ID|NAME]

    list                  discover plugins; add --plugin=NAME for generator and analyzer names
    compile               fresh drivers; --analyzers[=NAME,...] includes analyzer costs
    edit                  reuse a driver; check retention, change and undo against fresh output

    --plugin=NAME|DLL     project plugin (default Medicine) or explicit build
    --assembly=NAME,...   default Assembly-CSharp; '*' selects assemblies using this plugin
    --baseline=project|DLL|git:REV   compare outputs and run paired measurements
    --only=NAME,...       run only these generators; --top=N limits display instead
    --roslyn=DIR|sdk      default: compiler from Unity's last Bee build
    --runs=N / --edits=N  override automatic sampling (includes first warm-up)
    --edit=PATH           edit a file by unique suffix; default toggles an unrelated comment
    --replace=OLD=>NEW    replace unique text in memory; quote this option in a shell
    --with=FILE           use a replacement file instead; --expect-change requires output to change
    --steps               separate tracked pass for incremental steps
    --allocations         separate pass measuring driver allocations and GC counts
    --full / --json       detailed text or complete machine-readable results
    --out=DIR             save JSON and source snapshots in an empty directory

    Exit: 0 complete, 1 output mismatch, 2 invalid request, 3 execution failure.
    """;

try
{
    if (args is [] or ["help", ..] || args.Any(x => x is "--help" or "-h"))
    {
        Console.WriteLine(usage);
        return 0;
    }

    if (args is ["hotspots", .. var trace])
        return Hotspots.Run(trace);

    if (args is ["--worker", var directory])
    {
        UseCompiler(directory);
        return Worker.Run();
    }

    var options = Options.Parse(args);
    var project = UnityProject.Open(options.Project, options.Roslyn);
    UseCompiler(project.Roslyn);
    return Benchmarks.Run(project, options);
}
catch (Exception error)
{
    int code = error is ArgumentException or DirectoryNotFoundException or FileNotFoundException or InvalidDataException ? 2 : 3;
    if (args.Contains("--json"))
        Console.WriteLine(JsonSerializer.Serialize(new { error = error.Message, code }, Results.Json));
    else
        Console.Error.WriteLine($"sgbench: {(args.Contains("--full") ? error : error.Message)}");
    return code;
}

static void UseCompiler(string directory)
    => AssemblyLoadContext.Default.Resolving += (context, name) =>
    {
        var path = Path.Combine(directory, $"{name.Name}.dll");
        return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
    };

sealed record Options
{
    public required string Command { get; init; }
    public required string Project { get; init; }
    public string? Plugin { get; init; }
    public string? Baseline { get; init; }
    public string[]? Assemblies { get; init; }
    public HashSet<string>? Only { get; init; }
    public HashSet<string>? Analyzers { get; init; }
    public string? Roslyn { get; init; }
    public int? Count { get; init; }
    public string? EditFile { get; init; }
    public string? Replace { get; init; }
    public string? With { get; init; }
    public bool ExpectChange { get; init; }
    public bool Steps { get; init; }
    public bool Allocations { get; init; }
    public bool Full { get; init; }
    public bool Json { get; init; }
    public int Top { get; init; }
    public string? Out { get; init; }

    public static Options Parse(string[] args)
    {
        if (args[0] is not ("list" or "compile" or "edit"))
            throw new ArgumentException($"Unknown command '{args[0]}'. Use list, compile, edit or hotspots.");

        var command = args[0];
        var values = new Dictionary<string, string?>();
        string? project = null;
        foreach (var arg in args.Skip(1))
        {
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                if (project is not null)
                    throw new ArgumentException($"Unexpected '{arg}'. Use --option=value.");
                project = arg;
                continue;
            }

            var parts = arg[2..].Split('=', 2);
            var key = parts[0] is "generator" ? "plugin" : parts[0];
            if (parts is ["generator", { Length: > 0 } source] && !File.Exists(source) && !Directory.Exists(source)
                && !source.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !source.StartsWith("git:", StringComparison.Ordinal))
                parts[1] = "git:" + source;
            if (!values.TryAdd(key, parts.ElementAtOrDefault(1)))
                throw new ArgumentException($"Duplicate --{key}.");
        }

        bool run = command is not "list";
        bool edit = command is "edit";
        var options = new Options
        {
            Command = command,
            Project = Path.GetFullPath(project ?? "."),
            Plugin = Value("plugin"),
            Baseline = run ? Value("baseline") : null,
            Assemblies = Value("assembly") is { } assemblies ? Names(assemblies) : null,
            Only = run && Value("only") is { } only ? [.. Names(only)] : null,
            Roslyn = Value("roslyn"),
            Count = run ? Number(edit ? "edits" : "runs") : null,
            EditFile = edit ? Value("edit") : null,
            Replace = edit ? Value("replace") : null,
            With = edit ? Value("with") : null,
            ExpectChange = edit && Flag("expect-change"),
            Steps = run && Flag("steps"),
            Allocations = run && Flag("allocations"),
            Analyzers = command is "compile" && values.Remove("analyzers", out var analyzers)
                ? analyzers is null ? [] : [.. Names(analyzers)]
                : null,
            Full = Flag("full"),
            Json = Flag("json"),
            Top = Number("top") ?? 3,
            Out = Value("out") is { } path ? Path.GetFullPath(path) : null,
        };

        if (values.Count > 0)
            throw new ArgumentException($"Unknown option --{values.First().Key} for {command}. See --help.");
        if (options.With is not null && options.Replace is not null)
            throw new ArgumentException("Choose --replace or --with.");
        if (options.EditFile is null && (options.With is not null || options.Replace is not null))
            throw new ArgumentException("Specify --edit=PATH for a replacement.");
        if (options.Out is { } output && (File.Exists(output) || Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any()))
            throw new ArgumentException($"Use a new or empty --out directory: {output}");

        return options;

        string? Value(string name)
            => values.Remove(name, out var value)
                ? !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException($"Use --{name}=VALUE.")
                : null;

        bool Flag(string name)
        {
            bool present = values.Remove(name, out var value);
            if (value is not null)
                throw new ArgumentException($"Use --{name} without a value.");
            return present;
        }

        int? Number(string name)
            => Value(name) is { } value
                ? int.TryParse(value, out var n) && n > 0 ? n : throw new ArgumentException($"--{name} must be a positive integer.")
                : null;

        static string[] Names(string value)
        {
            var names = value.Split(',', StringSplitOptions.TrimEntries);
            if (names.Contains(""))
                throw new ArgumentException("Use comma-separated names without empty entries.");
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }
}
