namespace MassNotification.CampaignApi.Messaging;

/// <summary>
/// Cấu hình kết nối RabbitMQ và thời gian chờ thử lại.
/// </summary>
public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";

    public int Port { get; set; } = 5672;

    public string VirtualHost { get; set; } = "/";

    public string UserName { get; set; } = "guest";

    public string Password { get; set; } = "guest";

    public int RetryDelayMs { get; set; } = 5000;
}
