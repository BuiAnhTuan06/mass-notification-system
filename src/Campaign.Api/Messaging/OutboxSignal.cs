using System.Threading.Channels;

namespace MassNotification.CampaignApi.Messaging;

/// <summary>
/// Kênh tín hiệu nhẹ đánh thức OutboxDispatcherService ngay khi có bản ghi outbox mới.
/// </summary>
public sealed class OutboxSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
        SingleWriter = false
    });

    public void Notify()
    {
        _channel.Writer.TryWrite(true);
    }

    public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCts.CancelAfter(timeout);

        try
        {
            await _channel.Reader.WaitToReadAsync(linkedCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Hết chu kỳ chờ poll bình thường.
        }

        while (_channel.Reader.TryRead(out _))
        {
        }
    }
}
