using GaWeCodes.Thessera.Persistence.EfCore.Postgres.ReadModels;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GaWeCodes.Thessera.Tests;

[Collection(PostgreSqlCollectionDefinition.Name)]
public sealed class PostgresShadowTableTests(PostgreSqlFixture fixture)
{
    private const string ShadowDatabase = "shadow_table";

    [Fact]
    public async Task Swap_ReplacesTheRows_AndKeepsTheIndexNamesTheModelKnows()
    {
        await using var context = await FreshContextAsync();
        context.Rows.Add(Row("stale", ShadowStatus.Retired));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var indexesBefore = await IndexNamesAsync(context);
        var rebuilt = new[] { Row("first", ShadowStatus.Active, note: null), Row("second", ShadowStatus.Retired) };

        var table = new PostgresShadowTable<ShadowContext, ShadowRow>(context);
        await table.BeginAsync(TestContext.Current.CancellationToken);
        await table.WriteAsync(rebuilt, TestContext.Current.CancellationToken);
        await table.SwapAsync(TestContext.Current.CancellationToken);

        context.ChangeTracker.Clear();
        var rows = await context.Rows.OrderBy(row => row.Name).ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(rebuilt.Select(row => (row.Id, row.Name, row.Status, row.Note, row.ChangedAt)), rows.Select(row => (row.Id, row.Name, row.Status, row.Note, row.ChangedAt)));
        Assert.Equal(indexesBefore, await IndexNamesAsync(context));
        Assert.False(await ShadowExistsAsync(context));
    }

