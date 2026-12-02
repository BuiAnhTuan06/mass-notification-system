using Shared.Contracts.Enums;

namespace Shared.Contracts.Campaigns;

/// <summary>
/// Kết quả trả về sau khi tạo chiến dịch thành công (201 Created).
/// </summary>
public sealed record CreateCampaignResponse(
    Guid Id,
    string Name,
    NotificationChannel Channel,
    string? Subject,
    string Body,
    CampaignStatus Status,
    int TotalRecipients,
    int DuplicateRecipientsRemoved,
    DateTimeOffset CreatedAtUtc
);
