namespace Notification.Worker.Data;

/// <summary>
/// Bản ghi MessageId đã tiêu thụ trong bảng consumed_messages để Worker bỏ qua message trùng lặp.
/// </summary>
public sealed class ConsumedMessageRecord
{
    public Guid MessageId { get; set; }

    public Guid DeliveryId { get; set; }

    public Guid CampaignId { get; set; }

    public string WorkerId { get; set; } = string.Empty;

    public string Outcome { get; set; } = string.Empty;

    public DateTimeOffset ProcessedAtUtc { get; set; }
}
