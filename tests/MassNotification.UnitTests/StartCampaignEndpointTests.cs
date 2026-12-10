using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using MassNotification.UnitTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Constants;
using Shared.Contracts.Enums;
using Shared.Contracts.Messages;

namespace MassNotification.UnitTests;

public class StartCampaignEndpointTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task StartCampaign_DraftCampaignWithMultipleBatches_GeneratesPendingDeliveriesAndPublishesMessages()
    {
        await using CampaignApiTestFactory factory = new(batchSize: 2);
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest createRequest = new(
            Name: "Thông báo mở cổng đăng ký tín chỉ",
            Channel: NotificationChannel.Email,
            Subject: "Mở cổng đăng ký học phần HK2",
            Body: "Sinh viên thực hiện đăng ký tín chỉ từ 08:00 ngày 15/12.",
            Recipients:
            [
                new CreateRecipientInput("sv01@ictu.edu.vn", "Sinh viên 1"),
                new CreateRecipientInput("sv02@ictu.edu.vn", "Sinh viên 2"),
                new CreateRecipientInput("sv03@ictu.edu.vn", "Sinh viên 3"),
                new CreateRecipientInput("sv04@ictu.edu.vn", "Sinh viên 4"),
                new CreateRecipientInput("sv05@ictu.edu.vn", "Sinh viên 5")
            ]
        );

        HttpResponseMessage createResponse = await client.PostAsJsonAsync("/campaigns", createRequest, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        CreateCampaignResponse? created = await createResponse.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(created);

        using HttpRequestMessage startRequest = new(HttpMethod.Post, $"/campaigns/{created.Id}/start");
        startRequest.Headers.Add(MessagingConstants.CorrelationIdHeader, "corr-batch-test");

        HttpResponseMessage startResponse = await client.SendAsync(startRequest);
        Assert.Equal(HttpStatusCode.Accepted, startResponse.StatusCode);
        Assert.Equal("corr-batch-test", startResponse.Headers.GetValues(MessagingConstants.CorrelationIdHeader).Single());

        StartCampaignResponse? startPayload = await startResponse.Content.ReadFromJsonAsync<StartCampaignResponse>(JsonOptions);
        Assert.NotNull(startPayload);
        Assert.Equal(created.Id, startPayload.CampaignId);
        Assert.Equal(CampaignStatus.Running, startPayload.Status);
        Assert.Equal(5, startPayload.QueuedCount);

        CampaignDetailResponse? detail = await client.GetFromJsonAsync<CampaignDetailResponse>($"/campaigns/{created.Id}", JsonOptions);
        Assert.NotNull(detail);
        Assert.Equal(CampaignStatus.Running, detail.Status);
        Assert.Equal(5, detail.PendingCount);
        Assert.Equal(0, detail.SentCount);
        Assert.Equal(0, detail.FailedCount);

        await factory.Publisher.WaitForCountAsync(5);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        List<Delivery> deliveries = await db.Deliveries
            .Where(d => d.CampaignId == created.Id)
            .ToListAsync();

        Assert.Equal(5, deliveries.Count);
        Assert.All(deliveries, d => Assert.Equal(DeliveryStatus.Pending, d.Status));

        HashSet<Guid> deliveryIds = deliveries.Select(d => d.Id).ToHashSet();
        List<OutboxMessage> outboxMessages = await db.OutboxMessages
            .Where(o => deliveryIds.Contains(o.AggregateId))
            .ToListAsync();

        Assert.Equal(5, outboxMessages.Count);
        Assert.All(outboxMessages, o => Assert.NotNull(o.ProcessedAtUtc));

        NotificationJobMessage[] published = factory.Publisher.PublishedMessages.ToArray();
        Assert.Equal(5, published.Length);

        Assert.All(published, msg =>
        {
            Assert.Contains(msg.DeliveryId, deliveryIds);
            Assert.Equal(created.Id, msg.CampaignId);
            Assert.Equal("corr-batch-test", msg.CorrelationId);
            Assert.Equal(0, msg.RetryAttempt);
            Assert.Equal(0, msg.ManualRetryGeneration);
        });

        HashSet<string> publishedAddresses = published.Select(m => m.RecipientAddress).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(5, publishedAddresses.Count);
        Assert.Contains("sv01@ictu.edu.vn", publishedAddresses);
        Assert.Contains("sv05@ictu.edu.vn", publishedAddresses);
    }

    [Fact]
    public async Task StartCampaign_NonExistentCampaign_Returns404NotFound()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync($"/campaigns/{Guid.CreateVersion7()}/start", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task StartCampaign_AlreadyRunningCampaign_Returns409ConflictWithoutDuplicatingDeliveries()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest createRequest = new(
            Name: "Thông báo bảo trì",
            Channel: NotificationChannel.Sms,
            Subject: null,
            Body: "Bảo trì hệ thống lúc 22:00.",
            Recipients:
            [
                new CreateRecipientInput("+84912345671"),
                new CreateRecipientInput("+84912345672")
            ]
        );

        HttpResponseMessage createResponse = await client.PostAsJsonAsync("/campaigns", createRequest, JsonOptions);
        CreateCampaignResponse? created = await createResponse.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(created);

        HttpResponseMessage firstStart = await client.PostAsync($"/campaigns/{created.Id}/start", content: null);
        Assert.Equal(HttpStatusCode.Accepted, firstStart.StatusCode);
        await factory.Publisher.WaitForCountAsync(2);
        Assert.Equal(2, factory.Publisher.PublishedMessages.Count);

        HttpResponseMessage secondStart = await client.PostAsync($"/campaigns/{created.Id}/start", content: null);
        Assert.Equal(HttpStatusCode.Conflict, secondStart.StatusCode);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        int deliveryCount = await db.Deliveries.CountAsync(d => d.CampaignId == created.Id);
        Assert.Equal(2, deliveryCount);
        Assert.Equal(2, factory.Publisher.PublishedMessages.Count);
    }
}
