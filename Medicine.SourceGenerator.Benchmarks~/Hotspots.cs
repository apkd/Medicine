using System.Text.Json;
using System.Text.Json.Serialization;

static class Hotspots
{
    sealed record Trace(Shared Shared, Profile[] Profiles);
    sealed record Shared(Frame[] Frames);
    [method: JsonConstructor] readonly record struct Frame(string Name);
    [method: JsonConstructor] readonly record struct Profile(string Name, string Type, string Unit, Event[]? Events = null);
    [method: JsonConstructor] readonly record struct Event(char Type, int Frame, double At);
    sealed record ThreadTime(int Index, string Name, double SampledMs, double MatchedMs);

    public static int Run(string[] args)
    {
        var positional = new List<string>();
        string? thread = null, output = null;
        int? top = null;
        bool full = false, json = false;
        foreach (var arg in args)
        {
            switch (arg.Split('=', 2))
            {
                case ["--thread", var name] when thread is null && !string.IsNullOrWhiteSpace(name): thread = name; break;
                case ["--out", var path] when output is null && !string.IsNullOrWhiteSpace(path): output = path; break;
                case ["--top", var count] when top is null && int.TryParse(count, out int n) && n > 0: top = n; break;
                case ["--json"] when !json: json = true; break;
                case ["--full"] when !full: full = true; break;
                case [var key, ..] when key.StartsWith("--", StringComparison.Ordinal):
                    throw new ArgumentException($"Unknown, repeated or invalid hotspots option: {arg}");
                default: positional.Add(arg); break;
            }
        }

        if (positional.Count is < 1 or > 3)
            throw new ArgumentException("Expected hotspots <trace.speedscope.json> [frame filter] [caller filter].");
        if (output is not null && (File.Exists(output) || Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any()))
            throw new ArgumentException($"--out={output} must be a new or empty directory.");

        string trace = positional[0];
        string frameFilter = positional.ElementAtOrDefault(1) ?? "";
        string callerFilter = positional.ElementAtOrDefault(2) ?? "";
        var data = Read(trace);
        var symbols = data.Shared.Frames;
        var match = symbols.Select(f => f.Name.Contains(frameFilter, StringComparison.Ordinal)).ToArray();
        var caller = symbols.Select(f => f.Name.Contains(callerFilter, StringComparison.Ordinal)).ToArray();
        var inclusive = new double[symbols.Length];
        var depth = new int[symbols.Length];
        var threads = new List<ThreadTime>();
        bool byIndex = int.TryParse(thread, out int selected);
        foreach (var (index, profile) in data.Profiles.Index())
        {
            if (profile.Type != "evented")
                continue;
            if (thread is not null && (byIndex ? index != selected : !profile.Name.Contains(thread, StringComparison.Ordinal)))
                continue;

            var time = Measure(profile, index, match, caller, inclusive, depth);
            if (time.MatchedMs > 0)
                threads.Add(time);
        }

        if (threads.Count == 0)
            throw new ArgumentException("No sampled time matched the thread, frame and caller filters. Expected an evented Speedscope trace.");

        double sampledMs = threads.Sum(t => t.SampledMs), matchedMs = threads.Sum(t => t.MatchedMs);
        var frames = symbols.Index()
            .Where(x => inclusive[x.Index] > 0)
            .Select(x => new { x.Item.Name, InclusiveMs = inclusive[x.Index], PercentOfSampled = 100 * inclusive[x.Index] / sampledMs })
            .OrderByDescending(x => x.InclusiveMs)
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .ToArray();
        var report = new { trace, frameFilter, callerFilter, thread, sampledMs, matchedMs, threads, totalFrames = frames.Length, frames };
        string? saved = !json || output is not null ? Results.Save(report, output, "hotspots.json") : null;
        int limit = Math.Min(top ?? (json || full ? frames.Length : 3), frames.Length);
        if (json)
        {
            if (limit < frames.Length)
                report = report with { frames = frames[..limit] };
            Console.WriteLine(JsonSerializer.Serialize(report, Results.Json));
            return 0;
        }

        Console.WriteLine($"{matchedMs:G4}/{sampledMs:G4} sampled thread-ms · threads: {threads.Count} · top {limit}/{frames.Length} inclusive");
        if (full)
            foreach (var t in threads)
                Console.WriteLine($"  [{t.Index}] {t.Name}: {t.MatchedMs:G4} / {t.SampledMs:G4} ms");

        foreach (var (index, f) in frames.Take(limit).Index())
        {
            var label = full ? f.Name : ShortName(f.Name);
            Console.WriteLine($"#{index} {f.InclusiveMs:G4} ms {f.PercentOfSampled:F1}% {label}");
        }
        Console.WriteLine(saved);
        return 0;

        static string ShortName(string frame)
        {
            var name = frame[(frame.IndexOf('!') + 1)..];
            int parameters = name.IndexOf('(');
            if (parameters > 0)
                name = name[..parameters];
            int generic = name.IndexOf('`');
            int end = name.LastIndexOf(']');
            if (generic > 0 && end > generic)
                name = name[..generic] + "<…>" + name[(end + 1)..];
            int method = name.LastIndexOf('.');
            if (method > 0)
                name = name[(name.LastIndexOf('.', method - 1) + 1)..];
            return name.Length <= 92 ? name : "…" + name[^91..];
        }
    }

    static Trace Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            return JsonSerializer.Deserialize<Trace>(file, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                RespectNullableAnnotations = true,
                RespectRequiredConstructorParameters = true,
            }) ?? throw new ArgumentException("Expected a Speedscope trace, got null.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ArgumentException($"Cannot read Speedscope trace '{path}': {ex.Message}", ex);
        }
    }

    static ThreadTime Measure(Profile profile, int index, bool[] match, bool[] caller, double[] inclusive, int[] depth)
    {
        double scale = profile.Unit switch
        {
            "seconds" => 1000,
            "milliseconds" => 1,
            "microseconds" => 1e-3,
            "nanoseconds" => 1e-6,
            _ => throw new ArgumentException($"Unsupported Speedscope time unit '{profile.Unit}' on thread {index}."),
        };
        var stack = new Stack<(int Frame, double At)>();
        int callers = 0, matches = 0;
        double sampled = 0, matched = 0, previous = double.NegativeInfinity;
        foreach (var (type, frame, at) in profile.Events ?? throw new ArgumentException($"Missing events on thread {index}."))
        {
            if ((uint)frame >= match.Length || !double.IsFinite(at) || at < previous)
                throw new ArgumentException($"Invalid frame or timestamp on thread {index} at {at}.");
            previous = at;
            if (type == 'O')
            {
                stack.Push((frame, at));
                if (caller[frame])
                    callers++;
                if (callers > 0 && match[frame])
                {
                    depth[frame]++;
                    matches++;
                }
                continue;
            }

            if (type != 'C' || !stack.TryPop(out var open) || open.Frame != frame)
                throw new ArgumentException($"Invalid stack event on thread {index} at {at}.");

            double ms = (at - open.At) * scale;
            if (callers > 0 && match[frame])
            {
                // Outermost intervals count recursion once per frame, and overlapping matches once per thread.
                if (--depth[frame] == 0)
                    inclusive[frame] += ms;
                if (--matches == 0)
                    matched += ms;
            }
            if (caller[frame])
                callers--;
            if (stack.Count == 0)
                sampled += ms;
        }

        if (stack.Count != 0)
            throw new ArgumentException($"Unclosed frames on thread {index}.");
        return new(index, profile.Name, sampled, matched);
    }
}
