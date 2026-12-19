using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

/// <summary>One process per build. Assembly load contexts alone still share the process-wide plugin list and JIT.</summary>
sealed class Worker : IDisposable
{
    readonly Process process;
    readonly Task<string> errors;

    public Worker(string roslyn)
    {
        process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, [Assembly.GetExecutingAssembly().Location, "--worker", roslyn])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // Alternating workers give the first process a head start on background JIT promotion.
            Environment = { ["DOTNET_TieredCompilation"] = "0" },
        })!;
        errors = process.StandardError.ReadToEndAsync();
    }

    public Prepared Start(Job job) => Request<Prepared>(JsonSerializer.Serialize(job, Results.Json));
    public double Next() => Request<double>("next");
    public Finished Finish() => Request<Finished>("finish");
    public string Read(string state, string path) => Request<string>(JsonSerializer.Serialize(new[] { state, path }));

    T Request<T>(string line)
    {
        process.StandardInput.WriteLine(line);
        string? reply;
        try
        {
            reply = process.StandardOutput.ReadLineAsync()
                .WaitAsync(TimeSpan.FromMinutes(line is "finish" ? 20 : 5))
                .GetAwaiter().GetResult();
        }
        catch (TimeoutException)
        {
            throw new TimeoutException("Timed out waiting for the plugin. Narrow the workload with --only or --assembly.");
        }
        if (reply is null)
            throw new InvalidOperationException($"Benchmark worker stopped: {errors.GetAwaiter().GetResult().Trim()}");
        if (reply.StartsWith('!'))
            throw reply[1] is '2' ? new ArgumentException(reply[2..]) : new InvalidOperationException(reply[2..]);
        return JsonSerializer.Deserialize<T>(reply, Results.Json)!;
    }

    public void Dispose()
    {
        process.StandardInput.Dispose();
        if (!process.WaitForExit(3000))
            process.Kill(entireProcessTree: true);
        process.Dispose();
    }

    public static int Run()
    {
        var channel = Console.Out;
        Console.SetOut(TextWriter.Null);
        Session? session = null;
        while (Console.ReadLine() is { } line)
        {
            try
            {
                if (line.StartsWith('{'))
                    session?.Dispose();
                object response = line switch
                {
                    "next" => session!.Next(),
                    "finish" => session!.Finish(),
                    ['[', ..] => session!.Read(JsonSerializer.Deserialize<string[]>(line)!),
                    _ => (session = new(JsonSerializer.Deserialize<Job>(line, Results.Json)!)).Prepared,
                };
                channel.WriteLine(JsonSerializer.Serialize(response, Results.Json));
            }
            catch (Exception error)
            {
                int code = error is ArgumentException or FileNotFoundException or InvalidDataException ? 2 : 3;
                channel.WriteLine($"!{code}{error.Message.ReplaceLineEndings(" ")}");
                return code;
            }
        }
        session?.Dispose();
        return 0;
    }
}
