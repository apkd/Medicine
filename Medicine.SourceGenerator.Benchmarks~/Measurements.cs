using System.Collections.Immutable;
using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

sealed record Sample(double DriverMs, double ApiMs, Dictionary<string, double> Generators, Dictionary<string, double>? Analyzers)
{
    public double GeneratorMs => Generators.Values.Sum();
    public double? AnalyzerMs => Analyzers?.Values.Sum();
}

sealed record Allocation(long Bytes, int Gen0, int Gen1, int Gen2)
{
    public static Allocation Read() => new(GC.GetTotalAllocatedBytes(true), GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));

    public static Allocation operator -(Allocation a, Allocation b)
        => new(a.Bytes - b.Bytes, a.Gen0 - b.Gen0, a.Gen1 - b.Gen1, a.Gen2 - b.Gen2);
}

sealed record Step(string Generator, string Name, double Ms, Dictionary<string, int> Items);

/// <summary>Tracked runs are separate: recording the graph itself can cost more than generation.</summary>
sealed class StepTimes
{
    readonly Dictionary<(string Generator, string Name), (double Ms, int[] Items)> totals = [];
    int runs;

    public void Add(GeneratorDriverRunResult result, PluginBuild build)
    {
        runs++;
        foreach (var generator in result.Results)
        foreach (var (name, steps) in generator.TrackedSteps)
        {
            var key = (build.Names[generator.Generator], name);
            if (!totals.TryGetValue(key, out var total))
                total = (0, new int[Enum.GetValues<IncrementalStepRunReason>().Length]);
            foreach (var step in steps)
            {
                total.Ms += step.ElapsedTime.TotalMilliseconds;
                foreach (var (_, reason) in step.Outputs)
                    total.Items[(int)reason]++;
            }

            totals[key] = total;
        }
    }

    public Step[] Summary()
        => totals.Select(x => new Step(x.Key.Generator, x.Key.Name, x.Value.Ms / runs,
                Enum.GetValues<IncrementalStepRunReason>().ToDictionary(reason => reason.ToString(), reason => x.Value.Items[(int)reason])))
            .OrderByDescending(x => x.Ms)
            .ToArray();
}

sealed class DriverRun(CompilerInputs inputs, PluginBuild build, Edit? edit, bool trackSteps = false, bool probe = false)
{
    Compilation? compilation;
    SyntaxTree? target;
    GeneratorDriver? driver;

    public GeneratorDriverRunResult Result => driver!.GetRunResult();
    public ImmutableArray<Diagnostic> AnalyzerDiagnostics { get; private set; } = [];
    public Allocation? Allocated { get; private set; }

    public Sample Next(int iteration, bool allocate = false)
    {
        if (edit is null || iteration is 0)
        {
            driver = null;
            compilation = null;
            AnalyzerDiagnostics = [];
            Collect();
            compilation = inputs.CreateCompilation();
            driver = inputs.CreateDriver(build, trackSteps, probe);
            if (edit is not null)
                target = compilation.SyntaxTrees.ElementAt(edit.Index);
        }
        else
        {
            var changed = target!.WithChangedText(iteration % 2 is 1 ? edit.Modified : edit.Original);
            compilation = compilation!.ReplaceSyntaxTree(target, changed);
            target = changed;
        }

        Compilation? output = null;
        var before = allocate ? Allocation.Read() : null;
        long start = Stopwatch.GetTimestamp();
        driver = edit is null
            ? driver!.RunGeneratorsAndUpdateCompilation(compilation, out output, out _)
            : driver!.RunGenerators(compilation);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (before is not null)
            Allocated = Allocation.Read() - before;

        Check(Result.Diagnostics);
        var timing = driver.GetTimingInfo();
        var times = timing.GeneratorTimes.Where(x => x.Generator != build.Observer)
            .ToDictionary(x => build.Names[x.Generator], x => x.ElapsedTime.TotalMilliseconds);
        return new(timing.ElapsedTime.TotalMilliseconds, elapsed, times, build.Analyzers.Length is 0 ? null : Analyze(output!));
    }

    public GeneratorDriverRunResult Fresh(PluginBuild reference)
    {
        var result = inputs.CreateDriver(reference).RunGenerators(compilation!).GetRunResult();
        Check(result.Diagnostics);
        return result;
    }

    Dictionary<string, double> Analyze(Compilation output)
    {
        var analysis = output.WithAnalyzers([.. build.Analyzers],
            new CompilationWithAnalyzersOptions(new(inputs.AdditionalTexts, inputs.Options), null, concurrentAnalysis: false, logAnalyzerExecutionTime: true));
        AnalyzerDiagnostics = analysis.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult();
        Check(AnalyzerDiagnostics);
        return build.Analyzers.ToDictionary(x => build.AnalyzerNames[x],
            x => analysis.GetAnalyzerTelemetryInfoAsync(x, default).GetAwaiter().GetResult().ExecutionTime.TotalMilliseconds);
    }

    void Check(ImmutableArray<Diagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
            if (CompilerInputs.ExceptionIds.Contains(diagnostic.Id))
                throw new InvalidOperationException($"{build.Label}: {diagnostic.ToString().Split('\n')[0]}");
    }

    public static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
