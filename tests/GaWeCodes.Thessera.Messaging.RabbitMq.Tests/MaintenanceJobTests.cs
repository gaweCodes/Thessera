using DeadLetterFixture;
using GaWeCodes.Thessera.Core.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Wolverine;

namespace GaWeCodes.Thessera.Tests;

[Collection(BrokerAndDatabaseCollectionDefinition.Name)]
public sealed class MaintenanceJobTests(PostgreSqlFixture postgres, RabbitMqFixture rabbit)
{
    private const string FreshDatabase = "maintenance_job";

    [Fact]
    public async Task AMaintenanceJob_ProvisionsWhatItsServiceNeeds_WithoutConsumingAMessage()
    {
        Assert.SkipUnless(postgres.Available, postgres.SkipReason);
        Assert.SkipUnless(rabbit.Available, rabbit.SkipReason);

        var cancellationToken = TestContext.Current.CancellationToken;
        var database = await CreateFreshDatabaseAsync();
        var exchangeName = TestMessaging.UniqueExchangeName("maintenance");
        var queueName = TestMessaging.UniqueQueueName("maintenance");
        await using var broker = await BrokerProbe.ConnectAsync(rabbit.ConnectionUri, cancellationToken);

        using (var job = await StartAsync(database, exchangeName, queueName, maintenanceJob: true))
        {
            Assert.Equal(NodeRole.Warmup, job.Services.GetRequiredService<WolverineOptions>().Durability.NodeRole);
            Assert.Equal(0u, await broker.ConsumerCountAsync(queueName, cancellationToken));

            await job.StopAsync(cancellationToken);
        }

        await broker.PublishAsync(exchangeName, $"{TestMessaging.UpstreamContextName}.maintenance-probe", cancellationToken);
        Assert.Equal(1u, await broker.MessageCountAsync(queueName, cancellationToken));

        using var service = await StartAsync(database, exchangeName, queueName, maintenanceJob: false);
        await service.StopAsync(cancellationToken);
    }

    private async Task<IHost> StartAsync(string database, string exchangeName, string queueName, bool maintenanceJob) =>
        await Host.CreateDefaultBuilder()
            .ConfigureServices(services => services.AddThessera(options =>
            {
                options.AddDomainEventsFrom(typeof(FlushProbeStarted).Assembly);
                options.UseMartenEventStore(database);
                options.UseWolverineMessaging(rabbit.ConnectionUri, exchangeName, TestMessaging.ContextName);
                options.SubscribeToIntegrationEvents(queueName, typeof(AlwaysFailsConsumer).Assembly, "upstream.*");

                if (maintenanceJob)
                {
                    options.ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
                        .RunAsMaintenanceJob();
                }
            }))
            .UseWolverine()
            .StartAsync(TestContext.Current.CancellationToken);

    private async Task<string> CreateFreshDatabaseAsync()
    {
        await using (var connection = new NpgsqlConnection(postgres.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new NpgsqlCommand("CREATE DATABASE " + FreshDatabase, connection);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = FreshDatabase }.ConnectionString;
    }
}
