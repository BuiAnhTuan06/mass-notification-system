using Shared.Contracts.Constants;
using Shared.Contracts.Messages;

namespace MassNotification.CampaignApi.Messaging;

/// <summary>
/// Cổng phát bản tin job gửi thông báo sang RabbitMQ.
/// </summary>
public interface INotificationPublisher
{
    Task PublishAsync(
        NotificationJobMessage message,
        string routingKey = MessagingConstants.SendRoutingKey,
        CancellationToken cancellationToken = default);

    Task PublishRawJsonAsync(
        Guid messageId,
        Guid campaignId,
        Guid deliveryId,
        int retryAttempt,
        string correlationId,
        DateTimeOffset enqueuedAtUtc,
        ReadOnlyMemory<byte> utf8JsonPayload,
        string routingKey = MessagingConstants.SendRoutingKey,
        CancellationToken cancellationToken = default);
}
