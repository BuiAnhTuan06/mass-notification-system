using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MassNotification.UnitTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Notification.Worker.Data;
using Notification.Worker.Messaging;
using Notification.Worker.Processing;
using Notification.Worker.Sending;
using RabbitMQ.Client;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Constants;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.UnitTests;

public class CorrelationIdPropagationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<(string Category, string Message, string? CorrelationId)> Entries { get; } = new();
        private readonly AsyncLocal<ScopeNode?> _currentScope = new();

        private sealed class ScopeNode(object state, ScopeNode? parent)
        {
            public object State => state;
            public ScopeNode? Parent => parent;
        }

        private sealed class ScopeHandle(CapturingLoggerProvider provider, ScopeNode? previous) : IDisposable
        {
            public void Dispose() => provider._currentScope.Value = previous;
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

        public void Dispose()
        {
        }

        private IDisposable PushScope(object state)
        {
            ScopeNode? previous = _currentScope.Value;
            _currentScope.Value = new ScopeNode(state, previous);
            return new ScopeHandle(this, previous);
        }

        private string? ResolveCorrelationId()
        {
            for (ScopeNode? node = _currentScope.Value; node is not null; node = node.Parent)
            {
                if (node.State is IEnumerable<KeyValuePair<string, object>> pairs)
                {
                    foreach (KeyValuePair<string, object> pair in pairs)
                    {
                        if (string.Equals(pair.Key, "CorrelationId", StringComparison.Ordinal))
                        {
                            return pair.Value?.ToString();
                        }
                    }
                }
            }

            return null;
        }

        private sealed class CapturingLogger(CapturingLoggerProvider provider, string category) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull
                => provider.PushScope(state);

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                provider.Entries.Enqueue((category, formatter(state, exception), provider.ResolveCorrelationId()));
            }
        }
    }

    private sealed class CapturingChannel : IAmqpConsumerChannel
    {
        public ConcurrentQueue<NotificationJobMessage> RetryJobs { get; } = new();
        public ConcurrentQueue<ulong> AckedTags { get; } = new();

        public Task SetPrefetchAsync(ushort prefetchCount, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishRetryAsync(NotificationJobMessage retryJob, CancellationToken cancellationToken = default)
        {
            RetryJobs.Enqueue(retryJob);
            return Task.CompletedTask;
        }

        public Task AckAsync(ulong deliveryTag, CancellationToken cancellationToken = default)
        {
            AckedTags.Enqueue(deliveryTag);
            return Task.CompletedTask;
        }

        public Task NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task ApiMiddleware_ShouldGenerateOrEchoCorrelationIdAndPropagateToPublishedMessage()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpRequestMessage getMissing = new(HttpMethod.Get, $"/campaigns/{Guid.CreateVersion7()}");
        HttpResponseMessage notFoundResp = await client.SendAsync(getMissing);
        Assert.Equal(HttpStatusCode.NotFound, notFoundResp.StatusCode);
        Assert.True(notFoundResp.Headers.TryGetValues(MessagingConstants.CorrelationIdHeader, out IEnumerable<string>? generatedValues));
        string generated = Assert.Single(generatedValues);
        Assert.StartsWith("corr-", generated, StringComparison.Ordinal);

        const string customCorrelationId = "corr-trace-e2e-20261231";
        using HttpRequestMessage createReq = new(HttpMethod.Post, "/campaigns")
        {
            Content = JsonContent.Create(new CreateCampaignRequest(
                Name: "Kiểm thử Correlation ID",
                Channel: NotificationChannel.Email,
                Subject: "Subject",
                Body: "Body",
                Recipients: [new CreateRecipientInput("sv01@ictu.edu.vn", "Sinh viên 1")]),
                options: JsonOptions)
        };
        createReq.Headers.Add(MessagingConstants.CorrelationIdHeader, customCorrelationId);

        HttpResponseMessage createResp = await client.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        Assert.Equal(customCorrelationId, createResp.Headers.GetValues(MessagingConstants.CorrelationIdHeader).Single());

        CreateCampaignResponse? created = await createResp.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(created);

        using HttpRequestMessage startReq = new(HttpMethod.Post, $"/campaigns/{created.Id}/start");
        startReq.Headers.Add(MessagingConstants.CorrelationIdHeader, customCorrelationId);

        HttpResponseMessage startResp = await client.SendAsync(startReq);
        Assert.Equal(HttpStatusCode.Accepted, startResp.StatusCode);
        Assert.Equal(customCorrelationId, startResp.Headers.GetValues(MessagingConstants.CorrelationIdHeader).Single());

        await factory.Publisher.WaitForCountAsync(1);
        NotificationJobMessage published = Assert.Single(factory.Publisher.PublishedMessages);
        Assert.Equal(customCorrelationId, published.CorrelationId);
    }

    [Fact]
    public void ExtractCorrelationId_ShouldReadFromAmqpHeaderAndFallbackToBasicPropertiesCorrelationId()
    {
        BasicProperties headerProps = new()
        {
            CorrelationId = "corr-basic-fallback",
            Headers = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [MessagingConstants.AmqpCorrelationIdHeader] = Encoding.UTF8.GetBytes("corr-from-header")
            }
        };

        Assert.Equal("corr-from-header", NotificationConsumerWorker.ExtractCorrelationId(headerProps));

        BasicProperties propertyOnly = new()
        {
            CorrelationId = "corr-basic-fallback"
        };

        Assert.Equal("corr-basic-fallback", NotificationConsumerWorker.ExtractCorrelationId(propertyOnly));
    }

    [Fact]
    public async Task WorkerCoordinatorAndProcessor_ShouldPropagateCorrelationIdIntoLoggerScopeAndRetryMessages()
    {
        using CapturingLoggerProvider loggerProvider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.AddProvider(loggerProvider);
            builder.SetMinimumLevel(LogLevel.Information);
        });

        string dbName = $"corr-worker-{Guid.NewGuid():N}";
        Guid campaignId = Guid.CreateVersion7();
        Guid deliveryId = Guid.CreateVersion7();

        ServiceCollection services = new();
        services.AddSingleton(loggerFactory);
        services.AddLogging();
        services.AddDbContext<WorkerDbContext>(opt => opt.UseInMemoryDatabase(dbName));
        services.Configure<WorkerOptions>(opt =>
        {
            opt.WorkerId = "worker-corr-01";
            opt.SimulatedFailureRate = 0.0;
            opt.MinSimulatedDelayMs = 0;
            opt.MaxSimulatedDelayMs = 0;
        });
        services.AddSingleton<ISimulationRandom, SystemSimulationRandom>();
        services.AddSingleton<INotificationSender, SimulatedEmailSender>();
        services.AddSingleton<INotificationSender, SimulatedSmsSender>();
        services.AddSingleton<INotificationSenderResolver, NotificationSenderResolver>();
        services.AddScoped<INotificationJobProcessor, DeliveryJobProcessor>();
        services.AddSingleton<AmqpDeliveryCoordinator>();

        await using ServiceProvider provider = services.BuildServiceProvider();

        await using (AsyncServiceScope seedScope = provider.CreateAsyncScope())
        {
            WorkerDbContext db = seedScope.ServiceProvider.GetRequiredService<WorkerDbContext>();
            db.Campaigns.Add(new CampaignRecord
            {
                Id = campaignId,
                Status = CampaignStatus.Running,
                StartedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            db.Deliveries.Add(new DeliveryRecord
            {
                Id = deliveryId,
                CampaignId = campaignId,
                RecipientId = Guid.CreateVersion7(),
                Status = DeliveryStatus.Pending,
                AttemptCount = 0,
                ManualRetryCount = 0,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        AmqpDeliveryCoordinator coordinator = provider.GetRequiredService<AmqpDeliveryCoordinator>();
        CapturingChannel channel = new();

        NotificationJobMessage messageWithEmptyCorrelation = new(
            MessageId: Guid.CreateVersion7(),
            DeliveryId: deliveryId,
            CampaignId: campaignId,
            RecipientId: Guid.CreateVersion7(),
            Channel: NotificationChannel.Email,
            RecipientAddress: "sv01@ictu.edu.vn",
            RecipientName: "Nguyễn Văn A",
            Subject: "Tiêu đề",
            Body: "Nội dung",
            RetryAttempt: 0,
            ManualRetryGeneration: 0,
            CorrelationId: "",
            EnqueuedAtUtc: DateTimeOffset.UtcNow);

        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(messageWithEmptyCorrelation, JsonOptions);
        const string expectedCorrelation = "corr-from-amqp-header-999";

        await coordinator.HandleDeliveryAsync(channel, deliveryTag: 10, payload, expectedCorrelation);

        Assert.Contains(loggerProvider.Entries, e =>
            e.Category.Contains("DeliveryJobProcessor", StringComparison.Ordinal)
            && e.CorrelationId == expectedCorrelation);

        Assert.Contains(loggerProvider.Entries, e =>
            e.Category.Contains("SimulatedEmailSender", StringComparison.Ordinal)
            && e.CorrelationId == expectedCorrelation);
    }
}
