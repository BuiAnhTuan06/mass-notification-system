using RabbitMQ.Client;

namespace Notification.Worker.Messaging;

/// <summary>
/// Bộ chuyển đổi thread-safe bọc IChannel của RabbitMQ.Client cho các tác vụ xử lý job song song.
/// </summary>
public sealed class RabbitMqConsumerChannelAdapter(IChannel channel) : IAmqpConsumerChannel, IDisposable
{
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
