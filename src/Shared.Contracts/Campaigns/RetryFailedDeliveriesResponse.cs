namespace Shared.Contracts.Campaigns;

/// <summary>
/// Kết quả kích hoạt chạy lại các lượt gửi thất bại của một chiến dịch.
/// </summary>
/// <param name="CampaignId">Mã định danh chiến dịch.</param>
/// <param name="Status">Trạng thái chiến dịch sau khi kích hoạt chạy lại.</param>
/// <param name="RetriedCount">Số lượt gửi được đưa trở lại hàng đợi xử lý.</param>
/// <param name="SkippedMaxRetriesCount">Số lượt gửi thất bại đã đạt giới hạn chạy lại thủ công và bị bỏ qua.</param>
/// <param name="MaxManualRetries">Ngưỡng số lần chạy lại thủ công tối đa được cấu hình.</param>
/// <param name="RetriedAtUtc">Thời điểm ghi nhận yêu cầu chạy lại theo UTC.</param>
public sealed record RetryFailedDeliveriesResponse(
    Guid CampaignId,
    string Status,
    int RetriedCount,
    int SkippedMaxRetriesCount,
    int MaxManualRetries,
    DateTimeOffset RetriedAtUtc);
