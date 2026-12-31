using Shared.Contracts.Messages;

namespace Notification.Worker.Messaging;

/// <summary>
/// Giao diện trừu tượng cho kênh tiêu thụ AMQP hỗ trợ prefetch, publish retry queue và xác nhận thủ công (ack/nack).
/// </summary>
public interface IAmqpConsumerChannel
{
    Task SetPrefetchAsync(ushort prefetchCount, CancellationToken cancellationToken = default);

    Task PublishRetryAsync(NotificationJobMessage retryJob, CancellationToken cancellationToken = default);

    Task AckAsync(ulong deliveryTag, CancellationToken cancellationToken = default);

    Task NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default);
}
