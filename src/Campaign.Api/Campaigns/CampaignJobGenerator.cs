using System.Text.Json;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using MassNotification.CampaignApi.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.CampaignApi.Campaigns;

/// <summary>
/// Xử lý kích hoạt chiến dịch, sinh job Delivery (Pending) và OutboxMessage trong cùng transaction.
/// </summary>
public sealed class CampaignJobGenerator(
    NotificationDbContext dbContext,
    CampaignStateCoordinator stateCoordinator,
    OutboxSignal outboxSignal,
    IConfiguration configuration,
    ILogger<CampaignJobGenerator> logger)
{
    private const int DefaultBatchSize = 500;
    private const int DefaultMaxManualRetries = 3;
    private const string AggregateTypeDelivery = "Delivery";
    private const string MessageTypeNotificationJob = nameof(NotificationJobMessage);

    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    public enum StartOutcome
    {
        Started = 0,
        NotFound = 1,
        InvalidState = 2
    }

    public sealed record StartResult(
        StartOutcome Outcome,
        StartCampaignResponse? Response = null,
        CampaignStatus? CurrentStatus = null,
        string? ConflictDetail = null
    );

    public enum RetryOutcome
    {
        Retried = 0,
        NoEligibleDeliveries = 1,
        NotFound = 2,
        InvalidState = 3
    }

    public sealed record RetryResult(
        RetryOutcome Outcome,
        RetryFailedDeliveriesResponse? Response = null,
        CampaignStatus? CurrentStatus = null,
        string? ConflictDetail = null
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
            DateTimeOffset startedAtUtc = DateTimeOffset.UtcNow;

            CampaignStateCoordinator.TransitionAttemptResult transition =
                await stateCoordinator.TryStartAsync(campaignId, startedAtUtc, cancellationToken);

            if (transition.Outcome == CampaignStateCoordinator.TransitionOutcome.NotFound)
            {
                return new StartResult(StartOutcome.NotFound);
            }

            if (transition.Outcome == CampaignStateCoordinator.TransitionOutcome.Conflict)
            {
                return new StartResult(
                    StartOutcome.InvalidState,
                    CurrentStatus: transition.CurrentStatus,
                    ConflictDetail: transition.ErrorDetail);
            }

            var campaignInfo = await dbContext.Campaigns
                .AsNoTracking()
                .Where(c => c.Id == campaignId)
                .Select(c => new
                {
                    c.Id,
                    c.Channel,
                    c.Subject,
                    c.Body
                })
                .FirstAsync(cancellationToken);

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

            int totalQueued = 0;

            foreach (var batch in recipients.Chunk(batchSize))
            {
                List<Delivery> deliveryBatch = new(batch.Length);
                List<OutboxMessage> outboxBatch = new(batch.Length);

                foreach (var recipient in batch)
                {
                    Guid deliveryId = Guid.CreateVersion7();
                    Guid messageId = Guid.CreateVersion7();

                    deliveryBatch.Add(new Delivery
                    {
                        Id = deliveryId,
                        CampaignId = campaignInfo.Id,
                        RecipientId = recipient.Id,
                        Status = DeliveryStatus.Pending,
                        AttemptCount = 0,
                        ManualRetryCount = 0,
                        CreatedAtUtc = startedAtUtc,
                        UpdatedAtUtc = startedAtUtc
                    });

                    NotificationJobMessage job = new(
                        MessageId: messageId,
                        DeliveryId: deliveryId,
                        CampaignId: campaignInfo.Id,
                        RecipientId: recipient.Id,
                        Channel: campaignInfo.Channel,
                        RecipientAddress: recipient.Address,
                        RecipientName: recipient.DisplayName,
                        Subject: campaignInfo.Subject,
                        Body: campaignInfo.Body,
                        RetryAttempt: 0,
                        ManualRetryGeneration: 0,
                        CorrelationId: correlationId,
                        EnqueuedAtUtc: startedAtUtc
                    );

                    outboxBatch.Add(new OutboxMessage
                    {
                        Id = messageId,
                        AggregateType = AggregateTypeDelivery,
                        AggregateId = deliveryId,
                        MessageType = MessageTypeNotificationJob,
                        Payload = JsonSerializer.Serialize(job, WebJsonOptions),
                        CorrelationId = correlationId,
                        CreatedAtUtc = startedAtUtc,
                        PublishAttempts = 0
                    });

                    totalQueued++;
                }

                dbContext.Deliveries.AddRange(deliveryBatch);
                dbContext.OutboxMessages.AddRange(outboxBatch);
                await dbContext.SaveChangesAsync(cancellationToken);

                // Giải phóng ChangeTracker sau mỗi batch để giữ bộ nhớ ổn định khi danh sách lớn.
                foreach (Delivery savedDelivery in deliveryBatch)
                {
                    dbContext.Entry(savedDelivery).State = EntityState.Detached;
                }

                foreach (OutboxMessage savedOutbox in outboxBatch)
                {
                    dbContext.Entry(savedOutbox).State = EntityState.Detached;
                }
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            if (totalQueued > 0)
            {
                outboxSignal.Notify();
            }

            logger.LogInformation(
                "Đã kích hoạt chiến dịch {CampaignId} (CorrelationId: {CorrelationId}): lưu {QueuedCount} job vào Outbox (batchSize={BatchSize}).",
                campaignInfo.Id,
                correlationId,
                totalQueued,
                batchSize);

            StartCampaignResponse response = new(
                campaignInfo.Id,
                CampaignStatus.Running,
                totalQueued,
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

    public async Task<RetryResult> RetryFailedDeliveriesAsync(
        Guid campaignId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        int configuredBatchSize = configuration.GetValue("CampaignProcessing:BatchSize", DefaultBatchSize);
        int batchSize = configuredBatchSize > 0 ? configuredBatchSize : DefaultBatchSize;

        int configuredMaxManualRetries = configuration.GetValue("CampaignProcessing:MaxManualRetries", DefaultMaxManualRetries);
        int maxManualRetries = configuredMaxManualRetries > 0 ? configuredMaxManualRetries : DefaultMaxManualRetries;

        IDbContextTransaction? transaction = null;
        if (dbContext.Database.IsRelational())
        {
            transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        }

        try
        {
            var campaignInfo = await dbContext.Campaigns
                .AsNoTracking()
                .Where(c => c.Id == campaignId)
                .Select(c => new
                {
                    c.Id,
                    c.Status,
                    c.Channel,
                    c.Subject,
                    c.Body
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (campaignInfo is null)
            {
                return new RetryResult(RetryOutcome.NotFound);
            }

            if (campaignInfo.Status == CampaignStatus.Draft)
            {
                Domain.StateTransitionDecision denial = Domain.CampaignStateMachine.Evaluate(
                    campaignInfo.Status,
                    Domain.CampaignTrigger.RetryFailed);

                return new RetryResult(
                    RetryOutcome.InvalidState,
                    CurrentStatus: campaignInfo.Status,
                    ConflictDetail: denial.DenialReason);
            }

            List<Delivery> failedDeliveries = await dbContext.Deliveries
                .Include(d => d.Recipient)
                .Where(d => d.CampaignId == campaignId && d.Status == DeliveryStatus.Failed)
                .OrderBy(d => d.Id)
                .ToListAsync(cancellationToken);

            List<Delivery> eligibleDeliveries = failedDeliveries
                .Where(d => d.ManualRetryCount < maxManualRetries)
                .ToList();

            int skippedMaxRetriesCount = failedDeliveries.Count - eligibleDeliveries.Count;
            DateTimeOffset retriedAtUtc = DateTimeOffset.UtcNow;

            if (eligibleDeliveries.Count == 0)
            {
                if (transaction is not null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                RetryFailedDeliveriesResponse emptyResponse = new(
                    campaignInfo.Id,
                    campaignInfo.Status.ToString(),
                    RetriedCount: 0,
                    SkippedMaxRetriesCount: skippedMaxRetriesCount,
                    MaxManualRetries: maxManualRetries,
                    RetriedAtUtc: retriedAtUtc);

                return new RetryResult(RetryOutcome.NoEligibleDeliveries, emptyResponse);
            }

            CampaignStateCoordinator.TransitionAttemptResult transition =
                await stateCoordinator.TryPrepareRetryFailedAsync(
                    campaignId,
                    retriedAtUtc,
                    eligibleDeliveries.Count,
                    cancellationToken);

            if (transition.Outcome == CampaignStateCoordinator.TransitionOutcome.NotFound)
            {
                return new RetryResult(RetryOutcome.NotFound);
            }

            if (transition.Outcome == CampaignStateCoordinator.TransitionOutcome.Conflict)
            {
                return new RetryResult(
                    RetryOutcome.InvalidState,
                    CurrentStatus: transition.CurrentStatus,
                    ConflictDetail: transition.ErrorDetail);
            }

            int retriedCount = 0;

            foreach (Delivery[] batch in eligibleDeliveries.Chunk(batchSize))
            {
                List<OutboxMessage> outboxBatch = new(batch.Length);

                foreach (Delivery delivery in batch)
                {
                    delivery.Status = DeliveryStatus.Pending;
                    delivery.ManualRetryCount += 1;
                    delivery.LastError = null;
                    delivery.UpdatedAtUtc = retriedAtUtc;

                    Guid messageId = Guid.CreateVersion7();
                    NotificationJobMessage job = new(
                        MessageId: messageId,
                        DeliveryId: delivery.Id,
                        CampaignId: campaignInfo.Id,
                        RecipientId: delivery.RecipientId,
                        Channel: campaignInfo.Channel,
                        RecipientAddress: delivery.Recipient.Address,
                        RecipientName: delivery.Recipient.DisplayName,
                        Subject: campaignInfo.Subject,
                        Body: campaignInfo.Body,
                        RetryAttempt: 0,
                        ManualRetryGeneration: delivery.ManualRetryCount,
                        CorrelationId: correlationId,
                        EnqueuedAtUtc: retriedAtUtc
                    );

                    outboxBatch.Add(new OutboxMessage
                    {
                        Id = messageId,
                        AggregateType = AggregateTypeDelivery,
                        AggregateId = delivery.Id,
                        MessageType = MessageTypeNotificationJob,
                        Payload = JsonSerializer.Serialize(job, WebJsonOptions),
                        CorrelationId = correlationId,
                        CreatedAtUtc = retriedAtUtc,
                        PublishAttempts = 0
                    });

                    retriedCount++;
                }

                dbContext.OutboxMessages.AddRange(outboxBatch);
                await dbContext.SaveChangesAsync(cancellationToken);

                foreach (Delivery savedDelivery in batch)
                {
                    dbContext.Entry(savedDelivery).State = EntityState.Detached;
                }

                foreach (OutboxMessage savedOutbox in outboxBatch)
                {
                    dbContext.Entry(savedOutbox).State = EntityState.Detached;
                }
            }

            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }

            outboxSignal.Notify();

            logger.LogInformation(
                "Đã kích hoạt chạy lại {RetriedCount} job thất bại cho chiến dịch {CampaignId} (bỏ qua {SkippedCount} job chạm giới hạn {MaxRetries} lần, CorrelationId: {CorrelationId}).",
                retriedCount,
                campaignInfo.Id,
                skippedMaxRetriesCount,
                maxManualRetries,
                correlationId);

            RetryFailedDeliveriesResponse response = new(
                campaignInfo.Id,
                nameof(CampaignStatus.Running),
                retriedCount,
                skippedMaxRetriesCount,
                maxManualRetries,
                retriedAtUtc);

            return new RetryResult(RetryOutcome.Retried, response);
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
