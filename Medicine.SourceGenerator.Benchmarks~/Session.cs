using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

sealed class Session : IDisposable
{
    readonly Job job;
    readonly CompilerInputs inputs;
    readonly PluginBuild build;
    readonly Edit? edit;
    readonly List<Sample> samples = [];
    readonly Dictionary<string, Snapshot> snapshots = [];
    readonly List<string> failures = [];
    DriverRun? timed;

    public Prepared Prepared { get; }

    public Session(Job job)
    {
        this.job = job;
        inputs = new(job.Options.Project, job.Response);
        if (job.Options.Command is "edit")
            edit = inputs.CreateEdit(job.Options);

        var fingerprint = PluginInfo.Fingerprint(job.Plugin, job.References);
        build = PluginBuild.Load(job.Label, job.Plugin, job.References, job.Options);
        Prepared = new(inputs.Summary, edit?.Path, edit?.Kind,
            edit is null ? null : Convert.ToHexString(edit.Modified.GetChecksum().AsSpan()), fingerprint);
        timed = new(inputs, build, edit);
    }

    public double Next()
    {
        var sample = timed!.Next(samples.Count);
        samples.Add(sample);
        return sample.DriverMs;
    }

    public Finished Finish()
    {
        var options = job.Options;
        var last = new Snapshot(build, timed!.Result, timed.AnalyzerDiagnostics, options.Analyzers is not null);
        timed = null;
        int? retained = null;
        if (edit is null)
            snapshots.Add("compile", last);
        else
        {
            var verified = VerifyEdits(last);
            DriverRun.Collect();
            retained = build.Probe.Seen.Count(x => x.TryGetTarget(out _));
            GC.KeepAlive(verified);
        }

        if (options.Out is { } output)
        {
            var directory = Path.Combine(output, job.Label, Path.GetFileNameWithoutExtension(job.Response));
            last.Write(directory);
            if (edit is not null)
                foreach (var (state, snapshot) in snapshots)
                    snapshot.Write(Path.Combine(directory, "edits", state));
        }

        var initial = edit is null ? null : samples[0];
        int start = edit is null ? 0 : 1;
        var warmup = samples.Count > start + 1 ? samples[start++] : null;
        var result = new BuildResult(job.Label, Path.GetFileNameWithoutExtension(job.Plugin), job.Plugin, Prepared.Fingerprint,
            initial, warmup, [.. samples.Skip(start)], last.Counts, last.Diagnostics, last.Errors,
            retained, edit is null ? null : build.Probe.Seen.Count, edit is null ? 0 : samples.Count - 1, [.. failures],
            options.Steps ? Track() : null, options.Allocations ? MeasureAllocation() : null);
        return new(result, options.Baseline is null ? null : snapshots.ToDictionary(x => x.Key, x => x.Value.Hashes()));
    }

    public string Read(string[] key) => snapshots[key[0]].Read(key[1]);

    public void Dispose() => build.Dispose();

    // Leave the replay's stack frame before collecting. Only the final driver should keep a compilation alive.
    [MethodImpl(MethodImplOptions.NoInlining)]
    DriverRun VerifyEdits(Snapshot last)
    {
        var replay = new DriverRun(inputs, build, edit, probe: true);
        for (int i = 0; i < samples.Count; i++)
        {
            replay.Next(i);
            var state = i % 2 is 0 ? "original" : "changed";
            var actual = new Snapshot(build, replay.Result, [], false);
            if (!snapshots.TryGetValue(state, out var expected))
            {
                using var reference = PluginBuild.Load(job.Label, job.Plugin, job.References, job.Options);
                expected = new Snapshot(reference, replay.Fresh(reference), [], false);
                snapshots.Add(state, expected);
            }

            if (expected.Difference(actual) is { } mismatch)
                failures.Add($"edit {i}: reused driver differs from fresh output in {mismatch}");
            if (i == samples.Count - 1 && expected.Difference(last) is { } different)
                failures.Add($"timed and fresh output differ in {different}");
        }

        if (job.Options.ExpectChange && snapshots["original"].Difference(snapshots["changed"]) is null)
            failures.Add("The edit did not change generated output or diagnostics.");
        return replay;
    }

    Step[] Track()
    {
        var steps = new StepTimes();
        var run = new DriverRun(inputs, build, edit, trackSteps: true);
        int count = edit is null ? 1 : samples.Count;
        for (int i = 0; i < count; i++)
        {
            run.Next(i);
            if (edit is null || i > 0 && (i > 1 || count is 2))
                steps.Add(run.Result, build);
        }
        return steps.Summary();
    }

    Allocation MeasureAllocation()
    {
        var run = new DriverRun(inputs, build, edit);
        if (edit is not null)
            run.Next(0);
        run.Next(edit is null ? 0 : 1, allocate: true);
        return run.Allocated!;
    }
}
