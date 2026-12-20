using Shared.Contracts.Enums;

namespace Notification.Worker.Sending;

/// <summary>
/// Chọn bộ gửi phù hợp theo kênh thông báo của chiến dịch.
/// </summary>
public interface INotificationSenderResolver
{
    INotificationSender Resolve(NotificationChannel channel);
}

public sealed class NotificationSenderResolver(IEnumerable<INotificationSender> senders) : INotificationSenderResolver
{
    private readonly Dictionary<NotificationChannel, INotificationSender> _sendersByChannel =
        senders.ToDictionary(s => s.Channel);

    public INotificationSender Resolve(NotificationChannel channel)
    {
        if (_sendersByChannel.TryGetValue(channel, out INotificationSender? sender))
        {
            return sender;
        }

        throw new NotSupportedException($"Không tìm thấy bộ gửi hỗ trợ kênh '{channel}'.");
    }
}
