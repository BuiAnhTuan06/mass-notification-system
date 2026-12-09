using RabbitMQ.Client;
using Shared.Contracts.Constants;

namespace MassNotification.CampaignApi.Messaging;

/// <summary>
/// Khai báo idempotent exchange, các hàng đợi bền vững và binding theo đặc tả topology RabbitMQ.
/// </summary>
public static class RabbitMqTopology
{
    public static Dictionary<string, object?> BuildSendQueueArguments()
    {
        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["x-dead-letter-exchange"] = MessagingConstants.ExchangeName,
            ["x-dead-letter-routing-key"] = MessagingConstants.DeadLetterRoutingKey
        };
    }

    public static Dictionary<string, object?> BuildRetryQueueArguments(int retryDelayMs)
    {
        int effectiveDelayMs = retryDelayMs > 0 ? retryDelayMs : 5000;

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["x-dead-letter-exchange"] = MessagingConstants.ExchangeName,
            ["x-dead-letter-routing-key"] = MessagingConstants.SendRoutingKey,
            ["x-message-ttl"] = effectiveDelayMs
        };
    }

    public static async Task DeclareAsync(
        IChannel channel,
        RabbitMqOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(options);

        await channel.ExchangeDeclareAsync(
            exchange: MessagingConstants.ExchangeName,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: MessagingConstants.DeadLetterQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: MessagingConstants.DeadLetterQueueName,
            exchange: MessagingConstants.ExchangeName,
            routingKey: MessagingConstants.DeadLetterRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: MessagingConstants.SendQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: BuildSendQueueArguments(),
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: MessagingConstants.SendQueueName,
            exchange: MessagingConstants.ExchangeName,
            routingKey: MessagingConstants.SendRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: MessagingConstants.RetryQueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: BuildRetryQueueArguments(options.RetryDelayMs),
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: MessagingConstants.RetryQueueName,
            exchange: MessagingConstants.ExchangeName,
            routingKey: MessagingConstants.RetryRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);
    }
}
