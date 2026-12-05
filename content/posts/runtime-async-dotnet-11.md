---
title: "Async Without the State Machine: I Measured .NET 11 Runtime Async Myself"
date: 2026-12-06T03:40:00+04:00
draft: false
type: "post"
tags: ["dotnet", "csharp", "performance", "async", "jit", "assembly", "benchmarks", "dotnet11"]
description: "Everyone shared the same runtime async numbers after .NET 11 shipped, so I measured it myself: BenchmarkDotNet, the JIT's own assembly output, and two community claims put to the test."
image: "/images/runtime-async-benchmarks.png"
---

After .NET 11 shipped, the same few numbers kept showing up in my feed. Async is 3x faster. Zero allocations. Stack traces went from 17 frames to 5.

I don't like repeating numbers I haven't seen with my own eyes. Not because I think people are lying, but because a benchmark always depends on what exactly you measured, on which build, and on which machine. When I wrote about `sealed`, I didn't trust the "it's faster" argument until I saw the assembly. This time I wanted to do the same thing with runtime async.

So I sat down with BenchmarkDotNet and the JIT's disassembly output. Some claims held up very well. Some didn't. And there was one result I honestly didn't expect at all.

First, a little background. Since `async`/`await` arrived in C# 5, async has been a compiler feature. When you write an `async` method, the C# compiler rewrites it into a state machine: a hidden struct that remembers where you stopped, and a `MoveNext` method that continues from there every time an awaited task completes. The runtime knows nothing about any of this. For the runtime it's just regular code calling regular methods.

Runtime async changes who does the job. The compiler stops generating the state machine and marks the method as async instead. The runtime and the JIT then handle suspending and resuming themselves. On paper that sounds like a small internal change. In the assembly it turns out to be a completely different picture.

## How I tested it

Three builds of exactly the same code:

| Job | Runtime | Our code compiled as |
|---|---|---|
| `net10-classic` (baseline) | .NET 10.0.12 | classic compiler-generated state machines |
| `net11-classic` | .NET 11.0.0 | classic state machines (same code, new runtime) |
| `net11-runtime-async` | .NET 11.0.0 | runtime async (`<Features>runtime-async=on</Features>`) |

Runtime async is opt-in in .NET 11. A normal `net11.0` build still produces state machines. You turn it on in the project file:

```xml
<PropertyGroup>
  <Features>$(Features);runtime-async=on</Features>
</PropertyGroup>
```

To be sure the builds really differ, I checked with reflection: the classic builds have `[AsyncStateMachine]` on the method, and the runtime-async build doesn't. Its method implementation flags are `0x2008`, which is `NoInlining` (`0x8`) plus the new `Async` flag (`0x2000`).

The code under test is intentionally boring, a recursive async chain:

```csharp
[MethodImpl(MethodImplOptions.NoInlining)]
static async Task<int> TaskChain(int depth)
    => depth == 0 ? 1000 : await TaskChain(depth - 1) + 1;
```

It returns 1000 and not 0 because .NET caches completed `Task<int>` objects for small values, and that cache would hide the allocations. You'll actually see that cache in the assembly later.

Machine: AMD Ryzen 7 7800X3D, Windows 11, x64, BenchmarkDotNet 0.15.8, .NET SDK 11.0.100.

All the benchmark code is [on GitHub](https://github.com/AVTUNEY/time-waste/tree/master/benchmarks/runtime-async) if you want to run it on your own machine. Please do, especially on ARM64.

## Case 1: nothing actually waits

This is the most common case in real code: the method is async, but the result is already there (cache hit, buffered data, uncontended lock).

| Depth | .NET 10 | .NET 11 classic | .NET 11 runtime async | Memory (.NET 10) | Memory (runtime async) |
|---|---:|---:|---:|---:|---:|
| 1 | 14.12 ns | 14.79 ns | **12.92 ns** | 144 B | 72 B |
| 5 | 45.27 ns | 46.50 ns | **23.43 ns** | 432 B | 72 B |
| 20 | 196.96 ns | 211.07 ns | **69.60 ns** | 1,512 B | 72 B |

With `ValueTask<int>` instead of `Task<int>` the picture is the same: at depth 20 it went from 223.32 ns down to 71.73 ns.

The allocation column is the interesting part. With classic async, every level allocates its own `Task<int>` (72 B each). With runtime async it stays at **72 B no matter how deep the chain is**. That one allocation is the `Task` that has to be handed back to BenchmarkDotNet's own code at the top, which isn't runtime async. Inside the chain, nothing gets allocated.

Honestly, this was the part that made me smile. If you read my [Span post](/posts/my-recent-span-obsession/), you know I'm a little obsessed with allocations. For years the advice was "use `ValueTask` on hot paths, pool your objects, be careful with async in tight loops." And here the runtime just removes the allocations for you, with one line in the project file. **The deeper your async call chain, the more you get back.**

## Looking at the assembly

Numbers are nice, but numbers alone never satisfy me. I wanted to see *why* the allocations disappear. Same as with `sealed`: if you want to understand what really happens, look at what the JIT produces.

I used the JIT's own output (`DOTNET_JitDisasm`) after warming the methods up to Tier-1, so this is the same optimized code the benchmarks ran. (`0xD1FFAB1E` is a placeholder the JIT puts in place of real addresses when `DOTNET_JitDisasmDiffable=1` is set.)

**Classic async on .NET 10** produces *two* methods. The first is a 365-byte stub, `TaskChain(int):Task<int>`, which creates the state machine and calls `MoveNext`. The second is a 382-byte `MoveNext`, where the actual work happens:

```asm
; <TaskChain>d__6:MoveNext() (Tier1), shortened
       lea      ecx, [rax-0x01]
       call     [ChainBenchmarks:TaskChain(int):System.Threading.Tasks.Task`1[int]]
       ...
       test     dword ptr [rcx+0x34], 0xD1FFAB1E   ; is the returned Task completed? (m_stateFlags)
       ...
       mov      ebx, dword ptr [rdx+0x38]          ; read its m_result
       inc      ebx                                ; + 1
       ...
       lea      ecx, [rbx+0x01]
       cmp      ecx, 10                            ; small result? use the cached Task
       jb       SHORT G_M000_IG16
       mov      rcx, 0xD1FFAB1E
       call     CORINFO_HELP_NEWSFAST              ; otherwise allocate a new Task<int>
       ...
       mov      dword ptr [rdx+0x38], ebx          ; and store the result in it
