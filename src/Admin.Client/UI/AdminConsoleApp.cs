using Admin.Client.Configuration;
using Admin.Client.Services;
using Admin.Client.Workflows;
using Microsoft.Extensions.Options;

namespace Admin.Client.UI;

/// <summary>
/// Vòng lặp menu điều khiển chính của Admin Console Client.
/// </summary>
public sealed class AdminConsoleApp(
    ICampaignAdminApiClient apiClient,
    CreateCampaignWorkflow createCampaignWorkflow,
    CampaignMonitorWorkflow monitorWorkflow,
    IConsoleIo console,
    IOptions<ApiClientOptions> optionsAccessor)
{
    private readonly ApiClientOptions _options = optionsAccessor.Value;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        console.WriteLine("=======================================================");
        console.WriteLine("  MASS NOTIFICATION SYSTEM - ADMIN CONSOLE CLIENT");
        console.WriteLine($"  API Base URL: {_options.BaseUrl}");
        console.WriteLine("=======================================================");

        ApiCallResult<string> health = await apiClient.CheckHealthAsync(cancellationToken);
        console.WriteLine(health.IsSuccess
            ? $"[OK] Kết nối Campaign.Api thành công ({health.Data})."
            : $"[CẢNH BÁO] Chưa kết nối được tới Campaign.Api: {health.ErrorMessage}");

        while (!cancellationToken.IsCancellationRequested)
        {
            PrintMenu();
            console.Write("Chọn chức năng (0-6): ");
            string? choice = console.ReadLine()?.Trim();

            if (choice is null || choice == "0")
            {
                console.WriteLine("Đã thoát Admin Console Client.");
                break;
            }

            switch (choice)
            {
                case "1":
                    await createCampaignWorkflow.ExecuteAsync(cancellationToken);
                    break;
                case "2":
                    await monitorWorkflow.ListCampaignsAsync(cancellationToken);
                    break;
                case "3":
                    await monitorWorkflow.ShowDetailsAndStartAsync(cancellationToken);
                    break;
                case "4":
                    await monitorWorkflow.PollProgressAsync(cancellationToken);
                    break;
                case "5":
                    await monitorWorkflow.ViewDeliveriesAsync(cancellationToken);
                    break;
                case "6":
                    console.WriteLine($"[INFO] Chức năng '{choice}' sẽ được kích hoạt ở các bước tiếp theo.");
                    break;

                default:
                    console.WriteLine("[LỖI] Lựa chọn không hợp lệ, vui lòng nhập từ 0 đến 6.");
                    break;
            }
        }
    }

    private void PrintMenu()
    {
        console.WriteLine();
        console.WriteLine("---------------------- MENU CHÍNH ---------------------");
        console.WriteLine("1. Tạo chiến dịch thông báo mới");
        console.WriteLine("2. Danh sách chiến dịch (phân trang / lọc)");
        console.WriteLine("3. Xem chi tiết & kích hoạt chiến dịch");
        console.WriteLine("4. Theo dõi tiến độ chiến dịch trực tiếp");
        console.WriteLine("5. Tra cứu chi tiết kết quả gửi (Deliveries)");
        console.WriteLine("6. Chạy lại các job thất bại");
        console.WriteLine("0. Thoát");
    }
}
