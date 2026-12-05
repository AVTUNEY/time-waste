using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;
using RuntimeAsyncBench;

// Custom switches (removed before the rest go to BenchmarkDotNet):
//   --check       print how this build compiled async methods, plus the stack trace depth, then exit
//   --net10-only  run only the .NET 10 job (for machines without the .NET 11 SDK)
//   --warm        call the chains enough times to reach Tier-1, then exit (use with DOTNET_JitDisasm)
if (args.Contains("--check"))
{
    Checks.Run();
    return;
}
if (args.Contains("--warm"))
{
    await Checks.WarmAsync();
    return;
}

bool net10Only = args.Contains("--net10-only");
string[] bdnArgs = args.Where(a => a != "--net10-only").ToArray();

// 1. .NET 10: classic compiler-generated state machines (baseline)
// 2. .NET 11: same code, still classic state machines
//    (but the BCL underneath may already be runtime-async, which is the "mixed" case)
// 3. .NET 11: our code compiled as runtime async (no state machines)
var config = DefaultConfig.Instance
    .AddJob(Job.Default
        .WithRuntime(CoreRuntime.Core10_0)
        .WithId("net10-classic")
        .AsBaseline());

if (!net10Only)
{
    config = config
        .AddJob(Net11Job()
            .WithId("net11-classic"))
        .AddJob(Net11Job()
            .WithArguments([new MsBuildArgument("/p:BenchRuntimeAsync=true")])
            .WithId("net11-runtime-async"));
}

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(bdnArgs, config);

// BenchmarkDotNet 0.15.8 has no built-in .NET 11 runtime (the 0.16 previews do, but they don't run on .NET 10).
// So the job builds against net11.0 explicitly. The Runtime column in the results shows the real runtime version.
static Job Net11Job() => Job.Default
    .WithToolchain(CsProjCoreToolchain.From(new NetCoreAppSettings("net11.0", null, ".NET 11.0")));
