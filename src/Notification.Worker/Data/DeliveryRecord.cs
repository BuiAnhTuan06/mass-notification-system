using Shared.Contracts.Enums;

namespace Notification.Worker.Data;

/// <summary>
/// Ánh xạ bản ghi job trong bảng deliveries để Worker cập nhật kết quả xử lý.
/// </summary>
public sealed class DeliveryRecord
{
    public Guid Id { get; set; }

    public Guid CampaignId { get; set; }

    public Guid RecipientId { get; set; }

    public DeliveryStatus Status { get; set; }

    public int AttemptCount { get; set; }

    public int ManualRetryCount { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset? LastAttemptAtUtc { get; set; }

    public DateTimeOffset? SentAtUtc { get; set; }

    public string? ProcessedByWorker { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
