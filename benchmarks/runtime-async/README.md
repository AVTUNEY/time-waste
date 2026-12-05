# Runtime async benchmarks (.NET 10 vs .NET 11)

Benchmarks behind the runtime async blog post. They compare three jobs:

| Job | Runtime | Our code compiled as |
|---|---|---|
| `net10-classic` (baseline) | .NET 10 | classic state machines |
| `net11-classic` | .NET 11 | classic state machines (the BCL underneath may already be runtime-async) |
| `net11-runtime-async` | .NET 11 | runtime async (`-p:BenchRuntimeAsync=true`) |

## Benchmarks

- `ChainBenchmarks` (Depth = 1, 5, 20)
  - `CompletedChain_Task` / `CompletedChain_ValueTask`: everything completes synchronously
  - `YieldAtBottom`: the bottom really suspends (`Task.Yield`)
  - `ExceptionThroughChain`: throw at the bottom, catch at the top
- `BclAsyncBenchmarks`: 3 levels of user code awaiting `MemoryStream.ReadAsync`, `SemaphoreSlim.WaitAsync`, `Channel.ReadAsync`

## Run

Needs the .NET 11 SDK. Once it's installed, `net11.0` is added to the target frameworks automatically.

```powershell
# 1. Check what each build actually compiled (state machine yes/no) + stack trace depth
dotnet run -c Release -f net10.0 -- --check
dotnet run -c Release -f net11.0 -- --check
dotnet run -c Release -f net11.0 -p:BenchRuntimeAsync=true -- --check

# 2. Full run, all three jobs (takes a while)
dotnet run -c Release -f net10.0 -- --filter "*"

# Only one class / with JIT disassembly
dotnet run -c Release -f net10.0 -- --filter "*ChainBenchmarks*"
dotnet run -c Release -f net10.0 -- --filter "*CompletedChain_Task*" --disasm

# Without the .NET 11 SDK (only the .NET 10 job)
dotnet run -c Release -f net10.0 -- --net10-only --filter "*"
```

Each job prints a line like
`// Runtime 11.0.x | build flag runtime-async=on | state machine emitted: NO (runtime async)`.
Check it before trusting the numbers. If `net11-runtime-async` still says `YES`, the compiler switch
in `RuntimeAsyncBench.csproj` (`<Features>runtime-async=on</Features>`) changed in the final .NET 11 release.

Results go to `BenchmarkDotNet.Artifacts/results/` (markdown tables ready for the post).

## JIT disassembly

BenchmarkDotNet 0.15.8's `--disasm` only works for .NET 10, so use the JIT's own output instead.
`--warm` runs the chains until they reach Tier-1, then exits. Build first: if you add `--no-build`
and `DOTNET_JitDisasm` is set during a build, the build processes print their own disassembly too.

```powershell
dotnet build -c Release; dotnet build -c Release -f net11.0 -p:BenchRuntimeAsync=true
$env:DOTNET_JitDisasm = "TaskChain MoveNext"; $env:DOTNET_JitDisasmDiffable = "1"
$env:DOTNET_JitStdOutFile = "$PWD\net11-runtime-async.asm"
dotnet run -c Release --no-build -f net11.0 -p:BenchRuntimeAsync=true -- --warm
Remove-Item Env:DOTNET_JitDisasm, Env:DOTNET_JitDisasmDiffable, Env:DOTNET_JitStdOutFile
```

Look for the `(Tier1)` listings of `ChainBenchmarks:TaskChain`. `0xD1FFAB1E` is a placeholder that `JitDisasmDiffable` puts in place of real addresses.
