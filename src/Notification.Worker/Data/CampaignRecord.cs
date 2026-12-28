using Shared.Contracts.Enums;

namespace Notification.Worker.Data;

/// <summary>
/// Bản ghi tối giản ánh xạ tới bảng campaigns để Worker tự động chốt hoàn tất chiến dịch.
/// </summary>
public sealed class CampaignRecord
{
    public Guid Id { get; set; }

    public CampaignStatus Status { get; set; }

    public DateTimeOffset? StartedAtUtc { get; set; }

    public DateTimeOffset? CompletedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }
}
