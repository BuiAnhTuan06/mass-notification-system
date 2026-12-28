using System.Globalization;
using Admin.Client.Configuration;
using Admin.Client.Services;
using Admin.Client.UI;
using Microsoft.Extensions.Options;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Common;
using Shared.Contracts.Enums;

namespace Admin.Client.Workflows;

/// <summary>
/// Quy trình theo dõi danh sách, chi tiết, tiến độ live polling và tra cứu deliveries của chiến dịch.
/// </summary>
public sealed class CampaignMonitorWorkflow(
    ICampaignAdminApiClient apiClient,
    IConsoleIo console,
    IOptions<ApiClientOptions> optionsAccessor)
{
    private const int DefaultPageSize = 10;

    private readonly ApiClientOptions _options = optionsAccessor.Value;

    public async Task ListCampaignsAsync(CancellationToken cancellationToken = default)
    {
        console.WriteLine();
        console.WriteLine("--- DANH SÁCH CHIẾN DỊCH ---");
        console.Write("Lọc trạng thái (1 = Tất cả, 2 = Draft, 3 = Running, 4 = Completed) [1]: ");
        string? filterChoice = console.ReadLine()?.Trim();

        CampaignStatus? statusFilter = filterChoice switch
        {
            "" or "1" => null,
            "2" => CampaignStatus.Draft,
            "3" => CampaignStatus.Running,
            "4" => CampaignStatus.Completed,
            _ => null
        };

        if (filterChoice is not (null or "" or "1" or "2" or "3" or "4"))
        {
            console.WriteLine("[LỖI] Lựa chọn bộ lọc không hợp lệ.");
            return;
        }

        int page = ReadPageNumber("Trang [1]: ");
        ApiCallResult<PagedResponse<CampaignSummaryResponse>> result = await apiClient.GetCampaignsAsync(
            statusFilter,
            page,
            DefaultPageSize,
            cancellationToken);

        if (!result.IsSuccess || result.Data is null)
        {
            console.WriteLine($"[LỖI] Không thể tải danh sách chiến dịch: {result.ErrorMessage}");
            return;
        }

        PagedResponse<CampaignSummaryResponse> paged = result.Data;
        console.WriteLine($"Trang {paged.Page}/{Math.Max(1, paged.TotalPages)} (Tổng: {paged.TotalCount} chiến dịch)");

        if (paged.Items.Count == 0)
        {
            console.WriteLine("  (Không có chiến dịch nào)");
            return;
        }

        foreach (CampaignSummaryResponse c in paged.Items)
        {
            console.WriteLine(
                $"  {c.Id} | {c.Name} | {c.Channel} | {c.Status,-9} | Total={c.TotalRecipients} (P:{c.PendingCount} / S:{c.SentCount} / F:{c.FailedCount})");
        }
    }

    public async Task ShowDetailsAndStartAsync(CancellationToken cancellationToken = default)
    {
        console.WriteLine();
        console.WriteLine("--- CHI TIẾT & KÍCH HOẠT CHIẾN DỊCH ---");
        if (!TryReadGuid("Nhập Campaign ID: ", out Guid campaignId))
        {
            return;
        }

        ApiCallResult<CampaignDetailResponse> detailResult = await apiClient.GetCampaignByIdAsync(campaignId, cancellationToken);
        if (!detailResult.IsSuccess || detailResult.Data is null)
        {
            console.WriteLine($"[LỖI] Không lấy được chi tiết chiến dịch: {detailResult.ErrorMessage}");
            return;
        }

        CampaignDetailResponse d = detailResult.Data;
        console.WriteLine($"ID         : {d.Id}");
        console.WriteLine($"Tên        : {d.Name}");
        console.WriteLine($"Kênh       : {d.Channel}");
        console.WriteLine($"Tiêu đề    : {d.Subject ?? "(không có)"}");
        console.WriteLine($"Nội dung   : {d.Body}");
        console.WriteLine($"Trạng thái : {d.Status}");
        console.WriteLine($"Thống kê   : Tổng={d.TotalRecipients} | Pending={d.PendingCount} | Sent={d.SentCount} | Failed={d.FailedCount}");
        console.WriteLine($"Tạo lúc    : {d.CreatedAtUtc:yyyy-MM-dd HH:mm:ss} UTC");
        if (d.StartedAtUtc.HasValue)
        {
            console.WriteLine($"Bắt đầu    : {d.StartedAtUtc:yyyy-MM-dd HH:mm:ss} UTC");
        }

        if (d.CompletedAtUtc.HasValue)
        {
            console.WriteLine($"Hoàn tất   : {d.CompletedAtUtc:yyyy-MM-dd HH:mm:ss} UTC");
        }

        if (d.Status == CampaignStatus.Draft)
        {
            console.Write("Chiến dịch đang ở Draft. Kích hoạt gửi ngay? (y/N): ");
            string? confirm = console.ReadLine()?.Trim();
            if (string.Equals(confirm, "y", StringComparison.OrdinalIgnoreCase)
                || string.Equals(confirm, "yes", StringComparison.OrdinalIgnoreCase))
            {
                ApiCallResult<StartCampaignResponse> startResult = await apiClient.StartCampaignAsync(campaignId, cancellationToken);
                console.WriteLine(startResult.IsSuccess && startResult.Data is not null
                    ? $"[OK] Đã kích hoạt: Status={startResult.Data.Status}, Queued={startResult.Data.QueuedCount}."
                    : $"[LỖI] Không thể kích hoạt: {startResult.ErrorMessage}");
            }
        }
    }

    public async Task PollProgressAsync(CancellationToken cancellationToken = default)
    {
        console.WriteLine();
        console.WriteLine("--- THEO DÕI TIẾN ĐỘ CHIẾN DỊCH (LIVE POLLING) ---");
        if (!TryReadGuid("Nhập Campaign ID: ", out Guid campaignId))
        {
            return;
        }

        int intervalMs = _options.PollingIntervalMs > 0 ? _options.PollingIntervalMs : 1500;
        const int maxPolls = 120;

        for (int attempt = 1; attempt <= maxPolls; attempt++)
        {
            ApiCallResult<CampaignDetailResponse> result = await apiClient.GetCampaignByIdAsync(campaignId, cancellationToken);
            if (!result.IsSuccess || result.Data is null)
            {
                console.WriteLine($"[LỖI] Không thể đọc tiến độ: {result.ErrorMessage}");
                return;
            }

            CampaignDetailResponse d = result.Data;
            int done = d.SentCount + d.FailedCount;
            int total = d.TotalRecipients > 0 ? d.TotalRecipients : Math.Max(1, done + d.PendingCount);
            double percent = Math.Clamp((double)done / total * 100.0, 0.0, 100.0);

            string percentText = percent.ToString("F1", CultureInfo.InvariantCulture);
            console.WriteLine(
                $"[Lần {attempt}] {d.Status} | {BuildProgressBar(percent)} {percentText}% | Pending={d.PendingCount}, Sent={d.SentCount}, Failed={d.FailedCount}");

            if (d.Status == CampaignStatus.Draft)
            {
                console.WriteLine("[INFO] Chiến dịch vẫn ở trạng thái Draft, vui lòng kích hoạt trước khi theo dõi.");
                return;
            }

            if (d.Status == CampaignStatus.Completed || d.PendingCount == 0)
            {
                console.WriteLine($"[HOÀN TẤT] Chiến dịch đã kết thúc xử lý (Sent={d.SentCount}, Failed={d.FailedCount}).");
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(intervalMs), cancellationToken);
        }

        console.WriteLine("[INFO] Đã đạt giới hạn vòng theo dõi tự động.");
    }

    public async Task ViewDeliveriesAsync(CancellationToken cancellationToken = default)
    {
        console.WriteLine();
        console.WriteLine("--- TRA CỨU CHI TIẾT KẾT QUẢ GỬI (DELIVERIES) ---");
        if (!TryReadGuid("Nhập Campaign ID: ", out Guid campaignId))
        {
            return;
        }

        console.Write("Lọc trạng thái (1 = Tất cả, 2 = Pending, 3 = Sent, 4 = Failed) [1]: ");
        string? filterChoice = console.ReadLine()?.Trim();

        DeliveryStatus? statusFilter = filterChoice switch
        {
            "" or "1" => null,
            "2" => DeliveryStatus.Pending,
            "3" => DeliveryStatus.Sent,
            "4" => DeliveryStatus.Failed,
            _ => null
        };

        if (filterChoice is not (null or "" or "1" or "2" or "3" or "4"))
        {
            console.WriteLine("[LỖI] Lựa chọn bộ lọc không hợp lệ.");
            return;
        }

        int page = ReadPageNumber("Trang [1]: ");
        ApiCallResult<PagedResponse<CampaignDeliveryItemResponse>> result = await apiClient.GetDeliveriesAsync(
            campaignId,
            statusFilter,
            page,
            DefaultPageSize,
            cancellationToken);

        if (!result.IsSuccess || result.Data is null)
        {
            console.WriteLine($"[LỖI] Không thể tra cứu kết quả gửi: {result.ErrorMessage}");
            return;
        }

        PagedResponse<CampaignDeliveryItemResponse> paged = result.Data;
        console.WriteLine($"Trang {paged.Page}/{Math.Max(1, paged.TotalPages)} (Tổng: {paged.TotalCount} bản ghi)");

        if (paged.Items.Count == 0)
        {
            console.WriteLine("  (Không có bản ghi nào khớp bộ lọc)");
            return;
        }

        foreach (CampaignDeliveryItemResponse item in paged.Items)
        {
            string workerInfo = string.IsNullOrWhiteSpace(item.ProcessedByWorker) ? "-" : item.ProcessedByWorker;
            string errorInfo = string.IsNullOrWhiteSpace(item.LastError) ? string.Empty : $" | Lỗi: {item.LastError}";
            console.WriteLine(
                $"  {item.RecipientAddress} ({item.RecipientName ?? "-"}) | {item.Status,-7} | Lần thử={item.AttemptCount} | Worker={workerInfo}{errorInfo}");
        }
    }

    public async Task RetryFailedAsync(CancellationToken cancellationToken = default)
    {
        console.WriteLine();
        console.WriteLine("--- CHẠY LẠI CÁC JOB THẤT BẠI ---");
        if (!TryReadGuid("Nhập Campaign ID: ", out Guid campaignId))
        {
            return;
        }

        ApiCallResult<RetryFailedDeliveriesResponse> result = await apiClient.RetryFailedAsync(campaignId, cancellationToken);
        if (!result.IsSuccess || result.Data is null)
        {
            console.WriteLine($"[LỖI] Không thể chạy lại job thất bại: {result.ErrorMessage}");
            return;
        }

        RetryFailedDeliveriesResponse data = result.Data;
        if (data.RetriedCount == 0)
        {
            console.WriteLine(
                $"[INFO] Không có job Failed hợp lệ để chạy lại (Trạng thái={data.Status}, Bỏ qua do chạm giới hạn {data.MaxManualRetries} lần={data.SkippedMaxRetriesCount}).");
            return;
        }

        console.WriteLine(
            $"[OK] Đã đưa {data.RetriedCount} job trở lại hàng đợi (Trạng thái={data.Status}, Bỏ qua chạm giới hạn {data.MaxManualRetries} lần={data.SkippedMaxRetriesCount}).");
    }

    private bool TryReadGuid(string prompt, out Guid id)
    {
        console.Write(prompt);
        string? raw = console.ReadLine()?.Trim();
        if (Guid.TryParse(raw, out id))
        {
            return true;
        }

        console.WriteLine("[LỖI] Campaign ID không đúng định dạng GUID.");
        return false;
    }

    private int ReadPageNumber(string prompt)
    {
        console.Write(prompt);
        string? raw = console.ReadLine()?.Trim();
        return int.TryParse(raw, out int parsed) && parsed >= 1 ? parsed : 1;
    }

    private static string BuildProgressBar(double percent)
    {
        const int width = 20;
        int filled = (int)Math.Round(percent / 100.0 * width, MidpointRounding.AwayFromZero);
        filled = Math.Clamp(filled, 0, width);
        return $"[{new string('#', filled)}{new string('-', width - filled)}]";
    }
}
