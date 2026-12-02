using System.Text;
using DeadLetterFixture;
using GaWeCodes.Thessera.Core.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using Wolverine;
using Wolverine.RabbitMQ;

namespace GaWeCodes.Thessera.Tests;

[Collection(BrokerAndDatabaseCollectionDefinition.Name)]
public sealed class DeadLetterTests(PostgreSqlFixture postgres, RabbitMqFixture rabbit)
{
    private const string NativeDeadLetterQueueName = "wolverine-dead-letter-queue";

    private const int ExpectedAttempts = 4;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan TransientObservationWindow = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task AConsumerThatAlwaysFails_IsRetriedAndThenDeadLettered()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        var recorder = new AttemptRecorder();
        var exchangeName = TestMessaging.UniqueExchangeName("dead-letter-probe");
        using var host = await StartHostAsync(recorder, TestMessaging.UniqueQueueName("dead-letter-probe"), exchangeName);
        using var upstream = await StartUpstreamPublisherAsync(exchangeName);
        var name = Guid.NewGuid().ToString();

        await upstream.Services.GetRequiredService<IMessageBus>()
            .PublishAsync(new AlwaysFailsIntegrationEvent(name));

        var deadLettered = await WaitForDeadLetterAsync(name, recorder);
        Assert.Contains(name, deadLettered.Body, StringComparison.Ordinal);

        Assert.True(
            recorder.Attempts >= ExpectedAttempts,
            $"An unclassified failure is retried {ExpectedAttempts - 1} times before it is dead-lettered, so the "
            + $"handler must have run at least {ExpectedAttempts} times. It ran {recorder.Attempts} times. "
            + "Redelivery may push the count higher, which is why this is a lower bound.");

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ADeterministicFailure_IsDeadLetteredWithoutBeingRetried()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        var recorder = new AttemptRecorder();
        var exchangeName = TestMessaging.UniqueExchangeName("dead-letter-invalid-probe");
        using var host = await StartHostAsync(recorder, TestMessaging.UniqueQueueName("dead-letter-invalid-probe"), exchangeName);
        using var upstream = await StartUpstreamPublisherAsync(exchangeName);
        var name = Guid.NewGuid().ToString();

        await upstream.Services.GetRequiredService<IMessageBus>()
            .PublishAsync(new AlwaysInvalidIntegrationEvent(name));

        var deadLettered = await WaitForDeadLetterAsync(name, recorder);
        Assert.Contains(name, deadLettered.Body, StringComparison.Ordinal);

        Assert.Equal(1, recorder.Names.Count(recorded => recorded == name));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ADeadLetteredIntegrationEvent_LandsInTheMessageStoreWithAnExpiry_AndNotInTheBroker()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        var recorder = new AttemptRecorder();
        var exchangeName = TestMessaging.UniqueExchangeName("dead-letter-storage-probe");
        using var host = await StartHostAsync(recorder, TestMessaging.UniqueQueueName("dead-letter-storage-probe"), exchangeName);
        using var upstream = await StartUpstreamPublisherAsync(exchangeName);
        var name = Guid.NewGuid().ToString();
        var publishedAt = DateTimeOffset.UtcNow;

        await upstream.Services.GetRequiredService<IMessageBus>()
            .PublishAsync(new AlwaysInvalidIntegrationEvent(name));

        var deadLettered = await WaitForDeadLetterAsync(name, recorder);

        Assert.NotNull(deadLettered.Expires);
        Assert.InRange(
            deadLettered.Expires.Value,
            publishedAt.AddDays(30).AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(30).AddMinutes(5));

        Assert.False(
            await IsInTheNativeDeadLetterQueueAsync(name),
            "A dead-lettered integration event must sit in the message store, where it expires and the "
            + "dead-letter health check counts it, not in the broker's own dead letter queue, which neither reaches.");

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ATransientFailure_IsRetriedAndDeliberatelyNotDeadLettered()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        var recorder = new AttemptRecorder();
        var exchangeName = TestMessaging.UniqueExchangeName("transient-probe");
        using var host = await StartHostAsync(recorder, TestMessaging.UniqueQueueName("transient-probe"), exchangeName);
        using var upstream = await StartUpstreamPublisherAsync(exchangeName);
        var name = Guid.NewGuid().ToString();

        await upstream.Services.GetRequiredService<IMessageBus>()
            .PublishAsync(new AlwaysTimesOutIntegrationEvent(name));

        var deadline = DateTime.UtcNow + TransientObservationWindow;
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(
                await IsInTheDeadLetterStorageAsync(name),
                "A transient failure must stay on the queue for redelivery instead of being dead-lettered: "
                + "a database failover outlasts any cooldown ladder, and the 7-day "
                + "idempotency window is what makes the redelivery safe.");

