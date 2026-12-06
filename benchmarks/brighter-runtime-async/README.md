# Brighter on .NET 11 runtime async

These are the benchmarks behind the post on Brighter and runtime async. They compare three builds:

| Job | Runtime | Brighter compiled as |
|---|---|---|
| `net10-classic` (baseline) | .NET 10 | classic state machines |
| `net11-classic` | .NET 11 | classic state machines (`-p:BenchNet11=true`) |
| `net11-runtime-async` | .NET 11 | runtime async (`-p:BenchNet11=true -p:BenchRuntimeAsync=true`) |

## Benchmarks

- `CommandProcessorAsyncBenchmarks`, all in memory:
  - `Send_OneHandler`: `SendAsync` to one handler.
  - `Send_FiveDecorators`: `SendAsync` through five pass-through decorators.
  - `Publish_ThreeHandlers`: `PublishAsync` to three handlers.
  - `Post_ThroughOutbox`: `PostAsync` with an in-memory outbox and producer.
- `ConfigureAwaitBenchmarks`: a six-level chain comparing `await x`, `await x.ConfigureAwait(false)` and `await x.ConfigureAwait(someBool)`.

## Setup

The project has to live inside a Brighter checkout, because it compiles Brighter itself as runtime async.

1. Clone Brighter and copy this folder to `benchmarks/Paramore.Brighter.RuntimeAsync.Benchmarks/`.
2. Add these lines to the end of Brighter's `src/Directory.Build.props`, just before `</Project>`:

```xml
<!-- Local benchmarking only. -->
<PropertyGroup Condition="'$(BenchNet11)' == 'true'">
  <BrighterTargetFrameworks>net10.0;net11.0</BrighterTargetFrameworks>
  <!-- .NET 11 SDK: "package will not be pruned" for System.Diagnostics.DiagnosticSource -->
  <NoWarn>$(NoWarn);NU1510</NoWarn>
</PropertyGroup>
<PropertyGroup Condition="'$(BenchRuntimeAsync)' == 'true'">
  <OutputPath>bin\runtime-async\$(Configuration)\</OutputPath>
  <IntermediateOutputPath>obj\runtime-async\$(Configuration)\</IntermediateOutputPath>
</PropertyGroup>
<PropertyGroup Condition="'$(BenchRuntimeAsync)' == 'true' And '$(TargetFramework)' == 'net11.0'">
  <Features>$(Features);runtime-async=on</Features>
</PropertyGroup>
```

BenchmarkDotNet's version comes from Brighter's central package management (`Directory.Packages.props`). I used 0.15.8.

## Run

You need the .NET 10 and .NET 11 SDKs. Run these from the benchmark folder.

```powershell
# 1. Check how each build compiled Brighter (classic or runtime async) and that the pipelines run
dotnet run -c Release -f net10.0 -- --check
dotnet run -c Release -f net11.0 -p:BenchNet11=true -- --check
dotnet run -c Release -f net11.0 -p:BenchNet11=true -p:BenchRuntimeAsync=true -- --check

# 2. Full run, all three jobs
dotnet run -c Release -f net10.0 -- --filter "*"

# Only one class
dotnet run -c Release -f net10.0 -- --filter "*ConfigureAwaitBenchmarks*"
```

## The one-line change

The second Brighter run used this change in `src/Paramore.Brighter/RequestHandlerAsync.cs`, in `HandleAsync`:

Before:

```csharp
return await _successor.HandleAsync(command, cancellationToken).ConfigureAwait(ContinueOnCapturedContext);
```

After:

```csharp
return ContinueOnCapturedContext
    ? await _successor.HandleAsync(command, cancellationToken)
    : await _successor.HandleAsync(command, cancellationToken).ConfigureAwait(false);
```

The .NET 11 JIT only takes its runtime-async fast path when the `ConfigureAwait` argument is a literal `true` or `false` (see `impMatchTaskAwaitPattern` in `src/coreclr/jit/importer.cpp` in dotnet/runtime).

## My results

AMD Ryzen 7 7800X3D, Windows 11, x64, BenchmarkDotNet 0.15.8, .NET 10.0.12 and .NET 11.0.0.

| Scenario | .NET 10 | .NET 11 classic | .NET 11 runtime async |
|---|---:|---:|---:|
| `Send_OneHandler` | 545.8 ns | 525.7 ns | 510.6 ns |
| `Send_FiveDecorators` | 1,888.6 ns | 1,831.1 ns | 1,950.6 ns |
| `Publish_ThreeHandlers` | 3,077.8 ns | 2,838.4 ns | 2,764.6 ns |
| `Post_ThroughOutbox` | 11,114.9 ns | 10,914.3 ns | 10,340.5 ns |
| `Send_FiveDecorators`, with the change | 1,803.7 ns | 1,792.3 ns | 1,706.0 ns |

| `ConfigureAwaitBenchmarks` | .NET 10 | .NET 11 classic | .NET 11 runtime async |
|---|---:|---:|---:|
| `PlainAwait` | 49.26 ns / 504 B | 49.76 ns / 504 B | 24.05 ns / 72 B |
| `ConfigureAwait_ConstantFalse` | 52.27 ns / 504 B | 52.47 ns / 504 B | 24.10 ns / 72 B |
| `ConfigureAwait_FromField` | 57.23 ns / 504 B | 53.17 ns / 504 B | 56.98 ns / 504 B |
