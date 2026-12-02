using MassNotification.CampaignApi.Data;
using Microsoft.EntityFrameworkCore;

namespace MassNotification.CampaignApi.Extensions;

/// <summary>
/// Các phương thức mở rộng cấu hình PostgreSQL và tự động chạy migration khi khởi động.
/// </summary>
public static class DatabaseExtensions
{
    public static IServiceCollection AddDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        string? connectionString = configuration.GetConnectionString("Postgres");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddDbContext<NotificationDbContext>(options =>
                options.UseNpgsql(connectionString));
        }

        return services;
    }

    public static async Task ApplyDatabaseMigrationsAsync(this WebApplication app)
    {
        bool autoMigrate = app.Configuration.GetValue("Database:AutoMigrate", true);
        if (!autoMigrate)
        {
            return;
        }

        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        NotificationDbContext? dbContext = scope.ServiceProvider.GetService<NotificationDbContext>();
        if (dbContext is null)
        {
            throw new InvalidOperationException(
                "Chưa cấu hình chuỗi kết nối PostgreSQL (ConnectionStrings__Postgres). Không thể khởi tạo NotificationDbContext.");
        }

        if (dbContext.Database.IsRelational())
        {
            app.Logger.LogInformation("Đang kiểm tra và áp dụng EF Core migrations cho PostgreSQL...");
            await dbContext.Database.MigrateAsync();
            app.Logger.LogInformation("Hoàn tất kiểm tra/áp dụng EF Core migrations.");
        }
    }
}
