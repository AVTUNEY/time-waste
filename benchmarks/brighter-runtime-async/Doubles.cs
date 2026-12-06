namespace Paramore.Brighter.RuntimeAsync.Benchmarks;

public class PlainCommand() : Command(Guid.NewGuid());

public class DecoratedCommand() : Command(Guid.NewGuid());

public class BenchEvent() : Event(Guid.NewGuid());

public class PostCommand() : Command(Guid.NewGuid())
{
    public string Value { get; set; } = "Hello World";
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public class PassThroughAsyncAttribute(int step) : RequestHandlerAttribute(step, HandlerTiming.Before)
{
    public override Type GetHandlerType() => typeof(PassThroughHandlerAsync<>);
}

public class PassThroughHandlerAsync<TRequest> : RequestHandlerAsync<TRequest> where TRequest : class, IRequest
{
    public static int Calls;

    public override async Task<TRequest> HandleAsync(TRequest command, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref Calls);
        return await base.HandleAsync(command, cancellationToken);
    }
}

public class PlainHandlerAsync : RequestHandlerAsync<PlainCommand>
{
    public override async Task<PlainCommand> HandleAsync(PlainCommand command, CancellationToken cancellationToken = default)
        => await base.HandleAsync(command, cancellationToken);
}

public class DecoratedHandlerAsync : RequestHandlerAsync<DecoratedCommand>
{
    [PassThroughAsync(1)]
    [PassThroughAsync(2)]
    [PassThroughAsync(3)]
    [PassThroughAsync(4)]
    [PassThroughAsync(5)]
    public override async Task<DecoratedCommand> HandleAsync(DecoratedCommand command, CancellationToken cancellationToken = default)
        => await base.HandleAsync(command, cancellationToken);
}

public class EventHandlerA : RequestHandlerAsync<BenchEvent>;
public class EventHandlerB : RequestHandlerAsync<BenchEvent>;
public class EventHandlerC : RequestHandlerAsync<BenchEvent>;