    [Fact]
    public async Task Swap_KeepsTheUniqueIndexInForce()
    {
        await using var context = await FreshContextAsync();

        var table = new PostgresShadowTable<ShadowContext, ShadowRow>(context);
        await table.BeginAsync(TestContext.Current.CancellationToken);
        await table.WriteAsync([Row("taken", ShadowStatus.Active)], TestContext.Current.CancellationToken);
        await table.SwapAsync(TestContext.Current.CancellationToken);

        context.Rows.Add(Row("taken", ShadowStatus.Active));

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Abort_LeavesTheLiveTableUntouched()
    {
        await using var context = await FreshContextAsync();
        var live = Row("live", ShadowStatus.Active);
        context.Rows.Add(live);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var table = new PostgresShadowTable<ShadowContext, ShadowRow>(context);
        await table.BeginAsync(TestContext.Current.CancellationToken);
        await table.WriteAsync([Row("discarded", ShadowStatus.Active)], TestContext.Current.CancellationToken);
        await table.AbortAsync(TestContext.Current.CancellationToken);

        context.ChangeTracker.Clear();

        Assert.Equal([live.Id], await context.Rows.Select(row => row.Id).ToListAsync(TestContext.Current.CancellationToken));
        Assert.False(await ShadowExistsAsync(context));
    }

    [Fact]
    public async Task Begin_ReplacesAShadowThatAnEarlierRunLeftBehind()
    {
        await using var context = await FreshContextAsync();
        var crashed = new PostgresShadowTable<ShadowContext, ShadowRow>(context);
        await crashed.BeginAsync(TestContext.Current.CancellationToken);
        await crashed.WriteAsync([Row("from the crashed run", ShadowStatus.Active)], TestContext.Current.CancellationToken);
        var kept = Row("from the second run", ShadowStatus.Active);

        var table = new PostgresShadowTable<ShadowContext, ShadowRow>(context);
        await table.BeginAsync(TestContext.Current.CancellationToken);
        await table.WriteAsync([kept], TestContext.Current.CancellationToken);
        await table.SwapAsync(TestContext.Current.CancellationToken);

        Assert.Equal([kept.Id], await context.Rows.Select(row => row.Id).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Swap_LetsAnIdentityContinueAfterTheHighestCopiedValue()
    {
        await using var context = await FreshContextAsync();

        var table = new PostgresShadowTable<ShadowContext, NumberedRow>(context);
        await table.BeginAsync(TestContext.Current.CancellationToken);
        await table.WriteAsync([new NumberedRow { Id = 5, Label = "five" }, new NumberedRow { Id = 9, Label = "nine" }], TestContext.Current.CancellationToken);
        await table.SwapAsync(TestContext.Current.CancellationToken);

        var added = new NumberedRow { Label = "next" };
        context.Numbered.Add(added);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(10, added.Id);
    }

    [Fact]
    public async Task Begin_RefusesATableThatAForeignKeyInvolves()
    {
        await using var context = await FreshContextAsync();

        var table = new PostgresShadowTable<ShadowContext, LinkedChild>(context);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => table.BeginAsync(TestContext.Current.CancellationToken));

        Assert.Contains("foreign key", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_RefusesAReadModelWithOwnedTypes()
    {
        using var context = new ShadowContext(Options("Host=unused"));

        var exception = Assert.Throws<InvalidOperationException>(() => new PostgresShadowTable<ShadowContext, OwningRow>(context));

        Assert.Contains("owned", exception.Message, StringComparison.Ordinal);
    }

    private static ShadowRow Row(string name, ShadowStatus status, string? note = "note") => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Status = status,
        Note = note,
        ChangedAt = new DateTimeOffset(2025, 3, 14, 15, 9, 26, TimeSpan.Zero),
    };

    private static async Task<List<string>> IndexNamesAsync(ShadowContext context) =>
        await context.Database
            .SqlQuery<string>($"SELECT indexname AS \"Value\" FROM pg_indexes WHERE tablename = 'shadow_rows' ORDER BY indexname")
            .ToListAsync(TestContext.Current.CancellationToken);

    private static Task<bool> ShadowExistsAsync(ShadowContext context) =>
        context.Database
            .SqlQuery<bool>($"SELECT to_regclass('shadow_rows_shadow') IS NOT NULL AS \"Value\"")
            .SingleAsync(TestContext.Current.CancellationToken);

    private static DbContextOptions<ShadowContext> Options(string connectionString) =>
        new DbContextOptionsBuilder<ShadowContext>().UseNpgsql(connectionString).Options;

    private async Task<ShadowContext> FreshContextAsync()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        var connectionString = new NpgsqlConnectionStringBuilder(fixture.ConnectionString) { Database = ShadowDatabase }.ConnectionString;
        var context = new ShadowContext(Options(connectionString));

        await context.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        return context;
    }
}

public enum ShadowStatus
{
    Active,
    Retired,
}

public sealed class ShadowRow
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public ShadowStatus Status { get; set; }

    public string? Note { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}

public sealed class NumberedRow
{
    public long Id { get; set; }

    public required string Label { get; set; }
}

public sealed class LinkedParent
{
    public Guid Id { get; set; }
}

public sealed class LinkedChild
{
    public Guid Id { get; set; }

    public Guid ParentId { get; set; }
}

public sealed class OwningRow
{
    public Guid Id { get; set; }

    public required OwnedPart Part { get; set; }
}

public sealed class OwnedPart
{
    public required string Value { get; set; }
}

public sealed class ShadowContext(DbContextOptions<ShadowContext> options) : DbContext(options)
{
    public DbSet<ShadowRow> Rows => Set<ShadowRow>();

    public DbSet<NumberedRow> Numbered => Set<NumberedRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ShadowRow>(row =>
        {
            row.ToTable("shadow_rows");
            row.Property(entity => entity.Status).HasConversion<string>();
            row.HasIndex(entity => entity.Name).IsUnique();
            row.HasIndex(entity => entity.Status);
        });

        modelBuilder.Entity<NumberedRow>().ToTable("numbered_rows");

        modelBuilder.Entity<LinkedParent>().ToTable("linked_parents");
        modelBuilder.Entity<LinkedChild>(child =>
        {
            child.ToTable("linked_children");
            child.HasOne<LinkedParent>().WithMany().HasForeignKey(entity => entity.ParentId);
        });

        modelBuilder.Entity<OwningRow>(owning =>
        {
            owning.ToTable("owning_rows");
            owning.OwnsOne(entity => entity.Part);
        });
    }
}
