using System.Text.Json;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Notification.Worker.Processing;
using Shared.Contracts.Messages;

namespace Notification.Worker.Messaging;

/// <summary>
/// Điều phối cấu hình BasicQos prefetch, giải mã an toàn, tạo scope độc lập và gửi ack/nack thủ công cho từng delivery.
/// </summary>
public sealed class AmqpDeliveryCoordinator(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerOptions> optionsAccessor,
    ILogger<AmqpDeliveryCoordinator> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly WorkerOptions _options = optionsAccessor.Value;

    public async Task<ushort> ConfigureChannelAsync(
        IAmqpConsumerChannel channel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);

        ushort prefetchCount = _options.GetEffectivePrefetchCount();
        await channel.SetPrefetchAsync(prefetchCount, cancellationToken);
        return prefetchCount;
    }

    public async Task HandleDeliveryAsync(
        IAmqpConsumerChannel channel,
        ulong deliveryTag,
        ReadOnlyMemory<byte> body,
        string? headerCorrelationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);

        string workerId = _options.ResolveWorkerId();

        if (!TryDeserializeJob(body, out NotificationJobMessage? job, out string? parseError) || job is null)
        {
            logger.LogError(
                "Worker {WorkerId} nhận poison message (DeliveryTag={DeliveryTag}): {Reason}. Chuyển sang DLQ.",
                workerId,
                deliveryTag,
                parseError);

            await SafeNackAsync(channel, deliveryTag, requeue: false);
            return;
        }

        string correlationId = !string.IsNullOrWhiteSpace(job.CorrelationId)
            ? job.CorrelationId.Trim()
            : !string.IsNullOrWhiteSpace(headerCorrelationId)
                ? headerCorrelationId.Trim()
                : $"corr-{job.DeliveryId:N}";

        using IDisposable? logScope = logger.BeginScope(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["WorkerId"] = workerId,
            ["CorrelationId"] = correlationId,
            ["CampaignId"] = job.CampaignId,
            ["DeliveryId"] = job.DeliveryId,
            ["MessageId"] = job.MessageId,
            ["RetryAttempt"] = job.RetryAttempt
        });

        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            INotificationJobProcessor processor = scope.ServiceProvider.GetRequiredService<INotificationJobProcessor>();

            JobConsumeDisposition disposition = await processor.ProcessAsync(job, workerId, cancellationToken);

            switch (disposition)
            {
                case JobConsumeDisposition.Ack:
                    await SafeAckAsync(channel, deliveryTag);
                    break;

                case JobConsumeDisposition.Retry:
                    NotificationJobMessage nextRetryJob = job with
                    {
                        MessageId = Guid.CreateVersion7(),
                        RetryAttempt = job.RetryAttempt + 1,
                        CorrelationId = correlationId,
                        EnqueuedAtUtc = DateTimeOffset.UtcNow
                    };
                    await channel.PublishRetryAsync(nextRetryJob, cancellationToken);
                    await SafeAckAsync(channel, deliveryTag);
                    break;

                case JobConsumeDisposition.DeadLetter:
                    await SafeNackAsync(channel, deliveryTag, requeue: false);
                    break;

                case JobConsumeDisposition.Requeue:
                    await SafeNackAsync(channel, deliveryTag, requeue: true);
                    break;

                default:
                    logger.LogWarning(
                        "Disposition không xác định ({Disposition}) cho DeliveryId {DeliveryId}, requeue message.",
                        disposition,
                        job.DeliveryId);
                    await SafeNackAsync(channel, deliveryTag, requeue: true);
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Worker {WorkerId} đang dừng khi xử lý DeliveryId {DeliveryId} (DeliveryTag={DeliveryTag}); hoàn trả message về queue.",
                workerId,
                job.DeliveryId,
                deliveryTag);
            await SafeNackAsync(channel, deliveryTag, requeue: true);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Lỗi bất ngờ khi Worker {WorkerId} xử lý DeliveryId {DeliveryId} (DeliveryTag={DeliveryTag}); hoàn trả message về queue.",
                workerId,
                job.DeliveryId,
                deliveryTag);
            await SafeNackAsync(channel, deliveryTag, requeue: true);
        }
    }

    private static bool TryDeserializeJob(
        ReadOnlyMemory<byte> body,
        out NotificationJobMessage? job,
        out string? error)
    {
        if (body.IsEmpty)
        {
            job = null;
            error = "Payload rỗng.";
            return false;
        }

        try
        {
            job = JsonSerializer.Deserialize<NotificationJobMessage>(body.Span, JsonOptions);
        }
        catch (JsonException ex)
        {
            job = null;
            error = $"JSON không hợp lệ ({ex.Message}).";
            return false;
        }

        if (job is null)
        {
            error = "Kết quả deserialize là null.";
            return false;
        }

        if (job.DeliveryId == Guid.Empty || job.CampaignId == Guid.Empty || string.IsNullOrWhiteSpace(job.RecipientAddress))
        {
            error = "Thiếu trường bắt buộc (DeliveryId, CampaignId hoặc RecipientAddress).";
            job = null;
            return false;
        }

        error = null;
        return true;
    }

    private async Task SafeAckAsync(IAmqpConsumerChannel channel, ulong deliveryTag)
    {
        try
        {
            await channel.AckAsync(deliveryTag, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Không thể gửi BasicAck cho DeliveryTag={DeliveryTag}.", deliveryTag);
        }
    }

    private async Task SafeNackAsync(IAmqpConsumerChannel channel, ulong deliveryTag, bool requeue)
    {
        try
        {
            await channel.NackAsync(deliveryTag, requeue, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Không thể gửi BasicNack(requeue={Requeue}) cho DeliveryTag={DeliveryTag}.",
                requeue,
                deliveryTag);
        }
    }
}
