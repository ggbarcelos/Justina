using Microsoft.EntityFrameworkCore;

namespace Justina.Api.Infrastructure.Persistence;

public sealed class JustinaDbContext(DbContextOptions<JustinaDbContext> options) : DbContext(options)
{
    public const string SchemaName = "justina";

    public DbSet<AttendanceEvent> AttendanceEvents => Set<AttendanceEvent>();
    public DbSet<ExternalOperation> ExternalOperations => Set<ExternalOperation>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(SchemaName);
        modelBuilder.ApplyConfiguration(new AttendanceEventConfiguration());
        modelBuilder.ApplyConfiguration(new ExternalOperationConfiguration());
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardAppendOnlyHistory();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardAppendOnlyHistory();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void GuardAppendOnlyHistory()
    {
        ChangeTracker.DetectChanges();
        if (ChangeTracker.Entries<AttendanceEvent>().Any(entry => entry.State is EntityState.Modified or EntityState.Deleted))
        {
            throw new InvalidOperationException("Attendance history is append-only.");
        }
    }
}
