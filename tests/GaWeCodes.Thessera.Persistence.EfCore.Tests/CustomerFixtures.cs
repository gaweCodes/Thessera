using System.Diagnostics.CodeAnalysis;
using GaWeCodes.Thessera.Application.Cqrs;
using GaWeCodes.Thessera.Application.Persistence;
using GaWeCodes.Thessera.Application.Results;
using GaWeCodes.Thessera.Domain.Aggregates;
using GaWeCodes.Thessera.Domain.Entities;
using GaWeCodes.Thessera.Domain.Events;
using GaWeCodes.Thessera.Domain.Naming;
using GaWeCodes.Thessera.Domain.Privacy;
using GaWeCodes.Thessera.Persistence.EfCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GaWeCodes.Thessera.Tests;

public readonly record struct CustomerId(Guid Value) : IEntityKey<Guid>
{
    public bool IsEmpty => Value == Guid.Empty;
}

[EventName("customer-registered-v1")]
public sealed record CustomerRegistered(
    [property: DataSubject] CustomerId CustomerId,
    [property: PersonalData] string Name,
    [property: PersonalData] int BirthYear) : DomainEvent;

[EventName("customer-renamed-v1")]
public sealed record CustomerRenamed(
    [property: DataSubject] CustomerId CustomerId,
    [property: PersonalData] string Name) : DomainEvent;

[EventName("customer-tier-changed-v1")]
public sealed record CustomerTierChanged(CustomerId CustomerId, string Tier) : DomainEvent;

[EventName("customer-forgotten-v1")]
public sealed record CustomerForgotten(CustomerId CustomerId) : DomainEvent;

[EventName("customer-photo-taken-v1")]
public sealed record CustomerPhotoTaken(
    [property: DataSubject] CustomerId CustomerId,
    [property: PersonalData] ReadOnlyMemory<byte> Photo) : DomainEvent;

[EventName("customer-photo-retouched-v1")]
public sealed record CustomerPhotoRetouched(CustomerId CustomerId) : DomainEvent;

public sealed record CustomerState(
    [property: DataSubject] CustomerId Id,
    [property: PersonalData(Fallback = "erased")] string? Name) : AggregateState<CustomerState, CustomerId>
{
    [PersonalData]
    public int BirthYear { get; init; }

    public string Tier { get; init; } = "basic";

    [PersonalData(Fallback = "")]
    [SuppressMessage(
        "Performance",
        "CA1819:Properties should not return arrays",
        Justification = "A personal byte array is found and encrypted through its public property; see ADR 0039.")]
    public byte[]? Photo { get; init; }

    public static CustomerState Empty => new(default, null);

    public override CustomerState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        CustomerRegistered registered => this with
        {
            Id = registered.CustomerId,
            Name = registered.Name,
            BirthYear = registered.BirthYear,
        },
        CustomerRenamed renamed => this with { Name = renamed.Name },
        CustomerTierChanged changed => this with { Tier = changed.Tier },
        CustomerPhotoTaken taken => this with { Photo = taken.Photo.ToArray() },
        CustomerPhotoRetouched => Retouched(),
        _ => this,
    };

    private CustomerState Retouched()
    {
        Photo?.AsSpan().Reverse();
        return this;
    }
}

[AggregateName("customer")]
public sealed class Customer : AggregateRoot<CustomerId, CustomerState>
{
    private Customer() : base(CustomerState.Empty)
    {
    }

    public string? Name => State.Name;

    public int BirthYear => State.BirthYear;

    public string Tier => State.Tier;

    public static Customer Register(CustomerId id, string name, int birthYear)
    {
        var customer = new Customer();
        customer.RaiseEvent(new CustomerRegistered(id, name, birthYear));
        return customer;
    }

    public void Rename(string name) => RaiseEvent(new CustomerRenamed(Id, name));

    public void ChangeTier(string tier) => RaiseEvent(new CustomerTierChanged(Id, tier));

    public byte[]? CopyPhoto() => State.Photo?.ToArray();

    public void TakePhoto(ReadOnlyMemory<byte> photo) => RaiseEvent(new CustomerPhotoTaken(Id, photo));

    public void RetouchPhoto() => RaiseEvent(new CustomerPhotoRetouched(Id));

    public void Forget() => RaiseEvent(new CustomerForgotten(Id));
}

public sealed record ForgetCustomer(CustomerId Id) : ICommand;

public sealed class ErasureProbe
{
    private readonly TaskCompletionSource<(string? Name, int BirthYear)> _erased =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool RemovesTheCustomer { get; init; }

    public Task<(string? Name, int BirthYear)> Erased => _erased.Task;

