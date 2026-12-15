using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Shared.Contracts.Constants;

namespace Notification.Worker.Messaging;

/// <summary>
/// BackgroundService kết nối RabbitMQ, thiết lập BasicQos prefetch và điều phối xử lý từng job với manual ack/nack.
/// </summary>
public sealed class NotificationConsumerWorker(
    AmqpDeliveryCoordinator coordinator,
    IOptions<WorkerRabbitMqOptions> rabbitMqOptionsAccessor,
    IOptions<WorkerOptions> workerOptionsAccessor,
    ILogger<NotificationConsumerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        WorkerRabbitMqOptions rabbitOptions = rabbitMqOptionsAccessor.Value;
        WorkerOptions workerOptions = workerOptionsAccessor.Value;
        string workerId = workerOptions.ResolveWorkerId();
        int reconnectDelayMs = rabbitOptions.ReconnectDelayMs > 0 ? rabbitOptions.ReconnectDelayMs : 3000;

        logger.LogInformation(
            "NotificationConsumerWorker {WorkerId} đã khởi động (RabbitMQ: {HostName}:{Port}).",
            workerId,
            rabbitOptions.HostName,
            rabbitOptions.Port);

        while (!stoppingToken.IsCancellationRequested)
        {
            IConnection? connection = null;
            IChannel? channel = null;
            RabbitMqConsumerChannelAdapter? channelAdapter = null;
            SemaphoreSlim? concurrencyGate = null;
            ConcurrentDictionary<long, Task> activeJobs = new();
            long jobSequence = 0;

            try
            {
                ConnectionFactory factory = new()
                {
                    HostName = rabbitOptions.HostName,
                    Port = rabbitOptions.Port,
                    VirtualHost = rabbitOptions.VirtualHost,
                    UserName = rabbitOptions.UserName,
                    Password = rabbitOptions.Password,
                    AutomaticRecoveryEnabled = true,
                    NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
                    ClientProvidedName = $"notification-worker-{workerId}"
                };

                connection = await factory.CreateConnectionAsync(stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await WorkerTopologyInitializer.DeclareAsync(channel, rabbitOptions, stoppingToken);

                channelAdapter = new RabbitMqConsumerChannelAdapter(channel);
                ushort prefetchCount = await coordinator.ConfigureChannelAsync(channelAdapter, stoppingToken);
                concurrencyGate = new SemaphoreSlim(prefetchCount, prefetchCount);

                AsyncEventingBasicConsumer consumer = new(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    byte[] payloadCopy = ea.Body.ToArray();
                    string? headerCorrelationId = ExtractCorrelationId(ea.BasicProperties?.Headers);
                    ulong deliveryTag = ea.DeliveryTag;

                    try
                    {
                        await concurrencyGate.WaitAsync(stoppingToken);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        return;
                    }

                    long seq = Interlocked.Increment(ref jobSequence);
                    TaskCompletionSource startGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

                    Task jobTask = Task.Run(async () =>
                    {
                        await startGate.Task;
                        try
                        {
                            await coordinator.HandleDeliveryAsync(
                                channelAdapter,
                                deliveryTag,
                                payloadCopy,
                                headerCorrelationId,
                                stoppingToken);
                        }
                        finally
                        {
                            activeJobs.TryRemove(seq, out Task? _);
                            concurrencyGate.Release();
                        }
                    }, CancellationToken.None);

                    activeJobs[seq] = jobTask;
                    startGate.SetResult();
                };

                await channel.BasicConsumeAsync(
                    queue: MessagingConstants.SendQueueName,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "Worker {WorkerId} đang lắng nghe '{QueueName}' (PrefetchCount={PrefetchCount}, AutoAck=false).",
                    workerId,
                    MessagingConstants.SendQueueName,
                    prefetchCount);

                while (!stoppingToken.IsCancellationRequested && channel.IsOpen)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Worker {WorkerId} mất kết nối hoặc chưa kết nối được tới RabbitMQ ({HostName}:{Port}). Thử lại sau {DelayMs}ms.",
                    workerId,
                    rabbitOptions.HostName,
                    rabbitOptions.Port,
                    reconnectDelayMs);
            }
            finally
            {
                if (!activeJobs.IsEmpty)
                {
                    try
                    {
                        await Task.WhenAll(activeJobs.Values);
                    }
                    catch
                    {
                        // Ngoại lệ từng job đã được ghi nhận và xử lý nack bên trong AmqpDeliveryCoordinator.
                    }
                }

                concurrencyGate?.Dispose();
                channelAdapter?.Dispose();

                if (channel is not null)
                {
                    try
                    {
                        await channel.DisposeAsync();
                    }
                    catch
                    {
                        // Bỏ qua lỗi khi giải phóng kênh đã đóng.
                    }
                }

                if (connection is not null)
                {
                    try
                    {
                        await connection.DisposeAsync();
                    }
                    catch
                    {
                        // Bỏ qua lỗi khi giải phóng kết nối đã đóng.
                    }
                }
            }

            if (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(reconnectDelayMs), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        logger.LogInformation("NotificationConsumerWorker {WorkerId} đã dừng.", workerId);
    }

    private static string? ExtractCorrelationId(IDictionary<string, object?>? headers)
    {
        if (headers is null || !headers.TryGetValue(MessagingConstants.AmqpCorrelationIdHeader, out object? raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            ReadOnlyMemory<byte> memory => Encoding.UTF8.GetString(memory.Span),
            string text => text,
            _ => raw.ToString()
        };
    }
}
