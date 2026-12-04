using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain.Entities;
using MassNotification.UnitTests.TestInfrastructure;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Enums;

namespace MassNotification.UnitTests;

public class GetCampaignByIdEndpointTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task GetCampaignById_DraftCampaignCreatedViaPost_Returns200WithFullBodyAndZeroCounts()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        CreateCampaignRequest createRequest = new(
            Name: "Chiến dịch thông báo học phí",
            Channel: NotificationChannel.Email,
            Subject: "Thông báo nộp học phí HK1",
            Body: "Sinh viên hoàn thành nghĩa vụ học phí trước ngày 15/12.",
            Recipients:
            [
                new CreateRecipientInput("sv01@ictu.edu.vn", "Sinh viên 1"),
                new CreateRecipientInput("sv02@ictu.edu.vn", "Sinh viên 2")
            ]
        );

        HttpResponseMessage createResponse = await client.PostAsJsonAsync("/campaigns", createRequest, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        string? location = createResponse.Headers.Location?.OriginalString;
        Assert.False(string.IsNullOrWhiteSpace(location));

        HttpResponseMessage getResponse = await client.GetAsync(location);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

        CampaignDetailResponse? detail = await getResponse.Content.ReadFromJsonAsync<CampaignDetailResponse>(JsonOptions);
        Assert.NotNull(detail);
        Assert.Equal($"/campaigns/{detail.Id}", location);
        Assert.Equal("Chiến dịch thông báo học phí", detail.Name);
        Assert.Equal(NotificationChannel.Email, detail.Channel);
        Assert.Equal("Thông báo nộp học phí HK1", detail.Subject);
        Assert.Equal("Sinh viên hoàn thành nghĩa vụ học phí trước ngày 15/12.", detail.Body);
        Assert.Equal(CampaignStatus.Draft, detail.Status);
        Assert.Equal(2, detail.TotalRecipients);
        Assert.Equal(0, detail.PendingCount);
        Assert.Equal(0, detail.SentCount);
        Assert.Equal(0, detail.FailedCount);
        Assert.Null(detail.StartedAtUtc);
        Assert.Null(detail.CompletedAtUtc);
    }

    [Fact]
    public async Task GetCampaignById_RunningCampaignWithDeliveries_ReturnsAccurateStatistics()
    {
        await using CampaignApiTestFactory factory = new();
        Guid campaignId = Guid.CreateVersion7();
        DateTimeOffset createdAt = new(2026, 12, 4, 8, 0, 0, TimeSpan.Zero);
        DateTimeOffset startedAt = new(2026, 12, 4, 8, 5, 0, TimeSpan.Zero);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

            Campaign campaign = new()
            {
                Id = campaignId,
                Name = "Cảnh báo bảo trì hệ thống",
                Channel = NotificationChannel.Sms,
                Subject = null,
                Body = "Hệ thống bảo trì từ 23:00 đến 01:00.",
                Status = CampaignStatus.Running,
                TotalRecipients = 5,
                CreatedAtUtc = createdAt,
                StartedAtUtc = startedAt,
                UpdatedAtUtc = startedAt
            };

            DeliveryStatus[] statuses =
            [
                DeliveryStatus.Pending,
                DeliveryStatus.Pending,
                DeliveryStatus.Sent,
                DeliveryStatus.Sent,
                DeliveryStatus.Failed
            ];

            for (int i = 0; i < statuses.Length; i++)
            {
                Guid recipientId = Guid.CreateVersion7();
                string phone = $"+8491234560{i}";

                campaign.Recipients.Add(new Recipient
                {
                    Id = recipientId,
                    CampaignId = campaignId,
                    Address = phone,
                    NormalizedAddress = phone,
                    CreatedAtUtc = createdAt
                });

                campaign.Deliveries.Add(new Delivery
                {
                    Id = Guid.CreateVersion7(),
                    CampaignId = campaignId,
                    RecipientId = recipientId,
                    Status = statuses[i],
                    AttemptCount = statuses[i] == DeliveryStatus.Pending ? 0 : 1,
                    SentAtUtc = statuses[i] == DeliveryStatus.Sent ? startedAt.AddSeconds(15) : null,
                    LastError = statuses[i] == DeliveryStatus.Failed ? "SMS gateway timeout" : null,
                    CreatedAtUtc = startedAt,
                    UpdatedAtUtc = startedAt
                });
            }

            db.Campaigns.Add(campaign);
            await db.SaveChangesAsync();
        }

        using HttpClient client = factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync($"/campaigns/{campaignId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        CampaignDetailResponse? detail = await response.Content.ReadFromJsonAsync<CampaignDetailResponse>(JsonOptions);
        Assert.NotNull(detail);
        Assert.Equal(campaignId, detail.Id);
        Assert.Equal("Cảnh báo bảo trì hệ thống", detail.Name);
        Assert.Equal(NotificationChannel.Sms, detail.Channel);
        Assert.Null(detail.Subject);
        Assert.Equal("Hệ thống bảo trì từ 23:00 đến 01:00.", detail.Body);
        Assert.Equal(CampaignStatus.Running, detail.Status);
        Assert.Equal(5, detail.TotalRecipients);
        Assert.Equal(2, detail.PendingCount);
        Assert.Equal(2, detail.SentCount);
        Assert.Equal(1, detail.FailedCount);
        Assert.Equal(startedAt, detail.StartedAtUtc);
        Assert.Null(detail.CompletedAtUtc);
    }

    [Fact]
    public async Task GetCampaignById_NonExistentId_Returns404ProblemDetails()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync($"/campaigns/{Guid.CreateVersion7()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task GetCampaignById_InvalidGuidRoute_Returns404NotFound()
    {
        await using CampaignApiTestFactory factory = new();
        using HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/campaigns/not-a-guid");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
