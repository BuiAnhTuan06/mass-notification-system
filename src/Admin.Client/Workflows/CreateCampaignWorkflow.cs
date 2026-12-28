using Admin.Client.Csv;
using Admin.Client.Services;
using Admin.Client.UI;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Enums;

namespace Admin.Client.Workflows;

/// <summary>
/// Quy trình tương tác tạo chiến dịch thông báo mới (nhập tay hoặc nạp người nhận từ CSV).
/// </summary>
public sealed class CreateCampaignWorkflow(
    ICampaignAdminApiClient apiClient,
    IConsoleIo console)
{
    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        console.WriteLine();
        console.WriteLine("--- TẠO CHIẾN DỊCH THÔNG BÁO MỚI ---");

        console.Write("Tên chiến dịch: ");
        string name = (console.ReadLine() ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            console.WriteLine("[LỖI] Tên chiến dịch không được để trống.");
            return;
        }

        console.Write("Kênh gửi (1 = Email, 2 = Sms) [1]: ");
        string? channelChoice = console.ReadLine()?.Trim();
        NotificationChannel channel;
        switch (channelChoice)
        {
            case "" or "1":
                channel = NotificationChannel.Email;
                break;
            case "2":
                channel = NotificationChannel.Sms;
                break;
            default:
                console.WriteLine("[LỖI] Lựa chọn kênh không hợp lệ.");
                return;
        }

        string? subject = null;
        if (channel == NotificationChannel.Email)
        {
            console.Write("Tiêu đề Email: ");
            subject = (console.ReadLine() ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(subject))
            {
                console.WriteLine("[LỖI] Tiêu đề là bắt buộc đối với kênh Email.");
                return;
            }
        }
        else
        {
            console.Write("Tiêu đề (tùy chọn với SMS, Enter để bỏ qua): ");
            string? rawSubject = console.ReadLine()?.Trim();
            subject = string.IsNullOrWhiteSpace(rawSubject) ? null : rawSubject;
        }

        console.Write("Nội dung thông báo: ");
        string body = (console.ReadLine() ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(body))
        {
            console.WriteLine("[LỖI] Nội dung thông báo không được để trống.");
            return;
        }

        console.Write("Nguồn danh sách người nhận (1 = Nhập tay, 2 = Nạp file CSV) [1]: ");
        string? sourceChoice = console.ReadLine()?.Trim();

        IReadOnlyList<CreateRecipientInput> recipients = sourceChoice switch
        {
            "" or "1" => ReadManualRecipients(channel),
            "2" => await ReadRecipientsFromCsvAsync(cancellationToken),
            _ => []
        };

        if (recipients.Count == 0)
        {
            console.WriteLine("[LỖI] Không có người nhận hợp lệ nào để tạo chiến dịch.");
            return;
        }

        CreateCampaignRequest request = new(name, channel, subject, body, recipients);
        ApiCallResult<CreateCampaignResponse> createResult = await apiClient.CreateCampaignAsync(request, cancellationToken);

        if (!createResult.IsSuccess || createResult.Data is null)
        {
            console.WriteLine($"[LỖI] Tạo chiến dịch thất bại ({(int)createResult.StatusCode}): {createResult.ErrorMessage}");
            return;
        }

        CreateCampaignResponse created = createResult.Data;
        console.WriteLine($"[OK] Đã tạo chiến dịch '{created.Name}' (ID: {created.Id}).");
        console.WriteLine($"     Trạng thái: {created.Status} | Tổng người nhận: {created.TotalRecipients} | Đã loại trùng: {created.DuplicateRecipientsRemoved}");

        console.Write("Kích hoạt gửi ngay chiến dịch này? (y/N): ");
        string? startNow = console.ReadLine()?.Trim();
        if (string.Equals(startNow, "y", StringComparison.OrdinalIgnoreCase)
            || string.Equals(startNow, "yes", StringComparison.OrdinalIgnoreCase))
        {
            ApiCallResult<StartCampaignResponse> startResult = await apiClient.StartCampaignAsync(created.Id, cancellationToken);
            if (startResult.IsSuccess && startResult.Data is not null)
            {
                console.WriteLine($"[OK] Đã kích hoạt chiến dịch (Status: {startResult.Data.Status}, Queued: {startResult.Data.QueuedCount}).");
            }
            else
            {
                console.WriteLine($"[LỖI] Không thể kích hoạt: {startResult.ErrorMessage}");
            }
        }
    }

    private List<CreateRecipientInput> ReadManualRecipients(NotificationChannel channel)
    {
        List<CreateRecipientInput> recipients = [];
        string hint = channel == NotificationChannel.Email
            ? "sv01@ictu.edu.vn, Nguyễn Văn A"
            : "+84912345678, Nguyễn Văn A";

        console.WriteLine($"Nhập từng người nhận theo dạng 'địa chỉ[, tên hiển thị]' (ví dụ: {hint}). Dòng trống để kết thúc:");

        while (true)
        {
            console.Write($"  Người nhận #{recipients.Count + 1}: ");
            string? line = console.ReadLine();
            if (string.IsNullOrWhiteSpace(line))
            {
                break;
            }

            string[] parts = line.Split(',', 2, StringSplitOptions.TrimEntries);
            string address = parts[0];
            if (string.IsNullOrWhiteSpace(address))
            {
                continue;
            }

            string? displayName = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1])
                ? parts[1]
                : null;

            recipients.Add(new CreateRecipientInput(address, displayName));
        }

        return recipients;
    }

    private async Task<IReadOnlyList<CreateRecipientInput>> ReadRecipientsFromCsvAsync(CancellationToken cancellationToken)
    {
        console.Write("Đường dẫn tệp CSV (mặc định samples/recipients-sample.csv): ");
        string? rawPath = console.ReadLine()?.Trim();
        string path = string.IsNullOrWhiteSpace(rawPath)
            ? Path.Combine(AppContext.BaseDirectory, "samples", "recipients-sample.csv")
            : rawPath;

        try
        {
            RecipientCsvParseResult parsed = await RecipientCsvParser.ParseFileAsync(path, cancellationToken);
            foreach (string warning in parsed.Warnings)
            {
                console.WriteLine($"[CẢNH BÁO] {warning}");
            }

            console.WriteLine($"[OK] Đã đọc {parsed.Recipients.Count} người nhận từ tệp '{path}'.");
            return parsed.Recipients;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            console.WriteLine($"[LỖI] Không đọc được tệp CSV: {ex.Message}");
            return [];
        }
    }
}
