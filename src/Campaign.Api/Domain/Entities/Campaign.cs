using Shared.Contracts.Enums;

namespace MassNotification.CampaignApi.Domain.Entities;

/// <summary>
/// Thực thể đại diện cho một chiến dịch gửi thông báo hàng loạt.
/// </summary>
public sealed class Campaign
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public string Name { get; set; } = string.Empty;

    public NotificationChannel Channel { get; set; }

    public string? Subject { get; set; }

    public string Body { get; set; } = string.Empty;

    public CampaignStatus Status { get; set; } = CampaignStatus.Draft;

    public int TotalRecipients { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public DateTimeOffset? StartedAtUtc { get; set; }

    public DateTimeOffset? CompletedAtUtc { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public ICollection<Recipient> Recipients { get; set; } = new List<Recipient>();

    public ICollection<Delivery> Deliveries { get; set; } = new List<Delivery>();
}
