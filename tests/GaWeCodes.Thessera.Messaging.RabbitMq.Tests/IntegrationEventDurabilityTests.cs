using DeadLetterFixture;
using GaWeCodes.Thessera.Application.IntegrationEvents;
using GaWeCodes.Thessera.Core.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;
using Wolverine;
using Wolverine.Configuration;
using Wolverine.RabbitMQ.Internal;
using Wolverine.Runtime;

namespace GaWeCodes.Thessera.Tests;

[Collection(BrokerAndDatabaseCollectionDefinition.Name)]
public sealed class IntegrationEventDurabilityTests(PostgreSqlFixture postgres, RabbitMqFixture rabbit)
{
    private readonly string _subscriberQueueName = TestMessaging.UniqueQueueName("durability-subscriber");

    private readonly string _sinkQueueName = TestMessaging.UniqueQueueName("durability-sink");

    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task PublishedIntegrationEvent_ArrivesAtTheBrokerAsAPersistentMessage()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        using var host = await StartHostAsync();
        await using var connection = await OpenConnectionAsync();
        await using var channel = await connection.CreateChannelAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        await channel.QueueDeclareAsync(
            _sinkQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: TestContext.Current.CancellationToken);
        await channel.QueueBindAsync(
            _sinkQueueName,
            TestMessaging.ExchangeName,
            "probe.*",
            cancellationToken: TestContext.Current.CancellationToken);

        var name = Guid.NewGuid().ToString();
        await host.Services.GetRequiredService<IMessageBus>()
            .PublishAsync(new DurabilityProbeIntegrationEvent(name));

        var delivered = await WaitForMessageAsync(channel, _sinkQueueName, name);

        Assert.True(
            delivered.BasicProperties.Persistent,
            "The message reached the broker with delivery_mode 1, so a broker restart would drop it.");

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheSendingEndpointForThePlatformExchange_IsDurable()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        using var host = await StartHostAsync();

        var endpoint = Assert.Single(
            host.Services.GetRequiredService<IWolverineRuntime>().Options.Transports
                .SelectMany(transport => transport.Endpoints()),
            candidate => candidate.Uri.ToString()
                .Contains(TestMessaging.ExchangeName, StringComparison.Ordinal));

        Assert.Equal(EndpointMode.Durable, endpoint.Mode);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheSubscriberQueue_IsDeclaredAsAQuorumQueue()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        using var host = await StartHostAsync();

        AssertQueueIsQuorum(host, _subscriberQueueName);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheSubscriberQueue_DeadLettersIntoTheMessageStoreRatherThanTheBroker()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        using var host = await StartHostAsync();

        var queue = Assert.Single(
            host.Services.GetRequiredService<IWolverineRuntime>().Options.Transports
                .OfType<RabbitMqTransport>()
                .Single()
                .Queues,
            candidate => candidate.QueueName == _subscriberQueueName);

        Assert.Equal(DeadLetterStorageMode.Durable, queue.DeadLetterStorage);
        Assert.DoesNotContain("x-dead-letter-exchange", queue.Arguments.Keys);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ASubscriberQueueDeclaredForNativeDeadLettering_StopsTheHostNamingTheArgument()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        await using (var connection = await OpenConnectionAsync())
        {
            await using var channel = await connection.CreateChannelAsync(
                cancellationToken: TestContext.Current.CancellationToken);

            await channel.QueueDeclareAsync(
                _subscriberQueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: new Dictionary<string, object?>
                {
                    ["x-queue-type"] = "quorum",
                    ["x-dead-letter-exchange"] = "wolverine-dead-letter-queue",
                },
                cancellationToken: TestContext.Current.CancellationToken);
        }

        using var host = BuildHost();

        var exception = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains(_subscriberQueueName, exception.Message, StringComparison.Ordinal);
        Assert.Contains("x-dead-letter-exchange", exception.Message, StringComparison.Ordinal);
    }

    private static void AssertQueueIsQuorum(IHost host, string queueName)
    {
        var queue = Assert.Single(
            host.Services.GetRequiredService<IWolverineRuntime>().Options.Transports
                .OfType<RabbitMqTransport>()
                .Single()
                .Queues,
            candidate => candidate.QueueName == queueName);

        Assert.Equal(QueueType.quorum, queue.QueueType);
        Assert.True(queue.IsDurable, $"'{queueName}' is not durable, so a broker restart would drop it.");
    }

    private static async Task<BasicGetResult> WaitForMessageAsync(IChannel channel, string queueName, string name)
    {
        var deadline = DateTime.UtcNow + DeliveryTimeout;
        while (true)
        {
            var message = await channel.BasicGetAsync(
                queueName,
                autoAck: true,
                TestContext.Current.CancellationToken);

            if (message is not null)
            {
                return message;
            }

            Assert.True(DateTime.UtcNow < deadline, $"'{name}' did not reach the broker within {DeliveryTimeout}.");

            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
    }

    private async Task<IConnection> OpenConnectionAsync()
    {
        var factory = new ConnectionFactory { Uri = rabbit.ConnectionUri };
        return await factory.CreateConnectionAsync(TestContext.Current.CancellationToken);
    }

    private async Task<IHost> StartHostAsync()
    {
        var host = BuildHost();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }

    private IHost BuildHost() =>
        Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<AttemptRecorder>();

                services.AddThessera(options =>
                {
                    options.AddDomainEventsFrom(typeof(FlushProbeStarted).Assembly);
                    options.UseMartenEventStore(postgres.ConnectionString)
                    .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup);
                    options.UseWolverineMessaging(rabbit.ConnectionUri, TestMessaging.ExchangeName, TestMessaging.ContextName);
                    options.SubscribeToIntegrationEvents(
                        _subscriberQueueName,
                        typeof(AlwaysFailsConsumer).Assembly,
                        "upstream.*");
                });
            })
            .UseWolverine(options => options.Durability.Mode = DurabilityMode.Solo)
            .Build();
}

[IntegrationEventTopic("probe.durability")]
public sealed record DurabilityProbeIntegrationEvent(string Name) : IIntegrationEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();

    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
}
