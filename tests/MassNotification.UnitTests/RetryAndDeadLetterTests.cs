using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Notification.Worker.Data;
using Notification.Worker.Messaging;
using Notification.Worker.Processing;
using Notification.Worker.Sending;
using Shared.Contracts.Constants;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.UnitTests;

public class RetryAndDeadLetterTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class StubSender(NotificationChannel channel, NotificationSendResult result) : INotificationSender
    {
        public NotificationChannel Channel => channel;

        public Task<NotificationSendResult> SendAsync(NotificationJobMessage job, CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    private sealed class RecordingRetryChannel(bool throwOnPublishRetry = false) : IAmqpConsumerChannel
    {
        public ConcurrentQueue<NotificationJobMessage> RetryJobs { get; } = new();
        public ConcurrentQueue<ulong> AckedTags { get; } = new();
        public ConcurrentQueue<(ulong DeliveryTag, bool Requeue)> NackedTags { get; } = new();

        public Task SetPrefetchAsync(ushort prefetchCount, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task PublishRetryAsync(NotificationJobMessage retryJob, CancellationToken cancellationToken = default)
        {
            if (throwOnPublishRetry)
            {
                throw new InvalidOperationException("Simulated AMQP publish retry failure.");
            }

            RetryJobs.Enqueue(retryJob);
            return Task.CompletedTask;
        }

        public Task AckAsync(ulong deliveryTag, CancellationToken cancellationToken = default)
        {
            AckedTags.Enqueue(deliveryTag);
            return Task.CompletedTask;
        }

        public Task NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken = default)
        {
            NackedTags.Enqueue((deliveryTag, requeue));
            return Task.CompletedTask;
        }
    }

    private sealed class StubProcessor(JobConsumeDisposition disposition) : INotificationJobProcessor
    {
        public Task<JobConsumeDisposition> ProcessAsync(
            NotificationJobMessage job,
            string workerId,
            CancellationToken cancellationToken = default)
            => Task.FromResult(disposition);
    }

    private static WorkerDbContext CreateInMemoryDb()
    {
        DbContextOptions<WorkerDbContext> options = new DbContextOptionsBuilder<WorkerDbContext>()
            .UseInMemoryDatabase($"retry-dlq-{Guid.NewGuid():N}")
            .Options;

        return new WorkerDbContext(options);
    }

    private static NotificationJobMessage CreateJob(Guid deliveryId, Guid campaignId, int retryAttempt)
    {
        return new NotificationJobMessage(
            MessageId: Guid.CreateVersion7(),
            DeliveryId: deliveryId,
            CampaignId: campaignId,
            RecipientId: Guid.CreateVersion7(),
            Channel: NotificationChannel.Email,
            RecipientAddress: "sv01@ictu.edu.vn",
            RecipientName: "Sinh viên 1",
            Subject: "Thông báo",
            Body: "Nội dung kiểm thử retry queue",
            RetryAttempt: retryAttempt,
            ManualRetryGeneration: 0,
            CorrelationId: "corr-retry-dlq-01",
            EnqueuedAtUtc: DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task DeliveryJobProcessor_ShouldRetryUntilMaxAutoRetriesThenMoveToDeadLetterAndCompleteCampaign()
    {
        await using WorkerDbContext db = CreateInMemoryDb();
        Guid campaignId = Guid.CreateVersion7();
        Guid deliveryId = Guid.CreateVersion7();

        db.Campaigns.Add(new CampaignRecord
        {
            Id = campaignId,
            Status = CampaignStatus.Running,
            StartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
            UpdatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1)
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

        StubSender failingSender = new(NotificationChannel.Email, NotificationSendResult.Failure("SMTP 421 transient timeout"));
        DeliveryJobProcessor processor = new(
            db,
            new NotificationSenderResolver([failingSender]),
            Options.Create(new WorkerOptions { MaxAutoRetries = 2 }),
            NullLogger<DeliveryJobProcessor>.Instance);

        JobConsumeDisposition attempt0 = await processor.ProcessAsync(CreateJob(deliveryId, campaignId, retryAttempt: 0), "worker-1");
        Assert.Equal(JobConsumeDisposition.Retry, attempt0);

        DeliveryRecord afterAttempt0 = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == deliveryId);
        CampaignRecord campaignMid = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
        Assert.Equal(DeliveryStatus.Pending, afterAttempt0.Status);
        Assert.Equal(1, afterAttempt0.AttemptCount);
        Assert.Equal(CampaignStatus.Running, campaignMid.Status);

        JobConsumeDisposition attempt1 = await processor.ProcessAsync(CreateJob(deliveryId, campaignId, retryAttempt: 1), "worker-2");
        Assert.Equal(JobConsumeDisposition.Retry, attempt1);

        JobConsumeDisposition attempt2 = await processor.ProcessAsync(CreateJob(deliveryId, campaignId, retryAttempt: 2), "worker-1");
        Assert.Equal(JobConsumeDisposition.DeadLetter, attempt2);

        DeliveryRecord finalDelivery = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == deliveryId);
        CampaignRecord finalCampaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
        Assert.Equal(DeliveryStatus.Failed, finalDelivery.Status);
        Assert.Equal(3, finalDelivery.AttemptCount);
        Assert.Equal("SMTP 421 transient timeout", finalDelivery.LastError);
        Assert.Equal(CampaignStatus.Completed, finalCampaign.Status);
    }

    [Fact]
    public async Task AmqpDeliveryCoordinator_WhenRetryDisposition_PublishesToRetryQueueAndAcksOriginal()
    {
        ServiceCollection services = new();
        services.AddScoped<INotificationJobProcessor>(_ => new StubProcessor(JobConsumeDisposition.Retry));
        await using ServiceProvider provider = services.BuildServiceProvider();

        AmqpDeliveryCoordinator coordinator = new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new WorkerOptions { WorkerId = "worker-retry" }),
            NullLogger<AmqpDeliveryCoordinator>.Instance);

        RecordingRetryChannel channel = new();
        NotificationJobMessage original = CreateJob(Guid.CreateVersion7(), Guid.CreateVersion7(), retryAttempt: 1);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(original, JsonOptions);

        await coordinator.HandleDeliveryAsync(channel, deliveryTag: 99, payload, headerCorrelationId: null);

        NotificationJobMessage retried = Assert.Single(channel.RetryJobs);
        Assert.Equal(original.DeliveryId, retried.DeliveryId);
        Assert.Equal(2, retried.RetryAttempt);
        Assert.NotEqual(original.MessageId, retried.MessageId);
        Assert.Equal("corr-retry-dlq-01", retried.CorrelationId);

        ulong ackedTag = Assert.Single(channel.AckedTags);
        Assert.Equal((ulong)99, ackedTag);
        Assert.Empty(channel.NackedTags);
    }

    [Fact]
    public async Task AmqpDeliveryCoordinator_WhenPublishRetryFails_NacksWithRequeueTrueToPreventMessageLoss()
    {
        ServiceCollection services = new();
        services.AddScoped<INotificationJobProcessor>(_ => new StubProcessor(JobConsumeDisposition.Retry));
        await using ServiceProvider provider = services.BuildServiceProvider();

        AmqpDeliveryCoordinator coordinator = new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new WorkerOptions { WorkerId = "worker-retry" }),
            NullLogger<AmqpDeliveryCoordinator>.Instance);

        RecordingRetryChannel channel = new(throwOnPublishRetry: true);
        NotificationJobMessage original = CreateJob(Guid.CreateVersion7(), Guid.CreateVersion7(), retryAttempt: 0);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(original, JsonOptions);

        await coordinator.HandleDeliveryAsync(channel, deliveryTag: 77, payload, headerCorrelationId: null);

        Assert.Empty(channel.RetryJobs);
        Assert.Empty(channel.AckedTags);
        (ulong tag, bool requeue) = Assert.Single(channel.NackedTags);
        Assert.Equal((ulong)77, tag);
        Assert.True(requeue);
    }
}
