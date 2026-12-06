---
title: "I Compiled Brighter with .NET 11 Runtime Async. One ConfigureAwait Habit Decided Everything."
date: 2026-12-06T13:40:00+04:00
draft: false
type: "post"
tags: ["dotnet", "csharp", "performance", "async", "jit", "benchmarks", "dotnet11", "brighter"]
description: "Microbenchmarks say runtime async is 2-3x faster. So I compiled a real library, Brighter, with it and measured. The gains were small, one pipeline got slower, and the reason was a single ConfigureAwait pattern that a lot of libraries use."
image: "/images/brighter-runtime-async-configureawait.png"
---

In my [last post](/posts/runtime-async-dotnet-11/) I measured .NET 11 runtime async on a recursive async chain. Deep chains got 2 to 3x faster, and allocations stayed at 72 B no matter how deep the chain went.

But that was a benchmark made to show exactly that. A chain of methods that do nothing except await each other. Real code doesn't look like that. So the honest next question was: what happens with a real library?

I picked [Brighter](https://github.com/BrighterCommand/Brighter), because I've been contributing to it for a while and I know its async paths quite well. It's a command processor and messaging library: you send a command, it builds a pipeline of handlers (logging, retries, inbox, your own decorators), and every step in that pipeline is an `async` method awaiting the next one. On paper that's the perfect shape for runtime async.

{{< figure src="/images/brighter-logo.png" alt="Brighter" link="https://www.goparamore.io/" >}}

The result was not what I expected. And the reason turned out to be one small habit, one that I'm pretty sure a lot of libraries share.

## How I tested it

Same idea as last time, three builds:

| Job | Runtime | Brighter compiled as |
|---|---|---|
| `net10-classic` (baseline) | .NET 10.0.12 | classic compiler-generated state machines |
| `net11-classic` | .NET 11.0.0 | classic state machines, same code, new runtime |
| `net11-runtime-async` | .NET 11.0.0 | runtime async |

The important part is that **Brighter itself** is compiled as runtime async, not only the benchmark project. If only the benchmark code is runtime async, you're measuring two lines of my code and thousands of lines of classic Brighter code. So I added a few local build switches to Brighter's `src/Directory.Build.props`:

```xml
<PropertyGroup Condition="'$(BenchNet11)' == 'true'">
  <BrighterTargetFrameworks>net10.0;net11.0</BrighterTargetFrameworks>
</PropertyGroup>
<PropertyGroup Condition="'$(BenchRuntimeAsync)' == 'true' And '$(TargetFramework)' == 'net11.0'">
  <Features>$(Features);runtime-async=on</Features>
</PropertyGroup>
```

The runtime async build also goes into its own `bin` and `obj` folders, so the two .NET 11 builds never overwrite each other. Before every run, the benchmark checks with reflection how Brighter was really compiled: in the classic builds `CommandProcessor.SendAsync` and `RequestHandlerAsync<T>.HandleAsync` have `[AsyncStateMachine]` on them, and in the runtime async build they don't, and carry the new `Async` method flag (`0x2000`) instead. I didn't want to find out at the end that I had benchmarked the same build three times.

Brighter compiled as runtime async on the first try, by the way. The only thing that broke the build was unrelated: the .NET 11 SDK reports `NU1510` ("package will not be pruned") for `System.Diagnostics.DiagnosticSource`, and Brighter treats warnings as errors.

Four scenarios, all in memory, no broker and no database, so the numbers show Brighter's own overhead and nothing else:

- `SendAsync` to one handler
- `SendAsync` through five decorators in front of the handler (a pipeline six handlers deep)
- `PublishAsync` of an event to three handlers
- `PostAsync` through the outbox (in-memory outbox and in-memory producer)

Machine: AMD Ryzen 7 7800X3D, Windows 11, x64, BenchmarkDotNet 0.15.8, .NET SDK 11.0.100.

The benchmark code is [on GitHub](https://github.com/AVTUNEY/time-waste/tree/master/benchmarks/brighter-runtime-async), with instructions for dropping it into a Brighter checkout.

## The first run

| Scenario | .NET 10 | .NET 11 classic | .NET 11 runtime async | Memory (.NET 10) | Memory (runtime async) |
|---|---:|---:|---:|---:|---:|
| `SendAsync`, 1 handler | 545.8 ns | 525.7 ns | **510.6 ns** | 3.58 KB | 3.55 KB |
| `SendAsync`, 5 decorators | 1,888.6 ns | **1,831.1 ns** | 1,950.6 ns | 6.6 KB | 6.21 KB |
| `PublishAsync`, 3 handlers | 3,077.8 ns | 2,838.4 ns | **2,764.6 ns** | 17.54 KB | 17.54 KB |
| `PostAsync` via outbox | 11,114.9 ns | 10,914.3 ns | **10,340.5 ns** | 20.59 KB | 20.13 KB |

So, where is my 2 to 3x?

Nowhere. Runtime async gave between 0 and 10%. And the scenario that should have benefited the most, the deep decorator pipeline, got **slower**: 1,950.6 ns against 1,831.1 ns for the same code compiled the classic way on the same runtime.

The small gains are actually easy to explain once you look at the memory column. One `SendAsync` to a single handler allocates about 3.5 KB. That's the request context, the pipeline itself, handler instances, tracing and logging state. The `Task` objects that runtime async removes are 72 B each. Even if runtime async removed every single one of them, they're a small slice of what one call costs. In my chain benchmark async overhead was 100% of the work. In a real library it's maybe 5 to 10%.

`PublishAsync` has the same memory in every build for a different reason. Brighter starts all the handlers, collects their tasks into a list and then awaits `Task.WhenAll`. `WhenAll` needs real `Task` objects, so there's nothing for runtime async to remove there.

That part I can accept. That's just what a real library looks like. But **slower** in the deepest pipeline? That one bothered me.

## Finding the cause

The decorator pipeline is basically a chain of `RequestHandlerAsync<T>.HandleAsync` calls. Every handler does its work and then passes the request to the next one. Here's how the base class does that:

```csharp
public virtual async Task<TRequest> HandleAsync(TRequest command, CancellationToken cancellationToken = default)
{
    ...
    if (_successor != null)
    {
        Log.PassingRequest(s_logger, Name, _successor.Name);
        return await _successor.HandleAsync(command, cancellationToken)
            .ConfigureAwait(ContinueOnCapturedContext);
    }

    return command;
}
```

Look at the `ConfigureAwait`. It's not `ConfigureAwait(false)`. It's `ConfigureAwait(ContinueOnCapturedContext)`, a property. Brighter lets you decide whether continuations should come back to the captured context, it defaults to `false`, and every await in the library respects that setting.

That's a completely reasonable design, and many libraries do the same thing. But it made me curious, so I isolated just this pattern: a six-level chain (same depth as the decorator pipeline), with three ways of awaiting.

```csharp
private static bool s_continueOnCapturedContext;

static async Task<int> Plain(int depth)
    => depth == 0 ? 1000 : await Plain(depth - 1) + 1;

static async Task<int> ConstantFalse(int depth)
    => depth == 0 ? 1000 : await ConstantFalse(depth - 1).ConfigureAwait(false) + 1;

static async Task<int> FromField(int depth)
    => depth == 0 ? 1000 : await FromField(depth - 1).ConfigureAwait(s_continueOnCapturedContext) + 1;
```

The value is `false` in all three cases. The only difference is whether the compiler can see that it's `false`.

| Await style | .NET 10 | .NET 11 classic | .NET 11 runtime async | Memory (classic) | Memory (runtime async) |
|---|---:|---:|---:|---:|---:|
| `await x` | 49.26 ns | 49.76 ns | **24.05 ns** | 504 B | **72 B** |
| `await x.ConfigureAwait(false)` | 52.27 ns | 52.47 ns | **24.10 ns** | 504 B | **72 B** |
| `await x.ConfigureAwait(someBool)` | 57.23 ns | 53.17 ns | 56.98 ns | 504 B | 504 B |

There it is. With a plain await or with `ConfigureAwait(false)`, runtime async does exactly what it did in my last post: 2x faster, and the allocations collapse to 72 B. With a `bool` from a field, **all of it disappears**. Same speed as classic async, the same 504 B, and even a little slower than classic code on the same runtime.

Same value. Same behavior. A completely different result, only because the argument is not a constant.

## Why it happens

I wanted to know if this was a bug or by design, so I went to the JIT source. The answer is in `impMatchTaskAwaitPattern` in [`src/coreclr/jit/importer.cpp`](https://github.com/dotnet/runtime/blob/9ebed970ea97ded4856d380b544c201301c02405/src/coreclr/jit/importer.cpp#L5914-L5990). The comment at the top of it says it all:

```
// If we see the following code pattern in runtime async methods:
//
//    call[virt] <Method>
//    [ OPTIONAL ]
//    {
//       [ OPTIONAL ]
//       {
//         stloc X;
//         ldloca X
//       }
//       ldc.i4.0 / ldc.i4.1
//       call[virt] <ConfigureAwait>
//    }
//    call       <Await>
```

When the JIT reads the IL of a runtime async method, it looks for this exact sequence: a call to an async method, optionally followed by `ConfigureAwait`, followed by the `Await` helper. When it finds it, it calls the runtime async version of the method directly. That's the fast path from my last post, where the result comes back in a register and no `Task` is ever created.

But look at what has to come right before `ConfigureAwait`: `ldc.i4.0` or `ldc.i4.1`. That's the IL instruction for a literal `0` or `1`, in other words `false` or `true` written directly in the code. In the source it's even checked explicitly, and anything else is simply not the pattern.

`ConfigureAwait(ContinueOnCapturedContext)` compiles to something else: load `this`, call the property getter. The pattern doesn't match, so the JIT falls back to the normal path. It calls the `Task`-returning version of the method, gets a real `Task` back, and awaits it like any other task. That's the `Task` per level coming back, and that's the 504 B in the table.

So this isn't really a bug. It's a limitation of how the optimization works today: it's a pattern match on IL, done while importing a single method. The JIT team knows the pattern match is narrow. There's an open issue, [dotnet/runtime#138683](https://github.com/dotnet/runtime/issues/138683), about catching more cases, like a task stored in a local or a ternary before the `await`. But a non-constant `ConfigureAwait` argument isn't on that list, and I couldn't find it mentioned anywhere in the docs or blog posts. If you write a library and you've never heard of this, that's why.

## Fixing it in one line

The fix on the library side is almost silly. If the JIT only understands constants, give it constants:

```csharp
return ContinueOnCapturedContext
    ? await _successor.HandleAsync(command, cancellationToken)
    : await _successor.HandleAsync(command, cancellationToken).ConfigureAwait(false);
```

The behavior is exactly the same. `ConfigureAwait(true)` is the same as not calling `ConfigureAwait` at all, so when the flag is `true` a plain await does the same thing, and when it's `false` we write `false` literally. Both branches now match the JIT's pattern.

I changed only this one method, `RequestHandlerAsync<T>.HandleAsync`, and ran the `SendAsync` benchmarks again:

| Scenario | .NET 10 | .NET 11 classic | .NET 11 runtime async | Memory (.NET 10) | Memory (runtime async) |
|---|---:|---:|---:|---:|---:|
| `SendAsync`, 1 handler | 536.5 ns | 519.5 ns | **508.7 ns** | 3.58 KB | 3.55 KB |
| `SendAsync`, 5 decorators | 1,803.7 ns | 1,792.3 ns | **1,706.0 ns** | 6.6 KB | **5.86 KB** |

The decorator pipeline under runtime async went from **1,950.6 ns to 1,706.0 ns**, and from 6.21 KB to 5.86 KB. From being the slowest of the three builds, it became the fastest.

(The .NET 10 and .NET 11 classic numbers are a bit lower in this second run too, which is normal run-to-run noise on the same machine. That's why I compare builds within the same run and not across runs.)

And this was one line. In Brighter's `src` folder, **205 awaits** pass a non-constant value to `ConfigureAwait`, across 25 files: 194 use the `ContinueOnCapturedContext` property, and 11 use a `continueOnCapturedContext` parameter. Inbox handlers, retry policies, the outbox, the command processor itself. Every one of them is a place where runtime async silently falls back to the old path.

## So what does this mean

For Brighter, this looks like a nice contribution: a mechanical change, no behavior difference, and a measurable gain on .NET 11 runtime async. On .NET 10 the same change didn't make anything slower in my runs. Before it goes anywhere, though, I want to benchmark more than one method.

But I think the more useful lesson is for anyone who writes a library:

- **If you pass a variable to `ConfigureAwait`, runtime async can't help you there.** This pattern is common in libraries that let users choose the context behavior. Search your code for `ConfigureAwait(` and look at what's inside the parentheses.
- **The fix is a branch with two constant awaits**, and it doesn't change behavior. It's ugly, I know. Maybe the JIT will learn to handle this one day, and then you can delete it.
- **Don't expect microbenchmark numbers from a real library.** Runtime async removes async overhead, and in a real library async overhead is a small part of the cost. 5 to 10% for free is still nice. Just don't promise your team 3x.
- **Measure your own code, built the way you'll ship it.** If I had only run the microbenchmarks, I would have believed Brighter gets much faster on .NET 11. If I had only run the first Brighter benchmark, I would have believed runtime async makes pipelines slower. Both would have been wrong.

It's a bit like a chess opening you know by heart. The theory says the position is good for you, and then your opponent plays one move that isn't in the book. You still have to sit there and calculate. The theory for runtime async says "2 to 3x faster". The real library played a `ConfigureAwait(ContinueOnCapturedContext)`.

*Thank you if you read this until the end. If you maintain a library with the same `ConfigureAwait` pattern and try the change, I'd really like to see your numbers.*
