using System.Reflection;
using Microsoft.CodeAnalysis;

static class Benchmarks
{
    public static int Run(UnityProject project, Options options)
    {
        using var plugins = new Plugins(project, options);
        if (options.Command is "list")
            return plugins.List();

        var workloads = plugins.Select().ToArray();
        var results = MeasureAll(project.Roslyn, workloads, options.Baseline is not null);
        var version = typeof(Compilation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        var report = new Report(1, project.Root, options.Command, project.Roslyn, version, Environment.Version.ToString(),
            options.Baseline is null ? "host" : "tiering disabled", results);
        var saved = Results.Write(report, options);
        if (!options.Json)
            Results.Print(report, options, saved!);
        return results.Any(x => x.Differences.Length > 0 || x.Builds.Any(b => b.Failures.Length > 0)) ? 1 : 0;
    }

    static AssemblyResult[] MeasureAll(string roslyn, Workload[] workloads, bool compare)
    {
        if (compare)
        {
            using var baseline = new Worker(roslyn);
            using var current = new Worker(roslyn);
            return workloads.Select(x => Measure(x, [baseline, current])).ToArray();
        }

        // A single build runs here so a profiler attached to the CLI sees the generator itself.
        var output = Console.Out;
        Console.SetOut(TextWriter.Null);
        try
        {
            return workloads.Select(x => Measure(x, [])).ToArray();
        }
        finally
        {
            Console.SetOut(output);
        }
    }

    static AssemblyResult Measure(Workload workload, Worker[] workers)
    {
        var options = workload.Options;
        bool edit = options.Command is "edit";
        bool paired = workers.Length is 2;
        int count = options.Count ?? (paired ? 13 : edit ? 6 : 4);
        int iterations = count + (edit ? 1 : 0);
        Job CreateJob(int i) => new(workload.Response, workload.References, workload.Builds[i].Path,
            i == workload.Builds.Length - 1 ? "current" : "baseline", options);

        if (!paired)
        {
            using var session = new Session(CreateJob(0));
            for (int i = 0; i < iterations; i++)
                session.Next();
            var info = session.Prepared;
            return new(workload.Name, workload.Response, info.Input, info.EditFile, info.EditKind, info.EditedHash,
                [session.Finish().Build], null, null, []);
        }

        var prepared = workers.Select((worker, i) => worker.Start(CreateJob(i))).ToArray();
        var input = prepared[^1];
        if (prepared.Any(x => x.Input.Fingerprint != input.Input.Fingerprint || x.EditedHash != input.EditedHash))
            throw new InvalidDataException($"Inputs changed while loading {workload.Name}. Retry with a stable project.");

        var pairs = new List<(double Before, double After)>();
        int start = edit ? 2 : 1;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            // AB, BA, BA, AB balances both ordering and edit/undo direction.
            bool reverse = (iteration - start) % 4 is 1 or 2;
            double first = workers[reverse ? 1 : 0].Next();
            double second = workers[reverse ? 0 : 1].Next();
            if (iteration < start)
                continue;

            pairs.Add(reverse ? (second, first) : (first, second));
            if (options.Count is null && options.Analyzers is null && pairs.Count is 4 or 8
                && StrongShift(pairs) && !Results.Drifting(pairs.Select(x => x.Before)) && !Results.Drifting(pairs.Select(x => x.After)))
                break;
        }

        var finished = workers.Select(x => x.Finish()).ToArray();
        var builds = finished.Select(x => x.Build).ToArray();
        var differences = Compare(finished[0].Hashes!, finished[1].Hashes!, workers);
        var comparison = builds.Any(b => b.Outputs.Count > 0)
            ? Results.Compare(builds, differences.Length > 0, s => s.Generators.Count > 0 ? s.DriverMs : null) : null;
        var analyzers = options.Analyzers is null ? null : Results.Compare(builds, differences.Length > 0, s => s.AnalyzerMs);
        return new(workload.Name, workload.Response, input.Input, input.EditFile, input.EditKind, input.EditedHash,
            builds, comparison, analyzers, differences);
    }

    static bool StrongShift(List<(double Before, double After)> pairs)
        => pairs.All(x => x.Before - x.After > Math.Max(5, x.Before * .50))
           || pairs.All(x => x.After - x.Before > Math.Max(5, x.Before * .50));

    static Difference[] Compare(Dictionary<string, Dictionary<string, string>> before,
        Dictionary<string, Dictionary<string, string>> after, Worker[] workers)
    {
        var differences = new List<Difference>();
        foreach (var (state, baseline) in before)
        {
            var current = after[state];
            foreach (var path in baseline.Keys.Union(current.Keys).Order(StringComparer.Ordinal))
            {
                if (!baseline.TryGetValue(path, out var old))
                    differences.Add(new(state, path, "added", null));
                else if (!current.TryGetValue(path, out var value))
                    differences.Add(new(state, path, "removed", null));
                else if (old != value)
                    differences.Add(new(state, path, "changed", differences.Count is 0
                        ? FirstDifference(workers[0].Read(state, path), workers[1].Read(state, path))
                        : null));
            }
        }
        return [.. differences];

        static string FirstDifference(string left, string right)
        {
            using var a = new StringReader(left);
            using var b = new StringReader(right);
            for (int line = 1; ; line++)
            {
                var old = a.ReadLine();
                var current = b.ReadLine();
                if (old != current)
                    return $"line {line}: {Short(old)} → {Short(current)}";
                if (old is null)
                    return "line endings differ";
            }

            static string Short(string? text) => text is null ? "<end>" : text.Length > 100 ? text[..100] + "…" : text;
        }
    }
}
