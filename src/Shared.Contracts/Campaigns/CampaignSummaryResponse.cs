using Shared.Contracts.Enums;

namespace Shared.Contracts.Campaigns;

/// <summary>
/// Thông tin tóm tắt một chiến dịch trong danh sách kèm bộ đếm tiến độ gửi.
/// </summary>
public sealed record CampaignSummaryResponse(
    Guid Id,
    string Name,
    NotificationChannel Channel,
    string? Subject,
    CampaignStatus Status,
    int TotalRecipients,
    int PendingCount,
    int SentCount,
    int FailedCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? CompletedAtUtc
);
