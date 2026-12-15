using Microsoft.Extensions.Configuration;
using Notification.Worker.Configuration;
using Shared.Contracts.Constants;

namespace MassNotification.UnitTests;

public class NotificationWorkerConfigurationTests
{
    [Fact]
    public void WorkerAndRabbitMqOptions_ShouldBindFromEnvironmentConfiguration()
    {
        Dictionary<string, string?> values = new(StringComparer.Ordinal)
        {
            ["RabbitMq:HostName"] = "rabbitmq",
            ["RabbitMq:Port"] = "5672",
            ["RabbitMq:VirtualHost"] = "/notify",
            ["RabbitMq:UserName"] = "notification_rmq",
            ["RabbitMq:Password"] = "notification_rmq_dev",
            ["RabbitMq:RetryDelayMs"] = "6000",
            ["RabbitMq:ReconnectDelayMs"] = "4500",
            ["Worker:WorkerId"] = "worker-replica-01",
            ["Worker:PrefetchCount"] = "16",
            ["Worker:SimulatedFailureRate"] = "0.25",
            ["Worker:MinSimulatedDelayMs"] = "20",
            ["Worker:MaxSimulatedDelayMs"] = "180",
            ["Worker:MaxAutoRetries"] = "4"
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        WorkerRabbitMqOptions rabbitOptions = new();
        configuration.GetSection(WorkerRabbitMqOptions.SectionName).Bind(rabbitOptions);

        WorkerOptions workerOptions = new();
        configuration.GetSection(WorkerOptions.SectionName).Bind(workerOptions);

        Assert.Equal("rabbitmq", rabbitOptions.HostName);
        Assert.Equal(5672, rabbitOptions.Port);
        Assert.Equal("/notify", rabbitOptions.VirtualHost);
        Assert.Equal("notification_rmq", rabbitOptions.UserName);
        Assert.Equal("notification_rmq_dev", rabbitOptions.Password);
        Assert.Equal(6000, rabbitOptions.RetryDelayMs);
        Assert.Equal(4500, rabbitOptions.ReconnectDelayMs);

        Assert.Equal("worker-replica-01", workerOptions.ResolveWorkerId());
        Assert.Equal((ushort)16, workerOptions.GetEffectivePrefetchCount());
        Assert.Equal(0.25, workerOptions.SimulatedFailureRate);
        Assert.Equal(20, workerOptions.MinSimulatedDelayMs);
        Assert.Equal(180, workerOptions.MaxSimulatedDelayMs);
        Assert.Equal(4, workerOptions.MaxAutoRetries);
    }

    [Theory]
    [InlineData(-5, (ushort)10)]
    [InlineData(0, (ushort)10)]
    [InlineData(1, (ushort)1)]
    [InlineData(25, (ushort)25)]
    [InlineData(500, (ushort)250)]
    public void WorkerOptions_GetEffectivePrefetchCount_ShouldClampToSafeBounds(
        int configuredPrefetch,
        ushort expected)
    {
        WorkerOptions options = new()
        {
            PrefetchCount = configuredPrefetch
        };

        Assert.Equal(expected, options.GetEffectivePrefetchCount());
    }

    [Fact]
    public void WorkerOptions_ResolveWorkerId_ShouldFallbackToMachineAndProcessWhenBlank()
    {
        WorkerOptions options = new()
        {
            WorkerId = "   "
        };

        string resolved = options.ResolveWorkerId();

        Assert.Contains(Environment.MachineName, resolved);
        Assert.False(string.IsNullOrWhiteSpace(resolved));
    }

    [Fact]
    public void MessagingConstants_QueueArguments_ShouldMatchTopologyContract()
    {
        Dictionary<string, object?> sendArgs = MessagingConstants.BuildSendQueueArguments();
        Assert.Equal(MessagingConstants.ExchangeName, sendArgs["x-dead-letter-exchange"]);
        Assert.Equal(MessagingConstants.DeadLetterRoutingKey, sendArgs["x-dead-letter-routing-key"]);

        Dictionary<string, object?> retryArgs = MessagingConstants.BuildRetryQueueArguments(5000);
        Assert.Equal(MessagingConstants.ExchangeName, retryArgs["x-dead-letter-exchange"]);
        Assert.Equal(MessagingConstants.SendRoutingKey, retryArgs["x-dead-letter-routing-key"]);
        Assert.Equal(5000, retryArgs["x-message-ttl"]);
    }
}
