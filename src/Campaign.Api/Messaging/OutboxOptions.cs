namespace MassNotification.CampaignApi.Messaging;

/// <summary>
/// Cấu hình cho thành phần xử lý Transactional Outbox nền.
/// </summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Outbox";

    public bool Enabled { get; set; } = true;

    public int PollIntervalMs { get; set; } = 1000;

    public int BatchSize { get; set; } = 100;
}
