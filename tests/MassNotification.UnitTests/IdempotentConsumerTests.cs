using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Notification.Worker.Data;
using Notification.Worker.Processing;
using Notification.Worker.Sending;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.UnitTests;

public class IdempotentConsumerTests
{
    private sealed class CountingSender(NotificationChannel channel, NotificationSendResult result) : INotificationSender
    {
        public NotificationChannel Channel => channel;
        public int CallCount { get; private set; }

        public Task<NotificationSendResult> SendAsync(NotificationJobMessage job, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private static WorkerDbContext CreateInMemoryDb()
    {
        DbContextOptions<WorkerDbContext> options = new DbContextOptionsBuilder<WorkerDbContext>()
            .UseInMemoryDatabase($"idempotent-db-{Guid.NewGuid():N}")
            .Options;

        return new WorkerDbContext(options);
    }

    private static NotificationJobMessage CreateJob(
        Guid messageId,
        Guid deliveryId,
        Guid campaignId,
        int retryAttempt = 0,
        int manualRetryGeneration = 0)
    {
        return new NotificationJobMessage(
            MessageId: messageId,
            DeliveryId: deliveryId,
            CampaignId: campaignId,
            RecipientId: Guid.CreateVersion7(),
            Channel: NotificationChannel.Email,
            RecipientAddress: "sv01@ictu.edu.vn",
            RecipientName: "Nguyễn Văn A",
            Subject: "Thông báo idempotent",
            Body: "Nội dung kiểm thử idempotency",
            RetryAttempt: retryAttempt,
            ManualRetryGeneration: manualRetryGeneration,
            CorrelationId: "corr-idempotent-01",
            EnqueuedAtUtc: DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task ProcessAsync_WhenSameMessageIdRedeliveredAfterRetry_SkipsDuplicateProcessing()
    {
        await using WorkerDbContext db = CreateInMemoryDb();
        Guid campaignId = Guid.CreateVersion7();
        Guid deliveryId = Guid.CreateVersion7();
        Guid messageId = Guid.CreateVersion7();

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

        CountingSender failingSender = new(NotificationChannel.Email, NotificationSendResult.Failure("Temporary timeout"));
        DeliveryJobProcessor processor = new(
            db,
            new NotificationSenderResolver([failingSender]),
            Options.Create(new WorkerOptions { MaxAutoRetries = 2 }),
            NullLogger<DeliveryJobProcessor>.Instance);

        NotificationJobMessage job = CreateJob(messageId, deliveryId, campaignId, retryAttempt: 0);

        JobConsumeDisposition first = await processor.ProcessAsync(job, "worker-1");
        JobConsumeDisposition duplicate = await processor.ProcessAsync(job, "worker-2");

        Assert.Equal(JobConsumeDisposition.Retry, first);
        Assert.Equal(JobConsumeDisposition.Ack, duplicate);
        Assert.Equal(1, failingSender.CallCount);

        DeliveryRecord saved = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == deliveryId);
        Assert.Equal(1, saved.AttemptCount);
        Assert.Equal("worker-1", saved.ProcessedByWorker);
        Assert.Single(db.ConsumedMessages);
    }

    [Fact]
    public async Task ProcessAsync_WhenDeliveryAlreadySentWithDifferentMessageId_SkipsSenderAndReturnsAck()
    {
        await using WorkerDbContext db = CreateInMemoryDb();
        Guid campaignId = Guid.CreateVersion7();
        Guid deliveryId = Guid.CreateVersion7();

        db.Deliveries.Add(new DeliveryRecord
        {
            Id = deliveryId,
            CampaignId = campaignId,
            RecipientId = Guid.CreateVersion7(),
            Status = DeliveryStatus.Sent,
            AttemptCount = 1,
            ManualRetryCount = 0,
            SentAtUtc = DateTimeOffset.UtcNow.AddSeconds(-5),
            ProcessedByWorker = "worker-1",
            CreatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-10),
            UpdatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-5)
        });
        await db.SaveChangesAsync();

        CountingSender sender = new(NotificationChannel.Email, NotificationSendResult.Success());
        DeliveryJobProcessor processor = new(
            db,
            new NotificationSenderResolver([sender]),
            Options.Create(new WorkerOptions()),
            NullLogger<DeliveryJobProcessor>.Instance);

        JobConsumeDisposition result = await processor.ProcessAsync(
            CreateJob(Guid.CreateVersion7(), deliveryId, campaignId),
            "worker-2");

        Assert.Equal(JobConsumeDisposition.Ack, result);
        Assert.Equal(0, sender.CallCount);
    }

    [Fact]
    public async Task ProcessAsync_StaleManualRetryGeneration_SkipsOldMessageWhileAllowingNewGeneration()
    {
        await using WorkerDbContext db = CreateInMemoryDb();
        Guid campaignId = Guid.CreateVersion7();
        Guid deliveryId = Guid.CreateVersion7();

        db.Deliveries.Add(new DeliveryRecord
        {
            Id = deliveryId,
            CampaignId = campaignId,
            RecipientId = Guid.CreateVersion7(),
            Status = DeliveryStatus.Pending,
            AttemptCount = 3,
            ManualRetryCount = 1,
            CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        CountingSender sender = new(NotificationChannel.Email, NotificationSendResult.Success());
        DeliveryJobProcessor processor = new(
            db,
            new NotificationSenderResolver([sender]),
            Options.Create(new WorkerOptions()),
            NullLogger<DeliveryJobProcessor>.Instance);

        JobConsumeDisposition staleResult = await processor.ProcessAsync(
            CreateJob(Guid.CreateVersion7(), deliveryId, campaignId, retryAttempt: 0, manualRetryGeneration: 0),
            "worker-1");
        Assert.Equal(JobConsumeDisposition.Ack, staleResult);
        Assert.Equal(0, sender.CallCount);

        JobConsumeDisposition currentGenResult = await processor.ProcessAsync(
            CreateJob(Guid.CreateVersion7(), deliveryId, campaignId, retryAttempt: 0, manualRetryGeneration: 1),
            "worker-2");
        Assert.Equal(JobConsumeDisposition.Ack, currentGenResult);
        Assert.Equal(1, sender.CallCount);

        DeliveryRecord saved = await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == deliveryId);
        Assert.Equal(DeliveryStatus.Sent, saved.Status);
        Assert.Equal(4, saved.AttemptCount);
    }
}
