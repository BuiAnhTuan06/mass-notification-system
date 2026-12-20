using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace Notification.Worker.Sending;

/// <summary>
/// Lớp nền mô phỏng độ trễ mạng và tỉ lệ lỗi có thể cấu hình qua WorkerOptions.
/// </summary>
public abstract class SimulatedSenderBase(
    IOptions<WorkerOptions> optionsAccessor,
    ISimulationRandom simulationRandom,
    ILogger logger) : INotificationSender
{
    public abstract NotificationChannel Channel { get; }

    protected abstract string ChannelDisplayName { get; }

    protected abstract string SimulatedFailureMessage { get; }

    public async Task<NotificationSendResult> SendAsync(
        NotificationJobMessage job,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        WorkerOptions options = optionsAccessor.Value;
        double failureRate = Math.Clamp(options.SimulatedFailureRate, 0.0, 1.0);
        int minDelay = Math.Max(0, options.MinSimulatedDelayMs);
        int maxDelay = Math.Max(minDelay, options.MaxSimulatedDelayMs);

        if (maxDelay > 0)
        {
            int delayMs = minDelay == maxDelay
                ? minDelay
                : simulationRandom.NextInt(minDelay, maxDelay + 1);

            if (delayMs > 0)
            {
                await Task.Delay(delayMs, cancellationToken);
            }
        }

        if (failureRate > 0.0 && simulationRandom.NextDouble() < failureRate)
        {
            logger.LogWarning(
                "Giả lập gửi {Channel} thất bại tới {RecipientAddress} (DeliveryId={DeliveryId}, CampaignId={CampaignId}): {Error}.",
                ChannelDisplayName,
                job.RecipientAddress,
                job.DeliveryId,
                job.CampaignId,
                SimulatedFailureMessage);

            return NotificationSendResult.Failure(SimulatedFailureMessage);
        }

        logger.LogInformation(
            "Giả lập gửi {Channel} thành công tới {RecipientAddress} (DeliveryId={DeliveryId}, CampaignId={CampaignId}).",
            ChannelDisplayName,
            job.RecipientAddress,
            job.DeliveryId,
            job.CampaignId);

        return NotificationSendResult.Success();
    }
}
