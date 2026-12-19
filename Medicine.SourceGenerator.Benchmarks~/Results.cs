using System.Text.Json;
using System.Text.Json.Serialization;

sealed record Job(string Response, string[] References, string Plugin, string Label, Options Options);
sealed record Prepared(InputSummary Input, string? EditFile, string? EditKind, string? EditedHash, string Fingerprint);
sealed record BuildResult(
    string Label, string Plugin, string Path, string Fingerprint,
    Sample? Initial, Sample? Warmup, Sample[] Samples,
    Dictionary<string, FileCount> Outputs, int Diagnostics, string[] Errors,
    int? Retained, int? Compilations, int VerifiedEdits, string[] Failures,
    Step[]? Steps, Allocation? Allocations)
{
    public int GeneratedFiles => Outputs.Values.Sum(x => x.Files);
    public double DriverMs => Results.Median(Samples.Select(x => x.DriverMs));
    public double GeneratorMs => Results.Median(Samples.Select(x => x.GeneratorMs));
    public double? AnalyzerMs => Samples[0].AnalyzerMs is null ? null : Results.Median(Samples.Select(x => x.AnalyzerMs!.Value));
}

sealed record Finished(BuildResult Build, Dictionary<string, Dictionary<string, string>>? Hashes);
sealed record Difference(string State, string File, string Kind, string? Detail);
sealed record Comparison(string Status, double? MedianDeltaMs, double? P25Ms, double? P75Ms, double? Percent);
sealed record AssemblyResult(
    string Name, string Response, InputSummary Input, string? EditFile, string? EditKind, string? EditedHash,
    BuildResult[] Builds, Comparison? Comparison, Comparison? AnalyzerComparison, Difference[] Differences);
sealed record Report(
    int Version, string Project, string Mode, string Compiler, string Roslyn, string Runtime, string Jit, AssemblyResult[] Assemblies);