            await Task.Delay(500, TestContext.Current.CancellationToken);
        }

        Assert.True(
            recorder.Attempts > 1,
            $"The transient cooldown ladder should have retried the handler within {TransientObservationWindow}, "
            + $"but it ran {recorder.Attempts} time(s). Without a retry this test would prove nothing.");

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private async Task<DeadLetterRow> WaitForDeadLetterAsync(string name, AttemptRecorder recorder)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            var row = await FindInTheDeadLetterStorageAsync(name);
            if (row is not null)
            {
                return row;
            }

            Assert.True(
                DateTime.UtcNow < deadline,
                $"The message was not dead-lettered within {Timeout}. Handler attempts: {recorder.Attempts}.");

            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
    }

    private async Task<bool> IsInTheDeadLetterStorageAsync(string name) =>
        await FindInTheDeadLetterStorageAsync(name) is not null;

    private async Task<DeadLetterRow?> FindInTheDeadLetterStorageAsync(string name)
    {
        var dataSource = NpgsqlDataSource.Create(postgres.ConnectionString);

        await using (dataSource)
        {
            var command = dataSource.CreateCommand(
                "select body, expires from wolverine_dead_letters "
                + "where position(convert_to($1, 'UTF8') in body) > 0");
            command.Parameters.AddWithValue(name);

            await using (command)
            {
                var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);

                await using (reader)
                {
                    if (!await reader.ReadAsync(TestContext.Current.CancellationToken))
                    {
                        return null;
                    }

                    var expires = await reader.IsDBNullAsync(1, TestContext.Current.CancellationToken)
                        ? (DateTimeOffset?)null
                        : await reader.GetFieldValueAsync<DateTimeOffset>(1, TestContext.Current.CancellationToken);

                    return new DeadLetterRow(
                        Encoding.UTF8.GetString(await reader.GetFieldValueAsync<byte[]>(0, TestContext.Current.CancellationToken)),
                        expires);
                }
            }
        }
    }

    private async Task<bool> IsInTheNativeDeadLetterQueueAsync(string name)
    {
        var factory = new ConnectionFactory { Uri = rabbit.ConnectionUri };
        await using var connection = await factory.CreateConnectionAsync(TestContext.Current.CancellationToken);
        await using var channel = await connection.CreateChannelAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        var inspected = new List<ulong>();
        var found = false;

        try
        {
            for (var read = 0; read < 10_000; read++)
            {
                BasicGetResult? message;
                try
                {
                    message = await channel.BasicGetAsync(
                        NativeDeadLetterQueueName,
                        autoAck: false,
                        TestContext.Current.CancellationToken);
                }
                catch (OperationInterruptedException)
                {
                    return false;
                }

                if (message is null)
                {
                    break;
                }

                inspected.Add(message.DeliveryTag);

                if (Encoding.UTF8.GetString(message.Body.Span).Contains(name, StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }
        }
        finally
        {
            if (channel.IsOpen)
            {
                foreach (var deliveryTag in inspected)
                {
                    await channel.BasicNackAsync(
                        deliveryTag,
                        multiple: false,
                        requeue: true,
                        TestContext.Current.CancellationToken);
                }
            }
        }

        return found;
    }

    private sealed record DeadLetterRow(string Body, DateTimeOffset? Expires);
    private async Task<IHost> StartHostAsync(AttemptRecorder recorder, string queueName, string exchangeName) =>
        await Host.CreateDefaultBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton(recorder);

                services.AddThessera(options =>
                {
                    options.AddDomainEventsFrom(typeof(FlushProbeStarted).Assembly);
                    options.UseMartenEventStore(postgres.ConnectionString)
                    .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup);
                    options.UseWolverineMessaging(rabbit.ConnectionUri, exchangeName, TestMessaging.ContextName);
                    options.SubscribeToIntegrationEvents(
                        queueName,
                        typeof(AlwaysFailsConsumer).Assembly,
                        "upstream.*");
                });
            })
            .UseWolverine(options => options.Durability.Mode = DurabilityMode.Solo)
            .StartAsync(TestContext.Current.CancellationToken);

    private async Task<IHost> StartUpstreamPublisherAsync(string exchangeName) =>
        await Host.CreateDefaultBuilder()
            .UseWolverine(options =>
            {
                options.Durability.Mode = DurabilityMode.Solo;

                options.UseRabbitMq(rabbit.ConnectionUri)
                    .AutoProvision()
                    .DeclareExchange(exchangeName, exchange => exchange.IsDurable = true);

                options.PublishMessagesToRabbitMqExchange<AlwaysFailsIntegrationEvent>(
                    exchangeName,
                    _ => "upstream.always-fails");

                options.PublishMessagesToRabbitMqExchange<AlwaysInvalidIntegrationEvent>(
                    exchangeName,
                    _ => "upstream.always-invalid");

                options.PublishMessagesToRabbitMqExchange<AlwaysTimesOutIntegrationEvent>(
                    exchangeName,
                    _ => "upstream.always-times-out");
            })
            .StartAsync(TestContext.Current.CancellationToken);
}

[CollectionDefinition(Name)]
public sealed class BrokerAndDatabaseCollectionDefinition
    : ICollectionFixture<PostgreSqlFixture>, ICollectionFixture<RabbitMqFixture>
{
    public const string Name = "BrokerAndDatabase";
}

