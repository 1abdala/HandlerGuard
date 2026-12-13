using Microsoft.EntityFrameworkCore;

namespace HandlerGuard.Infrastructure.Persistence;

public class HandlerGuardDbContext : DbContext
{
    public HandlerGuardDbContext(DbContextOptions<HandlerGuardDbContext> options)
        : base(options)
    {
    }

    public DbSet<MachineSessionRecord> Sessions => Set<MachineSessionRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MachineSessionRecord>(e =>
        {
            e.ToTable("MachineSessions");
            e.HasKey(x => x.Id);
        });
    }
}
