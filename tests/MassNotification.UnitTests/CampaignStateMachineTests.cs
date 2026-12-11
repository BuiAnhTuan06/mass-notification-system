using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MassNotification.CampaignApi.Campaigns;
using MassNotification.CampaignApi.Data;
using MassNotification.CampaignApi.Domain;
using MassNotification.CampaignApi.Domain.Entities;
using MassNotification.UnitTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared.Contracts.Campaigns;
using Shared.Contracts.Enums;

namespace MassNotification.UnitTests;

public class CampaignStateMachineTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void EvaluateAndApply_ValidLifecycleDraftToRunningToCompletedAndRetry_Succeeds()
    {
        DateTimeOffset createdAt = new(2026, 12, 11, 8, 0, 0, TimeSpan.Zero);
        DateTimeOffset startedAt = createdAt.AddMinutes(5);
        DateTimeOffset completedAt = startedAt.AddMinutes(10);
        DateTimeOffset retriedAt = completedAt.AddMinutes(2);

        Campaign campaign = new()
        {
            Id = Guid.CreateVersion7(),
            Name = "Kiểm thử máy trạng thái",
            Channel = NotificationChannel.Email,
            Subject = "Tiêu đề",
            Body = "Nội dung",
            Status = CampaignStatus.Draft,
            TotalRecipients = 2,
            CreatedAtUtc = createdAt,
            UpdatedAtUtc = createdAt
        };

        StateTransitionDecision startDecision = CampaignStateMachine.Apply(campaign, CampaignTrigger.Start, startedAt);
        Assert.True(startDecision.IsAllowed);
        Assert.Equal(CampaignStatus.Running, campaign.Status);
        Assert.Equal(startedAt, campaign.StartedAtUtc);
        Assert.Null(campaign.CompletedAtUtc);

        StateTransitionDecision completeDecision = CampaignStateMachine.Apply(
            campaign,
            CampaignTrigger.Complete,
            completedAt,
            pendingDeliveries: 0);
        Assert.True(completeDecision.IsAllowed);
        Assert.Equal(CampaignStatus.Completed, campaign.Status);
        Assert.Equal(completedAt, campaign.CompletedAtUtc);

        StateTransitionDecision retryDecision = CampaignStateMachine.Apply(
            campaign,
            CampaignTrigger.RetryFailed,
            retriedAt,
            failedDeliveries: 2);
        Assert.True(retryDecision.IsAllowed);
        Assert.Equal(CampaignStatus.Running, campaign.Status);
        Assert.Null(campaign.CompletedAtUtc);
        Assert.Equal(startedAt, campaign.StartedAtUtc);
        Assert.Equal(retriedAt, campaign.UpdatedAtUtc);
    }

    [Theory]
    [InlineData(CampaignStatus.Running, CampaignTrigger.Start, 0, 0)]
    [InlineData(CampaignStatus.Completed, CampaignTrigger.Start, 0, 0)]
    [InlineData(CampaignStatus.Draft, CampaignTrigger.Complete, 0, 0)]
    [InlineData(CampaignStatus.Running, CampaignTrigger.Complete, 1, 0)]
    [InlineData(CampaignStatus.Draft, CampaignTrigger.RetryFailed, 0, 1)]
    [InlineData(CampaignStatus.Completed, CampaignTrigger.RetryFailed, 0, 0)]
    public void Evaluate_InvalidTransitions_AreRejectedWithReason(
        CampaignStatus currentStatus,
        CampaignTrigger trigger,
        int pendingDeliveries,
        int failedDeliveries)
    {
        StateTransitionDecision decision = CampaignStateMachine.Evaluate(
            currentStatus,
            trigger,
            pendingDeliveries,
            failedDeliveries);

        Assert.False(decision.IsAllowed);
        Assert.Equal(currentStatus, decision.TargetStatus);
        Assert.False(string.IsNullOrWhiteSpace(decision.DenialReason));
    }

    [Fact]
    public async Task TryCompleteIfNoPendingAsync_TransitionsOnlyWhenAllDeliveriesFinished()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        using HttpClient client = factory.CreateClient();

        Guid campaignId = await CreateEmailCampaignAsync(client, "Hoàn tất khi hết Pending", 2);
        HttpResponseMessage startResponse = await client.PostAsync($"/campaigns/{campaignId}/start", content: null);
        Assert.Equal(HttpStatusCode.Accepted, startResponse.StatusCode);

        // Vẫn còn 2 job Pending -> chưa thể chuyển sang Completed.
        await using (AsyncServiceScope scope1 = factory.Services.CreateAsyncScope())
        {
            CampaignStateCoordinator coordinator1 = scope1.ServiceProvider.GetRequiredService<CampaignStateCoordinator>();
            bool completedBeforeFinish = await coordinator1.TryCompleteIfNoPendingAsync(campaignId, DateTimeOffset.UtcNow);
            Assert.False(completedBeforeFinish);
        }

        // Cập nhật toàn bộ job sang Sent / Failed -> hết Pending.
        await using (AsyncServiceScope scope2 = factory.Services.CreateAsyncScope())
        {
            NotificationDbContext db = scope2.ServiceProvider.GetRequiredService<NotificationDbContext>();
            List<Delivery> deliveries = await db.Deliveries
                .Where(d => d.CampaignId == campaignId)
                .OrderBy(d => d.Id)
                .ToListAsync();

            deliveries[0].Status = DeliveryStatus.Sent;
            deliveries[0].SentAtUtc = DateTimeOffset.UtcNow;
            deliveries[1].Status = DeliveryStatus.Failed;
            deliveries[1].LastError = "Simulated gateway error";
            await db.SaveChangesAsync();

            CampaignStateCoordinator coordinator2 = scope2.ServiceProvider.GetRequiredService<CampaignStateCoordinator>();
            bool completedAfterFinish = await coordinator2.TryCompleteIfNoPendingAsync(campaignId, DateTimeOffset.UtcNow);
            Assert.True(completedAfterFinish);
        }

        CampaignDetailResponse? detail = await client.GetFromJsonAsync<CampaignDetailResponse>($"/campaigns/{campaignId}", JsonOptions);
        Assert.NotNull(detail);
        Assert.Equal(CampaignStatus.Completed, detail.Status);
        Assert.NotNull(detail.CompletedAtUtc);
        Assert.Equal(0, detail.PendingCount);
        Assert.Equal(1, detail.SentCount);
        Assert.Equal(1, detail.FailedCount);
    }

    [Fact]
    public async Task StartCampaign_WhenAlreadyCompleted_Returns409Conflict()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        using HttpClient client = factory.CreateClient();

        Guid campaignId = await CreateEmailCampaignAsync(client, "Chiến dịch đã hoàn tất", 2);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync($"/campaigns/{campaignId}/start", null)).StatusCode);

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            List<Delivery> deliveries = await db.Deliveries.Where(d => d.CampaignId == campaignId).ToListAsync();
            foreach (Delivery delivery in deliveries)
            {
                delivery.Status = DeliveryStatus.Sent;
                delivery.SentAtUtc = DateTimeOffset.UtcNow;
            }

            await db.SaveChangesAsync();

            CampaignStateCoordinator coordinator = scope.ServiceProvider.GetRequiredService<CampaignStateCoordinator>();
            Assert.True(await coordinator.TryCompleteIfNoPendingAsync(campaignId, DateTimeOffset.UtcNow));
        }

        HttpResponseMessage restartResponse = await client.PostAsync($"/campaigns/{campaignId}/start", null);
        Assert.Equal(HttpStatusCode.Conflict, restartResponse.StatusCode);

        await using (AsyncServiceScope verifyScope = factory.Services.CreateAsyncScope())
        {
            NotificationDbContext db = verifyScope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            Assert.Equal(2, await db.Deliveries.CountAsync(d => d.CampaignId == campaignId));
            Assert.Equal(2, await db.OutboxMessages.CountAsync());
        }
    }

    [Fact]
    public async Task StartCampaign_ConcurrentRequests_AllowsExactlyOne202AndRejectsOthersWith409()
    {
        await using CampaignApiTestFactory factory = new(enableOutboxWorker: false);
        using HttpClient client = factory.CreateClient();

        Guid campaignId = await CreateEmailCampaignAsync(client, "Chiến dịch chống start trùng đồng thời", 3);

        Task<HttpResponseMessage>[] tasks = Enumerable.Range(0, 10)
            .Select(_ => client.PostAsync($"/campaigns/{campaignId}/start", content: null))
            .ToArray();

        HttpResponseMessage[] responses = await Task.WhenAll(tasks);

        int acceptedCount = responses.Count(r => r.StatusCode == HttpStatusCode.Accepted);
        int conflictCount = responses.Count(r => r.StatusCode == HttpStatusCode.Conflict);

        Assert.Equal(1, acceptedCount);
        Assert.Equal(9, conflictCount);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        NotificationDbContext db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

        Assert.Equal(3, await db.Deliveries.CountAsync(d => d.CampaignId == campaignId));
        Assert.Equal(3, await db.OutboxMessages.CountAsync());
    }

    private static async Task<Guid> CreateEmailCampaignAsync(HttpClient client, string name, int recipientCount)
    {
        List<CreateRecipientInput> recipients = Enumerable.Range(1, recipientCount)
            .Select(i => new CreateRecipientInput($"state{i}@ictu.edu.vn", $"Người nhận {i}"))
            .ToList();

        CreateCampaignRequest request = new(
            Name: name,
            Channel: NotificationChannel.Email,
            Subject: "Thông báo kiểm thử máy trạng thái",
            Body: "Nội dung thông báo.",
            Recipients: recipients
        );

        HttpResponseMessage response = await client.PostAsJsonAsync("/campaigns", request, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        CreateCampaignResponse? created = await response.Content.ReadFromJsonAsync<CreateCampaignResponse>(JsonOptions);
        Assert.NotNull(created);
        return created.Id;
    }
}
