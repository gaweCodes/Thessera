using GaWeCodes.Thessera.Persistence.EfCore;
using GaWeCodes.Thessera.Persistence.EfCore.StateStored;
using Microsoft.EntityFrameworkCore;

namespace ErasureWithMessaging;

public sealed class ErasureDbContext(DbContextOptions<ErasureDbContext> options) : DbContext(options)
{
    public DbSet<PatientState> Patients => Set<PatientState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<PatientState>(entity =>
        {
            entity.ToTable("patients");
            entity.HasKey(state => state.Id);
            entity.Property(state => state.Id).HasColumnName("id");
            entity.Property(state => state.Name).HasColumnName("name");
            entity.Property(state => state.RegisteredAt).HasColumnName("registered_at");
            entity.Property(state => state.Version).HasColumnName("version").IsConcurrencyToken();

            entity.OwnsMany(state => state.Readings, readings =>
            {
                readings.ToTable("patient_readings");
                readings.WithOwner().HasForeignKey("patient_id");
                readings.HasKey(reading => reading.Id);
                readings.Property(reading => reading.Id).HasColumnName("id");
                readings.Property(reading => reading.AssignedAt).HasColumnName("assigned_at");
            });
        });

        modelBuilder.MapThesseraProcessedCommands();
        modelBuilder.ApplyEntityKeyConversions();
    }
}
