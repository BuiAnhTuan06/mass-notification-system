using Shared.Contracts.Enums;

namespace Shared.Contracts.Campaigns;

/// <summary>
/// Thông tin chi tiết kết quả gửi thông báo tới một người nhận trong chiến dịch.
/// </summary>
public sealed record CampaignDeliveryItemResponse(
    Guid DeliveryId,
    Guid RecipientId,
    string RecipientAddress,
    string? RecipientName,
    DeliveryStatus Status,
    int AttemptCount,
    int ManualRetryCount,
    string? LastError,
    DateTimeOffset? LastAttemptAtUtc,
    DateTimeOffset? SentAtUtc,
    string? ProcessedByWorker,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc
);
