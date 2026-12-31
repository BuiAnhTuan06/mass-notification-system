using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Notification.Worker.Configuration;
using Notification.Worker.Messaging;
using Notification.Worker.Processing;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.UnitTests;

public class AmqpDeliveryCoordinatorTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class RecordingConsumerChannel : IAmqpConsumerChannel
    {
        public List<ushort> ConfiguredPrefetchCounts { get; } = [];
        public ConcurrentQueue<NotificationJobMessage> RetryPublishedJobs { get; } = new();
        public ConcurrentQueue<ulong> AckedTags { get; } = new();
        public ConcurrentQueue<(ulong DeliveryTag, bool Requeue)> NackedTags { get; } = new();

        public Task SetPrefetchAsync(ushort prefetchCount, CancellationToken cancellationToken = default)
        {
            ConfiguredPrefetchCounts.Add(prefetchCount);
            return Task.CompletedTask;
        }

        public Task PublishRetryAsync(NotificationJobMessage retryJob, CancellationToken cancellationToken = default)
        {
            RetryPublishedJobs.Enqueue(retryJob);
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

    private sealed class StubJobProcessor(
        Func<NotificationJobMessage, string, CancellationToken, Task<JobConsumeDisposition>> handler) : INotificationJobProcessor
    {
        public ConcurrentQueue<(NotificationJobMessage Job, string WorkerId)> ReceivedJobs { get; } = new();

        public Task<JobConsumeDisposition> ProcessAsync(
            NotificationJobMessage job,
            string workerId,
            CancellationToken cancellationToken = default)
        {
            ReceivedJobs.Enqueue((job, workerId));
            return handler(job, workerId, cancellationToken);
        }
    }

    private static AmqpDeliveryCoordinator CreateCoordinator(
        StubJobProcessor processor,
        int prefetchCount = 10,
        string workerId = "worker-test-01")
    {
        ServiceCollection services = new();
        services.AddScoped<INotificationJobProcessor>(_ => processor);
        ServiceProvider provider = services.BuildServiceProvider();

        IOptions<WorkerOptions> options = Options.Create(new WorkerOptions
        {
            WorkerId = workerId,
            PrefetchCount = prefetchCount
        });

        return new AmqpDeliveryCoordinator(
            provider.GetRequiredService<IServiceScopeFactory>(),
            options,
            NullLogger<AmqpDeliveryCoordinator>.Instance);
    }

    private static NotificationJobMessage CreateSampleJob(Guid? deliveryId = null)
    {
        return new NotificationJobMessage(
            MessageId: Guid.CreateVersion7(),
            DeliveryId: deliveryId ?? Guid.CreateVersion7(),
            CampaignId: Guid.CreateVersion7(),
            RecipientId: Guid.CreateVersion7(),
            Channel: NotificationChannel.Email,
            RecipientAddress: "sv01@ictu.edu.vn",
            RecipientName: "Nguyễn Văn A",
            Subject: "Thông báo",
            Body: "Nội dung",
            RetryAttempt: 0,
            ManualRetryGeneration: 0,
            CorrelationId: "corr-worker-01",
            EnqueuedAtUtc: DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task ConfigureChannelAsync_ShouldSetBasicQosFromConfiguredPrefetchCount()
    {
        StubJobProcessor processor = new((_, _, _) => Task.FromResult(JobConsumeDisposition.Ack));
        AmqpDeliveryCoordinator coordinator = CreateCoordinator(processor, prefetchCount: 15);
        RecordingConsumerChannel channel = new();

        ushort effectivePrefetch = await coordinator.ConfigureChannelAsync(channel);

        Assert.Equal((ushort)15, effectivePrefetch);
        ushort singlePrefetch = Assert.Single(channel.ConfiguredPrefetchCounts);
        Assert.Equal((ushort)15, singlePrefetch);
    }

    [Fact]
    public async Task HandleDeliveryAsync_ValidJob_CreatesIsolatedScopeAndAcksDelivery()
    {
        StubJobProcessor processor = new((_, _, _) => Task.FromResult(JobConsumeDisposition.Ack));
        AmqpDeliveryCoordinator coordinator = CreateCoordinator(processor, workerId: "worker-alpha");
        RecordingConsumerChannel channel = new();

        NotificationJobMessage job = CreateSampleJob();
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(job, JsonOptions);

        await coordinator.HandleDeliveryAsync(channel, deliveryTag: 42, payload, headerCorrelationId: null);

        (NotificationJobMessage receivedJob, string receivedWorkerId) = Assert.Single(processor.ReceivedJobs);
        Assert.Equal(job.DeliveryId, receivedJob.DeliveryId);
        Assert.Equal("worker-alpha", receivedWorkerId);

        ulong ackedTag = Assert.Single(channel.AckedTags);
        Assert.Equal((ulong)42, ackedTag);
        Assert.Empty(channel.NackedTags);
    }

    [Fact]
    public async Task HandleDeliveryAsync_PoisonJsonOrInvalidContract_DeadLettersWithRequeueFalseWithoutCallingProcessor()
    {
        StubJobProcessor processor = new((_, _, _) => Task.FromResult(JobConsumeDisposition.Ack));
        AmqpDeliveryCoordinator coordinator = CreateCoordinator(processor);
        RecordingConsumerChannel channel = new();

        byte[] malformedJson = Encoding.UTF8.GetBytes("{ invalid json");
        await coordinator.HandleDeliveryAsync(channel, deliveryTag: 1, malformedJson, headerCorrelationId: null);

        NotificationJobMessage invalidContract = CreateSampleJob(deliveryId: Guid.Empty);
        byte[] invalidBytes = JsonSerializer.SerializeToUtf8Bytes(invalidContract, JsonOptions);
        await coordinator.HandleDeliveryAsync(channel, deliveryTag: 2, invalidBytes, headerCorrelationId: null);

        Assert.Empty(processor.ReceivedJobs);
        Assert.Empty(channel.AckedTags);

        (ulong DeliveryTag, bool Requeue)[] nacks = channel.NackedTags.ToArray();
        Assert.Equal(2, nacks.Length);
        Assert.Contains(nacks, n => n.DeliveryTag == 1 && !n.Requeue);
        Assert.Contains(nacks, n => n.DeliveryTag == 2 && !n.Requeue);
    }

    [Fact]
    public async Task HandleDeliveryAsync_MultipleConcurrentJobsWithMixedOutcomes_HandlesEachJobIndependently()
    {
        Guid job1Id = Guid.CreateVersion7();
        Guid job2Id = Guid.CreateVersion7();
        Guid job3Id = Guid.CreateVersion7();
        Guid job4Id = Guid.CreateVersion7();

        StubJobProcessor processor = new(async (job, _, _) =>
        {
            await Task.Delay(15);

            if (job.DeliveryId == job1Id)
            {
                return JobConsumeDisposition.Ack;
            }

            if (job.DeliveryId == job2Id)
            {
                return JobConsumeDisposition.DeadLetter;
            }

            if (job.DeliveryId == job3Id)
            {
                return JobConsumeDisposition.Requeue;
            }

            throw new InvalidOperationException("Simulated transient worker failure");
        });

        AmqpDeliveryCoordinator coordinator = CreateCoordinator(processor, prefetchCount: 4);
        RecordingConsumerChannel channel = new();

        (ulong Tag, NotificationJobMessage Job)[] jobs =
        [
            (101, CreateSampleJob(job1Id)),
            (102, CreateSampleJob(job2Id)),
            (103, CreateSampleJob(job3Id)),
            (104, CreateSampleJob(job4Id))
        ];

        await Task.WhenAll(jobs.Select(entry =>
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(entry.Job, JsonOptions);
            return coordinator.HandleDeliveryAsync(channel, entry.Tag, bytes, headerCorrelationId: null);
        }));

        Assert.Equal(4, processor.ReceivedJobs.Count);

        ulong ackedTag = Assert.Single(channel.AckedTags);
        Assert.Equal((ulong)101, ackedTag);

        (ulong DeliveryTag, bool Requeue)[] nacks = channel.NackedTags.ToArray();
        Assert.Equal(3, nacks.Length);
        Assert.Contains(nacks, n => n.DeliveryTag == 102 && !n.Requeue);
        Assert.Contains(nacks, n => n.DeliveryTag == 103 && n.Requeue);
        Assert.Contains(nacks, n => n.DeliveryTag == 104 && n.Requeue);
    }
}
