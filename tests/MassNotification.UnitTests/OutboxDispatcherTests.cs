using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using MassNotification.CampaignApi.Messaging;
using MassNotification.UnitTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Enums;

namespace MassNotification.UnitTests;

public class OutboxDispatcherTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task StartCampaign_WhenBrokerIsDown_StillReturns202AndPersistsUnprocessedOutboxMessages()
    {
        await using CampaignApiTestFactory factory = new(batchSize: 2, enableOutboxWorker: false);
        factory.Publisher.NextException = new IOException("Broker unreachable");

        using HttpClient client = factory.CreateClient();
        Guid campaignId = await CreateEmailCampaignAsync(client, "Chiến dịch khi RabbitMQ ngắt", 3);

        HttpResponseMessage startResponse = await client.PostAsync($"/campaigns/{campaignId}/start", content: null);
        Assert.Equal(HttpStatusCode.Accepted, startResponse.StatusCode);

        StartCampaignResponse? startPayload = await startResponse.Content.ReadFromJsonAsync<StartCampaignResponse>(JsonOptions);
        Assert.NotNull(startPayload);
        Assert.Equal(3, startPayload.QueuedCount);
        Assert.Empty(factory.Publisher.PublishedMessages);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        List<Delivery> deliveries = await db.Deliveries.Where(d => d.CampaignId == campaignId).ToListAsync();
        Assert.Equal(3, deliveries.Count);
        Assert.All(deliveries, d => Assert.Equal(DeliveryStatus.Pending, d.Status));

        HashSet<Guid> deliveryIds = deliveries.Select(d => d.Id).ToHashSet();
        List<OutboxMessage> outboxMessages = await db.OutboxMessages
            .Where(o => deliveryIds.Contains(o.AggregateId))
            .ToListAsync();

        Assert.Equal(3, outboxMessages.Count);
        Assert.All(outboxMessages, o =>
        {
            Assert.Null(o.ProcessedAtUtc);
            Assert.Equal(0, o.PublishAttempts);
        });
    }

    [Fact]
    public async Task OutboxBatchProcessor_WhenBrokerFailsThenRecovers_RecordsFailureAndPublishesOnRetryWithoutDuplicates()
    {
        await using CampaignApiTestFactory factory = new(batchSize: 2, enableOutboxWorker: false);
        factory.Publisher.NextException = new IOException("Broker unreachable");

        using HttpClient client = factory.CreateClient();
        Guid campaignId = await CreateEmailCampaignAsync(client, "Chiến dịch kiểm thử phục hồi Outbox", 3);

        HttpResponseMessage startResponse = await client.PostAsync($"/campaigns/{campaignId}/start", content: null);
        Assert.Equal(HttpStatusCode.Accepted, startResponse.StatusCode);

        // Lần 1: Broker vẫn đang lỗi -> ghi nhận PublishAttempts = 1, LastError, chưa đánh dấu đã phát.
        await using (AsyncServiceScope scope1 = factory.Services.CreateAsyncScope())
        {
            OutboxBatchProcessor processor1 = scope1.ServiceProvider.GetRequiredService<OutboxBatchProcessor>();
            int firstPublished = await processor1.ProcessNextBatchAsync();
            Assert.Equal(0, firstPublished);
            Assert.Empty(factory.Publisher.PublishedMessages);

            NotificationDbContext db1 = scope1.ServiceProvider.GetRequiredService<NotificationDbContext>();
            List<OutboxMessage> messagesAfterFailure = await db1.OutboxMessages
                .OrderBy(o => o.CreatedAtUtc)
                .ThenBy(o => o.Id)
                .ToListAsync();

            Assert.Equal(3, messagesAfterFailure.Count);
            Assert.All(messagesAfterFailure, m => Assert.Null(m.ProcessedAtUtc));
            Assert.Equal(1, messagesAfterFailure[0].PublishAttempts);
            Assert.Contains("Broker unreachable", messagesAfterFailure[0].LastError);
        }

        // Lần 2: Broker phục hồi -> phát đủ 3 bản tin, xóa LastError và đánh dấu ProcessedAtUtc.
        factory.Publisher.NextException = null;

        await using (AsyncServiceScope scope2 = factory.Services.CreateAsyncScope())
        {
            OutboxBatchProcessor processor2 = scope2.ServiceProvider.GetRequiredService<OutboxBatchProcessor>();
            int secondPublished = await processor2.ProcessNextBatchAsync();
            Assert.Equal(3, secondPublished);
            Assert.Equal(3, factory.Publisher.PublishedMessages.Count);

            NotificationDbContext db2 = scope2.ServiceProvider.GetRequiredService<NotificationDbContext>();
            List<OutboxMessage> messagesAfterRecovery = await db2.OutboxMessages.ToListAsync();

            Assert.All(messagesAfterRecovery, m =>
            {
                Assert.NotNull(m.ProcessedAtUtc);
                Assert.Null(m.LastError);
            });
        }

        // Lần 3: Không phát trùng lặp khi mọi bản ghi đã ProcessedAtUtc != null.
        await using (AsyncServiceScope scope3 = factory.Services.CreateAsyncScope())
        {
            OutboxBatchProcessor processor3 = scope3.ServiceProvider.GetRequiredService<OutboxBatchProcessor>();
            int thirdPublished = await processor3.ProcessNextBatchAsync();
            Assert.Equal(0, thirdPublished);
            Assert.Equal(3, factory.Publisher.PublishedMessages.Count);
        }
    }

    private static async Task<Guid> CreateEmailCampaignAsync(HttpClient client, string name, int recipientCount)
    {
        List<CreateRecipientInput> recipients = Enumerable.Range(1, recipientCount)
            .Select(i => new CreateRecipientInput($"outbox{i}@ictu.edu.vn", $"Người nhận {i}"))
            .ToList();

        CreateCampaignRequest createRequest = new(
            Name: name,
            Channel: NotificationChannel.Email,
            Subject: "Thông báo kiểm thử Outbox",
            Body: "Nội dung thông báo qua hàng đợi Transactional Outbox.",
            Recipients: recipients
        );

        HttpResponseMessage createResponse = await client.PostAsJsonAsync("/campaigns", createRequest, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        CreateCampaignResponse? created = await createResponse.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(created);
        return created.Id;
    }
}
