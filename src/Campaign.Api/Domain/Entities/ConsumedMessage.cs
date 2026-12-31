namespace MassNotification.CampaignApi.Domain.Entities;

/// <summary>
/// Lưu vết MessageId đã được Worker xử lý để chống xử lý trùng lặp (Idempotent Consumer).
/// </summary>
public sealed class ConsumedMessage
{
    public Guid MessageId { get; set; }

    public Guid DeliveryId { get; set; }

    public Guid CampaignId { get; set; }

    public string WorkerId { get; set; } = string.Empty;

    public string Outcome { get; set; } = string.Empty;

    public DateTimeOffset ProcessedAtUtc { get; set; }
}
