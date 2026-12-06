using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Environments;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.CsProj;
using BenchmarkDotNet.Toolchains.DotNetCli;
using Paramore.Brighter.RuntimeAsync.Benchmarks;

if (args.Contains("--check"))
{
    Console.WriteLine(Checks.DescribeCompileMode());
    await Checks.VerifyPipelinesAsync();
    return;
}

var config = DefaultConfig.Instance
    .AddJob(Job.Default
        .WithRuntime(CoreRuntime.Core10_0)
        .WithId("net10-classic")
        .AsBaseline())
    .AddJob(Net11Job()
        .WithArguments([new MsBuildArgument("/p:BenchNet11=true")])
        .WithId("net11-classic"))
    .AddJob(Net11Job()
        .WithArguments([
            new MsBuildArgument("/p:BenchNet11=true"),
            new MsBuildArgument("/p:BenchRuntimeAsync=true")])
        .WithId("net11-runtime-async"));

BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);

static Job Net11Job() => Job.Default
    .WithToolchain(CsProjCoreToolchain.From(new NetCoreAppSettings("net11.0", null, ".NET 11.0")));
