using BenchmarkDotNet.Attributes;
using Paramore.Brighter.Extensions;
using Paramore.Brighter.MessageMappers;
using Paramore.Brighter.Observability;
using Polly.Registry;
using System.Transactions;

namespace Paramore.Brighter.RuntimeAsync.Benchmarks;

[MemoryDiagnoser]
public class CommandProcessorAsyncBenchmarks
{
    private static readonly RoutingKey Topic = new("benchmark.post");

    private CommandProcessor _sendProcessor = null!;
    private CommandProcessor _postProcessor = null!;
    private InternalBus _bus = null!;

    private readonly PlainCommand _plain = new();
    private readonly DecoratedCommand _decorated = new();
    private readonly BenchEvent _event = new();

    [GlobalSetup]
    public void Setup()
    {
        Console.WriteLine(Checks.DescribeCompileMode());

        var registry = new SubscriberRegistry();
        registry.RegisterAsync<PlainCommand, PlainHandlerAsync>();
        registry.RegisterAsync<DecoratedCommand, DecoratedHandlerAsync>();
        registry.RegisterAsync<BenchEvent, EventHandlerA>();
        registry.RegisterAsync<BenchEvent, EventHandlerB>();
        registry.RegisterAsync<BenchEvent, EventHandlerC>();

        var handlerFactory = new SimpleHandlerFactoryAsync(type => (IHandleRequestsAsync)Activator.CreateInstance(type)!);

        _sendProcessor = new CommandProcessor(
            registry,
            handlerFactory,
            new InMemoryRequestContextFactory(),
            new PolicyRegistry(),
            new ResiliencePipelineRegistry<string>(),
            new InMemorySchedulerFactory());

        var timeProvider = TimeProvider.System;
        var tracer = new BrighterTracer(timeProvider);
        var outbox = new InMemoryOutbox(timeProvider) { Tracer = tracer };
        _bus = new InternalBus();
        var producer = new InMemoryMessageProducer(_bus, new Publication { Topic = Topic, RequestType = typeof(PostCommand) });

        var mapperRegistry = new MessageMapperRegistry(
            null,
            new SimpleMessageMapperFactoryAsync(_ => new JsonMessageMapper<PostCommand>()));
        mapperRegistry.RegisterAsync<PostCommand, JsonMessageMapper<PostCommand>>();

        var resilience = new ResiliencePipelineRegistry<string>().AddBrighterDefault();

        IAmAnOutboxProducerMediator mediator = new OutboxProducerMediator<Message, CommittableTransaction>(
            new ProducerRegistry(new Dictionary<RoutingKey, IAmAMessageProducer> { { Topic, producer } }),
            resilience,
            mapperRegistry,
            new EmptyMessageTransformerFactory(),
            new EmptyMessageTransformerFactoryAsync(),
            tracer,
            new FindPublicationByPublicationTopicOrRequestType(),
            outbox);

        _postProcessor = new CommandProcessor(
            new InMemoryRequestContextFactory(),
            new DefaultPolicy(),
            resilience,
            mediator,
            new InMemorySchedulerFactory());
    }

    [Benchmark(Baseline = true)]
    public Task Send_OneHandler() => _sendProcessor.SendAsync(_plain);

    [Benchmark]
    public Task Send_FiveDecorators() => _sendProcessor.SendAsync(_decorated);

    [Benchmark]
    public Task Publish_ThreeHandlers() => _sendProcessor.PublishAsync(_event);

    [Benchmark]
    public async Task Post_ThroughOutbox()
    {
        await _postProcessor.PostAsync(new PostCommand());
        _bus.Dequeue(Topic);
    }
}