```

Every level calls the next one, gets back a **`Task<int>` object from the heap**, checks whether it's completed, reads the result out of it, and then allocates a *new* `Task<int>` for its own caller. There's that 72 B per level. You can also see the small-value cache (`cmp ecx, 10`) I mentioned earlier.

**Runtime async on .NET 11** produces *one* method, 360 bytes, and look at its signature:

```asm
; Assembly listing for method ChainBenchmarks:TaskChain(int):int (Tier1)
; async
```

It returns `int`, not `Task<int>`. Here's the core of it:

```asm
       test     ebx, ebx                           ; depth == 0 ?
       je       SHORT G_M000_IG07
       lea      edx, [rbx-0x01]                    ; depth - 1
       xor      rcx, rcx                           ; hidden continuation argument = null
       call     [ChainBenchmarks:TaskChain(int):int]
       test     rcx, rcx                           ; did the callee suspend?
       jne      SHORT G_M000_IG16                  ; only then: slow path
       lea      ebx, [rax+0x01]                    ; result + 1, straight from a register
       ...
G_M000_IG16:
       call     [CORINFO_HELP_ALLOC_CONTINUATION]  ; allocate ONLY when actually suspending
       ...
       call     [System.Runtime.CompilerServices.AsyncHelpers:FinishSuspensionWithContinuationContext(...)]
