namespace Notification.Worker.Sending;

/// <summary>
/// Kết quả trả về từ bộ gửi thông báo.
/// </summary>
public sealed record NotificationSendResult(
    bool IsSuccess,
    string? ErrorMessage = null)
{
    public static NotificationSendResult Success() => new(true, null);

    public static NotificationSendResult Failure(string errorMessage) => new(false, errorMessage);
}
