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

public class GetCampaignsEndpointTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GetCampaigns_ReturnsPagedItemsOrderedByCreatedAtDescWithDeliveryCounts()
    {
        await using CampaignApiTestFactory factory = new();
        DateTimeOffset t1 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        DateTimeOffset t2 = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset t3 = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

        Guid draftId = Guid.CreateVersion7();
        Guid runningId = Guid.CreateVersion7();
        Guid completedId = Guid.CreateVersion7();

        await SeedCampaignsAsync(factory, t1, t2, t3, draftId, runningId, completedId);

        using HttpClient client = factory.CreateClient();

        HttpResponseMessage page1Response = await client.GetAsync("/campaigns?page=1&pageSize=2");
        Assert.Equal(HttpStatusCode.OK, page1Response.StatusCode);

        PagedResponse<CampaignSummaryResponse>? page1 =
            await page1Response.Content.ReadFromJsonAsync<PagedResponse<CampaignSummaryResponse>>(JsonOptions);

        Assert.NotNull(page1);
        Assert.Equal(3, page1.TotalCount);
        Assert.Equal(1, page1.Page);
        Assert.Equal(2, page1.PageSize);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);

        // Mới nhất trước: completedId (t3) rồi runningId (t2)
        Assert.Equal(completedId, page1.Items[0].Id);
        Assert.Equal(0, page1.Items[0].PendingCount);
        Assert.Equal(2, page1.Items[0].SentCount);
        Assert.Equal(0, page1.Items[0].FailedCount);

        Assert.Equal(runningId, page1.Items[1].Id);
        Assert.Equal(1, page1.Items[1].PendingCount);
        Assert.Equal(2, page1.Items[1].SentCount);
        Assert.Equal(1, page1.Items[1].FailedCount);

        HttpResponseMessage page2Response = await client.GetAsync("/campaigns?page=2&pageSize=2");
        Assert.Equal(HttpStatusCode.OK, page2Response.StatusCode);

        PagedResponse<CampaignSummaryResponse>? page2 =
            await page2Response.Content.ReadFromJsonAsync<PagedResponse<CampaignSummaryResponse>>(JsonOptions);

        Assert.NotNull(page2);
        Assert.Equal(3, page2.TotalCount);
        Assert.Equal(2, page2.Page);
        Assert.Single(page2.Items);
        Assert.Equal(draftId, page2.Items[0].Id);
        Assert.Equal(0, page2.Items[0].PendingCount);
        Assert.Equal(0, page2.Items[0].SentCount);
        Assert.Equal(0, page2.Items[0].FailedCount);
    }

    [Fact]
    public async Task GetCampaigns_FilterByStatusCaseInsensitive_ReturnsMatchingCampaignsOnly()
    {
        await using CampaignApiTestFactory factory = new();
        DateTimeOffset t1 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        DateTimeOffset t2 = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        DateTimeOffset t3 = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

        Guid draftId = Guid.CreateVersion7();
        Guid runningId = Guid.CreateVersion7();
        Guid completedId = Guid.CreateVersion7();

        await SeedCampaignsAsync(factory, t1, t2, t3, draftId, runningId, completedId);

        using HttpClient client = factory.CreateClient();

        PagedResponse<CampaignSummaryResponse>? runningPage =
            await client.GetFromJsonAsync<PagedResponse<CampaignSummaryResponse>>("/campaigns?status=running", JsonOptions);

        Assert.NotNull(runningPage);
        Assert.Equal(1, runningPage.TotalCount);
        CampaignSummaryResponse runningItem = Assert.Single(runningPage.Items);
        Assert.Equal(runningId, runningItem.Id);
        Assert.Equal(CampaignStatus.Running, runningItem.Status);

        PagedResponse<CampaignSummaryResponse>? draftPage =
            await client.GetFromJsonAsync<PagedResponse<CampaignSummaryResponse>>("/campaigns?status=Draft", JsonOptions);

        Assert.NotNull(draftPage);
        Assert.Equal(1, draftPage.TotalCount);
        CampaignSummaryResponse draftItem = Assert.Single(draftPage.Items);
        Assert.Equal(draftId, draftItem.Id);
        Assert.Equal(CampaignStatus.Draft, draftItem.Status);
    }

    [Fact]
    public async Task GetCampaigns_WhenDatabaseEmpty_ReturnsEmptyPagedResponse()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/campaigns");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        PagedResponse<CampaignSummaryResponse>? payload =
            await response.Content.ReadFromJsonAsync<PagedResponse<CampaignSummaryResponse>>(JsonOptions);

        Assert.NotNull(payload);
        Assert.Empty(payload.Items);
        Assert.Equal(0, payload.TotalCount);
        Assert.Equal(0, payload.TotalPages);
        Assert.Equal(1, payload.Page);
        Assert.Equal(20, payload.PageSize);
    }

    [Theory]
    [InlineData("/campaigns?status=Invalid")]
    [InlineData("/campaigns?status=99")]
    [InlineData("/campaigns?page=0")]
    [InlineData("/campaigns?pageSize=0")]
    [InlineData("/campaigns?pageSize=101")]
    public async Task GetCampaigns_InvalidQueryParameters_Returns400ValidationProblem(string url)
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static async Task SeedCampaignsAsync(
        CampaignApiTestFactory factory,
        DateTimeOffset t1,
        DateTimeOffset t2,
        DateTimeOffset t3,
        Guid draftId,
        Guid runningId,
        Guid completedId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        Campaign draftCampaign = CreateCampaign(draftId, "Chiến dịch nháp", CampaignStatus.Draft, 2, t1);
        Campaign runningCampaign = CreateCampaign(runningId, "Chiến dịch đang chạy", CampaignStatus.Running, 4, t2, startedAt: t2);
        Campaign completedCampaign = CreateCampaign(completedId, "Chiến dịch hoàn tất", CampaignStatus.Completed, 2, t3, startedAt: t3, completedAt: t3.AddMinutes(5));

        AddDeliveries(runningCampaign, t2, DeliveryStatus.Pending, DeliveryStatus.Sent, DeliveryStatus.Sent, DeliveryStatus.Failed);
        AddDeliveries(completedCampaign, t3, DeliveryStatus.Sent, DeliveryStatus.Sent);

        db.Campaigns.AddRange(draftCampaign, runningCampaign, completedCampaign);
        await db.SaveChangesAsync();
    }

    private static Campaign CreateCampaign(
        Guid id,
        string name,
        CampaignStatus status,
        int totalRecipients,
        DateTimeOffset createdAt,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? completedAt = null)
    {
        return new Campaign
        {
            Id = id,
            Name = name,
            Channel = NotificationChannel.Email,
            Subject = $"Tiêu đề - {name}",
            Body = "Nội dung chi tiết",
            Status = status,
            TotalRecipients = totalRecipients,
            CreatedAtUtc = createdAt,
            StartedAtUtc = startedAt,
            CompletedAtUtc = completedAt,
            UpdatedAtUtc = completedAt ?? startedAt ?? createdAt
        };
    }

    private static void AddDeliveries(Campaign campaign, DateTimeOffset timestamp, params DeliveryStatus[] statuses)
    {
        for (int i = 0; i < statuses.Length; i++)
        {
            Guid recipientId = Guid.CreateVersion7();
            string email = $"sv{i}_{campaign.Id:N}@ictu.edu.vn";

            campaign.Recipients.Add(new Recipient
            {
                Id = recipientId,
                CampaignId = campaign.Id,
                Address = email,
                NormalizedAddress = email,
                CreatedAtUtc = timestamp
            });

            campaign.Deliveries.Add(new Delivery
            {
                Id = Guid.CreateVersion7(),
                CampaignId = campaign.Id,
                RecipientId = recipientId,
                Status = statuses[i],
                AttemptCount = statuses[i] == DeliveryStatus.Pending ? 0 : 1,
                SentAtUtc = statuses[i] == DeliveryStatus.Sent ? timestamp.AddSeconds(10) : null,
                LastError = statuses[i] == DeliveryStatus.Failed ? "Simulated failure" : null,
                CreatedAtUtc = timestamp,
                UpdatedAtUtc = timestamp
            });
        }
    }
}
