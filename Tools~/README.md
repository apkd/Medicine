# Generator benchmarks

`sgbench.dll` benchmarks Roslyn source generators and analyzers against a compiled Unity project. Requires the .NET 10 runtime (or the .NET 10 SDK when using `--roslyn=sdk`).

## Quick start

Run from your Unity project root:

```bash
bench=(Library/PackageCache/pl.apkd.medicine@*/Tools~/sgbench.dll)

dotnet "$bench" list
dotnet "$bench" compile
dotnet "$bench" edit --roslyn=sdk
```

For an embedded or local package, point `bench` to its path (for example `Packages/pl.apkd.medicine/Tools~/sgbench.dll`). On Windows, pass the DLL path directly to `dotnet`.

## Commands

Pass an optional Unity project path after any command to run from outside the project root.

| Command | Description |
|---|---|
| `list` | Lists available plugins and their generator/analyzer counts. Add `--plugin=NAME` to list individual types. |
| `compile` | Benchmarks fresh compilations. Add `--analyzers` or `--analyzers=Name,Other` to include single-threaded analyzer callbacks. |
| `edit` | Reuses one driver across repeated edit/undo cycles, checks generated output against fresh compilations, and reports retained compilations (`live 1/N`). |
| `hotspots` | Summarizes an evented Speedscope trace: `hotspots trace.speedscope.json [frame] [caller]`. |

## Targeting plugins and assemblies

By default, `sgbench` benchmarks the bundled Medicine generator on `Assembly-CSharp` using Unity's Bee compiler.

| Option | Description |
|---|---|
| `--plugin=NAME` | Benchmark a plugin referenced by the project. |
| `--plugin=PATH.dll` | Benchmark a specific DLL (place private dependencies beside it). |
| `--assembly=A,B` | Benchmark specific assemblies, or `--assembly='*'` for all assemblies using the plugin. |
| `--only=Track,Inject` | Run only the named generators or analyzers. |
| `--top=N` | Limit how many items appear in the summary. |
| `--roslyn=DIR` | Use the Roslyn compiler in `DIR` (must contain both CodeAnalysis DLLs). |
| `--roslyn=sdk` | Use the installed .NET SDK compiler. |

## Comparing builds

Use `--baseline` to run a paired comparison in separate processes with balanced ordering and tiered compilation disabled:

```bash
dotnet "$bench" compile --plugin=./candidate/Example.dll --baseline=project
dotnet "$bench" compile --plugin=Example --baseline=./before/Example.dll --analyzers
```

- `--baseline=project` compares against the build currently referenced by the Unity project.
- `--baseline=git:REV` loads the tracked plugin DLLs at Git revision `REV`.
- `--baseline=PATH.dll` compares against an explicit DLL.

Paired comparisons check drift, spread, and ordering, and omit a speed verdict when builds are identical, outputs differ, or measurements are unstable.

## Customizing edits

By default, `edit` toggles a comment in one source file in memory without modifying files on disk.

```bash
dotnet "$bench" edit --plugin=Example --edit=Feature.cs '--replace=int Size=>long Size' --expect-change
```

- `--edit=PATH` picks the target file by unique path suffix.
- `--replace=OLD=>NEW` replaces a single occurrence in that file.
- `--with=FILE` substitutes the target file with `FILE`.
- `--expect-change` fails the run if generated sources and diagnostics stay identical.

## Output, sampling, and profiling

Text mode prints the path to a temporary JSON file with full samples, assembly info, fingerprints, and diffs.

| Option | Description |
|---|---|
| `--json` | Print JSON output only. |
| `--full` | Print expanded text output. |
| `--out=DIR` | Save the report, generated sources, and diagnostics to an empty or new directory. |
| `--runs=N`, `--edits=N` | Override the default sample count (3 warm compilations, 5 warm edits, or up to 12 pairs). |
| `--steps` | Run an extra pass with Roslyn step tracking (averages per step, total item counts). |
| `--allocations` | Measure process-wide allocated bytes and GC counts in a separate pass. |

**Reading numbers:** `Driver` is Roslyn's `GetTimingInfo().ElapsedTime`, including initialization. Individual generator times omit some shared work, and neither includes parsing or the rest of the Unity build. `live 1/N` in `edit` means only the current compilation stayed alive after GC.

**Profiling:** Attach a profiler to a single-build command without `--baseline`. For Speedscope evented traces, summarize with `hotspots`:

```bash
dotnet "$bench" hotspots trace.speedscope.json [frame] [caller]
```

Use `--thread=INDEX` or a thread name substring to filter threads.

## Exit codes

| Code | Meaning |
|---|---|
| `0` | Completed |
| `1` | Output or edit verification mismatch |
| `2` | Invalid input |
| `3` | Execution failure |
