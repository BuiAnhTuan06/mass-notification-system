using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace Notification.Worker.Sending;

/// <summary>
/// Hợp đồng bộ gửi thông báo cho từng kênh (Email, SMS).
/// </summary>
public interface INotificationSender
{
    NotificationChannel Channel { get; }

    Task<NotificationSendResult> SendAsync(
        NotificationJobMessage job,
        CancellationToken cancellationToken = default);
}
