using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RotorMonitor.Api.Data;

// Generating migrations must not start hosted services or migrate a running database.
public sealed class RotorMonitorDesignTimeFactory : IDesignTimeDbContextFactory<RotorMonitorDbContext>
{
    public RotorMonitorDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__RotorMonitor")
            ?? "Host=localhost;Database=rotor_monitor;Username=rotor_app";
        return new(new DbContextOptionsBuilder<RotorMonitorDbContext>().UseNpgsql(connection).Options);
    }
}
