using Shared.Contracts.Messages;

namespace Notification.Worker.Processing;

/// <summary>
/// Hợp đồng xử lý một job gửi thông báo tại Notification.Worker.
/// </summary>
public interface INotificationJobProcessor
{
    Task<JobConsumeDisposition> ProcessAsync(
        NotificationJobMessage job,
        string workerId,
        CancellationToken cancellationToken = default);
}
