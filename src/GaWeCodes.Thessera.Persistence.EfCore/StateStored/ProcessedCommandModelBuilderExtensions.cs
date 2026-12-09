using Microsoft.EntityFrameworkCore;

namespace GaWeCodes.Thessera.Persistence.EfCore.StateStored;

/// <summary>
/// Maps the table in which the state store remembers the policy commands it has already processed.
/// </summary>
public static class ProcessedCommandModelBuilderExtensions
{
    internal const string TableName = "thessera_processed_commands";

    /// <summary>
    /// Maps the <c>thessera_processed_commands</c> table into the write context, so a policy retry
    /// skips the commands that already committed; the table itself comes with your next migration.
    /// </summary>
    /// <param name="modelBuilder">The write context's model being built.</param>
    /// <param name="schema">The schema of the table, or <see langword="null"/> for the context's default.</param>
    /// <returns>The same <paramref name="modelBuilder"/>, so the call can be chained.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="modelBuilder"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// A host that registers a domain-event policy refuses to start while its write context lacks
    /// this mapping.
    /// </remarks>
    public static ModelBuilder MapThesseraProcessedCommands(this ModelBuilder modelBuilder, string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ProcessedCommandRow>(entity =>
        {
            entity.ToTable(TableName, schema);
            entity.HasKey(row => row.CommandId);
            entity.Property(row => row.CommandId).HasColumnName("command_id").ValueGeneratedNever();
            entity.Property(row => row.ProcessedAt).HasColumnName("processed_at");
            entity.HasIndex(row => row.ProcessedAt).HasDatabaseName($"ix_{TableName}_processed_at");
        });

        return modelBuilder;
    }
}
