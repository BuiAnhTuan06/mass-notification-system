using Shared.Contracts.Enums;

namespace Shared.Contracts.Campaigns;

/// <summary>
/// Thông tin chi tiết một chiến dịch thông báo kèm thống kê tiến độ gửi.
/// </summary>
public sealed record CampaignDetailResponse(
    Guid Id,
    string Name,
    NotificationChannel Channel,
    string? Subject,
    string Body,
    CampaignStatus Status,
    int TotalRecipients,
    int PendingCount,
    int SentCount,
    int FailedCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    DateTimeOffset UpdatedAtUtc
);