static class Results
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string? Write<T>(T result, Options options)
    {
        if (options.Json)
            Console.WriteLine(JsonSerializer.Serialize(result, Json));
        return options.Json && options.Out is null ? null : Save(result, options.Out);
    }

    public static string Save<T>(T result, string? outputDirectory, string fileName = "result.json")
    {
        var path = outputDirectory is null
            ? Path.Combine(Path.GetTempPath(), $"sgbench-{Path.GetRandomFileName().Replace(".", "")}.json")
            : Path.Combine(Directory.CreateDirectory(outputDirectory).FullName, fileName);
        using var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(stream, result, Json);
        return path;
    }

    public static double Median(IEnumerable<double> values) => Quantile(values.Order().ToArray(), .5);

    static double Quantile(double[] sorted, double fraction)
    {
        double index = (sorted.Length - 1) * fraction;
        int left = (int)index;
        return sorted[left] + (sorted[(int)Math.Ceiling(index)] - sorted[left]) * (index - left);
    }

    public static bool Drifting(IEnumerable<double> times)
    {
        var recent = times.TakeLast(4).ToArray();
        if (recent.Length < 4)
            return false;
        double start = Median(recent[..2]);
        return Math.Abs(start - Median(recent[2..])) > Math.Max(.5, start * .25);
    }

    public static Comparison Compare(BuildResult[] builds, bool different, Func<Sample, double?> measure)
    {
        var before = builds[0];
        var after = builds[1];
        var a = before.Samples.Select(measure).ToArray();
        var b = after.Samples.Select(measure).ToArray();
        if (a[0] is null || b[0] is null)
            return new("not run in both builds", null, null, null, null);

        var pairs = a.Zip(b, (x, y) => y!.Value - x!.Value).ToArray();
        var sorted = pairs.Order().ToArray();
        double change = Quantile(sorted, .5);
        double p25 = Quantile(sorted, .25);
        double p75 = Quantile(sorted, .75);
        double baseline = Median(a.Select(x => x!.Value));
        var status = Verdict();
        double? percent = status is "faster" or "slower" && baseline >= 1 ? 100 * change / baseline : null;
        return new(status, change, p25, p75, percent);

        string Verdict()
        {
            if (different || before.Failures.Length + after.Failures.Length > 0)
                return "output mismatch";
            if (before.Fingerprint == after.Fingerprint)
                return "same build";
            if (pairs.Length < 4)
                return "too few pairs";

            // Check spread, drift, both orders and each edit direction before calling a change.
            int middle = pairs.Length / 2;
            if (Math.Abs(change) < Math.Max(.5, baseline * .1)
                || p75 - p25 >= Math.Abs(change)
                || Drifting(a.Select(x => x!.Value)) || Drifting(b.Select(x => x!.Value))
                || Median(pairs[..middle]) * Median(pairs[middle..]) <= 0
                || Median(pairs.Where((_, i) => i % 4 is 0 or 3)) * Median(pairs.Where((_, i) => i % 4 is 1 or 2)) <= 0
                || before.Initial is not null && Median(pairs.Where((_, i) => i % 2 is 0)) * Median(pairs.Where((_, i) => i % 2 is 1)) <= 0)
                return "inconclusive";
            return change < 0 ? "faster" : "slower";
        }
    }

    public static void Print(Report report, Options options, string saved)
    {
        var results = report.Assemblies;
        var project = Path.GetFileName(Path.TrimEndingDirectorySeparator(report.Project));
        var compiler = report.Roslyn.Split('-')[0];
        var plugin = results[0].Builds[^1].Plugin;
        int changed = results.Sum(x => x.Input.Newer);
        var scope = results.Length == 1 ? results[0].Name : $"{results.Length} assemblies";
        if (plugin.EndsWith(".SourceGenerator", StringComparison.Ordinal))
            plugin = plugin[..^".SourceGenerator".Length];
        Console.WriteLine($"{project}/{scope} {plugin} {report.Mode} Roslyn {compiler}");

        if (results.Length is 1 || options.Full)
            foreach (var result in results)
                PrintAssembly(result, options);
        else
        {
            int files = results.Sum(x => x.Builds[^1].GeneratedFiles);
            int differences = results.Sum(x => x.Differences.Length);
            var check = options.Baseline is null ? "" : differences > 0 ? $" · {differences} differences" : " · output matches";
            Console.WriteLine($"{files} files{check}");
            if (results.Any(x => x.Builds.Any(b => b.Outputs.Count > 0)))
                Overview("driver", b => b.DriverMs, x => x.Comparison);
            if (options.Analyzers is not null)
                Overview("analyzer", b => b.AnalyzerMs ?? 0, x => x.AnalyzerComparison);
        }

        if (changed > 0)
            Console.WriteLine($"{changed} newer than rsp");
        var problems = results.SelectMany(Issues).ToArray();
        foreach (var issue in problems.Take(options.Full ? problems.Length : 3))
            Console.WriteLine(issue);
        if (!options.Full && problems.Length > 3)
            Console.WriteLine($"+{problems.Length - 3} more issues");
        Console.WriteLine(saved);

        void Overview(string label, Func<BuildResult, double> time, Func<AssemblyResult, Comparison?> comparison)
        {
            var verdicts = results.Select(comparison).OfType<Comparison>().GroupBy(x => x.Status).Select(x => $"{x.Count()} {x.Key}");
            var slowest = results.OrderByDescending(x => time(x.Builds[^1])).Take(options.Top)
                .Select(x => $"{x.Name} {Times(x.Builds, time)}");
            Console.WriteLine($"{label} ms: {string.Join(", ", slowest)} {string.Join(", ", verdicts)}".TrimEnd());
        }
    }

    static IEnumerable<string> Issues(AssemblyResult result)
    {
        foreach (var warning in result.Input.Warnings)
            yield return $"{result.Name}: {warning}";
        foreach (var build in result.Builds)
        {
            foreach (var error in build.Errors.Concat(build.Failures))
                yield return $"{result.Name}/{build.Label}: {error}";
            if (build.Retained > 1)
                yield return $"{build.Label} retained {build.Retained - 1} extra";
        }
        foreach (var diff in result.Differences)
            yield return $"{result.Name} {diff.State}: {diff.Kind} {diff.File}" + (diff.Detail is null ? "" : $" · {diff.Detail}");
    }

    static void PrintAssembly(AssemblyResult result, Options options)
    {
        var builds = result.Builds;
        var current = builds[^1];
        var comparison = result.Comparison;
        var count = current.Warmup is null ? "single" : $"n={current.Samples.Length}";
        if (options.Full)
            Console.WriteLine($"{result.Name}: {result.Input.Sources} sources · {result.Response}");
        if (builds.Any(x => x.Outputs.Count > 0))
            Summary("driver", x => x.DriverMs, comparison);
        if (options.Analyzers is not null)
            Summary("analyzers", x => x.AnalyzerMs ?? 0, result.AnalyzerComparison);

        string check = builds.Length is 1 ? "" : result.Differences.Length is 0 ? " match" : $", {result.Differences.Length} differences";
        Console.WriteLine($"{current.GeneratedFiles} files, {current.Diagnostics} diagnostics{check}");
        if (result.EditFile is not null)
        {
            var live = string.Join("→", builds.Select(x => x.Retained).Distinct());
            Console.WriteLine($"{Path.GetFileName(result.EditFile)} {result.EditKind} ×{current.VerifiedEdits} verified, live {live}/{current.Compilations}");
        }

        if (options.Full)
        {
            foreach (var build in builds)
                Console.WriteLine($"{build.Label} {build.Fingerprint} · {build.Path}");
            Console.WriteLine($"API {Times(builds, x => Median(x.Samples.Select(s => s.ApiMs)))} ms · generators {Times(builds, x => x.GeneratorMs)} ms");
        }
        if (!options.Steps || options.Full)
            PrintRows("gen", x => x.Generators);
        if (options.Analyzers is not null)
            PrintRows("analyzer", x => x.Analyzers);

        foreach (var build in builds)
        {
            if (build.Allocations is { } a)
                Console.WriteLine($"{build.Label}: {a.Bytes} B · GC {a.Gen0}/{a.Gen1}/{a.Gen2}");
            if (build.Steps is not { } steps)
                continue;
            if (options.Full)
                foreach (var step in steps)
                    Console.WriteLine($"{build.Label} {step.Generator}.{step.Name} {step.Ms:F2} ms · {string.Join(" ", step.Items.Where(x => x.Value > 0).Select(x => $"{x.Key}:{x.Value}"))}");
            else if (ReferenceEquals(build, current) || comparison?.Status != "same build")
            {
                var prefix = builds.Length is 1 || comparison?.Status is "same build" ? "" : $"{build.Label} ";
                Console.WriteLine($"{prefix}steps ms: " + string.Join(", ", steps.Take(options.Top).Select(x => $"{StepName(x)} {x.Ms:0.#}")));
            }
        }

        static string StepName(Step step)
        {
            var name = step.Name.Replace("Attribute.", ".").Replace("Attribute:", ":");
            return name == step.Name ? $"{Short(step.Generator)}.{name}" : name;
        }

        void Summary(string label, Func<BuildResult, double> metric, Comparison? change)
        {
            var verdict = change is null ? "" : $" {change.Status}";
            if (change?.Percent is { } percent)
                verdict = $" {Math.Abs(percent):0}% {(percent < 0 ? "less" : "more")} time";
            Console.WriteLine($"{label} {Times(builds, metric)} ms {count}{verdict}");
            if (options.Full && change?.MedianDeltaMs is not null)
                Console.WriteLine($"Paired Δ {change.MedianDeltaMs:F1} ms · middle 50% {change.P25Ms:F1} to {change.P75Ms:F1}");
        }

        void PrintRows(string label, Func<Sample, Dictionary<string, double>?> get)
        {
            var names = builds.SelectMany(b => get(b.Samples[0])?.Keys.AsEnumerable() ?? []).Distinct();
            bool delta = builds.Length is 2 && !options.Full;
            var rows = names.Select(name =>
            {
                double Value(BuildResult b) => Median(b.Samples.Select(s => get(s)?.GetValueOrDefault(name) ?? 0));
                var difference = builds.Length is 1 ? Value(current) : Value(current) - Value(builds[0]);
                var times = delta ? difference.ToString("+0.#;-0.#;0") : Times(builds, Value);
                return (rank: Math.Abs(difference), text: $"{(options.Full ? name : Short(name))} {times}");
            }).OrderByDescending(x => x.rank).ToArray();
            if (rows.Length > 0)
                Console.WriteLine($"{label} {(delta ? "Δ" : "")}ms: " + string.Join(options.Full ? "\n  " : ", ", rows.Take(options.Full ? rows.Length : options.Top).Select(x => x.text)));
        }
    }

    public static string Short(string name)
    {
        foreach (var suffix in new[] { "SourceGenerator", "Generator", "Analyzer" })
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal) && name[^(suffix.Length + 1)] != '.')
                return name[..^suffix.Length];
        return name;
    }

    static string Times(BuildResult[] builds, Func<BuildResult, double> get)
        => string.Join("→", builds.Select(x => get(x).ToString("0.#")));
}
