using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using MassNotification.CampaignApi.Messaging;
using Shared.Contracts.Constants;
using Shared.Contracts.Messages;

namespace MassNotification.UnitTests.TestInfrastructure;

/// <summary>
/// Test double cho INotificationPublisher ghi lại các message đã phát mà không cần kết nối RabbitMQ thật.
/// </summary>
internal sealed class RecordingNotificationPublisher : INotificationPublisher
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public ConcurrentQueue<NotificationJobMessage> PublishedMessages { get; } = new();

    public Exception? NextException { get; set; }

    public Task PublishAsync(
        NotificationJobMessage message,
        string routingKey = MessagingConstants.SendRoutingKey,
        CancellationToken cancellationToken = default)
    {
        if (NextException is not null)
        {
            return Task.FromException(NextException);
        }

        PublishedMessages.Enqueue(message);
        return Task.CompletedTask;
    }

    public Task PublishRawJsonAsync(
        Guid messageId,
        Guid campaignId,
        Guid deliveryId,
        int retryAttempt,
        string correlationId,
        DateTimeOffset enqueuedAtUtc,
        ReadOnlyMemory<byte> utf8JsonPayload,
        string routingKey = MessagingConstants.SendRoutingKey,
        CancellationToken cancellationToken = default)
    {
        if (NextException is not null)
        {
            return Task.FromException(NextException);
        }

        NotificationJobMessage? message = JsonSerializer.Deserialize<NotificationJobMessage>(utf8JsonPayload.Span, JsonOptions);
        if (message is not null)
        {
            PublishedMessages.Enqueue(message);
        }

        return Task.CompletedTask;
    }

    public async Task WaitForCountAsync(int expectedCount, TimeSpan? timeout = null)
    {
        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(3);
        Stopwatch stopwatch = Stopwatch.StartNew();

        while (PublishedMessages.Count < expectedCount && stopwatch.Elapsed < effectiveTimeout)
        {
            await Task.Delay(15);
        }
    }
}
