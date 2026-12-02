using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MassNotification.CampaignApi.Data;

/// <summary>
/// Factory tạo NotificationDbContext ở thời điểm thiết kế (chạy dotnet-ef migrations).
/// </summary>
public sealed class NotificationDbContextFactory : IDesignTimeDbContextFactory<NotificationDbContext>
{
    private const string DefaultDesignTimeConnectionString =
        "Host=localhost;Port=5432;Database=mass_notification_db;Username=notification_user;Password=notification_pass_dev";

    public NotificationDbContext CreateDbContext(string[] args)
    {
        string? connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = DefaultDesignTimeConnectionString;
        }

        DbContextOptionsBuilder<NotificationDbContext> optionsBuilder = new();
        optionsBuilder.UseNpgsql(connectionString);

        return new NotificationDbContext(optionsBuilder.Options);
    }
}
