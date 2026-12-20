using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using MassNotification.UnitTests.TestInfrastructure;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Common;
using Shared.Contracts.Enums;

namespace MassNotification.UnitTests;

public class GetCampaignDeliveriesEndpointTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GetCampaignDeliveries_ReturnsPagedItemsWithRecipientInfoAndWorkerResults()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        Guid campaignId = await SeedCampaignWithDeliveriesAsync(factory);

        using HttpClient client = factory.CreateClient();

        HttpResponseMessage page1Response = await client.GetAsync($"/campaigns/{campaignId}/deliveries?page=1&pageSize=2");
        Assert.Equal(HttpStatusCode.OK, page1Response.StatusCode);

        PagedResponse<CampaignDeliveryItemResponse>? page1 =
            await page1Response.Content.ReadFromJsonAsync<PagedResponse<CampaignDeliveryItemResponse>>(JsonOptions);

        Assert.NotNull(page1);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(1, page1.Page);
        Assert.Equal(2, page1.PageSize);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);

        // Mới nhất trước: Failed (t+3m), rồi Sent (t+2m)
        CampaignDeliveryItemResponse newest = page1.Items[0];
        Assert.Equal(DeliveryStatus.Failed, newest.Status);
        Assert.Equal("sv03@ictu.edu.vn", newest.RecipientAddress);
        Assert.Equal("Lê Văn C", newest.RecipientName);
        Assert.Equal(1, newest.AttemptCount);
        Assert.Equal("SMTP simulated failure (421 Service temporarily unavailable)", newest.LastError);
        Assert.Equal("worker-node-2", newest.ProcessedByWorker);
        Assert.Null(newest.SentAtUtc);

        CampaignDeliveryItemResponse second = page1.Items[1];
        Assert.Equal(DeliveryStatus.Sent, second.Status);
        Assert.Equal("sv02@ictu.edu.vn", second.RecipientAddress);
        Assert.Equal("worker-node-1", second.ProcessedByWorker);
        Assert.NotNull(second.SentAtUtc);

        PagedResponse<CampaignDeliveryItemResponse>? page2 =
            await client.GetFromJsonAsync<PagedResponse<CampaignDeliveryItemResponse>>(
                $"/campaigns/{campaignId}/deliveries?page=2&pageSize=2",
                JsonOptions);

        Assert.NotNull(page2);
        CampaignDeliveryItemResponse oldest = Assert.Single(page2.Items);
        Assert.Equal(DeliveryStatus.Pending, oldest.Status);
        Assert.Equal("sv01@ictu.edu.vn", oldest.RecipientAddress);
        Assert.Null(oldest.ProcessedByWorker);
    }

    [Fact]
    public async Task GetCampaignDeliveries_FilterByStatusCaseInsensitive_ReturnsOnlyMatchingRows()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        Guid campaignId = await SeedCampaignWithDeliveriesAsync(factory);

        using HttpClient client = factory.CreateClient();

        PagedResponse<CampaignDeliveryItemResponse>? failedOnly =
            await client.GetFromJsonAsync<PagedResponse<CampaignDeliveryItemResponse>>(
                $"/campaigns/{campaignId}/deliveries?status=Failed",
                JsonOptions);

        Assert.NotNull(failedOnly);
        Assert.Equal(1, failedOnly.TotalCount);
        CampaignDeliveryItemResponse failedItem = Assert.Single(failedOnly.Items);
        Assert.Equal(DeliveryStatus.Failed, failedItem.Status);
        Assert.Equal("sv03@ictu.edu.vn", failedItem.RecipientAddress);

        PagedResponse<CampaignDeliveryItemResponse>? sentOnly =
            await client.GetFromJsonAsync<PagedResponse<CampaignDeliveryItemResponse>>(
                $"/campaigns/{campaignId}/deliveries?status=sent",
                JsonOptions);

        Assert.NotNull(sentOnly);
        Assert.Equal(1, sentOnly.TotalCount);
        CampaignDeliveryItemResponse sentItem = Assert.Single(sentOnly.Items);
        Assert.Equal(DeliveryStatus.Sent, sentItem.Status);
        Assert.Equal("sv02@ictu.edu.vn", sentItem.RecipientAddress);
    }

    [Fact]
    public async Task GetCampaignDeliveries_NonExistentCampaign_Returns404NotFound()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync($"/campaigns/{Guid.CreateVersion7()}/deliveries");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("?status=Unknown")]
    [InlineData("?status=1")]
    [InlineData("?page=0")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=101")]
    public async Task GetCampaignDeliveries_InvalidQueryParameters_Returns400ValidationProblem(string query)
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        Guid campaignId = await SeedCampaignWithDeliveriesAsync(factory);
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync($"/campaigns/{campaignId}/deliveries{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task<Guid> SeedCampaignWithDeliveriesAsync(CampaignApiTestFactory factory)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        Guid campaignId = Guid.CreateVersion7();
        DateTimeOffset baseTime = new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);

        Campaign campaign = new()
        {
            Id = campaignId,
            Name = "Kiểm thử tra cứu deliveries",
            Channel = NotificationChannel.Email,
            Subject = "Thông báo",
            Body = "Nội dung",
            Status = CampaignStatus.Running,
            TotalRecipients = 3,
            CreatedAtUtc = baseTime,
            StartedAtUtc = baseTime,
            UpdatedAtUtc = baseTime.AddMinutes(3)
        };

        (string Address, string Name, DeliveryStatus Status, DateTimeOffset UpdatedAt, string? Worker, string? Error)[] entries =
        [
            ("sv01@ictu.edu.vn", "Nguyễn Văn A", DeliveryStatus.Pending, baseTime.AddMinutes(1), null, null),
            ("sv02@ictu.edu.vn", "Trần Thị B", DeliveryStatus.Sent, baseTime.AddMinutes(2), "worker-node-1", null),
            ("sv03@ictu.edu.vn", "Lê Văn C", DeliveryStatus.Failed, baseTime.AddMinutes(3), "worker-node-2", "SMTP simulated failure (421 Service temporarily unavailable)")
        ];

        foreach ((string address, string name, DeliveryStatus status, DateTimeOffset updatedAt, string? worker, string? error) in entries)
        {
            Guid recipientId = Guid.CreateVersion7();

            campaign.Recipients.Add(new Recipient
            {
                Id = recipientId,
                CampaignId = campaignId,
                Address = address,
                NormalizedAddress = address,
                DisplayName = name,
                CreatedAtUtc = baseTime
            });

            campaign.Deliveries.Add(new Delivery
            {
                Id = Guid.CreateVersion7(),
                CampaignId = campaignId,
                RecipientId = recipientId,
                Status = status,
                AttemptCount = status == DeliveryStatus.Pending ? 0 : 1,
                ManualRetryCount = 0,
                LastError = error,
                LastAttemptAtUtc = status == DeliveryStatus.Pending ? null : updatedAt,
                SentAtUtc = status == DeliveryStatus.Sent ? updatedAt : null,
                ProcessedByWorker = worker,
                CreatedAtUtc = baseTime,
                UpdatedAtUtc = updatedAt
            });
        }

        db.Campaigns.Add(campaign);
        await db.SaveChangesAsync();

        return campaignId;
    }
}
