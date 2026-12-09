using MassNotification.CampaignApi.Messaging;

namespace MassNotification.CampaignApi.Extensions;

/// <summary>
/// Đăng ký cấu hình và dịch vụ phát bản tin RabbitMQ cho Campaign.Api.
/// </summary>
public static class MessagingExtensions
{
    public static IServiceCollection AddRabbitMqMessaging(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<RabbitMqOptions>(configuration.GetSection(RabbitMqOptions.SectionName));
        services.AddSingleton<INotificationPublisher, RabbitMqNotificationPublisher>();

        return services;
    }
}
