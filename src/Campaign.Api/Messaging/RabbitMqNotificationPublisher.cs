using System.Text.Json;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Retry;
using RabbitMQ.Client;
using Shared.Contracts.Constants;
using Shared.Contracts.Messages;

namespace MassNotification.CampaignApi.Messaging;

/// <summary>
/// Cài đặt phát bản tin RabbitMQ hỗ trợ kết nối lười, khai báo topology idempotent và Publisher Confirms.
/// </summary>
public sealed class RabbitMqNotificationPublisher(
    IOptions<RabbitMqOptions> optionsAccessor,
    ILogger<RabbitMqNotificationPublisher> logger) : INotificationPublisher, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RabbitMqOptions _options = optionsAccessor.Value;
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private readonly ResiliencePipeline _brokerRetryPipeline = CreateBrokerRetryPipeline(logger);

    private IConnection? _connection;
    private IChannel? _channel;
    private bool _disposed;

    public static ResiliencePipeline CreateBrokerRetryPipeline(
        ILogger? logger = null,
        TimeSpan? baseDelay = null,
        int maxRetryAttempts = 3)
    {
        TimeSpan delay = baseDelay ?? TimeSpan.FromMilliseconds(300);
        int retries = maxRetryAttempts > 0 ? maxRetryAttempts : 1;

        return new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = retries,
                Delay = delay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder()
                    .Handle<Exception>(static ex => ex is not OperationCanceledException and not ObjectDisposedException),
                OnRetry = args =>
                {
                    logger?.LogWarning(
                        args.Outcome.Exception,
                        "Gián đoạn kết nối RabbitMQ khi phát message; thử lại lần {Attempt}/{MaxRetries} sau {DelayMs}ms.",
                        args.AttemptNumber + 1,
                        retries,
                        (int)args.RetryDelay.TotalMilliseconds);

                    return ValueTask.CompletedTask;
                }
            })
            .Build();
    }

    public Task PublishAsync(
        NotificationJobMessage message,
        string routingKey = MessagingConstants.SendRoutingKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        return PublishRawJsonAsync(
            message.MessageId,
            message.CampaignId,
            message.DeliveryId,
            message.RetryAttempt,
            message.CorrelationId,
            message.EnqueuedAtUtc,
            payloadBytes,
            routingKey,
            cancellationToken);
    }

    public async Task PublishRawJsonAsync(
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
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _publishLock.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            await _brokerRetryPipeline.ExecuteAsync(async ct =>
            {
                try
                {
                    IChannel channel = await EnsureChannelAsync(ct);
                    BasicProperties properties = CreateBasicProperties(
                        messageId,
                        campaignId,
                        deliveryId,
                        retryAttempt,
                        correlationId,
                        enqueuedAtUtc);

                    await channel.BasicPublishAsync(
                        exchange: MessagingConstants.ExchangeName,
                        routingKey: routingKey,
                        mandatory: true,
                        basicProperties: properties,
                        body: utf8JsonPayload,
                        cancellationToken: ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    await ResetConnectionAsync();
                    throw;
                }
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "Lỗi phát message {MessageId} (DeliveryId: {DeliveryId}) tới RabbitMQ ({HostName}:{Port}).",
                messageId,
                deliveryId,
                _options.HostName,
                _options.Port);
            await ResetConnectionAsync();
            throw;
        }
        finally
        {
            _publishLock.Release();
        }
    }

    public static BasicProperties CreateBasicProperties(
        Guid messageId,
        Guid campaignId,
        Guid deliveryId,
        int retryAttempt,
        string correlationId,
        DateTimeOffset enqueuedAtUtc)
    {
        return new BasicProperties
        {
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = messageId.ToString(),
            CorrelationId = correlationId,
            Timestamp = new AmqpTimestamp(enqueuedAtUtc.ToUnixTimeSeconds()),
            Headers = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [MessagingConstants.AmqpCorrelationIdHeader] = correlationId,
                [MessagingConstants.AmqpRetryAttemptHeader] = retryAttempt,
                [MessagingConstants.AmqpCampaignIdHeader] = campaignId.ToString(),
                [MessagingConstants.AmqpDeliveryIdHeader] = deliveryId.ToString()
            }
        };
    }

    private async Task<IChannel> EnsureChannelAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true } && _channel is { IsOpen: true })
        {
            return _channel;
        }

        await ResetConnectionAsync();

        ConnectionFactory factory = new()
        {
            HostName = _options.HostName,
            Port = _options.Port,
            VirtualHost = _options.VirtualHost,
            UserName = _options.UserName,
            Password = _options.Password,
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
            RequestedHeartbeat = TimeSpan.FromSeconds(30),
            NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
            ClientProvidedName = "campaign-api-publisher"
        };

        IConnection? connection = null;
        IChannel? channel = null;

        try
        {
            connection = await factory.CreateConnectionAsync(cancellationToken);

            CreateChannelOptions channelOptions = new(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true);
            channel = await connection.CreateChannelAsync(channelOptions, cancellationToken);

            await RabbitMqTopology.DeclareAsync(channel, _options, cancellationToken);

            _connection = connection;
            _channel = channel;

            logger.LogInformation(
                "Đã kết nối RabbitMQ ({HostName}:{Port}, vhost '{VirtualHost}') và khai báo topology với Publisher Confirms.",
                _options.HostName,
                _options.Port,
                _options.VirtualHost);

            return _channel;
        }
        catch
        {
            if (channel is not null)
            {
                await channel.DisposeAsync();
            }

            if (connection is not null)
            {
                await connection.DisposeAsync();
            }

            throw;
        }
    }

    private async Task ResetConnectionAsync()
    {
        if (_channel is not null)
        {
            try
            {
                await _channel.DisposeAsync();
            }
            catch
            {
                // Bỏ qua lỗi đóng kênh đã ngắt kết nối.
            }

            _channel = null;
        }

        if (_connection is not null)
        {
            try
            {
                await _connection.DisposeAsync();
            }
            catch
            {
                // Bỏ qua lỗi đóng kết nối đã ngắt.
            }

            _connection = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _publishLock.WaitAsync();
        try
        {
            await ResetConnectionAsync();
        }
        finally
        {
            _publishLock.Release();
            _publishLock.Dispose();
        }
    }
}
