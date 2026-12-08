using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Core.Startup;
using GaWeCodes.Thessera.Gdpr;
using GaWeCodes.Thessera.Gdpr.OpenBao;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace GaWeCodes.Thessera.Tests;

[Collection(OpenBaoCollectionDefinition.Name)]
public sealed class OpenBaoKeyStoreTests(OpenBaoFixture openBao, PostgreSqlFixture postgres)
{
    private const string RotationDatabase = "gdpr_openbao_rotation";
    private const string RetiredEarlyDatabase = "gdpr_openbao_retired_early";
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    [Fact]
    public async Task RotatingInOpenBao_ThenRewrapping_LetsTheOldVersionBeRetired()
    {
        Assert.SkipUnless(openBao.Available && postgres.Available, openBao.SkipReason + postgres.SkipReason);
        var database = await CreateDatabaseAsync(RotationDatabase);
        var name = TransitKeys.NewName();
        await TransitKeys.CreateAsync(openBao, name);
        var ownerOptions = await TransitKeys.OwnerAsync(openBao, name);
        var subjects = Enumerable.Range(0, 3).Select(static _ => Guid.NewGuid().ToString()).ToList();
        await using var owner = await OwningAsync(database, ownerOptions);
        var keys = subjects.Select(owner.GetRequiredService<IDataSubjectKeyStore>().GetOrCreateKey).ToList();

        await TransitKeys.RotateAsync(openBao, name);
        var rewrapped = await owner.GetRequiredService<IDataSubjectKeyRewrapper>().RewrapAsync(TestContext.Current.CancellationToken);
        await TransitKeys.RetireBelowAsync(openBao, name, 2);

        Assert.Equal(subjects.Count, rewrapped);
        var readerOptions = await TransitKeys.ReaderAsync(openBao, name);
        await using var reader = await StartAsync(options => options.UseGdprReadOnly(
            database, _ => new OpenBaoTransitMasterKey(readerOptions)));
        Assert.Equal(keys, subjects.Select(reader.GetRequiredService<IDataSubjectKeyReader>().FindKey));
    }

    [Fact]
    public async Task RetiringAVersionInOpenBaoBeforeRewrapping_RefusesTheStart()
    {
        Assert.SkipUnless(openBao.Available && postgres.Available, openBao.SkipReason + postgres.SkipReason);
        var database = await CreateDatabaseAsync(RetiredEarlyDatabase);
        var name = TransitKeys.NewName();
        await TransitKeys.CreateAsync(openBao, name);
        var ownerOptions = await TransitKeys.OwnerAsync(openBao, name);
        await using (var owner = await OwningAsync(database, ownerOptions))
        {
            _ = owner.GetRequiredService<IDataSubjectKeyStore>().GetOrCreateKey(Guid.NewGuid().ToString());
        }

        await TransitKeys.RotateAsync(openBao, name);
        await TransitKeys.RetireBelowAsync(openBao, name, 2);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => OwningAsync(database, ownerOptions));
        Assert.Contains("IDataSubjectKeyRewrapper", failure.Message, StringComparison.Ordinal);
    }

    private static Task<ServiceProvider> OwningAsync(string database, OpenBaoTransitOptions masterKey) =>
        StartAsync(options =>
        {
            options.AddDomainEventsFrom(typeof(ClientRegistered).Assembly);
            options.UseMartenEventStore(database).ProvisionInfrastructure(InfrastructureProvisioning.AtStartup);
            options.UseGdpr(database, _ => new OpenBaoTransitMasterKey(masterKey), Retention, static subjectId => new ForgetSubject(subjectId));
        });

    private static async Task<ServiceProvider> StartAsync(Action<ThesseraOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddThessera(configure);
        var provider = services.BuildServiceProvider();

        try
        {
            foreach (var check in provider.GetServices<IStartupCheck>())
            {
                if (check.Phase == StartupPhase.BeforeHostedServicesStart
                    && check.GetType().Assembly == typeof(GdprExtensions).Assembly)
                {
                    await check.RunAsync(TestContext.Current.CancellationToken);
                }
            }

            return provider;
        }
        catch
        {
            await provider.DisposeAsync();
            throw;
        }
    }

    private async Task<string> CreateDatabaseAsync(string name)
    {
        var statement = name switch
        {
            RotationDatabase => "CREATE DATABASE " + RotationDatabase,
            RetiredEarlyDatabase => "CREATE DATABASE " + RetiredEarlyDatabase,
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };

        await using (var connection = new NpgsqlConnection(postgres.ConnectionString))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var create = new NpgsqlCommand(statement, connection);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        return new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = name }.ConnectionString;
    }

    private sealed record ForgetSubject(string SubjectId) : ICommand;
}
