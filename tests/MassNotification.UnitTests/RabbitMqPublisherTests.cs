using MassNotification.CampaignApi.Messaging;
using Microsoft.Extensions.Configuration;
using RabbitMQ.Client;
using Shared.Contracts.Constants;

namespace MassNotification.UnitTests;

public class RabbitMqPublisherTests
{
    [Fact]
    public void RabbitMqOptions_ShouldBindFromEnvironmentConfiguration()
    {
        Dictionary<string, string?> configValues = new(StringComparer.Ordinal)
        {
            ["RabbitMq:HostName"] = "rabbitmq",
            ["RabbitMq:Port"] = "5673",
            ["RabbitMq:VirtualHost"] = "/prod",
            ["RabbitMq:UserName"] = "notification_rmq",
            ["RabbitMq:Password"] = "secret_rmq",
            ["RabbitMq:RetryDelayMs"] = "7500"
        };

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configValues)
            .Build();

        RabbitMqOptions options = new();
        configuration.GetSection(RabbitMqOptions.SectionName).Bind(options);

        Assert.Equal("rabbitmq", options.HostName);
        Assert.Equal(5673, options.Port);
        Assert.Equal("/prod", options.VirtualHost);
        Assert.Equal("notification_rmq", options.UserName);
        Assert.Equal("secret_rmq", options.Password);
        Assert.Equal(7500, options.RetryDelayMs);
    }

    [Fact]
    public void RabbitMqTopology_ShouldBuildExpectedDeadLetterAndTtlArguments()
    {
        Dictionary<string, object?> sendArgs = RabbitMqTopology.BuildSendQueueArguments();
        Assert.Equal(MessagingConstants.ExchangeName, sendArgs["x-dead-letter-exchange"]);
        Assert.Equal(MessagingConstants.DeadLetterRoutingKey, sendArgs["x-dead-letter-routing-key"]);

        Dictionary<string, object?> retryArgs = RabbitMqTopology.BuildRetryQueueArguments(5000);
        Assert.Equal(MessagingConstants.ExchangeName, retryArgs["x-dead-letter-exchange"]);
        Assert.Equal(MessagingConstants.SendRoutingKey, retryArgs["x-dead-letter-routing-key"]);
        Assert.Equal(5000, retryArgs["x-message-ttl"]);

        Dictionary<string, object?> fallbackRetryArgs = RabbitMqTopology.BuildRetryQueueArguments(0);
        Assert.Equal(5000, fallbackRetryArgs["x-message-ttl"]);
    }

    [Fact]
    public void CreateBasicProperties_ShouldSetPersistentModeAndExpectedAmqpHeaders()
    {
        Guid messageId = Guid.CreateVersion7();
        Guid campaignId = Guid.CreateVersion7();
        Guid deliveryId = Guid.CreateVersion7();
        DateTimeOffset enqueuedAt = new(2026, 12, 8, 13, 30, 0, TimeSpan.Zero);

        BasicProperties props = RabbitMqNotificationPublisher.CreateBasicProperties(
            messageId,
            campaignId,
            deliveryId,
            retryAttempt: 2,
            correlationId: "corr-rmq-01",
            enqueuedAtUtc: enqueuedAt);

        Assert.Equal("application/json", props.ContentType);
        Assert.Equal("utf-8", props.ContentEncoding);
        Assert.Equal(DeliveryModes.Persistent, props.DeliveryMode);
        Assert.Equal(messageId.ToString(), props.MessageId);
        Assert.Equal("corr-rmq-01", props.CorrelationId);
        Assert.Equal(enqueuedAt.ToUnixTimeSeconds(), props.Timestamp.UnixTime);

        Assert.NotNull(props.Headers);
        Assert.Equal("corr-rmq-01", props.Headers[MessagingConstants.AmqpCorrelationIdHeader]);
        Assert.Equal(2, props.Headers[MessagingConstants.AmqpRetryAttemptHeader]);
        Assert.Equal(campaignId.ToString(), props.Headers[MessagingConstants.AmqpCampaignIdHeader]);
        Assert.Equal(deliveryId.ToString(), props.Headers[MessagingConstants.AmqpDeliveryIdHeader]);
    }
}
