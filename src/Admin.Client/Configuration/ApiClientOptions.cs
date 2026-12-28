namespace Admin.Client.Configuration;

/// <summary>
/// Cấu hình kết nối từ Admin.Client tới Campaign.Api (đọc từ biến môi trường ApiClient__*).
/// </summary>
public sealed class ApiClientOptions
{
    public const string SectionName = "ApiClient";

    public string BaseUrl { get; set; } = "http://localhost:5080";

    public string ApiKey { get; set; } = string.Empty;

    public int PollingIntervalMs { get; set; } = 1500;

    public int RequestTimeoutSeconds { get; set; } = 30;
}
