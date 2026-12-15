using System.Text.Json;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Notification.Worker.Processing;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Shared.Contracts.Constants;
using Shared.Contracts.Messages;

namespace Notification.Worker.Messaging;

/// <summary>
/// BackgroundService kết nối RabbitMQ, khai báo topology và lắng nghe job gửi thông báo.
/// </summary>
public sealed class NotificationConsumerWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<WorkerRabbitMqOptions> rabbitMqOptionsAccessor,
    IOptions<WorkerOptions> workerOptionsAccessor,
    ILogger<NotificationConsumerWorker> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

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

                AsyncEventingBasicConsumer consumer = new(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    NotificationJobMessage? job = JsonSerializer.Deserialize<NotificationJobMessage>(ea.Body.Span, JsonOptions);
                    if (job is null)
                    {
                        return;
                    }

                    await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                    INotificationJobProcessor processor = scope.ServiceProvider.GetRequiredService<INotificationJobProcessor>();
                    await processor.ProcessAsync(job, workerId, stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: MessagingConstants.SendQueueName,
                    autoAck: true,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "Worker {WorkerId} đang lắng nghe hàng đợi '{QueueName}'.",
                    workerId,
                    MessagingConstants.SendQueueName);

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
}
