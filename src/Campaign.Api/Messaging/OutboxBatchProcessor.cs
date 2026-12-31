using System.Text;
using System.Text.Json;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Contracts.Constants;
using Shared.Contracts.Messages;

namespace MassNotification.CampaignApi.Messaging;

/// <summary>
/// Đọc từng lô OutboxMessage chưa phát và đẩy sang RabbitMQ qua INotificationPublisher.
/// </summary>
public sealed class OutboxBatchProcessor(
    NotificationDbContext dbContext,
    INotificationPublisher publisher,
    IOptions<OutboxOptions> optionsAccessor,
    ILogger<OutboxBatchProcessor> logger)
{
    private const int DefaultBatchSize = 100;
    private const int MaxErrorLength = 1000;

    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<int> ProcessNextBatchAsync(CancellationToken cancellationToken = default)
    {
        int configuredBatchSize = optionsAccessor.Value.BatchSize;
        int batchSize = configuredBatchSize > 0 ? configuredBatchSize : DefaultBatchSize;

        List<OutboxMessage> pending = await dbContext.OutboxMessages
            .Where(o => o.ProcessedAtUtc == null)
            .OrderBy(o => o.CreatedAtUtc)
            .ThenBy(o => o.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);

        if (pending.Count == 0)
        {
            return 0;
        }

        int publishedCount = 0;

        foreach (OutboxMessage item in pending)
        {
            item.PublishAttempts++;

            using IDisposable? scope = logger.BeginScope(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["CorrelationId"] = item.CorrelationId,
                ["OutboxMessageId"] = item.Id,
                ["DeliveryId"] = item.AggregateId
            });

            try
            {
                NotificationJobMessage job = JsonSerializer.Deserialize<NotificationJobMessage>(item.Payload, WebJsonOptions)
                    ?? throw new InvalidOperationException($"OutboxMessage '{item.Id}' có payload JSON rỗng hoặc không hợp lệ.");

                byte[] utf8Bytes = Encoding.UTF8.GetBytes(item.Payload);

                await publisher.PublishRawJsonAsync(
                    item.Id,
                    job.CampaignId,
                    job.DeliveryId,
                    job.RetryAttempt,
                    item.CorrelationId,
                    job.EnqueuedAtUtc,
                    utf8Bytes,
                    MessagingConstants.SendRoutingKey,
                    cancellationToken);

                item.ProcessedAtUtc = DateTimeOffset.UtcNow;
                item.LastError = null;
                publishedCount++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                item.LastError = ex.Message.Length > MaxErrorLength
                    ? ex.Message[..MaxErrorLength]
                    : ex.Message;

                logger.LogWarning(
                    ex,
                    "Không thể phát OutboxMessage {OutboxMessageId} (DeliveryId: {DeliveryId}, lần thử: {PublishAttempts}).",
                    item.Id,
                    item.AggregateId,
                    item.PublishAttempts);

                // Dừng lô hiện tại khi broker lỗi để giữ thứ tự và chờ chu kỳ sau.
                break;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return publishedCount;
    }
}
