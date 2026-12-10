using Microsoft.Extensions.Options;

namespace MassNotification.CampaignApi.Messaging;

/// <summary>
/// Dịch vụ nền định kỳ hoặc tức thời đọc OutboxMessages chưa xử lý để đẩy sang RabbitMQ.
/// </summary>
public sealed class OutboxDispatcherService(
    IServiceScopeFactory scopeFactory,
    OutboxSignal outboxSignal,
    IOptions<OutboxOptions> optionsAccessor,
    ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    private const int DefaultPollIntervalMs = 1000;
    private const int DefaultBatchSize = 100;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        OutboxOptions options = optionsAccessor.Value;
        if (!options.Enabled)
        {
            logger.LogInformation("OutboxDispatcherService đang tắt theo cấu hình.");
            return;
        }

        int pollIntervalMs = options.PollIntervalMs > 0 ? options.PollIntervalMs : DefaultPollIntervalMs;
        int batchSize = options.BatchSize > 0 ? options.BatchSize : DefaultBatchSize;

        logger.LogInformation(
            "OutboxDispatcherService đã khởi động (PollIntervalMs={PollIntervalMs}, BatchSize={BatchSize}).",
            pollIntervalMs,
            batchSize);

        while (!stoppingToken.IsCancellationRequested)
        {
            int published = 0;

            try
            {
                await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
                OutboxBatchProcessor processor = scope.ServiceProvider.GetRequiredService<OutboxBatchProcessor>();
                published = await processor.ProcessNextBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi không mong muốn trong vòng lặp OutboxDispatcherService.");
            }

            if (published >= batchSize)
            {
                continue;
            }

            try
            {
                await outboxSignal.WaitAsync(TimeSpan.FromMilliseconds(pollIntervalMs), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        logger.LogInformation("OutboxDispatcherService đã dừng.");
    }
}
