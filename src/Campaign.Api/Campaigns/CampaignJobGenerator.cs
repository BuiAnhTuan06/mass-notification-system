using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using MassNotification.CampaignApi.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Constants;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.CampaignApi.Campaigns;

/// <summary>
/// Xử lý kích hoạt chiến dịch và sinh các job gửi thông báo theo từng batch.
/// </summary>
public sealed class CampaignJobGenerator(
    NotificationDbContext dbContext,
    INotificationPublisher publisher,
    IConfiguration configuration,
    ILogger<CampaignJobGenerator> logger)
{
    private const int DefaultBatchSize = 500;

    public enum StartOutcome
    {
        Started = 0,
        NotFound = 1,
        InvalidState = 2
    }

    public sealed record StartResult(
        StartOutcome Outcome,
        StartCampaignResponse? Response = null,
        CampaignStatus? CurrentStatus = null
    );

    public async Task<StartResult> StartCampaignAsync(
        Guid campaignId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        int configuredBatchSize = configuration.GetValue("CampaignProcessing:BatchSize", DefaultBatchSize);
        int batchSize = configuredBatchSize > 0 ? configuredBatchSize : DefaultBatchSize;

        IDbContextTransaction? transaction = null;
        if (dbContext.Database.IsRelational())
        {
            transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            Campaign? campaign = await dbContext.Campaigns
                .FirstOrDefaultAsync(c => c.Id == campaignId, cancellationToken);

            if (campaign is null)
            {
                return new StartResult(StartOutcome.NotFound);
            }

            if (campaign.Status != CampaignStatus.Draft)
            {
                return new StartResult(StartOutcome.InvalidState, CurrentStatus: campaign.Status);
            }

            var recipients = await dbContext.Recipients
                .AsNoTracking()
                .Where(r => r.CampaignId == campaignId
                    && !dbContext.Deliveries.Any(d => d.RecipientId == r.Id))
                .OrderBy(r => r.Id)
                .Select(r => new
                {
                    r.Id,
                    r.Address,
                    r.DisplayName
                })
                .ToListAsync(cancellationToken);

            DateTimeOffset startedAtUtc = DateTimeOffset.UtcNow;
            campaign.Status = CampaignStatus.Running;
            campaign.StartedAtUtc = startedAtUtc;
            campaign.UpdatedAtUtc = startedAtUtc;

            await dbContext.SaveChangesAsync(cancellationToken);

            List<NotificationJobMessage> messagesToPublish = new(recipients.Count);

            foreach (var batch in recipients.Chunk(batchSize))
            {
                List<Delivery> deliveryBatch = new(batch.Length);

                foreach (var recipient in batch)
                {
                    Guid deliveryId = Guid.CreateVersion7();

                    deliveryBatch.Add(new Delivery
                    {
                        Id = deliveryId,
                        CampaignId = campaign.Id,
                        RecipientId = recipient.Id,
                        Status = DeliveryStatus.Pending,
                        AttemptCount = 0,
                        ManualRetryCount = 0,
                        CreatedAtUtc = startedAtUtc,
                        UpdatedAtUtc = startedAtUtc
                    });

                    messagesToPublish.Add(new NotificationJobMessage(
                        MessageId: Guid.CreateVersion7(),
                        DeliveryId: deliveryId,
                        CampaignId: campaign.Id,
                        RecipientId: recipient.Id,
                        Channel: campaign.Channel,
                        RecipientAddress: recipient.Address,
                        RecipientName: recipient.DisplayName,
                        Subject: campaign.Subject,
                        Body: campaign.Body,
                        RetryAttempt: 0,
                        ManualRetryGeneration: 0,
                        CorrelationId: correlationId,
                        EnqueuedAtUtc: startedAtUtc
                    ));
                }

                dbContext.Deliveries.AddRange(deliveryBatch);
                await dbContext.SaveChangesAsync(cancellationToken);

                // Giải phóng ChangeTracker sau mỗi batch để giữ bộ nhớ ổn định khi danh sách lớn.
                foreach (Delivery savedDelivery in deliveryBatch)
                {
                    dbContext.Entry(savedDelivery).State = EntityState.Detached;
                }
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            foreach (NotificationJobMessage job in messagesToPublish)
            {
                await publisher.PublishAsync(job, MessagingConstants.SendRoutingKey, cancellationToken);
            }

            logger.LogInformation(
                "Đã kích hoạt chiến dịch {CampaignId} (CorrelationId: {CorrelationId}): sinh {QueuedCount} job (batchSize={BatchSize}).",
                campaign.Id,
                correlationId,
                messagesToPublish.Count,
                batchSize);

            StartCampaignResponse response = new(
                campaign.Id,
                campaign.Status,
                messagesToPublish.Count,
                startedAtUtc
            );

            return new StartResult(StartOutcome.Started, response);
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }
    }
}
