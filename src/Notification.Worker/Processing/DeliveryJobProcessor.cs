using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Notification.Worker.Data;
using Notification.Worker.Sending;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace Notification.Worker.Processing;

/// <summary>
/// Thực thi gửi thông báo qua INotificationSender và ghi nhận kết quả Sent/Pending(Retry)/Failed(DLQ) vào PostgreSQL.
/// </summary>
public sealed class DeliveryJobProcessor(
    WorkerDbContext dbContext,
    INotificationSenderResolver senderResolver,
    IOptions<WorkerOptions> optionsAccessor,
    ILogger<DeliveryJobProcessor> logger) : INotificationJobProcessor
{
    private const int MaxErrorLength = 1000;
    private const int MaxWorkerIdLength = 100;
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryCompletionLocks = new();
    private readonly WorkerOptions _options = optionsAccessor.Value;

    public async Task<JobConsumeDisposition> ProcessAsync(
        NotificationJobMessage job,
        string workerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        DeliveryRecord? delivery = await dbContext.Deliveries
            .FirstOrDefaultAsync(d => d.Id == job.DeliveryId, cancellationToken);

        if (delivery is null)
        {
            logger.LogWarning(
                "Không tìm thấy bản ghi Delivery {DeliveryId} (CampaignId={CampaignId}) trong CSDL; ack để bỏ qua.",
                job.DeliveryId,
                job.CampaignId);
            return JobConsumeDisposition.Ack;
        }

        if (delivery.Status == DeliveryStatus.Sent)
        {
            logger.LogInformation(
                "Delivery {DeliveryId} đã ở trạng thái Sent trước đó; bỏ qua gửi lặp (idempotent).",
                job.DeliveryId);
            return JobConsumeDisposition.Ack;
        }

        INotificationSender sender = senderResolver.Resolve(job.Channel);
        NotificationSendResult sendResult = await sender.SendAsync(job, cancellationToken);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        delivery.AttemptCount += 1;
        delivery.LastAttemptAtUtc = now;
        delivery.ProcessedByWorker = workerId.Length > MaxWorkerIdLength ? workerId[..MaxWorkerIdLength] : workerId;
        delivery.UpdatedAtUtc = now;

        if (sendResult.IsSuccess)
        {
            delivery.Status = DeliveryStatus.Sent;
            delivery.SentAtUtc = now;
            delivery.LastError = null;

            await dbContext.SaveChangesAsync(cancellationToken);
            await TryCompleteCampaignIfFinishedAsync(delivery.CampaignId, now, cancellationToken);

            logger.LogInformation(
                "Đã ghi nhận Delivery {DeliveryId} -> Sent bởi {WorkerId} (Attempt={AttemptCount}).",
                delivery.Id,
                delivery.ProcessedByWorker,
                delivery.AttemptCount);

            return JobConsumeDisposition.Ack;
        }

        string errorText = string.IsNullOrWhiteSpace(sendResult.ErrorMessage)
            ? "Gửi thông báo thất bại."
            : sendResult.ErrorMessage.Trim();
        string truncatedError = errorText.Length > MaxErrorLength ? errorText[..MaxErrorLength] : errorText;
        int maxAutoRetries = Math.Max(0, _options.MaxAutoRetries);

        delivery.SentAtUtc = null;
        delivery.LastError = truncatedError;

        if (job.RetryAttempt < maxAutoRetries)
        {
            delivery.Status = DeliveryStatus.Pending;
            await dbContext.SaveChangesAsync(cancellationToken);

            logger.LogWarning(
                "Delivery {DeliveryId} tạm thất bại bởi {WorkerId} (Attempt={AttemptCount}, Retry={RetryAttempt}/{MaxAutoRetries}); đẩy sang retry queue: {Error}.",
                delivery.Id,
                delivery.ProcessedByWorker,
                delivery.AttemptCount,
                job.RetryAttempt + 1,
                maxAutoRetries,
                delivery.LastError);

            return JobConsumeDisposition.Retry;
        }

        delivery.Status = DeliveryStatus.Failed;
        await dbContext.SaveChangesAsync(cancellationToken);
        await TryCompleteCampaignIfFinishedAsync(delivery.CampaignId, now, cancellationToken);

        logger.LogError(
            "Delivery {DeliveryId} -> Failed (đã hết {MaxAutoRetries} lần auto-retry) bởi {WorkerId} (Attempt={AttemptCount}); chuyển DLQ: {Error}.",
            delivery.Id,
            maxAutoRetries,
            delivery.ProcessedByWorker,
            delivery.AttemptCount,
            delivery.LastError);

        return JobConsumeDisposition.DeadLetter;
    }

    private async Task TryCompleteCampaignIfFinishedAsync(
        Guid campaignId,
        DateTimeOffset completedAtUtc,
        CancellationToken cancellationToken)
    {
        bool completed;

        if (dbContext.Database.IsRelational())
        {
            int affected = await dbContext.Campaigns
                .Where(c => c.Id == campaignId
                    && c.Status == CampaignStatus.Running
                    && !dbContext.Deliveries.Any(d => d.CampaignId == campaignId && d.Status == DeliveryStatus.Pending))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(c => c.Status, CampaignStatus.Completed)
                    .SetProperty(c => c.CompletedAtUtc, completedAtUtc)
                    .SetProperty(c => c.UpdatedAtUtc, completedAtUtc),
                    cancellationToken);

            completed = affected == 1;
        }
        else
        {
            SemaphoreSlim gate = InMemoryCompletionLocks.GetOrAdd(campaignId, static _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                CampaignRecord? campaign = await dbContext.Campaigns
                    .FirstOrDefaultAsync(c => c.Id == campaignId, cancellationToken);

                if (campaign is null || campaign.Status != CampaignStatus.Running)
                {
                    return;
                }

                bool hasPending = await dbContext.Deliveries
                    .AnyAsync(d => d.CampaignId == campaignId && d.Status == DeliveryStatus.Pending, cancellationToken);

                if (hasPending)
                {
                    return;
                }

                campaign.Status = CampaignStatus.Completed;
                campaign.CompletedAtUtc = completedAtUtc;
                campaign.UpdatedAtUtc = completedAtUtc;
                await dbContext.SaveChangesAsync(cancellationToken);
                completed = true;
            }
            finally
            {
                gate.Release();
            }
        }

        if (completed)
        {
            logger.LogInformation(
                "Chiến dịch {CampaignId} đã xử lý xong toàn bộ delivery và tự động chuyển sang trạng thái Completed lúc {CompletedAtUtc}.",
                campaignId,
                completedAtUtc);
        }
    }
}
