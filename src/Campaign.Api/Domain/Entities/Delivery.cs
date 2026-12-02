using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Domain.Entities;

/// <summary>
/// Job gửi thông báo cụ thể tới một người nhận trong chiến dịch.
/// </summary>
public sealed class Delivery
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid CampaignId { get; set; }

    public Guid RecipientId { get; set; }

    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;

    public int AttemptCount { get; set; }

    public int ManualRetryCount { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset? LastAttemptAtUtc { get; set; }

    public DateTimeOffset? SentAtUtc { get; set; }

    public string? ProcessedByWorker { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public Campaign Campaign { get; set; } = null!;

    public Recipient Recipient { get; set; } = null!;
}
