using System.Reflection;
using System.Runtime.CompilerServices;

namespace Paramore.Brighter.RuntimeAsync.Benchmarks;

internal static class Checks
{
    public static string DescribeCompileMode()
    {
        MethodInfo send = typeof(CommandProcessor).GetMethods()
            .First(m => m.Name == nameof(CommandProcessor.SendAsync));
        MethodInfo handle = typeof(RequestHandlerAsync<PlainCommand>).GetMethod(nameof(RequestHandlerAsync<PlainCommand>.HandleAsync))!;

        static string Mode(MethodInfo m) =>
            m.GetCustomAttribute<AsyncStateMachineAttribute>() is not null
                ? "classic"
                : $"runtime-async (flags {m.MethodImplementationFlags})";

        return $"Runtime {Environment.Version} | Brighter built for {typeof(CommandProcessor).Assembly.GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>()?.FrameworkName} | " +
               $"CommandProcessor.SendAsync: {Mode(send)} | RequestHandlerAsync.HandleAsync: {Mode(handle)}";
    }

    public static async Task VerifyPipelinesAsync()
    {
        var bench = new CommandProcessorAsyncBenchmarks();
        bench.Setup();
        await bench.Send_OneHandler();
        int before = PassThroughHandlerAsync<DecoratedCommand>.Calls;
        await bench.Send_FiveDecorators();
        Console.WriteLine($"Send_FiveDecorators ran {PassThroughHandlerAsync<DecoratedCommand>.Calls - before} pass-through decorators");
        await bench.Publish_ThreeHandlers();
        await bench.Post_ThroughOutbox();
        Console.WriteLine("All benchmarks ran once without errors");
    }
}
