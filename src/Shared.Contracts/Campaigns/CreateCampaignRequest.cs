using Shared.Contracts.Enums;

namespace Shared.Contracts.Campaigns;

/// <summary>
/// Yêu cầu tạo mới một chiến dịch gửi thông báo hàng loạt.
/// </summary>
public sealed record CreateCampaignRequest(
    string Name,
    NotificationChannel Channel,
    string? Subject,
    string Body,
    IReadOnlyList<CreateRecipientInput> Recipients
);