```

The result comes back in `eax`, like a normal synchronous function. There's no `Task` object anywhere on the fast path. The method gets a hidden argument (`rcx`) for a continuation, and after every call it checks one register: if the callee didn't suspend, it just keeps going. Memory is allocated only when the code really has to wait (`CORINFO_HELP_ALLOC_CONTINUATION`). Resuming also enters this same method, with a non-null continuation, so there's no separate `MoveNext` at all.

What runtime async *doesn't* remove: both versions still read thread-local storage to save and restore `ExecutionContext` and `SynchronizationContext` around the call. That fixed cost is why depth 1 only improved from 14.1 to 12.9 ns. The win grows with depth because the per-level `Task` overhead disappears, but the bookkeeping stays.

If I had to put the whole difference into one sentence: **in classic async, every result travels through an object on the heap. In runtime async, it travels through a register.** Everything else in this article is a consequence of that.

## Case 2: exceptions

An exception thrown at the bottom of the chain and caught at the top:

| Depth | .NET 10 | .NET 11 classic | .NET 11 runtime async | Memory (.NET 10) | Memory (runtime async) |
|---|---:|---:|---:|---:|---:|
| 1 | 4,131 ns | 3,699 ns | **1,571 ns** | 1,712 B | 488 B |
| 5 | 10,477 ns | 10,386 ns | **3,023 ns** | 6,656 B | 784 B |
| 20 | 34,739 ns | 34,515 ns | **8,650 ns** | 40,104 B | 2,400 B |

This is the biggest win in the whole run: **4x faster and 17x less memory** at depth 20. With classic async, every level catches the exception in its `MoveNext`, stores it in its `Task` (`SetException`, which you can see at the end of the classic `MoveNext` listing), and the next level up throws it again. The allocation numbers suggest runtime async skips most of that work, but I haven't traced the exact path yet.

I know, "exceptions should be exceptional." But let's be honest about real backend code. `OperationCanceledException` every time a client disconnects or a request times out. Validation exceptions thrown from five layers deep. Retry policies that catch, wait, and try again. In a busy service these aren't rare at all, and every one of them used to travel through every async layer, allocating along the way.

## Case 3: when the code really suspends

`Task.Yield()` at the bottom, so the chain really has to suspend and resume:

| Depth | .NET 10 | .NET 11 classic | .NET 11 runtime async |
|---|---:|---:|---:|
| 1 | 464.8 ns | **326.3 ns** | 410.8 ns |
| 5 | 591.2 ns | **514.5 ns** | 564.9 ns |
| 20 | 1,455.2 ns | 1,298.8 ns | **1,037.0 ns** |

This one surprised me. At depth 1 and 5, runtime async is **slower** than classic code on the same .NET 11 runtime (at depth 1: 411 vs 326 ns, and 256 B vs 208 B allocated). Only at depth 20 does it win. When code really suspends, runtime async has a higher fixed cost but a lower cost per level, and the break-even point here is somewhere between 5 and 20 levels.

Also notice that .NET 11 made *classic* suspension 11 to 30% faster on its own, without any opt-in.

Should you worry about this? Probably not. Most awaits that really suspend are I/O: a database call, an HTTP request, a file read. Next to a network round trip, 85 nanoseconds simply doesn't exist. But it's a good reminder that "runtime async is faster" isn't one universal truth. It's faster at specific things, and you only find out which ones by measuring.

## Case 4: user code on top of the framework

Three levels of my own async methods awaiting real framework APIs, all completing immediately:

| Benchmark | .NET 10 | .NET 11 classic | .NET 11 runtime async | Memory (.NET 10) | Memory (runtime async) |
|---|---:|---:|---:|---:|---:|
| `MemoryStream.ReadAsync` | 79.94 ns | 81.88 ns | **55.51 ns** | 288 B | 72 B |
| `SemaphoreSlim.WaitAsync` | 47.79 ns | 44.89 ns | **29.08 ns** | 288 B | 72 B |
| `Channel.ReadAsync` | 54.79 ns | 51.20 ns | **32.58 ns** | 288 B | 72 B |

30 to 40% faster and 75% less allocation, from a single project setting.

## Checking two claims from the community

**"Stack traces go from 17 frames to 5."** This one comes from [frank chu's post](https://dev.to/frankchu/5-frames-32x-faster-i-measured-net-11-runtime-async-4k73), and it holds up. I captured a live stack trace inside three nested async methods (the same scenario as the .NET docs sample):

| Build | Frames |
|---|---:|
| .NET 10 classic | 18 |
| .NET 11 classic | 18 |
| .NET 11 runtime async | **6** |

With classic async, every level adds `MoveNext`, `AsyncMethodBuilderCore.Start` and `AsyncTaskMethodBuilder.Start` frames. With runtime async those are simply gone, and you see the real call chain: `LiveInner`, `LiveMiddle`, `LiveOuter`. My numbers are one frame higher than theirs only because my test is called from one more method.

One detail I noticed along the way: *exception* stack traces didn't change. An exception through a 10-level chain showed 12 frames in every build, because .NET already hides the async plumbing from exception stack traces. So the improvement is real for live stack traces (profilers, debuggers, `Environment.StackTrace`), not for what you see in your error logs.

**"Classic async code gets slower on .NET 11."** The [fluxzy blog measured](https://www.fluxzy.io/resources/blogs/net11-runtime-async-real-codebase) their real proxy codebase and a lab benchmark (a channel ping-pong, 12 levels deep, really suspending). They found classic code on .NET 11 slower than on .NET 10 (1.18 vs 1.42 M msg/s) and allocating about 29% more.

I couldn't reproduce that with my benchmarks. On .NET 11, unchanged classic code was:
- 3 to 7% slower for immediately-completing `Task` chains. That's small, but consistent at every depth;
- the same or faster everywhere else, including suspension (11 to 30% faster);
- identical in allocations in every benchmark.

But this isn't a fair fight, and I want to be clear about that. They measured preview 6, I measured the final release. Their workload suspends constantly through channels across many concurrent pairs, mine yields once at the bottom of a single chain. Both results can be true at the same time. Their conclusion, that if you move to .NET 11 you should turn runtime async on and not stop halfway, matches what my numbers say anyway.

## So, would I turn it on?

For new code on .NET 11: yes, I would. The common case (things that complete immediately) gets 2 to 3x faster in deep chains, exceptions get 4x cheaper, allocations basically disappear, and stack traces finally show the real call chain. The one place it lost was shallow chains that really suspend, and that's exactly where I/O latency hides the difference anyway.

For an existing production service, I'd do what I did here: put it behind a project setting, run your own benchmarks and load tests, and compare. Don't do it because of my numbers or anyone else's.

Chess has a simple rule for this: don't play a move just because a strong player played it. Calculate it yourself. Benchmarks work the same way.

What I like most about this feature is not even the speed. For fourteen years, since C# 5, the compiler had to fake async because the runtime didn't understand it. Now the runtime finally does. It feels like async in .NET is finally being done the way it should have been from the beginning.

*Thank you if you read this until the end. If you run the benchmarks on your machine, especially on ARM64, I'd really like to see your numbers.*
