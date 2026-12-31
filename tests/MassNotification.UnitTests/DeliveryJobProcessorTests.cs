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

public class DeliveryJobProcessorTests
{
    private sealed class StubSender(NotificationChannel channel, NotificationSendResult result) : INotificationSender
    {
        public NotificationChannel Channel => channel;

        public int CallCount { get; private set; }

        public Task<NotificationSendResult> SendAsync(
            NotificationJobMessage job,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }

    private static WorkerDbContext CreateInMemoryDb()
    {
        DbContextOptions<WorkerDbContext> options = new DbContextOptionsBuilder<WorkerDbContext>()
            .UseInMemoryDatabase($"worker-db-{Guid.NewGuid():N}")
            .Options;

        return new WorkerDbContext(options);
    }

    private static NotificationJobMessage CreateJob(Guid deliveryId, Guid campaignId, NotificationChannel channel = NotificationChannel.Email)
    {
        return new NotificationJobMessage(
            MessageId: Guid.CreateVersion7(),
            DeliveryId: deliveryId,
            CampaignId: campaignId,
            RecipientId: Guid.CreateVersion7(),
            Channel: channel,
            RecipientAddress: "sv01@ictu.edu.vn",
            RecipientName: "Nguyễn Văn A",
            Subject: "Thông báo",
            Body: "Nội dung",
            RetryAttempt: 0,
            ManualRetryGeneration: 0,
            CorrelationId: "corr-persist-01",
            EnqueuedAtUtc: DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task ProcessAsync_WhenSendSucceeds_PersistsSentStatusTimestampAndWorkerId()
    {
        await using WorkerDbContext db = CreateInMemoryDb();
        Guid deliveryId = Guid.CreateVersion7();
        Guid campaignId = Guid.CreateVersion7();

        db.Deliveries.Add(new DeliveryRecord
        {
            Id = deliveryId,
            CampaignId = campaignId,
            RecipientId = Guid.CreateVersion7(),
            Status = DeliveryStatus.Pending,
            AttemptCount = 0,
            ManualRetryCount = 0,
            LastError = "Previous transient error",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();

        StubSender emailSender = new(NotificationChannel.Email, NotificationSendResult.Success());
        DeliveryJobProcessor processor = new(
            db,
            new NotificationSenderResolver([emailSender]),
            Options.Create(new WorkerOptions()),
            NullLogger<DeliveryJobProcessor>.Instance);

        JobConsumeDisposition disposition = await processor.ProcessAsync(
            CreateJob(deliveryId, campaignId),
            "worker-node-1");

        Assert.Equal(JobConsumeDisposition.Ack, disposition);
        Assert.Equal(1, emailSender.CallCount);

        DeliveryRecord saved = await db.Deliveries.SingleAsync(d => d.Id == deliveryId);
        Assert.Equal(DeliveryStatus.Sent, saved.Status);
        Assert.Equal(1, saved.AttemptCount);
        Assert.NotNull(saved.SentAtUtc);
        Assert.NotNull(saved.LastAttemptAtUtc);
        Assert.Null(saved.LastError);
        Assert.Equal("worker-node-1", saved.ProcessedByWorker);
    }

    [Fact]
    public async Task ProcessAsync_WhenSendFails_PersistsFailedStatusErrorReasonAndReturnsDeadLetter()
    {
        await using WorkerDbContext db = CreateInMemoryDb();
        Guid deliveryId = Guid.CreateVersion7();
        Guid campaignId = Guid.CreateVersion7();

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

        StubSender smsSender = new(NotificationChannel.Sms, NotificationSendResult.Failure("SMS gateway simulated failure (504 Gateway timeout)"));
        DeliveryJobProcessor processor = new(
            db,
            new NotificationSenderResolver([smsSender]),
            Options.Create(new WorkerOptions { MaxAutoRetries = 0 }),
            NullLogger<DeliveryJobProcessor>.Instance);

        JobConsumeDisposition disposition = await processor.ProcessAsync(
            CreateJob(deliveryId, campaignId, NotificationChannel.Sms),
            "worker-node-2");

        Assert.Equal(JobConsumeDisposition.DeadLetter, disposition);

        DeliveryRecord saved = await db.Deliveries.SingleAsync(d => d.Id == deliveryId);
        Assert.Equal(DeliveryStatus.Failed, saved.Status);
        Assert.Equal(1, saved.AttemptCount);
        Assert.Null(saved.SentAtUtc);
        Assert.NotNull(saved.LastAttemptAtUtc);
        Assert.Equal("SMS gateway simulated failure (504 Gateway timeout)", saved.LastError);
        Assert.Equal("worker-node-2", saved.ProcessedByWorker);
    }

    [Fact]
    public async Task ProcessAsync_WhenDeliveryAlreadySent_SkipsSenderAndReturnsAck()
    {
        await using WorkerDbContext db = CreateInMemoryDb();
        Guid deliveryId = Guid.CreateVersion7();
        Guid campaignId = Guid.CreateVersion7();
        DateTimeOffset originalSentAt = new(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

        db.Deliveries.Add(new DeliveryRecord
        {
            Id = deliveryId,
            CampaignId = campaignId,
            RecipientId = Guid.CreateVersion7(),
            Status = DeliveryStatus.Sent,
            AttemptCount = 1,
            ManualRetryCount = 0,
            SentAtUtc = originalSentAt,
            ProcessedByWorker = "worker-node-1",
            CreatedAtUtc = originalSentAt.AddMinutes(-1),
            UpdatedAtUtc = originalSentAt
        });
        await db.SaveChangesAsync();

        StubSender emailSender = new(NotificationChannel.Email, NotificationSendResult.Success());
        DeliveryJobProcessor processor = new(
            db,
            new NotificationSenderResolver([emailSender]),
            Options.Create(new WorkerOptions()),
            NullLogger<DeliveryJobProcessor>.Instance);

        JobConsumeDisposition disposition = await processor.ProcessAsync(
            CreateJob(deliveryId, campaignId),
            "worker-node-9");

        Assert.Equal(JobConsumeDisposition.Ack, disposition);
        Assert.Equal(0, emailSender.CallCount);

        DeliveryRecord saved = await db.Deliveries.SingleAsync(d => d.Id == deliveryId);
        Assert.Equal(1, saved.AttemptCount);
        Assert.Equal("worker-node-1", saved.ProcessedByWorker);
        Assert.Equal(originalSentAt, saved.SentAtUtc);
    }

    [Fact]
    public async Task ProcessAsync_WhenLastPendingDeliveryCompletes_TransitionsCampaignFromRunningToCompleted()
    {
        await using WorkerDbContext db = CreateInMemoryDb();
        Guid campaignId = Guid.CreateVersion7();
        Guid firstDeliveryId = Guid.CreateVersion7();
        Guid secondDeliveryId = Guid.CreateVersion7();

        db.Campaigns.Add(new CampaignRecord
        {
            Id = campaignId,
            Status = CampaignStatus.Running,
            StartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-2),
            UpdatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-2)
        });

        db.Deliveries.AddRange(
            new DeliveryRecord
            {
                Id = firstDeliveryId,
                CampaignId = campaignId,
                RecipientId = Guid.CreateVersion7(),
                Status = DeliveryStatus.Pending,
                AttemptCount = 0,
                ManualRetryCount = 0,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            },
            new DeliveryRecord
            {
                Id = secondDeliveryId,
                CampaignId = campaignId,
                RecipientId = Guid.CreateVersion7(),
                Status = DeliveryStatus.Pending,
                AttemptCount = 0,
                ManualRetryCount = 0,
                CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            });

        await db.SaveChangesAsync();

        StubSender emailSender = new(NotificationChannel.Email, NotificationSendResult.Success());
        DeliveryJobProcessor processor = new(
            db,
            new NotificationSenderResolver([emailSender]),
            Options.Create(new WorkerOptions()),
            NullLogger<DeliveryJobProcessor>.Instance);

        await processor.ProcessAsync(CreateJob(firstDeliveryId, campaignId), "worker-node-1");

        CampaignRecord midCampaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
        Assert.Equal(CampaignStatus.Running, midCampaign.Status);
        Assert.Null(midCampaign.CompletedAtUtc);

        StubSender failingSender = new(NotificationChannel.Email, NotificationSendResult.Failure("Recipient mailbox full"));
        DeliveryJobProcessor failingProcessor = new(
            db,
            new NotificationSenderResolver([failingSender]),
            Options.Create(new WorkerOptions { MaxAutoRetries = 0 }),
            NullLogger<DeliveryJobProcessor>.Instance);

        await failingProcessor.ProcessAsync(CreateJob(secondDeliveryId, campaignId), "worker-node-2");

        CampaignRecord finalCampaign = await db.Campaigns.AsNoTracking().SingleAsync(c => c.Id == campaignId);
        Assert.Equal(CampaignStatus.Completed, finalCampaign.Status);
        Assert.NotNull(finalCampaign.CompletedAtUtc);
    }
}
