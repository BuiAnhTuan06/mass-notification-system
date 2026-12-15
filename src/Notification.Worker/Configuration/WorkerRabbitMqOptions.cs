namespace Notification.Worker.Configuration;

/// <summary>
/// Cấu hình kết nối RabbitMQ và cơ chế thử lại cho Notification.Worker.
/// </summary>
public sealed class WorkerRabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string HostName { get; set; } = "localhost";

    public int Port { get; set; } = 5672;

    public string VirtualHost { get; set; } = "/";

    public string UserName { get; set; } = "guest";

    public string Password { get; set; } = "guest";

    public int RetryDelayMs { get; set; } = 5000;

    public int ReconnectDelayMs { get; set; } = 3000;
}
