using Shared.Contracts.Messages;

namespace Notification.Worker.Processing;

/// <summary>
/// Bộ xử lý khung ghi log khi nhận job gửi thông báo (trước khi gắn sender và cập nhật DB).
/// </summary>
public sealed class LoggingNotificationJobProcessor(
    ILogger<LoggingNotificationJobProcessor> logger) : INotificationJobProcessor
{
    public Task<JobConsumeDisposition> ProcessAsync(
        NotificationJobMessage job,
        string workerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        logger.LogInformation(
            "Worker {WorkerId} đã nhận job {DeliveryId} thuộc chiến dịch {CampaignId} (Kênh: {Channel}, Người nhận: {RecipientAddress}, CorrelationId: {CorrelationId}).",
            workerId,
            job.DeliveryId,
            job.CampaignId,
            job.Channel,
            job.RecipientAddress,
            job.CorrelationId);

        return Task.FromResult(JobConsumeDisposition.Ack);
    }
}
