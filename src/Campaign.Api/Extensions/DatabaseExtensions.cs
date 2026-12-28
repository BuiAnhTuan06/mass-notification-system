using MassNotification.CampaignApi.Data;
using Microsoft.EntityFrameworkCore;
using Polly;
using Polly.Retry;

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
                options.UseNpgsql(
                    connectionString,
                    npgsql => npgsql.EnableRetryOnFailure(
                        maxRetryCount: 5,
                        maxRetryDelay: TimeSpan.FromSeconds(10),
                        errorCodesToAdd: null)));
        }

        return services;
    }

    public static ResiliencePipeline CreateMigrationRetryPipeline(
        ILogger? logger = null,
        TimeSpan? baseDelay = null,
        int maxRetryAttempts = 5)
    {
        TimeSpan delay = baseDelay ?? TimeSpan.FromSeconds(1);
        int retries = maxRetryAttempts > 0 ? maxRetryAttempts : 1;

        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = retries,
                Delay = delay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder()
                    .Handle<Exception>(static ex => ex is not OperationCanceledException),
                OnRetry = args =>
                {
                    logger?.LogWarning(
                        args.Outcome.Exception,
                        "Chưa thể kết nối PostgreSQL để chạy migration; thử lại lần {Attempt}/{MaxRetries} sau {DelayMs}ms.",
                        args.AttemptNumber + 1,
                        retries,
                        (int)args.RetryDelay.TotalMilliseconds);

                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    public static async Task ApplyDatabaseMigrationsAsync(this WebApplication app)
    {
        bool autoMigrate = app.Configuration.GetValue("Database:AutoMigrate", true);
        if (!autoMigrate)
        {
            return;
        }

        ResiliencePipeline migrationPipeline = CreateMigrationRetryPipeline(app.Logger);

        await migrationPipeline.ExecuteAsync(async cancellationToken =>
        {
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
                await dbContext.Database.MigrateAsync(cancellationToken);
                app.Logger.LogInformation("Hoàn tất kiểm tra/áp dụng EF Core migrations.");
            }
        });
    }
}
