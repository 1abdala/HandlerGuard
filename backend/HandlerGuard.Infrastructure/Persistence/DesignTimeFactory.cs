using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HandlerGuard.Infrastructure.Persistence;

/// <summary>Used only by `dotnet ef` tooling to create migrations.</summary>
public class DesignTimeFactory : IDesignTimeDbContextFactory<HandlerGuardDbContext>
{
    public HandlerGuardDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<HandlerGuardDbContext>()
            .UseSqlite("Data Source=design-time.db")
            .Options;
        return new HandlerGuardDbContext(options);
    }
}
