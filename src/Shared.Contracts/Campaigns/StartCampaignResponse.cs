using Shared.Contracts.Enums;

namespace Shared.Contracts.Campaigns;

/// <summary>
/// Kết quả trả về khi kích hoạt chiến dịch và sinh các job gửi thông báo.
/// </summary>
public sealed record StartCampaignResponse(
    Guid CampaignId,
    CampaignStatus Status,
    int QueuedCount,
    DateTimeOffset StartedAtUtc
);
