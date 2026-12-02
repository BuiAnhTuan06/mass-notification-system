namespace Shared.Contracts.Campaigns;

/// <summary>
/// Thông tin một người nhận đầu vào khi tạo chiến dịch.
/// </summary>
public sealed record CreateRecipientInput(
    string Address,
    string? DisplayName = null
);
