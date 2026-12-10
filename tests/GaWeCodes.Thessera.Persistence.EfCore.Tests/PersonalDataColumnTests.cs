using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Privacy;
using GaWeCodes.Thessera.Core.DependencyInjection;
using GaWeCodes.Thessera.Gdpr;
using GaWeCodes.Thessera.Persistence.EfCore.StateStored;
using GaWeCodes.Thessera.Persistence.EfCore.StateStored.PersonalData;
using GaWeCodes.Thessera.Wolverine.Messaging.DomainEvents;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wolverine;

namespace GaWeCodes.Thessera.Tests;

public sealed class PersonalDataColumnTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly string _databaseFile =
        Path.Combine(Path.GetTempPath(), $"efcore-personal-data-{Guid.NewGuid():N}.db");

    private readonly InMemoryKeyStore _keyStore = new();

    private string ConnectionString => $"Data Source={_databaseFile}";

    [Fact]
    public async Task APersonalValueIsStoredAsCiphertext_AndReadBackAsItsValue()
    {
        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: true);
        var id = new CustomerId(Guid.NewGuid());

        await MutateAsync(host, id, _ => { }, create: true);

        var stored = await ReadColumnsAsync();
        Assert.Contains("\"$pd\"", stored.Name, StringComparison.Ordinal);
        Assert.DoesNotContain("Ada", stored.Name, StringComparison.Ordinal);
        Assert.Contains("\"$pd\"", stored.BirthYear, StringComparison.Ordinal);
        Assert.Equal("basic", stored.Tier);

        var customer = await LoadAsync(host, id);
        Assert.Equal("Ada Lovelace", customer.Name);
        Assert.Equal(1815, customer.BirthYear);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnUnchangedPersonalValueKeepsItsCiphertext_AndAChangedOneIsEncryptedAnew()
    {
        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: true);
        var id = new CustomerId(Guid.NewGuid());

        await MutateAsync(host, id, _ => { }, create: true);
        var registered = await ReadColumnsAsync();

        await MutateAsync(host, id, customer => customer.ChangeTier("gold"));
        var tiered = await ReadColumnsAsync();

        Assert.Equal("gold", tiered.Tier);
        Assert.Equal(registered.Name, tiered.Name);
        Assert.Equal(registered.BirthYear, tiered.BirthYear);

        await MutateAsync(host, id, customer => customer.Rename("Ada King"));
        var renamed = await ReadColumnsAsync();

        Assert.NotEqual(registered.Name, renamed.Name);
        Assert.DoesNotContain("Ada", renamed.Name, StringComparison.Ordinal);
        Assert.Equal(registered.BirthYear, renamed.BirthYear);
        Assert.Equal("Ada King", (await LoadAsync(host, id)).Name);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnErasedSubject_LoadsWithItsFallback_AndItsEraseCommandRemovesIt()
    {
        var probe = new ErasureProbe { RemovesTheCustomer = true };
        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: true, probe);
        var id = new CustomerId(Guid.NewGuid());

        await MutateAsync(host, id, _ => { }, create: true);
        await EraseAsync(host, id);

        var (name, birthYear) = await probe.Erased.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.Equal("erased", name);
        Assert.Equal(0, birthYear);
        await WaitUntilRemovedAsync(host, id);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnErasedSubject_KeepsAcceptingOtherChanges_ButRefusesNewPersonalData()
    {
        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: true);
        var id = new CustomerId(Guid.NewGuid());

        await MutateAsync(host, id, _ => { }, create: true);
        var registered = await ReadColumnsAsync();
        await EraseAsync(host, id);

        await MutateAsync(host, id, customer => customer.ChangeTier("gold"));
        var tiered = await ReadColumnsAsync();

        Assert.Equal("gold", tiered.Tier);
        Assert.Equal(registered.Name, tiered.Name);

        await Assert.ThrowsAsync<DataSubjectErasedException>(
            () => MutateAsync(host, id, customer => customer.Rename("Ada King")));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AnErasedSubject_CannotBeWrittenAgain_InANewAggregate()
    {
        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: true);
        var id = new CustomerId(Guid.NewGuid());

        await EraseAsync(host, id);

        await Assert.ThrowsAsync<DataSubjectErasedException>(
            () => MutateAsync(host, id, _ => { }, create: true));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task APersonalByteArray_IsStoredAsCiphertext_ReadBack_AndShreddedToItsFallback()
    {
        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: true);
        var id = new CustomerId(Guid.NewGuid());

        await MutateAsync(host, id, customer => customer.TakePhoto(new byte[] { 1, 2, 3 }), create: true);

        var stored = await ReadPhotoAsync();
        Assert.Contains(SubjectOf(id), stored, StringComparison.Ordinal);
        Assert.DoesNotContain("AQID", stored, StringComparison.Ordinal);
        var loaded = await LoadAsync(host, id);
        Assert.Equal(new byte[] { 1, 2, 3 }, loaded.CopyPhoto());

        await EraseAsync(host, id);

        var shredded = await LoadAsync(host, id);
        Assert.Equal(Array.Empty<byte>(), shredded.CopyPhoto());

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task APersonalByteArrayChangedInPlace_IsEncryptedAnew()
    {
        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: true);
        var id = new CustomerId(Guid.NewGuid());

        await MutateAsync(host, id, customer => customer.TakePhoto(new byte[] { 1, 2, 3 }), create: true);
        var taken = await ReadPhotoAsync();

        await MutateAsync(host, id, customer => customer.ChangeTier("gold"));
        Assert.Equal(taken, await ReadPhotoAsync());

        await MutateAsync(host, id, customer => customer.RetouchPhoto());

        Assert.NotEqual(taken, await ReadPhotoAsync());
        var retouched = await LoadAsync(host, id);
        Assert.Equal(new byte[] { 3, 2, 1 }, retouched.CopyPhoto());

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WithoutGdpr_ThePersonalColumnHoldsPlaintext_WhichGdprReadsAndEncryptsOnTheNextWrite()
    {
        var id = new CustomerId(Guid.NewGuid());

        using (var plain = await StartHostAsync<CustomerContext>(gdpr: false, createSchema: true))
        {
            await MutateAsync(plain, id, _ => { }, create: true);
            await plain.StopAsync(TestContext.Current.CancellationToken);
        }

        var legacy = await ReadColumnsAsync();
        Assert.Equal("Ada Lovelace", legacy.Name);
        Assert.Equal("1815", legacy.BirthYear);

        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: false);

        var customer = await LoadAsync(host, id);
        Assert.Equal("Ada Lovelace", customer.Name);
        Assert.Equal(1815, customer.BirthYear);

        await MutateAsync(host, id, customer => customer.ChangeTier("gold"));
        var tiered = await ReadColumnsAsync();

        Assert.Equal("gold", tiered.Tier);
        Assert.Contains("\"$pd\"", tiered.Name, StringComparison.Ordinal);
        Assert.Contains("\"$pd\"", tiered.BirthYear, StringComparison.Ordinal);

        var reloaded = await LoadAsync(host, id);
        Assert.Equal("Ada Lovelace", reloaded.Name);
        Assert.Equal(1815, reloaded.BirthYear);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task StartAsync_PersonalPropertyInAnIndex_ThrowsAtStartup()
    {
        using var host = BuildHost<CustomerContextWithIndexedName>(gdpr: true, new ErasureProbe());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("'CustomerState.Name' is part of an index", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APartOfTheState_IsEncryptedUnderItsOwnSubject_OrElseUnderTheSubjectHoldingIt()
    {
        using var host = await StartHostAsync<ContactBookContext>(gdpr: true, createSchema: true);
        var id = new CustomerId(Guid.NewGuid());
        var holder = new CustomerId(Guid.NewGuid());

        await MutateBookAsync(host, id, book =>
        {
            book.AttachCard(holder, "+41 79 000 00 00");
            book.AddNote("prefers mornings");
        }, create: true);

        var book = await ReadBookAsync();
        var note = await ReadNoteAsync();

        Assert.Contains(SubjectOf(holder), book[0], StringComparison.Ordinal);
        Assert.DoesNotContain("+41", book[0], StringComparison.Ordinal);
        Assert.Contains(SubjectOf(id), book[1], StringComparison.Ordinal);
        Assert.DoesNotContain("Main", book[1], StringComparison.Ordinal);
        Assert.Contains(SubjectOf(id), note[0], StringComparison.Ordinal);
        Assert.DoesNotContain("mornings", note[0], StringComparison.Ordinal);

        var loaded = await LoadBookAsync(host, id);
        Assert.Equal("+41 79 000 00 00", loaded.Card?.Phone);
        Assert.Equal("Main Street 1", loaded.Address?.Street);
        Assert.Equal("prefers mornings", Assert.Single(loaded.Notes).Text);

        await EraseAsync(host, holder);

        var afterErasure = await LoadBookAsync(host, id);
        Assert.Null(afterErasure.Card?.Phone);
        Assert.Equal("Main Street 1", afterErasure.Address?.Street);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WithoutGdpr_APartHoldsPlaintext_WhichAnyWriteOfItsAggregateEncrypts()
    {
        var id = new CustomerId(Guid.NewGuid());

        using (var plain = await StartHostAsync<ContactBookContext>(gdpr: false, createSchema: true))
        {
            await MutateBookAsync(plain, id, book => book.AddNote("prefers mornings"), create: true);
            await plain.StopAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal("Main Street 1", (await ReadBookAsync())[1]);
        Assert.Equal("prefers mornings", (await ReadNoteAsync())[0]);

        using var host = await StartHostAsync<ContactBookContext>(gdpr: true, createSchema: false);

        await MutateBookAsync(host, id, book => book.Relabel("family"));

        Assert.Contains(SubjectOf(id), (await ReadBookAsync())[1], StringComparison.Ordinal);
        Assert.Contains(SubjectOf(id), (await ReadNoteAsync())[0], StringComparison.Ordinal);

        var loaded = await LoadBookAsync(host, id);
        Assert.Equal("Main Street 1", loaded.Address?.Street);
        Assert.Equal("prefers mornings", Assert.Single(loaded.Notes).Text);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheBackfill_EncryptsThePlaintextOfEveryPart_WithoutRaisingTheVersion_AndThenFindsNothingLeft()
    {
        var id = new CustomerId(Guid.NewGuid());
        var holder = new CustomerId(Guid.NewGuid());

        using (var plain = await StartHostAsync<ContactBookContext>(gdpr: false, createSchema: true))
        {
            await MutateBookAsync(plain, id, book =>
            {
                book.AttachCard(holder, "+41 79 000 00 00");
                book.AddNote("prefers mornings");
            }, create: true);
            await plain.StopAsync(TestContext.Current.CancellationToken);
        }

        var version = await ReadBookVersionAsync();

        using var host = await StartHostAsync<ContactBookContext>(gdpr: true, createSchema: false);
        var backfill = host.Services.GetRequiredService<PersonalDataBackfillRunner<ContactBookContext>>();

        Assert.Equal(1, await backfill.EncryptPlaintextAsync(TestContext.Current.CancellationToken));

        var book = await ReadBookAsync();
        Assert.Contains(SubjectOf(holder), book[0], StringComparison.Ordinal);
        Assert.Contains(SubjectOf(id), book[1], StringComparison.Ordinal);
        Assert.Contains(SubjectOf(id), (await ReadNoteAsync())[0], StringComparison.Ordinal);
        Assert.Equal(version, await ReadBookVersionAsync());

        Assert.Equal(0, await backfill.EncryptPlaintextAsync(TestContext.Current.CancellationToken));

        var loaded = await LoadBookAsync(host, id);
        Assert.Equal("+41 79 000 00 00", loaded.Card?.Phone);
        Assert.Equal("Main Street 1", loaded.Address?.Street);
        Assert.Equal("prefers mornings", Assert.Single(loaded.Notes).Text);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThePlaintextOfAnErasedSubject_IsOverwritten_SoThatItReadsAsErased(bool byTheBackfill)
    {
        var id = new CustomerId(Guid.NewGuid());

        using (var plain = await StartHostAsync<CustomerContext>(gdpr: false, createSchema: true))
        {
            await MutateAsync(plain, id, _ => { }, create: true);
            await plain.StopAsync(TestContext.Current.CancellationToken);
        }

        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: false);
        await EraseAsync(host, id);

        if (byTheBackfill)
        {
            await host.Services.GetRequiredService<PersonalDataBackfillRunner<CustomerContext>>()
                .EncryptPlaintextAsync(TestContext.Current.CancellationToken);
        }
        else
        {
            await MutateAsync(host, id, customer => customer.ChangeTier("gold"));
        }

        var stored = await ReadColumnsAsync();
        Assert.Contains("\"$pd\"", stored.Name, StringComparison.Ordinal);
        Assert.DoesNotContain("Ada", stored.Name, StringComparison.Ordinal);
        Assert.DoesNotContain("1815", stored.BirthYear, StringComparison.Ordinal);

        var customer = await LoadAsync(host, id);
        Assert.Equal("erased", customer.Name);
        Assert.Equal(0, customer.BirthYear);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnAHostThatOnlyReadsKeys_PlaintextIsEncryptedWhereItsSubjectHasAKey_AndOtherwiseLeftAsItIs(bool subjectHasKey)
    {
        var id = new CustomerId(Guid.NewGuid());

        using (var plain = await StartHostAsync<CustomerContext>(gdpr: false, createSchema: true))
        {
            await MutateAsync(plain, id, _ => { }, create: true);
            await plain.StopAsync(TestContext.Current.CancellationToken);
        }

        if (subjectHasKey)
        {
            _keyStore.GetOrCreateKey(id.Value.ToString("D"));
        }

        using var host = await StartHostAsync<CustomerContext>(gdpr: true, createSchema: false, keysReadOnly: true);

        var rewritten = await host.Services.GetRequiredService<PersonalDataBackfillRunner<CustomerContext>>()
            .EncryptPlaintextAsync(TestContext.Current.CancellationToken);
        await MutateAsync(host, id, customer => customer.ChangeTier("gold"));

        var stored = await ReadColumnsAsync();
        Assert.Equal(subjectHasKey ? 1 : 0, rewritten);
        Assert.Equal("gold", stored.Tier);

        if (subjectHasKey)
        {
            Assert.Contains(SubjectOf(id), stored.Name, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal("Ada Lovelace", stored.Name);
        }

        Assert.Equal("Ada Lovelace", (await LoadAsync(host, id)).Name);

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheBackfill_WithoutGdpr_Throws()
    {
        using var host = await StartHostAsync<CustomerContext>(gdpr: false, createSchema: true);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.Services.GetRequiredService<PersonalDataBackfillRunner<CustomerContext>>()
                .EncryptPlaintextAsync(TestContext.Current.CancellationToken));

        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task StartAsync_PersonalPropertyInAPartWithoutAnySubject_ThrowsAtStartup()
    {
        using var host = BuildHost<AddressArchiveContext>(gdpr: true, new ErasureProbe());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains(
            "'PostalAddress.Street' has no [DataSubject] on its own type or on a type holding it",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartAsync_PersonalPropertyWithoutColumnName_ThrowsAtStartup()
    {
        using var host = BuildHost<CustomerContextWithUndeclaredNameColumn>(gdpr: true, new ErasureProbe());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("'CustomerState.Name'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartAsync_PersonalPropertyWithoutASetter_ThrowsAtStartup()
    {
        using var host = BuildHost<LockedCustomerContext>(gdpr: true, new ErasureProbe());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains(
            "'LockedCustomerState.Name' has no setter to restore the decrypted value through",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartAsync_AForeignConstructorParameterNamedLikeAPersonalOne_ThrowsAtStartup()
    {
        using var host = BuildHost<CustomerContextWithMisnamedBadge>(gdpr: true, new ErasureProbe());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => host.StartAsync(TestContext.Current.CancellationToken));

        Assert.Contains(
            "The constructor parameter 'name' of 'GaWeCodes.Thessera.Tests.MisnamedBadge'",
            exception.Message,
            StringComparison.Ordinal);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        try
        {
            File.Delete(_databaseFile);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static async Task<Customer> LoadAsync(IHost host, CustomerId id)
    {
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<Customer, CustomerId>>();
        var customer = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken);

        Assert.NotNull(customer);
        return customer!;
    }

    private static async Task WaitUntilRemovedAsync(IHost host, CustomerId id)
    {
        var deadline = DateTimeOffset.UtcNow + Timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            using var scope = host.Services.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IRepository<Customer, CustomerId>>();

            if (await repository.GetByIdAsync(id, TestContext.Current.CancellationToken) is null)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }

        Assert.Fail($"The customer {id.Value} was not removed within {Timeout}.");
    }

    private static async Task EraseAsync(IHost host, CustomerId id)
    {
        using var scope = host.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IDataSubjectEraser>()
            .EraseAsync(id, TestContext.Current.CancellationToken);
    }

    private static async Task MutateAsync(IHost host, CustomerId id, Action<Customer> mutate, bool create = false)
    {
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<Customer, CustomerId>>();

        Customer customer;

        if (create)
        {
            customer = Customer.Register(id, "Ada Lovelace", 1815);
            await repository.AddAsync(customer, TestContext.Current.CancellationToken);
        }
        else
        {
            customer = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken)
                ?? throw new InvalidOperationException("The customer was not found.");
        }

        mutate(customer);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
            .CommitAsync(TestContext.Current.CancellationToken);
    }

    private static string SubjectOf(CustomerId id) => $"\"sub\":\"{id.Value:D}\"";

    private static async Task<ContactBook> LoadBookAsync(IHost host, CustomerId id)
    {
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<ContactBook, CustomerId>>();
        var book = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken);

        Assert.NotNull(book);
        return book!;
    }

    private static async Task MutateBookAsync(IHost host, CustomerId id, Action<ContactBook> mutate, bool create = false)
    {
        using var scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<ContactBook, CustomerId>>();

        ContactBook book;

        if (create)
        {
            book = ContactBook.Open(id, "Main Street 1");
            await repository.AddAsync(book, TestContext.Current.CancellationToken);
        }
        else
        {
            book = await repository.GetByIdAsync(id, TestContext.Current.CancellationToken)
                ?? throw new InvalidOperationException("The contact book was not found.");
        }

        mutate(book);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
            .CommitAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string?[]> ReadBookAsync()
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT card_phone, address_street FROM contact_books";

        return await ReadRowAsync(command);
    }

    private async Task<string?[]> ReadNoteAsync()
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT text FROM contact_notes";

        return await ReadRowAsync(command);
    }

    private async Task<object?> ReadBookVersionAsync()
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT version FROM contact_books";

        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string?[]> ReadRowAsync(SqliteCommand command)
    {
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));

        var row = new string?[reader.FieldCount];

        for (var ordinal = 0; ordinal < row.Length; ordinal++)
        {
            row[ordinal] = await reader.IsDBNullAsync(ordinal, TestContext.Current.CancellationToken)
                ? null
                : reader.GetString(ordinal);
        }

        return row;
    }

    private async Task<string> ReadPhotoAsync()
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT photo FROM customers";

        return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private async Task<StoredCustomer> ReadColumnsAsync()
    {
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, birth_year, tier FROM customers";

        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));

        return new StoredCustomer(reader.GetString(0), reader.GetString(1), reader.GetString(2));
    }

    private async Task<IHost> StartHostAsync<TContext>(bool gdpr, bool createSchema, ErasureProbe? probe = null, bool keysReadOnly = false)
        where TContext : DbContext
    {
        var host = BuildHost<TContext>(gdpr, probe ?? new ErasureProbe(), keysReadOnly);
        await host.StartAsync(TestContext.Current.CancellationToken);

        if (createSchema)
        {
            using var scope = host.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<TContext>();

            await context.Database.ExecuteSqlRawAsync(
                context.Database.GenerateCreateScript(),
                TestContext.Current.CancellationToken);
        }

        return host;
    }

    private IHost BuildHost<TContext>(bool gdpr, ErasureProbe probe, bool keysReadOnly = false)
        where TContext : DbContext
    {
        var builder = Host.CreateApplicationBuilder();

        builder.AddThessera(options =>
        {
            options
                .AddDomainEventsFrom(typeof(CustomerRegistered).Assembly)
                .UsePersistence(new EfCorePersistenceAdapter<TContext>(
                    new SqliteDatabaseDriver(),
                    ConnectionString,
                    static context => context.ConfigureWarnings(static warnings =>
                        warnings.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))))
                    .ProvisionInfrastructure(InfrastructureProvisioning.AtStartup)
                .CustomizeWolverine(wolverine =>
                {
                    wolverine.Durability.Mode = DurabilityMode.Solo;
                    wolverine.ApplicationAssembly = typeof(DomainEventEnvelopeHandler).Assembly;
                });

            if (gdpr && keysReadOnly)
            {
                options.UseGdprReadOnly(_ => _keyStore);
            }
            else if (gdpr)
            {
                options.UseGdpr(
                    _ => _keyStore,
                    TimeSpan.FromDays(30),
                    static subjectId => new ForgetCustomer(new CustomerId(Guid.Parse(subjectId))));
            }
        });

        builder.Services.AddSingleton(probe);
        builder.Services.AddScoped<ICommandHandler<ForgetCustomer>, ForgetCustomerHandler>();

        return builder.Build();
    }

    private sealed record StoredCustomer(string Name, string BirthYear, string Tier);
}