    public void Record(string? name, int birthYear) => _erased.TrySetResult((name, birthYear));
}

public sealed class ForgetCustomerHandler(
    IRepository<Customer, CustomerId> repository,
    IUnitOfWork unitOfWork,
    ErasureProbe probe) : ICommandHandler<ForgetCustomer>
{
    public async Task<Result> HandleAsync(ForgetCustomer command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (probe.RemovesTheCustomer && await repository.GetByIdAsync(command.Id, cancellationToken) is { } customer)
        {
            probe.Record(customer.Name, customer.BirthYear);
            customer.Forget();
            await repository.RemoveAsync(customer, cancellationToken);
            await unitOfWork.CommitAsync(cancellationToken);
        }

        return Result.Success();
    }
}

public sealed record ContactCard(
    [property: DataSubject] CustomerId Holder,
    [property: PersonalData] string Phone);

public sealed record PostalAddress([property: PersonalData] string Street);

public sealed record ContactNote(Guid Id, [property: PersonalData] string Text);

[EventName("contact-book-opened-v1")]
public sealed record ContactBookOpened(
    [property: DataSubject] CustomerId BookId,
    [property: PersonalData] string Street) : DomainEvent;

[EventName("contact-card-attached-v1")]
public sealed record ContactCardAttached(
    CustomerId BookId,
    [property: DataSubject] CustomerId Holder,
    [property: PersonalData] string Phone) : DomainEvent;

[EventName("contact-note-added-v1")]
public sealed record ContactNoteAdded(
    [property: DataSubject] CustomerId BookId,
    Guid NoteId,
    [property: PersonalData] string Text) : DomainEvent;

[EventName("contact-book-relabelled-v1")]
public sealed record ContactBookRelabelled(CustomerId BookId, string Label) : DomainEvent;

public sealed record ContactBookState([property: DataSubject] CustomerId Id)
    : AggregateState<ContactBookState, CustomerId>
{
    public string Label { get; init; } = "contacts";

    public ContactCard? Card { get; init; }

    public PostalAddress? Address { get; init; }

    public IReadOnlyCollection<ContactNote> Notes { get; init; } = new List<ContactNote>();

    public static ContactBookState Empty => new(default(CustomerId));

    public override ContactBookState Apply(IDomainEvent domainEvent) => domainEvent switch
    {
        ContactBookOpened opened => this with { Id = opened.BookId, Address = new PostalAddress(opened.Street) },
        ContactCardAttached attached => this with { Card = new ContactCard(attached.Holder, attached.Phone) },
        ContactNoteAdded added => this with { Notes = Notes.Append(new ContactNote(added.NoteId, added.Text)).ToList() },
        ContactBookRelabelled relabelled => this with { Label = relabelled.Label },
        _ => this,
    };
}

[AggregateName("contact-book")]
public sealed class ContactBook : AggregateRoot<CustomerId, ContactBookState>
{
    private ContactBook() : base(ContactBookState.Empty)
    {
    }

    public ContactCard? Card => State.Card;

    public PostalAddress? Address => State.Address;

    public IReadOnlyCollection<ContactNote> Notes => State.Notes;

    public static ContactBook Open(CustomerId id, string street)
    {
        var book = new ContactBook();
        book.RaiseEvent(new ContactBookOpened(id, street));
        return book;
    }

    public void AttachCard(CustomerId holder, string phone) => RaiseEvent(new ContactCardAttached(Id, holder, phone));

    public void AddNote(string text) => RaiseEvent(new ContactNoteAdded(Id, Guid.NewGuid(), text));

    public void Relabel(string label) => RaiseEvent(new ContactBookRelabelled(Id, label));
}

public sealed record AddressArchiveState(CustomerId Id) : AggregateState<AddressArchiveState, CustomerId>
{
    public PostalAddress? Address { get; init; }

    public override AddressArchiveState Apply(IDomainEvent domainEvent) => this;
}

public sealed record LockedCustomerState([property: DataSubject] CustomerId Id)
    : AggregateState<LockedCustomerState, CustomerId>
{
    [PersonalData]
    public string? Name { get; }

    public static LockedCustomerState Empty => new(default(CustomerId));

    public override LockedCustomerState Apply(IDomainEvent domainEvent) => this;
}

public sealed class MisnamedBadge(Guid id, string name)
{
    public Guid Id { get; } = id;

    public string Label { get; } = name;
}
public sealed class CustomerContext(DbContextOptions<CustomerContext> options) : DbContext(options)
{
    public DbSet<CustomerState> Customers => Set<CustomerState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<CustomerState>(entity => CustomerMapping.Map(entity, nameColumn: true));
        modelBuilder.ApplyEntityKeyConversions();
    }
}

