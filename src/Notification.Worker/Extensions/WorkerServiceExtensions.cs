using Microsoft.EntityFrameworkCore;
using Notification.Worker.Configuration;
using Notification.Worker.Data;
using Notification.Worker.Messaging;
using Notification.Worker.Processing;
using Notification.Worker.Sending;

namespace Notification.Worker.Extensions;

/// <summary>
/// Đăng ký cấu hình môi trường và các dịch vụ xử lý cho Notification.Worker.
/// </summary>
public static class WorkerServiceExtensions
{
    public static IServiceCollection AddNotificationWorkerServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<WorkerRabbitMqOptions>(configuration.GetSection(WorkerRabbitMqOptions.SectionName));
        services.Configure<WorkerOptions>(configuration.GetSection(WorkerOptions.SectionName));

        string? postgresConnectionString = configuration.GetConnectionString("Postgres");
        if (!string.IsNullOrWhiteSpace(postgresConnectionString))
        {
            services.AddDbContext<WorkerDbContext>(options =>
                options.UseNpgsql(
                    postgresConnectionString,
                    npgsql => npgsql.EnableRetryOnFailure(
                        maxRetryCount: 5,
                        maxRetryDelay: TimeSpan.FromSeconds(10),
                        errorCodesToAdd: null)));
        }

        services.AddSingleton<ISimulationRandom, SystemSimulationRandom>();
        services.AddSingleton<INotificationSender, SimulatedEmailSender>();
        services.AddSingleton<INotificationSender, SimulatedSmsSender>();
        services.AddSingleton<INotificationSenderResolver, NotificationSenderResolver>();

        services.AddSingleton<AmqpDeliveryCoordinator>();
        services.AddScoped<INotificationJobProcessor, DeliveryJobProcessor>();
        services.AddHostedService<NotificationConsumerWorker>();

        return services;
    }
}
