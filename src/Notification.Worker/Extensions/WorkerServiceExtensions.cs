using Notification.Worker.Configuration;
using Notification.Worker.Messaging;
using Notification.Worker.Processing;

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

        services.AddSingleton<AmqpDeliveryCoordinator>();
        services.AddScoped<INotificationJobProcessor, LoggingNotificationJobProcessor>();
        services.AddHostedService<NotificationConsumerWorker>();

        return services;
    }
}
