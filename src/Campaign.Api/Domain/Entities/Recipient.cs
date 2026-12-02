namespace MassNotification.CampaignApi.Domain.Entities;

/// <summary>
/// Người nhận thuộc danh sách gửi của một chiến dịch.
/// </summary>
public sealed class Recipient
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid CampaignId { get; set; }

    public string Address { get; set; } = string.Empty;

    public string NormalizedAddress { get; set; } = string.Empty;

    public string? DisplayName { get; set; }

    public DateTimeOffset CreatedAtUtc { get; set; }

    public Campaign Campaign { get; set; } = null!;

    public Delivery? Delivery { get; set; }
}
