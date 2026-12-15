using Notification.Worker.Configuration;
using RabbitMQ.Client;
using Shared.Contracts.Constants;

namespace Notification.Worker.Messaging;

/// <summary>
/// Khai báo idempotent exchange, các hàng đợi bền vững và binding cho Notification.Worker.
/// </summary>
public static class WorkerTopologyInitializer
{
    public static async Task DeclareAsync(
        IChannel channel,
        WorkerRabbitMqOptions options,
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
            arguments: MessagingConstants.BuildSendQueueArguments(),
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
            arguments: MessagingConstants.BuildRetryQueueArguments(options.RetryDelayMs),
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: MessagingConstants.RetryQueueName,
            exchange: MessagingConstants.ExchangeName,
            routingKey: MessagingConstants.RetryRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);
    }
}
