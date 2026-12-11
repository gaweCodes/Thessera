using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection.Extensibility;
using GaWeCodes.Thessera.Core.Messaging.DomainEvents;
using GaWeCodes.Thessera.Core.Startup;
using GaWeCodes.Thessera.Gdpr.Encryption;
using GaWeCodes.Thessera.Gdpr.Erasure;
using GaWeCodes.Thessera.Gdpr.KeyStore;
using Microsoft.Extensions.DependencyInjection;
using Wolverine;

namespace GaWeCodes.Thessera.Gdpr.Setup;

internal sealed class GdprFeatureAdapter : IFeatureAdapter
{
    private readonly Func<IServiceProvider, IDataSubjectKeyReader>? _reader;
    private readonly Func<IServiceProvider, IDataSubjectKeyStore>? _store;
    private readonly string? _postgresConnectionString;
    private readonly Func<IServiceProvider, IMasterKey>? _masterKey;
    private readonly TimeSpan _tombstoneRetention;
    private readonly Func<string, ICommand>? _eraseCommand;

    private GdprFeatureAdapter(
        string description,
        Func<IServiceProvider, IDataSubjectKeyReader>? reader,
        Func<IServiceProvider, IDataSubjectKeyStore>? store,
        string? postgresConnectionString,
        Func<IServiceProvider, IMasterKey>? masterKey,
        TimeSpan tombstoneRetention,
        Func<string, ICommand>? eraseCommand)
    {
        Description = description;
        _reader = reader;
        _store = store;
        _postgresConnectionString = postgresConnectionString;
        _masterKey = masterKey;
        _tombstoneRetention = tombstoneRetention;
        _eraseCommand = eraseCommand;
    }

    public string Description { get; }

    public static GdprFeatureAdapter Owning(
        string description,
        Func<IServiceProvider, IDataSubjectKeyStore> store,
        string? postgresConnectionString,
        Func<IServiceProvider, IMasterKey>? masterKey,
        TimeSpan tombstoneRetention,
        Func<string, ICommand> eraseCommand) =>
        new(description, reader: null, store, postgresConnectionString, masterKey, tombstoneRetention, eraseCommand);

    public static GdprFeatureAdapter ReadOnly(
        string description,
        Func<IServiceProvider, IDataSubjectKeyReader> reader,
        string? postgresConnectionString,
        Func<IServiceProvider, IMasterKey>? masterKey) =>
        new(description, reader, store: null, postgresConnectionString, masterKey, TimeSpan.Zero, eraseCommand: null);

    public void Register(FeatureRegistrationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var services = context.Services;
        var owning = _store is not null;

        if (_store is { } createStore)
        {
            RegisterOwnership(services, createStore);
        }
        else
        {
            var createReader = _reader!;
            services.AddSingleton(createReader);
            services.AddSingleton(provider => new DataSubjectKeys(
                provider.GetRequiredService<IDataSubjectKeyReader>(),
                store: null,
                provider.GetRequiredService<TimeProvider>()));
        }

        services.AddSingleton<IDataSubjectKeyCheck>(provider =>
            new DataSubjectKeyCheck(provider.GetRequiredService<IDataSubjectKeyReader>()));
        services.AddSingleton<IJsonSerializationContributor>(provider =>
            new PersonalDataContributor(provider.GetRequiredService<DataSubjectKeys>()));
        services.AddSingleton<IPersonalDataProtector>(provider =>
            new PersonalDataProtector(provider.GetRequiredService<DataSubjectKeys>()));
        services.AddSingleton<IStartupCheck>(provider => new PersonalDataContractCheck(
            provider.GetRequiredService<DomainEventTypeRegistry>(),
            provider.GetRequiredService<IWiringSnapshot>(),
            owning));

        if (_postgresConnectionString is { } connectionString)
        {
            services.AddSingleton<IStartupCheck>(_ => new KeyStoreSchemaCheck(
                connectionString,
                owning,
                owning && context.ProvisionsInfrastructure));
        }

        if (_postgresConnectionString is { } keyStore && _masterKey is { } createMasterKey)
        {
            RegisterMasterKey(services, keyStore, createMasterKey, owning);
        }
    }

    private static void RegisterMasterKey(
        IServiceCollection services,
        string connectionString,
        Func<IServiceProvider, IMasterKey> createMasterKey,
        bool owning)
    {
        services.AddSingleton(createMasterKey);
        services.AddSingleton<IStartupCheck>(provider =>
            new MasterKeyCheck(connectionString, provider.GetRequiredService<IMasterKey>()));

        if (owning)
        {
            services.AddSingleton<IDataSubjectKeyRewrapper>(provider =>
                new PostgresDataSubjectKeyRewrapper(connectionString, provider.GetRequiredService<IMasterKey>()));
        }
    }

    private void RegisterOwnership(IServiceCollection services, Func<IServiceProvider, IDataSubjectKeyStore> createStore)
    {
        var retention = _tombstoneRetention;

        services.AddSingleton(createStore);
        services.AddSingleton<IDataSubjectKeyReader>(provider => provider.GetRequiredService<IDataSubjectKeyStore>());
        services.AddSingleton(provider => new DataSubjectKeys(
            provider.GetRequiredService<IDataSubjectKeyReader>(),
            provider.GetRequiredService<IWiringSnapshot>().RunsAsMaintenanceJob
                ? null
                : provider.GetRequiredService<IDataSubjectKeyStore>(),
            provider.GetRequiredService<TimeProvider>()));

        services.AddSingleton(new ErasureCommandFactory(_eraseCommand!));
        services.AddScoped<IDataSubjectEraser>(provider => new DataSubjectEraser(
            provider.GetRequiredService<IDataSubjectKeyStore>(),
            provider.GetRequiredService<DataSubjectKeys>(),
            provider.GetRequiredService<IMessageBus>(),
            provider.GetRequiredService<TimeProvider>()));

        services.AddSingleton<IWolverineExtension>(_ => new GdprWolverineExtension());
        services.AddSingleton<IStartupCheck>(provider => new TombstoneReapplication(
            provider.GetRequiredService<IDataSubjectKeyStore>(),
            provider.GetRequiredService<IWiringSnapshot>(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<TimeProvider>(),
            retention));
    }
}