public sealed class CustomerContextWithIndexedName(DbContextOptions<CustomerContextWithIndexedName> options)
    : DbContext(options)
{
    public DbSet<CustomerState> Customers => Set<CustomerState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<CustomerState>(entity =>
        {
            CustomerMapping.Map(entity, nameColumn: true);
            entity.HasIndex(state => state.Name);
        });
        modelBuilder.ApplyEntityKeyConversions();
    }
}

public sealed class CustomerContextWithUndeclaredNameColumn(
    DbContextOptions<CustomerContextWithUndeclaredNameColumn> options) : DbContext(options)
{
    public DbSet<CustomerState> Customers => Set<CustomerState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<CustomerState>(entity => CustomerMapping.Map(entity, nameColumn: false));
        modelBuilder.ApplyEntityKeyConversions();
    }
}

public sealed class ContactBookContext(DbContextOptions<ContactBookContext> options) : DbContext(options)
{
    public DbSet<ContactBookState> ContactBooks => Set<ContactBookState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ContactBookState>(entity =>
        {
            entity.ToTable("contact_books");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).HasColumnName("id");
            entity.Property(state => state.Version).HasColumnName("version").IsConcurrencyToken();
            entity.Property(state => state.Label).HasColumnName("label");

            entity.OwnsOne(state => state.Card, card =>
            {
                card.Property(c => c.Holder).HasColumnName("card_holder");
                card.Property(c => c.Phone).HasColumnName("card_phone");
            });

            entity.OwnsOne(state => state.Address, address =>
                address.Property(a => a.Street).HasColumnName("address_street"));

            entity.OwnsMany(state => state.Notes, notes =>
            {
                notes.ToTable("contact_notes");
                notes.WithOwner().HasForeignKey("book_id");
                notes.HasKey(note => note.Id);
                notes.Property(note => note.Id).HasColumnName("id");
                notes.Property(note => note.Text).HasColumnName("text");
            });
        });
        modelBuilder.ApplyEntityKeyConversions();
    }
}

public sealed class AddressArchiveContext(DbContextOptions<AddressArchiveContext> options) : DbContext(options)
{
    public DbSet<AddressArchiveState> Archives => Set<AddressArchiveState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<AddressArchiveState>(entity =>
        {
            entity.ToTable("address_archives");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).HasColumnName("id");
            entity.Property(state => state.Version).HasColumnName("version").IsConcurrencyToken();

            entity.OwnsOne(state => state.Address, address =>
                address.Property(a => a.Street).HasColumnName("address_street"));
        });
        modelBuilder.ApplyEntityKeyConversions();
    }
}

public sealed class LockedCustomerContext(DbContextOptions<LockedCustomerContext> options) : DbContext(options)
{
    public DbSet<LockedCustomerState> Customers => Set<LockedCustomerState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<LockedCustomerState>(entity =>
        {
            entity.ToTable("locked_customers");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).HasColumnName("id");
            entity.Property(state => state.Version).HasColumnName("version").IsConcurrencyToken();
            entity.Property(state => state.Name).HasColumnName("name");
        });
        modelBuilder.ApplyEntityKeyConversions();
    }
}

public sealed class CustomerContextWithMisnamedBadge(DbContextOptions<CustomerContextWithMisnamedBadge> options)
    : DbContext(options)
{
    public DbSet<CustomerState> Customers => Set<CustomerState>();

    public DbSet<MisnamedBadge> Badges => Set<MisnamedBadge>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<CustomerState>(entity => CustomerMapping.Map(entity, nameColumn: true));
        modelBuilder.Entity<MisnamedBadge>(entity =>
        {
            entity.ToTable("badges");
            entity.HasKey(badge => badge.Id);
            entity.Property(badge => badge.Id).HasColumnName("id");
            entity.Property(badge => badge.Label).HasColumnName("label");
        });
        modelBuilder.ApplyEntityKeyConversions();
    }
}
internal static class CustomerMapping
{
    public static void Map(EntityTypeBuilder<CustomerState> entity, bool nameColumn)
    {
        entity.ToTable("customers");
        entity.HasKey(state => state.Id);
        entity.Property(state => state.Id).HasColumnName("id");
        entity.Property(state => state.Version).HasColumnName("version").IsConcurrencyToken();
        entity.Property(state => state.BirthYear).HasColumnName("birth_year");
        entity.Property(state => state.Tier).HasColumnName("tier");
        entity.Property(state => state.Photo).HasColumnName("photo");

        if (nameColumn)
        {
            entity.Property(state => state.Name).HasColumnName("name");
        }
    }
}
