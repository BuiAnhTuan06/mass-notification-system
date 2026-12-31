using System.Text.Json;
using RabbitMQ.Client;
using Shared.Contracts.Constants;
using Shared.Contracts.Messages;

namespace Notification.Worker.Messaging;

/// <summary>
/// Bộ chuyển đổi thread-safe bọc IChannel của RabbitMQ.Client cho các tác vụ xử lý job song song.
/// </summary>
public sealed class RabbitMqConsumerChannelAdapter(IChannel channel) : IAmqpConsumerChannel, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SemaphoreSlim _channelLock = new(1, 1);

    public async Task SetPrefetchAsync(ushort prefetchCount, CancellationToken cancellationToken = default)
    {
        await _channelLock.WaitAsync(cancellationToken);
        try
        {
            await channel.BasicQosAsync(
                prefetchSize: 0,
                prefetchCount: prefetchCount,
                global: false,
                cancellationToken: cancellationToken);
        }
        finally
        {
            _channelLock.Release();
        }
    }

    public async Task PublishRetryAsync(NotificationJobMessage retryJob, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(retryJob);

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(retryJob, JsonOptions);
        BasicProperties properties = new()
        {
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = retryJob.MessageId.ToString(),
            CorrelationId = retryJob.CorrelationId,
            Timestamp = new AmqpTimestamp(retryJob.EnqueuedAtUtc.ToUnixTimeSeconds()),
            Headers = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [MessagingConstants.AmqpCorrelationIdHeader] = retryJob.CorrelationId,
                [MessagingConstants.AmqpRetryAttemptHeader] = retryJob.RetryAttempt,
                [MessagingConstants.AmqpCampaignIdHeader] = retryJob.CampaignId.ToString(),
                [MessagingConstants.AmqpDeliveryIdHeader] = retryJob.DeliveryId.ToString()
            }
        };

        await _channelLock.WaitAsync(cancellationToken);
        try
        {
            await channel.BasicPublishAsync(
                exchange: MessagingConstants.ExchangeName,
                routingKey: MessagingConstants.RetryRoutingKey,
                mandatory: true,
                basicProperties: properties,
                body: payloadBytes,
                cancellationToken: cancellationToken);
        }
        finally
        {
            _channelLock.Release();
        }
    }

    public async Task AckAsync(ulong deliveryTag, CancellationToken cancellationToken = default)
    {
        await _channelLock.WaitAsync(cancellationToken);
        try
        {
            await channel.BasicAckAsync(
                deliveryTag: deliveryTag,
                multiple: false,
                cancellationToken: cancellationToken);
        }
        finally
        {
            _channelLock.Release();
        }
    }

    public async Task NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default)
    {
        await _channelLock.WaitAsync(cancellationToken);
        try
        {
            await channel.BasicNackAsync(
                deliveryTag: deliveryTag,
                multiple: false,
                requeue: requeue,
                cancellationToken: cancellationToken);
        }
        finally
        {
            _channelLock.Release();
        }
    }

    public void Dispose()
    {
        _channelLock.Dispose();
    }
}
