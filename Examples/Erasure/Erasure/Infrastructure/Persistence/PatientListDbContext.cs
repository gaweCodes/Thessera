using Microsoft.EntityFrameworkCore;

namespace Erasure;

/// <summary>
/// The read side for patients, a table of its own beside the write side's <c>patients</c>. A read
/// model holds personal data too, so an erasure has to reach it: <see cref="PatientProjection"/>
/// deletes the patient's row when <see cref="PatientErased"/> arrives.
/// </summary>
public sealed class PatientListDbContext(DbContextOptions<PatientListDbContext> options) : DbContext(options)
{
    public DbSet<PatientListRow> Patients => Set<PatientListRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<PatientListRow>(entity =>
        {
            entity.ToTable("patient_list");
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).HasColumnName("id");
            entity.Property(row => row.Name).HasColumnName("name");
            entity.Property(row => row.RegisteredAt).HasColumnName("registered_at");
            entity.Property(row => row.ReadingIds).HasColumnName("reading_ids");
            entity.Property(row => row.Version).HasColumnName("version");
            entity.HasIndex(row => row.RegisteredAt).HasDatabaseName("ix_patient_list_registered_at");
        });
    }
}
