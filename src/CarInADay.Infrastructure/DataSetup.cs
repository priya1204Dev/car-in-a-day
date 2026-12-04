using CarInADay.Domain;
using CarInADay.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CarInADay.Infrastructure;

public static class DataSetup
{
    /// <summary>
    /// Default data folder: %LOCALAPPDATA%/CarInADay, outside the repo and the web root, on the
    /// machine's encrypted disk. The API and the car-admin CLI share it. Override with
    /// ConnectionStrings:Cars and Attachments:Path.
    /// </summary>
    public static string DefaultDataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CarInADay");

    public static IServiceCollection AddCarData(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("Cars");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Directory.CreateDirectory(DefaultDataFolder);
            connectionString = $"Data Source={Path.Combine(DefaultDataFolder, "car-in-a-day.db")}";
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PlantClock>();
        services.AddDbContext<CarDbContext>(o => o.UseSqlite(connectionString));

        services.AddIdentityCore<AppUser>(o =>
            {
                o.User.RequireUniqueEmail = true;
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<CarDbContext>();

        return services;
    }

    /// <summary>Create the database if needed, make history append-only at the database level, and add the CAR roles.</summary>
    public static async Task InitializeDatabaseAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CarDbContext>();
        await db.Database.EnsureCreatedAsync();

        // AUD-02 backstop: even raw SQL cannot change or remove history.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER IF NOT EXISTS CarHistory_NoUpdate BEFORE UPDATE ON CarHistory
            BEGIN SELECT RAISE(ABORT, 'CarHistory is append-only'); END;
            """);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER IF NOT EXISTS CarHistory_NoDelete BEFORE DELETE ON CarHistory
            BEGIN SELECT RAISE(ABORT, 'CarHistory is append-only'); END;
            """);

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in CarRoles.All)
        {
            if (!await roles.RoleExistsAsync(role))
                await roles.CreateAsync(new IdentityRole(role));
        }
    }
}
